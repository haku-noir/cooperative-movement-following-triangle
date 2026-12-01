using System;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

namespace FullBodyFollow
{
    [DefaultExecutionOrder(100)]
    public sealed class ExperimentApp : MonoBehaviour
    {
        public bool editorMock;
        public HeadView head;
        public BodyView selfView,otherView;
        public Camera mirrorCamera;
        public MeshRenderer floor;
        public AppConfig config=new AppConfig();
        public bool selectedOther;
        public SessionEngine Engine {get;private set;}
        public string DataRoot {get;private set;}
        public string Error {get;private set;}="";
        public RenderTexture Mirror {get;private set;}
        // The sequence session that is open, or the last one that was closed (docs/trial_sequence_spec.md §5). Null before the first.
        public SequenceRunner Sequence {get;private set;}
        public bool SequenceOpen=>Sequence!=null && Sequence.Open;
        public double Now=>clock.Now;
        private SessionClock clock;
        private Material floorMaterial;
        private int lastLoggedFrame=-1;
        private RenderFrame rendered;
        private void Awake()
        {
            ValidateReferences();DataRoot=Application.persistentDataPath;
            if(editorMock)
            {
#if UNITY_EDITOR
                config=new AppConfig {input=InputKind.Synthetic,skeleton=Skeleton.Mock(),performerId="MOCK",participantId="MOCK"};
                config.convention.hardwareVerified=false;
#else
                throw new InvalidOperationException("Mock mode is editor-only.");
#endif
            }
            head.mock=editorMock;clock=new SessionClock();Engine=NewEngine();
            floorMaterial=new Material(floor.sharedMaterial);floor.sharedMaterial=floorMaterial;
            Mirror=new RenderTexture(1280,720,24){name="Operator HMD mirror"};Mirror.Create();mirrorCamera.targetTexture=Mirror;mirrorCamera.stereoTargetEye=StereoTargetEyeMask.None;
            selfView.Initialize();otherView.Initialize();ApplyAppearance();
            if(editorMock)Run(Connect);
            Application.onBeforeRender+=BeforeRender;
        }
        private SessionEngine NewEngine()=>new SessionEngine(config,clock,DataRoot,head.headCamera.nearClipPlane,head.headCamera.farClipPlane,editorMock?EyeMath.MockSource:EyeMath.XrSource);
        public void ValidateReferences()
        {
            if(head==null || head.headCamera==null || selfView==null || otherView==null || mirrorCamera==null || floor==null || floor.sharedMaterial==null || selfView.unlitShader==null || otherView.unlitShader==null)
                throw new InvalidOperationException("Generated scene has missing references. Rebuild it from Full Body Follow menu.");
        }
        public void Run(Action action)
        {
            try{action();Error="";}catch(Exception e){Error=e.Message;Debug.LogWarning("FullBodyFollow: "+e.Message);}
        }
        public void Connect()
        {
            config.ValidateSettings();config.skeleton.Validate();IPoseSource source;
#if !UNITY_EDITOR
            if(config.input!=InputKind.Rebocap)throw new InvalidOperationException("Synthetic/file inputs are editor-only.");
#endif
            if(config.input==InputKind.Synthetic)
            {
                config.convention=new PoseConvention();source=new SyntheticSource(clock,config.skeleton,config.motion);
            }
            else if(config.input==InputKind.File)
            {
                var recording=Recording.LoadForReplay(config.replayDirectory);config.skeleton=JsonCopy.Of(recording.meta.settings.skeleton);config.convention=JsonCopy.Of(recording.meta.settings.convention);
                source=new FileSource(clock,recording.frames);
            }
            else source=new RebocapSource(clock,config.port,config.sdkUid,config.convention.rotationSpace==RotationSpace.Global);
            Engine.Connect(source);
        }
        public void RegisterSkeleton()
        {
            if(!(Engine.Source is RebocapSource source))throw new InvalidOperationException("Registration requires a real REBOCAP source.");
            if(Engine.Busy)throw new InvalidOperationException("Stop the session before registering a skeleton.");
            Engine.SetRegistrationResult(source.Register(config.skeleton,config.registrationAxes));
        }
        private void Update()
        {
            if(Engine==null)return;
            bool contacts=Engine.Phase==SessionPhase.Contacts && Engine.Contacts!=null;
            // Editor check of the contact calibration: the synthetic body performs the pose of the open step.
            if(Engine.Source is SyntheticSource synthetic)synthetic.ContactStep=contacts?Engine.Contacts.Index:-1;
            try{Engine.Tick(clock.Now,head.transform.position,head.transform.rotation,head.TrackingValid);}
            catch(Exception e){Error=e.Message;}
            // After the engine, so that a trial that ended in this frame is noticed in the same frame.
            if(SequenceOpen)
            {
                try{Sequence.Tick(clock.Now,head.TrackingValid);}
                catch(Exception e){Error=e.Message;}
            }
            ContactSounds();
            var k=Keyboard.current;if(k==null)return;
            // Hotkeys only while the right mouse button is held, so text entry cannot trigger recording.
            if(Mouse.current==null || !Mouse.current.rightButton.isPressed)return;
            if(SequenceOpen && (k.enterKey.wasPressedThisFrame || k.numpadEnterKey.wasPressedThisFrame))Run(()=>Sequence.Advance(clock.Now,head.TrackingValid));
            if(k.rKey.wasPressedThisFrame)Run(()=>{if(Engine.Phase==SessionPhase.RecordingReady)Engine.StartMotion();else Engine.BeginRecording();});
            if(k.spaceKey.wasPressedThisFrame)Run(Stop);
            if(k.mKey.wasPressedThisFrame)Run(()=>Engine.Mark("keyboard"));
            if(contacts)
            {
                if(k.cKey.wasPressedThisFrame)Run(Engine.CaptureContact);
                if(k.xKey.wasPressedThisFrame)Run(Engine.SkipContact);
                if(k.zKey.wasPressedThisFrame)Run(Engine.BackContact);
            }
            if(k.digit1Key.wasPressedThisFrame)Engine.ChangeDisplay(s=>s.Preset(0,selectedOther));
            if(k.digit2Key.wasPressedThisFrame)Engine.ChangeDisplay(s=>s.Preset(1,selectedOther));
            if(k.digit3Key.wasPressedThisFrame)Engine.ChangeDisplay(s=>s.Preset(2,selectedOther));
            if(k.digit4Key.wasPressedThisFrame)Engine.ChangeDisplay(s=>s.Preset(3,selectedOther));
            // 5–9: stereo-robustness pilot presets, applied to the selected side like 1–4.
            var pilotKeys=new[]{Key.Digit5,Key.Digit6,Key.Digit7,Key.Digit8,Key.Digit9};
            for(int i=0;i<5;i++){int preset=4+i;if(k[pilotKeys[i]].wasPressedThisFrame)Engine.ChangeDisplay(s=>s.Preset(preset,selectedOther));}
            if(k.tabKey.wasPressedThisFrame)selectedOther=!selectedOther;
            if(k.oKey.wasPressedThisFrame)Engine.ChangeDisplay(s=>s.SetSide(selectedOther,!s.Side(selectedOther).enabled));
            if(k.tKey.wasPressedThisFrame)Engine.ChangeDisplay(s=>s.Link(!s.linked,selectedOther));
            var vertexKeys=new[]{Key.H,Key.J,Key.K,Key.N,Key.B};
            for(int i=0;i<5;i++){int index=i;if(k[vertexKeys[i]].wasPressedThisFrame)Engine.ChangeDisplay(s=>s.Set(selectedOther,DisplayElement.Vertex,index,!s.Side(selectedOther).vertices[index]));}
            // F1–F10 toggle the edge; with Shift held, that edge's midpoint marker; with Ctrl held, F1–F5 toggle the midpoint lines.
            var edgeKeys=new[]{Key.F1,Key.F2,Key.F3,Key.F4,Key.F5,Key.F6,Key.F7,Key.F8,Key.F9,Key.F10};
            var element=k.ctrlKey.isPressed?DisplayElement.Midline:k.shiftKey.isPressed?DisplayElement.Midpoint:DisplayElement.Edge;
            for(int i=0;i<DisplayState.Count(element);i++){int index=i;if(k[edgeKeys[i]].wasPressedThisFrame)Engine.ChangeDisplay(s=>s.Set(selectedOther,element,index,!s.Side(selectedOther).Elements(element)[index]));}
        }
        // Sounds of the contact calibration, for the person holding the pose: a new step (solo), each half second of holding (solo),
        // a capture, a rejected capture, and the end of the last step. The session only counts these; the sounds are made here.
        private AudioSource speaker;
        private AudioClip stepTone,tickTone,captureTone,rejectTone,finishTone;
        private ContactSession heard;
        private int heardSteps,heardTicks,heardCaptures,heardRejections,heardFinishes;
        private static AudioClip Tone(string name,float hertz,float seconds)
        {
            const int rate=44100;int count=(int)(rate*seconds);var data=new float[count];
            // A short fade at both ends avoids clicks.
            for(int i=0;i<count;i++)data[i]=.4f*Mathf.Sin(2*Mathf.PI*hertz*i/rate)*Mathf.Min(1,Mathf.Min(i,count-1-i)/(rate*.005f));
            var clip=AudioClip.Create(name,count,1,rate,false);clip.SetData(data,0);return clip;
        }
        private void ContactSounds()
        {
            var session=Engine.Contacts;
            if(session==null || session.Closed){heard=null;return;}
            if(session!=heard){heard=session;heardSteps=heardTicks=heardCaptures=heardRejections=heardFinishes=0;}
            bool finished=session.Finishes!=heardFinishes,captured=session.Captures!=heardCaptures,rejected=session.Rejections!=heardRejections,opened=session.StepStarts!=heardSteps,held=session.Ticks!=heardTicks;
            heardSteps=session.StepStarts;heardTicks=session.Ticks;heardCaptures=session.Captures;heardRejections=session.Rejections;heardFinishes=session.Finishes;
            if(!finished && !captured && !rejected && !opened && !held)return;
            // No sound device (batch mode) must not stop the calibration.
            try
            {
                AudioClip clip=finished?finishTone??(finishTone=Tone("contact finished",1320,.7f)):captured?captureTone??(captureTone=Tone("contact captured",1320,.25f)):
                    rejected?rejectTone??(rejectTone=Tone("contact rejected",220,.35f)):opened?stepTone??(stepTone=Tone("contact step",660,.12f)):tickTone??(tickTone=Tone("contact hold",880,.06f));
                if(speaker==null){speaker=gameObject.AddComponent<AudioSource>();speaker.playOnAwake=false;speaker.spatialBlend=0;}
                speaker.PlayOneShot(clip);
            }
            catch(Exception e){Debug.LogWarning("FullBodyFollow: contact sound unavailable: "+e.Message);}
        }
        private void LateUpdate()
        {
            if(Engine==null)return;
            selfView.Apply(Engine.Self,config.display,false,config.appearance,Engine.SelfShown);
            otherView.Apply(Engine.Other,config.display,true,config.appearance,Engine.OtherShown);
            rendered=Engine.CaptureRender();
            mirrorCamera.transform.SetPositionAndRotation(head.transform.position,head.transform.rotation);
            mirrorCamera.fieldOfView=head.headCamera.fieldOfView;
            if(editorMock)BeforeRender();
        }
        private void BeforeRender()
        {
            if(Engine==null || lastLoggedFrame==Time.frameCount)return;
            head.UpdateTracking();mirrorCamera.transform.SetPositionAndRotation(head.transform.position,head.transform.rotation);
            lastLoggedFrame=Time.frameCount;
            // Eye matrices are read after the tracking update, so they belong to the pose logged in the same row.
            try{Engine.LogRender(clock.Now,head.transform.position,head.transform.rotation,head.TrackingValid,rendered,head.CaptureEyes(config.mockEyeSeparation,mirrorCamera.projectionMatrix));}
            catch(Exception e){Error=e.Message;}
        }
        public void Stop()
        {
            // A failed final flush must not leave the session running after the operator pressed stop.
            try{Engine.Tick(clock.Now,head.transform.position,head.transform.rotation,head.TrackingValid);}
            finally{Engine.Stop();}
        }
        public void OpenSequence(string path)
        {
            if(SequenceOpen)throw new InvalidOperationException("Close the open sequence session first.");
            Sequence=new SequenceRunner(Engine,DataRoot,path,clock.Now);
        }
        public void CloseSequence()
        {
            if(!SequenceOpen)throw new InvalidOperationException("No sequence session is open.");
            Sequence.Close(clock.Now);
        }
        public void ApplyAppearance()
        {
            var a=config.appearance;
            if(a.sphereDiameter<=0 || a.edgeWidth<=0 || a.midpointDiameter<=0 || a.floorSize<=0 || a.gridSpacing<=0 || a.gridWidth<=0)throw new ArgumentException("Appearance sizes must be positive.");
            head.headCamera.clearFlags=mirrorCamera.clearFlags=CameraClearFlags.SolidColor;
            head.headCamera.backgroundColor=mirrorCamera.backgroundColor=a.skyColor;
            floor.transform.localScale=new Vector3(a.floorSize/10,1,a.floorSize/10);
            floorMaterial.SetColor("_Color",a.floorColor);floorMaterial.SetColor("_GridColor",a.gridColor);
            floorMaterial.SetFloat("_Spacing",a.gridSpacing);floorMaterial.SetFloat("_Width",a.gridWidth);
        }
        public void SaveConfig(string path){File.WriteAllText(path,JsonUtility.ToJson(config,true));}
        public void LoadConfig(string path)
        {
            if(Engine.Busy)throw new InvalidOperationException("Stop before loading configuration.");
            if(SequenceOpen)throw new InvalidOperationException("Close the sequence session before loading configuration.");
            var loaded=JsonUtility.FromJson<AppConfig>(File.ReadAllText(path));loaded.ValidateSettings();loaded.skeleton.Validate();
#if !UNITY_EDITOR
            if(loaded.input!=InputKind.Rebocap || loaded.skeleton.mockOnly)throw new InvalidOperationException("A built player requires measured real-device settings.");
#endif
            Engine.Dispose();config=loaded;Engine=NewEngine();ApplyAppearance();
        }
        private void OnDestroy()
        {
            Application.onBeforeRender-=BeforeRender;Engine?.Dispose();EndSequenceLog();
            if(Mirror!=null){Mirror.Release();Destroy(Mirror);}if(floorMaterial!=null)Destroy(floorMaterial);
        }
        private void OnApplicationQuit(){Engine?.Dispose();EndSequenceLog();}
        // The application is going away with a session still open: its log is ended as it stands (not marked as closed by the operator).
        private void EndSequenceLog()
        {
            if(!SequenceOpen)return;
            try{Sequence.Abandon(clock.Now);}catch(Exception e){Debug.LogWarning("FullBodyFollow: sequence session log: "+e.Message);}
        }
    }
}
