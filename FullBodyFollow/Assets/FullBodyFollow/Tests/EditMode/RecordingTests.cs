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
                var s=new DisplayState();s.Set(false,false,0,false);w.Event(.1,"display_changed",JsonUtility.ToJson(s));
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
                engine.ChangeColor(false,Color.red);engine.ChangeDisplay(s=>s.Set(true,true,2,true));
                source.Emit(RawFrame.Identity(Vector3.up+Vector3.right,200));source.Disconnect(clock.Now);engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);engine.Stop();
                var saved=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(engine.LastSavedDirectory,"meta.json")));
                CollectionAssert.Contains(saved.invalid_reason,"discontinuity");CollectionAssert.Contains(saved.invalid_reason,"disconnected");
                string events=File.ReadAllText(Path.Combine(engine.LastSavedDirectory,"events.csv"));StringAssert.Contains("color_changed",events);StringAssert.Contains("display_changed",events);
                Assert.AreEqual(Color.black,saved.settings.appearance.selfColor);
            }
        }
    }
}
