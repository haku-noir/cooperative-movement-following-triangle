using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace FullBodyFollow
{
    /// <summary>
    /// The sample plan (docs/trial_sequence_spec.md §9.2) and the sequence part of the one-minute check (§9.3): build a sequence from the
    /// plan, open a session, run every row with trials starting by themselves inside a block, run the last row once more, and look at
    /// what the session and its trials logged. Runs inside the mock scene; QuickCheck steps through it.
    /// </summary>
    public static class SequenceSmoke
    {
        public const string Participant="MOCK";
        public const int BaseSeed=20261202,WrittenSeed=77;
        public static string SessionDirectory {get;private set;}="";
        public static string SequencePath {get;private set;}="";
        /// <summary>
        /// A plan for a recording that holds the four sample transitions: a practice trial, a trial that shows all five partner points, a rest,
        /// and in a second block two trials that show only the partner's right hand (own side one point, then five points).
        /// <paramref name="quick"/> shortens every wait and lets trials start by themselves, for the one-minute check.
        /// </summary>
        public static string Plan(string recordingId,bool quick)
        {
            string rate=quick?"4":"1",holds=quick?"0.2,0.4":"2,4";
            var lines=new List<string>
            {
                "# Sample plan for the sample recording of posture transitions. One line is one trial or one rest, in the order they are run.",
                "seed_mode=item",
                "advance="+(quick?"auto":"manual"),
                "auto_gap_s="+(quick?"0.5":"5"),
                "first_hold_extra_s="+(quick?"0.2":"2"),
                "final_hold_s="+(quick?"0.3":"3"),
                "block,kind,condition,display,recording,first,last,rate,hold_min_s,hold_max_s,seed,note",
                "1,practice,practice,points,"+recordingId+",1,1,"+rate+","+holds+",,",
                "1,main,five_points,points,"+recordingId+",1,2,"+rate+","+holds+",,",
                "1,rest,,,,,,,,,,\"Rest, then block 2\"",
                "2,main,right_hand_own_one_point,single_rhand_self1,"+recordingId+",3,4,"+rate+","+holds+",,",
                "2,main,right_hand_own_five_points,single_rhand_self5,"+recordingId+",3,4,"+rate+","+holds+","+WrittenSeed+",seed written in the plan",
            };
            return string.Join("\n",lines)+"\n";
        }
        public static string WritePlan(string outputRoot,string recordingId,bool quick)
        {
            string path=Path.Combine(outputRoot,"plans",quick?"sample_plan_quick.csv":"sample_plan.csv");
            Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllText(path,Plan(recordingId,quick),new UTF8Encoding(false));return path;
        }
        private static IEnumerator Until(Func<bool> done,double seconds,string what)
        {
            double begun=Time.realtimeSinceStartupAsDouble;
            yield return new WaitUntil(()=>done() || Time.realtimeSinceStartupAsDouble-begun>seconds);
            if(!done())throw new InvalidOperationException("Sequence check: "+what+" did not happen within "+seconds+" s.");
        }
        /// <param name="recording">Folder of a sample recording whose transitions have been saved.</param>
        public static IEnumerator Run(ExperimentApp app,string recording)
        {
            var c=app.config;string id=Path.GetFileName(recording);
            string planPath=WritePlan(app.DataRoot,id,true);byte[] plan=File.ReadAllBytes(planPath);string planName=Path.GetFileNameWithoutExtension(planPath);
            var source=TrialSequence.FromDisk(Path.Combine(app.DataRoot,"recordings"));
            var built=TrialSequence.Build(plan,planName,Participant,BaseSeed,source);
            if(TrialSequence.Build(plan,planName,Participant,BaseSeed,source).ToJson()!=built.ToJson())throw new InvalidOperationException("Building the same plan twice must give the same sequence.");
            string path=Path.Combine(app.DataRoot,"sequences",Participant+"_"+planName+"_"+BaseSeed+".json");built.Save(path);
            // No countdown, for this check only; what is shown before the session must be shown again after it.
            double countdown=c.countdownSeconds;c.countdownSeconds=0;
            string selfBefore=JsonUtility.ToJson(c.display.self),otherBefore=JsonUtility.ToJson(c.display.other);bool linkedBefore=c.display.linked;
            app.OpenSequence(path);var run=app.Sequence;
            if(run.State!=SequenceState.Waiting || run.Row.number!=1)throw new InvalidOperationException("A session must wait at its first row.");
            // Block 1: the operator starts the first trial; the second starts by itself; then the rest waits for the operator.
            run.Start(app.Now,app.head.TrackingValid);
            var wait=Until(()=>run.State==SequenceState.Rest,60,"reaching the rest");while(wait.MoveNext())yield return wait.Current;
            if(run.Attempts.Count!=2 || run.Attempts.Any(a=>a.result!=SequenceTable.Completed || !a.valid))throw new InvalidOperationException("Block 1 must give two completed, valid trials.");
            run.EndRest(app.Now);
            if(run.State!=SequenceState.Waiting || run.Row.number!=4)throw new InvalidOperationException("After a rest the next trial must wait for the operator.");
            // Block 2: again the operator starts the first trial and the second starts by itself.
            run.Advance(app.Now,app.head.TrackingValid);
            wait=Until(()=>run.State==SequenceState.Finished,60,"finishing the sequence");while(wait.MoveNext())yield return wait.Current;
            // The last trial once more: a second attempt of the same row.
            run.Redo(app.Now);
            if(run.State!=SequenceState.Waiting || run.Row.number!=5 || run.NextAttempt(run.Row)!=2)throw new InvalidOperationException("Redo must go back to the last trial as its second attempt.");
            run.Start(app.Now,app.head.TrackingValid);
            wait=Until(()=>run.State==SequenceState.Finished,60,"finishing the repeated trial");while(wait.MoveNext())yield return wait.Current;
            app.CloseSequence();c.countdownSeconds=countdown;
            if(JsonUtility.ToJson(c.display.self)!=selfBefore || JsonUtility.ToJson(c.display.other)!=otherBefore || c.display.linked!=linkedBefore)
                throw new InvalidOperationException("Closing the session must put the display back.");
            // What was logged.
            string folder=run.DirectoryPath;
            foreach(string name in new[]{"sequence.json","session.json","session_trials.csv","session_events.csv"})
                if(!File.Exists(Path.Combine(folder,name)))throw new InvalidOperationException("The session folder lacks "+name+".");
            if(!File.ReadAllBytes(Path.Combine(folder,"sequence.json")).SequenceEqual(File.ReadAllBytes(path)))throw new InvalidOperationException("The session must keep the sequence file as it is.");
            var session=JsonUtility.FromJson<SequenceSessionFile>(File.ReadAllText(Path.Combine(folder,"session.json")));
            if(!session.finished || !session.closed || session.rows!=built.rows.Count)throw new InvalidOperationException("session.json must record a finished, closed session.");
            var table=File.ReadAllLines(Path.Combine(folder,"session_trials.csv"));
            if(table[0]!=SequenceTable.Header() || table.Length!=6)throw new InvalidOperationException("session_trials.csv must hold five attempts.");
            int[] rows={1,2,4,5,5},attempts={1,1,1,1,2};string[] displays={"points","points","single_rhand_self1","single_rhand_self5","single_rhand_self5"};
            var header=table[0].Split(',');int Column(string name)=>Array.IndexOf(header,name);
            for(int i=0;i<5;i++)
            {
                var cells=table[i+1].Split(',');
                if(cells[Column("row")]!=rows[i].ToString() || cells[Column("attempt")]!=attempts[i].ToString() || cells[Column("result")]!=SequenceTable.Completed || cells[Column("trial_valid")]!="1" || cells[Column("superseded")]!=(i==3?"1":"0"))
                    throw new InvalidOperationException("Unexpected line "+(i+1)+" of session_trials.csv: "+table[i+1]);
                var meta=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(app.DataRoot,"trials",cells[Column("trial_folder")],"meta.json")));
                var row=built.rows[rows[i]-1];
                if(meta.session_id!=run.SessionId || meta.sequence_row!=row.number || meta.sequence_block!=row.block || meta.sequence_kind!=row.kind || meta.condition!=row.condition || meta.display_name!=displays[i] || meta.attempt!=attempts[i])
                    throw new InvalidOperationException("The metadata of trial "+cells[Column("trial_folder")]+" does not carry its row.");
                if(meta.trial_index!=row.number || meta.transition_seed!=row.seed || meta.transition_first!=row.first || meta.transition_last!=row.last || !meta.completed || !meta.trial_valid)
                    throw new InvalidOperationException("Trial "+cells[Column("trial_folder")]+" was not run with the settings of its row.");
                var shown=meta.settings.display.other.vertices;
                if(shown.Count(v=>v)!=(i<2?5:1))throw new InvalidOperationException("Trial "+cells[Column("trial_folder")]+" did not start with the display of its row.");
            }
            if(built.rows[4].seed!=WrittenSeed || built.rows[3].seed==WrittenSeed)throw new InvalidOperationException("A seed written in the plan must be used for its row only.");
            string events=File.ReadAllText(Path.Combine(folder,"session_events.csv"));
            foreach(string type in new[]{"session_open","trial_open","trial_close","auto_wait","rest_start","rest_end","sequence_finished","redo","session_close"})
                if(!events.Contains("\""+type+"\""))throw new InvalidOperationException("Missing session event "+type+".");
            SessionDirectory=folder;SequencePath=path;
        }
    }
}
