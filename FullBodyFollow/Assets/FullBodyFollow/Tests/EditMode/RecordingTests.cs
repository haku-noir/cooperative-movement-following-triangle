using System;
using System.IO;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace FullBodyFollow.Tests
{
    public class RecordingTests
    {
        private string directory;
        [SetUp] public void SetUp(){directory=Path.Combine(Path.GetTempPath(),"fullbody-test-"+Guid.NewGuid().ToString("N"));}
        [TearDown] public void TearDown(){if(Directory.Exists(directory))Directory.Delete(directory,true);}
        private static SessionMetadata Meta()=>new SessionMetadata {kind="recording",recording_id="test",settings=new AppConfig {skeleton=Skeleton.Mock()},start_baseline=new Baseline{samples=180}};
        [Test] public void CsvRoundTripPreservesAllRawComponentsAndTimestamps()
        {
            var meta=Meta();var f=RawFrame.Identity(new Vector3(.1234567f,.9876543f,-.5555555f),1700000000123);
            f.index=55;f.recvTime=1.234567890123;f.staticIndex=11;f.callbackThreadId=19;
            for(int i=0;i<96;i++)f.q[i]=i*.01234567f;
            using(var writer=new SessionWriter(directory,meta)){writer.Frame(f,new Vector3[5]);writer.Frame(f,new Vector3[5]);writer.Finish(3);}
            var back=Recording.Load(directory).frames[0];Assert.AreEqual(f.index,back.index);Assert.AreEqual(f.recvTime,back.recvTime);
            Assert.AreEqual(f.tpMs,back.tpMs);Assert.AreEqual(f.trans,back.trans);CollectionAssert.AreEqual(f.q,back.q);Assert.AreEqual(19,back.callbackThreadId);
        }
        [Test] public void DiagnosticCaptureCanBeReplayedAsInputButNotChosenAsPartner()
        {
            var meta=Meta();meta.kind="diagnostic";meta.start_baseline=null;
            var a=RawFrame.Identity(Vector3.up,1000);var b=RawFrame.Identity(Vector3.up,1016);b.index=1;
            using(var writer=new SessionWriter(directory,meta)){writer.Frame(a,new Vector3[5]);writer.Frame(b,new Vector3[5]);writer.Finish(3);}
            Assert.AreEqual(2,Recording.LoadForReplay(directory).frames.Count);
            Assert.Throws<InvalidDataException>(()=>Recording.Load(directory));
            meta.kind="trial";File.WriteAllText(Path.Combine(directory,"meta.json"),JsonUtility.ToJson(meta));
            Assert.Throws<InvalidDataException>(()=>Recording.LoadForReplay(directory));
        }
        [Test] public void PlaybackUsesTpAndInterpolatesAfterRecomputingDefinitions()
        {
            var a=RawFrame.Identity(Vector3.zero,1000);var b=RawFrame.Identity(Vector3.right*2,2000);a.recvTime=40;b.recvTime=99;
            var r=new Recording{meta=Meta(),frames=new List<RawFrame>{a,b}};
            var p=new Playback(r,new VertexDefinition{useWrists=true});var v=p.Sample(.25,default);
            var expected=PoseMath.Vertices(PoseMath.Forward(a,r.meta.settings.skeleton,r.meta.settings.convention),new VertexDefinition{useWrists=true},default);
            for(int i=0;i<5;i++)Assert.Less(Vector3.Distance(expected[i]+Vector3.right*.5f,v[i]),1e-6);
        }
        [Test] public void DuplicateTimestampsFailWithoutDiscardingRawData()
        {
            var r=new Recording{meta=Meta(),frames=new List<RawFrame>{RawFrame.Identity(Vector3.zero,10),RawFrame.Identity(Vector3.zero,10)}};
            Assert.Throws<InvalidDataException>(()=>new Playback(r,new VertexDefinition()));Assert.AreEqual(2,r.frames.Count);
        }
        [Test] public void InvalidSessionAndDisplayChangesRemainOnDisk()
        {
            var meta=Meta();using(var w=new SessionWriter(directory,meta))
            {
                var s=new DisplayState();s.Set(false,DisplayElement.Vertex,0,false);w.Event(.1,"display_changed",JsonUtility.ToJson(s));
                w.Invalidate("disconnected",.2);w.Finish(.3);
            }
            var saved=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(directory,"meta.json")));
            Assert.IsFalse(saved.trial_valid);Assert.IsTrue(saved.completed);CollectionAssert.Contains(saved.invalid_reason,"disconnected");
            StringAssert.Contains("display_changed",File.ReadAllText(Path.Combine(directory,"events.csv")));
        }
        private sealed class TestSource:QueuedSource
        {
            public override void Start(){connected=true;}public override void Tick(double now){}
            public void Emit(RawFrame f){Enqueue(f);}public void Disconnect(double time){connected=false;Notice(time,"disconnected");}
            public override void Dispose(){connected=false;}
        }
        [Test] public void QueueDrainsAllFramesInOrder()
        {
            var source=new TestSource();for(int i=0;i<1000;i++)source.Emit(RawFrame.Identity(Vector3.zero,i));
            var frames=new List<RawFrame>();var events=new List<SourceNotice>();source.Drain(frames,events);
            Assert.AreEqual(1000,frames.Count);for(int i=0;i<1000;i++)Assert.AreEqual(i,frames[i].index);
            frames.Clear();source.Drain(frames,events);Assert.IsEmpty(frames);
        }
        [Test] public void EngineRecordsDiscontinuityAndDisconnectAndColorChange()
        {
            var cfg=new AppConfig{skeleton=Skeleton.Mock(),input=InputKind.Synthetic,performerId="MOCK"};
            var clock=new SessionClock();using(var engine=new SessionEngine(cfg,clock,directory,.3f))
            {
                var source=new TestSource();engine.Connect(source);source.Emit(RawFrame.Identity(Vector3.up,100));engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);
                engine.SetManualAlignment(default);engine.BeginRecording();
                engine.LogRender(clock.Now,Vector3.up,Quaternion.identity,true);
                engine.ChangeColor(false,Color.red);engine.ChangeDisplay(s=>s.Set(true,DisplayElement.Edge,2,true));
                source.Emit(RawFrame.Identity(Vector3.up+Vector3.right,200));source.Disconnect(clock.Now);engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);engine.Stop();
                var saved=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(engine.LastSavedDirectory,"meta.json")));
                CollectionAssert.Contains(saved.invalid_reason,"discontinuity");CollectionAssert.Contains(saved.invalid_reason,"disconnected");
                string events=File.ReadAllText(Path.Combine(engine.LastSavedDirectory,"events.csv"));StringAssert.Contains("color_changed",events);StringAssert.Contains("display_changed",events);
                Assert.AreEqual(Color.black,saved.settings.appearance.selfColor);
                var frames=FrameCsv.Read(Path.Combine(engine.LastSavedDirectory,"rebocap_frames.csv"));
                Assert.AreEqual(0,frames[0].index,"The displayed pre-session source frame must be retained.");
            }
        }
        [Test] public void StopFlushesPendingFramesAndDoesNotCarryPreviousSessionMarkers()
        {
            var cfg=new AppConfig{skeleton=Skeleton.Mock(),input=InputKind.Synthetic,performerId="MOCK"};var clock=new SessionClock();
            using(var engine=new SessionEngine(cfg,clock,directory,.3f))
            {
                var source=new TestSource();engine.Connect(source);source.Emit(RawFrame.Identity(Vector3.up,100));engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);engine.SetManualAlignment(default);
                engine.BeginRecording();engine.Mark("previous-session-marker");source.Emit(RawFrame.Identity(Vector3.up,200));engine.Stop();
                var frames=FrameCsv.Read(Path.Combine(engine.LastSavedDirectory,"rebocap_frames.csv"));Assert.AreEqual(2,frames.Count);
                engine.BeginRecording();engine.Stop();string events=File.ReadAllText(Path.Combine(engine.LastSavedDirectory,"events.csv"));StringAssert.DoesNotContain("previous-session-marker",events);
            }
        }
        private static SessionEngine ConnectedEngine(AppConfig cfg,SessionClock clock,string directory,out TestSource source)
        {
            var engine=new SessionEngine(cfg,clock,directory,.3f);source=new TestSource();engine.Connect(source);
            source.Emit(RawFrame.Identity(Vector3.up,100));engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);return engine;
        }
        private static void EmitBaseline(TestSource source,double start,int count)
        {
            for(int i=0;i<count;i++){var f=RawFrame.Identity(Vector3.up,200+i*17);f.recvTime=start+i/60.0;source.Emit(f);}
        }
        [Test] public void RejectedBaselineSamplesStillLogEveryReceivedFrame()
        {
            var cfg=new AppConfig{skeleton=Skeleton.Mock(),input=InputKind.Synthetic,performerId="MOCK"};var clock=new SessionClock();
            using(var engine=ConnectedEngine(cfg,clock,directory,out var source))
            {
                engine.SetManualAlignment(default);engine.BeginRecording();EmitBaseline(source,clock.Now,5);
                // A headset pointing straight down has no heading, so each baseline sample is rejected.
                Assert.DoesNotThrow(()=>engine.Tick(clock.Now,Vector3.up,Quaternion.Euler(90,0,0),true));engine.Stop();
                Assert.AreEqual(6,FrameCsv.Read(Path.Combine(engine.LastSavedDirectory,"rebocap_frames.csv")).Count);
                StringAssert.Contains("baseline_restarted",File.ReadAllText(Path.Combine(engine.LastSavedDirectory,"events.csv")));
            }
        }
        [Test] public void PerformerWithoutHmdIgnoresTheIdleHeadset()
        {
            var cfg=new AppConfig{skeleton=Skeleton.Mock(),input=InputKind.Synthetic,performerId="MOCK",performerWearsHmd=false,participantId="P01"};var clock=new SessionClock();
            using(var engine=ConnectedEngine(cfg,clock,directory,out var source))
            {
                engine.SetManualAlignment(default);engine.BeginRecording();EmitBaseline(source,clock.Now,200);
                engine.Tick(clock.Now,Vector3.up,Quaternion.Euler(90,0,0),true);Assert.AreEqual(SessionPhase.RecordingReady,engine.Phase);engine.Stop();
                var saved=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(engine.LastSavedDirectory,"meta.json")));
                Assert.AreEqual(0,saved.start_baseline.hmdSamples);Assert.Greater(saved.start_baseline.samples,150);Assert.AreEqual("",saved.participant_id);
                StringAssert.DoesNotContain("head_warning",File.ReadAllText(Path.Combine(engine.LastSavedDirectory,"events.csv")));
            }
        }
        [Test] public void DisconnectDuringAlignmentReleasesTheOperator()
        {
            var cfg=new AppConfig{skeleton=Skeleton.Mock(),input=InputKind.Synthetic};var clock=new SessionClock();
            using(var engine=ConnectedEngine(cfg,clock,directory,out var source))
            {
                engine.BeginAlignment(true);Assert.IsTrue(engine.Busy);
                source.Disconnect(clock.Now);engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);
                Assert.IsFalse(engine.Busy);Assert.IsFalse(engine.Aligned);Assert.IsTrue(engine.History.Exists(e=>e.type=="alignment_cancelled"));
            }
        }
        [Test] public void RenderSnapshotPreservesActuallyAppliedStateUntilLogging()
        {
            var cfg=new AppConfig{skeleton=Skeleton.Mock(),input=InputKind.Synthetic,performerId="MOCK"};var clock=new SessionClock();
            using(var engine=new SessionEngine(cfg,clock,directory,.3f))
            {
                var source=new TestSource();engine.Connect(source);source.Emit(RawFrame.Identity(Vector3.up,100));engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);engine.SetManualAlignment(default);engine.BeginRecording();
                var rendered=engine.CaptureRender();engine.ChangeDisplay(s=>s.SetSide(false,false));
                source.Emit(RawFrame.Identity(Vector3.up+Vector3.right*.01f,200));engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);
                engine.LogRender(clock.Now,Vector3.up,Quaternion.identity,true,rendered);engine.Stop();
                var rows=File.ReadAllLines(Path.Combine(engine.LastSavedDirectory,"render_frames.csv"));var header=rows[0].Split(',');var row=rows[1].Split(',');
                Assert.AreEqual("0",row[Array.IndexOf(header,"source_frame_index")]);Assert.AreEqual("0",row[Array.IndexOf(header,"display_state_id")]);Assert.AreEqual("1",row[Array.IndexOf(header,"self_shown")]);
            }
        }
    }
}
