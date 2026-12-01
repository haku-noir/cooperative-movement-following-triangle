using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

// Running a sequence (docs/trial_sequence_spec.md §5, §6): the rows are taken in order, each trial row is run as a trial in
// transition mode with the row's display, recording, range, rate, holds and seed, and the session keeps its own log.
namespace FullBodyFollow
{
    /// <summary>What the next trial the engine opens writes into its metadata (spec §6.3).</summary>
    public sealed class TrialTag
    {
        public string session_id="",kind="",condition="",display_name="";
        public int row,block,attempt;
    }
    /// <summary>How the last trial ended, for whoever started it.</summary>
    public sealed class TrialOutcome
    {
        public string directory="";
        // The playback ran to the end of the final hold (or of the clip); the trial's own validity flag; when its files were closed.
        public bool reachedEnd,valid;
        public double closed_s;
    }
    public enum SequenceState { Waiting, Running, AutoWait, Rest, Finished, Closed }
    [Serializable] public sealed class SequenceSessionFile
    {
        public const string Format="fullbodyfollow-session";
        public string format=Format;
        public int version=1;
        public string app_version="",session_id="",participant_id="",sequence_file="",sequence_sha256="",advance="";
        public int rows;
        public string started_utc="",closed_utc="";
        public double opened_s,closed_s;
        public bool finished,closed;
    }
    public sealed class SequenceRunner
    {
        public readonly TrialSequence Sequence;
        public readonly string DirectoryPath,SessionId;
        public SequenceState State {get;private set;}
        // Index of the row that is run next; the number of rows once the sequence is finished.
        public int Position {get;private set;}
        public string Message {get;private set;}="";
        public double AutoRemaining {get;private set;}
        public IReadOnlyList<SequenceAttempt> Attempts=>attempts;
        public readonly double[] PlannedSeconds;
        private readonly SessionEngine engine;
        private readonly string recordingsRoot;
        private readonly List<SequenceAttempt> attempts=new List<SequenceAttempt>();
        private readonly SequenceSessionFile file;
        private readonly StreamWriter events;
        private readonly string displayBefore,transitionBefore;
        private readonly int trialIndexBefore;
        private SequenceAttempt running;
        private int closedSeen;
        private double autoStart;

        [Serializable] private sealed class OpenEvent {public string session_id,sequence_sha256;}
        [Serializable] private sealed class TrialEvent {public int row,attempt;public string trial_folder;public bool automatic;}
        [Serializable] private sealed class CloseEvent {public int row,attempt;public string result;public bool trial_valid;}
        [Serializable] private sealed class FailedEvent {public int row;public bool automatic;public string message;}
        [Serializable] private sealed class WaitEvent {public int row;public double seconds;}
        [Serializable] private sealed class RowEvent {public int row;}
        [Serializable] private sealed class JumpEvent {public int from,to;}
        [Serializable] private sealed class EndEvent {public bool finished;}

        /// <summary>Opens a session: reads and checks the sequence file, creates the session folder and waits at the first row (spec §5.1).</summary>
        public SequenceRunner(SessionEngine engine,string outputRoot,string sequencePath,double now)
        {
            if(engine.Busy)throw new InvalidOperationException("Stop the active session first.");
            if(string.IsNullOrWhiteSpace(sequencePath) || !File.Exists(sequencePath))throw new InvalidDataException("Choose a sequence file (made with Full Body Follow > Sequences > Build Sequence).");
            byte[] bytes=File.ReadAllBytes(sequencePath);
            Sequence=TrialSequence.Parse(new UTF8Encoding(false).GetString(bytes));
            this.engine=engine;recordingsRoot=Path.Combine(outputRoot,"recordings");
            PlannedSeconds=Sequence.Preflight(recordingsRoot,engine.Config.vertices);
            var config=engine.Config;
            displayBefore=JsonUtility.ToJson(config.display);transitionBefore=JsonUtility.ToJson(config.transition);trialIndexBefore=config.trialIndex;
            SessionId=Sequence.participant_id+"_"+DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff",CultureInfo.InvariantCulture)+"_"+Guid.NewGuid().ToString("N").Substring(0,8);
            DirectoryPath=Path.Combine(outputRoot,"sessions",SessionId);
            if(Directory.Exists(DirectoryPath))throw new IOException("Session directory already exists; refusing to overwrite: "+DirectoryPath);
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllBytes(Path.Combine(DirectoryPath,"sequence.json"),bytes);
            file=new SequenceSessionFile{app_version=new SessionMetadata().app_version,session_id=SessionId,participant_id=Sequence.participant_id,sequence_file=sequencePath,sequence_sha256=TrialSequence.Sha256(bytes),
                advance=Sequence.advance,rows=Sequence.rows.Count,started_utc=DateTime.UtcNow.ToString("O"),opened_s=now};
            events=new StreamWriter(Path.Combine(DirectoryPath,"session_events.csv"),false,new UTF8Encoding(false)){AutoFlush=true};
            events.WriteLine("time_s,type,data_json");
            config.participantId=Sequence.participant_id;closedSeen=engine.TrialsClosed;
            SaveFile();SaveTable();Event(now,"session_open",new OpenEvent{session_id=SessionId,sequence_sha256=file.sequence_sha256});
            Arrive(now,false);
        }
        public SequenceRow Row=>Position<Sequence.rows.Count?Sequence.rows[Position]:null;
        public bool Open=>State!=SequenceState.Closed;
        /// <summary>Which attempt of the row the next start would be.</summary>
        public int NextAttempt(SequenceRow row)
        {
            int count=0;foreach(var a in attempts)if(a.row.number==row.number && a.attempt>0)count++;
            return count+1;
        }
        private void Event(double time,string type,object data=null)
        {
            events.WriteLine(Csv.Number(time)+","+Csv.Quote(type)+","+Csv.Quote(data==null?"{}":JsonUtility.ToJson(data)));
        }
        private void SaveFile()
        {
            string path=Path.Combine(DirectoryPath,"session.json"),temp=path+".tmp";
            File.WriteAllText(temp,JsonUtility.ToJson(file,true),new UTF8Encoding(false));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }
        private void SaveTable()
        {
            string path=Path.Combine(DirectoryPath,"session_trials.csv"),temp=path+".tmp";
            File.WriteAllLines(temp,SequenceTable.Lines(attempts),new UTF8Encoding(false));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }
        private void RequireNotRunning()
        {
            if(State==SequenceState.Closed)throw new InvalidOperationException("The session is closed.");
            if(State==SequenceState.Running || engine.Busy)throw new InvalidOperationException("Stop the active trial first.");
        }
        // Decides what the session does at the row it has just come to. Only a completed, valid trial lets the next one start by itself (spec §5.3).
        private void Arrive(double now,bool afterCompletedValid)
        {
            var row=Row;AutoRemaining=0;
            if(row==null)
            {
                State=SequenceState.Finished;if(!file.finished){file.finished=true;SaveFile();Event(now,"sequence_finished");}
                return;
            }
            if(!row.IsTrial()){State=SequenceState.Rest;Event(now,"rest_start",new RowEvent{row=row.number});return;}
            if(afterCompletedValid && Sequence.advance=="auto" && Position>0 && Sequence.rows[Position-1].IsTrial() && Sequence.rows[Position-1].block==row.block)
            {
                State=SequenceState.AutoWait;autoStart=now+Sequence.auto_gap_s;AutoRemaining=Sequence.auto_gap_s;
                Event(now,"auto_wait",new WaitEvent{row=row.number,seconds=Sequence.auto_gap_s});
                return;
            }
            State=SequenceState.Waiting;
        }
        /// <summary>Starts the trial of the current row (spec §5.2). On failure nothing is counted and the session waits at the same row.</summary>
        public void Start(double now,bool trackingValid,bool automatic=false)
        {
            if(State!=SequenceState.Waiting && State!=SequenceState.AutoWait)throw new InvalidOperationException(State==SequenceState.Rest?"End the rest first.":"No trial is waiting to be started.");
            var row=Row;var config=engine.Config;State=SequenceState.Waiting;AutoRemaining=0;
            string displayNow=null;
            try
            {
                if(engine.Busy)throw new InvalidOperationException("Stop the active session first.");
                if(!trackingValid)throw new InvalidOperationException("Following requires valid HMD/camera tracking.");
                string recording=Path.Combine(recordingsRoot,row.recording_id);
                TrialSequence.RequireUnchanged(recording,Sequence.RecordingOf(row.recording_id));
                var display=Sequence.Display(row.display);int attempt=NextAttempt(row);
                config.participantId=Sequence.participant_id;config.trialIndex=row.number;config.transition=Sequence.Settings(row);
                // The display is set before the trial is opened, so that the trial's metadata starts with it.
                displayNow=JsonUtility.ToJson(config.display);
                engine.ChangeDisplay(s=>{s.linked=false;s.self=JsonCopy.Of(display.self);s.other=JsonCopy.Of(display.other);s.revision++;});
                engine.NextTag=new TrialTag{session_id=SessionId,kind=row.kind,condition=row.condition,display_name=row.display,row=row.number,block=row.block,attempt=attempt};
                engine.BeginTransitionFollowing(recording);
                running=new SequenceAttempt{row=row,attempt=attempt,folder=Path.GetFileName(engine.LastSavedDirectory),opened_s=now};
                closedSeen=engine.TrialsClosed;State=SequenceState.Running;Message="";
                Event(now,"trial_open",new TrialEvent{row=row.number,attempt=attempt,trial_folder=running.folder,automatic=automatic});
            }
            catch(Exception e)
            {
                engine.NextTag=null;Message=e.Message;
                // No trial was opened: the display goes back to what it was.
                if(displayNow!=null){var back=JsonUtility.FromJson<DisplayState>(displayNow);engine.ChangeDisplay(s=>{s.linked=back.linked;s.self=back.self;s.other=back.other;s.revision++;});}
                Event(now,"trial_start_failed",new FailedEvent{row=row.number,automatic=automatic,message=e.Message});
                throw;
            }
        }
        /// <summary>The one key of a session: starts the waiting trial, or ends the rest.</summary>
        public void Advance(double now,bool trackingValid)
        {
            if(State==SequenceState.Rest)EndRest(now);else Start(now,trackingValid);
        }
        public void EndRest(double now)
        {
            if(State!=SequenceState.Rest)throw new InvalidOperationException("The session is not at a rest.");
            Event(now,"rest_end",new RowEvent{row=Row.number});Position++;Arrive(now,false);
        }
        /// <summary>Cancels the countdown to an automatic start; the trial then waits for the operator.</summary>
        public void HoldAuto(double now)
        {
            if(State!=SequenceState.AutoWait)return;
            State=SequenceState.Waiting;AutoRemaining=0;Event(now,"auto_cancelled",new RowEvent{row=Row.number});
        }
        /// <summary>Goes back to the row of the last trial that was run; its next start is a new attempt.</summary>
        public void Redo(double now)
        {
            RequireNotRunning();
            for(int i=attempts.Count-1;i>=0;i--)
            {
                if(attempts[i].attempt==0)continue;
                Position=attempts[i].row.number-1;State=SequenceState.Waiting;AutoRemaining=0;Event(now,"redo",new RowEvent{row=attempts[i].row.number});return;
            }
            throw new InvalidOperationException("No trial has been run yet.");
        }
        public void Skip(double now)
        {
            RequireNotRunning();var row=Row;
            if(row==null || !row.IsTrial())throw new InvalidOperationException("Only a waiting trial can be skipped.");
            attempts.Add(new SequenceAttempt{row=row,attempt=0,result=SequenceTable.Skipped,opened_s=now,closed_s=now});SaveTable();
            Event(now,"skip",new RowEvent{row=row.number});Position++;Arrive(now,false);
        }
        public void Jump(int number,double now)
        {
            RequireNotRunning();
            if(number<1 || number>Sequence.rows.Count)throw new ArgumentException("Choose a row between 1 and "+Sequence.rows.Count+".");
            Event(now,"jump",new JumpEvent{from=Position+1,to=number});Position=number-1;Arrive(now,false);
        }
        /// <summary>Called every frame after the engine: notices the end of the running trial and starts the next one when it is due.</summary>
        public void Tick(double now,bool trackingValid)
        {
            if(State==SequenceState.Running && engine.TrialsClosed!=closedSeen)
            {
                closedSeen=engine.TrialsClosed;var outcome=engine.LastOutcome;var done=running;running=null;
                done.result=outcome.reachedEnd?SequenceTable.Completed:SequenceTable.Stopped;done.valid=outcome.valid;done.closed_s=outcome.closed_s;
                attempts.Add(done);SaveTable();
                Event(now,"trial_close",new CloseEvent{row=done.row.number,attempt=done.attempt,result=done.result,trial_valid=done.valid});
                // A stopped trial is usually run again, so the session stays at its row.
                if(outcome.reachedEnd){Position++;Arrive(now,outcome.valid);}
                else State=SequenceState.Waiting;
            }
            if(State!=SequenceState.AutoWait)return;
            AutoRemaining=Math.Max(0,autoStart-now);
            if(now<autoStart)return;
            try{Start(now,trackingValid,true);}
            catch(Exception){/* Message holds the reason and the event is logged; the trial now waits for the operator. */}
        }
        /// <summary>Closes the session log and puts back the display, the transition settings and the trial index of before the session (spec §5.2, §8).</summary>
        public void Close(double now)
        {
            if(State==SequenceState.Closed)return;
            if(State==SequenceState.Running || engine.Active)throw new InvalidOperationException("Stop the active trial first.");
            var config=engine.Config;var display=JsonUtility.FromJson<DisplayState>(displayBefore);
            engine.ChangeDisplay(s=>{s.linked=display.linked;s.self=display.self;s.other=display.other;s.revision++;});
            config.transition=JsonUtility.FromJson<TransitionSettings>(transitionBefore);config.trialIndex=trialIndexBefore;
            Shut(now,true);
        }
        /// <summary>Ends the log without touching the engine, for when the application itself is going away.</summary>
        public void Abandon(double now){if(State!=SequenceState.Closed)Shut(now,false);}
        private void Shut(double now,bool closedByOperator)
        {
            Event(now,"session_close",new EndEvent{finished=file.finished});events.Dispose();
            file.closed=closedByOperator;file.closed_utc=DateTime.UtcNow.ToString("O");file.closed_s=now;SaveFile();
            State=SequenceState.Closed;AutoRemaining=0;
        }
    }
}
