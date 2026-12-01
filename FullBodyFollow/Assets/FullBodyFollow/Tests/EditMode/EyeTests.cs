using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace FullBodyFollow.Tests
{
    /// <summary>Per-eye record: the logged eye matrices and the in-frustum flags derived from them.</summary>
    public class EyeTests
    {
        private string directory;
        [SetUp] public void SetUp(){directory=Path.Combine(Path.GetTempPath(),"fullbody-eye-"+Guid.NewGuid().ToString("N"));}
        [TearDown] public void TearDown(){if(Directory.Exists(directory))Directory.Delete(directory,true);}
        private const float Near=.3f,Far=1000;
        // Symmetric 60° vertical field of view, square aspect: the side planes are at ±30° both ways.
        private static readonly Matrix4x4 Square=Matrix4x4.Perspective(60,1,Near,Far);

        [Test] public void ViewMatrixAndInsideAgreeWithAUnityCamera()
        {
            var go=new GameObject("Eye test camera");
            try
            {
                var camera=go.AddComponent<Camera>();camera.fieldOfView=47;camera.aspect=1.6f;camera.nearClipPlane=.2f;camera.farClipPlane=30;
                go.transform.SetPositionAndRotation(new Vector3(.4f,1.5f,-.7f),Quaternion.Euler(23,-41,9));
                var view=EyeMath.ViewMatrix(go.transform.position,go.transform.rotation);
                for(int r=0;r<4;r++)for(int c=0;c<4;c++)Assert.That(view[r,c],Is.EqualTo(camera.worldToCameraMatrix[r,c]).Within(1e-5),"view m"+r+c);
                // Unity's own projection of points is the independent reference for the in/out decision.
                var random=new System.Random(7);int inside=0,outside=0;
                for(int i=0;i<2000;i++)
                {
                    var local=new Vector3((float)(random.NextDouble()*2-1)*4,(float)(random.NextDouble()*2-1)*4,(float)(random.NextDouble()*2-1)*6);
                    var world=go.transform.TransformPoint(local);var viewport=camera.WorldToViewportPoint(world);
                    // Skip points within a hair of a frustum plane, where float rounding may legitimately differ.
                    float margin=Mathf.Min(Mathf.Min(viewport.x,1-viewport.x),Mathf.Min(viewport.y,1-viewport.y));
                    if(Mathf.Abs(margin)<1e-3f || Mathf.Abs(viewport.z-.2f)<1e-3f || Mathf.Abs(viewport.z-30)<1e-3f)continue;
                    bool expected=viewport.z>=.2f && viewport.z<=30 && viewport.x>=0 && viewport.x<=1 && viewport.y>=0 && viewport.y<=1;
                    Assert.AreEqual(expected,EyeMath.Inside(camera.worldToCameraMatrix,camera.projectionMatrix,.2f,30,world),"point "+local);
                    if(expected)inside++;else outside++;
                }
                Assert.Greater(inside,50);Assert.Greater(outside,50);
            }
            finally{UnityEngine.Object.DestroyImmediate(go);}
        }
        [Test] public void EachFrustumPlaneAndTheClipDistancesDecideInsideAndOutside()
        {
            var view=EyeMath.ViewMatrix(Vector3.zero,Quaternion.identity);
            Vector3 At(float yawDegrees,float pitchDegrees,float distance)=>Quaternion.Euler(-pitchDegrees,yawDegrees,0)*Vector3.forward*distance;
            Assert.IsTrue(EyeMath.Inside(view,Square,Near,Far,At(0,0,2)));
            Assert.IsTrue(EyeMath.Inside(view,Square,Near,Far,At(29,0,2)));Assert.IsFalse(EyeMath.Inside(view,Square,Near,Far,At(31,0,2)),"right plane");
            Assert.IsTrue(EyeMath.Inside(view,Square,Near,Far,At(-29,0,2)));Assert.IsFalse(EyeMath.Inside(view,Square,Near,Far,At(-31,0,2)),"left plane");
            Assert.IsTrue(EyeMath.Inside(view,Square,Near,Far,At(0,29,2)));Assert.IsFalse(EyeMath.Inside(view,Square,Near,Far,At(0,31,2)),"top plane");
            Assert.IsTrue(EyeMath.Inside(view,Square,Near,Far,At(0,-29,2)));Assert.IsFalse(EyeMath.Inside(view,Square,Near,Far,At(0,-31,2)),"bottom plane");
            Assert.IsFalse(EyeMath.Inside(view,Square,Near,Far,new Vector3(0,0,-2)),"behind the eye");
            Assert.IsFalse(EyeMath.Inside(view,Square,Near,Far,new Vector3(0,0,.29f)),"nearer than the near clip distance");Assert.IsTrue(EyeMath.Inside(view,Square,Near,Far,new Vector3(0,0,.31f)));
            Assert.IsFalse(EyeMath.Inside(view,Square,Near,Far,new Vector3(0,0,1001)),"beyond the far clip distance");
            Assert.IsFalse(EyeMath.Inside(view,Square,Near,Far,new Vector3(float.NaN,0,2)),"non-finite positions are never inside");
        }
        [Test] public void OffAxisProjectionUsesItsOwnAsymmetricSidePlanes()
        {
            // A headset-like frustum: wider towards the temple (left) than towards the nose (right), at 1 m: −1.2…+0.8 across, −0.9…+1.0 up.
            var projection=Matrix4x4.Frustum(-1.2f*Near,.8f*Near,-.9f*Near,1.0f*Near,Near,Far);var view=EyeMath.ViewMatrix(Vector3.zero,Quaternion.identity);
            Assert.IsTrue(EyeMath.Inside(view,projection,Near,Far,new Vector3(-1.15f,0,1)));Assert.IsFalse(EyeMath.Inside(view,projection,Near,Far,new Vector3(-1.25f,0,1)));
            Assert.IsTrue(EyeMath.Inside(view,projection,Near,Far,new Vector3(.75f,0,1)));Assert.IsFalse(EyeMath.Inside(view,projection,Near,Far,new Vector3(.85f,0,1)));
            Assert.IsTrue(EyeMath.Inside(view,projection,Near,Far,new Vector3(0,.95f,1)));Assert.IsFalse(EyeMath.Inside(view,projection,Near,Far,new Vector3(0,1.05f,1)));
            Assert.IsTrue(EyeMath.Inside(view,projection,Near,Far,new Vector3(0,-.85f,1)));Assert.IsFalse(EyeMath.Inside(view,projection,Near,Far,new Vector3(0,-.95f,1)));
        }
        [Test] public void MockEyesAreDisplacedSidewaysAndDisagreeOnlyNearTheFieldEdge()
        {
            var head=new Vector3(1,1.6f,2);var rotation=Quaternion.Euler(0,90,0);var eyes=EyeMath.Offset(head,rotation,.06f,Square);
            Assert.IsTrue(eyes.valid);
            // Eye positions recovered from the view matrices: ±3 cm along the head's right axis (world −z after a 90° yaw).
            Vector3 left=eyes.leftView.inverse.MultiplyPoint3x4(Vector3.zero),right=eyes.rightView.inverse.MultiplyPoint3x4(Vector3.zero);
            Assert.Less(Vector3.Distance(left,head+new Vector3(0,0,.03f)),1e-5f);Assert.Less(Vector3.Distance(right,head+new Vector3(0,0,-.03f)),1e-5f);
            // At 1 m ahead the right plane is tan(30°)=0.577 m to the side of each eye; a point 0.60 m right of the head centre
            // is inside the right eye (0.57 m from its axis) and outside the left eye (0.63 m from its axis).
            var edge=head+rotation*new Vector3(.60f,0,1);var centre=head+rotation*new Vector3(0,0,1);
            Assert.IsFalse(EyeMath.Inside(eyes.leftView,eyes.leftProjection,Near,Far,edge));Assert.IsTrue(EyeMath.Inside(eyes.rightView,eyes.rightProjection,Near,Far,edge));
            Assert.IsTrue(EyeMath.Inside(eyes.leftView,eyes.leftProjection,Near,Far,centre));Assert.IsTrue(EyeMath.Inside(eyes.rightView,eyes.rightProjection,Near,Far,centre));
        }
        [Test] public void EdgeWithBothEndsOutsideAndMidpointInsideIsFlaggedPerEye()
        {
            // The case the pilot analysis extracts: both hands outside the field of view, their midpoint straight ahead.
            var vertices=new[]{new Vector3(0,1.6f,.5f),new Vector3(-2,1.6f,1),new Vector3(2,1.6f,1),new Vector3(-.2f,0,.2f),new Vector3(.2f,0,.2f)};
            var eyes=EyeMath.Offset(new Vector3(0,1.6f,0),Quaternion.identity,.06f,Square);
            int leftHand=1,rightHand=2,midpoint=DisplayState.VertexCount+4;Assert.AreEqual((1,2),DisplayState.Edge(4));
            foreach(bool right in new[]{false,true})
            {
                var flags=EyeMath.Flags(eyes,right,Near,Far,vertices);Assert.AreEqual(15,flags.Length);
                Assert.IsFalse(flags[leftHand]);Assert.IsFalse(flags[rightHand]);Assert.IsTrue(flags[midpoint]);Assert.IsTrue(flags[0],"head vertex ahead of the eyes");
                Assert.IsFalse(flags[3]);Assert.IsFalse(flags[4]);
            }
            // Without valid eye matrices nothing is claimed to be inside.
            CollectionAssert.DoesNotContain(EyeMath.Flags(default,false,Near,Far,vertices),true);
            var points=EyeMath.LoggedPoints(vertices);for(int i=0;i<10;i++)Assert.AreEqual(DisplayState.Midpoint(vertices,i),points[5+i]);
        }
        [Test] public void RenderHeaderKeepsEarlierColumnsAndAppendsMatricesFlagsAndHeadRotation()
        {
            var header=RenderCsv.Header();
            // Columns that existed before the per-eye record keep their positions.
            Assert.AreEqual("time_s",header[0]);Assert.AreEqual("other_head_x",header[10]);Assert.AreEqual("self_rfoot_z",header[39]);Assert.AreEqual("other_shown",header[47]);
            Assert.AreEqual("eyes_valid",header[48]);Assert.AreEqual("left_view_m00",header[49]);Assert.AreEqual("right_proj_m33",header[48+64]);
            Assert.AreEqual("rebocap_head_qx",header[49+64+60]);Assert.AreEqual("head_angle_delta_deg",header[49+64+60+5]);
            // The three playback columns of the transition mode come after everything that existed before them.
            CollectionAssert.AreEqual(new[]{"playback_rec_time_s","transition_index","transition_phase"},header.GetRange(49+64+60+6,3));
            Assert.AreEqual(49+64+60+6+3,header.Count);Assert.AreEqual(header.Count,new HashSet<string>(header).Count,"column names must be unique");
            CollectionAssert.Contains(header,"left_in_other_mid_lhand_rhand");CollectionAssert.Contains(header,"right_in_self_rfoot");CollectionAssert.Contains(header,"right_in_self_mid_lfoot_rfoot");
            Assert.AreEqual(15,RenderCsv.PointNames().Length);
        }
        private sealed class TestSource:QueuedSource
        {
            public override void Start(){connected=true;}public override void Tick(double now){}
            public void Emit(RawFrame f){Enqueue(f);}public override void Dispose(){connected=false;}
        }
        [Test] public void RenderLogStoresEyeMatricesExactlyAndFlagsMatchThoseMatrices()
        {
            var cfg=new AppConfig{skeleton=Skeleton.Mock(),input=InputKind.Synthetic,performerId="MOCK"};var clock=new SessionClock();
            using(var engine=new SessionEngine(cfg,clock,directory,Near,Far,EyeMath.MockSource))
            {
                var source=new TestSource();engine.Connect(source);source.Emit(RawFrame.Identity(Vector3.up,100));engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);
                engine.SetManualAlignment(default);engine.BeginRecording();
                // An eye pose from which some of the T-pose points are inside and some outside, differently per eye.
                var head=new Vector3(.15f,1.3f,-1.1f);var rotation=Quaternion.Euler(8,-12,3);var eyes=EyeMath.Offset(head,rotation,.4f,Square);
                var rendered=engine.CaptureRender();engine.LogRender(clock.Now,head,rotation,true,rendered,eyes);
                engine.LogRender(clock.Now,head,rotation,true);engine.Stop();

                var saved=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(engine.LastSavedDirectory,"meta.json")));
                Assert.AreEqual(EyeMath.MockSource,saved.eye_source);Assert.AreEqual(Near,saved.camera_near_clip);Assert.AreEqual(Far,saved.camera_far_clip);
                var rows=File.ReadAllLines(Path.Combine(engine.LastSavedDirectory,"render_frames.csv"));var header=new List<string>(rows[0].Split(','));var row=rows[1].Split(',');
                Assert.AreEqual(header.Count,row.Length);Assert.AreEqual("1",row[header.IndexOf("eyes_valid")]);
                int seenInside=0,seenOutside=0,eyesDiffer=0;
                foreach(bool right in new[]{false,true})
                {
                    string eye=right?"right":"left";
                    // "R" formatting round-trips every float bit for bit.
                    for(int r=0;r<4;r++)for(int c=0;c<4;c++)
                    {
                        Assert.AreEqual(eyes.View(right)[r,c],Csv.Float(row[header.IndexOf(eye+"_view_m"+r+c)]));
                        Assert.AreEqual(eyes.Projection(right)[r,c],Csv.Float(row[header.IndexOf(eye+"_proj_m"+r+c)]));
                    }
                    var names=RenderCsv.PointNames();var expected=EyeMath.Flags(eyes,right,Near,Far,rendered.self);
                    for(int i=0;i<names.Length;i++)
                    {
                        Assert.AreEqual(expected[i]?"1":"0",row[header.IndexOf(eye+"_in_self_"+names[i])],eye+" self "+names[i]);
                        if(expected[i])seenInside++;else seenOutside++;
                        if(right && expected[i]!=EyeMath.Flags(eyes,false,Near,Far,rendered.self)[i])eyesDiffer++;
                    }
                }
                Assert.Greater(seenInside,0);Assert.Greater(seenOutside,0);Assert.Greater(eyesDiffer,0,"The fixture must exercise a point seen by one eye only.");
                // A row logged without eye matrices says so and claims nothing.
                var blank=rows[2].Split(',');Assert.AreEqual("0",blank[header.IndexOf("eyes_valid")]);
                foreach(string name in header)if(name.Contains("_in_"))Assert.AreEqual("0",blank[header.IndexOf(name)],name);
            }
        }
    }
}
