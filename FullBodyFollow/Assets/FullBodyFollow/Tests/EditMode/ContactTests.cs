using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace FullBodyFollow.Tests
{
    // Contact calibration (docs/fullbody_follow_spec.md §2.4.2).
    public class ContactTests
    {
        private static readonly PoseConvention Local=new PoseConvention();
        private static readonly int Count=ContactStep.All.Length;
        private static readonly int[] EveryStep=Enumerable.Range(0,Count).ToArray();
        private static int Step(string id){int index=Array.FindIndex(ContactStep.All,s=>s.id==id);Assert.GreaterOrEqual(index,0,id);return index;}
        private string directory;
        private long counter;
        [SetUp] public void SetUp(){directory=Path.Combine(Path.GetTempPath(),"fullbody-contact-"+Guid.NewGuid().ToString("N"));counter=0;}
        [TearDown] public void TearDown(){if(Directory.Exists(directory))Directory.Delete(directory,true);}
        private static List<ContactSample> Samples(Skeleton body,params int[] steps)=>steps.Select(i=>new ContactSample{step=ContactStep.All[i],frame=ContactDemo.Pose(i,body)}).ToList();
        private RawFrame Stamp(RawFrame pose,double time){var f=pose.Copy();f.recvTime=time;f.index=counter++;f.tpMs=1000+(long)Math.Round(time*1000);return f;}
        // Feeds a held pose at 60 frames per second and advances the time.
        private void Hold(ContactSession session,Skeleton application,RawFrame pose,ref double time,double seconds)
        {
            int count=(int)Math.Round(seconds*60);
            for(int i=0;i<count;i++){var f=Stamp(pose,time);session.Add(f,PoseMath.Forward(f,application,Local));time+=1/60.0;}
        }
        private void Move(ContactSession session,Skeleton application,RawFrame from,RawFrame to,ref double time,double seconds)
        {
            int count=(int)Math.Round(seconds*60);
            for(int i=1;i<=count;i++){var f=Stamp(ContactDemo.Blend(from,to,i/(float)count),time);session.Add(f,PoseMath.Forward(f,application,Local));time+=1/60.0;}
        }

        [Test] public void EigenDecompositionReconstructsASymmetricMatrix()
        {
            var a=new double[,]{{4,1,-2,.5},{1,3,0,1},{-2,0,5,-1},{.5,1,-1,2}};
            ContactFitter.Eigen(a,out var values,out var vectors);
            for(int e=0;e<4;e++)
            {
                double norm=0;
                for(int i=0;i<4;i++)
                {
                    double product=0;for(int j=0;j<4;j++)product+=a[i,j]*vectors[j,e];
                    Assert.That(product,Is.EqualTo(values[e]*vectors[i,e]).Within(1e-10));norm+=vectors[i,e]*vectors[i,e];
                }
                Assert.That(norm,Is.EqualTo(1).Within(1e-10));
            }
            Assert.That(values.Sum(),Is.EqualTo(14).Within(1e-10));
        }
        [Test] public void SurfacePointsLieWhereTheSpecificationPutsThem()
        {
            var s=Skeleton.Mock();var m=s.measurements;var p=PoseMath.RegistrationPose(s);float top=ContactGeometry.HeadTop(s);
            // Upright T pose: the top of the head is at stature; palms face down; the ankle bones are level with the ankle joint.
            Assert.That(ContactGeometry.Point(ContactPoint.HeadTop,p,m,top).y,Is.EqualTo(m.height).Within(1e-5));
            Assert.Less(Vector3.Distance(ContactGeometry.Point(ContactPoint.LeftPalm,p,m,top),p.positions[22]+Vector3.down*m.handThickness/2),1e-6);
            Assert.Less(Vector3.Distance(ContactGeometry.Point(ContactPoint.RightPalm,p,m,top),p.positions[23]+Vector3.down*m.handThickness/2),1e-6);
            Assert.Less(Vector3.Distance(ContactGeometry.Point(ContactPoint.LeftInnerAnkle,p,m,top),p.positions[7]+Vector3.right*m.ankleBreadth/2),1e-6);
            Assert.Less(Vector3.Distance(ContactGeometry.Point(ContactPoint.LeftOuterAnkle,p,m,top),p.positions[7]+Vector3.left*m.ankleBreadth/2),1e-6);
            Assert.Less(Vector3.Distance(ContactGeometry.Point(ContactPoint.RightInnerAnkle,p,m,top),p.positions[8]+Vector3.left*m.ankleBreadth/2),1e-6);
            Assert.Less(Vector3.Distance(ContactGeometry.Point(ContactPoint.RightOuterAnkle,p,m,top),p.positions[8]+Vector3.right*m.ankleBreadth/2),1e-6);
            // The points turn with their segment: hand, head, shank.
            var turned=RawFrame.Identity(Vector3.up);var q=Quaternion.Euler(0,0,90);
            foreach(int joint in new[]{20,15,4}){int i=joint*4;turned.q[i]=q.x;turned.q[i+1]=q.y;turned.q[i+2]=q.z;turned.q[i+3]=q.w;}
            var t=PoseMath.Forward(turned,s,Local);
            Assert.Less(Vector3.Distance(ContactGeometry.Point(ContactPoint.LeftPalm,t,m,top),t.positions[22]+q*Vector3.down*m.handThickness/2),1e-6);
            Assert.Less(Vector3.Distance(ContactGeometry.Point(ContactPoint.HeadTop,t,m,top),t.positions[15]+q*Vector3.up*top),1e-6);
            Assert.Less(Vector3.Distance(ContactGeometry.Point(ContactPoint.LeftInnerAnkle,t,m,top),t.positions[7]+q*Vector3.right*m.ankleBreadth/2),1e-6);
        }
        [Test] public void SyntheticPosesCloseEveryContactOnTheirOwnBodyOnly()
        {
            var application=Skeleton.Mock();var body=ContactDemo.Body(application);
            foreach(int i in EveryStep)
            {
                var frame=ContactDemo.Pose(i,body);
                Assert.Less(ContactGeometry.Gap(ContactStep.All[i],frame,body,Local).magnitude,1e-4f,ContactStep.All[i].id);
                // The same frame on the application's (different) skeleton leaves a gap: this is what the calibration measures.
                Assert.Greater(ContactGeometry.Gap(ContactStep.All[i],frame,application,Local).magnitude,.01f,ContactStep.All[i].id);
            }
            // Palms pressed together face opposite ways.
            var pose=PoseMath.Forward(ContactDemo.Pose(0,body),body,Local);
            Assert.That(Vector3.Angle(pose.rotations[20]*Vector3.down,pose.rotations[21]*Vector3.down),Is.EqualTo(180).Within(.01));
        }
        [Test] public void GapIsLinearInEveryLength()
        {
            var application=Skeleton.Mock();var body=ContactDemo.Body(application);
            foreach(int i in new[]{Step("palms_left"),Step("lpalm_head"),Step("lpalm_lankle")})
            {
                var frame=ContactDemo.Pose(i,body);var step=ContactStep.All[i];
                var origin=ContactGeometry.Gap(step,frame,application,Local);
                foreach(string name in ContactGeometry.Estimable)
                {
                    var field=ContactGeometry.Field(name);
                    Vector3 At(float change){var m=ContactGeometry.CopyLengths(application.measurements);field.SetValue(m,(float)field.GetValue(m)+change);return ContactGeometry.Gap(step,frame,ContactGeometry.Unchecked(m),Local);}
                    Assert.Less(Vector3.Distance(At(.5f)-origin,5*(At(.1f)-origin)),2e-5f,step.id+" "+name);
                }
            }
        }
        private static void Print(string title,ContactFit fit,List<ContactSample> samples)
        {
            TestContext.WriteLine("CONTACT "+title+" sensitivities: "+string.Join(", ",fit.sensitivities.Select(v=>v.ToString("F3")))+" | directions "+fit.directions+" | rms "+fit.rmsBefore.ToString("F4")+" -> "+fit.rmsAfter.ToString("F6")+" | leave-one-out "+fit.rmsLeaveOneOut.ToString("F6"));
            foreach(var p in fit.parameters)TestContext.WriteLine("CONTACT "+title+" "+p.name+": "+p.measured.ToString("F4")+" -> "+p.estimated.ToString("F4")+" determined "+p.determined.ToString("F3")+" se "+p.standardError.ToString("F6"));
            foreach(var s in samples)TestContext.WriteLine("CONTACT "+title+" "+s.step.id+": "+s.before.magnitude.ToString("F4")+" -> "+s.after.magnitude.ToString("F6")+" loo "+s.leaveOneOut.ToString("F6"));
        }
        [Test] public void EstimateReturnsTheKnownDifferencesWhenEveryDirectionIsKept()
        {
            var application=Skeleton.Mock();var body=ContactDemo.Body(application);var samples=Samples(body,EveryStep);
            string before=JsonUtility.ToJson(application.measurements);
            var fit=ContactFitter.Solve(application.measurements,Local,samples,new ContactSettings{minSensitivity=.1f});Print("all kept",fit,samples);
            Assert.AreEqual(before,JsonUtility.ToJson(application.measurements),"The measured lengths must not be changed by the estimate.");
            Assert.IsTrue(fit.valid);Assert.AreEqual(Count,fit.contacts);Assert.AreEqual(3*Count,fit.equations);Assert.AreEqual(6,fit.directions);
            foreach(var (name,metres) in ContactDemo.Differences)
            {
                var p=fit.parameters.Single(x=>x.name==name);
                Assert.That(p.estimated-p.measured,Is.EqualTo(metres).Within(5e-4),name);Assert.That(p.determined,Is.EqualTo(1).Within(1e-3),name);
            }
            Assert.Greater(fit.rmsBefore,.02f);Assert.Less(fit.rmsAfter,5e-4f);Assert.Less(fit.rmsLeaveOneOut,2e-3f);
            foreach(var s in samples)Assert.Less(s.after.magnitude,5e-4f,s.step.id);
        }
        [Test] public void DefaultThresholdEstimatesOnlyWhatTheContactsDetermine()
        {
            var application=Skeleton.Mock();var body=ContactDemo.Body(application);var samples=Samples(body,EveryStep);
            var settings=new ContactSettings();var fit=ContactFitter.Solve(application.measurements,Local,samples,settings);Print("default",fit,samples);
            // The directions that are kept are exactly those at or above the threshold.
            Assert.IsTrue(fit.valid);Assert.AreEqual(fit.sensitivities.Count(v=>v>=settings.minSensitivity),fit.directions);
            foreach(var (name,metres) in ContactDemo.Differences)
            {
                var p=fit.parameters.Single(x=>x.name==name);
                // A length the contacts fully determine is returned; one they only partly determine moves only part of the way.
                if(p.determined>.99f)Assert.That(p.estimated-p.measured,Is.EqualTo(metres).Within(2e-3),name);
                else Assert.Less(Mathf.Abs(p.estimated-p.measured-metres),Mathf.Abs(metres)+2e-3f,name);
                Assert.GreaterOrEqual(p.standardError,0,name);
            }
            Assert.Less(fit.rmsAfter,fit.rmsBefore/8);Assert.Less(fit.rmsLeaveOneOut,fit.rmsBefore/8);
        }
        [Test] public void LengthsTheContactsDoNotDetermineKeepTheirMeasuredValues()
        {
            var application=Skeleton.Mock();var body=ContactDemo.Body(application);
            // Palms together only: nothing involves the legs, and with the fingers at right angles to the left-right axis the hand length has no effect.
            var samples=Samples(body,Step("palms_chest"),Step("palms_forward"),Step("palms_overhead"),Step("palms_down"));
            var fit=ContactFitter.Solve(application.measurements,Local,samples,new ContactSettings());
            TestContext.WriteLine("CONTACT palms only: sensitivities "+string.Join(", ",fit.sensitivities.Select(v=>v.ToString("F3")))+" directions "+fit.directions);
            foreach(string name in new[]{"hand","hipWidth","collarRise"})
            {
                var p=fit.parameters.Single(x=>x.name==name);
                Assert.That(p.estimated,Is.EqualTo(p.measured).Within(1e-6),name);Assert.Less(p.determined,1e-4f,name);
            }
            Assert.Less(fit.directions,4);Assert.Greater(fit.directions,0);Assert.Less(fit.rmsAfter,fit.rmsBefore);
            // With an impossible threshold nothing is estimated and the estimate is not valid.
            var none=ContactFitter.Solve(application.measurements,Local,samples,new ContactSettings{minSensitivity=1000});
            Assert.AreEqual(0,none.directions);Assert.IsFalse(none.valid);
            foreach(var p in none.parameters)Assert.AreEqual(p.measured,p.estimated);
        }
        [Test] public void OnlyTheChosenLengthsChangeAndWarningsAreRaised()
        {
            var application=Skeleton.Mock();var body=ContactDemo.Body(application);var samples=Samples(body,EveryStep);
            var settings=new ContactSettings{estimate=new[]{"upperArm","forearm"},warnChange=.001f};
            var fit=ContactFitter.Solve(application.measurements,Local,samples,settings);
            CollectionAssert.AreEqual(new[]{"upperArm","forearm"},fit.parameters.Select(p=>p.name).ToArray());
            Assert.AreEqual(2,fit.warnings.Count(w=>w.Contains("changes by")));
            Assert.Throws<ArgumentException>(()=>ContactFitter.Solve(application.measurements,Local,samples,new ContactSettings{estimate=new[]{"footLength"}}));
            Assert.Throws<ArgumentException>(()=>ContactFitter.Solve(application.measurements,Local,samples,new ContactSettings{estimate=new[]{"hand","hand"}}));
            // A contact that is recorded but left out does not enter the estimate; its gaps are still computed.
            var left=samples[Count-1];left.used=false;
            var without=ContactFitter.Solve(application.measurements,Local,samples,new ContactSettings());
            Assert.AreEqual(Count-1,without.contacts);Assert.AreEqual(3*(Count-1),without.equations);
            Assert.Greater(left.before.magnitude,.01f);Assert.Less(left.after.magnitude,left.before.magnitude/4);
            Assert.That(left.leaveOneOut,Is.EqualTo(left.after.magnitude));
        }
        [Test] public void CalibrationNeedsTheCaliperValuesAndASkeletonBuiltFromMeasurements()
        {
            var missing=Skeleton.Mock();missing.measurements.handThickness=0;
            Assert.Throws<InvalidOperationException>(()=>new ContactSession(missing,Local,new ContactSettings(),false,0));
            var edited=Skeleton.Mock();edited.offsets[18]=Vector3.left*.5f;
            Assert.Throws<InvalidOperationException>(()=>new ContactSession(edited,Local,new ContactSettings(),false,0));
            Assert.DoesNotThrow(()=>new ContactSession(Skeleton.Mock(),Local,new ContactSettings(),false,0));
        }
        [Test] public void OperatorCaptureTakesTheFrameAtThePressAndRejectsMovement()
        {
            var application=Skeleton.Mock();var body=ContactDemo.Body(application);var events=new List<string>();
            var session=new ContactSession(application,Local,new ContactSettings(),false,0,(type,data)=>events.Add(type));
            RawFrame rest=ContactDemo.Pose(-1,body),first=ContactDemo.Pose(0,body),second=ContactDemo.Pose(1,body);double time=0;
            // Too early: the half second before the press has no frames.
            session.RequestCapture(0);Hold(session,application,first,ref time,.6);
            Assert.AreEqual(1,session.Rejections);Assert.AreEqual(ContactStatus.Pending,session.Status[0]);
            // Held still: the decision waits for the half second after the press, then takes the frame nearest the press.
            Hold(session,application,first,ref time,.6);double press=time;session.RequestCapture(press);
            Hold(session,application,first,ref time,.4);Assert.AreEqual(0,session.Captures);
            Hold(session,application,first,ref time,.2);
            Assert.AreEqual(1,session.Captures);Assert.AreEqual(ContactStatus.Captured,session.Status[0]);Assert.AreEqual(1,session.Index);
            Assert.That(session.Times[0],Is.EqualTo(press).Within(1/60.0));CollectionAssert.AreEqual(first.q,session.Samples[0].frame.q);
            Assert.Less(session.Moved[0],1e-6f);Assert.IsNotNull(session.Fit);
            // Moving inside the window: rejected, the step stays open.
            Hold(session,application,second,ref time,1);session.RequestCapture(time);Move(session,application,second,rest,ref time,.6);
            Assert.AreEqual(2,session.Rejections);Assert.AreEqual(ContactStatus.Pending,session.Status[1]);Assert.AreEqual(1,session.Index);
            StringAssert.Contains("Moved",session.Prompt);
            CollectionAssert.AreEqual(new[]{"contact_rejected","contact_captured","contact_rejected"},events);
        }
        [Test] public void SoloCapturesOnlyAPoseThatWasMovedIntoBroughtTogetherAndHeld()
        {
            var application=Skeleton.Mock();var body=ContactDemo.Body(application);
            var settings=new ContactSettings{soloStartSeconds=1,soloPauseSeconds=1,soloHoldSeconds=1};
            var session=new ContactSession(application,Local,settings,true,0);
            RawFrame rest=ContactDemo.Pose(-1,body),first=ContactDemo.Pose(0,body),apart=ContactDemo.Pose(Step("lpalm_head"),body),second=ContactDemo.Pose(1,body);double time=0;
            // Waiting time after the start: nothing is opened.
            Hold(session,application,rest,ref time,.9);Assert.AreEqual(0,session.StepStarts);StringAssert.StartsWith("Next pose",session.Prompt);
            // Standing still without having moved: never captured.
            Hold(session,application,rest,ref time,3);Assert.AreEqual(1,session.StepStarts);Assert.AreEqual(0,session.Captures);Assert.AreEqual("Move into the pose.",session.Prompt);
            // Moved and held, but the two palms are far apart: not captured.
            Move(session,application,rest,apart,ref time,.5);Hold(session,application,apart,ref time,2);
            Assert.AreEqual(0,session.Captures);Assert.AreEqual("Bring the two points together.",session.Prompt);
            // Into the pose: half a second of holding is not enough, and it is counted aloud; the full second captures.
            Move(session,application,apart,first,ref time,.5);Hold(session,application,first,ref time,.6);
            Assert.AreEqual(0,session.Captures);Assert.GreaterOrEqual(session.Ticks,1);Assert.Greater(session.HoldProgress,.4f);
            Hold(session,application,first,ref time,.6);
            Assert.AreEqual(1,session.Captures);Assert.AreEqual(ContactStatus.Captured,session.Status[0]);Assert.AreEqual(1,session.Index);
            CollectionAssert.AreEqual(first.q,session.Samples[0].frame.q);Assert.LessOrEqual(session.Moved[0],2*settings.soloStillTolerance);
            // Staying in the old pose after the pause does not capture the next step.
            Hold(session,application,first,ref time,3);Assert.AreEqual(2,session.StepStarts);Assert.AreEqual(1,session.Captures);
            // Moving on with the palms still together does.
            Move(session,application,first,second,ref time,.5);Hold(session,application,second,ref time,1.2);
            Assert.AreEqual(2,session.Captures);Assert.AreEqual(2,session.Index);
            // Moving on at once, before the waiting time is over, also counts as having moved into the pose.
            var third=ContactDemo.Pose(2,body);Move(session,application,second,third,ref time,.3);Assert.AreEqual(2,session.StepStarts);
            Hold(session,application,third,ref time,2.4);Assert.AreEqual(3,session.StepStarts);Assert.AreEqual(3,session.Captures);
        }
        [Test] public void SkipBackAndUseChangeWhatIsEstimated()
        {
            var application=Skeleton.Mock();var body=ContactDemo.Body(application);var settings=new ContactSettings{soloStartSeconds=0,soloPauseSeconds=0,soloHoldSeconds=.5f};
            var session=new ContactSession(application,Local,settings,false,0);double time=0;
            void Capture(int step){var pose=ContactDemo.Pose(step,body);Hold(session,application,pose,ref time,.7);session.RequestCapture(time);Hold(session,application,pose,ref time,.6);}
            Capture(0);session.Skip(time);Assert.AreEqual(ContactStatus.Skipped,session.Status[1]);Assert.AreEqual(2,session.Index);
            Capture(2);Capture(3);Capture(4);Assert.AreEqual(4,session.Fit.contacts);
            session.SetUsed(4,false);Assert.AreEqual(3,session.Fit.contacts);session.SetUsed(4,true);Assert.AreEqual(4,session.Fit.contacts);
            // Back discards the capture before the open step and opens it again.
            session.Back(time);Assert.AreEqual(4,session.Index);Assert.AreEqual(ContactStatus.Pending,session.Status[4]);Assert.AreEqual(3,session.Fit.contacts);
            Capture(4);for(int step=5;step<Count;step++)Capture(step);
            // A skipped step counts as done; it can still be opened again afterwards.
            Assert.IsTrue(session.Finished);Assert.AreEqual(1,session.Finishes);Assert.AreEqual(Count-1,session.Fit.contacts);
            session.Reopen(1,time);Assert.IsFalse(session.Finished);Assert.AreEqual(1,session.Index);Capture(1);
            Assert.IsTrue(session.Finished);Assert.AreEqual(2,session.Finishes);Assert.AreEqual(Count,session.Fit.contacts);
            var report=JsonUtility.FromJson<ContactReport>(JsonUtility.ToJson(session.Report()));
            Assert.AreEqual(Count,report.steps.Length);Assert.IsTrue(report.hasFit);Assert.AreEqual("Captured",report.steps[Count-1].status);
            CollectionAssert.AreEqual(session.Samples[Count-1].frame.q,report.steps[Count-1].frame.q);Assert.AreEqual(6,report.fit.parameters.Length);
            session.Close();Assert.Throws<InvalidOperationException>(()=>session.Skip(time));
        }
        private sealed class TestSource:QueuedSource
        {
            public override void Start(){connected=true;}public override void Tick(double now){}
            public void Emit(RawFrame f){Enqueue(f);}
            public override void Dispose(){connected=false;}
        }
        [Test] public void EngineSavesTheCalibrationAppliesItAndCarriesItIntoLaterSessions()
        {
            var cfg=new AppConfig{skeleton=Skeleton.Mock(),input=InputKind.Synthetic,performerId="MOCK"};
            // Every direction is kept here so that the applied lengths can be compared with the synthetic body.
            cfg.contact.soloStartSeconds=0;cfg.contact.soloPauseSeconds=.1f;cfg.contact.soloHoldSeconds=.5f;cfg.contact.minSensitivity=.1f;
            var body=ContactDemo.Body(cfg.skeleton);var clock=new SessionClock();string measured=JsonUtility.ToJson(cfg.skeleton.measurements);
            using(var engine=new SessionEngine(cfg,clock,directory,.3f))
            {
                var source=new TestSource();engine.Connect(source);double time=clock.Now;var previous=ContactDemo.Pose(-1,body);
                source.Emit(Stamp(previous,time));engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);
                Assert.Throws<InvalidOperationException>(()=>engine.ApplyContacts());
                engine.BeginContacts(true);Assert.AreEqual(SessionPhase.Contacts,engine.Phase);Assert.IsTrue(engine.Busy);
                foreach(int step in EveryStep)
                {
                    // Solo mode follows the time of the frames, so the frames can run ahead of the wall clock.
                    var pose=ContactDemo.Pose(step,body);
                    for(int i=0;i<12;i++){time+=1/60.0;source.Emit(Stamp(previous,time));}
                    for(int i=1;i<=30;i++){time+=1/60.0;source.Emit(Stamp(ContactDemo.Blend(previous,pose,i/30f),time));}
                    for(int i=0;i<50;i++){time+=1/60.0;source.Emit(Stamp(pose,time));}
                    engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);previous=pose;
                    Assert.AreEqual(step+1,engine.Contacts.Captures,ContactStep.All[step].id);
                }
                Assert.IsTrue(engine.Contacts.Finished);string folder=engine.ContactsDirectory;engine.Stop();
                Assert.IsTrue(engine.Contacts.Closed);Assert.AreEqual(SessionPhase.Setup,engine.Phase);
                // What is on disk: a session of its own kind that cannot be mistaken for a trial, the raw frames, the events and the report.
                var meta=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(folder,"meta.json")));
                Assert.AreEqual("contacts",meta.kind);Assert.IsFalse(meta.trial_valid);CollectionAssert.Contains(meta.invalid_reason,"contact_calibration_only");Assert.AreEqual("1.4.0",meta.app_version);
                string events=File.ReadAllText(Path.Combine(folder,"events.csv"));
                Assert.AreEqual(Count,events.Split(new[]{"\"contact_captured\""},StringSplitOptions.None).Length-1);StringAssert.Contains("contact_calibration_start",events);StringAssert.Contains("contact_fit",events);
                var report=JsonUtility.FromJson<ContactReport>(File.ReadAllText(Path.Combine(folder,"contacts.json")));
                Assert.AreEqual("fullbodyfollow-contacts",report.format);Assert.IsTrue(report.solo);Assert.AreEqual(Count,report.steps.Count(s=>s.status=="Captured"));
                Assert.AreEqual(measured,JsonUtility.ToJson(report.measured));
                var frames=Recording.LoadForReplay(folder).frames;
                foreach(var row in report.steps)CollectionAssert.AreEqual(frames.Single(f=>f.index==row.frame_index).q,row.frame.q,row.id);
                // The report alone reproduces the estimate.
                var again=ContactFitter.Solve(report.measured,report.convention,report.steps.Select((row,i)=>new ContactSample{step=ContactStep.All[i],frame=row.frame}).ToList(),report.settings);
                for(int i=0;i<again.parameters.Length;i++)Assert.That(again.parameters[i].estimated,Is.EqualTo(report.fit.parameters[i].estimated).Within(1e-6));
                // An estimate made for other measurements is refused.
                float thickness=cfg.skeleton.measurements.handThickness;cfg.skeleton.measurements.handThickness+=.01f;
                StringAssert.Contains("changed",Assert.Throws<InvalidOperationException>(()=>engine.ApplyContacts()).Message);
                cfg.skeleton.measurements.handThickness=thickness;
                // Applying: the lengths of the synthetic body, the record of what was replaced, and registration and alignment required again.
                engine.SetManualAlignment(default);engine.ApplyContacts();
                var m=cfg.skeleton.measurements;Assert.IsTrue(m.contactAdjustment.applied);Assert.AreEqual(Path.GetFileName(folder),m.contactAdjustment.session);
                foreach(var (name,metres) in ContactDemo.Differences)
                    Assert.That((float)ContactGeometry.Field(name).GetValue(m),Is.EqualTo((float)ContactGeometry.Field(name).GetValue(body.measurements)).Within(5e-4),name);
                Assert.IsTrue(cfg.skeleton.mockOnly);Assert.IsFalse(engine.Aligned);Assert.IsFalse(engine.Registered);
                for(int j=0;j<24;j++)Assert.Less(Vector3.Distance(cfg.skeleton.offsets[j],Skeleton.OffsetsFor(m)[j]),1e-7f);
                Assert.AreEqual(measured,JsonUtility.ToJson(ContactAdjustment.Measured(m)));
                // A later session carries the applied calibration in its events and in its settings.
                engine.SetManualAlignment(default);engine.BeginRecording();engine.Stop();
                StringAssert.Contains("contact_calibration_applied",File.ReadAllText(Path.Combine(engine.LastSavedDirectory,"events.csv")));
                var later=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(engine.LastSavedDirectory,"meta.json")));
                Assert.IsTrue(later.settings.skeleton.measurements.contactAdjustment.applied);Assert.AreEqual(6,later.settings.skeleton.measurements.contactAdjustment.names.Length);
                // A second calibration starts from the measured lengths, not from the applied estimate.
                source.Emit(Stamp(previous,time+1));engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);
                engine.BeginContacts(false);Assert.AreEqual(measured,JsonUtility.ToJson(engine.Contacts.Measured));engine.Stop();
                // Reverting puts the measured lengths back exactly.
                engine.RevertContacts();Assert.AreEqual(measured,JsonUtility.ToJson(cfg.skeleton.measurements));Assert.IsFalse(engine.Aligned);
                Assert.Throws<InvalidOperationException>(()=>engine.RevertContacts());
            }
        }
        [Test] public void LandmarkFilesCarryTheCaliperValuesWhenPresent()
        {
            var landmarks=new LandmarkMeasurements{stature=1.7f,ankleHeight=.07f,kneeHeight=.47f,trochanterHeight=.88f,c7Height=1.45f,acromionHeight=1.4f,earHeight=1.58f,
                acromionBreadth=.38f,asisBreadth=.24f,sternalBreadth=.05f,upperArm=.3f,forearm=.25f,hand=.09f,footLength=.25f,footWidth=.1f,heelBehindAnkle=.05f,ankleToToe=.13f};
            var plain=landmarks.ToBodyMeasurements();Assert.AreEqual(0,plain.handThickness);Assert.AreEqual(0,plain.ankleBreadth);
            Assert.DoesNotThrow(()=>Skeleton.FromMeasurements(plain));
            landmarks.handThickness=.027f;landmarks.ankleBreadth=.068f;
            var measured=landmarks.ToBodyMeasurements();Assert.AreEqual(.027f,measured.handThickness);Assert.AreEqual(.068f,measured.ankleBreadth);
            // The two values do not enter the 22 lengths of the skeleton.
            var a=Skeleton.FromMeasurements(plain).offsets;var b=Skeleton.FromMeasurements(measured).offsets;for(int j=0;j<24;j++)Assert.AreEqual(a[j],b[j]);
            landmarks.ankleBreadth=-.01f;Assert.Throws<ArgumentException>(()=>landmarks.ToBodyMeasurements());
        }
        [Test] public void SyntheticSourcePerformsTheOpenStepAndReturnsWithoutAJump()
        {
            var application=Skeleton.Mock();var clock=new SessionClock();var source=new SyntheticSource(clock,application,MotionKind.TPose);
            var frames=new List<RawFrame>();var notices=new List<SourceNotice>();
            source.Start();double start=clock.Now;source.Tick(start+.2);source.ContactStep=0;source.Tick(start+.2+SyntheticSource.ContactTransitionSeconds+.5);
            source.ContactStep=-1;source.Tick(start+.2+2*SyntheticSource.ContactTransitionSeconds+1);source.Drain(frames,notices);
            var body=ContactDemo.Body(application);var step=ContactStep.All[0];
            // Somewhere in the middle the palms touch on the synthetic body and stay touching.
            Assert.GreaterOrEqual(frames.Count(f=>ContactGeometry.Gap(step,f,body,Local).magnitude<1e-4f),25);
            for(int i=1;i<frames.Count;i++)Assert.Less(Vector3.Distance(frames[i].trans,frames[i-1].trans),.05f);
            Assert.Greater(ContactGeometry.Gap(step,frames[frames.Count-1],body,Local).magnitude,.5f);
        }
    }
}
