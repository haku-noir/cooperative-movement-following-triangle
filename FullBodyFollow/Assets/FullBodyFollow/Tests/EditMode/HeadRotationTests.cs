using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace FullBodyFollow.Tests
{
    /// <summary>Orientation counterpart of the head/HMD position difference: REBOCAP head rotation versus HMD rotation.</summary>
    public class HeadRotationTests
    {
        private string directory;
        [SetUp] public void SetUp(){directory=Path.Combine(Path.GetTempPath(),"fullbody-headrot-"+Guid.NewGuid().ToString("N"));}
        [TearDown] public void TearDown(){if(Directory.Exists(directory))Directory.Delete(directory,true);}

        [Test] public void YawDeltaIsSignedWrapsAndIgnoresPitchAndRoll()
        {
            Quaternion Yaw(float degrees)=>Quaternion.AngleAxis(degrees,Vector3.up);
            Assert.That(PoseMath.YawDelta(Yaw(30),Yaw(50)),Is.EqualTo(20).Within(1e-3));
            Assert.That(PoseMath.YawDelta(Yaw(50),Yaw(30)),Is.EqualTo(-20).Within(1e-3));
            Assert.That(PoseMath.YawDelta(Yaw(170),Yaw(-170)),Is.EqualTo(20).Within(1e-3),"across ±180");
            // Looking down and tilting the head changes neither heading, so the difference stays the yaw difference.
            Assert.That(PoseMath.YawDelta(Yaw(30),Quaternion.Euler(59,50,35)),Is.EqualTo(20).Within(1e-3));
            Assert.IsTrue(float.IsNaN(PoseMath.YawDelta(Yaw(30),Quaternion.Euler(90,0,0))),"a vertical heading has no yaw");
            Assert.IsTrue(float.IsNaN(PoseMath.YawDelta(Quaternion.Euler(-90,0,0),Yaw(30))));
        }
        [Test] public void AngleBetweenResolvesSmallAnglesAndIsSymmetric()
        {
            var a=Quaternion.Euler(10,40,-5);
            Assert.That(PoseMath.AngleBetween(a,a),Is.EqualTo(0).Within(1e-4));
            // 0.05° is below the angle at which Quaternion.Angle rounds to zero; a drift monitor must still see it.
            var small=a*Quaternion.AngleAxis(.05f,new Vector3(1,2,3).normalized);
            Assert.That(PoseMath.AngleBetween(a,small),Is.EqualTo(.05f).Within(2e-3));
            var b=a*Quaternion.AngleAxis(73,Vector3.right);
            Assert.That(PoseMath.AngleBetween(a,b),Is.EqualTo(73).Within(1e-3));Assert.That(PoseMath.AngleBetween(b,a),Is.EqualTo(73).Within(1e-3));
            // q and −q are the same rotation.
            Assert.That(PoseMath.AngleBetween(a,new Quaternion(-a.x,-a.y,-a.z,-a.w)),Is.EqualTo(0).Within(1e-3));
            Assert.That(PoseMath.AngleBetween(a,a*Quaternion.AngleAxis(180,Vector3.up)),Is.EqualTo(180).Within(1e-3));
        }
        private sealed class TestSource:QueuedSource
        {
            public override void Start(){connected=true;}public override void Tick(double now){}
            public void Emit(RawFrame f){Enqueue(f);}public override void Dispose(){connected=false;}
        }
        [Test] public void RenderLogCarriesRebocapHeadRotationAndItsDifferenceFromTheHmd()
        {
            var cfg=new AppConfig{skeleton=Skeleton.Mock(),input=InputKind.Synthetic,performerId="MOCK"};var clock=new SessionClock();
            using(var engine=new SessionEngine(cfg,clock,directory,.3f))
            {
                var source=new TestSource();engine.Connect(source);
                Assert.IsTrue(float.IsNaN(engine.HeadYawDelta),"no pose yet");
                source.Emit(RawFrame.Identity(Vector3.up,100));engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);
                // Room alignment turns the REBOCAP frame by 30°, so the (identity) head joint faces 30° in room coordinates.
                engine.SetManualAlignment(new RoomTransform{yawDegrees=30});engine.BeginRecording();
                var hmd=Quaternion.Euler(20,50,0);
                engine.Tick(clock.Now,Vector3.up,hmd,true);Assert.That(engine.HeadYawDelta,Is.EqualTo(20).Within(1e-3));
                engine.LogRender(clock.Now,Vector3.up,hmd,true);
                engine.LogRender(clock.Now,Vector3.up,hmd,false);
                engine.Tick(clock.Now,Vector3.up,hmd,false);Assert.IsTrue(float.IsNaN(engine.HeadYawDelta),"untracked HMD");
                engine.Stop();
                var rows=File.ReadAllLines(Path.Combine(engine.LastSavedDirectory,"render_frames.csv"));var header=new List<string>(rows[0].Split(','));
                float Value(int row,string column)=>Csv.Float(rows[row].Split(',')[header.IndexOf(column)]);
                var expected=Quaternion.AngleAxis(30,Vector3.up);
                var logged=new Quaternion(Value(1,"rebocap_head_qx"),Value(1,"rebocap_head_qy"),Value(1,"rebocap_head_qz"),Value(1,"rebocap_head_qw"));
                Assert.That(PoseMath.AngleBetween(expected,logged),Is.EqualTo(0).Within(1e-3));
                Assert.That(Value(1,"head_yaw_delta_deg"),Is.EqualTo(20).Within(1e-3));
                Assert.That(Value(1,"head_angle_delta_deg"),Is.EqualTo(PoseMath.AngleBetween(expected,hmd)).Within(1e-4));Assert.Greater(Value(1,"head_angle_delta_deg"),20);
                // Without a valid HMD pose the REBOCAP rotation is still logged, and the differences are marked unavailable.
                Assert.That(Value(2,"rebocap_head_qw"),Is.EqualTo(logged.w).Within(1e-6));
                Assert.IsTrue(float.IsNaN(Value(2,"head_yaw_delta_deg")));Assert.IsTrue(float.IsNaN(Value(2,"head_angle_delta_deg")));
            }
        }
    }
}
