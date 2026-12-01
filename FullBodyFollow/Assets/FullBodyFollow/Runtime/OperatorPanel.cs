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
        // The 22 lengths that make the skeleton. The two caliper values of the contact calibration are entered in step 5 instead.
        private static readonly FieldInfo[] measurementFields=typeof(BodyMeasurements).GetFields().Where(f=>f.FieldType==typeof(float) && f.Name!="handThickness" && f.Name!="ankleBreadth").ToArray();
        private bool showLandmarks;
        private string landmarkPath="";
        private string clientFolder=RebocapClientFiles.DefaultFolder;
        private static readonly string[] TabNames={"Setup","Record","Follow","Display","Check"};
        private static readonly string[] RegistrationAxes={"-xyz","-xy-z"};
        private readonly System.Collections.Generic.Dictionary<string,bool> folds=new System.Collections.Generic.Dictionary<string,bool>();
        private GUISkin skin;
        private GUIStyle tabOff,tabOn,pane,heading,step,fold,status,big;
        private Texture2D accent,shade;
        private bool contactSolo;
        private string copied="";
        private float copiedUntil;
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
            ("handThickness","Caliper, for the contact calibration (0 = not measured): hand thickness, back of the hand to the palm at the base joint of the middle finger"),
            ("ankleBreadth","Caliper, for the contact calibration (0 = not measured): ankle breadth, inner to outer ankle bone"),
        };
        private void Start()
        {
            configPath=Path.Combine(app.DataRoot,"config.json");bodyPath=Path.Combine(app.DataRoot,"body.json");presetPath=Path.Combine(app.DataRoot,"presets.json");landmarkPath=Path.Combine(app.DataRoot,"landmarks.json");
        }
        private static Texture2D Fill(Color color)
        {
            var texture=new Texture2D(1,1){hideFlags=HideFlags.HideAndDontSave};texture.SetPixel(0,0,color);texture.Apply();return texture;
        }
        private void EnsureStyles()
        {
            if(skin!=null && accent!=null)return;
            skin=Instantiate(GUI.skin);skin.hideFlags=HideFlags.HideAndDontSave;
            // Wrapping lets every control shrink to the panel width, so nothing is pushed outside the panel.
            skin.label.wordWrap=true;skin.button.wordWrap=true;skin.toggle.wordWrap=true;skin.label.richText=false;
            // The chosen segment of a selector (input kind, side, convention) is shown in the accent colour.
            var chosen=new Color(.45f,.8f,1f);skin.button.onNormal.textColor=chosen;skin.button.onHover.textColor=chosen;skin.button.onActive.textColor=chosen;
            accent=Fill(new Color(.35f,.68f,1f));shade=Fill(new Color(0,0,0,.6f));big=null;
            pane=new GUIStyle{padding=new RectOffset(6,2,6,6)};pane.normal.background=Fill(new Color(.19f,.19f,.19f,.96f));
            // Tabs: flat, joined to the pane below, with an accent line on the selected one. Buttons keep the default look.
            tabOff=new GUIStyle(skin.label){alignment=TextAnchor.MiddleCenter,fixedHeight=30,wordWrap=false,stretchWidth=true,margin=new RectOffset(0,2,6,0),padding=new RectOffset(4,4,4,4)};
            tabOff.normal.background=Fill(new Color(.07f,.07f,.07f,.85f));tabOff.normal.textColor=new Color(.7f,.7f,.7f);
            tabOff.hover.background=Fill(new Color(.13f,.13f,.13f,.9f));tabOff.hover.textColor=Color.white;
            tabOn=new GUIStyle(tabOff){fontStyle=FontStyle.Bold};
            tabOn.normal.background=pane.normal.background;tabOn.hover.background=pane.normal.background;tabOn.normal.textColor=Color.white;tabOn.hover.textColor=Color.white;
            heading=new GUIStyle(skin.label){fontStyle=FontStyle.Bold,fontSize=14,margin=new RectOffset(4,4,6,4)};
            step=new GUIStyle(skin.label){fontStyle=FontStyle.Bold,margin=new RectOffset(4,4,12,2)};step.normal.textColor=new Color(.62f,.82f,1f);
            fold=new GUIStyle(skin.label){fontStyle=FontStyle.Bold,wordWrap=true,padding=new RectOffset(8,8,5,5),margin=new RectOffset(4,4,6,2)};
            fold.normal.background=Fill(new Color(.3f,.3f,.3f,.9f));fold.hover.background=Fill(new Color(.38f,.38f,.38f,.9f));fold.hover.textColor=Color.white;
            status=new GUIStyle(skin.label){richText=true};
        }
        private void OnGUI()
        {
            if(app==null || app.Engine==null)return;
            EnsureStyles();var previousSkin=GUI.skin;GUI.skin=skin;
            float width=Mathf.Min(480,Screen.width*.48f);
            if(app.Mirror!=null)GUI.DrawTexture(new Rect(width+12,48,Screen.width-width-24,Screen.height-100),app.Mirror,ScaleMode.ScaleToFit,false);
            GUI.Label(new Rect(width+12,12,Screen.width-width-24,30),"HMD viewpoint / operator mirror (controls are desktop only)");
            ContactOverlay(app.Engine,new Rect(width+12,48,Screen.width-width-24,Screen.height-100));
            var area=new Rect(8,8,width-16,Screen.height-16);
            GUILayout.BeginArea(area,skin.box);
            var e=app.Engine;var c=app.config;
            Header(e);
            GUILayout.BeginHorizontal();
            for(int i=0;i<TabNames.Length;i++)
            {
                if(GUILayout.Button(TabNames[i],tab==i?tabOn:tabOff) && tab!=i){tab=i;scroll=Vector2.zero;}
                if(tab==i && Event.current.type==EventType.Repaint){var r=GUILayoutUtility.GetLastRect();GUI.DrawTexture(new Rect(r.x,r.y,r.width,3),accent);}
            }
            GUILayout.EndHorizontal();
            // The content column has a fixed width that fits inside the pane next to the vertical scrollbar; there is no horizontal scrolling.
            float column=area.width-skin.box.padding.horizontal-skin.verticalScrollbar.fixedWidth-pane.padding.horizontal-10;
            scroll=GUILayout.BeginScrollView(scroll,false,true,GUIStyle.none,skin.verticalScrollbar,pane);
            GUILayout.BeginVertical(GUILayout.Width(column));
            if(tab==0)Setup(c,e);if(tab==1)Record(c,e);if(tab==2)Follow(c,e);if(tab==3)Display(c,e);if(tab==4)Diagnostics(c,e);
            GUI.enabled=true;
            GUILayout.EndVertical();
            GUILayout.EndScrollView();
            PathRow("Output folder",app.DataRoot);
            if(!string.IsNullOrEmpty(e.LastSavedDirectory))PathRow("Last session",e.LastSavedDirectory);
            GUILayout.EndArea();GUI.skin=previousSkin;
        }
        private void Header(SessionEngine e)
        {
            bool connected=e.Source?.Connected==true;
            GUILayout.Label("Full Body Follow  |  phase: "+e.Phase,heading);
            GUILayout.Label("Input: "+(connected?"<color=#7CE38B>connected</color>":"<color=#FFB060>disconnected</color>")+" / "+e.ReceiveHz.ToString("F1")+" Hz  |  Render "+(1/Mathf.Max(.0001f,Time.unscaledDeltaTime)).ToString("F1")+" Hz",status);
            GUILayout.Label(app.head.Status+"  | Head delta "+e.HeadDelta.magnitude.ToString("F3")+" m  | yaw "+(float.IsNaN(e.HeadYawDelta)?"—":e.HeadYawDelta.ToString("F1")+"°"));
            if(e.HeadWarning)GUILayout.Label("WARNING: head/HMD difference exceeds threshold");
            if(!string.IsNullOrEmpty(e.Warning))GUILayout.Label(e.Warning);
            if(!string.IsNullOrEmpty(app.Error)){GUI.color=Color.yellow;GUILayout.Label(app.Error);GUI.color=Color.white;}
            if(e.Busy)
            {
                GUI.backgroundColor=new Color(1f,.45f,.4f);
                if(GUILayout.Button(e.Active?"STOP AND SAVE  (RMB + Space)":"CANCEL ALIGNMENT  (RMB + Space)",GUILayout.Height(30)))app.Run(app.Stop);
                GUI.backgroundColor=Color.white;
            }
        }
        // A read-only path with a button that puts it on the clipboard and one that opens the folder.
        private void PathRow(string label,string path)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label,GUILayout.Width(88));
            GUILayout.TextField(path,GUILayout.MinWidth(40));
            bool justCopied=copied==path && Time.unscaledTime<copiedUntil;
            if(GUILayout.Button(justCopied?"Copied":"Copy",GUILayout.Width(62))){GUIUtility.systemCopyBuffer=path;copied=path;copiedUntil=Time.unscaledTime+1.5f;}
            if(GUILayout.Button("Open",GUILayout.Width(52)))app.Run(()=>Application.OpenURL(new Uri(path).AbsoluteUri));
            GUILayout.EndHorizontal();
        }
        private bool Fold(string key,string title)
        {
            bool open=folds.TryGetValue(key,out bool value)&&value;bool enabled=GUI.enabled;GUI.enabled=true;
            if(GUILayout.Button((open?"[-]  ":"[+]  ")+title,fold))open=!open;
            GUI.enabled=enabled;folds[key]=open;return open;
        }
        private void Setup(AppConfig c,SessionEngine e)
        {
            // idle: nothing is being recorded or aligned. offline: also not connected (input, body and interpretation are fixed while connected).
            bool idle=!e.Busy,offline=idle && e.Source==null;
            GUILayout.Label("Each session: work from 1 to 7",heading);

            GUILayout.Label("1  Settings",step);GUI.enabled=idle;
            configPath=Text("Settings JSON",configPath);
            GUILayout.BeginHorizontal();if(GUILayout.Button("Load settings"))app.Run(()=>{app.LoadConfig(configPath);edits.Clear();});if(GUILayout.Button("Save settings"))app.Run(()=>app.SaveConfig(configPath));GUILayout.EndHorizontal();

            GUI.enabled=true;GUILayout.Label("2  Body  (while disconnected)",step);GUI.enabled=offline;
            if(c.skeleton.measurements.landmarks==null)c.skeleton.measurements.landmarks=new LandmarkMeasurements();
            landmarkPath=Text("Landmarks JSON (exported by Tools/body_measure.html)",landmarkPath);
            GUILayout.BeginHorizontal();
#if UNITY_EDITOR
            if(GUILayout.Button("Browse…",GUILayout.Width(90))){string picked=UnityEditor.EditorUtility.OpenFilePanel("Landmarks JSON",Path.GetDirectoryName(landmarkPath),"json");if(!string.IsNullOrEmpty(picked))landmarkPath=picked;}
#endif
            if(GUILayout.Button("Import landmarks JSON"))app.Run(()=>{c.skeleton=Skeleton.FromMeasurements(LandmarkFile.Parse(File.ReadAllText(landmarkPath)).ToBodyMeasurements());edits.Clear();});
            GUILayout.EndHorizontal();
            GUI.enabled=true;GUILayout.Label(c.skeleton.mockOnly?"Skeleton: MOCK — not for human measurements":"Skeleton: measured / loaded");

            GUILayout.Label("3  Input",step);GUI.enabled=offline;
#if UNITY_EDITOR
            c.input=(InputKind)GUILayout.Toolbar((int)c.input,new[]{"REBOCAP","Synthetic","File"});
#endif
            if(c.input==InputKind.Synthetic)c.motion=(MotionKind)GUILayout.Toolbar((int)c.motion,new[]{"T pose","Sine","Stepping"});
            if(c.input==InputKind.File)c.replayDirectory=Text("Input directory (a recordings/, diagnostics/ or contacts/ folder)",c.replayDirectory);
            GUI.enabled=idle;
            if(e.Source==null)
            {
                GUI.backgroundColor=new Color(.55f,.8f,1f);
                if(GUILayout.Button("Connect input",GUILayout.Height(30)))app.Run(app.Connect);
                GUI.backgroundColor=Color.white;
            }
            else if(GUILayout.Button("Disconnect input",GUILayout.Height(30)))app.Run(()=>{e.Disconnect();edits.Clear();});

            GUI.enabled=true;GUILayout.Label("4  REBOCAP client settings",step);GUI.enabled=idle;
            if(GUILayout.Button("Read REBOCAP client settings"))app.Run(()=>{RebocapClientFiles.ApplyFolder(c.client,clientFolder,c.port);edits.Clear();folds["client"]=true;});
            if(Fold("client","Client checklist values (compare with the client by eye)"))
            {
                clientFolder=Text("REBOCAP client data folder",clientFolder);
                if(!string.IsNullOrEmpty(c.client.sourceNote))GUILayout.Label(c.client.sourceNote);
                c.client.sixAxis=GUILayout.Toggle(c.client.sixAxis,"6-axis mode");c.client.antiMagnetic=GUILayout.Toggle(c.client.antiMagnetic,"Anti-magnetic mode");
                c.client.magneticTolerance=Number("Magnetic tolerance",c.client.magneticTolerance);
                c.client.aiEngine=GUILayout.Toggle(c.client.aiEngine,"AI contact engine");c.client.groundIk=GUILayout.Toggle(c.client.groundIk,"Ground IK");
                c.client.autoReset=GUILayout.Toggle(c.client.autoReset,"Automatic origin reset (must be OFF)");c.client.doubleTapReset=GUILayout.Toggle(c.client.doubleTapReset,"Chest double-tap reset (must be OFF)");
                c.client.bufferMs=Number("PC buffer (ms)",c.client.bufferMs);c.client.magneticCalibrationUtc=Text("Magnetic calibration date/time",c.client.magneticCalibrationUtc);
            }
            c.client.confirmed=GUILayout.Toggle(c.client.confirmed,"I checked these values in PC mode");

            GUI.enabled=true;GUILayout.Label("5  Contact calibration (optional): "+ContactState(c,e),step);
            ContactPanel(c,e,idle);

            GUI.enabled=true;GUILayout.Label("6  Skeleton registration: "+(e.Registered?"done":"required"),step);GUI.enabled=idle;
            // The axes must be chosen explicitly (no default) until the choice is verified on hardware; the SDK's comment names "-xyz" for Unity.
            int axes=Array.IndexOf(RegistrationAxes,c.registrationAxes);
            int pickedAxes=GUILayout.Toolbar(axes,new[]{"axes  -xyz  (SDK note: Unity)","axes  -xy-z"});
            if(pickedAxes>=0 && pickedAxes!=axes)c.registrationAxes=RegistrationAxes[pickedAxes];
            if(axes<0)GUILayout.Label("Choose the registration axes above, then register.");
            if(GUILayout.Button("Register measured skeleton + 12 foot contacts"))app.Run(app.RegisterSkeleton);

            GUI.enabled=true;GUILayout.Label("7  Room alignment: "+(e.Aligned?e.AlignmentMethod:"required"),step);GUI.enabled=idle;
            if(GUILayout.Button("Align to HMD: face forward, remain still 3 s"))app.Run(()=>e.BeginAlignment(app.head.TrackingValid));
            if(Fold("manual","Manual alignment (performer without HMD)"))
            {
                manualX=Text("Manual room X (m)",manualX);manualZ=Text("Manual room Z (m)",manualZ);manualYaw=Text("Manual yaw (degrees)",manualYaw);
                if(GUILayout.Button("Apply manual alignment"))app.Run(()=>e.SetManualAlignment(new RoomTransform{translation=new Vector3(Parse(manualX),0,Parse(manualZ)),yawDegrees=Parse(manualYaw)}));
            }

            GUI.enabled=true;GUILayout.Space(14);GUILayout.Label("Changed rarely",heading);
            if(Fold("verify","Hardware verification (first time on a device)"))
            {
                GUI.enabled=idle;
                c.registrationVerified=GUILayout.Toggle(c.registrationVerified,"Registration axes and effect verified on hardware");
                c.convention.hardwareVerified=GUILayout.Toggle(c.convention.hardwareVerified,"Quaternion order, rotation space and axes verified on hardware");
                c.convention.verificationNote=Text("Hardware verification notes",c.convention.verificationNote);
            }
            GUI.enabled=true;
            if(Fold("connection","Connection and rotation convention  (while disconnected)"))
            {
                GUI.enabled=offline;
                float port=Number("WebSocket port",c.port);if(port>=1 && port<=65535)c.port=(uint)port;
                c.sdkUid=(long)Number("SDK connection id (0 is used by the client's 3D view)",c.sdkUid);
                c.convention.order=(QuaternionOrder)GUILayout.Toolbar((int)c.convention.order,new[]{"x y z w","w x y z"});
                c.convention.rotationSpace=(RotationSpace)GUILayout.Toolbar((int)c.convention.rotationSpace,new[]{"Local rotations","Global rotations"});
            }
            GUI.enabled=true;
            if(Fold("vertices","Vertices, offsets and thresholds  (while disconnected)"))
            {
                GUI.enabled=offline;
                c.vertices.useWrists=GUILayout.Toggle(c.vertices.useWrists,"Use Wrists (off = Hands)");
                c.vertices.useFootJoints=GUILayout.Toggle(c.vertices.useFootJoints,"Use Foot joints (off = Ankles)");
                c.vertices.headOffsetSpace=(HeadOffsetSpace)GUILayout.Toolbar((int)c.vertices.headOffsetSpace,new[]{"Gravity offset","Head local offset"});
                c.vertices.headOffset=Vector("Head vertex offset",c.vertices.headOffset);c.eyeOffset=Vector("Head-to-eye local offset",c.eyeOffset);
                c.discontinuityThreshold=Number("Jump threshold (m)",c.discontinuityThreshold);c.headWarningThreshold=Number("Head warning (m)",c.headWarningThreshold);
            }
            GUI.enabled=true;
            if(Fold("body","Body measurements by hand  (while disconnected)"))
            {
                GUI.enabled=offline;
                GUILayout.Label("Body measurements: metres; every interval must be measured.");
                bodyPath=Text("Skeleton JSON",bodyPath);
                GUILayout.BeginHorizontal();
                if(GUILayout.Button("Load skeleton"))app.Run(()=>{var s=JsonUtility.FromJson<Skeleton>(File.ReadAllText(bodyPath));s.Validate();c.skeleton=s;edits.Clear();});
                if(GUILayout.Button("Save skeleton"))app.Run(()=>File.WriteAllText(bodyPath,JsonUtility.ToJson(c.skeleton,true)));
                GUILayout.EndHorizontal();
                showLandmarks=GUILayout.Toggle(showLandmarks,"Enter surface landmarks here (fills the 22 fields below)");
                if(showLandmarks)
                {
                    var landmarks=c.skeleton.measurements.landmarks;
                    GUILayout.Label("Stand upright against a wall, barefoot. Heights are from the floor to the landmark, in metres. Lengths are taken with a tape in T pose, on one side. See docs/fullbody_follow_spec.md §2.4.1.");
                    foreach(var (name,label) in LandmarkLabels){var field=typeof(LandmarkMeasurements).GetField(name);field.SetValue(landmarks,Number(label,(float)field.GetValue(landmarks)));}
                    GUILayout.Label("Fixed conventions: spine = (D - C) in 4 equal parts; hipDrop = 0; shoulderRise = 0. The two caliper values do not enter the 22 fields.");
                    if(GUILayout.Button("Compute the 22 fields and build 24 offsets"))app.Run(()=>{c.skeleton=Skeleton.FromMeasurements(landmarks.ToBodyMeasurements());edits.Clear();});
                }
                foreach(var field in measurementFields)field.SetValue(c.skeleton.measurements,Number(field.Name,(float)field.GetValue(c.skeleton.measurements)));
                c.skeleton.measurements.provenance=Text("Measurement record / source",c.skeleton.measurements.provenance);
                if(GUILayout.Button("Build 24 offsets from these measurements"))app.Run(()=>c.skeleton=Skeleton.FromMeasurements(c.skeleton.measurements));
            }
            GUI.enabled=true;
        }
        private static string Cm(float metres)=>metres<0?"—":(metres*100).ToString("F1");
        private static string ContactState(AppConfig c,SessionEngine e)
        {
            if(e.Phase==SessionPhase.Contacts)return "running";
            var applied=c.skeleton.measurements.contactAdjustment;
            if(applied!=null && applied.applied)return "applied ("+applied.contacts+" contacts, gap "+Cm(applied.rmsBefore)+" → "+Cm(applied.rmsAfter)+" cm)";
            return e.Contacts!=null && e.Contacts.Closed?"saved, not applied":"not done";
        }
        // Contact calibration (spec §2.4.2): the person brings two body points together; the lengths are estimated from the gaps.
        private void ContactPanel(AppConfig c,SessionEngine e,bool idle)
        {
            var m=c.skeleton.measurements;var session=e.Contacts;
            if(e.Phase!=SessionPhase.Contacts)
            {
                GUI.enabled=idle;
                m.handThickness=Number("Hand thickness: back of the hand to the palm at the base joint of the middle finger, caliper (m)",m.handThickness);
                m.ankleBreadth=Number("Ankle breadth: inner to outer ankle bone, caliper (m)",m.ankleBreadth);
                contactSolo=GUILayout.Toggle(contactSolo,"Solo: capture by itself when the pose is held still (with sounds)");
                if(GUILayout.Button("Start contact calibration"))app.Run(()=>e.BeginContacts(contactSolo));
                if(session!=null && session.Closed)
                {
                    ContactTable(e,session,false);
                    GUILayout.BeginHorizontal();
                    if(GUILayout.Button("Apply the estimated lengths"))app.Run(()=>{e.ApplyContacts();edits.Clear();});
                    GUI.enabled=idle && m.contactAdjustment!=null && m.contactAdjustment.applied;
                    if(GUILayout.Button("Back to the measured lengths"))app.Run(()=>{e.RevertContacts();edits.Clear();});
                    GUILayout.EndHorizontal();
                    GUI.enabled=true;GUILayout.Label("Applying or reverting changes the skeleton: do steps 6 and 7 again afterwards.");
                }
                else if(m.contactAdjustment!=null && m.contactAdjustment.applied)
                {
                    if(GUILayout.Button("Back to the measured lengths"))app.Run(()=>{e.RevertContacts();edits.Clear();});
                }
                GUI.enabled=true;return;
            }
            GUI.enabled=true;
            if(session.Finished)GUILayout.Label(session.Prompt);
            else
            {
                var open=ContactSession.Steps[session.Index];
                GUILayout.Label((session.Index+1)+" / "+ContactSession.Steps.Length+"  "+open.label,heading);
                GUILayout.Label(session.Prompt+"   |   gap now "+Cm(session.Live.magnitude)+" cm  (x "+(session.Live.x*100).ToString("F1")+", y "+(session.Live.y*100).ToString("F1")+", z "+(session.Live.z*100).ToString("F1")+")");
                GUILayout.BeginHorizontal();
                GUI.backgroundColor=new Color(.55f,.8f,1f);
                if(GUILayout.Button("Capture  (RMB + C)",GUILayout.Height(30)))app.Run(e.CaptureContact);
                GUI.backgroundColor=Color.white;
                if(GUILayout.Button("Skip  (RMB + X)",GUILayout.Height(30)))app.Run(e.SkipContact);
                if(GUILayout.Button("Back  (RMB + Z)",GUILayout.Height(30)))app.Run(e.BackContact);
                GUILayout.EndHorizontal();
            }
            ContactTable(e,session,true);
            GUILayout.Label("When the table looks right, press STOP AND SAVE at the top; the estimate can then be applied here.");
        }
        private void ContactTable(SessionEngine e,ContactSession session,bool live)
        {
            GUILayout.Label("Gap between the two points, cm: measured lengths → estimated lengths (predicted without this contact)");
            for(int i=0;i<ContactSession.Steps.Length;i++)
            {
                int index=i;var sample=session.Samples[i];
                GUILayout.BeginHorizontal();
                string state=session.Status[i]==ContactStatus.Skipped?"skipped":sample==null?(live && session.Index==i?"open":"—"):Cm(sample.before.magnitude)+" → "+Cm(sample.after.magnitude)+" ("+Cm(sample.leaveOneOut)+")";
                GUILayout.Label((i+1)+"  "+ContactSession.Steps[i].id+":  "+state);
                if(live)
                {
                    if(sample!=null){bool used=GUILayout.Toggle(sample.used,"use",GUILayout.Width(48));if(used!=sample.used)app.Run(()=>e.UseContact(index,used));}
                    if(session.Status[i]!=ContactStatus.Pending && GUILayout.Button("redo",GUILayout.Width(52)))app.Run(()=>e.ReopenContact(index));
                }
                else if(sample!=null && !sample.used)GUILayout.Label("not used",GUILayout.Width(64));
                GUILayout.EndHorizontal();
            }
            if(!string.IsNullOrEmpty(session.FitError)){GUI.color=Color.yellow;GUILayout.Label("Estimate failed: "+session.FitError);GUI.color=Color.white;}
            var fit=session.Fit;if(fit==null)return;
            GUILayout.Label("Lengths, m: measured → estimated (± standard error; share decided by the contacts)");
            foreach(var p in fit.parameters)
                GUILayout.Label(p.name+":  "+p.measured.ToString("F3")+" → "+p.estimated.ToString("F3")+"  (± "+(p.standardError<0?"—":p.standardError.ToString("F3"))+";  "+(p.determined*100).ToString("F0")+"%)");
            GUILayout.Label("Gap RMS over "+fit.contacts+" contacts, cm:  "+Cm(fit.rmsBefore)+" → "+Cm(fit.rmsAfter)+"   (predicted without each contact: "+Cm(fit.rmsLeaveOneOut)+")");
            GUI.color=Color.yellow;foreach(string warning in fit.warnings)GUILayout.Label(warning);GUI.color=Color.white;
        }
        // In solo mode the person stands away from the desk: the open step and its state are drawn large over the mirror.
        private void ContactOverlay(SessionEngine e,Rect area)
        {
            var session=e.Contacts;
            if(e.Phase!=SessionPhase.Contacts || session==null || !session.Solo)return;
            if(big==null){big=new GUIStyle(skin.label){fontSize=34,fontStyle=FontStyle.Bold,alignment=TextAnchor.UpperCenter,wordWrap=true};big.normal.textColor=Color.white;}
            string text=session.Finished?session.Prompt:(session.Index+1)+" / "+ContactSession.Steps.Length+"\n"+ContactSession.Steps[session.Index].label+"\n\n"+session.Prompt;
            var box=new Rect(area.x,area.y,area.width,Mathf.Min(area.height,330));
            GUI.DrawTexture(box,shade);GUI.Label(new Rect(box.x+12,box.y+10,box.width-24,box.height-20),text,big);
            if(!session.Finished)GUI.DrawTexture(new Rect(box.x,box.yMax-8,box.width*session.HoldProgress,8),accent);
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
            // The state of a transition trial stays at the top, where it is visible without scrolling.
            if(e.Transitions!=null)GUILayout.Label(TransitionStatus(e),heading);
            // Playback: the whole clip in real time, posture transitions with holds in between (docs/posture_transition_spec.md §6),
            // or a sequence of such trials read from a file (docs/trial_sequence_spec.md §5).
            // A click on the selector takes effect after this pass, so that the controls drawn below stay the ones that were laid out.
            var t=c.transition;bool sessionOpen=app.SequenceOpen;int mode=sessionOpen || sequenceMode?2:t.enabled?1:0;
            GUI.enabled=!e.Busy && !sessionOpen;
            int pickedMode=GUILayout.Toolbar(mode,new[]{"Continuous playback","Posture transitions","Sequence"});
            bool mayPick=GUI.enabled;
            if(mode==2)SequencePanel(c,e);else ManualFollow(c,e,mode==1);
            GUI.enabled=true;
            if(mayPick && pickedMode!=mode){sequenceMode=pickedMode==2;if(pickedMode!=2)t.enabled=pickedMode==1;}
            if(e.Phase==SessionPhase.TrialBaseline)GUILayout.Label("Remain still; partner hidden: "+e.BaselineElapsed.ToString("F1")+" / 3 s");
            if(e.Phase==SessionPhase.Countdown)GUILayout.Label("Countdown — prepare to follow: "+e.CountdownRemaining.ToString("F1")+" s");
        }
        private bool sequenceMode;
        private string sequencePath="";
        private int jumpRow=1;
        private static string SequenceStatus(SequenceRunner run)
        {
            switch(run.State)
            {
                case SequenceState.Running:return "Trial running";
                case SequenceState.AutoWait:return "Next trial starts by itself in "+run.AutoRemaining.ToString("F1")+" s";
                case SequenceState.Rest:return "Rest";
                case SequenceState.Finished:return "End of the sequence";
                default:return "Waiting for the operator";
            }
        }
        // A sequence session (docs/trial_sequence_spec.md §5.4). Nothing here is shown to the participant.
        private void SequencePanel(AppConfig c,SessionEngine e)
        {
            var run=app.Sequence;
            if(!app.SequenceOpen)
            {
                GUI.enabled=!e.Busy;
                sequencePath=Text("Sequence file (made with Full Body Follow > Sequences > Build Sequence)",sequencePath);
                GUILayout.BeginHorizontal();
#if UNITY_EDITOR
                if(GUILayout.Button("Browse…",GUILayout.Width(90)))
                {
                    string folder=Path.Combine(app.DataRoot,"sequences");
                    string picked=UnityEditor.EditorUtility.OpenFilePanel("Sequence file",Directory.Exists(folder)?folder:app.DataRoot,"json");
                    if(!string.IsNullOrEmpty(picked))sequencePath=picked;
                }
#endif
                if(GUILayout.Button("Open session"))app.Run(()=>{app.OpenSequence(sequencePath);jumpRow=1;edits.Clear();});
                GUILayout.EndHorizontal();
                c.placement=(PlacementMode)GUILayout.Toolbar((int)c.placement,new[]{"Match starting pose","Keep room coordinates"});
                c.countdownSeconds=Number("Countdown seconds",(float)c.countdownSeconds);
                GUI.enabled=true;
                if(run!=null)GUILayout.Label("Last session: "+run.SessionId);
                return;
            }
            var s=run.Sequence;var row=run.Row;
            GUI.enabled=true;
            GUILayout.Label("Session "+run.SessionId+"\nParticipant "+s.participant_id+"  |  "+s.rows.Count+" rows  |  "+(s.advance=="auto"?"trials start by themselves inside a block ("+s.auto_gap_s.ToString("0.###",CultureInfo.InvariantCulture)+" s apart)":"the operator starts every trial"));
            GUILayout.Label(SequenceStatus(run),heading);
            if(row==null)GUILayout.Label("All "+s.rows.Count+" rows are done.");
            else if(!row.IsTrial())GUILayout.Label("Row "+row.number+" of "+s.rows.Count+"  |  block "+row.block+"  |  rest"+(row.note.Length>0?"\n"+row.note:""));
            else GUILayout.Label("Row "+row.number+" of "+s.rows.Count+"  |  block "+row.block+"  |  "+row.kind+"  |  attempt "+run.NextAttempt(row)+
                "\ncondition "+row.condition+"  |  display "+row.display+
                "\nrecording "+row.recording_id+",  transitions "+row.first+" to "+row.last+",  rate "+row.rate.ToString("0.###",CultureInfo.InvariantCulture)+",  holds "+row.hold_min_s.ToString("0.###",CultureInfo.InvariantCulture)+"–"+row.hold_max_s.ToString("0.###",CultureInfo.InvariantCulture)+" s,  seed "+row.seed+
                ",  about "+run.PlannedSeconds[row.number-1].ToString("F0")+" s"+(row.note.Length>0?"\n"+row.note:""));
            if(!string.IsNullOrEmpty(run.Message)){GUI.color=Color.yellow;GUILayout.Label(run.Message);GUI.color=Color.white;}
            bool idle=!e.Busy && run.State!=SequenceState.Running;
            GUI.enabled=idle && (run.State==SequenceState.Waiting || run.State==SequenceState.AutoWait || run.State==SequenceState.Rest);
            GUI.backgroundColor=new Color(.55f,.8f,1f);
            if(GUILayout.Button(run.State==SequenceState.Rest?"End the rest  (RMB + Enter)":run.State==SequenceState.AutoWait?"Start now  (RMB + Enter)":"Start trial  (RMB + Enter)",GUILayout.Height(30)))
                app.Run(()=>run.Advance(app.Now,app.head.TrackingValid));
            GUI.backgroundColor=Color.white;
            GUI.enabled=idle && run.State==SequenceState.AutoWait;
            if(GUILayout.Button("Wait (cancel the automatic start)"))app.Run(()=>run.HoldAuto(app.Now));
            GUILayout.BeginHorizontal();
            GUI.enabled=idle;
            if(GUILayout.Button("Redo the last trial"))app.Run(()=>run.Redo(app.Now));
            GUI.enabled=idle && row!=null && row.IsTrial();
            if(GUILayout.Button("Skip this row"))app.Run(()=>run.Skip(app.Now));
            GUILayout.EndHorizontal();
            GUI.enabled=idle;
            jumpRow=Whole("Go to row",jumpRow);
            GUILayout.BeginHorizontal();
            if(GUILayout.Button("Go to that row"))app.Run(()=>run.Jump(jumpRow,app.Now));
            if(GUILayout.Button("Close session"))app.Run(app.CloseSequence);
            GUILayout.EndHorizontal();
            GUI.enabled=true;
            GUILayout.Label("Done (newest first)");
            for(int i=run.Attempts.Count-1;i>=0 && i>=run.Attempts.Count-12;i--)
            {
                var a=run.Attempts[i];
                GUILayout.Label("row "+a.row.number+"  "+a.row.condition+(a.attempt>0?"  attempt "+a.attempt:"")+":  "+a.result+(a.attempt>0 && !a.valid?"  INVALID":"")+(a.superseded?"  (run again later)":""));
            }
        }
        private void ManualFollow(AppConfig c,SessionEngine e,bool transitionMode)
        {
            var t=c.transition;
            GUI.enabled=!e.Busy;c.participantId=Text("Participant ID",c.participantId);c.trialIndex=Mathf.Max(1,(int)Number("Trial index",c.trialIndex));
            c.placement=(PlacementMode)GUILayout.Toolbar((int)c.placement,new[]{"Match starting pose","Keep room coordinates"});
            if(GUILayout.Button("Refresh recording list"))app.Run(()=>{string folder=Path.Combine(app.DataRoot,"recordings");recordings=Directory.Exists(folder)?Directory.GetDirectories(folder).OrderByDescending(p=>p).ToArray():Array.Empty<string>();});
            foreach(string path in recordings)if(GUILayout.Button(Path.GetFileName(path)))app.Run(()=>SelectRecording(path,c));
            recordingPath=Text("Recording directory",recordingPath);
            if(GUILayout.Button("Inspect selected recording / set full clip"))app.Run(()=>SelectRecording(recordingPath,c));
            if(!transitionMode){clipStart=Text("Clip start (motion seconds)",clipStart);clipEnd=Text("Clip end (motion seconds)",clipEnd);}
            else
            {
                GUILayout.Label(transitionSummary);
                t.first=Mathf.Max(1,Whole("First transition",t.first));t.last=Mathf.Max(1,Whole("Last transition",t.last));
                t.rate=Number("Playback rate (1 = as recorded)",t.rate);
                t.holdMinSeconds=Number("Added hold, shortest (s)",t.holdMinSeconds);t.holdMaxSeconds=Number("Added hold, longest (s)",t.holdMaxSeconds);
                t.firstHoldExtraSeconds=Number("Extra time added to the first hold (s)",t.firstHoldExtraSeconds);t.finalHoldSeconds=Number("Final hold (s)",t.finalHoldSeconds);
                t.seed=Mathf.Max(-1,Whole("Seed of the holds (-1 = a new one each trial)",t.seed));
            }
            c.countdownSeconds=Number("Countdown seconds",(float)c.countdownSeconds);
            if(GUILayout.Button("Prepare following (3 s hidden-partner baseline)"))app.Run(()=>
            {
                if(!app.head.TrackingValid)throw new InvalidOperationException("Following requires valid HMD/camera tracking.");
                if(transitionMode)e.BeginTransitionFollowing(recordingPath);else e.BeginFollowing(recordingPath,Parse(clipStart),Parse(clipEnd));
            });
            GUI.enabled=true;
            if(e.Transitions==null)GUILayout.Label("Playback: "+e.PlaybackTime.ToString("F2")+" s  (speed 1.0)");
        }
        private static string TransitionStatus(SessionEngine e)
        {
            var plan=e.Transitions;string about="rate "+plan.rate.ToString("F2")+", seed "+plan.seed;
            if(e.Phase!=SessionPhase.Following)return "Transitions "+plan.first+" to "+plan.last+":  "+about+", trial length "+plan.total_s.ToString("F1")+" s";
            var state=e.TransitionState;
            string phase=state.phase==TransitionSchedule.PlayPhase?"playing":(state.phase==TransitionSchedule.FinalPhase?"final hold, ":"hold, ")+state.holdRemaining.ToString("F1")+" s left";
            return "Transition "+state.index+"  ("+(state.order+1)+" of "+plan.Count+"):  "+phase+"\nrecording time "+state.rec.ToString("F2")+" s,  "+about;
        }
        private string transitionSummary="Select a recording to see its saved transitions.";
        private void SelectRecording(string path,AppConfig c)
        {
            var r=Recording.Load(path);var p=new Playback(r,c.vertices);recordingPath=path;clipStart="0";clipEnd=p.Duration.ToString("R",CultureInfo.InvariantCulture);
            // The saved transitions of this recording, if it has been checked (Full Body Follow > Transitions > Check Recording).
            try
            {
                var file=TransitionFile.Load(path);file.RequireMatches(r,c.vertices);
                c.transition.first=1;c.transition.last=Mathf.Max(1,file.transitions.Count);edits.Clear();
                transitionSummary="Saved transitions: "+file.transitions.Count+"  (checked "+file.created_utc+", "+file.warnings.Count+" warning(s))";
            }
            catch(Exception error){transitionSummary="Posture transitions cannot be played from this recording: "+error.Message;}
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
            GUILayout.Label("After STOP AND SAVE, the saved folder appears as \"Last session\" at the bottom of this panel. Copy puts its path on the clipboard; to replay it, paste the path into Setup > 3 Input > File.");
            if(e.Latest!=null)
            {
                GUILayout.Label("frame="+e.Latest.index+" tp_ms="+e.Latest.tpMs+" callback thread="+e.Latest.callbackThreadId+" contact="+e.Latest.staticIndex);
                GUILayout.Label("Pelvis "+e.Latest.trans.ToString("F4"));
                for(int j=0;j<24;j++){int i=j*4;GUILayout.Label(j+": "+e.Latest.q[i].ToString("F4")+", "+e.Latest.q[i+1].ToString("F4")+", "+e.Latest.q[i+2].ToString("F4")+", "+e.Latest.q[i+3].ToString("F4"));}
            }
            GUILayout.Label("Check T pose, one bent arm, forward/right/up signs, floor height, both registration axes, reset settings, 10-minute head drift, sensor/HMD interference, AI/IK timing, buffer, display intervals. Record results in docs/fullbody_follow_spec.md §10.");
        }
        // MinWidth keeps a long value (a path) from widening the panel; the text scrolls inside the field instead.
        private static string Text(string label,string value){GUILayout.Label(label);return GUILayout.TextField(value??"",GUILayout.MinWidth(40));}
        private float Number(string label,float value)
        {
            if(!GUI.enabled){Text(label,value.ToString("R",CultureInfo.InvariantCulture));return value;}
            if(!edits.TryGetValue(label,out string text))text=value.ToString("R",CultureInfo.InvariantCulture);
            text=Text(label,text);edits[label]=text;
            return float.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out float parsed)&&float.IsFinite(parsed)?parsed:value;
        }
        // Whole numbers are parsed as such: a seed must not pass through a float, which cannot hold every integer.
        private int Whole(string label,int value)
        {
            if(!GUI.enabled){Text(label,value.ToString(CultureInfo.InvariantCulture));return value;}
            if(!edits.TryGetValue(label,out string text))text=value.ToString(CultureInfo.InvariantCulture);
            text=Text(label,text);edits[label]=text;
            return int.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out int parsed)?parsed:value;
        }
        private Vector3 Vector(string label,Vector3 value)=>new Vector3(Number(label+" X",value.x),Number(label+" Y",value.y),Number(label+" Z",value.z));
        private static Color ColorSliders(string label,Color color)
        {
            GUILayout.Label(label);color.r=GUILayout.HorizontalSlider(color.r,0,1);color.g=GUILayout.HorizontalSlider(color.g,0,1);color.b=GUILayout.HorizontalSlider(color.b,0,1);color.a=1;return color;
        }
        private static float Parse(string text)=>float.Parse(text,CultureInfo.InvariantCulture);
    }
}
