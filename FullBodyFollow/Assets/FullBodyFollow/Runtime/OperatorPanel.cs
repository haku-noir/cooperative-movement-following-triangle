using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Reflection;
using UnityEngine;

namespace FullBodyFollow
{
    public sealed class OperatorPanel : MonoBehaviour
    {
        public ExperimentApp app;
        private int tab;
        private Vector2 scroll;
        private string configPath="",bodyPath="",recordingPath="",marker="segment",presetName="custom",presetPath="";
        private string clipStart="0",clipEnd="0",manualX="0",manualZ="0",manualYaw="0";
        private string[] recordings=Array.Empty<string>();
        private PresetCollection customPresets=new PresetCollection();
        private readonly System.Collections.Generic.Dictionary<string,string> edits=new System.Collections.Generic.Dictionary<string,string>();
        private static readonly FieldInfo[] measurementFields=typeof(BodyMeasurements).GetFields().Where(f=>f.FieldType==typeof(float)).ToArray();
        private bool showLandmarks;
        private string landmarkPath="";
        private string clientFolder=RebocapClientFiles.DefaultFolder;
        private static readonly (string name,string label)[] LandmarkLabels=
        {
            ("stature","Stature: floor to top of head"),
            ("ankleHeight","A  height of lateral malleolus (outer ankle bone, centre)"),
            ("kneeHeight","B  height of lateral knee joint line (gap felt on the outer side)"),
            ("trochanterHeight","C  height of greater trochanter (bony point on the outer hip; moves when the leg is rotated)"),
            ("c7Height","D  height of C7 (most prominent neck bone when the head is bent forward)"),
            ("acromionHeight","E  height of acromion (outer bony tip of the shoulder)"),
            ("earHeight","F  height of ear canal"),
            ("acromionBreadth","Breadth: left acromion to right acromion"),
            ("asisBreadth","Breadth: left to right anterior superior iliac spine (front hip bones)"),
            ("sternalBreadth","Breadth: inner (sternal) ends of the left and right clavicles"),
            ("upperArm","Tape: acromion to lateral epicondyle (outer elbow bone)"),
            ("forearm","Tape: lateral epicondyle to radial styloid (thumb-side wrist bone)"),
            ("hand","Tape: radial styloid to knuckle of the middle finger"),
            ("footLength","Foot: heel end to longest toe"),
            ("footWidth","Foot: widest part"),
            ("heelBehindAnkle","Foot: heel end to the point below the lateral malleolus (horizontal)"),
            ("ankleToToe","Foot: point below the lateral malleolus to the base joint of the big toe (horizontal)"),
        };
        private void Start()
        {
            configPath=Path.Combine(app.DataRoot,"config.json");bodyPath=Path.Combine(app.DataRoot,"body.json");presetPath=Path.Combine(app.DataRoot,"presets.json");landmarkPath=Path.Combine(app.DataRoot,"landmarks.json");
        }
        private void OnGUI()
        {
            if(app==null || app.Engine==null)return;
            float width=Mathf.Min(480,Screen.width*.48f);
            if(app.Mirror!=null)GUI.DrawTexture(new Rect(width+12,48,Screen.width-width-24,Screen.height-100),app.Mirror,ScaleMode.ScaleToFit,false);
            GUI.Label(new Rect(width+12,12,Screen.width-width-24,30),"HMD viewpoint / operator mirror (controls are desktop only)");
            GUILayout.BeginArea(new Rect(8,8,width-16,Screen.height-16),GUI.skin.box);
            var e=app.Engine;var c=app.config;
            GUILayout.Label("Full Body Follow  |  "+e.Phase);
            GUILayout.Label("Input: "+(e.Source?.Connected==true?"connected":"disconnected")+" / "+e.ReceiveHz.ToString("F1")+" Hz  |  Render "+(1/Mathf.Max(.0001f,Time.unscaledDeltaTime)).ToString("F1")+" Hz");
            GUILayout.Label(app.head.Status+"  | Head delta "+e.HeadDelta.magnitude.ToString("F3")+" m  | yaw "+(float.IsNaN(e.HeadYawDelta)?"—":e.HeadYawDelta.ToString("F1")+"°"));
            if(e.HeadWarning)GUILayout.Label("WARNING: head/HMD difference exceeds threshold");
            if(!string.IsNullOrEmpty(e.Warning))GUILayout.Label(e.Warning);
            if(!string.IsNullOrEmpty(app.Error)){GUI.color=Color.yellow;GUILayout.Label(app.Error);GUI.color=Color.white;}
            if(e.Busy && GUILayout.Button(e.Active?"STOP AND SAVE  (RMB + Space)":"CANCEL ALIGNMENT  (RMB + Space)"))app.Run(app.Stop);
            tab=GUILayout.Toolbar(tab,new[]{"Setup","Record","Follow","Display","Check"});
            scroll=GUILayout.BeginScrollView(scroll);
            if(tab==0)Setup(c,e);if(tab==1)Record(c,e);if(tab==2)Follow(c,e);if(tab==3)Display(c,e);if(tab==4)Diagnostics(c,e);
            GUILayout.Space(10);GUILayout.Label("Output: "+app.DataRoot);
            if(!string.IsNullOrEmpty(e.LastSavedDirectory))GUILayout.Label("Last session: "+e.LastSavedDirectory);
            GUILayout.EndScrollView();GUILayout.EndArea();
        }
        private void Setup(AppConfig c,SessionEngine e)
        {
            GUI.enabled=!e.Busy;
            configPath=Text("Settings JSON",configPath);
            GUILayout.BeginHorizontal();if(GUILayout.Button("Save settings"))app.Run(()=>app.SaveConfig(configPath));if(GUILayout.Button("Load settings"))app.Run(()=>{app.LoadConfig(configPath);edits.Clear();});GUILayout.EndHorizontal();
            GUI.enabled=!e.Busy && e.Source==null;
#if UNITY_EDITOR
            c.input=(InputKind)GUILayout.Toolbar((int)c.input,new[]{"REBOCAP","Synthetic","File"});
#endif
            if(c.input==InputKind.Synthetic)c.motion=(MotionKind)GUILayout.Toolbar((int)c.motion,new[]{"T pose","Sine","Stepping"});
            if(c.input==InputKind.File)c.replayDirectory=Text("Input directory (a recordings/ or diagnostics/ folder)",c.replayDirectory);
            float port=Number("WebSocket port",c.port);if(port>=1 && port<=65535)c.port=(uint)port;
            c.sdkUid=(long)Number("SDK connection id (0 is used by the client's 3D view)",c.sdkUid);
            c.convention.order=(QuaternionOrder)GUILayout.Toolbar((int)c.convention.order,new[]{"x y z w","w x y z"});
            c.convention.rotationSpace=(RotationSpace)GUILayout.Toolbar((int)c.convention.rotationSpace,new[]{"Local rotations","Global rotations"});
            c.vertices.useWrists=GUILayout.Toggle(c.vertices.useWrists,"Use Wrists (off = Hands)");
            c.vertices.useFootJoints=GUILayout.Toggle(c.vertices.useFootJoints,"Use Foot joints (off = Ankles)");
            c.vertices.headOffsetSpace=(HeadOffsetSpace)GUILayout.Toolbar((int)c.vertices.headOffsetSpace,new[]{"Gravity offset","Head local offset"});
            c.vertices.headOffset=Vector("Head vertex offset",c.vertices.headOffset);c.eyeOffset=Vector("Head-to-eye local offset",c.eyeOffset);
            c.discontinuityThreshold=Number("Jump threshold (m)",c.discontinuityThreshold);c.headWarningThreshold=Number("Head warning (m)",c.headWarningThreshold);
            GUILayout.Label("Body measurements: metres; every interval must be measured.");
            bodyPath=Text("Skeleton JSON",bodyPath);
            GUILayout.BeginHorizontal();
            if(GUILayout.Button("Load skeleton"))app.Run(()=>{var s=JsonUtility.FromJson<Skeleton>(File.ReadAllText(bodyPath));s.Validate();c.skeleton=s;edits.Clear();});
            if(GUILayout.Button("Save skeleton"))app.Run(()=>File.WriteAllText(bodyPath,JsonUtility.ToJson(c.skeleton,true)));
            GUILayout.EndHorizontal();
            if(c.skeleton.measurements.landmarks==null)c.skeleton.measurements.landmarks=new LandmarkMeasurements();
            landmarkPath=Text("Landmarks JSON (exported by Tools/body_measure.html)",landmarkPath);
            GUILayout.BeginHorizontal();
#if UNITY_EDITOR
            if(GUILayout.Button("Browse…",GUILayout.Width(90))){string picked=UnityEditor.EditorUtility.OpenFilePanel("Landmarks JSON",Path.GetDirectoryName(landmarkPath),"json");if(!string.IsNullOrEmpty(picked))landmarkPath=picked;}
#endif
            if(GUILayout.Button("Import landmarks JSON and build 24 offsets"))app.Run(()=>{c.skeleton=Skeleton.FromMeasurements(LandmarkFile.Parse(File.ReadAllText(landmarkPath)).ToBodyMeasurements());edits.Clear();showLandmarks=true;});
            GUILayout.EndHorizontal();
            showLandmarks=GUILayout.Toggle(showLandmarks,"Enter surface landmarks instead (fills the 22 fields below)");
            if(showLandmarks)
            {
                var landmarks=c.skeleton.measurements.landmarks;
                GUILayout.Label("Stand upright against a wall, barefoot. Heights are from the floor to the landmark, in metres. Lengths are taken with a tape in T pose, on one side. See docs/fullbody_follow_spec.md §2.4.1.");
                foreach(var (name,label) in LandmarkLabels){var field=typeof(LandmarkMeasurements).GetField(name);field.SetValue(landmarks,Number(label,(float)field.GetValue(landmarks)));}
                GUILayout.Label("Fixed conventions: spine = (D - C) in 4 equal parts; hipDrop = 0; shoulderRise = 0.");
                if(GUILayout.Button("Compute the 22 fields and build 24 offsets"))app.Run(()=>{c.skeleton=Skeleton.FromMeasurements(landmarks.ToBodyMeasurements());edits.Clear();});
            }
            foreach(var field in measurementFields)field.SetValue(c.skeleton.measurements,Number(field.Name,(float)field.GetValue(c.skeleton.measurements)));
            c.skeleton.measurements.provenance=Text("Measurement record / source",c.skeleton.measurements.provenance);
            if(GUILayout.Button("Build 24 offsets from these measurements"))app.Run(()=>c.skeleton=Skeleton.FromMeasurements(c.skeleton.measurements));
            GUILayout.Label(c.skeleton.mockOnly?"MOCK SKELETON — not for human measurements":"Measured/loaded skeleton");
            GUI.enabled=!e.Busy;
            if(e.Source==null){if(GUILayout.Button("Connect input"))app.Run(app.Connect);}
            else if(GUILayout.Button("Disconnect input"))app.Run(()=>{e.Disconnect();edits.Clear();});
            GUILayout.Label("REBOCAP client checklist (manual confirmation)");
            clientFolder=Text("REBOCAP client data folder",clientFolder);
            if(GUILayout.Button("Read REBOCAP client settings (fills what can be read; then compare with the client by eye)"))app.Run(()=>{RebocapClientFiles.ApplyFolder(c.client,clientFolder,c.port);edits.Clear();});
            if(!string.IsNullOrEmpty(c.client.sourceNote))GUILayout.Label(c.client.sourceNote);
            c.client.sixAxis=GUILayout.Toggle(c.client.sixAxis,"6-axis mode");c.client.antiMagnetic=GUILayout.Toggle(c.client.antiMagnetic,"Anti-magnetic mode");
            c.client.magneticTolerance=Number("Magnetic tolerance",c.client.magneticTolerance);
            c.client.aiEngine=GUILayout.Toggle(c.client.aiEngine,"AI contact engine");c.client.groundIk=GUILayout.Toggle(c.client.groundIk,"Ground IK");
            c.client.autoReset=GUILayout.Toggle(c.client.autoReset,"Automatic origin reset (must be OFF)");c.client.doubleTapReset=GUILayout.Toggle(c.client.doubleTapReset,"Chest double-tap reset (must be OFF)");
            c.client.bufferMs=Number("PC buffer (ms)",c.client.bufferMs);c.client.magneticCalibrationUtc=Text("Magnetic calibration date/time",c.client.magneticCalibrationUtc);
            c.client.confirmed=GUILayout.Toggle(c.client.confirmed,"I checked these values in PC mode");
            c.registrationAxes=Text("Registration axes (-xyz or -xy-z)",c.registrationAxes);
            if(GUILayout.Button("Register measured skeleton + 12 foot contacts"))app.Run(app.RegisterSkeleton);
            c.registrationVerified=GUILayout.Toggle(c.registrationVerified,"Registration axes and effect verified on hardware");
            c.convention.hardwareVerified=GUILayout.Toggle(c.convention.hardwareVerified,"Quaternion order, rotation space and axes verified on hardware");
            c.convention.verificationNote=Text("Hardware verification notes",c.convention.verificationNote);
            GUILayout.Label("Room alignment: "+(e.Aligned?e.AlignmentMethod:"required"));
            if(GUILayout.Button("Align to HMD: face forward, remain still 3 s"))app.Run(()=>e.BeginAlignment(app.head.TrackingValid));
            manualX=Text("Manual room X (m)",manualX);manualZ=Text("Manual room Z (m)",manualZ);manualYaw=Text("Manual yaw (degrees)",manualYaw);
            if(GUILayout.Button("Apply manual alignment (performer without HMD)"))app.Run(()=>e.SetManualAlignment(new RoomTransform{translation=new Vector3(Parse(manualX),0,Parse(manualZ)),yawDegrees=Parse(manualYaw)}));
            GUI.enabled=true;
        }
        private void Record(AppConfig c,SessionEngine e)
        {
            GUI.enabled=!e.Busy;c.performerId=Text("Performer ID",c.performerId);c.performerWearsHmd=GUILayout.Toggle(c.performerWearsHmd,"Performer wears HMD");
            if(GUILayout.Button("Prepare recording (3 s stationary baseline)"))app.Run(e.BeginRecording);GUI.enabled=true;
            if(e.Phase==SessionPhase.RecordingBaseline)GUILayout.Label("Remain still: "+e.BaselineElapsed.ToString("F1")+" / 3 s");
            if(e.Phase==SessionPhase.RecordingReady && GUILayout.Button("Start motion recording (RMB + R)"))app.Run(e.StartMotion);
            marker=Text("Marker label",marker);GUI.enabled=e.Active;if(GUILayout.Button("Add marker (RMB + M)"))app.Run(()=>e.Mark(marker));GUI.enabled=true;
            GUILayout.Label("Stop saves raw frames, baseline, settings and events. Invalid sessions are retained.");
        }
        private void Follow(AppConfig c,SessionEngine e)
        {
            GUI.enabled=!e.Busy;c.participantId=Text("Participant ID",c.participantId);c.trialIndex=Mathf.Max(1,(int)Number("Trial index",c.trialIndex));
            c.placement=(PlacementMode)GUILayout.Toolbar((int)c.placement,new[]{"Match starting pose","Keep room coordinates"});
            if(GUILayout.Button("Refresh recording list"))app.Run(()=>{string folder=Path.Combine(app.DataRoot,"recordings");recordings=Directory.Exists(folder)?Directory.GetDirectories(folder).OrderByDescending(p=>p).ToArray():Array.Empty<string>();});
            foreach(string path in recordings)if(GUILayout.Button(Path.GetFileName(path)))app.Run(()=>SelectRecording(path,c));
            recordingPath=Text("Recording directory",recordingPath);
            if(GUILayout.Button("Inspect selected recording / set full clip"))app.Run(()=>SelectRecording(recordingPath,c));
            clipStart=Text("Clip start (motion seconds)",clipStart);clipEnd=Text("Clip end (motion seconds)",clipEnd);
            c.countdownSeconds=Number("Countdown seconds",(float)c.countdownSeconds);
            if(GUILayout.Button("Prepare following (3 s hidden-partner baseline)"))app.Run(()=>
            {
                if(!app.head.TrackingValid)throw new InvalidOperationException("Following requires valid HMD/camera tracking.");
                e.BeginFollowing(recordingPath,Parse(clipStart),Parse(clipEnd));
            });
            GUI.enabled=true;GUILayout.Label("Playback: "+e.PlaybackTime.ToString("F2")+" s  (speed 1.0)");
            if(e.Phase==SessionPhase.TrialBaseline)GUILayout.Label("Remain still; partner hidden: "+e.BaselineElapsed.ToString("F1")+" / 3 s");
            if(e.Phase==SessionPhase.Countdown)GUILayout.Label("Countdown — prepare to follow: "+e.CountdownRemaining.ToString("F1")+" s");
        }
        private void SelectRecording(string path,AppConfig c)
        {
            var r=Recording.Load(path);var p=new Playback(r,c.vertices);recordingPath=path;clipStart="0";clipEnd=p.Duration.ToString("R",CultureInfo.InvariantCulture);
        }
        private void Display(AppConfig c,SessionEngine e)
        {
            if(!e.Busy && GUILayout.Button("Self-only display preview"))app.Run(e.Preview);
            bool linked=GUILayout.Toggle(c.display.linked,"Link both sides (visibility only)");if(linked!=c.display.linked)e.ChangeDisplay(s=>s.Link(linked,app.selectedOther));
            app.selectedOther=GUILayout.Toolbar(app.selectedOther?1:0,new[]{"Self","Partner"})==1;bool other=app.selectedOther;var side=c.display.Side(other);
            bool enabled=GUILayout.Toggle(side.enabled,"Enable selected side (RMB + O)");if(enabled!=side.enabled)e.ChangeDisplay(s=>s.SetSide(other,enabled));
            GUILayout.BeginHorizontal();
            for(int p=0;p<4;p++){int index=p;if(GUILayout.Button(DisplayState.PresetNames[p]))e.ChangeDisplay(s=>s.Preset(index,other));}GUILayout.EndHorizontal();
            GUILayout.Label("Stereo-robustness pilot presets (RMB + 5 … 9), applied to the selected side");
            for(int p=4;p<DisplayState.PresetCount;p++){int index=p;if(GUILayout.Button(DisplayState.PresetNames[p]))e.ChangeDisplay(s=>s.Preset(index,other));}
            GUILayout.Label("Vertices (RMB + H / J / K / N / B)");
            for(int i=0;i<5;i++){int index=i;bool v=GUILayout.Toggle(side.vertices[i],DisplayState.VertexNames[i]);if(v!=side.vertices[i])e.ChangeDisplay(s=>s.Set(other,DisplayElement.Vertex,index,v));}
            GUILayout.Label("Edges (RMB + F1 … F10)  |  Midpoint markers (RMB + Shift + F1 … F10)");
            for(int i=0;i<10;i++)
            {
                int index=i;GUILayout.BeginHorizontal();
                bool v=GUILayout.Toggle(side.edges[i],DisplayState.EdgeName(i));if(v!=side.edges[i])e.ChangeDisplay(s=>s.Set(other,DisplayElement.Edge,index,v));
                bool m=GUILayout.Toggle(side.midpoints[i],"midpoint",GUILayout.Width(90));if(m!=side.midpoints[i])e.ChangeDisplay(s=>s.Set(other,DisplayElement.Midpoint,index,m));
                GUILayout.EndHorizontal();
            }
            GUILayout.Label("Midpoint lines: join the midpoints of two neighbouring perimeter edges (RMB + Ctrl + F1 … F5)");
            for(int i=0;i<DisplayState.MidlineCount;i++)
            {
                int index=i;var pair=DisplayState.Midline(i);
                bool v=GUILayout.Toggle(side.midlines[i],"mid("+DisplayState.EdgeName(pair.edgeA)+")  –  mid("+DisplayState.EdgeName(pair.edgeB)+")");
                if(v!=side.midlines[i])e.ChangeDisplay(s=>s.Set(other,DisplayElement.Midline,index,v));
            }
            Color color=ColorSliders(other?"Partner RGB":"Self RGB",other?c.appearance.otherColor:c.appearance.selfColor);
            if(color!=(other?c.appearance.otherColor:c.appearance.selfColor))e.ChangeColor(other,color);
            Color midpointColor=ColorSliders(other?"Partner midpoint RGB":"Self midpoint RGB",other?c.appearance.otherMidpointColor:c.appearance.selfMidpointColor);
            if(midpointColor!=(other?c.appearance.otherMidpointColor:c.appearance.selfMidpointColor))e.ChangeMidpointColor(other,midpointColor);
            // Background is fixed throughout a session; only display visibility and colors vary live.
            GUI.enabled=!e.Busy;string before=JsonUtility.ToJson(c.appearance);
            c.appearance.sphereDiameter=Number("Sphere diameter (m)",c.appearance.sphereDiameter);c.appearance.edgeWidth=Number("Edge width (m)",c.appearance.edgeWidth);
            c.appearance.midpointDiameter=Number("Midpoint marker diameter (m)",c.appearance.midpointDiameter);
#if UNITY_EDITOR
            c.mockEyeSeparation=Mathf.Max(0,Number("Mock eye separation (m, editor mock only)",c.mockEyeSeparation));
#endif
            c.appearance.floorColor=ColorSliders("Floor RGB",c.appearance.floorColor);c.appearance.gridColor=ColorSliders("Grid RGB",c.appearance.gridColor);c.appearance.skyColor=ColorSliders("Sky RGB",c.appearance.skyColor);
            c.appearance.gridSpacing=Number("Grid spacing (m)",c.appearance.gridSpacing);c.appearance.gridWidth=Number("Grid width (m)",c.appearance.gridWidth);c.appearance.floorSize=Number("Floor size (m)",c.appearance.floorSize);
            if(before!=JsonUtility.ToJson(c.appearance))app.Run(()=>{app.ApplyAppearance();e.AppearanceChanged();});GUI.enabled=true;
            presetName=Text("Custom preset name",presetName);presetPath=Text("Presets JSON",presetPath);
            GUILayout.BeginHorizontal();if(GUILayout.Button("Save preset"))app.Run(()=>
            {
                var list=customPresets.presets.ToList();list.RemoveAll(p=>p.name==presetName);list.Add(new DisplayPreset{name=presetName,state=JsonCopy.Of(c.display),appearance=JsonCopy.Of(c.appearance)});customPresets.presets=list.ToArray();File.WriteAllText(presetPath,JsonUtility.ToJson(customPresets,true));
            });
            if(GUILayout.Button("Load presets"))app.Run(()=>
            {
                var loaded=JsonUtility.FromJson<PresetCollection>(File.ReadAllText(presetPath));
                if(loaded?.presets==null)throw new ArgumentException("Invalid preset collection.");
                foreach(var p in loaded.presets){if(p==null)throw new ArgumentException("Null preset.");new AppConfig{display=p.state,appearance=p.appearance}.ValidateSettings();}
                customPresets=loaded;
            });GUILayout.EndHorizontal();
            foreach(var preset in customPresets.presets)if(GUILayout.Button("Apply "+preset.name))app.Run(()=>
            {
                e.ChangeDisplay(s=>{s.self=JsonCopy.Of(preset.state.self);s.other=JsonCopy.Of(preset.state.other);s.linked=preset.state.linked;s.revision++;});
                e.ChangeColor(false,preset.appearance.selfColor);e.ChangeColor(true,preset.appearance.otherColor);
                e.ChangeMidpointColor(false,preset.appearance.selfMidpointColor);e.ChangeMidpointColor(true,preset.appearance.otherMidpointColor);
            });
            GUILayout.Label("Keyboard: hold RMB. 1–4 presets; 5–9 pilot presets; Tab selects side; T links sides. Mock camera: RMB + WASD/QE, mouse look.");
        }
        private void Diagnostics(AppConfig c,SessionEngine e)
        {
            GUILayout.Label("Hardware checks are NOT automatically considered verified. Raw diagnostics can be captured before convention/registration approval.");
            GUI.enabled=!e.Busy;if(GUILayout.Button("Start diagnostic raw capture"))app.Run(e.BeginDiagnostics);GUI.enabled=true;
            if(e.Latest!=null)
            {
                GUILayout.Label("frame="+e.Latest.index+" tp_ms="+e.Latest.tpMs+" callback thread="+e.Latest.callbackThreadId+" contact="+e.Latest.staticIndex);
                GUILayout.Label("Pelvis "+e.Latest.trans.ToString("F4"));
                for(int j=0;j<24;j++){int i=j*4;GUILayout.Label(j+": "+e.Latest.q[i].ToString("F4")+", "+e.Latest.q[i+1].ToString("F4")+", "+e.Latest.q[i+2].ToString("F4")+", "+e.Latest.q[i+3].ToString("F4"));}
            }
            GUILayout.Label("Check T pose, one bent arm, forward/right/up signs, floor height, both registration axes, reset settings, 10-minute head drift, sensor/HMD interference, AI/IK timing, buffer, display intervals. Record results in docs/fullbody_follow_spec.md §10.");
        }
        private static string Text(string label,string value){GUILayout.Label(label);return GUILayout.TextField(value??"");}
        private float Number(string label,float value)
        {
            if(!GUI.enabled){Text(label,value.ToString("R",CultureInfo.InvariantCulture));return value;}
            if(!edits.TryGetValue(label,out string text))text=value.ToString("R",CultureInfo.InvariantCulture);
            text=Text(label,text);edits[label]=text;
            return float.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out float parsed)&&float.IsFinite(parsed)?parsed:value;
        }
        private Vector3 Vector(string label,Vector3 value)=>new Vector3(Number(label+" X",value.x),Number(label+" Y",value.y),Number(label+" Z",value.z));
        private static Color ColorSliders(string label,Color color)
        {
            GUILayout.Label(label);color.r=GUILayout.HorizontalSlider(color.r,0,1);color.g=GUILayout.HorizontalSlider(color.g,0,1);color.b=GUILayout.HorizontalSlider(color.b,0,1);color.a=1;return color;
        }
        private static float Parse(string text)=>float.Parse(text,CultureInfo.InvariantCulture);
    }
}
