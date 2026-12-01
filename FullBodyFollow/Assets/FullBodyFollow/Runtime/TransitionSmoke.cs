using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;

namespace FullBodyFollow
{
    /// <summary>
    /// The posture-transition part of the one-minute check (docs/posture_transition_spec.md §9.3): write the sample recording,
    /// check it and save its transitions, follow it in transition mode with short holds, and look at what the trial logged.
    /// Runs inside the mock scene; QuickCheck steps through it.
    /// </summary>
    public static class TransitionSmoke
    {
        public static string RecordingDirectory {get;private set;}="";
        public static string TrialDirectory {get;private set;}="";
        public static IEnumerator Run(ExperimentApp app)
        {
            var e=app.Engine;var c=app.config;
            string recording=TransitionDemo.Write(app.DataRoot);
            var file=TransitionAnalysis.Analyze(Recording.Load(recording),c.vertices,new TransitionDetection(),new TransitionView());
            if(file.transitions.Count!=TransitionDemo.TransitionCount || file.warnings.Count>0 || file.ignored!=0)
                throw new InvalidOperationException("The sample recording must give "+TransitionDemo.TransitionCount+" transitions without warnings: "+file.transitions.Count+", "+string.Join(" | ",file.warnings));
            file.Save(recording);
            // Short holds and double speed, for this check only; the seed is fixed so that the log audit can rebuild the holds.
            string usual=JsonUtility.ToJson(c.transition);
            c.transition=new TransitionSettings{enabled=true,first=1,last=file.transitions.Count,rate=2,holdMinSeconds=.3f,holdMaxSeconds=.6f,firstHoldExtraSeconds=.2f,finalHoldSeconds=.4f,seed=20261201};
            double begun=Time.realtimeSinceStartupAsDouble;
            e.BeginTransitionFollowing(recording);
            yield return new WaitUntil(()=>e.Phase==SessionPhase.Following || Time.realtimeSinceStartupAsDouble-begun>30);
            if(e.Phase!=SessionPhase.Following)throw new InvalidOperationException("Transition trial did not start: phase "+e.Phase);
            double total=e.Transitions.total_s;
            yield return new WaitUntil(()=>!e.Active || Time.realtimeSinceStartupAsDouble-begun>60+total);
            if(e.Active)throw new InvalidOperationException("Transition trial did not end by itself.");
            JsonUtility.FromJsonOverwrite(usual,c.transition);
            string trial=e.LastSavedDirectory;
            var meta=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(trial,"meta.json")));
            if(!meta.completed || !meta.trial_valid || meta.playback_mode!="transitions" || meta.transition_seed!=20261201 || meta.transition_last!=file.transitions.Count)
                throw new InvalidOperationException("Transition trial metadata is incomplete or invalid.");
            if(!File.Exists(Path.Combine(trial,TransitionFile.CopyName)))throw new InvalidOperationException("The trial did not keep a copy of the transitions it played.");
            var rows=File.ReadAllLines(Path.Combine(trial,"transitions.csv"));
            if(rows[0]!=TransitionCsv.Header() || rows.Length!=file.transitions.Count+1 || rows.Skip(1).Any(r=>!r.EndsWith(",1")))
                throw new InvalidOperationException("transitions.csv must hold one completed row per transition.");
            string events=File.ReadAllText(Path.Combine(trial,"events.csv"));
            foreach(string type in new[]{"transition_schedule","transition_hold_start","transition_resume"})
                if(!events.Contains("\""+type+"\""))throw new InvalidOperationException("Missing event "+type+".");
            using(var reader=new StreamReader(Path.Combine(trial,"render_frames.csv")))
            {
                var header=reader.ReadLine().Split(',');int n=header.Length;
                if(header[n-3]!="playback_rec_time_s" || header[n-2]!="transition_index" || header[n-1]!="transition_phase")throw new InvalidOperationException("The playback columns are missing from render_frames.csv.");
                var phases=new bool[3];string line;
                while((line=reader.ReadLine())!=null){string phase=line.Substring(line.LastIndexOf(',')+1);if(phase=="0" || phase=="1" || phase=="2")phases[phase[0]-'0']=true;}
                if(!phases.All(x=>x))throw new InvalidOperationException("The trial must log holds, playing and the final hold.");
            }
            RecordingDirectory=recording;TrialDirectory=trial;
        }
    }
}
