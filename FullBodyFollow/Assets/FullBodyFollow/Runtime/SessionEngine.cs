using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace FullBodyFollow
{
    public enum SessionPhase { Setup, Aligning, RecordingBaseline, RecordingReady, Recording, TrialBaseline, Countdown, Following, Preview, Diagnostics, Contacts }
    public sealed class SessionEngine : IDisposable
    {
        public readonly AppConfig Config;
        public readonly SessionClock Clock;
        public IPoseSource Source {get;private set;}
        public SessionPhase Phase {get;private set;}
        public RoomTransform Room {get;private set;}
        public bool Aligned {get;private set;}
        public Baseline AlignmentBaseline {get;private set;}
        public string AlignmentMethod {get;private set;}="unassigned";
        public bool Registered {get;private set;}
        // The contact calibration that is open, or the last one that was closed (its estimate can still be applied). Null when there is none.
        public ContactSession Contacts {get;private set;}
        public string ContactsDirectory {get;private set;}="";
        // Transition mode (docs/posture_transition_spec.md §6): the plan of the open trial (null in continuous playback) and where its playback is.
        public TransitionSchedule Transitions {get;private set;}
        public TransitionSample TransitionState {get;private set;}
        private TransitionFile transitionFile;
        private int transitionBoundary;
        private double transitionReached,shownRecTime=double.NaN;
        private bool playbackStarted;
        // Sequence runs (docs/trial_sequence_spec.md §6.3): what the next trial that is opened writes into its metadata, and how the last trial ended.
        public TrialTag NextTag;
        public TrialOutcome LastOutcome {get;private set;}
        public int TrialsClosed {get;private set;}
        public RawFrame Latest {get;private set;}
        public JointPose LatestPose {get;private set;}
        public Vector3[] Self {get;private set;}=new Vector3[5];
        public Vector3[] Other {get;private set;}=new Vector3[5];
        public Vector3 HeadDelta {get;private set;}
        // HMD heading minus REBOCAP head heading (degrees); NaN while unavailable. Shown to the operator, never to the participant.
        public float HeadYawDelta {get;private set;}=float.NaN;
        public bool HeadWarning {get;private set;}
        public string Warning {get;private set;}="";
        public string LastSavedDirectory {get;private set;}="";
        public double PlaybackTime {get;private set;}
        public double BaselineElapsed {get;private set;}
        public double CountdownRemaining=>Phase==SessionPhase.Countdown?Math.Max(0,countdownEnd-Clock.Now):0;
        public double ReceiveHz {get;private set;}
        public bool Active=>writer!=null;
        public bool Busy=>Active || Phase==SessionPhase.Aligning;
        public bool SelfShown=>LatestPose!=null;
        public bool OtherShown=>Phase==SessionPhase.Following;
        public readonly List<EventRecord> History=new List<EventRecord>();
        private readonly string root;
        private SessionWriter writer;
        private BaselineAccumulator baseline;
        private double baselineStart,countdownEnd,playStart,clipStart,clipEnd;
        private Recording leader;
        private Playback playback;
        private RoomTransform placement;
        private readonly List<RawFrame> pending=new List<RawFrame>();
        private readonly List<SourceNotice> notices=new List<SourceNotice>();
        private bool headWarned,finishedPlayback;
        private readonly float nearClip,farClip;
        private readonly string eyeSource;
        private Vector3 lastHeadPosition;
        private Quaternion lastHeadRotation=Quaternion.identity;
        private bool lastHeadValid;
        public SessionEngine(AppConfig config,SessionClock clock,string outputRoot,float cameraNearClip,float cameraFarClip=1000,string eyeSource=EyeMath.NoSource)
        {Config=config;Clock=clock;root=outputRoot;nearClip=cameraNearClip;farClip=cameraFarClip;this.eyeSource=eyeSource;}
        public void Connect(IPoseSource source)
        {
            RequireIdle();Source?.Dispose();Source=null;Latest=null;LatestPose=null;Aligned=false;Registered=false;
            source.Start();Source=source;Event("connected",Config.input.ToString());
        }
        public void Disconnect()
        {
            if(Active){writer.Invalidate("operator_disconnect",Clock.Now);Stop();}
            Source?.Dispose();Source=null;Aligned=false;Registered=false;Latest=null;LatestPose=null;Phase=SessionPhase.Setup;
            Event("disconnected","operator");
        }
        public void SetRegistrationResult(int result)
        {
            RequireIdle();Registered=result==0;Event("skeleton_registration",result.ToString());
            if(!Registered)throw new InvalidOperationException("Skeleton registration returned "+result);
        }
        public void SetManualAlignment(RoomTransform transform)
        {
            RejectActiveAlignment();PoseMath.RequireFinite(transform.translation);
            if(transform.translation.y!=0 || !float.IsFinite(transform.yawDegrees))throw new ArgumentException("Alignment uses horizontal translation and yaw only.");
            Room=transform;Aligned=true;AlignmentMethod="manual_horizontal";AlignmentBaseline=null;Event("room_alignment",JsonUtility.ToJson(transform));
        }
        public void BeginAlignment(bool hmdValid)
        {
            RejectActiveAlignment();RequireSource();
            if(!hmdValid)throw new InvalidOperationException("A valid HMD/camera pose is required for automatic alignment.");
            BeginBaseline(SessionPhase.Aligning);Aligned=false;
        }
        private void RejectActiveAlignment()
        {
            if(Active){writer.Invalidate("alignment_requested_during_session",Clock.Now);throw new InvalidOperationException("Stop the session before realigning; session marked invalid.");}
        }
        private void RequireIdle(){if(Busy)throw new InvalidOperationException("Stop the active session first.");}
        private void RequireSource(){if(Source==null || !Source.Connected || LatestPose==null)throw new InvalidOperationException("Connect and receive valid poses first.");}
        private void RequireReady(bool following)
        {
            RequireIdle();RequireSource();Config.ValidateSettings();Config.skeleton.Validate();
            if(!Aligned)throw new InvalidOperationException("Complete room alignment first.");
            if(Config.input==InputKind.Rebocap)
            {
                Config.client.Validate();
                if(Config.skeleton.mockOnly || !Config.convention.hardwareVerified || !Registered || !Config.registrationVerified)
                    throw new InvalidOperationException("Real sessions require measured skeleton, verified pose convention, and verified skeleton registration. Use diagnostics for initial hardware checks.");
            }
            if(following && string.IsNullOrWhiteSpace(Config.participantId))throw new InvalidOperationException("Enter participant ID.");
            if(!following && string.IsNullOrWhiteSpace(Config.performerId))throw new InvalidOperationException("Enter performer ID.");
        }
        public void BeginRecording()
        {
            RequireReady(false);string id=SafeId(Config.performerId)+"_"+UniqueTime();
            CreateWriter(Path.Combine(root,"recordings",id),"recording",id);
            BeginBaseline(SessionPhase.RecordingBaseline);Event("recording_baseline_start","{}");
        }
        public void StartMotion()
        {
            if(Phase!=SessionPhase.RecordingReady)throw new InvalidOperationException("Wait for the three-second recording baseline.");
            Phase=SessionPhase.Recording;writer.Metadata.recording_motion_start_tp_ms=Latest.tpMs;
            if(Source is SyntheticSource synthetic)synthetic.Static=false;
            writer.Metadata.playback_start_session_s=Clock.Now;writer.SaveMetadata();Event("recording_start","{}");
        }
        public void BeginFollowing(string directory,double start,double end)
        {
            var prepared=LoadLeader(directory,out var loaded);
            if(!double.IsFinite(start) || !double.IsFinite(end) || start<0 || end<=start || end>prepared.Duration+.0001)throw new ArgumentException("Clip must be within the recorded motion interval.");
            OpenTrial(loaded,prepared,start,Math.Min(end,prepared.Duration),null,null,directory);
        }
        /// <summary>
        /// Following in transition mode (docs/posture_transition_spec.md §6): the partner is frozen at each saved hold point for a hold drawn
        /// from the configured range, and the recording between two hold points is played at the configured rate. The transitions come only
        /// from the recording's saved transitions.json; the range, rate, holds and seed come from Config.transition.
        /// </summary>
        public void BeginTransitionFollowing(string directory)
        {
            var prepared=LoadLeader(directory,out var loaded);
            var file=TransitionFile.Load(directory);file.RequireMatches(loaded,Config.vertices);
            bool automatic=Config.transition.seed<0;
            var plan=TransitionSchedule.Build(file,Config.transition,automatic?TransitionSchedule.ClockSeed():Config.transition.seed,automatic);
            if(plan.points[0]<0 || plan.points[plan.Count]>prepared.Duration+.0001)throw new InvalidDataException("Hold points lie outside the recorded motion interval; check the recording again.");
            OpenTrial(loaded,prepared,plan.points[0],plan.points[plan.Count],plan,file,directory);
        }
        private Playback LoadLeader(string directory,out Recording loaded)
        {
            RequireReady(true);loaded=Recording.Load(directory);var prepared=new Playback(loaded,Config.vertices);
            if(!loaded.meta.completed || !loaded.meta.trial_valid)throw new InvalidOperationException("Recording is incomplete/invalid. Inspect its logs before use.");
            if(Config.input==InputKind.Rebocap && (loaded.meta.settings.skeleton.mockOnly || loaded.meta.input_source!="Rebocap"))throw new InvalidOperationException("Synthetic/file recordings are only for editor validation.");
            return prepared;
        }
        private void OpenTrial(Recording loaded,Playback prepared,double start,double end,TransitionSchedule plan,TransitionFile file,string directory)
        {
            leader=loaded;playback=prepared;clipStart=start;clipEnd=end;
            Transitions=plan;transitionFile=file;transitionBoundary=0;transitionReached=0;playbackStarted=false;TransitionState=default;shownRecTime=double.NaN;
            CreateWriter(Path.Combine(root,"trials",SafeId(Config.participantId)+"_"+Config.trialIndex+"_"+UniqueTime()),"trial",leader.meta.recording_id);
            writer.Metadata.performer_id=leader.meta.performer_id;writer.Metadata.performer_wears_hmd=leader.meta.performer_wears_hmd;
            writer.Metadata.leader_skeleton=JsonCopy.Of(leader.meta.settings.skeleton);writer.Metadata.leader_convention=JsonCopy.Of(leader.meta.settings.convention);
            writer.Metadata.leader_room_transform=leader.meta.room_transform;writer.Metadata.leader_start_baseline=JsonCopy.Of(leader.meta.start_baseline);
            writer.Metadata.clip_start_s=clipStart;writer.Metadata.clip_end_s=clipEnd;
            writer.Metadata.playback_mode=plan==null?"continuous":"transitions";writer.Metadata.playback_rate=plan==null?1:plan.rate;
            if(NextTag!=null)
            {
                var m=writer.Metadata;var tag=NextTag;NextTag=null;
                m.session_id=tag.session_id;m.sequence_row=tag.row;m.sequence_block=tag.block;m.sequence_kind=tag.kind;m.condition=tag.condition;m.display_name=tag.display_name;m.attempt=tag.attempt;
            }
            if(plan!=null)
            {
                writer.Metadata.transition_first=plan.first;writer.Metadata.transition_last=plan.last;writer.Metadata.transition_seed=plan.seed;writer.Metadata.transition_seed_auto=plan.seed_auto;
                // The trial keeps the exact file it was played from; a later check of the recording may replace the original.
                try{File.Copy(TransitionFile.PathIn(directory),Path.Combine(writer.DirectoryPath,TransitionFile.CopyName));}
                catch{writer.Invalidate("transition_file_copy_failed",Clock.Now);Stop();throw;}
            }
            writer.SaveMetadata();
            PlaybackTime=0;Other=new Vector3[5];BeginBaseline(SessionPhase.TrialBaseline);Event("trial_baseline_start","{}");
        }
        [Serializable] private sealed class ScheduleEvent {public double trial_start_s;public TransitionSchedule schedule;}
        [Serializable] private sealed class HoldEvent {public int order,transition_index;public double hold_s,rec_time_s;public bool final;public double logged_at_s;}
        [Serializable] private sealed class ResumeEvent {public int order,transition_index;public double rec_time_s,rate,logged_at_s;}
        // Events for the boundaries the playback has passed, in order: hold before transition 0, its resume, hold before transition 1, …, the final hold.
        // Their time is the boundary's own time (spec §6.2), which is slightly before the update that notices it.
        private void AnnounceTransitions(double u,double now)
        {
            var plan=Transitions;int n=plan.Count;
            while(transitionBoundary<=2*n)
            {
                int i=transitionBoundary/2;bool resume=transitionBoundary%2==1;double at=plan.starts[i]+(resume?plan.holds[i]:0);
                if(at>u)break;
                if(resume)EventAt(playStart+at,"transition_resume",JsonUtility.ToJson(new ResumeEvent{order=i,transition_index=plan.first+i,rec_time_s=plan.points[i],rate=plan.rate,logged_at_s=now}));
                else EventAt(playStart+at,"transition_hold_start",JsonUtility.ToJson(new HoldEvent{order=Math.Min(i,n-1),transition_index=Math.Min(plan.first+i,plan.last),hold_s=plan.holds[i],rec_time_s=plan.points[i],final=i==n,logged_at_s=now}));
                transitionBoundary++;
            }
        }
        public void BeginDiagnostics()
        {
            RequireIdle();if(Source==null || !Source.Connected)throw new InvalidOperationException("Connect first.");
            CreateWriter(Path.Combine(root,"diagnostics",UniqueTime()),"diagnostic","");
            writer.Invalidate("diagnostic_only",Clock.Now);Phase=SessionPhase.Diagnostics;
        }
        public void Preview(){RequireIdle();Phase=SessionPhase.Preview;}
        /// <summary>
        /// Opens a contact calibration (spec §2.4.2). Like diagnostics it records every raw frame and needs neither registration nor alignment:
        /// a contact compares two points of the same body, so the pelvis position and the room transform cancel.
        /// </summary>
        public void BeginContacts(bool solo)
        {
            RequireIdle();RequireSource();Config.ValidateSettings();
            var session=new ContactSession(Config.skeleton,Config.convention,Config.contact,solo,Clock.Now,Event);
            string directory=Path.Combine(root,"contacts",UniqueTime());
            CreateWriter(directory,"contacts","");writer.Invalidate("contact_calibration_only",Clock.Now);
            Contacts=session;ContactsDirectory=directory;Phase=SessionPhase.Contacts;Event("contact_calibration_start",JsonUtility.ToJson(new ContactStart{solo=solo,settings=Config.contact}));
        }
        [Serializable] private sealed class ContactStart {public bool solo;public ContactSettings settings;}
        public void CaptureContact(){RequireContacts();Contacts.RequestCapture(Clock.Now);}
        public void SkipContact(){RequireContacts();Contacts.Skip(Clock.Now);}
        public void BackContact(){RequireContacts();Contacts.Back(Clock.Now);}
        public void ReopenContact(int index){RequireContacts();Contacts.Reopen(index,Clock.Now);}
        public void UseContact(int index,bool used){RequireContacts();Contacts.SetUsed(index,used);}
        private void RequireContacts(){if(Phase!=SessionPhase.Contacts || Contacts==null)throw new InvalidOperationException("Start the contact calibration first.");}
        /// <summary>
        /// Replaces the lengths in the skeleton by the estimate of the closed contact calibration. The skeleton REBOCAP holds and the room
        /// alignment were made with the old lengths, so registration and alignment are required again.
        /// </summary>
        public void ApplyContacts()
        {
            RequireIdle();
            if(Contacts==null || !Contacts.Closed)throw new InvalidOperationException("Stop and save the contact calibration first.");
            if(JsonUtility.ToJson(ContactAdjustment.Measured(Config.skeleton.measurements))!=Contacts.MeasuredJson)
                throw new InvalidOperationException("The body measurements changed after this contact calibration; run it again.");
            var estimated=Contacts.Estimated(Path.GetFileName(ContactsDirectory));
            var skeleton=Skeleton.FromMeasurements(estimated);skeleton.mockOnly=Config.skeleton.mockOnly;
            Config.skeleton=skeleton;Registered=false;Aligned=false;AlignmentMethod="unassigned";AlignmentBaseline=null;
            Event("contact_calibration_applied",JsonUtility.ToJson(estimated.contactAdjustment));
        }
        /// <summary>Puts the measured lengths back in place of an applied contact estimate.</summary>
        public void RevertContacts()
        {
            RequireIdle();
            if(Config.skeleton.measurements.contactAdjustment==null || !Config.skeleton.measurements.contactAdjustment.applied)throw new InvalidOperationException("No contact estimate is applied.");
            var skeleton=Skeleton.FromMeasurements(ContactAdjustment.Measured(Config.skeleton.measurements));skeleton.mockOnly=Config.skeleton.mockOnly;
            Config.skeleton=skeleton;Registered=false;Aligned=false;AlignmentMethod="unassigned";AlignmentBaseline=null;
            Event("contact_calibration_reverted","{}");
        }
        private void CreateWriter(string directory,string kind,string recordingId)
        {
            // IDs typed for an earlier session type stay in the config; keep them out of the wrong kind of session.
            var meta=new SessionMetadata {kind=kind,recording_id=recordingId,participant_id=kind=="recording"?"":Config.participantId,performer_id=kind=="trial"?"":Config.performerId,
                trial_index=Config.trialIndex,started_utc=DateTime.UtcNow.ToString("O"),unity_version=Application.unityVersion,
                input_source=Config.input.ToString(),performer_wears_hmd=Config.performerWearsHmd,settings=JsonCopy.Of(Config),
                room_transform=Room,room_alignment_baseline=AlignmentBaseline==null?null:JsonCopy.Of(AlignmentBaseline),
                room_alignment_method=AlignmentMethod,registration_axes=Config.registrationAxes,camera_near_clip=nearClip,camera_far_clip=farClip,eye_source=eyeSource};
            writer=new SessionWriter(directory,meta);LastSavedDirectory=directory;
            // The first render may still show the frame received immediately before session creation.
            // Keep that frame as pre-roll so every displayed source index resolves in this session's CSV.
            if(Latest!=null && LatestPose!=null)writer.Frame(Latest,Self);
            // Carry the setup provenance, not markers/start events from earlier recordings or trials.
            foreach(string type in new[]{"connected","contact_calibration_applied","skeleton_registration","room_alignment"})
            {
                var previous=History.FindLast(e=>e.type==type);
                if(previous!=null)writer.Event(previous.time_s,previous.type,previous.data);
            }
            Event("session_open","{}");
        }
        private static string UniqueTime()=>DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff")+"_"+Guid.NewGuid().ToString("N").Substring(0,8);
        private static string SafeId(string id)
        {
            if(string.IsNullOrWhiteSpace(id) || id.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || id=="." || id=="..")throw new ArgumentException("ID must be a nonempty filename-safe value.");
            return id.Trim();
        }
        private void BeginBaseline(SessionPhase phase)
        {
            Phase=phase;baseline=new BaselineAccumulator();baselineStart=Clock.Now;BaselineElapsed=0;
            if(Source is SyntheticSource synthetic)synthetic.Static=true;
        }
        public void Tick(double now,Vector3 hmd,Quaternion hmdRotation,bool hmdValid)
        {
            lastHeadPosition=hmd;lastHeadRotation=hmdRotation;lastHeadValid=hmdValid;
            if(Source==null)return;Source.Tick(now);pending.Clear();notices.Clear();Source.Drain(pending,notices);
            hmdValid=HmdInUse(hmdValid);
            foreach(var f in pending)Receive(f,hmd,hmdRotation,hmdValid);
            foreach(var n in notices)
            {
                EventAt(n.time,n.reason,"{}");Warning=n.reason;
                if(n.reason!="file_input_completed")writer?.Invalidate(n.reason,n.time);
                // No more frames will finish the alignment baseline; release the operator instead of staying busy.
                if(n.reason=="disconnected" && Phase==SessionPhase.Aligning){Phase=SessionPhase.Setup;EventAt(n.time,"alignment_cancelled","disconnected");}
            }
            if(Phase==SessionPhase.Countdown && now>=countdownEnd)
            {
                Phase=SessionPhase.Following;playStart=now;playbackStarted=true;writer.Metadata.playback_start_session_s=now;writer.SaveMetadata();Event("trial_start","{}");
                if(Transitions!=null)EventAt(now,"transition_schedule",JsonUtility.ToJson(new ScheduleEvent{trial_start_s=now,schedule=Transitions}));
                if(Source is SyntheticSource synthetic)synthetic.Static=false;
            }
            if(Phase==SessionPhase.Following && Transitions==null)
            {
                PlaybackTime=Math.Min(now-playStart,clipEnd-clipStart);shownRecTime=clipStart+PlaybackTime;Other=playback.Sample(shownRecTime,placement);
                finishedPlayback=now-playStart>=clipEnd-clipStart;
            }
            else if(Phase==SessionPhase.Following)
            {
                // The recording time stands still during a hold and advances at the configured rate between two hold points; nothing else is done to the recording.
                double u=now-playStart;var state=Transitions.At(u);TransitionState=state;transitionReached=Math.Max(transitionReached,u);
                shownRecTime=state.rec;PlaybackTime=state.rec-clipStart;Other=playback.Sample(state.rec,placement);finishedPlayback=state.finished;
                AnnounceTransitions(u,now);
            }
            UpdateHeadDelta(hmd,hmdRotation,hmdValid);
            if(Latest!=null && now-Latest.recvTime>1)Warning="No recent REBOCAP frames (over one second).";
        }
        // While a performer records without an HMD, the idle headset must not feed baselines or head warnings.
        private bool HmdInUse(bool hmdValid)=>hmdValid && (writer==null || writer.Metadata.kind!="recording" || Config.performerWearsHmd);
        private void UpdateHeadDelta(Vector3 hmd,Quaternion hmdRotation,bool hmdValid)
        {
            HeadYawDelta=LatestPose!=null && hmdValid?PoseMath.YawDelta(Room.Apply(LatestPose.rotations[15]),hmdRotation):float.NaN;
            if(LatestPose!=null && hmdValid)
            {
                HeadDelta=hmd-Room.Apply(LatestPose.positions[15]+LatestPose.rotations[15]*Config.eyeOffset);
                HeadWarning=HeadDelta.magnitude>Config.headWarningThreshold;
                if(HeadWarning!=headWarned){Event(HeadWarning?"head_warning":"head_warning_cleared",JsonUtility.ToJson(HeadDelta));headWarned=HeadWarning;}
            }
            else{HeadWarning=false;HeadDelta=Vector3.zero;}
        }
        private void Receive(RawFrame f,Vector3 hmd,Quaternion hmdRotation,bool hmdValid)
        {
            if(Latest!=null)
            {
                double dt=f.recvTime-Latest.recvTime;if(dt>0)ReceiveHz=1/dt;
                if(Vector3.Distance(f.trans,Latest.trans)>=Config.discontinuityThreshold)
                {EventAt(f.recvTime,"discontinuity",JsonUtility.ToJson(f.trans));writer?.Invalidate("discontinuity",f.recvTime);Warning="REBOCAP position discontinuity.";}
                if(f.tpMs<=Latest.tpMs){EventAt(f.recvTime,"nonmonotonic_timestamp",f.tpMs.ToString());writer?.Invalidate("nonmonotonic_timestamp",f.recvTime);}
            }
            Latest=f;
            try{LatestPose=PoseMath.Forward(f,Config.skeleton,Config.convention);Self=PoseMath.Vertices(LatestPose,Config.vertices,Room);}
            catch(Exception e)
            {
                writer?.Frame(f,new[]{Vector3.positiveInfinity,Vector3.positiveInfinity,Vector3.positiveInfinity,Vector3.positiveInfinity,Vector3.positiveInfinity});
                writer?.Invalidate("invalid_pose",f.recvTime);LatestPose=null;Warning=e.Message;EventAt(f.recvTime,"invalid_pose",e.Message);return;
            }
            writer?.Frame(f,Self);
            if(Phase==SessionPhase.Contacts)
            {
                // A failure here must not abort the drain loop: later frames in this batch still have to reach the log.
                try{Contacts.Add(f,LatestPose);}
                catch(Exception e){EventAt(f.recvTime,"contact_error",e.Message);Warning="Contact calibration: "+e.Message;}
                return;
            }
            if(Phase!=SessionPhase.Aligning && Phase!=SessionPhase.RecordingBaseline && Phase!=SessionPhase.TrialBaseline)return;
            if(f.recvTime<baselineStart)return;
            if(Phase==SessionPhase.Aligning && !hmdValid){Warning="HMD tracking unavailable during alignment.";return;}
            // A rejected baseline must never abort the drain loop: later frames in this batch still have to reach the log.
            try
            {
                baseline.Add(f.recvTime,LatestPose,hmd,hmdRotation,Config.eyeOffset,Phase==SessionPhase.Aligning?default:Room,hmdValid);
                BaselineElapsed=f.recvTime-baselineStart;
                if(baseline.Duration<3 || baseline.Count<2)return;
                CompleteBaseline(baseline.Finish());
            }
            catch(Exception e)
            {
                EventAt(f.recvTime,"baseline_restarted",e.Message);Warning="Baseline restarted: "+e.Message;
                baseline=new BaselineAccumulator();baselineStart=f.recvTime;BaselineElapsed=0;
            }
        }
        private void CompleteBaseline(Baseline b)
        {
            if(Phase==SessionPhase.Aligning)
            {
                Room=PoseMath.Align(b.head,b.headYaw,b.hmdPosition,b.hmdYaw);AlignmentBaseline=b;Aligned=true;AlignmentMethod="hmd_three_second_mean";
                Event("room_alignment",JsonUtility.ToJson(new AlignmentEvent {transform=Room,baseline=b}));Phase=SessionPhase.Setup;
                if(Source is SyntheticSource synthetic)synthetic.Static=false;
            }
            else
            {
                writer.Metadata.start_baseline=b;writer.SaveMetadata();Event("baseline_complete",JsonUtility.ToJson(b));
                if(Phase==SessionPhase.RecordingBaseline)Phase=SessionPhase.RecordingReady;
                else
                {
                    placement=Config.placement==PlacementMode.Room?default:PoseMath.Align(leader.meta.start_baseline.pelvis,leader.meta.start_baseline.pelvisYaw,b.pelvis,b.pelvisYaw);
                    writer.Metadata.placement_transform=placement;writer.SaveMetadata();countdownEnd=Clock.Now+Config.countdownSeconds;Phase=SessionPhase.Countdown;
                }
            }
        }
        [Serializable] private sealed class AlignmentEvent {public RoomTransform transform;public Baseline baseline;}
        public RenderFrame CaptureRender()
        {
            return new RenderFrame {playbackTime=PlaybackTime,self=(Vector3[])Self.Clone(),other=(Vector3[])Other.Clone(),sourceIndex=Latest?.index??-1,
                displayRevision=Config.display.revision,selfShown=SelfShown && Config.display.self.enabled,otherShown=OtherShown && Config.display.other.enabled,
                headReferenceValid=LatestPose!=null,headReference=LatestPose==null?Vector3.zero:Room.Apply(LatestPose.positions[15]+LatestPose.rotations[15]*Config.eyeOffset),
                headReferenceRotation=LatestPose==null?Quaternion.identity:Room.Apply(LatestPose.rotations[15]),
                playbackRecTime=OtherShown?shownRecTime:double.NaN,transitionIndex=OtherShown && Transitions!=null?TransitionState.index:-1,transitionPhase=OtherShown && Transitions!=null?TransitionState.phase:-1};
        }
        public void LogRender(double time,Vector3 hmd,Quaternion rotation,bool hmdValid,RenderFrame captured=null,EyeViews eyes=default)
        {
            if(writer==null)return;
            var frame=captured??CaptureRender();frame.time=time;frame.hmdPosition=hmd;frame.hmdRotation=rotation;frame.hmdValid=hmdValid;frame.eyes=eyes;
            frame.headDelta=hmdValid && frame.headReferenceValid?hmd-frame.headReference:Vector3.zero;
            if(writer.Metadata.kind!="recording" || Config.performerWearsHmd)
                writer.Render(frame);
            if(finishedPlayback){finishedPlayback=false;Stop();}
        }
        public void ChangeDisplay(Action<DisplayState> change)
        {
            change(Config.display);Event("display_changed",JsonUtility.ToJson(new VisualEvent{state=Config.display,appearance=Config.appearance}));
        }
        public void ChangeColor(bool other,Color color)
        {
            if(other)Config.appearance.otherColor=color;else Config.appearance.selfColor=color;
            Config.display.revision++;Event("color_changed",JsonUtility.ToJson(new VisualEvent{state=Config.display,appearance=Config.appearance}));
        }
        public void ChangeMidpointColor(bool other,Color color)
        {
            if(other)Config.appearance.otherMidpointColor=color;else Config.appearance.selfMidpointColor=color;
            Config.display.revision++;Event("color_changed",JsonUtility.ToJson(new VisualEvent{state=Config.display,appearance=Config.appearance}));
        }
        public void AppearanceChanged(){Config.display.revision++;Event("appearance_changed",JsonUtility.ToJson(new VisualEvent{state=Config.display,appearance=Config.appearance}));}
        [Serializable] private sealed class VisualEvent {public DisplayState state;public Appearance appearance;}
        public void Mark(string label)
        {
            if(writer==null)throw new InvalidOperationException("Start a session before adding markers.");
            var marker=new Marker {time_s=Clock.Now,label=label};writer.Metadata.markers.Add(marker);Event("marker",JsonUtility.ToJson(marker));writer.SaveMetadata();
        }
        public void Stop()
        {
            if(writer!=null)
            {
                // Flush the currently queued receive frames before closing the files, including on quit.
                try{Tick(Clock.Now,lastHeadPosition,lastHeadRotation,lastHeadValid);}
                catch(Exception error){writer.Invalidate("stop_flush_error",Clock.Now);Event("stop_flush_error",error.Message);}
                if(Phase==SessionPhase.RecordingBaseline || Phase==SessionPhase.RecordingReady || Phase==SessionPhase.TrialBaseline || Phase==SessionPhase.Countdown)
                    writer.Invalidate("stopped_before_motion",Clock.Now);
                if(Phase==SessionPhase.Contacts && Contacts!=null && !Contacts.Closed)
                {
                    // The report is the self-contained record: settings, measured lengths, the frame of every contact, and the estimate.
                    Contacts.Close();var report=Contacts.Report();
                    try{File.WriteAllText(Path.Combine(writer.DirectoryPath,"contacts.json"),JsonUtility.ToJson(report,true),new System.Text.UTF8Encoding(false));}
                    catch(Exception error){writer.Invalidate("contact_report_error",Clock.Now);Event("contact_report_error",error.Message);}
                    Event("contact_fit",report.hasFit?JsonUtility.ToJson(report.fit):"{}");
                }
                if(Transitions!=null && playbackStarted)
                {
                    // One row per planned transition, with whether the playback got to the hold after it (spec §7.1).
                    try
                    {
                        var lines=new List<string>{TransitionCsv.Header()};lines.AddRange(TransitionCsv.Rows(Transitions,transitionFile,playStart,transitionReached));
                        File.WriteAllLines(Path.Combine(writer.DirectoryPath,"transitions.csv"),lines,new System.Text.UTF8Encoding(false));
                    }
                    catch(Exception error){writer.Invalidate("transition_log_error",Clock.Now);Event("transition_log_error",error.Message);}
                }
                bool reachedEnd=playbackStarted && (Transitions!=null?transitionReached>=Transitions.total_s:PlaybackTime>=clipEnd-clipStart-1e-9);
                double closedAt=Clock.Now;writer.Finish(closedAt);
                if(writer.Metadata.kind=="trial"){LastOutcome=new TrialOutcome{directory=writer.DirectoryPath,reachedEnd=reachedEnd,valid=writer.Metadata.trial_valid,closed_s=closedAt};TrialsClosed++;}
                writer=null;
            }
            else if(Phase==SessionPhase.Aligning)Event("alignment_cancelled","operator");
            Transitions=null;transitionFile=null;TransitionState=default;playbackStarted=false;shownRecTime=double.NaN;
            Phase=SessionPhase.Setup;finishedPlayback=false;if(Source is SyntheticSource synthetic)synthetic.Static=false;
        }
        private void Event(string type,string data)=>EventAt(Clock.Now,type,data);
        private void EventAt(double time,string type,string data)
        {
            // Keep event payload valid JSON even for plain diagnostic strings.
            if(string.IsNullOrEmpty(data) || (data[0]!='{' && data[0]!='['))data=JsonUtility.ToJson(new EventRecord{data=data});
            History.Add(new EventRecord{time_s=time,type=type,data=data});writer?.Event(time,type,data);
        }
        public void Dispose(){try{Stop();}finally{Source?.Dispose();Source=null;}}
    }
}
