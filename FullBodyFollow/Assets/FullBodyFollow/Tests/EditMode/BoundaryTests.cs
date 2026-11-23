using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace FullBodyFollow.Tests
{
    public class BoundaryTests
    {
        [Test] public void WxyzConventionMatchesXyzwWithoutChangingRawValues()
        {
            var a=RawFrame.Identity(Vector3.up);var q=Quaternion.AngleAxis(40,Vector3.up);
            a.q[0]=q.x;a.q[1]=q.y;a.q[2]=q.z;a.q[3]=q.w;var b=a.Copy();
            for(int j=0;j<24;j++){int i=j*4;b.q[i]=a.q[i+3];b.q[i+1]=a.q[i];b.q[i+2]=a.q[i+1];b.q[i+3]=a.q[i+2];}
            var original=(float[])b.q.Clone();var pa=PoseMath.Forward(a,Skeleton.Mock(),new PoseConvention());var pb=PoseMath.Forward(b,Skeleton.Mock(),new PoseConvention{order=QuaternionOrder.WXYZ});
            for(int i=0;i<24;i++)Assert.Less(Vector3.Distance(pa.positions[i],pb.positions[i]),1e-6);
            CollectionAssert.AreEqual(original,b.q);
        }
        [Test] public void InvalidNonterminalQuaternionIsNotSilentlyReplaced()
        {
            var f=RawFrame.Identity(Vector3.zero);f.q[3]=0;Assert.Throws<ArgumentException>(()=>PoseMath.Forward(f,Skeleton.Mock(),new PoseConvention()));
        }
        [Test] public void TerminalZeroQuaternionDoesNotMoveItsParent()
        {
            var f=RawFrame.Identity(Vector3.zero);f.q[22*4+3]=0;Assert.DoesNotThrow(()=>PoseMath.Forward(f,Skeleton.Mock(),new PoseConvention()));
        }
        [Test] public void BaselineMeansHeadingAcrossWrapAndRetainsHeightDifference()
        {
            var accumulator=new BaselineAccumulator();var p=PoseMath.Forward(RawFrame.Identity(Vector3.up),Skeleton.Mock(),new PoseConvention());
            p.rotations[0]=p.rotations[15]=Quaternion.AngleAxis(179,Vector3.up);accumulator.Add(0,p,new Vector3(3,2,4),Quaternion.AngleAxis(-179,Vector3.up),Vector3.zero,default);
            p.rotations[0]=p.rotations[15]=Quaternion.AngleAxis(-179,Vector3.up);accumulator.Add(3,p,new Vector3(3,2,4),Quaternion.AngleAxis(179,Vector3.up),Vector3.zero,default);
            var b=accumulator.Finish();Assert.That(Mathf.Abs(b.headYaw),Is.EqualTo(180).Within(.001));Assert.That(b.heightDifference,Is.EqualTo(2-p.positions[15].y).Within(1e-6));
        }
        [Test] public void ShortBaselineIsRejected()
        {
            var a=new BaselineAccumulator();var p=PoseMath.Forward(RawFrame.Identity(Vector3.up),Skeleton.Mock(),new PoseConvention());
            a.Add(0,p,Vector3.up,Quaternion.identity,Vector3.zero,default);a.Add(2.99,p,Vector3.up,Quaternion.identity,Vector3.zero,default);
            Assert.Throws<InvalidOperationException>(()=>a.Finish());
        }
        [TestCase(0,5,0)] [TestCase(1,5,5)] [TestCase(2,5,10)] [TestCase(3,0,0)]
        public void PresetsAndLinkApplyAllElements(int preset,int expectedVertices,int expectedEdges)
        {
            var s=new DisplayState();s.Link(true);
            // Midpoints switched on beforehand must be cleared: the four original presets never show them.
            for(int i=0;i<10;i++)s.Set(true,DisplayElement.Midpoint,i,true);
            for(int i=0;i<5;i++)s.Set(true,DisplayElement.Midline,i,true);
            s.Preset(preset,true);
            foreach(bool side in new[]{false,true})
            {
                int v=0,e=0,m=0;for(int i=0;i<5;i++)if(s.Visible(side,DisplayElement.Vertex,i))v++;
                for(int i=0;i<10;i++){if(s.Visible(side,DisplayElement.Edge,i))e++;if(s.Visible(side,DisplayElement.Midpoint,i))m++;}
                for(int i=0;i<5;i++)if(s.Visible(side,DisplayElement.Midline,i))m++;
                Assert.AreEqual(expectedVertices,v);Assert.AreEqual(expectedEdges,e);Assert.AreEqual(0,m);
            }
        }
        [Test] public void GravityHeadOffsetDoesNotRotateWithHead()
        {
            var p=PoseMath.Forward(RawFrame.Identity(Vector3.zero),Skeleton.Mock(),new PoseConvention());p.rotations[15]=Quaternion.Euler(45,90,20);
            var v=PoseMath.Vertices(p,new VertexDefinition{headOffset=Vector3.up*.1f,headOffsetSpace=HeadOffsetSpace.Gravity},default);
            Assert.Less(Vector3.Distance(p.positions[15]+Vector3.up*.1f,v[0]),1e-6);
        }
        [Test] public void FileInputUsesSourceTimestampsAndDrainsWithoutSkipping()
        {
            var clock=new SessionClock();var frames=new List<RawFrame>();for(int i=0;i<200;i++)frames.Add(RawFrame.Identity(Vector3.zero,10000+i*17));
            var source=new FileSource(clock,frames);source.Start();source.Tick(clock.Now+10);var drained=new List<RawFrame>();var notices=new List<SourceNotice>();source.Drain(drained,notices);
            Assert.AreEqual(200,drained.Count);Assert.AreEqual(10000,drained[0].tpMs);Assert.AreEqual(13383,drained[199].tpMs);Assert.IsTrue(source.Completed);
        }
        [Test] public void RecordedMotionOriginExcludesBaselineAndAppliesPlacement()
        {
            var meta=new SessionMetadata{kind="recording",settings=new AppConfig{skeleton=Skeleton.Mock()},recording_motion_start_tp_ms=2000};
            var f0=RawFrame.Identity(Vector3.zero,1000);var f1=RawFrame.Identity(Vector3.right,2000);var f2=RawFrame.Identity(Vector3.right*2,3000);
            var p=new Playback(new Recording{meta=meta,frames=new List<RawFrame>{f0,f1,f2}},new VertexDefinition());
            Assert.AreEqual(1,p.Duration);var v=p.Sample(0,new RoomTransform{translation=Vector3.forward*3});
            var expected=PoseMath.Vertices(PoseMath.Forward(f1,meta.settings.skeleton,meta.settings.convention),new VertexDefinition(),default);
            for(int i=0;i<5;i++)Assert.Less(Vector3.Distance(expected[i]+Vector3.forward*3,v[i]),1e-6);
        }
        [Test] public void InvalidVisualConfigurationIsRejected()
        {
            var c=new AppConfig();c.display.other.edges=new bool[9];Assert.Throws<ArgumentException>(()=>c.ValidateSettings());
            c=new AppConfig();c.display.self.midpoints=new bool[9];Assert.Throws<ArgumentException>(()=>c.ValidateSettings());
            c=new AppConfig();c.display.other.midlines=new bool[10];Assert.Throws<ArgumentException>(()=>c.ValidateSettings());
            c=new AppConfig();c.mockEyeSeparation=-1;Assert.Throws<ArgumentException>(()=>c.ValidateSettings());
            c=new AppConfig();c.appearance.midpointDiameter=0;Assert.Throws<ArgumentException>(()=>c.ValidateSettings());
            c=new AppConfig();c.appearance.otherMidpointColor=new Color(2,0,0);Assert.Throws<ArgumentException>(()=>c.ValidateSettings());
            c=new AppConfig();c.appearance.gridSpacing=0;Assert.Throws<ArgumentException>(()=>c.ValidateSettings());
        }
        [Test] public void MissingMeasurementsAreNotReplacedWithUnapprovedRatios()
        {
            Assert.Throws<ArgumentException>(()=>Skeleton.FromMeasurements(new BodyMeasurements{height=1.7f}));
        }
        [Test] public void HeadsetAlignmentUsesYawBeforeTranslating()
        {
            var t=PoseMath.Align(new Vector3(1,1,0),0,new Vector3(4,2,5),90);Assert.Less(Vector3.Distance(t.Apply(new Vector3(1,1,0)),new Vector3(4,1,5)),1e-6);
        }
        [Test] public void DirectOffsetSkeletonRegistrationUsesStoredBoneLengths()
        {
            var s=Skeleton.Mock();s.offsets[4]*=1.5f;s.offsets[5]*=1.5f;s.measurements.thigh=0;s.measurements.shank=0;
            var pose=PoseMath.RegistrationPose(s);Assert.That(pose.positions[7].y,Is.EqualTo(s.measurements.ankleHeight).Within(1e-6));
            foreach(var v in PoseMath.FootContacts(s))Assert.That(v.y,Is.EqualTo(0).Within(1e-6));
        }
    }
}
