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
    /// Builds a sequence file from a plan (docs/trial_sequence_spec.md §4.1): reads the plan, checks it against the recordings and their
    /// saved transitions, shows what would be run, and saves the sequence. All of the work is done by TrialSequence; this window only shows it.
    /// </summary>
    public sealed class SequenceBuildWindow : EditorWindow
    {
        private string planPath="",participant="",baseSeed="0",recordingsRoot="",outputRoot="",message="",saved="";
        private TrialSequence result;
        private double[] seconds;
        private Vector2 scroll;

        [MenuItem("Full Body Follow/Sequences/Build Sequence")]
        public static void Open(){Show(null,null);}
        [MenuItem("Full Body Follow/Sequences/Create Sample Plan")]
        public static void CreateSample()
        {
            string root=Application.persistentDataPath,recording=TransitionDemo.Write(root);
            TransitionAnalysis.Analyze(Recording.Load(recording),new VertexDefinition(),new TransitionDetection(),new TransitionView()).Save(recording);
            string plan=SequenceSmoke.WritePlan(root,Path.GetFileName(recording),false);
            Debug.Log("FullBodyFollow: sample plan written to "+plan+" (it uses the sample recording "+recording+")");
            Show(plan,"SAMPLE");
        }
        private static void Show(string plan,string participant)
        {
            var window=GetWindow<SequenceBuildWindow>("Sequence build");window.minSize=new Vector2(720,480);
            if(plan!=null){window.planPath=plan;window.participant=participant;window.result=null;window.message="";window.saved="";}
            window.Show();
        }
        private void OnEnable()
        {
            if(string.IsNullOrEmpty(recordingsRoot))recordingsRoot=Path.Combine(Application.persistentDataPath,"recordings");
            if(string.IsNullOrEmpty(outputRoot))outputRoot=Path.Combine(Application.persistentDataPath,"sequences");
        }
        /// <summary>Builds the sequence of a plan file and the planned playback time of every row (0 for a rest). Nothing is written.</summary>
        public static TrialSequence Build(string planPath,string participant,int baseSeed,string recordingsRoot,out double[] seconds)
        {
            if(string.IsNullOrWhiteSpace(planPath) || !File.Exists(planPath))throw new InvalidDataException("Choose a plan file (CSV).");
            var source=TrialSequence.FromDisk(recordingsRoot);
            var sequence=TrialSequence.Build(File.ReadAllBytes(planPath),Path.GetFileNameWithoutExtension(planPath),participant,baseSeed,source);
            seconds=sequence.rows.Select(row=>row.IsTrial()?TransitionSchedule.Build(source(row.recording_id).file,sequence.Settings(row),row.seed,false).total_s:0).ToArray();
            return sequence;
        }
        public static string FileName(TrialSequence sequence)=>sequence.participant_id+"_"+sequence.plan_name+"_"+sequence.base_seed.ToString(CultureInfo.InvariantCulture)+".json";
        private void Run(Action action)
        {
            try{action();}catch(Exception e){message=e.Message;Debug.LogWarning("FullBodyFollow sequence build: "+e.Message);}
        }
        private static string F(double v,string format="0.###")=>v.ToString(format,CultureInfo.InvariantCulture);
        private void OnGUI()
        {
            scroll=EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.LabelField("Plan",EditorStyles.boldLabel);
            EditorGUILayout.BeginHorizontal();
            planPath=EditorGUILayout.TextField("Plan file (CSV)",planPath);
            if(GUILayout.Button("Browse…",GUILayout.Width(80)))
            {
                string start=File.Exists(planPath)?Path.GetDirectoryName(planPath):Path.Combine(Application.persistentDataPath,"plans");
                string picked=EditorUtility.OpenFilePanel("Plan file",Directory.Exists(start)?start:Application.persistentDataPath,"csv");
                if(!string.IsNullOrEmpty(picked))planPath=picked;
            }
            EditorGUILayout.EndHorizontal();
            participant=EditorGUILayout.TextField("Participant ID",participant);
            baseSeed=EditorGUILayout.TextField(new GUIContent("Base seed","A whole number from 0 to 2147483647."),baseSeed);
            recordingsRoot=EditorGUILayout.TextField("Recordings folder",recordingsRoot);
            outputRoot=EditorGUILayout.TextField("Output folder",outputRoot);
            EditorGUILayout.Space();
            if(GUILayout.Button("Build",GUILayout.Height(28)))Run(()=>
            {
                result=null;saved="";
                if(!int.TryParse(baseSeed,NumberStyles.None,CultureInfo.InvariantCulture,out int seed))throw new ArgumentException("The base seed must be a whole number from 0 to 2147483647.");
                result=Build(planPath,participant,seed,recordingsRoot,out seconds);message="";
            });
            if(!string.IsNullOrEmpty(message))EditorGUILayout.HelpBox(message,MessageType.Warning);
            if(result!=null)Result();
            EditorGUILayout.EndScrollView();
        }
        private void Result()
        {
            var trials=result.rows.Where(r=>r.IsTrial()).ToList();
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Sequence: "+result.rows.Count+" row(s)  ("+trials.Count+" trial(s), "+(result.rows.Count-trials.Count)+" rest(s)),  planned playback "+F(seconds.Sum()/60,"F1")+" min  (without the three still seconds and the countdown before each trial)",EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Seeds: "+(result.seed_mode=="item"?"the same recording and range get the same seed":"every row gets its own seed")+"   |   "+(result.advance=="auto"?"trials start by themselves inside a block, "+F(result.auto_gap_s)+" s apart":"the operator starts every trial")+
                "   |   first hold + "+F(result.first_hold_extra_s)+" s, final hold "+F(result.final_hold_s)+" s");
            EditorGUILayout.LabelField("Per block:  "+string.Join(",   ",trials.GroupBy(r=>r.block).Select(g=>"block "+g.Key+": "+g.Count()+" trials, "+F(g.Sum(r=>seconds[r.number-1]),"F0")+" s")),EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("Per condition:  "+string.Join(",   ",trials.GroupBy(r=>r.kind+" "+r.condition).Select(g=>g.Key+": "+g.Count())),EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("Recordings:  "+string.Join(",   ",result.recordings.Select(r=>r.recording_id+" ("+r.transitions+" transitions)")),EditorStyles.wordWrappedLabel);
            EditorGUILayout.Space();
            foreach(var row in result.rows)
            {
                if(!row.IsTrial()){EditorGUILayout.LabelField(row.number+"   block "+row.block+"   rest"+(row.note.Length>0?"   — "+row.note:""),EditorStyles.miniLabel);continue;}
                EditorGUILayout.LabelField(row.number+"   block "+row.block+"   "+row.kind+"   "+row.condition+"   |   "+row.display+"   |   "+row.recording_id+"  "+row.first+"–"+row.last+"   rate "+F(row.rate)+"   holds "+F(row.hold_min_s)+"–"+F(row.hold_max_s)+" s   seed "+row.seed+" ("+row.seed_source+")   "+F(seconds[row.number-1],"F1")+" s"+(row.note.Length>0?"   — "+row.note:""),EditorStyles.wordWrappedMiniLabel);
            }
            EditorGUILayout.Space();
            string path=Path.Combine(outputRoot,FileName(result));
            EditorGUILayout.LabelField(File.Exists(path)?"This file already exists: "+path:"Will be written to "+path,EditorStyles.wordWrappedLabel);
            if(GUILayout.Button("Save the sequence file",GUILayout.Height(28)))Run(()=>
            {
                string json=result.ToJson();
                if(File.Exists(path))
                {
                    if(File.ReadAllText(path)==json){saved="The existing file is identical; nothing was written.  "+path;return;}
                    if(!EditorUtility.DisplayDialog("Replace the sequence file?","A different sequence file with this name exists. Sessions already run keep their own copy.","Replace","Cancel"))return;
                }
                result.Save(path);saved="Saved "+path;
            });
            if(!string.IsNullOrEmpty(saved))EditorGUILayout.HelpBox(saved,MessageType.Info);
        }
    }
}
