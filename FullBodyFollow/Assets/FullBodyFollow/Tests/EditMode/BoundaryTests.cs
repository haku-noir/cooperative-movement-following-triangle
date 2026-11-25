using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        private static LandmarkMeasurements Landmarks()=>new LandmarkMeasurements{stature=1.70f,ankleHeight=.07f,kneeHeight=.46f,trochanterHeight=.88f,c7Height=1.44f,acromionHeight=1.38f,earHeight=1.57f,
            acromionBreadth=.38f,asisBreadth=.24f,sternalBreadth=.05f,upperArm=.30f,forearm=.25f,hand=.09f,footLength=.25f,footWidth=.10f,heelBehindAnkle=.05f,ankleToToe=.13f};
        [Test] public void LandmarkHeightsAndBreadthsAreReproducedByTheSkeleton()
        {
            var l=Landmarks();var m=l.ToBodyMeasurements();var s=Skeleton.FromMeasurements(m);var p=PoseMath.RegistrationPose(s).positions;
            Assert.That(p[7].y,Is.EqualTo(l.ankleHeight).Within(1e-5));Assert.That(p[8].y,Is.EqualTo(l.ankleHeight).Within(1e-5));
            Assert.That(p[4].y,Is.EqualTo(l.kneeHeight).Within(1e-5));Assert.That(p[1].y,Is.EqualTo(l.trochanterHeight).Within(1e-5));
            Assert.That(p[0].y,Is.EqualTo(l.trochanterHeight).Within(1e-5));Assert.That(p[12].y,Is.EqualTo(l.c7Height).Within(1e-5));
            Assert.That(p[15].y,Is.EqualTo(l.earHeight).Within(1e-5));Assert.That(p[16].y,Is.EqualTo(l.acromionHeight).Within(1e-5));
            Assert.That(p[17].x-p[16].x,Is.EqualTo(l.acromionBreadth).Within(1e-5));Assert.That(p[2].x-p[1].x,Is.EqualTo(l.asisBreadth).Within(1e-5));
            Assert.That(p[14].x-p[13].x,Is.EqualTo(l.sternalBreadth).Within(1e-5));
            Assert.That(p[23].x-p[17].x,Is.EqualTo(l.upperArm+l.forearm+l.hand).Within(1e-5));
            Assert.That(m.pelvisToSpine1,Is.EqualTo(.14f).Within(1e-6));Assert.AreEqual(m.pelvisToSpine1,m.spine3ToNeck);Assert.AreEqual(0,m.hipDrop);Assert.AreEqual(0,m.shoulderRise);
            Assert.That(m.collarRise,Is.EqualTo(.08f).Within(1e-6));
            Assert.IsTrue(m.landmarks.used);Assert.AreEqual(LandmarkMeasurements.Convention,s.provenance);Assert.IsFalse(s.mockOnly);
            var back=JsonUtility.FromJson<Skeleton>(JsonUtility.ToJson(s));Assert.AreEqual(l.c7Height,back.measurements.landmarks.c7Height);
            foreach(var v in PoseMath.FootContacts(s))Assert.That(v.y,Is.EqualTo(0).Within(1e-5));
        }
        [Test] public void LandmarkMeasurementsRejectMissingOrInconsistentValues()
        {
            var l=Landmarks();l.earHeight=0;Assert.Throws<ArgumentException>(()=>l.ToBodyMeasurements());Assert.IsFalse(l.used);
            l=Landmarks();l.kneeHeight=.95f;Assert.Throws<ArgumentException>(()=>l.ToBodyMeasurements());
            l=Landmarks();l.acromionHeight=1.20f;Assert.Throws<ArgumentException>(()=>l.ToBodyMeasurements());
            l=Landmarks();l.sternalBreadth=.40f;Assert.Throws<ArgumentException>(()=>l.ToBodyMeasurements());
            l=Landmarks();l.heelBehindAnkle=.30f;Assert.Throws<ArgumentException>(()=>l.ToBodyMeasurements());
            Assert.IsFalse(new Skeleton().measurements.landmarks.used);
        }
        // Same shape as the file written by Tools/body_measure.html (exportObject), for the values in Landmarks().
        private const string LandmarkJson=@"{""format"":""fullbodyfollow-landmarks"",""convention"":""landmarks-v1"",""unit"":""m"",""subjectId"":""TEST"",""measuredAt"":""2026-11-24"",""measuredBy"":"""",""note"":"""",""landmarks"":{""stature"":1.7,""ankleHeight"":0.07,""kneeHeight"":0.46,""trochanterHeight"":0.88,""c7Height"":1.44,""acromionHeight"":1.38,""earHeight"":1.57,""acromionBreadth"":0.38,""sternalBreadth"":0.05,""asisBreadth"":0.24,""upperArm"":0.3,""forearm"":0.25,""hand"":0.09,""footLength"":0.25,""footWidth"":0.1,""heelBehindAnkle"":0.05,""ankleToToe"":0.13}}";
        [Test] public void LandmarkFileFromTheBrowserToolBuildsTheSameSkeleton()
        {
            var imported=Skeleton.FromMeasurements(LandmarkFile.Parse(LandmarkJson).ToBodyMeasurements());
            var typed=Skeleton.FromMeasurements(Landmarks().ToBodyMeasurements());
            for(int j=0;j<24;j++)Assert.Less(Vector3.Distance(imported.offsets[j],typed.offsets[j]),1e-6f,"joint "+j);
            StringAssert.Contains("subject=TEST",imported.provenance);StringAssert.Contains("landmarks-v1",imported.provenance);
            Assert.IsTrue(imported.measurements.landmarks.used);Assert.IsFalse(imported.mockOnly);
            Assert.Throws<ArgumentException>(()=>LandmarkFile.Parse("{}"));
            Assert.Throws<ArgumentException>(()=>LandmarkFile.Parse(LandmarkJson.Replace("landmarks-v1","landmarks-v0")));
            Assert.Throws<ArgumentException>(()=>LandmarkFile.Parse(LandmarkJson.Replace(@"""unit"":""m""",@"""unit"":""cm""")));
            Assert.Throws<ArgumentException>(()=>LandmarkFile.Parse(LandmarkJson.Replace(@"""hand"":0.09,","")).ToBodyMeasurements());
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

        // Builds bytes in the layout observed in the REBOCAP client's config.data: top-level keys first, then named sections.
        private sealed class ClientConfigBytes
        {
            private readonly List<byte> b=new List<byte>();
            public ClientConfigBytes Mark(){b.Add((byte)'(');return this;}
            public ClientConfigBytes Text(string s){var u=System.Text.Encoding.UTF8.GetBytes(s);b.Add(0x8c);b.Add((byte)u.Length);b.AddRange(u);b.Add(0x94);return this;}
            public ClientConfigBytes Flag(bool v){b.Add(v?(byte)0x88:(byte)0x89);return this;}
            public ClientConfigBytes Small(byte v){b.Add((byte)'K');b.Add(v);return this;}
            public ClientConfigBytes Short(ushort v){b.Add((byte)'M');b.Add((byte)(v&255));b.Add((byte)(v>>8));return this;}
            public ClientConfigBytes Real(double v){var d=BitConverter.GetBytes(v);if(BitConverter.IsLittleEndian)Array.Reverse(d);b.Add((byte)'G');b.AddRange(d);return this;}
            public ClientConfigBytes Section(string name){Text(name);b.Add((byte)'}');b.Add(0x94);return Mark();}
            public ClientConfigBytes Raw(params byte[] bytes){b.AddRange(bytes);return this;}
            public ClientConfigBytes EndItems(){b.Add((byte)'u');return this;}
            public byte[] Done(){b.Add((byte)'u');b.Add((byte)'.');return b.ToArray();}
        }
        private static ClientConfigBytes ClientConfig(bool sixAxis=false,bool groundIk=true,bool aiEngine=true,bool chestTap=false)=>new ClientConfigBytes().Mark()
            .Text("cal_six_axis_mode").Flag(sixAxis).Text("export_path").Text("").Text("import_path").Raw((byte)'h',2).Text("use_ground_ik1").Flag(groundIk).EndItems()
            .Section("pc").Text("cal_pc_auto_reset_interval").Small(0).Text("pc_chest_double_click_function").Flag(chestTap).Text("pc_use_ai_engine").Flag(aiEngine).Text("vmc_scale").Real(1.5).EndItems()
            .Section("MainWindow").Text("mode").Text("PC").EndItems()
            .Text("ws").Raw((byte)'}',0x94).Text("ws_port").Short(7690).Raw((byte)'s');
        private const string ClientDevices="{\"update_ts\":1795519887.7,\"devices\":[{\"node\":0,\"anti_magnet_mode\":true,\"anti_magnet_strength\":12},{\"node\":1,\"anti_magnet_mode\":true,\"anti_magnet_strength\":12}]}";

        [Test] public void ClientConfigIsReadAsSectionsWithoutExecutingAnything()
        {
            var config=RebocapClientFiles.ParseConfig(ClientConfig().Done());
            Assert.AreEqual(false,config[".cal_six_axis_mode"]);Assert.AreEqual(true,config[".use_ground_ik1"]);
            Assert.AreEqual("",config[".export_path"]);Assert.AreSame(RebocapClientFiles.Unresolved,config[".import_path"]); // back-references are not resolved
            Assert.AreEqual(0L,config["pc.cal_pc_auto_reset_interval"]);Assert.AreEqual(1.5,config["pc.vmc_scale"]);
            Assert.AreEqual("PC",config["MainWindow.mode"]);Assert.AreEqual(7690L,config["ws.ws_port"]);
            // A token outside the known set (here: a global lookup, which is how such files can run code) stops the read.
            Assert.Throws<FormatException>(()=>RebocapClientFiles.ParseConfig(new byte[]{(byte)'c',(byte)'o',(byte)'s',10,(byte)'.'}));
            Assert.Throws<FormatException>(()=>RebocapClientFiles.ParseConfig(new ClientConfigBytes().Mark().Text("a").Flag(true).Raw((byte)'u').Done().Take(8).ToArray()));
        }
        [Test] public void ClientFilesFillTheChecklistButLeaveConfirmationToTheOperator()
        {
            var c=new ClientChecklist{confirmed=true,autoReset=true,bufferMs=20,magneticCalibrationUtc="2026-11-24T01:00Z",sixAxis=true};
            string report=RebocapClientFiles.Apply(c,ClientConfig(chestTap:true).Done(),ClientDevices,new DateTime(2026,11,24,8,52,0,DateTimeKind.Utc),null,7690);
            Assert.IsFalse(c.sixAxis);Assert.IsTrue(c.groundIk);Assert.IsTrue(c.aiEngine);Assert.IsTrue(c.doubleTapReset);Assert.AreEqual("PC",c.mode);
            Assert.IsTrue(c.antiMagnetic);Assert.AreEqual(12f,c.magneticTolerance);
            // Not readable from the files: left exactly as the operator had them.
            Assert.IsTrue(c.autoReset);Assert.AreEqual(20f,c.bufferMs);Assert.AreEqual("2026-11-24T01:00Z",c.magneticCalibrationUtc);
            Assert.IsFalse(c.confirmed);Assert.AreEqual(RebocapClientFiles.Source,c.source);Assert.AreEqual(report,c.sourceNote);
            StringAssert.Contains("NOT read: autoReset (check by eye); bufferMs; magneticCalibrationUtc",report);
            StringAssert.Contains("pc.cal_pc_auto_reset_interval=0",report);StringAssert.Contains("config.data 2026-11-24T08:52:00Z",report);StringAssert.Contains("current_device_info.json missing",report);
            Assert.Throws<InvalidOperationException>(()=>c.Validate());
        }
        [Test] public void RotationSpaceSentByTheSdkIsRecognisedFromUnmappedJoints()
        {
            var foot=Quaternion.Euler(10,20,5);var hand=Quaternion.Euler(-30,80,15);
            float[] Frame(bool global)
            {
                var f=RawFrame.Identity(Vector3.up);
                void Set(int joint,Quaternion value){f.q[joint*4]=value.x;f.q[joint*4+1]=value.y;f.q[joint*4+2]=value.z;f.q[joint*4+3]=value.w;}
                Set(7,foot);Set(8,foot);Set(20,hand);Set(21,hand);
                if(global){Set(10,foot);Set(11,foot);Set(22,hand);Set(23,hand);}
                return f.q;
            }
            Assert.AreEqual(true,RebocapSource.SentGlobalRotations(Frame(true)));
            Assert.AreEqual(false,RebocapSource.SentGlobalRotations(Frame(false)));
            // Feet and hands at identity say nothing; contradicting joints are not decided either.
            Assert.IsNull(RebocapSource.SentGlobalRotations(RawFrame.Identity(Vector3.up).q));
            var mixed=Frame(true);mixed[22*4]=0;mixed[22*4+1]=0;mixed[22*4+2]=0;mixed[22*4+3]=1;
            Assert.IsNull(RebocapSource.SentGlobalRotations(mixed));
        }
        [Test] public void InstalledClientFilesCanBeReadWhenTheClientIsOnThisMachine()
        {
            Assume.That(File.Exists(Path.Combine(RebocapClientFiles.DefaultFolder,RebocapClientFiles.ConfigName)),"REBOCAP client is not installed here.");
            var c=new ClientChecklist();string report=RebocapClientFiles.ApplyFolder(c,RebocapClientFiles.DefaultFolder,7690);
            TestContext.WriteLine(report);
            foreach(string field in new[]{"mode=","sixAxis=","groundIk=","aiEngine=","doubleTapReset="})StringAssert.Contains(field,report.Split('\n')[0]);
        }
        [Test] public void ClientFilesReportWhatTheyCannotRead()
        {
            var c=new ClientChecklist{antiMagnetic=true,magneticTolerance=7,confirmed=true};
            string mixed="{\"devices\":[{\"anti_magnet_mode\":true,\"anti_magnet_strength\":12},{\"anti_magnet_mode\":false,\"anti_magnet_strength\":8}]}";
            string report=RebocapClientFiles.Apply(c,null,mixed,null,DateTime.UtcNow,7691);
            Assert.IsTrue(c.antiMagnetic);Assert.AreEqual(7f,c.magneticTolerance);Assert.IsFalse(c.confirmed);
            StringAssert.Contains("antiMagnetic (devices differ)",report);StringAssert.Contains("magneticTolerance (devices differ)",report);StringAssert.Contains("config.data missing",report);
            StringAssert.Contains("ws_port=7690 differs",RebocapClientFiles.Apply(new ClientChecklist(),ClientConfig().Done(),null,null,null,7691));
            // A broken file changes nothing.
            var kept=new ClientChecklist{confirmed=true,sixAxis=true};
            Assert.Throws<FormatException>(()=>RebocapClientFiles.Apply(kept,new byte[]{(byte)'c'},ClientDevices,null,null,7690));
            Assert.IsTrue(kept.confirmed);Assert.IsTrue(kept.sixAxis);Assert.AreEqual("manual",kept.source);
        }
    }
}
