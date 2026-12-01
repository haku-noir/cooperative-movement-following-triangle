using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

// Posture transitions (docs/posture_transition_spec.md): finding them in a recording, the figures shown when a recording is checked,
// the saved file, and the mapping from trial time to recording time while they are played with holds in between.
// Everything here is a pure function of its arguments; the session engine and the editor window only call it.
namespace FullBodyFollow
{
    /// <summary>Playback settings of the transition mode (spec §6.4). Logged with every session's settings.</summary>
    [Serializable] public sealed class TransitionSettings
    {
        public const float MinRate=.25f,MaxRate=4,MaxHoldSeconds=60;
        public bool enabled;
        public int first=1,last=1;
        public float rate=1;
        public float holdMinSeconds=2,holdMaxSeconds=4,firstHoldExtraSeconds=2,finalHoldSeconds=3;
        // Negative: a new seed for every trial. The seed that was used is always logged.
        public int seed=-1;
        public void Validate()
        {
            if(!float.IsFinite(rate) || rate<MinRate || rate>MaxRate)throw new ArgumentException("Playback rate must be between "+MinRate.ToString(CultureInfo.InvariantCulture)+" and "+MaxRate.ToString(CultureInfo.InvariantCulture)+".");
            foreach(float v in new[]{holdMinSeconds,holdMaxSeconds,firstHoldExtraSeconds,finalHoldSeconds})
                if(!float.IsFinite(v) || v<0 || v>MaxHoldSeconds)throw new ArgumentException("Hold durations must be between 0 and "+MaxHoldSeconds.ToString(CultureInfo.InvariantCulture)+" seconds.");
            if(holdMinSeconds>holdMaxSeconds)throw new ArgumentException("The shortest hold must not be longer than the longest hold.");
        }
    }
    /// <summary>Detection settings (spec §4). They are saved in transitions.json with the result they produced.</summary>
    [Serializable] public sealed class TransitionDetection
    {
        public float speedThreshold=.05f,speedWindowSeconds=.1f,minMoveSeconds=.1f,minHoldSeconds=.5f,minDisplacement=.03f;
        // Stillness before a transition shorter than the first or longer than the second gets a warning (spec §4.4).
        public float leadSeconds=.2f,tailSeconds=.5f,shortStaticSeconds=.6f,longStaticSeconds=1.2f;
        public void Validate()
        {
            foreach(float v in new[]{speedThreshold,speedWindowSeconds,minMoveSeconds,minHoldSeconds,minDisplacement})
                if(!float.IsFinite(v) || v<=0)throw new ArgumentException("Detection thresholds must be positive finite values.");
            foreach(float v in new[]{leadSeconds,tailSeconds,shortStaticSeconds,longStaticSeconds})
                if(!float.IsFinite(v) || v<0)throw new ArgumentException("Lead, tail and the two stillness limits must be finite and not negative.");
            if(longStaticSeconds<shortStaticSeconds)throw new ArgumentException("The limit for a long stillness must not be below the limit for a short one.");
        }
    }
    /// <summary>Half angles of the rectangular field used for the out-of-view estimate (spec §5.2).</summary>
    [Serializable] public sealed class TransitionView
    {
        public float viewHalfHorizontalDeg=55,viewHalfVerticalDeg=48;
        public void Validate()
        {
            foreach(float v in new[]{viewHalfHorizontalDeg,viewHalfVerticalDeg})
                if(!float.IsFinite(v) || v<=0 || v>=90)throw new ArgumentException("View half angles must be between 0 and 90 degrees.");
        }
    }
    [Serializable] public sealed class TransitionSpan { public double from_s,to_s; }
    [Serializable] public sealed class TransitionPart
    {
        public string name;
        public bool moved;
        public double onset_s=-1,end_s=-1,onset_delay_s=-1;
        public int bursts;
        public float distance_m;
        // End minus start, as right / up / forward of the pelvis heading at the start of the activity.
        public Vector3 displacement;
        public float path_m,peak_speed_mps,eccentricity_end_deg;
        public bool outside_at_start,outside_at_end;
        public List<TransitionSpan> outside=new List<TransitionSpan>();
    }
    [Serializable] public sealed class TransitionRecord
    {
        public int index;
        public double start_s,active_start_s,active_end_s,onset_s,end_s,duration_s,static_before_s,onset_spread_s;
        public int moved_count;
        public float hand_separation_start_deg,hand_separation_end_deg,head_yaw_change_deg,head_pitch_change_deg;
        // When both hands moved: the angle between their two displacements and the longer distance over the shorter one. -1 otherwise.
        public float hand_direction_angle_deg=-1,hand_distance_ratio=-1;
        public TransitionPart[] parts=Array.Empty<TransitionPart>();
    }
    /// <summary>
    /// One stay of a part outside the estimated field of view, followed across hold points (spec §5.2): where and when it left and came back.
    /// A time of -1 means that the part was already outside at the first hold point, or still outside at the final one.
    /// </summary>
    [Serializable] public sealed class TransitionExcursion
    {
        public string part="";
        public double exit_s=-1,entry_s=-1,outside_s=-1;
        public int exit_transition,entry_transition;
        public Vector3 exit_position,entry_position;
        public float exit_entry_distance_m=-1;
    }
    /// <summary>The saved result of checking one recording (spec §5.3). Following in transition mode uses exactly this file.</summary>
    [Serializable] public sealed class TransitionFile
    {
        public const string Format="fullbodyfollow-transitions",FileName="transitions.json",CopyName="leader_transitions.json";
        public string format=Format;
        public int version=1;
        public string recording_id="",created_utc="",app_version="";
        public int frames;
        public long first_tp_ms,last_tp_ms;
        public VertexDefinition vertices=new VertexDefinition();
        public TransitionDetection detection=new TransitionDetection();
        public TransitionView view=new TransitionView();
        public double duration_s,final_hold_s;
        public List<TransitionRecord> transitions=new List<TransitionRecord>();
        public List<TransitionExcursion> excursions=new List<TransitionExcursion>();
        public int ignored;
        public List<string> warnings=new List<string>();
        public static string PathIn(string recordingDirectory)=>Path.Combine(recordingDirectory,FileName);
        public void Save(string recordingDirectory)
        {
            string path=PathIn(recordingDirectory),temp=path+".tmp";
            File.WriteAllText(temp,JsonUtility.ToJson(this,true),new UTF8Encoding(false));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }
        public static TransitionFile Load(string recordingDirectory)
        {
            string path=PathIn(recordingDirectory);
            if(!File.Exists(path))throw new InvalidDataException("This recording has no "+FileName+". Check it first: Full Body Follow > Transitions > Check Recording.");
            var file=JsonUtility.FromJson<TransitionFile>(File.ReadAllText(path));
            if(file==null || file.format!=Format || file.version!=1 || file.transitions==null || file.vertices==null)throw new InvalidDataException("Unsupported "+FileName+".");
            foreach(var t in file.transitions)if(t==null || t.parts==null || t.parts.Length!=RenderCsv.Vertices.Length)throw new InvalidDataException(FileName+" has a transition without its five parts.");
            return file;
        }
        /// <summary>Refuses a file made from another recording, or with another vertex definition than the one used to display the partner.</summary>
        public void RequireMatches(Recording recording,VertexDefinition definition)
        {
            var f=recording.frames;
            if(recording_id!=recording.meta.recording_id || frames!=f.Count || first_tp_ms!=f[0].tpMs || last_tp_ms!=f[f.Count-1].tpMs)
                throw new InvalidDataException(FileName+" does not belong to this recording. Check the recording again.");
            if(JsonUtility.ToJson(vertices)!=JsonUtility.ToJson(definition))
                throw new InvalidDataException(FileName+" was made with another vertex definition. Check the recording again with the current definition.");
        }
    }
    /// <summary>The motion part of a recording (recording time zero and later) as the five vertices, the head rotation and the pelvis rotation of every frame.</summary>
    public sealed class MotionTrack
    {
        public double[] times;
        public Vector3[][] vertices;
        public Quaternion[] head,pelvis;
        public int Count=>times.Length;
        public static MotionTrack From(Recording recording,VertexDefinition definition)
        {
            var meta=recording.meta;var t=new List<double>();var v=new List<Vector3[]>();var h=new List<Quaternion>();var p=new List<Quaternion>();
            // Same origin as Playback: the frame the operator started the motion at (the first frame when that was not recorded).
            long origin=meta.recording_motion_start_tp_ms!=0?meta.recording_motion_start_tp_ms:recording.frames[0].tpMs;
            foreach(var frame in recording.frames)
            {
                double time=(frame.tpMs-origin)/1000.0;
                if(time<0)continue;
                if(t.Count>0 && time<=t[t.Count-1])throw new InvalidDataException("Duplicate or decreasing REBOCAP timestamps.");
                var pose=PoseMath.Forward(frame,meta.settings.skeleton,meta.settings.convention);
                t.Add(time);v.Add(PoseMath.Vertices(pose,definition,meta.room_transform));
                h.Add(meta.room_transform.Apply(pose.rotations[15]));p.Add(meta.room_transform.Apply(pose.rotations[0]));
            }
            if(t.Count<2)throw new InvalidDataException("The recording has fewer than two frames after the motion start.");
            return new MotionTrack{times=t.ToArray(),vertices=v.ToArray(),head=h.ToArray(),pelvis=p.ToArray()};
        }
        // Index of the last frame at or before the time (0 when the time is before the first frame).
        private int Floor(double time)
        {
            int i=Array.BinarySearch(times,time);
            if(i<0)i=~i-1;
            return Mathf.Clamp(i,0,times.Length-1);
        }
        public Vector3 Position(int part,double time)
        {
            int lo=Floor(time),hi=Math.Min(lo+1,times.Length-1);
            if(hi==lo || time<=times[lo])return vertices[lo][part];
            return Vector3.LerpUnclamped(vertices[lo][part],vertices[hi][part],(float)((time-times[lo])/(times[hi]-times[lo])));
        }
        public Quaternion Head(double time)
        {
            int lo=Floor(time),hi=Math.Min(lo+1,times.Length-1);
            if(hi==lo || time<=times[lo])return head[lo];
            return Quaternion.Slerp(head[lo],head[hi],(float)((time-times[lo])/(times[hi]-times[lo])));
        }
    }
    public static class TransitionAnalysis
    {
        public const int Parts=5,HeadPart=0,LeftHand=1,RightHand=2;
        /// <summary>
        /// A setting in seconds (or the rate) as the double of its decimal value: 0.2f becomes 0.2, not 0.20000000298.
        /// Times computed from settings then agree with a recomputation from the numbers written in the logs.
        /// </summary>
        public static double Exact(float setting)=>(double)(decimal)setting;
        /// <summary>
        /// Frame times are whole milliseconds, so a frame often lies exactly on a limit (three frames are 50 ms, six are 100 ms).
        /// Limits are therefore compared with this margin, which makes "exactly on the limit" count as inside whatever the rounding.
        /// </summary>
        public const double TimeTolerance=1e-6;
        /// <summary>Speed of one part at every frame: displacement over the frames inside a window centred on the frame, divided by their time difference (spec §4.1).</summary>
        public static float[] Speeds(double[] times,Vector3[][] vertices,int part,double window)
        {
            int n=times.Length;var speed=new float[n];int a=0,b=0;
            for(int i=0;i<n;i++)
            {
                while(times[a]<times[i]-window/2-TimeTolerance)a++;
                if(b<i)b=i;
                while(b+1<n && times[b+1]<=times[i]+window/2+TimeTolerance)b++;
                speed[i]=b>a?(float)(Vector3.Distance(vertices[b][part],vertices[a][part])/(times[b]-times[a])):0;
            }
            return speed;
        }
        /// <summary>Frames inside a run of frames at or above the threshold that lasts at least the given time from its first to its last frame (spec §4.2).</summary>
        public static bool[] Moving(double[] times,float[] speed,float threshold,double minimumSeconds)
        {
            int n=times.Length;var moving=new bool[n];
            for(int i=0;i<n;)
            {
                if(speed[i]<threshold){i++;continue;}
                int last=i;while(last+1<n && speed[last+1]>=threshold)last++;
                if(times[last]-times[i]>=minimumSeconds-TimeTolerance)for(int k=i;k<=last;k++)moving[k]=true;
                i=last+1;
            }
            return moving;
        }
        /// <summary>True when the point is outside the rectangular field around the head's forward axis (spec §5.2).</summary>
        public static bool Outside(Vector3 headPosition,Quaternion headRotation,Vector3 point,TransitionView view)
        {
            Vector3 d=Quaternion.Inverse(headRotation)*(point-headPosition);
            if(d.z<=0)return true;
            return Mathf.Abs(d.x)>d.z*Mathf.Tan(view.viewHalfHorizontalDeg*Mathf.Deg2Rad) || Mathf.Abs(d.y)>d.z*Mathf.Tan(view.viewHalfVerticalDeg*Mathf.Deg2Rad);
        }
        private static float Yaw(Quaternion rotation){Vector3 f=rotation*Vector3.forward;return Mathf.Atan2(f.x,f.z)*Mathf.Rad2Deg;}
        private static float Pitch(Quaternion rotation){Vector3 f=rotation*Vector3.forward;return Mathf.Asin(Mathf.Clamp(f.y,-1,1))*Mathf.Rad2Deg;}
        private static string Seconds(double v)=>v.ToString("F2",CultureInfo.InvariantCulture);
        /// <summary>Checks a recording: finds its transitions and fills in the figures of spec §5.2. Nothing is written to disk.</summary>
        public static TransitionFile Analyze(Recording recording,VertexDefinition definition,TransitionDetection detection,TransitionView view)
        {
            var file=Analyze(MotionTrack.From(recording,definition),detection,view);
            var f=recording.frames;
            file.recording_id=recording.meta.recording_id;file.frames=f.Count;file.first_tp_ms=f[0].tpMs;file.last_tp_ms=f[f.Count-1].tpMs;
            file.vertices=JsonCopy.Of(definition);file.created_utc=DateTime.UtcNow.ToString("O");file.app_version=new SessionMetadata().app_version;
            return file;
        }
        public static TransitionFile Analyze(MotionTrack track,TransitionDetection detection,TransitionView view)
        {
            detection.Validate();view.Validate();
            double[] times=track.times;int n=times.Length;
            var file=new TransitionFile{detection=JsonCopy.Of(detection),view=JsonCopy.Of(view),duration_s=times[n-1]};
            var speed=new float[Parts][];var moving=new bool[Parts][];
            double window=Exact(detection.speedWindowSeconds),minMove=Exact(detection.minMoveSeconds),minHold=Exact(detection.minHoldSeconds),lead=Exact(detection.leadSeconds),tail=Exact(detection.tailSeconds);
            double shortStatic=Exact(detection.shortStaticSeconds),longStatic=Exact(detection.longStaticSeconds);
            for(int j=0;j<Parts;j++){speed[j]=Speeds(times,track.vertices,j,window);moving[j]=Moving(times,speed[j],detection.speedThreshold,minMove);}
            // Runs of frames in which any part is moving, joined across pauses shorter than minHoldSeconds (spec §4.3).
            var runs=new List<int[]>();
            for(int i=0;i<n;)
            {
                bool any=false;for(int j=0;j<Parts;j++)any|=moving[j][i];
                if(!any){i++;continue;}
                int last=i;
                while(last+1<n){bool next=false;for(int j=0;j<Parts;j++)next|=moving[j][last+1];if(!next)break;last++;}
                if(runs.Count>0 && times[i]-times[runs[runs.Count-1][1]]<minHold-TimeTolerance)runs[runs.Count-1][1]=last;else runs.Add(new[]{i,last});
                i=last+1;
            }
            var ends=new List<int>();
            foreach(var run in runs)
            {
                int first=run[0],last=run[1],end=Math.Min(last+1,n-1);
                var parts=new TransitionPart[Parts];int moved=0;var deltas=new Vector3[Parts];
                for(int j=0;j<Parts;j++)
                {
                    Vector3 delta=deltas[j]=track.vertices[end][j]-track.vertices[first][j];
                    var part=parts[j]=new TransitionPart{name=RenderCsv.Vertices[j],distance_m=delta.magnitude,moved=delta.magnitude>=detection.minDisplacement};
                    part.displacement=Quaternion.AngleAxis(-Yaw(track.pelvis[first]),Vector3.up)*delta;
                    for(int i=first;i<end;i++)part.path_m+=Vector3.Distance(track.vertices[i+1][j],track.vertices[i][j]);
                    for(int i=first;i<=end;i++)part.peak_speed_mps=Mathf.Max(part.peak_speed_mps,speed[j][i]);
                    int firstMoving=-1,lastMoving=-1;
                    for(int i=first;i<=last;i++)
                    {
                        if(!moving[j][i])continue;
                        if(firstMoving<0)firstMoving=i;
                        if(i==first || !moving[j][i-1])part.bursts++;
                        lastMoving=i;
                    }
                    if(!part.moved || firstMoving<0){part.moved=false;continue;}
                    moved++;part.onset_s=times[firstMoving];part.end_s=times[Math.Min(lastMoving+1,n-1)];
                }
                if(moved==0){file.ignored++;continue;}
                var record=new TransitionRecord{index=file.transitions.Count+1,active_start_s=times[first],active_end_s=times[end],parts=parts,moved_count=moved,onset_s=double.MaxValue,end_s=double.MinValue};
                double latestOnset=double.MinValue;
                foreach(var part in parts)
                {
                    if(!part.moved)continue;
                    record.onset_s=Math.Min(record.onset_s,part.onset_s);record.end_s=Math.Max(record.end_s,part.end_s);latestOnset=Math.Max(latestOnset,part.onset_s);
                }
                foreach(var part in parts)if(part.moved)part.onset_delay_s=part.onset_s-record.onset_s;
                record.duration_s=record.end_s-record.onset_s;record.onset_spread_s=latestOnset-record.onset_s;
                if(parts[LeftHand].moved && parts[RightHand].moved)
                {
                    float left=deltas[LeftHand].magnitude,right=deltas[RightHand].magnitude;
                    record.hand_direction_angle_deg=Vector3.Angle(deltas[LeftHand],deltas[RightHand]);record.hand_distance_ratio=Mathf.Max(left,right)/Mathf.Min(left,right);
                }
                // Where the playback is frozen before this transition (spec §4.4).
                double previousEnd=file.transitions.Count==0?0:file.transitions[file.transitions.Count-1].active_end_s;
                record.static_before_s=record.active_start_s-previousEnd;
                record.start_s=record.active_start_s-Math.Min(lead,record.static_before_s/2);
                if(record.static_before_s<shortStatic)
                    file.warnings.Add("Transition "+record.index+": the body was still for only "+Seconds(record.static_before_s)+" s before it (shorter than "+Seconds(shortStatic)+" s).");
                // The stillness before the first transition is not part of any playback (it lies before the first hold point), so it has no upper limit.
                else if(record.index>1 && record.static_before_s>longStatic)
                    file.warnings.Add("Transition "+record.index+": the body was still for "+Seconds(record.static_before_s)+" s before it (longer than "+Seconds(longStatic)+" s).");
                for(int j=0;j<Parts;j++)if(parts[j].moved && parts[j].bursts>1)
                    file.warnings.Add("Transition "+record.index+": "+parts[j].name+" moved in "+parts[j].bursts+" separate bursts.");
                if(last==n-1)file.warnings.Add("Transition "+record.index+": the recording ends while the body is still moving.");
                file.transitions.Add(record);ends.Add(end);
            }
            if(file.transitions.Count==0){file.warnings.Add("No transition found.");file.final_hold_s=times[n-1];return file;}
            file.final_hold_s=Math.Min(file.transitions[file.transitions.Count-1].active_end_s+tail,times[n-1]);
            // Figures that need the hold point after each transition: the next transition's start, or the final hold point.
            for(int k=0;k<file.transitions.Count;k++)
            {
                var record=file.transitions[k];double from=record.start_s,to=k+1<file.transitions.Count?file.transitions[k+1].start_s:file.final_hold_s;
                Vector3 headFrom=track.Position(HeadPart,from),headTo=track.Position(HeadPart,to);Quaternion rotationFrom=track.Head(from),rotationTo=track.Head(to);
                record.hand_separation_start_deg=Vector3.Angle(track.Position(LeftHand,from)-headFrom,track.Position(RightHand,from)-headFrom);
                record.hand_separation_end_deg=Vector3.Angle(track.Position(LeftHand,to)-headTo,track.Position(RightHand,to)-headTo);
                record.head_yaw_change_deg=Mathf.DeltaAngle(Yaw(rotationFrom),Yaw(rotationTo));record.head_pitch_change_deg=Pitch(rotationTo)-Pitch(rotationFrom);
                for(int j=0;j<Parts;j++)
                {
                    if(j==HeadPart)continue;
                    var part=record.parts[j];
                    part.eccentricity_end_deg=Vector3.Angle(rotationTo*Vector3.forward,track.Position(j,to)-headTo);
                    part.outside_at_start=Outside(headFrom,rotationFrom,track.Position(j,from),view);
                    part.outside_at_end=Outside(headTo,rotationTo,track.Position(j,to),view);
                    // Spans outside between the two hold points: from the first outside sample to the first inside sample after it.
                    bool open=part.outside_at_start;double openFrom=from;
                    for(int i=0;i<n;i++)
                    {
                        if(times[i]<=from || times[i]>=to)continue;
                        bool outside=Outside(track.vertices[i][HeadPart],track.head[i],track.vertices[i][j],view);
                        if(outside && !open){open=true;openFrom=times[i];}
                        else if(!outside && open){open=false;part.outside.Add(new TransitionSpan{from_s=openFrom,to_s=times[i]});}
                    }
                    // A span still open at the next hold point ends there; one that only begins at the hold point itself has no length.
                    if(open)part.outside.Add(new TransitionSpan{from_s=openFrom,to_s=to});
                    else if(part.outside_at_end)part.outside.Add(new TransitionSpan{from_s=to,to_s=to});
                }
            }
            // Stays outside the estimated field of view, followed from the first hold point to the final one without stopping at the hold points
            // in between: a hand may leave in one transition and come back in the next. A stay with neither an exit nor an entry (the feet) is not listed.
            double begin=file.transitions[0].start_s,finish=file.final_hold_s;
            int TransitionAt(double time){int k=0;while(k+1<file.transitions.Count && time>=file.transitions[k+1].start_s)k++;return file.transitions[k].index;}
            for(int j=0;j<Parts;j++)
            {
                if(j==HeadPart)continue;
                bool outside=Outside(track.Position(HeadPart,begin),track.Head(begin),track.Position(j,begin),view);
                TransitionExcursion open=outside?new TransitionExcursion{part=RenderCsv.Vertices[j]}:null;
                for(int i=0;i<n;i++)
                {
                    if(times[i]<=begin || times[i]>=finish)continue;
                    bool now=Outside(track.vertices[i][HeadPart],track.head[i],track.vertices[i][j],view);
                    if(now==outside)continue;
                    outside=now;
                    if(now){open=new TransitionExcursion{part=RenderCsv.Vertices[j],exit_s=times[i],exit_transition=TransitionAt(times[i]),exit_position=track.vertices[i][j]};continue;}
                    open.entry_s=times[i];open.entry_transition=TransitionAt(times[i]);open.entry_position=track.vertices[i][j];
                    if(open.exit_s>=0){open.outside_s=open.entry_s-open.exit_s;open.exit_entry_distance_m=Vector3.Distance(open.exit_position,open.entry_position);}
                    file.excursions.Add(open);open=null;
                }
                if(open!=null && open.exit_s>=0)file.excursions.Add(open);
            }
            file.excursions.Sort((a,b)=>
            {
                // In the order of their first event; parts in vertex order when the times are equal.
                int byTime=(a.exit_s>=0?a.exit_s:a.entry_s).CompareTo(b.exit_s>=0?b.exit_s:b.entry_s);
                return byTime!=0?byTime:Array.IndexOf(RenderCsv.Vertices,a.part).CompareTo(Array.IndexOf(RenderCsv.Vertices,b.part));
            });
            return file;
        }
    }
    /// <summary>SplitMix64 as written out in spec §6.3, so that the same seed gives the same holds in any implementation.</summary>
    public static class SplitMix64
    {
        public static double[] Values(long seed,int count)
        {
            if(seed<0)throw new ArgumentException("The seed must not be negative.");
            ulong state=(ulong)seed;var values=new double[count];
            unchecked
            {
                for(int i=0;i<count;i++)
                {
                    state+=0x9E3779B97F4A7C15UL;ulong z=state;
                    z=(z^(z>>30))*0xBF58476D1CE4E5B9UL;z=(z^(z>>27))*0x94D049BB133111EBUL;z^=z>>31;
                    values[i]=(z>>11)*(1.0/9007199254740992.0);
                }
            }
            return values;
        }
    }
    public struct TransitionSample
    {
        // Recording time shown, position in the trial (0-based), index in transitions.json, phase (0 hold before, 1 playing, 2 final hold).
        public double rec;
        public int order,index,phase;
        public double holdRemaining;
        public bool finished;
    }
    /// <summary>The plan of one trial in transition mode: hold points, holds and the mapping from trial time to recording time (spec §6.2, §6.3).</summary>
    [Serializable] public sealed class TransitionSchedule
    {
        public const int HoldPhase=0,PlayPhase=1,FinalPhase=2;
        public long seed;
        public bool seed_auto;
        public double rate;
        public int first,last;
        // n + 1 entries each: hold points P, holds H, and the trial time U at which each hold starts.
        public double[] points,holds,starts;
        public double total_s;
        public int Count=>last-first+1;
        public static long ClockSeed()=>DateTime.UtcNow.Ticks&0x7FFFFFFF;
        public static TransitionSchedule Build(TransitionFile file,TransitionSettings settings,long seed,bool seedAuto)
        {
            settings.Validate();int count=file.transitions.Count;
            if(count==0)throw new InvalidOperationException("The recording has no transitions.");
            if(settings.first<1 || settings.last>count || settings.first>settings.last)throw new ArgumentException("Choose transitions between 1 and "+count+" (first not after last).");
            int n=settings.last-settings.first+1;
            var plan=new TransitionSchedule{seed=seed,seed_auto=seedAuto,rate=TransitionAnalysis.Exact(settings.rate),first=settings.first,last=settings.last,points=new double[n+1],holds=new double[n+1],starts=new double[n+1]};
            double shortest=TransitionAnalysis.Exact(settings.holdMinSeconds),longest=TransitionAnalysis.Exact(settings.holdMaxSeconds);
            for(int i=0;i<n;i++)plan.points[i]=file.transitions[settings.first-1+i].start_s;
            plan.points[n]=settings.last<count?file.transitions[settings.last].start_s:file.final_hold_s;
            for(int i=0;i<n;i++)if(!(plan.points[i+1]>plan.points[i]))throw new InvalidDataException("Hold points are not increasing; check the recording again.");
            double[] x=SplitMix64.Values(seed,n);
            for(int i=0;i<n;i++)plan.holds[i]=shortest+(longest-shortest)*x[i];
            plan.holds[0]+=TransitionAnalysis.Exact(settings.firstHoldExtraSeconds);plan.holds[n]=TransitionAnalysis.Exact(settings.finalHoldSeconds);
            for(int i=0;i<n;i++)plan.starts[i+1]=plan.starts[i]+plan.holds[i]+(plan.points[i+1]-plan.points[i])/plan.rate;
            plan.total_s=plan.starts[n]+plan.holds[n];
            return plan;
        }
        public TransitionSample At(double u)
        {
            int n=Count;u=Math.Max(0,u);
            if(u>=starts[n])return new TransitionSample{rec=points[n],order=n-1,index=last,phase=FinalPhase,holdRemaining=Math.Max(0,total_s-u),finished=u>=total_s};
            int i=0;while(i+1<n && u>=starts[i+1])i++;
            double resume=starts[i]+holds[i];
            if(u<resume)return new TransitionSample{rec=points[i],order=i,index=first+i,phase=HoldPhase,holdRemaining=resume-u};
            // The last operand keeps rounding from overshooting the next hold point.
            return new TransitionSample{rec=Math.Min(points[i]+(u-resume)*rate,points[i+1]),order=i,index=first+i,phase=PlayPhase};
        }
        /// <summary>Trial time at which the recording time is shown while transition <paramref name="order"/> is played.</summary>
        public double TrialTime(int order,double recordingTime)=>starts[order]+holds[order]+(recordingTime-points[order])/rate;
    }
    /// <summary>transitions.csv of a trial (spec §7.1).</summary>
    public static class TransitionCsv
    {
        public static string Header()
        {
            var h=new List<string>{"order","transition_index","rate","hold_s","hold_start_s","resume_s","leader_onset_s","leader_end_s","next_hold_start_s","rec_start_s","rec_onset_s","rec_end_s","rec_next_hold_s"};
            foreach(string part in RenderCsv.Vertices)h.AddRange(new[]{part+"_moved",part+"_rec_onset_s",part+"_rec_end_s",part+"_onset_s",part+"_end_s"});
            h.Add("completed");return string.Join(",",h);
        }
        /// <summary>One row per transition of the plan. <paramref name="reached"/> is the latest trial time the playback got to.</summary>
        public static List<string> Rows(TransitionSchedule plan,TransitionFile file,double trialStart,double reached)
        {
            var rows=new List<string>();
            for(int i=0;i<plan.Count;i++)
            {
                var t=file.transitions[plan.first-1+i];
                var r=new List<string>{i.ToString(CultureInfo.InvariantCulture),t.index.ToString(CultureInfo.InvariantCulture),Csv.Number(plan.rate),Csv.Number(plan.holds[i]),
                    Csv.Number(trialStart+plan.starts[i]),Csv.Number(trialStart+plan.starts[i]+plan.holds[i]),Csv.Number(trialStart+plan.TrialTime(i,t.onset_s)),Csv.Number(trialStart+plan.TrialTime(i,t.end_s)),Csv.Number(trialStart+plan.starts[i+1]),
                    Csv.Number(plan.points[i]),Csv.Number(t.onset_s),Csv.Number(t.end_s),Csv.Number(plan.points[i+1])};
                foreach(var part in t.parts)
                {
                    r.Add(part.moved?"1":"0");
                    r.Add(Csv.Number(part.moved?part.onset_s:double.NaN));r.Add(Csv.Number(part.moved?part.end_s:double.NaN));
                    r.Add(Csv.Number(part.moved?trialStart+plan.TrialTime(i,part.onset_s):double.NaN));r.Add(Csv.Number(part.moved?trialStart+plan.TrialTime(i,part.end_s):double.NaN));
                }
                r.Add(reached>=plan.starts[i+1]?"1":"0");rows.Add(string.Join(",",r));
            }
            return rows;
        }
    }
}
