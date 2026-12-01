using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace FullBodyFollow.Editor
{
    /// <summary>
    /// Checks a recording of posture transitions (docs/posture_transition_spec.md §5): finds the transitions, shows when each part starts
    /// and stops, how far and where it moves, how far apart the hands are and when a part is outside the estimated field of view, and
    /// saves the result next to the recording. Following in transition mode plays only what was saved here.
    /// All figures come from TransitionAnalysis; this window only shows them.
    /// </summary>
    public sealed class TransitionCheckWindow : EditorWindow
    {
        private string recordingPath="",settingsPath="",message="",analyzedPath="",saved="";
        private VertexDefinition vertices=new VertexDefinition();
        private TransitionDetection detection=new TransitionDetection();
        private TransitionView view=new TransitionView();
        private TransitionFile result;
        private MotionTrack track;
        private float[][] speeds;
        private Vector2 scroll;
        private bool showSettings=true;
        private static readonly Color Trace=new Color(.35f,.68f,1f),Moved=new Color(.35f,.68f,1f,.28f),Active=new Color(1,1,1,.07f),HoldLine=new Color(1f,.75f,.3f,.9f),Muted=new Color(1,1,1,.3f);

        [MenuItem("Full Body Follow/Transitions/Check Recording")]
        public static void Open(){Show(null);}
        [MenuItem("Full Body Follow/Transitions/Create Sample Recording")]
        public static void CreateSample()
        {
            string directory=TransitionDemo.Write(Application.persistentDataPath);
            Debug.Log("FullBodyFollow: sample recording with "+TransitionDemo.TransitionCount+" posture transitions written to "+directory);
            Show(directory);
        }
        private static void Show(string recording)
        {
            var window=GetWindow<TransitionCheckWindow>("Transition check");window.minSize=new Vector2(680,520);
            if(recording!=null){window.recordingPath=recording;window.result=null;window.message="";window.saved="";}
            window.Show();
        }
        private void OnEnable()
        {
            if(string.IsNullOrEmpty(settingsPath))settingsPath=Path.Combine(Application.persistentDataPath,"config.json");
            wantsMouseMove=true;
        }
        /// <summary>Loads a recording and analyses it; nothing is written.</summary>
        public static TransitionFile Analyze(string directory,VertexDefinition vertices,TransitionDetection detection,TransitionView view,out MotionTrack track)
        {
            if(string.IsNullOrWhiteSpace(directory) || !File.Exists(Path.Combine(directory,"meta.json")))throw new InvalidDataException("Choose one folder inside recordings/ (the folder that contains meta.json).");
            var recording=Recording.Load(directory);track=MotionTrack.From(recording,vertices);
            return TransitionAnalysis.Analyze(recording,vertices,detection,view);
        }
        private void Run(Action action)
        {
            try{action();}catch(Exception e){message=e.Message;Debug.LogWarning("FullBodyFollow transition check: "+e.Message);}
        }
        private static string F(double v,string format="F2")=>v.ToString(format,CultureInfo.InvariantCulture);
        private void OnGUI()
        {
            scroll=EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.LabelField("Recording",EditorStyles.boldLabel);
            EditorGUILayout.BeginHorizontal();
            recordingPath=EditorGUILayout.TextField("Recording folder",recordingPath);
            if(GUILayout.Button("Browse…",GUILayout.Width(80)))
            {
                string start=Directory.Exists(recordingPath)?recordingPath:Path.Combine(Application.persistentDataPath,"recordings");
                string picked=EditorUtility.OpenFolderPanel("Recording folder",Directory.Exists(start)?start:Application.persistentDataPath,"");
                if(!string.IsNullOrEmpty(picked))recordingPath=picked;
            }
            if(GUILayout.Button("Newest",GUILayout.Width(70)))Run(()=>
            {
                string folder=Path.Combine(Application.persistentDataPath,"recordings");
                var newest=Directory.Exists(folder)?Directory.GetDirectories(folder).OrderByDescending(Directory.GetCreationTimeUtc).FirstOrDefault():null;
                if(newest==null)throw new InvalidOperationException("No recordings in "+folder);
                recordingPath=newest;
            });
            EditorGUILayout.EndHorizontal();

            showSettings=EditorGUILayout.Foldout(showSettings,"Settings (saved with the result)",true);
            if(showSettings)
            {
                EditorGUI.indentLevel++;
                EditorGUILayout.LabelField("Vertex definition — must equal the one used when following",EditorStyles.miniBoldLabel);
                EditorGUILayout.BeginHorizontal();
                settingsPath=EditorGUILayout.TextField("Application settings JSON",settingsPath);
                if(GUILayout.Button("Read vertex definition",GUILayout.Width(150)))Run(()=>
                {
                    var config=JsonUtility.FromJson<AppConfig>(File.ReadAllText(settingsPath));
                    if(config==null || config.vertices==null)throw new InvalidDataException("No vertex definition in "+settingsPath);
                    vertices=config.vertices;message="Vertex definition read from "+settingsPath;
                });
                EditorGUILayout.EndHorizontal();
                vertices.useWrists=EditorGUILayout.Toggle("Use wrists (off = hands)",vertices.useWrists);
                vertices.useFootJoints=EditorGUILayout.Toggle("Use foot joints (off = ankles)",vertices.useFootJoints);
                vertices.headOffsetSpace=(HeadOffsetSpace)EditorGUILayout.EnumPopup("Head offset space",vertices.headOffsetSpace);
                vertices.headOffset=EditorGUILayout.Vector3Field("Head vertex offset (m)",vertices.headOffset);
                EditorGUILayout.LabelField("Detection",EditorStyles.miniBoldLabel);
                detection.speedThreshold=EditorGUILayout.FloatField("Speed threshold (m/s)",detection.speedThreshold);
                detection.speedWindowSeconds=EditorGUILayout.FloatField("Speed window (s)",detection.speedWindowSeconds);
                detection.minMoveSeconds=EditorGUILayout.FloatField("Shortest movement (s)",detection.minMoveSeconds);
                detection.minHoldSeconds=EditorGUILayout.FloatField("Stillness that separates transitions (s)",detection.minHoldSeconds);
                detection.minDisplacement=EditorGUILayout.FloatField("Displacement of a moved part (m)",detection.minDisplacement);
                detection.leadSeconds=EditorGUILayout.FloatField("Hold point before the activity (s)",detection.leadSeconds);
                detection.tailSeconds=EditorGUILayout.FloatField("Final hold point after the activity (s)",detection.tailSeconds);
                detection.shortStaticSeconds=EditorGUILayout.FloatField("Warn when still for less than (s)",detection.shortStaticSeconds);
                detection.longStaticSeconds=EditorGUILayout.FloatField("Warn when still for more than (s)",detection.longStaticSeconds);
                EditorGUILayout.LabelField("Field-of-view estimate (seen from the recorded head)",EditorStyles.miniBoldLabel);
                view.viewHalfHorizontalDeg=EditorGUILayout.FloatField("Half angle, horizontal (°)",view.viewHalfHorizontalDeg);
                view.viewHalfVerticalDeg=EditorGUILayout.FloatField("Half angle, vertical (°)",view.viewHalfVerticalDeg);
                if(GUILayout.Button("Reset detection and view to the defaults",GUILayout.Width(280))){detection=new TransitionDetection();view=new TransitionView();}
                EditorGUI.indentLevel--;
            }
            EditorGUILayout.Space();
            if(GUILayout.Button("Analyze",GUILayout.Height(28)))Run(()=>
            {
                result=null;saved="";
                result=Analyze(recordingPath,vertices,detection,view,out track);analyzedPath=recordingPath;
                speeds=Enumerable.Range(0,TransitionAnalysis.Parts).Select(j=>TransitionAnalysis.Speeds(track.times,track.vertices,j,TransitionAnalysis.Exact(detection.speedWindowSeconds))).ToArray();
                message="";
            });
            if(!string.IsNullOrEmpty(message))EditorGUILayout.HelpBox(message,MessageType.Info);
            if(result!=null)Result();
            EditorGUILayout.EndScrollView();
        }
        private void Result()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Result: "+result.transitions.Count+" transition(s) in "+F(result.duration_s)+" s  ("+track.Count+" frames;  "+result.ignored+" movement(s) too small to count)",EditorStyles.boldLabel);
            foreach(string warning in result.warnings)EditorGUILayout.HelpBox(warning,MessageType.Warning);
            Plot();
            EditorGUILayout.LabelField("Rows: speed of each part (same scale).  Blue band: the part is moving (onset to end).  Grey band: some part is moving.  Orange line: hold point, where the playback is frozen.  Dotted line: speed threshold.",EditorStyles.wordWrappedMiniLabel);
            for(int k=0;k<result.transitions.Count;k++)
            {
                var t=result.transitions[k];double next=k+1<result.transitions.Count?result.transitions[k+1].start_s:result.final_hold_s;
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Transition "+t.index+":  "+string.Join(" + ",t.parts.Where(p=>p.moved).Select(p=>p.name))+"   |   onset "+F(t.onset_s)+" s, end "+F(t.end_s)+" s  ("+F(t.duration_s)+" s)",EditorStyles.boldLabel);
                EditorGUILayout.LabelField("Hold point before "+F(t.start_s)+" s, after "+F(next)+" s   |   still before it for "+F(t.static_before_s)+" s   |   onsets within "+F(t.onset_spread_s,"F3")+" s");
                EditorGUILayout.LabelField("Hands seen from the head: "+F(t.hand_separation_start_deg,"F0")+"° apart before, "+F(t.hand_separation_end_deg,"F0")+"° after   |   head turned "+F(t.head_yaw_change_deg,"+0;-0")+"° sideways, "+F(t.head_pitch_change_deg,"+0;-0")+"° up");
                if(t.hand_direction_angle_deg>=0)
                    EditorGUILayout.LabelField("Both hands moved: "+F(t.hand_direction_angle_deg,"F0")+"° between their two displacements, the longer one "+F(t.hand_distance_ratio)+" times the shorter");
                foreach(var p in t.parts)
                {
                    string viewText=p.name=="head"?"":"   |   view: "+(p.outside_at_start?"OUT":"in")+" → "+(p.outside_at_end?"OUT":"in")+(p.outside.Count==0?"":",  out "+string.Join(", ",p.outside.Select(s=>F(s.from_s)+"–"+F(s.to_s)+" s")));
                    if(p.moved)
                        EditorGUILayout.LabelField("    "+p.name+":  onset "+F(p.onset_s)+" s (+"+F(p.onset_delay_s,"F3")+"),  end "+F(p.end_s)+" s,  "+F(p.distance_m)+" m  (right "+F(p.displacement.x,"+0.00;-0.00")+", up "+F(p.displacement.y,"+0.00;-0.00")+", forward "+F(p.displacement.z,"+0.00;-0.00")+"),  path "+F(p.path_m)+" m,  peak "+F(p.peak_speed_mps)+" m/s,  ends "+F(p.eccentricity_end_deg,"F0")+"° off straight ahead"+viewText,EditorStyles.wordWrappedLabel);
                    else EditorGUILayout.LabelField("    "+p.name+":  not moved ("+F(p.distance_m,"F3")+" m)"+viewText,EditorStyles.wordWrappedMiniLabel);
                }
            }
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Stays outside the estimated field of view (followed across hold points; recording time, without the holds added in playback)",EditorStyles.boldLabel);
            if(result.excursions.Count==0)EditorGUILayout.LabelField("    none");
            foreach(var x in result.excursions)
            {
                string exit=x.exit_s<0?"outside from the first hold point":"left at "+F(x.exit_s)+" s (transition "+x.exit_transition+")";
                string entry=x.entry_s<0?"still outside at the final hold point":"came back at "+F(x.entry_s)+" s (transition "+x.entry_transition+")";
                string both=x.exit_entry_distance_m<0?"":",  outside for "+F(x.outside_s)+" s,  came back "+F(x.exit_entry_distance_m)+" m from where it left";
                EditorGUILayout.LabelField("    "+x.part+":  "+exit+",  "+entry+both,EditorStyles.wordWrappedLabel);
            }
            EditorGUILayout.Space();
            string existing=TransitionFile.PathIn(analyzedPath);
            EditorGUILayout.LabelField(File.Exists(existing)?"This recording already has a saved "+TransitionFile.FileName+" (written "+File.GetLastWriteTime(existing).ToString("yyyy-MM-dd HH:mm:ss")+").":"This recording has no saved "+TransitionFile.FileName+" yet.");
            using(new EditorGUI.DisabledScope(result.transitions.Count==0))
                if(GUILayout.Button("Save "+TransitionFile.FileName+" next to the recording",GUILayout.Height(28)))Run(()=>
                {
                    if(File.Exists(existing) && !EditorUtility.DisplayDialog("Replace the saved transitions?","The recording already has a "+TransitionFile.FileName+". Trials already run keep their own copy.","Replace","Cancel"))return;
                    result.Save(analyzedPath);saved="Saved "+existing;
                });
            if(!string.IsNullOrEmpty(saved))EditorGUILayout.HelpBox(saved,MessageType.Info);
        }
        // Five rows on one time axis and one speed scale: the speed of each part with its threshold, the detected spans and the hold points.
        private void Plot()
        {
            const float rowHeight=44,labelWidth=64,axisHeight=34;
            Rect area=GUILayoutUtility.GetRect(300,rowHeight*TransitionAnalysis.Parts+axisHeight,GUILayout.ExpandWidth(true));
            Rect plot=new Rect(area.x+labelWidth,area.y,area.width-labelWidth-8,rowHeight*TransitionAnalysis.Parts);
            if(Event.current.type==EventType.MouseMove && area.Contains(Event.current.mousePosition))Repaint();
            if(Event.current.type!=EventType.Repaint || plot.width<50)return;
            double duration=Math.Max(result.duration_s,1e-3);float top=Mathf.Max(detection.speedThreshold*2,speeds.Max(row=>row.Max()));
            float X(double time)=>plot.x+(float)(time/duration)*plot.width;
            for(int j=0;j<TransitionAnalysis.Parts;j++)
            {
                Rect row=new Rect(plot.x,plot.y+j*rowHeight+2,plot.width,rowHeight-4);
                EditorGUI.DrawRect(row,new Color(0,0,0,.18f));
                float Y(float speed)=>row.yMax-Mathf.Clamp01(speed/top)*row.height;
                foreach(var t in result.transitions)
                {
                    EditorGUI.DrawRect(Rect.MinMaxRect(X(t.active_start_s),row.y,X(t.active_end_s),row.yMax),Active);
                    var part=t.parts[j];
                    if(part.moved)EditorGUI.DrawRect(Rect.MinMaxRect(X(part.onset_s),row.y,X(part.end_s),row.yMax),Moved);
                }
                // Threshold as a dotted line.
                for(float x=row.x;x<row.xMax;x+=6)EditorGUI.DrawRect(new Rect(x,Y(detection.speedThreshold),3,1),Muted);
                // One point per horizontal pixel that contains a frame: the largest speed that falls in it. Pixels without a frame get no point.
                int columns=Mathf.Max(2,(int)row.width);var peak=new float[columns];var filled=new bool[columns];
                for(int i=0;i<track.Count;i++){int c=Mathf.Clamp((int)(track.times[i]/duration*(columns-1)),0,columns-1);peak[c]=Mathf.Max(peak[c],speeds[j][i]);filled[c]=true;}
                var points=new List<Vector3>(columns);
                for(int c=0;c<columns;c++)if(filled[c])points.Add(new Vector3(row.x+c*row.width/(columns-1),Y(peak[c]),0));
                if(points.Count>1){Handles.BeginGUI();Handles.color=Trace;Handles.DrawAAPolyLine(1.5f,points.ToArray());Handles.EndGUI();}
                GUI.Label(new Rect(area.x,row.y,labelWidth-4,18),RenderCsv.Vertices[j],EditorStyles.label);
                GUI.Label(new Rect(area.x,row.y+16,labelWidth-4,16),"peak "+F(speeds[j].Max()),EditorStyles.miniLabel);
            }
            foreach(var t in result.transitions)
            {
                EditorGUI.DrawRect(new Rect(X(t.start_s),plot.y,1,plot.height),HoldLine);
                GUI.Label(new Rect(X(t.onset_s)+2,plot.yMax,60,16),"#"+t.index,EditorStyles.miniBoldLabel);
            }
            if(result.transitions.Count>0)EditorGUI.DrawRect(new Rect(X(result.final_hold_s),plot.y,1,plot.height),HoldLine);
            // Time axis: a tick every second (every five when the recording is long), labelled in seconds.
            int stepSeconds=duration>60?5:1;
            for(int s=0;s<=duration;s+=stepSeconds)
            {
                EditorGUI.DrawRect(new Rect(X(s),plot.yMax,1,4),Muted);
                if(s%(stepSeconds*(duration>20?2:1))==0)GUI.Label(new Rect(X(s)-12,plot.yMax+14,40,14),s+" s",EditorStyles.miniLabel);
            }
            GUI.Label(new Rect(area.x,plot.yMax,labelWidth,14),"0–"+F(top)+" m/s",EditorStyles.miniLabel);
            // Readout under the pointer.
            Vector2 mouse=Event.current.mousePosition;
            if(plot.Contains(mouse))
            {
                double time=(mouse.x-plot.x)/plot.width*duration;int i=Mathf.Clamp(Array.BinarySearch(track.times,time),-track.Count-1,track.Count-1);if(i<0)i=Mathf.Clamp(~i,0,track.Count-1);
                EditorGUI.DrawRect(new Rect(mouse.x,plot.y,1,plot.height),Muted);
                string text=F(track.times[i])+" s:  "+string.Join("   ",Enumerable.Range(0,TransitionAnalysis.Parts).Select(j=>RenderCsv.Vertices[j]+" "+F(speeds[j][i])));
                var size=EditorStyles.miniLabel.CalcSize(new GUIContent(text));var box=new Rect(Mathf.Min(mouse.x+8,plot.xMax-size.x-8),plot.y+2,size.x+8,16);
                EditorGUI.DrawRect(box,new Color(0,0,0,.75f));GUI.Label(new Rect(box.x+4,box.y,size.x,16),text,EditorStyles.miniLabel);
            }
        }
    }
}
