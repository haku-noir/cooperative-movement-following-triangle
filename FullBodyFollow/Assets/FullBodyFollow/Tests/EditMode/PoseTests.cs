using NUnit.Framework;
using UnityEngine;

namespace FullBodyFollow.Tests
{
    public class PoseTests
    {
        [Test] public void ParentTableMatchesSmpl()
        {
            int[] expected = {-1,0,0,0,1,2,3,4,5,6,7,8,9,9,9,12,13,14,16,17,18,19,20,21};
            for (int i=0;i<24;i++) Assert.AreEqual(expected[i],PoseMath.Parent(i));
        }
        [TestCase(RotationSpace.Local)] [TestCase(RotationSpace.Global)]
        public void IdentityRecoversTPose(RotationSpace space)
        {
            var s=Skeleton.Mock(); var f=RawFrame.Identity(Vector3.up);
            var p=PoseMath.Forward(f,s,new PoseConvention {rotationSpace=space});
            for(int j=1;j<24;j++) Assert.Less(Vector3.Distance(p.positions[j],p.positions[PoseMath.Parent(j)]+s.offsets[j]),1e-6);
        }
        [Test] public void LocalRotationMovesDescendantsAndGlobalDoesNotAccumulate()
        {
            var f=RawFrame.Identity(Vector3.zero); var q=Quaternion.AngleAxis(90,Vector3.up);
            f.q[0]=q.x;f.q[1]=q.y;f.q[2]=q.z;f.q[3]=q.w;
            var s=Skeleton.Mock();var local=PoseMath.Forward(f,s,new PoseConvention());
            var global=PoseMath.Forward(f,s,new PoseConvention {rotationSpace=RotationSpace.Global});
            Assert.Less(Vector3.Distance(local.positions[20]-local.positions[18],q*s.offsets[20]),1e-6);
            Assert.Less(Vector3.Distance(global.positions[20]-global.positions[18],s.offsets[20]),1e-6);
        }
        [Test] public void VertexDefinitionsAndLocalHeadOffsetAreApplied()
        {
            var p=PoseMath.Forward(RawFrame.Identity(Vector3.up),Skeleton.Mock(),new PoseConvention());
            p.rotations[15]=Quaternion.AngleAxis(90,Vector3.up);
            var v=PoseMath.Vertices(p,new VertexDefinition {useWrists=true,useFootJoints=true,headOffset=Vector3.forward,headOffsetSpace=HeadOffsetSpace.HeadLocal},default);
            Assert.AreEqual(p.positions[20],v[1]);Assert.AreEqual(p.positions[11],v[4]);
            Assert.Less(Vector3.Distance(p.positions[15]+Vector3.right,v[0]),1e-6);
        }
        [Test] public void AlignmentKeepsHeightAndMapsHeadingAndHorizontalPosition()
        {
            var t=PoseMath.Align(new Vector3(2,1,3),170,new Vector3(-1,2,4),-170);
            var p=t.Apply(new Vector3(2,1,3));Assert.That(p.x,Is.EqualTo(-1).Within(1e-5));
            Assert.That(p.z,Is.EqualTo(4).Within(1e-5));Assert.AreEqual(1,p.y);
            Assert.That(t.yawDegrees,Is.EqualTo(20).Within(1e-5));
        }
        [Test] public void AllSixtyElementsSwitchAndLinkCopiesBothWays()
        {
            var s=new DisplayState();
            foreach(bool side in new[]{false,true}) foreach(DisplayElement element in System.Enum.GetValues(typeof(DisplayElement)))
                for(int i=0;i<DisplayState.Count(element);i++){s.Set(side,element,i,false);Assert.IsFalse(s.Visible(side,element,i));s.Set(side,element,i,true);Assert.IsTrue(s.Visible(side,element,i));}
            s.Set(false,DisplayElement.Vertex,0,false);Assert.IsTrue(s.Visible(false,DisplayElement.Edge,0));
            s.Link(true);s.Set(true,DisplayElement.Edge,2,false);Assert.IsFalse(s.Visible(false,DisplayElement.Edge,2));
            s.SetSide(false,false);Assert.IsFalse(s.Visible(true,DisplayElement.Edge,0));
        }
        [Test] public void PerimeterUsesExactlyFiveExpectedEdges()
        {
            var s=new DisplayState();s.Preset(1,false);
            for(int i=0;i<10;i++)Assert.AreEqual(i==0||i==1||i==5||i==8||i==9,s.self.edges[i]);
        }
        [Test] public void FootContactOrderIsLeftFrontHeelThenRightFrontHeel()
        {
            var p=PoseMath.FootContacts(Skeleton.Mock());Assert.AreEqual(12,p.Count);
            foreach(var v in p)Assert.That(v.y,Is.EqualTo(0).Within(1e-6));
            Assert.Less(p[0].x,p[6].x);Assert.Greater(p[0].z,p[3].z);
        }
    }
}
