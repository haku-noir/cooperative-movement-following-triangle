using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace FullBodyFollow.Tests
{
    // Trial sequences (docs/trial_sequence_spec.md §9.1): the plan file, the seeds, the display names, the sequence file,
    // and a session that runs the rows as trials in transition mode and logs them.
    public class SequenceTests
    {
        private const string Rec="REC";
        private string directory;
        [SetUp] public void SetUp(){directory=Path.Combine(Path.GetTempPath(),"fullbody-sequence-test-"+Guid.NewGuid().ToString("N"));}
        [TearDown] public void TearDown(){if(Directory.Exists(directory))Directory.Delete(directory,true);}

        private const string Header="block,kind,condition,display,recording,first,last,rate,hold_min_s,hold_max_s,seed,note";
        private static string Text(params string[] lines)=>string.Join("\n",lines)+"\n";
        private static byte[] Bytes(params string[] lines)=>Encoding.UTF8.GetBytes(Text(lines));
        private static string Trial(int block,string condition,string display,int first,int last,string rest="1,2,4,,",string kind="main",string recording=Rec)=>
            block+","+kind+","+condition+","+display+","+recording+","+first+","+last+","+rest;
        // The four sample transitions under the name REC, without any file on disk.
        private static readonly Lazy<TransitionFile> SampleFile=new Lazy<TransitionFile>(()=>
            TransitionAnalysis.Analyze(TransitionDemo.Sample(Rec),new VertexDefinition(),new TransitionDetection(),new TransitionView()));
        private static SequenceSource Memory(string name)
        {
            if(name!=Rec)throw new InvalidDataException("No recording \""+name+"\".");
            return new SequenceSource{file=SampleFile.Value,sha256="0123"};
        }
        private static TrialSequence Build(byte[] plan,string participant="P01",int baseSeed=5)=>TrialSequence.Build(plan,"plan",participant,baseSeed,Memory);
        private static int LineOf(Exception error)
        {
            StringAssert.StartsWith("Plan line ",error.Message);string rest=error.Message.Substring("Plan line ".Length);return int.Parse(rest.Substring(0,rest.IndexOf(':')));
        }

        [Test] public void PlanReadsSettingsHeaderRowsQuotesAndComments()
        {
            var plan=SequencePlan.Parse("﻿"+Text(
                "# a comment",
                "seed_mode=row,,,",
                "advance=auto",
                "",
                "auto_gap_s=2.5",
                "first_hold_extra_s=1",
                "final_hold_s=0.5",
                // The columns in another order, with spaces around the cells.
                "block, note ,kind,display,condition,recording,last,first,rate,hold_max_s,hold_min_s,seed",
                "1,\"warm up, slowly\",practice,points,practice,REC,1,1,1,4,2,",
                "1,\"say \"\"go\"\"\",main,single_rhand_self1,right_only,REC,4,3,2,4.4,2.4,77",
                "# another comment",
                "1,\"sit down\",rest,,,,,,,,,",
                "2,,main,outline,with_outline,REC,2,1,0.5,3,3,"));
            Assert.AreEqual("row",plan.seedMode);Assert.AreEqual("auto",plan.advance);Assert.AreEqual(2.5,plan.autoGapSeconds);Assert.AreEqual(1,plan.firstHoldExtraSeconds);Assert.AreEqual(.5,plan.finalHoldSeconds);
            Assert.AreEqual(4,plan.rows.Count);CollectionAssert.AreEqual(new[]{9,10,12,13},plan.lines);
            var a=plan.rows[0];Assert.AreEqual(1,a.number);Assert.AreEqual("practice",a.kind);Assert.AreEqual("warm up, slowly",a.note);Assert.AreEqual("points",a.display);Assert.AreEqual(Rec,a.recording_id);
            Assert.AreEqual(1,a.first);Assert.AreEqual(1,a.last);Assert.AreEqual(1,a.rate);Assert.AreEqual(2,a.hold_min_s);Assert.AreEqual(4,a.hold_max_s);Assert.AreEqual(-1,a.seed);Assert.AreEqual("",a.seed_source);
            var b=plan.rows[1];Assert.AreEqual("say \"go\"",b.note,"A doubled quote inside a quoted cell is one quote.");Assert.AreEqual("right_only",b.condition);
            Assert.AreEqual(3,b.first);Assert.AreEqual(4,b.last);Assert.AreEqual(2.4,b.hold_min_s);Assert.AreEqual(4.4,b.hold_max_s);Assert.AreEqual(77,b.seed);Assert.AreEqual("plan",b.seed_source);
            var rest=plan.rows[2];Assert.IsFalse(rest.IsTrial());Assert.AreEqual(3,rest.number);Assert.AreEqual("sit down",rest.note);Assert.AreEqual("",rest.condition);Assert.AreEqual(-1,rest.seed);
            Assert.AreEqual(2,plan.rows[3].block);Assert.AreEqual(.5,plan.rows[3].rate);
            // Without settings lines the defaults apply; seed and note columns may be left out.
            var plain=SequencePlan.Parse(Text("block,kind,condition,display,recording,first,last,rate,hold_min_s,hold_max_s","1,main,c,points,REC,1,1,1,2,4"));
            Assert.AreEqual("item",plain.seedMode);Assert.AreEqual("manual",plain.advance);Assert.AreEqual(5,plain.autoGapSeconds);Assert.AreEqual(2,plain.firstHoldExtraSeconds);Assert.AreEqual(3,plain.finalHoldSeconds);
            // Windows line ends give the same rows.
            Assert.AreEqual(1,SequencePlan.Parse(Header+"\r\n"+Trial(1,"c","points",1,1)+"\r\n").rows.Count);
        }
        [Test] public void PlanErrorsNameTheirLine()
        {
            string ok=Trial(1,"c","points",1,1);
            var cases=new (int line,string[] lines)[]
            {
                (1,new[]{"colour=blue",Header,ok}),                                        // unknown setting
                (2,new[]{"advance=auto","advance=manual",Header,ok}),                      // repeated setting
                (1,new[]{"seed_mode=random",Header,ok}),
                (1,new[]{"auto_gap_s=-1",Header,ok}),
                (1,new[]{"auto_gap_s=601",Header,ok}),
                (1,new[]{"final_hold_s=61",Header,ok}),
                (1,new[]{"first_hold_extra_s=1e1",Header,ok}),                             // exponent form
                (1,new[]{ok}),                                                             // a row before the header
                (1,new[]{Header+",colour",ok}),                                            // unknown column
                (1,new[]{Header.Replace(",rate",""),ok}),                                  // missing column
                (1,new[]{Header+",note",ok}),                                              // column twice
                (2,new[]{Header,"0,main,c,points,REC,1,1,1,2,4,,"}),                       // block below 1
                (3,new[]{Header,Trial(2,"c","points",1,1),ok}),                            // block going back
                (2,new[]{Header,"1,warmup,c,points,REC,1,1,1,2,4,,"}),                     // unknown kind
                (2,new[]{Header,"1,main,,points,REC,1,1,1,2,4,,"}),                        // empty condition
                (2,new[]{Header,"1,main,\"a,b\",points,REC,1,1,1,2,4,,"}),                 // comma in the condition
                (2,new[]{Header,"1,main,c,,REC,1,1,1,2,4,,"}),                             // empty display
                (2,new[]{Header,"1,main,c,points,,1,1,1,2,4,,"}),                          // empty recording
                (2,new[]{Header,"1,main,c,points,REC,2,1,1,2,4,,"}),                       // first after last
                (2,new[]{Header,"1,main,c,points,REC,0,1,1,2,4,,"}),
                (2,new[]{Header,"1,main,c,points,REC,1.5,2,1,2,4,,"}),                     // not a whole number
                (2,new[]{Header,"1,main,c,points,REC,1,1,5,2,4,,"}),                       // rate above 4
                (2,new[]{Header,"1,main,c,points,REC,1,1,0.2,2,4,,"}),                     // rate below 0.25
                (2,new[]{Header,"1,main,c,points,REC,1,1,1,4,2,,"}),                       // shortest hold above the longest
                (2,new[]{Header,"1,main,c,points,REC,1,1,1,2,61,,"}),
                (2,new[]{Header,"1,main,c,points,REC,1,1,\"1,5\",2,4,,"}),                 // decimal comma
                (2,new[]{Header,"1,main,c,points,REC,1,1,1.23456789,2,4,,"}),              // more digits than are kept
                (2,new[]{Header,"1,main,c,points,REC,1,1,1,2,4,-3,"}),                     // negative seed
                (2,new[]{Header,"1,main,c,points,REC,1,1,1,2,4,2147483648,"}),             // seed too large
                (2,new[]{Header,"1,rest,,,,,,,2,,,"}),                                     // a rest with a hold
                (2,new[]{Header,"1,main,c,points,REC,1,1,1,2,4,,,extra"}),                 // a cell outside the columns
                (2,new[]{Header,"1,main,c,poi\"nts,REC,1,1,1,2,4,,"}),                     // quote in the middle of a cell
                (2,new[]{Header,"1,main,\"c,points,REC,1,1,1,2,4,,"}),                     // unclosed quote
            };
            foreach(var (line,lines) in cases)
            {
                var error=Assert.Throws<InvalidDataException>(()=>SequencePlan.Parse(Text(lines)),string.Join(" / ",lines));
                Assert.AreEqual(line,LineOf(error),error.Message);
            }
            StringAssert.Contains("no header",Assert.Throws<InvalidDataException>(()=>SequencePlan.Parse(Text("advance=auto"))).Message);
            StringAssert.Contains("no trial",Assert.Throws<InvalidDataException>(()=>SequencePlan.Parse(Text(Header,"1,rest,,,,,,,,,,"))).Message);
            // The limits themselves are accepted.
            Assert.DoesNotThrow(()=>SequencePlan.Parse(Text("auto_gap_s=600","first_hold_extra_s=60","final_hold_s=0",Header,"1,main,c,points,REC,1,1,0.25,0,60,2147483647,","1,main,c,points,REC,1,1,4,0,0,0,")));
        }
        [Test] public void SeedsComeFromFnv1aOfTheirKey()
        {
            // Published FNV-1a 64-bit values.
            Assert.AreEqual(0xCBF29CE484222325UL,SequenceSeeds.Fnv1a64(""));Assert.AreEqual(0xAF63DC4C8601EC8CUL,SequenceSeeds.Fnv1a64("a"));Assert.AreEqual(0x85944171F73967E8UL,SequenceSeeds.Fnv1a64("foobar"));
            // The halves 0xAF63DC4C and 0x8601EC8C xor to 0x296230C0, which is already below 2^31.
            Assert.AreEqual(0x296230C0,SequenceSeeds.Seed("a"));
            // 0xCBF29CE4 xor 0x84222325 = 0x4FD0BFC1.
            Assert.AreEqual(0x4FD0BFC1,SequenceSeeds.Seed(""));
            // 0x85944171 xor 0xF73967E8 = 0x72AD2699.
            Assert.AreEqual(0x72AD2699,SequenceSeeds.Seed("foobar"));
            Assert.AreEqual("5|P01|REC|1|2",SequenceSeeds.ItemKey(5,"P01",Rec,1,2));Assert.AreEqual("5|P01|row|3",SequenceSeeds.RowKey(5,"P01",3));
            foreach(string key in new[]{"x","5|P01|REC|1|2","日本語"})Assert.That(SequenceSeeds.Seed(key),Is.GreaterThanOrEqualTo(0));
        }
        [Test] public void ItemSeedsFollowRecordingAndRangeAndRowSeedsFollowTheRow()
        {
            string[] rows={Header,Trial(1,"a","points",1,2),Trial(1,"b","single_rhand_self1",1,2,"2,2.4,4.4,,"),Trial(1,"c","points",3,4),Trial(1,"d","points",1,2,"1,2,4,123,")};
            var item=Build(Bytes(rows));
            Assert.AreEqual(SequenceSeeds.Seed("5|P01|REC|1|2"),item.rows[0].seed);Assert.AreEqual("item",item.rows[0].seed_source);
            Assert.AreEqual(item.rows[0].seed,item.rows[1].seed,"Same recording and range, another display, rate and hold range.");
            Assert.AreEqual(SequenceSeeds.Seed("5|P01|REC|3|4"),item.rows[2].seed);Assert.AreNotEqual(item.rows[0].seed,item.rows[2].seed);
            Assert.AreEqual(123,item.rows[3].seed,"A seed written in the plan is used as it is.");Assert.AreEqual("plan",item.rows[3].seed_source);
            Assert.AreNotEqual(item.rows[0].seed,Build(Bytes(rows),"P02").rows[0].seed);Assert.AreNotEqual(item.rows[0].seed,Build(Bytes(rows),"P01",6).rows[0].seed);
            var row=Build(Bytes(new[]{"seed_mode=row"}.Concat(rows).ToArray()));
            Assert.AreEqual(SequenceSeeds.Seed("5|P01|row|1"),row.rows[0].seed);Assert.AreEqual(SequenceSeeds.Seed("5|P01|row|2"),row.rows[1].seed);Assert.AreEqual("row",row.rows[1].seed_source);
            Assert.AreNotEqual(row.rows[0].seed,row.rows[1].seed);Assert.AreEqual(123,row.rows[3].seed);
            // The same seed gives the same position inside the row's own hold range.
            var first=TransitionSchedule.Build(SampleFile.Value,item.Settings(item.rows[0]),item.rows[0].seed,false);
            var second=TransitionSchedule.Build(SampleFile.Value,item.Settings(item.rows[1]),item.rows[1].seed,false);
            Assert.AreEqual(first.holds[1]-2,second.holds[1]-2.4,1e-12);
        }
        [Test] public void DisplayNamesGiveTheirStates()
        {
            bool[] all={true,true,true,true,true},rightHand={false,false,true,false,false};
            var points=SequenceDisplays.Resolve("points");
            CollectionAssert.AreEqual(all,points.other.vertices);CollectionAssert.AreEqual(all,points.self.vertices);Assert.IsFalse(points.other.edges.Any(x=>x));Assert.IsFalse(points.self.edges.Any(x=>x));
            var outline=SequenceDisplays.Resolve("outline");
            CollectionAssert.AreEqual(all,outline.other.vertices);CollectionAssert.AreEquivalent(DisplayState.Perimeter,Enumerable.Range(0,10).Where(i=>outline.other.edges[i]).ToArray());
            Assert.IsFalse(outline.self.edges.Any(x=>x),"The own side keeps its five points only.");CollectionAssert.AreEqual(all,outline.self.vertices);
            var every=SequenceDisplays.Resolve("all_edges");Assert.IsTrue(every.other.edges.All(x=>x));Assert.IsFalse(every.self.edges.Any(x=>x));
            var one=SequenceDisplays.Resolve("single_rhand_self1");CollectionAssert.AreEqual(rightHand,one.other.vertices);CollectionAssert.AreEqual(rightHand,one.self.vertices);
            var five=SequenceDisplays.Resolve("single_rhand_self5");CollectionAssert.AreEqual(rightHand,five.other.vertices);CollectionAssert.AreEqual(all,five.self.vertices);
            for(int j=0;j<5;j++)
            {
                var single=SequenceDisplays.Resolve("single_"+RenderCsv.Vertices[j]+"_self1");
                CollectionAssert.AreEqual(Enumerable.Range(0,5).Select(i=>i==j).ToArray(),single.other.vertices,RenderCsv.Vertices[j]);
            }
            foreach(var d in new[]{points,outline,every,one,five})
                foreach(var side in new[]{d.self,d.other}){Assert.IsTrue(side.enabled);Assert.IsFalse(side.midpoints.Any(x=>x));Assert.IsFalse(side.midlines.Any(x=>x));Assert.AreEqual(10,side.edges.Length);}
            foreach(string unknown in new[]{"Points","lines","single_tail_self1","single_rhand","single__self1","single_rhand_self2",""})
                Assert.Throws<ArgumentException>(()=>SequenceDisplays.Resolve(unknown),unknown);
            // The display that is not built yet has a name, and says so.
            StringAssert.Contains("not implemented",Assert.Throws<NotSupportedException>(()=>SequenceDisplays.Resolve("unconnected")).Message);
            var refused=Assert.Throws<InvalidDataException>(()=>Build(Bytes(Header,Trial(1,"a","points",1,1),Trial(1,"b","unconnected",1,1))));
            Assert.AreEqual(3,LineOf(refused));StringAssert.Contains("not implemented",refused.Message);
            Assert.AreEqual(2,LineOf(Assert.Throws<InvalidDataException>(()=>Build(Bytes(Header,Trial(1,"a","dots",1,1))))));
        }
        [Test] public void SequenceKeepsThePlanOrderAndIsTheSameForTheSameInputs()
        {
            byte[] plan=Bytes("advance=auto","auto_gap_s=1.5",Header,Trial(1,"z_last_in_the_alphabet","points",3,4,kind:"practice"),Trial(1,"a","single_lhand_self5",1,1),"1,rest,,,,,,,,,,pause",Trial(2,"m","points",2,3,"2,2.4,4.4,,"),Trial(2,"a","single_lhand_self5",1,1));
            var sequence=Build(plan);
            CollectionAssert.AreEqual(new[]{"z_last_in_the_alphabet","a","","m","a"},sequence.rows.Select(r=>r.condition).ToArray(),"Rows stay in the order of the plan.");
            CollectionAssert.AreEqual(new[]{1,2,3,4,5},sequence.rows.Select(r=>r.number).ToArray());CollectionAssert.AreEqual(new[]{"practice","main","rest","main","main"},sequence.rows.Select(r=>r.kind).ToArray());
            Assert.AreEqual("auto",sequence.advance);Assert.AreEqual(1.5,sequence.auto_gap_s);Assert.AreEqual("P01",sequence.participant_id);Assert.AreEqual(5,sequence.base_seed);Assert.AreEqual("plan",sequence.plan_name);
            Assert.AreEqual("1.4.0",sequence.app_version);Assert.AreEqual(TrialSequence.Sha256(plan),sequence.plan_sha256);
            CollectionAssert.AreEqual(SequencePlan.Lines(Encoding.UTF8.GetString(plan)),sequence.plan_lines);
            CollectionAssert.AreEqual(new[]{"points","single_lhand_self5"},sequence.displays.Select(d=>d.name).ToArray(),"Each display once, in the order of first use.");
            Assert.AreEqual(1,sequence.recordings.Count);Assert.AreEqual(Rec,sequence.recordings[0].recording_id);Assert.AreEqual(4,sequence.recordings[0].transitions);Assert.AreEqual("0123",sequence.recordings[0].transitions_sha256);
            Assert.AreEqual(-1,sequence.rows[2].seed);Assert.AreEqual("",sequence.rows[2].seed_source);Assert.AreEqual("pause",sequence.rows[2].note);
            // SHA-256 of the three bytes "abc", a published value.
            Assert.AreEqual("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",TrialSequence.Sha256(Encoding.ASCII.GetBytes("abc")));
            // Built again from the same inputs, the file is the same to the byte; any other input changes it.
            string json=sequence.ToJson();
            Assert.AreEqual(json,Build(plan).ToJson());
            Assert.AreNotEqual(json,Build(plan,"P02").ToJson());Assert.AreNotEqual(json,Build(plan,"P01",6).ToJson());
            Assert.AreNotEqual(json,Build(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(plan).Replace("pause","break"))).ToJson());
            string path=Path.Combine(directory,"sequences","one.json");sequence.Save(path);
            CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(json),File.ReadAllBytes(path),"UTF-8 without a byte-order mark.");
            sequence.Save(path);Assert.AreEqual(json,File.ReadAllText(path));
            var back=TrialSequence.Parse(File.ReadAllText(path));Assert.AreEqual(json,back.ToJson());
            // The settings a trial row is played with.
            var settings=back.Settings(back.rows[3]);
            Assert.IsTrue(settings.enabled);Assert.AreEqual(2,settings.first);Assert.AreEqual(3,settings.last);Assert.AreEqual(2f,settings.rate);Assert.AreEqual(2.4f,settings.holdMinSeconds);Assert.AreEqual(4.4f,settings.holdMaxSeconds);
            Assert.AreEqual(2f,settings.firstHoldExtraSeconds);Assert.AreEqual(3f,settings.finalHoldSeconds);Assert.AreEqual(back.rows[3].seed,settings.seed);
        }
        [Test] public void BuildChecksRecordingsRangesAndNames()
        {
            Assert.AreEqual(3,LineOf(Assert.Throws<InvalidDataException>(()=>Build(Bytes(Header,Trial(1,"a","points",1,1),Trial(1,"b","points",1,1,recording:"OTHER"))))));
            var beyond=Assert.Throws<InvalidDataException>(()=>Build(Bytes(Header,Trial(1,"a","points",4,5))));Assert.AreEqual(2,LineOf(beyond));
            Assert.DoesNotThrow(()=>Build(Bytes(Header,Trial(1,"a","points",1,4))));
            Assert.Throws<ArgumentException>(()=>Build(Bytes(Header,Trial(1,"a","points",1,1)),"P/01"));Assert.Throws<ArgumentException>(()=>Build(Bytes(Header,Trial(1,"a","points",1,1)),"P|01"));
            Assert.Throws<ArgumentException>(()=>Build(Bytes(Header,Trial(1,"a","points",1,1)),""));Assert.Throws<ArgumentException>(()=>Build(Bytes(Header,Trial(1,"a","points",1,1)),"P01",-1));
            // A saved file that was edited into something inconsistent is refused when it is read.
            var good=Build(Bytes(Header,Trial(1,"a","points",1,2),"1,rest,,,,,,,,,,",Trial(2,"b","points",3,4)));
            foreach(Action<TrialSequence> damage in new Action<TrialSequence>[]{s=>s.rows[1].number=5,s=>s.rows[2].block=0,s=>s.rows[0].display="outline",s=>s.rows[0].recording_id="OTHER",s=>s.rows[0].last=5,s=>s.rows[0].rate=9,
                s=>s.rows[0].seed=-1,s=>s.rows[0].kind="warmup",s=>s.rows[0].condition="",s=>s.advance="sometimes",s=>s.auto_gap_s=-1,s=>s.displays[0].other.vertices=new bool[4],s=>s.participant_id="",s=>s.rows.Clear()})
            {
                var copy=JsonUtility.FromJson<TrialSequence>(good.ToJson());damage(copy);
                Assert.Throws(Is.InstanceOf<Exception>(),()=>TrialSequence.Parse(copy.ToJson()));
            }
            Assert.Throws<InvalidDataException>(()=>TrialSequence.Parse(good.ToJson().Replace("fullbodyfollow-sequence","something-else")));
            Assert.DoesNotThrow(()=>TrialSequence.Parse(good.ToJson()));
        }

        // ---- A session: the rows run as trials through the real engine, fed by hand. ----
        private sealed class TestSource:QueuedSource
        {
            public override void Start(){connected=true;}public override void Tick(double now){}
            public void Emit(RawFrame f){Enqueue(f);}
            public override void Dispose(){connected=false;}
        }
        // An aligned engine and a clock of the test's own that only moves forward, so that several trials can follow one another.
        private sealed class Rig:IDisposable
        {
            public readonly AppConfig config=new AppConfig{skeleton=Skeleton.Mock(),input=InputKind.Synthetic,participantId="SOMEONE",countdownSeconds=0};
            public readonly SessionEngine engine;
            public readonly TestSource source=new TestSource();
            public double now;
            private long tp=1000;
            public Rig(string root)
            {
                var clock=new SessionClock();engine=new SessionEngine(config,clock,root,.3f);engine.Connect(source);now=clock.Now+1;
                Emit(Vector3.up);engine.Tick(now,Vector3.up,Quaternion.identity,true);engine.SetManualAlignment(default);
            }
            public void Emit(Vector3 pelvis){tp+=17;var f=RawFrame.Identity(pelvis,tp);f.recvTime=now;source.Emit(f);}
            /// <summary>Feeds the three still seconds of the trial that was just opened; the playback then starts (the countdown is zero).</summary>
            public void Begin()
            {
                // The engine started the still interval at its own clock; the test's clock must not be behind it.
                now=Math.Max(now,engine.Clock.Now)+.01;
                for(int i=0;i<200;i++){now+=1/60.0;Emit(Vector3.up);}
                now+=.5;engine.Tick(now,Vector3.up,Quaternion.identity,true);Assert.AreEqual(SessionPhase.Following,engine.Phase);
            }
            /// <summary>Lets the open trial play: to its own end, or for the given seconds and then stopped by the operator.</summary>
            public void Play(SequenceRunner run,double? stopAfter=null,bool jump=false)
            {
                Begin();double started=now;
                // Out and back again, so that the next trial does not begin with a jump of its own.
                if(jump){Emit(Vector3.up+Vector3.right);Emit(Vector3.up);}
                for(int k=0;engine.Phase==SessionPhase.Following && k<20000;k++)
                {
                    now+=1/90.0;engine.Tick(now,Vector3.up,Quaternion.identity,true);engine.LogRender(now+.0005,Vector3.up,Quaternion.identity,true);
                    if(stopAfter.HasValue && now-started>=stopAfter.Value)engine.Stop();
                }
                Assert.AreEqual(SessionPhase.Setup,engine.Phase);now+=.01;run.Tick(now,true);
            }
            public void Dispose(){engine.Dispose();}
        }
        private string SampleRecording()
        {
            string recording=TransitionDemo.Write(directory);
            TransitionAnalysis.Analyze(Recording.Load(recording),new VertexDefinition(),new TransitionDetection(),new TransitionView()).Save(recording);return recording;
        }
        // Short holds, so that a trial takes a few simulated seconds.
        private static string Quick(int block,string condition,string display,int first,int last,string kind="main",string id=Rec)=>Trial(block,condition,display,first,last,"4,0.2,0.4,,",kind,id);
        private string SaveSequence(string recording,params string[] lines)
        {
            string id=Path.GetFileName(recording);
            var all=new List<string>{"first_hold_extra_s=0.2","final_hold_s=0.3"};all.AddRange(lines.Select(l=>l.Replace(","+Rec+",",","+id+",")));
            var sequence=TrialSequence.Build(Encoding.UTF8.GetBytes(Text(all.ToArray())),"plan","P07",11,TrialSequence.FromDisk(Path.Combine(directory,"recordings")));
            string path=Path.Combine(directory,"sequences","P07_plan_11.json");sequence.Save(path);return path;
        }
        private static List<Dictionary<string,string>> Table(SequenceRunner run)
        {
            var lines=File.ReadAllLines(Path.Combine(run.DirectoryPath,"session_trials.csv"));Assert.AreEqual(SequenceTable.Header(),lines[0]);var header=lines[0].Split(',');
            return lines.Skip(1).Select(line=>{var v=line.Split(',');Assert.AreEqual(header.Length,v.Length,line);return Enumerable.Range(0,header.Length).ToDictionary(i=>header[i],i=>v[i]);}).ToList();
        }
        private static List<string> EventTypes(SequenceRunner run)=>
            File.ReadAllLines(Path.Combine(run.DirectoryPath,"session_events.csv")).Skip(1).Select(line=>line.Split(',')[1].Trim('"')).ToList();
        private SessionMetadata Meta(string trialFolder)=>JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(directory,"trials",trialFolder,"meta.json")));

        [Test] public void SessionRunsTheRowsInOrderWithTheirDisplayAndSettingsAndLogsThem()
        {
            string recording=SampleRecording();string id=Path.GetFileName(recording);
            string path=SaveSequence(recording,Header,Quick(1,"warm_up","points",1,1,"practice"),Quick(1,"five","outline",1,2),"1,rest,,,,,,,,,,pause",Quick(2,"right_one","single_rhand_self1",3,4),Quick(2,"right_five","single_rhand_self5",3,4));
            var sequence=TrialSequence.Parse(File.ReadAllText(path));
            using(var rig=new Rig(directory))
            {
                var config=rig.config;
                // What is shown and set before the session comes back when it is closed.
                rig.engine.ChangeDisplay(s=>s.Preset(2,true));config.transition=new TransitionSettings{rate=3,first=2,last=2,seed=9};config.trialIndex=40;
                string displayBefore=JsonUtility.ToJson(config.display.other),selfBefore=JsonUtility.ToJson(config.display.self);
                var run=new SequenceRunner(rig.engine,directory,path,rig.now);
                Assert.AreEqual(SequenceState.Waiting,run.State);Assert.AreEqual(1,run.Row.number);Assert.AreEqual("P07",config.participantId,"The participant is the one the sequence was built for.");
                Assert.AreEqual(5,run.PlannedSeconds.Length);Assert.That(run.PlannedSeconds[0],Is.GreaterThan(0));Assert.AreEqual(0,run.PlannedSeconds[2]);
                Assert.IsTrue(Directory.Exists(run.DirectoryPath));StringAssert.StartsWith("P07_",run.SessionId);Assert.AreEqual(Path.Combine(directory,"sessions",run.SessionId),run.DirectoryPath);
                CollectionAssert.AreEqual(File.ReadAllBytes(path),File.ReadAllBytes(Path.Combine(run.DirectoryPath,"sequence.json")));
                var folders=new List<string>();
                foreach(int number in new[]{1,2,4,5})
                {
                    if(number==4)
                    {
                        Assert.AreEqual(SequenceState.Rest,run.State);Assert.AreEqual(3,run.Row.number);
                        Assert.Throws<InvalidOperationException>(()=>run.Start(rig.now,true),"A rest is not a trial.");
                        run.EndRest(rig.now);
                    }
                    var row=sequence.rows[number-1];
                    Assert.AreEqual(SequenceState.Waiting,run.State);Assert.AreEqual(number,run.Row.number);
                    run.Start(rig.now,true);Assert.AreEqual(SequenceState.Running,run.State);
                    // The row's display, range, rate, holds and seed are in force, and the trial is numbered after the row.
                    var display=SequenceDisplays.Resolve(row.display);
                    CollectionAssert.AreEqual(display.other.vertices,config.display.other.vertices);CollectionAssert.AreEqual(display.other.edges,config.display.other.edges);CollectionAssert.AreEqual(display.self.vertices,config.display.self.vertices);
                    Assert.IsFalse(config.display.linked);Assert.AreEqual(row.number,config.trialIndex);
                    var plan=rig.engine.Transitions;var expected=TransitionSchedule.Build(TransitionFile.Load(recording),sequence.Settings(row),row.seed,false);
                    Assert.AreEqual(row.first,plan.first);Assert.AreEqual(row.last,plan.last);Assert.AreEqual(4,plan.rate);Assert.AreEqual(row.seed,plan.seed);Assert.IsFalse(plan.seed_auto);
                    CollectionAssert.AreEqual(expected.holds,plan.holds);Assert.AreEqual(expected.total_s,run.PlannedSeconds[number-1],1e-12);
                    Assert.Throws<InvalidOperationException>(()=>run.Skip(rig.now),"Nothing but the trial itself happens while it runs.");Assert.Throws<InvalidOperationException>(()=>run.Close(rig.now));
                    string folder=Path.GetFileName(rig.engine.LastSavedDirectory);folders.Add(folder);StringAssert.StartsWith("P07_"+row.number+"_",folder);
                    rig.Play(run);
                }
                Assert.AreEqual(SequenceState.Finished,run.State);Assert.IsNull(run.Row);Assert.Throws<InvalidOperationException>(()=>run.Start(rig.now,true));
                run.Close(rig.now);Assert.AreEqual(SequenceState.Closed,run.State);Assert.IsFalse(run.Open);
                Assert.AreEqual(displayBefore,JsonUtility.ToJson(config.display.other));Assert.AreEqual(selfBefore,JsonUtility.ToJson(config.display.self));
                Assert.AreEqual(3f,config.transition.rate);Assert.AreEqual(9,config.transition.seed);Assert.IsFalse(config.transition.enabled);Assert.AreEqual(40,config.trialIndex);
                // The session's table: one line per attempt, in the order they were run.
                var table=Table(run);Assert.AreEqual(4,table.Count);
                for(int i=0;i<4;i++)
                {
                    var row=sequence.rows[new[]{0,1,3,4}[i]];var line=table[i];
                    Assert.AreEqual(row.number.ToString(),line["row"]);Assert.AreEqual(row.block.ToString(),line["block"]);Assert.AreEqual(row.kind,line["kind"]);Assert.AreEqual(row.condition,line["condition"]);Assert.AreEqual(row.display,line["display"]);
                    Assert.AreEqual(id,line["recording_id"]);Assert.AreEqual(row.first.ToString(),line["first"]);Assert.AreEqual(row.last.ToString(),line["last"]);Assert.AreEqual("4",line["rate"]);Assert.AreEqual("0.2",line["hold_min_s"]);Assert.AreEqual("0.4",line["hold_max_s"]);
                    Assert.AreEqual(row.seed.ToString(),line["seed"]);Assert.AreEqual("1",line["attempt"]);Assert.AreEqual("completed",line["result"]);Assert.AreEqual("1",line["trial_valid"]);Assert.AreEqual("0",line["superseded"]);Assert.AreEqual(folders[i],line["trial_folder"]);
                    // Every trial carries its row in its own metadata, and started with the row's display.
                    var meta=Meta(folders[i]);
                    Assert.AreEqual(run.SessionId,meta.session_id);Assert.AreEqual(row.number,meta.sequence_row);Assert.AreEqual(row.block,meta.sequence_block);Assert.AreEqual(row.kind,meta.sequence_kind);Assert.AreEqual(row.condition,meta.condition);
                    Assert.AreEqual(row.display,meta.display_name);Assert.AreEqual(1,meta.attempt);Assert.AreEqual(row.number,meta.trial_index);Assert.AreEqual("P07",meta.participant_id);Assert.AreEqual("1.4.0",meta.app_version);
                    Assert.AreEqual("transitions",meta.playback_mode);Assert.AreEqual(row.seed,meta.transition_seed);Assert.AreEqual(row.first,meta.transition_first);Assert.AreEqual(row.last,meta.transition_last);Assert.AreEqual(4,meta.playback_rate);
                    Assert.IsTrue(meta.completed);Assert.IsTrue(meta.trial_valid);
                    CollectionAssert.AreEqual(SequenceDisplays.Resolve(row.display).other.vertices,meta.settings.display.other.vertices);CollectionAssert.AreEqual(SequenceDisplays.Resolve(row.display).other.edges,meta.settings.display.other.edges);
                    CollectionAssert.AreEqual(SequenceDisplays.Resolve(row.display).self.vertices,meta.settings.display.self.vertices);
                    Assert.AreEqual(.2f,meta.settings.transition.holdMinSeconds);Assert.AreEqual(.3f,meta.settings.transition.finalHoldSeconds);Assert.AreEqual(.2f,meta.settings.transition.firstHoldExtraSeconds);
                    Assert.IsTrue(File.Exists(Path.Combine(directory,"trials",folders[i],"transitions.csv")));
                }
                CollectionAssert.AreEqual(new[]{"session_open","trial_open","trial_close","trial_open","trial_close","rest_start","rest_end","trial_open","trial_close","trial_open","trial_close","sequence_finished","session_close"},EventTypes(run));
                var session=JsonUtility.FromJson<SequenceSessionFile>(File.ReadAllText(Path.Combine(run.DirectoryPath,"session.json")));
                Assert.AreEqual(SequenceSessionFile.Format,session.format);Assert.AreEqual(run.SessionId,session.session_id);Assert.AreEqual("P07",session.participant_id);Assert.AreEqual(path,session.sequence_file);
                Assert.AreEqual(TrialSequence.Sha256(File.ReadAllBytes(path)),session.sequence_sha256);Assert.AreEqual(5,session.rows);Assert.AreEqual("manual",session.advance);Assert.AreEqual("1.4.0",session.app_version);
                Assert.IsTrue(session.finished);Assert.IsTrue(session.closed);Assert.That(session.closed_s,Is.GreaterThan(session.opened_s));
                // A trial started by hand afterwards carries no row.
                config.transition=new TransitionSettings{enabled=true,first=1,last=1,seed=3};rig.engine.BeginTransitionFollowing(recording);string plain=Path.GetFileName(rig.engine.LastSavedDirectory);rig.engine.Stop();
                var untagged=Meta(plain);Assert.AreEqual("",untagged.session_id);Assert.AreEqual(0,untagged.sequence_row);Assert.AreEqual(0,untagged.attempt);Assert.AreEqual("",untagged.condition);Assert.AreEqual("",untagged.display_name);
            }
        }
        [Test] public void StoppedTrialStaysAtItsRowAndRedoCountsAttempts()
        {
            string recording=SampleRecording();
            string path=SaveSequence(recording,Header,Quick(1,"a","points",1,2),Quick(1,"b","points",3,4));
            using(var rig=new Rig(directory))
            {
                var run=new SequenceRunner(rig.engine,directory,path,rig.now);
                // Stopped during the playback: the session stays at row 1, and its next start is the second attempt with the same seed.
                run.Start(rig.now,true);var firstHolds=rig.engine.Transitions.holds.ToArray();rig.Play(run,.3);
                Assert.AreEqual(SequenceState.Waiting,run.State);Assert.AreEqual(1,run.Row.number);Assert.AreEqual(2,run.NextAttempt(run.Row));
                // Stopped before the playback began (during the three still seconds): also an attempt, invalid by the engine's own rule.
                run.Start(rig.now,true);rig.engine.Stop();rig.now+=.01;run.Tick(rig.now,true);
                Assert.AreEqual(1,run.Row.number);Assert.AreEqual(3,run.NextAttempt(run.Row));
                run.Start(rig.now,true);CollectionAssert.AreEqual(firstHolds,rig.engine.Transitions.holds,"Every attempt of a row has the same holds.");rig.Play(run);
                Assert.AreEqual(2,run.Row.number);
                run.Start(rig.now,true);rig.Play(run);Assert.AreEqual(SequenceState.Finished,run.State);
                // Redo goes back to the last trial that was run, whatever the session is at.
                run.Redo(rig.now);Assert.AreEqual(SequenceState.Waiting,run.State);Assert.AreEqual(2,run.Row.number);Assert.AreEqual(2,run.NextAttempt(run.Row));
                run.Start(rig.now,true);rig.Play(run);Assert.AreEqual(SequenceState.Finished,run.State);
                run.Close(rig.now);
                var table=Table(run);
                CollectionAssert.AreEqual(new[]{"1","1","1","2","2"},table.Select(l=>l["row"]).ToArray());CollectionAssert.AreEqual(new[]{"1","2","3","1","2"},table.Select(l=>l["attempt"]).ToArray());
                CollectionAssert.AreEqual(new[]{"stopped","stopped","completed","completed","completed"},table.Select(l=>l["result"]).ToArray());
                CollectionAssert.AreEqual(new[]{"1","0","1","1","1"},table.Select(l=>l["trial_valid"]).ToArray(),"A trial stopped before its playback is invalid; one stopped during it is not.");
                CollectionAssert.AreEqual(new[]{"1","1","0","1","0"},table.Select(l=>l["superseded"]).ToArray());
                for(int i=0;i<table.Count;i++){var meta=Meta(table[i]["trial_folder"]);Assert.AreEqual(int.Parse(table[i]["attempt"]),meta.attempt);Assert.AreEqual(int.Parse(table[i]["row"]),meta.sequence_row);}
                CollectionAssert.Contains(EventTypes(run),"redo");Assert.AreEqual(1,EventTypes(run).Count(t=>t=="sequence_finished"),"Finishing again after a redo is not a second end.");
            }
        }
        [Test] public void SkipJumpAndFailedStartsAreLoggedWithoutCountingAnAttempt()
        {
            string recording=SampleRecording();
            string path=SaveSequence(recording,Header,Quick(1,"a","points",1,1),Quick(1,"b","points",2,2),"1,rest,,,,,,,,,,",Quick(2,"c","points",3,3),Quick(2,"d","single_head_self1",4,4));
            using(var rig=new Rig(directory))
            {
                rig.engine.ChangeDisplay(s=>s.Preset(1,true));string shown=JsonUtility.ToJson(rig.config.display.other);
                var run=new SequenceRunner(rig.engine,directory,path,rig.now);
                // No tracking: nothing starts, nothing is counted, and the display is as it was.
                var failed=Assert.Throws<InvalidOperationException>(()=>run.Start(rig.now,false));StringAssert.Contains("tracking",failed.Message);
                Assert.AreEqual(SequenceState.Waiting,run.State);Assert.AreEqual(1,run.NextAttempt(run.Row));Assert.AreEqual(failed.Message,run.Message);Assert.IsFalse(rig.engine.Active);Assert.IsNull(rig.engine.NextTag);
                Assert.AreEqual(shown,JsonUtility.ToJson(rig.config.display.other));
                run.Skip(rig.now);Assert.AreEqual(2,run.Row.number);
                run.Jump(5,rig.now);Assert.AreEqual(5,run.Row.number);Assert.AreEqual(SequenceState.Waiting,run.State);
                Assert.Throws<ArgumentException>(()=>run.Jump(0,rig.now));Assert.Throws<ArgumentException>(()=>run.Jump(6,rig.now));
                run.Jump(3,rig.now);Assert.AreEqual(SequenceState.Rest,run.State);Assert.Throws<InvalidOperationException>(()=>run.Skip(rig.now),"A rest is ended, not skipped.");
                run.Advance(rig.now,true);Assert.AreEqual(4,run.Row.number);Assert.AreEqual(SequenceState.Waiting,run.State);
                Assert.Throws<InvalidOperationException>(()=>run.Redo(rig.now),"Nothing has been run yet.");
                run.Advance(rig.now,true);Assert.AreEqual(SequenceState.Running,run.State);rig.Play(run);Assert.AreEqual(5,run.Row.number);
                // The saved transitions are replaced while the session is open: the next trial does not start.
                var file=TransitionFile.Load(recording);file.created_utc="later";file.Save(recording);
                StringAssert.Contains("Build the sequence again",Assert.Throws<InvalidDataException>(()=>run.Start(rig.now,true)).Message);Assert.AreEqual(1,run.NextAttempt(run.Row));
                // The session can be closed before its end; it is then not finished.
                run.Close(rig.now);
                var table=Table(run);Assert.AreEqual(2,table.Count);
                Assert.AreEqual("skipped",table[0]["result"]);Assert.AreEqual("0",table[0]["attempt"]);Assert.AreEqual("",table[0]["trial_folder"]);Assert.AreEqual("",table[0]["trial_valid"]);Assert.AreEqual("1",table[0]["row"]);
                Assert.AreEqual("completed",table[1]["result"]);Assert.AreEqual("4",table[1]["row"]);Assert.AreEqual("1",table[1]["attempt"]);
                CollectionAssert.AreEqual(new[]{"session_open","trial_start_failed","skip","jump","jump","rest_start","rest_end","trial_open","trial_close","trial_start_failed","session_close"},EventTypes(run));
                var session=JsonUtility.FromJson<SequenceSessionFile>(File.ReadAllText(Path.Combine(run.DirectoryPath,"session.json")));Assert.IsFalse(session.finished);Assert.IsTrue(session.closed);
                // And a session is not opened at all on a sequence whose recording changed since it was built.
                StringAssert.Contains("Build the sequence again",Assert.Throws<InvalidDataException>(()=>new SequenceRunner(rig.engine,directory,path,rig.now)).Message);
                Assert.Throws<InvalidDataException>(()=>new SequenceRunner(rig.engine,directory,Path.Combine(directory,"missing.json"),rig.now));
            }
        }
        [Test] public void TrialsStartByThemselvesOnlyInsideABlockAfterACompletedValidTrial()
        {
            string recording=SampleRecording();
            string path=SaveSequence(recording,"advance=auto","auto_gap_s=5",Header,Quick(1,"a","points",1,1),Quick(1,"b","points",2,2),Quick(1,"c","points",3,3),Quick(2,"d","points",4,4),Quick(2,"e","points",1,1),Quick(2,"f","points",2,2),Quick(2,"g","points",3,3));
            using(var rig=new Rig(directory))
            {
                var run=new SequenceRunner(rig.engine,directory,path,rig.now);
                Assert.AreEqual(SequenceState.Waiting,run.State,"The first trial of a session waits for the operator.");
                run.Tick(rig.now+100,true);Assert.AreEqual(SequenceState.Waiting,run.State);
                run.Start(rig.now,true);rig.Play(run);
                // Same block, completed and valid: the next trial starts five seconds later.
                Assert.AreEqual(SequenceState.AutoWait,run.State);Assert.AreEqual(2,run.Row.number);Assert.AreEqual(5,run.AutoRemaining,1e-9);
                double arrived=rig.now;
                run.Tick(arrived+4.9,true);Assert.AreEqual(SequenceState.AutoWait,run.State);Assert.AreEqual(.1,run.AutoRemaining,1e-6);Assert.IsFalse(rig.engine.Active);
                rig.now=arrived+5;run.Tick(rig.now,true);Assert.AreEqual(SequenceState.Running,run.State);Assert.IsTrue(rig.engine.Active);Assert.AreEqual(2,rig.engine.Transitions.first);
                rig.Play(run);
                // The operator may start it early …
                Assert.AreEqual(SequenceState.AutoWait,run.State);run.Advance(rig.now,true);Assert.AreEqual(SequenceState.Running,run.State);rig.Play(run);
                // … and a new block always waits.
                Assert.AreEqual(SequenceState.Waiting,run.State);Assert.AreEqual(4,run.Row.number);run.Tick(rig.now+100,true);Assert.AreEqual(SequenceState.Waiting,run.State);
                run.Start(rig.now,true);rig.Play(run);
                // The countdown can be cancelled; the trial then waits.
                Assert.AreEqual(SequenceState.AutoWait,run.State);run.HoldAuto(rig.now);Assert.AreEqual(SequenceState.Waiting,run.State);run.Tick(rig.now+100,true);Assert.AreEqual(SequenceState.Waiting,run.State);
                // A trial that became invalid (here a jump of the body position) is completed but not followed by an automatic start.
                run.Start(rig.now,true);rig.Play(run,jump:true);
                Assert.AreEqual(6,run.Row.number);Assert.AreEqual(SequenceState.Waiting,run.State);Assert.IsFalse(run.Attempts.Last().valid);Assert.AreEqual("completed",run.Attempts.Last().result);
                // Neither is a stopped trial, nor a redo.
                run.Start(rig.now,true);rig.Play(run,.2);Assert.AreEqual(SequenceState.Waiting,run.State);Assert.AreEqual(6,run.Row.number);
                run.Start(rig.now,true);rig.Play(run);Assert.AreEqual(SequenceState.AutoWait,run.State);Assert.AreEqual(7,run.Row.number);
                // When the automatic start fails, the session waits and says why.
                double due=rig.now+5;rig.now=due;run.Tick(due,false);
                Assert.AreEqual(SequenceState.Waiting,run.State);StringAssert.Contains("tracking",run.Message);Assert.IsFalse(rig.engine.Active);
                run.Redo(rig.now);Assert.AreEqual(SequenceState.Waiting,run.State);Assert.AreEqual(6,run.Row.number);
                run.Close(rig.now);
                var types=EventTypes(run);
                Assert.AreEqual(4,types.Count(t=>t=="auto_wait"));Assert.AreEqual(1,types.Count(t=>t=="auto_cancelled"));Assert.AreEqual(1,types.Count(t=>t=="trial_start_failed"));
                string events=File.ReadAllText(Path.Combine(run.DirectoryPath,"session_events.csv"));
                StringAssert.Contains("\"\"automatic\"\":true",events);StringAssert.Contains("\"\"automatic\"\":false",events);
                // With "manual" nothing starts by itself.
                string manual=SaveSequence(recording,Header,Quick(1,"a","points",1,1),Quick(1,"b","points",2,2));
                var plain=new SequenceRunner(rig.engine,directory,manual,rig.now);plain.Start(rig.now,true);rig.Play(plain);
                Assert.AreEqual(SequenceState.Waiting,plain.State);plain.Tick(rig.now+100,true);Assert.AreEqual(SequenceState.Waiting,plain.State);plain.Close(rig.now);
            }
        }
        [Test] public void OpeningASessionChecksTheRecordingsAgainstTheCurrentSettings()
        {
            string recording=SampleRecording();string path=SaveSequence(recording,Header,Quick(1,"a","points",1,4));
            using(var rig=new Rig(directory))
            {
                // The transitions were saved with hands; displaying wrists would show other points than were checked.
                rig.config.vertices.useWrists=true;
                Assert.Throws<InvalidDataException>(()=>new SequenceRunner(rig.engine,directory,path,rig.now));
                Assert.IsFalse(Directory.Exists(Path.Combine(directory,"sessions")),"A refused session leaves no folder.");
                rig.config.vertices.useWrists=false;
                // A sequence that names a recording which is not there.
                var moved=TrialSequence.Parse(File.ReadAllText(path));moved.recordings[0].recording_id="GONE";moved.rows[0].recording_id="GONE";
                string other=Path.Combine(directory,"sequences","gone.json");moved.Save(other);
                Assert.Throws<InvalidDataException>(()=>new SequenceRunner(rig.engine,directory,other,rig.now));
                // While a trial is open no session can be opened, and an open session cannot be closed over a running trial.
                var run=new SequenceRunner(rig.engine,directory,path,rig.now);run.Start(rig.now,true);
                Assert.Throws<InvalidOperationException>(()=>new SequenceRunner(rig.engine,directory,path,rig.now));
                rig.engine.Stop();run.Tick(rig.now,true);run.Close(rig.now);run.Close(rig.now);
            }
        }
    }
}
