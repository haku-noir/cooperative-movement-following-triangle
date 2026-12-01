using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace FullBodyFollow.Tests
{
    // Posture transitions (docs/posture_transition_spec.md §9.1): detection, the figures of the check, the saved file,
    // the mapping from trial time to recording time, and what a trial in transition mode shows and logs.
    public class TransitionTests
    {
        private const int Head=0,LeftHand=1,RightHand=2;
        private string directory;
        [SetUp] public void SetUp(){directory=Path.Combine(Path.GetTempPath(),"fullbody-transition-test-"+Guid.NewGuid().ToString("N"));}
        [TearDown] public void TearDown(){if(Directory.Exists(directory))Directory.Delete(directory,true);}

        private static float MinimumJerk(double s)=>s<=0?0:s>=1?1:(float)(s*s*s*(10+s*(-15+6*s)));
        // A track at 60 frames a second in which the head stands at (0, 1.6, 0), the hands start half a metre in front of the shoulders, and the feet rest on the floor.
        private static MotionTrack Track(double seconds,Func<double,Vector3> rightHand,Func<double,Vector3> leftHand=null,Func<double,Quaternion> head=null,Quaternion? pelvis=null)
        {
            int n=(int)Math.Round(seconds*60)+1;
            var track=new MotionTrack{times=new double[n],vertices=new Vector3[n][],head=new Quaternion[n],pelvis=new Quaternion[n]};
            for(int i=0;i<n;i++)
            {
                double t=i/60.0;track.times[i]=t;
                track.vertices[i]=new[]{new Vector3(0,1.6f,0),leftHand==null?new Vector3(-.3f,1.2f,.5f):leftHand(t),rightHand(t),new Vector3(-.1f,.08f,0),new Vector3(.1f,.08f,0)};
                track.head[i]=head==null?Quaternion.identity:head(t);track.pelvis[i]=pelvis??Quaternion.identity;
            }
            return track;
        }
        private static readonly Vector3 RightRest=new Vector3(.3f,1.2f,.5f);
        private static Func<double,Vector3> Reach(Vector3 from,params (double start,double duration,Vector3 by)[] moves)=>t=>
        {
            Vector3 p=from;foreach(var move in moves)p+=move.by*MinimumJerk((t-move.start)/move.duration);return p;
        };
        private static TransitionFile Analyze(MotionTrack track,Action<TransitionDetection> change=null)
        {
            var detection=new TransitionDetection();change?.Invoke(detection);return TransitionAnalysis.Analyze(track,detection,new TransitionView());
        }
        private static TransitionFile AnalyzeSample(out Recording recording)
        {
            recording=TransitionDemo.Sample();return TransitionAnalysis.Analyze(recording,new VertexDefinition(),new TransitionDetection(),new TransitionView());
        }

        [Test] public void SpeedIsDisplacementOverTheWindowAndTheWindowShrinksAtTheEnds()
        {
            // x = t²: over a centred window the mean speed is 2t; at the first frame only the half window after it exists.
            var track=Track(1,t=>new Vector3((float)(t*t),0,0));
            var speed=TransitionAnalysis.Speeds(track.times,track.vertices,RightHand,.1);
            Assert.That(speed[30],Is.EqualTo(1f).Within(1e-4));Assert.That(speed[45],Is.EqualTo(1.5f).Within(1e-4));
            Assert.That(speed[0],Is.EqualTo(.05f).Within(1e-4),"The first frame uses the frames up to 0.05 s after it.");
            Assert.That(speed[60],Is.EqualTo(1.95f).Within(1e-4),"The last frame uses the frames from 0.05 s before it.");
            Assert.AreEqual(0,TransitionAnalysis.Speeds(track.times,track.vertices,Head,.1)[30]);
            // A frame exactly half a window away is inside the window: with timestamps in milliseconds, 2.050 and 2.150 belong to the window of 2.100.
            var grid=new MotionTrack{times=new[]{2.0,2.017,2.033,2.05,2.067,2.083,2.1,2.117,2.133,2.15,2.167},vertices=new Vector3[11][]};
            for(int i=0;i<11;i++)grid.vertices[i]=new[]{Vector3.zero,Vector3.zero,new Vector3(i*i,0,0),Vector3.zero,Vector3.zero};
            Assert.That(TransitionAnalysis.Speeds(grid.times,grid.vertices,RightHand,.1)[6],Is.EqualTo((81-9)/.1f).Within(1e-2));
            // A window narrower than the frame interval contains only the frame itself.
            Assert.AreEqual(0,TransitionAnalysis.Speeds(track.times,track.vertices,RightHand,.01)[30]);
        }
        [Test] public void ExcursionsAboveTheThresholdShorterThanTheMinimumAreNotMovement()
        {
            var times=Enumerable.Range(0,60).Select(i=>i/60.0).ToArray();var speed=new float[60];
            for(int i=10;i<=15;i++)speed[i]=.2f;   // 5 frame intervals = 0.083 s
            for(int i=30;i<=36;i++)speed[i]=.2f;   // 6 frame intervals = 0.1 s: exactly the minimum counts, whatever the rounding of 36/60 − 30/60
            speed[50]=.05f;
            var moving=TransitionAnalysis.Moving(times,speed,.05f,.1);
            Assert.IsFalse(moving.Skip(10).Take(6).Any(x=>x));Assert.IsTrue(moving.Skip(30).Take(7).All(x=>x));Assert.IsFalse(moving[29]);Assert.IsFalse(moving[37]);
            Assert.IsFalse(moving[50],"A single frame at the threshold lasts no time.");
        }
        [Test] public void SampleRecordingGivesItsFourTransitionsAndMovedParts()
        {
            var file=AnalyzeSample(out var recording);
            Assert.AreEqual(TransitionDemo.TransitionCount,file.transitions.Count);Assert.AreEqual(0,file.ignored);CollectionAssert.IsEmpty(file.warnings);
            for(int k=0;k<file.transitions.Count;k++)
            {
                var t=file.transitions[k];Assert.AreEqual(k+1,t.index);
                var expected=TransitionDemo.Moves.Where(m=>m.transition==k+1).Select(m=>m.right?"rhand":"lhand").OrderBy(x=>x).ToArray();
                CollectionAssert.AreEqual(expected,t.parts.Where(p=>p.moved).Select(p=>p.name).OrderBy(x=>x).ToArray(),"transition "+(k+1));
                Assert.AreEqual(expected.Length,t.moved_count);
                foreach(var part in t.parts.Where(p=>!p.moved)){Assert.AreEqual(-1,part.onset_s);Assert.AreEqual(-1,part.end_s);Assert.AreEqual(-1,part.onset_delay_s);Assert.AreEqual(0,part.distance_m,1e-6);}
            }
            Assert.AreEqual(recording.frames.Count,file.frames);Assert.AreEqual("TRANSITION-SAMPLE",file.recording_id);Assert.AreEqual("1.4.0",file.app_version);
            Assert.That(file.duration_s,Is.EqualTo(TransitionDemo.MotionSeconds).Within(.001));
        }
        private static Vector3 SampleHand(bool right,double time,Skeleton skeleton)=>PoseMath.Forward(TransitionDemo.Pose(time,skeleton),skeleton,new PoseConvention()).positions[right?23:22];
        // When the windowed speed of the generated motion itself crosses the threshold, found on a 1 ms grid without using the detector.
        private static double Crossing(bool right,double from,double to,bool rising,Skeleton skeleton)
        {
            var d=new TransitionDetection();
            for(double t=from;t<=to;t+=.001)
            {
                float speed=Vector3.Distance(SampleHand(right,t+d.speedWindowSeconds/2,skeleton),SampleHand(right,t-d.speedWindowSeconds/2,skeleton))/d.speedWindowSeconds;
                if(rising?speed>=d.speedThreshold:speed<d.speedThreshold)return t;
            }
            return double.NaN;
        }
        [Test] public void OnsetsAndEndsFollowTheSpeedOfTheGeneratedMotion()
        {
            var file=AnalyzeSample(out var recording);var skeleton=recording.meta.settings.skeleton;
            foreach(var move in TransitionDemo.Moves)
            {
                var part=file.transitions[move.transition-1].parts[move.right?RightHand:LeftHand];
                double middle=move.start+move.duration/2,onset=Crossing(move.right,move.start-.2,middle,true,skeleton),end=Crossing(move.right,middle,move.start+move.duration+.2,false,skeleton);
                Debug.Log("TRANSITION "+move.transition+" "+part.name+" true start "+move.start+" onset "+part.onset_s.ToString("F3")+" (speed crossing "+onset.ToString("F3")+") end "+part.end_s.ToString("F3")+" (speed crossing "+end.ToString("F3")+")");
                // The detected time is the first frame at or after the crossing (frames are 1/60 s apart, timestamps in whole milliseconds).
                Assert.That(part.onset_s,Is.InRange(onset-.002,onset+1/60.0+.002),"onset of move "+move.transition+" "+part.name);
                Assert.That(part.end_s,Is.InRange(end-.002,end+1/60.0+.002),"end of move "+move.transition+" "+part.name);
                Assert.That(part.onset_s,Is.InRange(move.start,move.start+.3));Assert.That(part.end_s,Is.InRange(move.start+move.duration-.3,move.start+move.duration));
                Assert.AreEqual(1,part.bursts);
            }
            // Transition 2: the left hand was started 0.1 s after the right hand.
            var second=file.transitions[1];
            Assert.That(second.onset_spread_s,Is.EqualTo(.1).Within(.035));Assert.AreEqual(0,second.parts[RightHand].onset_delay_s,1e-9);
            Assert.That(second.parts[LeftHand].onset_delay_s,Is.EqualTo(second.onset_spread_s).Within(1e-9));
            Assert.AreEqual(second.parts[RightHand].onset_s,second.onset_s,1e-9);Assert.AreEqual(second.parts[LeftHand].end_s,second.end_s,1e-9);
            Assert.AreEqual(second.end_s-second.onset_s,second.duration_s,1e-9);Assert.AreEqual(0,file.transitions[0].onset_spread_s,1e-9);
        }
        [Test] public void ShortPausesJoinLongPausesSplitAndSmallMovesAreIgnored()
        {
            Vector3 step=new Vector3(.2f,0,0);
            var joined=Analyze(Track(4,Reach(RightRest,(1.0,.5,step),(1.8,.5,step))));
            Assert.AreEqual(1,joined.transitions.Count);Assert.AreEqual(2,joined.transitions[0].parts[RightHand].bursts);
            Assert.IsTrue(joined.warnings.Any(w=>w.Contains("2 separate bursts")));Assert.That(joined.transitions[0].parts[RightHand].distance_m,Is.EqualTo(.4f).Within(5e-3));
            var split=Analyze(Track(4,Reach(RightRest,(1.0,.5,step),(2.3,.5,step))));
            Assert.AreEqual(2,split.transitions.Count);Assert.AreEqual(1,split.transitions[0].parts[RightHand].bursts);
            Assert.That(split.transitions[1].static_before_s,Is.EqualTo(split.transitions[1].active_start_s-split.transitions[0].active_end_s).Within(1e-9));
            // With a longer limit the same recording is one transition again.
            Assert.AreEqual(1,Analyze(Track(4,Reach(RightRest,(1.0,.5,step),(2.3,.5,step))),d=>d.minHoldSeconds=1.5f).transitions.Count);
            // A 2 cm twitch is fast enough to count as movement but ends where it started within the displacement limit.
            var twitch=Analyze(Track(4,Reach(RightRest,(1.0,.2,new Vector3(.02f,0,0)),(2.5,.5,step))));
            Assert.AreEqual(1,twitch.ignored);Assert.AreEqual(1,twitch.transitions.Count);Assert.That(twitch.transitions[0].onset_s,Is.GreaterThan(2.5));
            Assert.AreEqual(0,Analyze(Track(4,Reach(RightRest,(1.0,.2,new Vector3(.02f,0,0))))).transitions.Count);
            Assert.AreEqual(1,Analyze(Track(4,Reach(RightRest,(1.0,.2,new Vector3(.02f,0,0)))),d=>d.minDisplacement=.01f).transitions.Count);
        }
        [Test] public void RecordingThatEndsDuringAMoveOrHasNoneWarns()
        {
            var cut=Analyze(Track(1.5,Reach(RightRest,(1.0,1.0,new Vector3(.4f,0,0)))));
            Assert.AreEqual(1,cut.transitions.Count);Assert.IsTrue(cut.warnings.Any(w=>w.Contains("ends while the body is still moving")));
            Assert.That(cut.transitions[0].active_end_s,Is.EqualTo(1.5).Within(1e-9));
            var none=Analyze(Track(2,t=>RightRest));
            Assert.AreEqual(0,none.transitions.Count);CollectionAssert.Contains(none.warnings,"No transition found.");Assert.AreEqual(2,none.final_hold_s,1e-9);
        }
        [Test] public void HoldPointsLieBeforeTheActivityAndHalfwayWhenTheStillnessIsShort()
        {
            var file=AnalyzeSample(out _);var detection=new TransitionDetection();
            for(int k=0;k<file.transitions.Count;k++)
            {
                var t=file.transitions[k];double previousEnd=k==0?0:file.transitions[k-1].active_end_s;
                Assert.That(t.static_before_s,Is.EqualTo(t.active_start_s-previousEnd).Within(1e-9));
                Assert.That(t.start_s,Is.EqualTo(t.active_start_s-detection.leadSeconds).Within(1e-6));
                Assert.That(t.active_start_s,Is.LessThanOrEqualTo(t.onset_s));Assert.That(t.active_end_s,Is.GreaterThanOrEqualTo(t.end_s));
            }
            Assert.That(file.final_hold_s,Is.EqualTo(file.transitions.Last().active_end_s+detection.tailSeconds).Within(1e-6));
            // A lead longer than half the stillness: the hold point is halfway, and a stillness under the lower limit (here one second) is reported.
            var track=Track(3,Reach(RightRest,(.6,.5,new Vector3(.3f,0,0)),(2.0,.5,new Vector3(0,.3f,0))));
            var tight=Analyze(track,d=>{d.leadSeconds=1;d.shortStaticSeconds=1;});
            Assert.AreEqual(2,tight.transitions.Count);
            Assert.That(tight.transitions[0].start_s,Is.EqualTo(tight.transitions[0].active_start_s/2).Within(1e-6));
            Assert.That(tight.transitions[1].start_s,Is.EqualTo((tight.transitions[0].active_end_s+tight.transitions[1].active_start_s)/2).Within(1e-6));
            Assert.IsTrue(tight.warnings.Any(w=>w.StartsWith("Transition 1: the body was still for only")));Assert.IsTrue(tight.warnings.Any(w=>w.StartsWith("Transition 2: the body was still for only")));
            // The last hold point never lies after the last frame.
            Assert.AreEqual(3,Analyze(track,d=>d.tailSeconds=5).final_hold_s,1e-9);
        }
        [Test] public void DistanceDirectionPathSeparationAndHeadChangeAreReported()
        {
            // The right hand moves 0.3 m along world +x while the head turns 30° to the right; the pelvis faces world +x, so the move is "forward".
            var track=Track(3,Reach(new Vector3(-.3f,1.6f,.3f),(1.0,1.0,new Vector3(.6f,0,0))),t=>new Vector3(-.3f,1.6f,.3f),
                t=>Quaternion.Euler(0,30*MinimumJerk(t-1),0),Quaternion.Euler(0,90,0));
            var t1=Analyze(track).transitions.Single();var hand=t1.parts[RightHand];
            Assert.IsTrue(hand.moved);Assert.That(hand.distance_m,Is.EqualTo(.6f).Within(5e-3));Assert.That(hand.path_m,Is.EqualTo(.6f).Within(5e-3));
            Assert.That(hand.displacement.z,Is.EqualTo(.6f).Within(5e-3),"forward of the pelvis heading");Assert.That(hand.displacement.x,Is.EqualTo(0).Within(1e-4));Assert.That(hand.displacement.y,Is.EqualTo(0).Within(1e-4));
            // Minimum-jerk peak speed is 1.875 × distance / duration.
            Assert.That(hand.peak_speed_mps,Is.EqualTo(1.875f*.6f).Within(.02));
            // Seen from the head at (0, 1.6, 0): both hands at (-0.3, ·, 0.3) before, and at (-0.3, ·, 0.3) and (0.3, ·, 0.3) after.
            Assert.That(t1.hand_separation_start_deg,Is.EqualTo(0).Within(.5));Assert.That(t1.hand_separation_end_deg,Is.EqualTo(90).Within(.5));
            Assert.That(t1.head_yaw_change_deg,Is.EqualTo(30).Within(.5));Assert.That(t1.head_pitch_change_deg,Is.EqualTo(0).Within(.5));
            // After the move the head faces 30° right and the right hand lies 45° right: 15° off the forward axis. The left hand lies 45° left: 75° off.
            Assert.That(hand.eccentricity_end_deg,Is.EqualTo(15).Within(.5));Assert.That(t1.parts[LeftHand].eccentricity_end_deg,Is.EqualTo(75).Within(.5));
            // Looking down by 20° is a positive change of −20° in pitch (up is positive).
            var nod=Analyze(Track(3,Reach(RightRest,(1.0,1.0,new Vector3(0,.3f,0))),null,t=>Quaternion.Euler(20*MinimumJerk(t-1),0,0))).transitions.Single();
            Assert.That(nod.head_pitch_change_deg,Is.EqualTo(-20).Within(.5));Assert.That(nod.parts[RightHand].displacement.y,Is.EqualTo(.3f).Within(5e-3));
        }
        [Test] public void OutsideIsDecidedInTheHeadFrameByTheTwoHalfAngles()
        {
            var view=new TransitionView();Vector3 head=new Vector3(1,1.6f,-2);
            Vector3 At(float azimuth,float elevation)=>head+new Vector3(Mathf.Tan(azimuth*Mathf.Deg2Rad),Mathf.Tan(elevation*Mathf.Deg2Rad),1)*.7f;
            Assert.IsFalse(TransitionAnalysis.Outside(head,Quaternion.identity,At(0,0),view));
            Assert.IsFalse(TransitionAnalysis.Outside(head,Quaternion.identity,At(54,0),view));Assert.IsTrue(TransitionAnalysis.Outside(head,Quaternion.identity,At(56,0),view));
            Assert.IsFalse(TransitionAnalysis.Outside(head,Quaternion.identity,At(-54,0),view));Assert.IsTrue(TransitionAnalysis.Outside(head,Quaternion.identity,At(-56,0),view));
            Assert.IsFalse(TransitionAnalysis.Outside(head,Quaternion.identity,At(0,47),view));Assert.IsTrue(TransitionAnalysis.Outside(head,Quaternion.identity,At(0,49),view));
            Assert.IsFalse(TransitionAnalysis.Outside(head,Quaternion.identity,At(0,-47),view));Assert.IsTrue(TransitionAnalysis.Outside(head,Quaternion.identity,At(0,-49),view));
            Assert.IsTrue(TransitionAnalysis.Outside(head,Quaternion.identity,head+Vector3.back,view),"behind the head");
            // Turning the head 40° to the right brings a point 80° to the right into view and puts one 30° to the left out of it.
            var turned=Quaternion.Euler(0,40,0);
            Assert.IsFalse(TransitionAnalysis.Outside(head,turned,At(80,0),view));Assert.IsTrue(TransitionAnalysis.Outside(head,turned,At(-30,0),view));
            Assert.IsTrue(TransitionAnalysis.Outside(head,Quaternion.identity,At(20,0),new TransitionView{viewHalfHorizontalDeg=10}));
        }
        [Test] public void SampleRecordingReportsTheHandLeavingAndReturning()
        {
            var file=AnalyzeSample(out _);
            foreach(var t in file.transitions.Take(2))foreach(var part in new[]{t.parts[LeftHand],t.parts[RightHand]})
            {Assert.IsFalse(part.outside_at_start,part.name);Assert.IsFalse(part.outside_at_end,part.name);CollectionAssert.IsEmpty(part.outside,"transition "+t.index+" "+part.name);}
            var leaving=file.transitions[2].parts[RightHand];var returning=file.transitions[3].parts[RightHand];
            Debug.Log("TRANSITION outside spans: leaving "+string.Join(" ",leaving.outside.Select(s=>s.from_s.ToString("F3")+"–"+s.to_s.ToString("F3")))+"; returning "+string.Join(" ",returning.outside.Select(s=>s.from_s.ToString("F3")+"–"+s.to_s.ToString("F3"))));
            Assert.IsFalse(leaving.outside_at_start);Assert.IsTrue(leaving.outside_at_end);Assert.AreEqual(1,leaving.outside.Count);
            Assert.That(leaving.outside[0].from_s,Is.InRange(file.transitions[2].onset_s,file.transitions[2].end_s));Assert.AreEqual(file.transitions[3].start_s,leaving.outside[0].to_s,1e-9);
            Assert.IsTrue(returning.outside_at_start);Assert.IsFalse(returning.outside_at_end);Assert.AreEqual(1,returning.outside.Count);
            Assert.AreEqual(file.transitions[3].start_s,returning.outside[0].from_s,1e-9);Assert.That(returning.outside[0].to_s,Is.InRange(file.transitions[3].onset_s,file.transitions[3].end_s));
            // The left hand stays in view throughout, and the head never counts as outside.
            foreach(var t in file.transitions){CollectionAssert.IsEmpty(t.parts[LeftHand].outside);CollectionAssert.IsEmpty(t.parts[Head].outside);Assert.IsFalse(t.parts[Head].outside_at_end);}
            // The feet are below the field of a head that looks straight ahead.
            Assert.IsTrue(file.transitions[0].parts[3].outside_at_start);Assert.AreEqual(1,file.transitions[0].parts[3].outside.Count);
        }
        [Test] public void StillnessOutsideTheTwoLimitsIsReportedExceptBeforeTheFirstTransition()
        {
            var defaults=new TransitionDetection();Assert.AreEqual(.6f,defaults.shortStaticSeconds);Assert.AreEqual(1.2f,defaults.longStaticSeconds);
            // Three moves: the first after three still seconds, then rests of 0.6 s and 2.0 s (found a little longer, because a move is found a little late and its end a little early).
            Vector3 step=new Vector3(.2f,0,0);
            var track=Track(9,Reach(RightRest,(3.0,.5,step),(4.1,.5,step),(6.6,.5,step)));
            var file=Analyze(track,d=>{d.shortStaticSeconds=1;d.longStaticSeconds=1.5f;});
            Assert.AreEqual(3,file.transitions.Count);
            Assert.That(file.transitions[0].static_before_s,Is.GreaterThan(2.9));Assert.That(file.transitions[1].static_before_s,Is.InRange(.6,.95));Assert.That(file.transitions[2].static_before_s,Is.InRange(2.0,2.4));
            Assert.AreEqual(2,file.warnings.Count,string.Join(" | ",file.warnings));
            StringAssert.StartsWith("Transition 2: the body was still for only 0.",file.warnings[0]);StringAssert.EndsWith("(shorter than 1.00 s).",file.warnings[0]);
            StringAssert.StartsWith("Transition 3: the body was still for 2.",file.warnings[1]);StringAssert.EndsWith("(longer than 1.50 s).",file.warnings[1]);
            // The stillness before the first transition is never played (it lies before the first hold point), so it is not too long whatever its length.
            Assert.IsFalse(file.warnings.Any(w=>w.StartsWith("Transition 1")));
            // With the usual limits (0.6 s and 1.2 s) only the long rest is reported; with wide limits nothing is.
            var usual=Analyze(track);Assert.AreEqual(1,usual.warnings.Count);StringAssert.Contains("(longer than 1.20 s)",usual.warnings[0]);
            CollectionAssert.IsEmpty(Analyze(track,d=>{d.shortStaticSeconds=.5f;d.longStaticSeconds=5;}).warnings);
            // The limits are kept with the result, and the long one may not lie below the short one.
            Assert.AreEqual(1.5f,file.detection.longStaticSeconds);Assert.AreEqual(1f,file.detection.shortStaticSeconds);
            Assert.Throws<ArgumentException>(()=>new TransitionDetection{shortStaticSeconds=1,longStaticSeconds=.5f}.Validate());
            Assert.Throws<ArgumentException>(()=>new TransitionDetection{longStaticSeconds=float.NaN}.Validate());
            Assert.DoesNotThrow(()=>new TransitionDetection{shortStaticSeconds=1,longStaticSeconds=1}.Validate());
        }
        [Test] public void BothHandsMovingReportTheAngleAndTheRatioOfTheirDisplacements()
        {
            Vector3 leftRest=new Vector3(-.3f,1.2f,.5f);
            // The right hand 0.3 m to the right, the left hand 0.15 m up, at the same time: 90° apart, one twice as long as the other.
            var crossed=Analyze(Track(3,Reach(RightRest,(1.0,1.0,new Vector3(.3f,0,0))),Reach(leftRest,(1.0,1.0,new Vector3(0,.15f,0))))).transitions.Single();
            Assert.That(crossed.hand_direction_angle_deg,Is.EqualTo(90).Within(.5));Assert.That(crossed.hand_distance_ratio,Is.EqualTo(2).Within(.03));
            // The ratio is the longer over the shorter, whichever hand it is.
            var swapped=Analyze(Track(3,Reach(RightRest,(1.0,1.0,new Vector3(0,.15f,0))),Reach(leftRest,(1.0,1.0,new Vector3(.3f,0,0))))).transitions.Single();
            Assert.That(swapped.hand_distance_ratio,Is.EqualTo(2).Within(.03));
            // The same displacement for both hands: 0° and 1. Opposite displacements: 180° and 1.
            var same=Analyze(Track(3,Reach(RightRest,(1.0,1.0,new Vector3(0,.2f,.1f))),Reach(leftRest,(1.0,1.0,new Vector3(0,.2f,.1f))))).transitions.Single();
            Assert.That(same.hand_direction_angle_deg,Is.EqualTo(0).Within(.5));Assert.That(same.hand_distance_ratio,Is.EqualTo(1).Within(.01));
            var opposite=Analyze(Track(3,Reach(RightRest,(1.0,1.0,new Vector3(0,.2f,0))),Reach(leftRest,(1.0,1.0,new Vector3(0,-.2f,0))))).transitions.Single();
            Assert.That(opposite.hand_direction_angle_deg,Is.EqualTo(180).Within(.5));Assert.That(opposite.hand_distance_ratio,Is.EqualTo(1).Within(.01));
            // Only one hand moved: neither figure exists.
            var one=Analyze(Track(3,Reach(RightRest,(1.0,1.0,new Vector3(.3f,0,0))))).transitions.Single();
            Assert.AreEqual(-1,one.hand_direction_angle_deg);Assert.AreEqual(-1,one.hand_distance_ratio);
            // In the sample only transition 2 moves both hands; its figures are those of the two displacements it reports.
            var sample=AnalyzeSample(out _);
            for(int k=0;k<4;k++)Assert.AreEqual(k==1,sample.transitions[k].hand_direction_angle_deg>=0,"transition "+(k+1));
            var second=sample.transitions[1];Vector3 left=second.parts[LeftHand].displacement,right=second.parts[RightHand].displacement;
            Assert.That(second.hand_direction_angle_deg,Is.EqualTo(Vector3.Angle(left,right)).Within(1e-3));
            Assert.That(second.hand_distance_ratio,Is.EqualTo(Mathf.Max(left.magnitude,right.magnitude)/Mathf.Min(left.magnitude,right.magnitude)).Within(1e-4));
        }
        [Test] public void StaysOutsideTheViewAreFollowedAcrossHoldPoints()
        {
            var view=new TransitionView();
            var file=AnalyzeSample(out var recording);var track=MotionTrack.From(recording,new VertexDefinition());
            // The sample's right hand leaves in transition 3 and comes back in transition 4: one stay, although a hold point lies in between.
            // The feet are outside throughout; a stay with neither an exit nor an entry is not listed.
            var stay=file.excursions.Single();
            Assert.AreEqual("rhand",stay.part);Assert.AreEqual(3,stay.exit_transition);Assert.AreEqual(4,stay.entry_transition);
            Assert.AreEqual(file.transitions[2].parts[RightHand].outside[0].from_s,stay.exit_s,1e-9);Assert.AreEqual(file.transitions[3].parts[RightHand].outside[0].to_s,stay.entry_s,1e-9);
            Assert.AreEqual(stay.entry_s-stay.exit_s,stay.outside_s,1e-9);Assert.That(stay.exit_s,Is.LessThan(file.transitions[3].start_s));Assert.That(stay.entry_s,Is.GreaterThan(file.transitions[3].start_s));
            int exit=Array.IndexOf(track.times,stay.exit_s),entry=Array.IndexOf(track.times,stay.entry_s);
            Assert.That(exit,Is.GreaterThan(0));Assert.That(entry,Is.GreaterThan(exit));
            // The exit is the first frame outside, the entry the first frame inside again.
            bool Out(int i)=>TransitionAnalysis.Outside(track.vertices[i][Head],track.head[i],track.vertices[i][RightHand],view);
            Assert.IsFalse(Out(exit-1));Assert.IsTrue(Out(exit));Assert.IsTrue(Out(entry-1));Assert.IsFalse(Out(entry));
            Assert.Less(Vector3.Distance(track.vertices[exit][RightHand],stay.exit_position),1e-6f);Assert.Less(Vector3.Distance(track.vertices[entry][RightHand],stay.entry_position),1e-6f);
            Assert.That(stay.exit_entry_distance_m,Is.EqualTo(Vector3.Distance(track.vertices[exit][RightHand],track.vertices[entry][RightHand])).Within(1e-6));
            Assert.That(stay.exit_entry_distance_m,Is.GreaterThan(.05f),"The sample's hand comes back to another place than it left from.");
            // Out and back within one transition (two moves 0.1 s apart): the hand crosses the edge of the field, 0.5 m · tan 55° beside the head's axis, twice.
            float edge=.5f*Mathf.Tan(55*Mathf.Deg2Rad);
            var loop=Analyze(Track(4,Reach(RightRest,(1.0,.6,new Vector3(1.2f,0,0)),(1.7,.6,new Vector3(-1.2f,.3f,0)))));
            Assert.AreEqual(1,loop.transitions.Count);var x=loop.excursions.Single();
            Assert.AreEqual("rhand",x.part);Assert.AreEqual(1,x.exit_transition);Assert.AreEqual(1,x.entry_transition);Assert.That(x.outside_s,Is.InRange(.2,1.0));Assert.AreEqual(x.entry_s-x.exit_s,x.outside_s,1e-9);
            Assert.That(x.exit_position.x,Is.EqualTo(edge).Within(.08));Assert.That(x.entry_position.x,Is.EqualTo(edge).Within(.08));
            Assert.That(x.exit_position.y,Is.EqualTo(1.2f).Within(1e-4));Assert.That(x.entry_position.y,Is.GreaterThan(1.3f),"It comes back higher than it left.");
            Assert.That(x.exit_entry_distance_m,Is.EqualTo(Vector3.Distance(x.exit_position,x.entry_position)).Within(1e-6));Assert.That(x.exit_entry_distance_m,Is.InRange(.1,.3));
            // A hand that is outside at the first hold point: its entry is listed, without an exit and without a distance.
            var enters=Analyze(Track(3,Reach(new Vector3(1.5f,1.2f,.5f),(1.0,.8,new Vector3(-1.2f,0,0))))).excursions.Single();
            Assert.AreEqual(-1,enters.exit_s);Assert.That(enters.entry_s,Is.InRange(1.0,1.8));Assert.AreEqual(1,enters.entry_transition);Assert.AreEqual(-1,enters.outside_s);Assert.AreEqual(-1,enters.exit_entry_distance_m);
            // One that leaves and is still outside at the final hold point: its exit is listed alone.
            var leaves=Analyze(Track(3,Reach(RightRest,(1.0,.8,new Vector3(1.2f,0,0))))).excursions.Single();
            Assert.That(leaves.exit_s,Is.InRange(1.0,1.8));Assert.AreEqual(1,leaves.exit_transition);Assert.AreEqual(-1,leaves.entry_s);Assert.AreEqual(-1,leaves.exit_entry_distance_m);
            // Nothing leaves or enters: nothing is listed.
            CollectionAssert.IsEmpty(Analyze(Track(3,Reach(RightRest,(1.0,1.0,new Vector3(0,.2f,0))))).excursions);
        }
        [Test] public void FileSavedBeforeTheLaterFieldsStillLoads()
        {
            // A file written by version 1.3.0 has no second stillness limit, no figures for two moving hands and no list of stays outside the view.
            var file=AnalyzeSample(out _);Directory.CreateDirectory(directory);file.Save(directory);string path=TransitionFile.PathIn(directory);
            string json=File.ReadAllText(path);int from=json.IndexOf("\"excursions\"",StringComparison.Ordinal),to=json.IndexOf("\"ignored\"",StringComparison.Ordinal);
            Assert.That(from,Is.GreaterThan(0));Assert.That(to,Is.GreaterThan(from));
            json=json.Remove(from,to-from);
            // A field followed by another loses its own comma; the last field of an object loses the comma before it.
            foreach(string field in new[]{"longStaticSeconds","hand_direction_angle_deg","hand_distance_ratio"})
            {
                json=System.Text.RegularExpressions.Regex.Replace(json,"\\s*\""+field+"\": [-0-9.eE+]+,","");
                json=System.Text.RegularExpressions.Regex.Replace(json,",\\s*\""+field+"\": [-0-9.eE+]+","");
            }
            StringAssert.DoesNotContain("excursions",json);StringAssert.DoesNotContain("longStaticSeconds",json);StringAssert.DoesNotContain("hand_distance_ratio",json);
            File.WriteAllText(path,json);
            var old=TransitionFile.Load(directory);
            Assert.AreEqual(file.transitions.Count,old.transitions.Count);Assert.AreEqual(file.transitions[2].start_s,old.transitions[2].start_s,1e-12);Assert.AreEqual(file.final_hold_s,old.final_hold_s,1e-12);
            Assert.IsNotNull(old.excursions);CollectionAssert.IsEmpty(old.excursions);
            // The hold points, which are all the playback uses, give the same schedule.
            var settings=new TransitionSettings{first=1,last=4};
            double[] expected=TransitionSchedule.Build(file,settings,3,false).starts,loaded=TransitionSchedule.Build(old,settings,3,false).starts;
            for(int i=0;i<expected.Length;i++)Assert.AreEqual(expected[i],loaded[i],1e-9);
        }
        [Test] public void MotionTrackUsesTheSameTimesAndPositionsAsThePlayback()
        {
            var recording=TransitionDemo.Sample();var definition=new VertexDefinition{useWrists=true};
            var track=MotionTrack.From(recording,definition);var playback=new Playback(recording,definition);
            Assert.AreEqual(0,track.times[0],1e-9);Assert.AreEqual(playback.Duration,track.times[track.Count-1],1e-9);
            Assert.AreEqual(recording.frames.Count-TransitionDemo.BaselineFrames,track.Count);
            foreach(int i in new[]{0,1,137,500,track.Count-1})
            {
                var shown=playback.Sample(track.times[i],default);
                for(int j=0;j<5;j++)Assert.Less(Vector3.Distance(shown[j],track.vertices[i][j]),1e-6f);
            }
            // Between two frames the track interpolates as the playback does.
            double between=(track.times[300]+track.times[301])/2;
            Assert.Less(Vector3.Distance(playback.Sample(between,default)[RightHand],track.Position(RightHand,between)),1e-6f);
        }
        [Test] public void SavedFileReadsBackAndRefusesAnotherRecordingOrVertexDefinition()
        {
            var file=AnalyzeSample(out var recording);Directory.CreateDirectory(directory);
            Assert.Throws<InvalidDataException>(()=>TransitionFile.Load(directory),"A recording that was never checked has no file.");
            file.Save(directory);var back=TransitionFile.Load(directory);
            // Unity's JSON reader may return a double one unit in the last place away from the one written, so times are compared with a tolerance.
            Assert.AreEqual(file.transitions.Count,back.transitions.Count);Assert.AreEqual(file.final_hold_s,back.final_hold_s,1e-12);Assert.AreEqual(file.duration_s,back.duration_s,1e-12);
            for(int k=0;k<file.transitions.Count;k++)
            {
                var a=file.transitions[k];var b=back.transitions[k];
                Assert.AreEqual(a.index,b.index);Assert.AreEqual(a.start_s,b.start_s,1e-12);Assert.AreEqual(a.onset_s,b.onset_s,1e-12);Assert.AreEqual(a.end_s,b.end_s,1e-12);
                Assert.AreEqual(a.active_start_s,b.active_start_s,1e-12);Assert.AreEqual(a.active_end_s,b.active_end_s,1e-12);Assert.AreEqual(a.onset_spread_s,b.onset_spread_s,1e-12);Assert.AreEqual(a.moved_count,b.moved_count);
                Assert.AreEqual(a.hand_separation_end_deg,b.hand_separation_end_deg);Assert.AreEqual(a.head_yaw_change_deg,b.head_yaw_change_deg);
                Assert.AreEqual(a.hand_direction_angle_deg,b.hand_direction_angle_deg);Assert.AreEqual(a.hand_distance_ratio,b.hand_distance_ratio);
                for(int j=0;j<5;j++)
                {
                    var p=a.parts[j];var q=b.parts[j];
                    Assert.AreEqual(p.name,q.name);Assert.AreEqual(p.moved,q.moved);Assert.AreEqual(p.onset_s,q.onset_s,1e-12);Assert.AreEqual(p.end_s,q.end_s,1e-12);Assert.AreEqual(p.bursts,q.bursts);
                    Assert.AreEqual(p.distance_m,q.distance_m);Assert.AreEqual(p.displacement,q.displacement);Assert.AreEqual(p.outside_at_end,q.outside_at_end);Assert.AreEqual(p.outside.Count,q.outside.Count);
                    for(int s=0;s<p.outside.Count;s++){Assert.AreEqual(p.outside[s].from_s,q.outside[s].from_s,1e-12);Assert.AreEqual(p.outside[s].to_s,q.outside[s].to_s,1e-12);}
                }
            }
            Assert.AreEqual(1,back.excursions.Count);Assert.AreEqual(file.excursions[0].part,back.excursions[0].part);Assert.AreEqual(file.excursions[0].exit_s,back.excursions[0].exit_s,1e-12);
            Assert.AreEqual(file.excursions[0].exit_entry_distance_m,back.excursions[0].exit_entry_distance_m);Assert.AreEqual(file.excursions[0].entry_position,back.excursions[0].entry_position);
            Assert.AreEqual(JsonUtility.ToJson(file.detection),JsonUtility.ToJson(back.detection));Assert.AreEqual(JsonUtility.ToJson(file.view),JsonUtility.ToJson(back.view));Assert.AreEqual(file.created_utc,back.created_utc);
            Assert.AreEqual("fullbodyfollow-transitions",back.format);Assert.AreEqual(1,back.version);
            Assert.AreEqual(new[]{"transitions.json"},Directory.GetFiles(directory).Select(Path.GetFileName).ToArray(),"Saving adds one file and leaves no temporary file.");
            Assert.DoesNotThrow(()=>back.RequireMatches(recording,new VertexDefinition()));
            Assert.Throws<InvalidDataException>(()=>back.RequireMatches(recording,new VertexDefinition{useWrists=true}));
            Assert.Throws<InvalidDataException>(()=>back.RequireMatches(TransitionDemo.Sample("another"),new VertexDefinition()));
            var shorter=TransitionDemo.Sample();shorter.frames.RemoveAt(shorter.frames.Count-1);
            Assert.Throws<InvalidDataException>(()=>back.RequireMatches(shorter,new VertexDefinition()));
            // Saving again replaces the file.
            file.ignored=5;file.Save(directory);Assert.AreEqual(5,TransitionFile.Load(directory).ignored);
            File.WriteAllText(TransitionFile.PathIn(directory),"{\"format\":\"something-else\",\"version\":1}");
            Assert.Throws<InvalidDataException>(()=>TransitionFile.Load(directory));
        }
        [Test] public void SplitMix64GivesItsPublishedValues()
        {
            // First outputs for seeds 0 and 1234567, as fractions (output >> 11) / 2^53; computed independently of this code.
            CollectionAssert.AreEqual(new[]{16294208416658607535UL>>11,7960286522194355700UL>>11,487617019471545679UL>>11},SplitMix64.Values(0,3).Select(x=>(ulong)(x*9007199254740992.0)).ToArray());
            CollectionAssert.AreEqual(new[]{6457827717110365317UL>>11,3203168211198807973UL>>11,9817491932198370423UL>>11,4593380528125082431UL>>11},SplitMix64.Values(1234567,4).Select(x=>(ulong)(x*9007199254740992.0)).ToArray());
            Assert.AreEqual(.3898297483912715,SplitMix64.Values(7,1)[0],1e-15);
            Assert.Throws<ArgumentException>(()=>SplitMix64.Values(-1,1));
        }
        // A saved file with three transitions frozen at 2, 5 and 9 s and a final hold point at 12 s.
        private static TransitionFile ThreeTransitions()
        {
            var file=new TransitionFile{final_hold_s=12};
            foreach(double start in new[]{2.0,5.0,9.0})
            {
                var parts=RenderCsv.Vertices.Select(name=>new TransitionPart{name=name}).ToArray();
                parts[RightHand].moved=true;parts[RightHand].onset_s=start+.3;parts[RightHand].end_s=start+1.5;
                file.transitions.Add(new TransitionRecord{index=file.transitions.Count+1,start_s=start,active_start_s=start+.2,onset_s=start+.3,end_s=start+1.5,active_end_s=start+1.5,parts=parts});
            }
            return file;
        }
        [Test] public void HoldsRepeatWithTheSeedStayInTheirRangeAndFollowTheFirstAndFinalSettings()
        {
            var file=ThreeTransitions();var settings=new TransitionSettings{first=1,last=3,holdMinSeconds=2,holdMaxSeconds=4,firstHoldExtraSeconds=1.5f,finalHoldSeconds=3};
            var a=TransitionSchedule.Build(file,settings,7,false);var again=TransitionSchedule.Build(file,settings,7,false);var other=TransitionSchedule.Build(file,settings,8,false);
            CollectionAssert.AreEqual(a.holds,again.holds);CollectionAssert.AreNotEqual(a.holds,other.holds);
            double[] x=SplitMix64.Values(7,3);
            Assert.AreEqual(2+2*x[0]+1.5,a.holds[0],1e-12);Assert.AreEqual(2+2*x[1],a.holds[1],1e-12);Assert.AreEqual(2+2*x[2],a.holds[2],1e-12);Assert.AreEqual(3,a.holds[3],1e-12);
            for(long seed=0;seed<200;seed++)
            {
                var plan=TransitionSchedule.Build(file,settings,seed,true);
                Assert.That(plan.holds[0],Is.InRange(3.5,5.5));Assert.That(plan.holds[1],Is.InRange(2.0,4.0));Assert.That(plan.holds[2],Is.InRange(2.0,4.0));Assert.IsTrue(plan.seed_auto);
            }
            // Equal ends of the range give a fixed interval whatever the seed.
            settings.holdMinSeconds=settings.holdMaxSeconds=2.5f;settings.firstHoldExtraSeconds=0;
            CollectionAssert.AreEqual(new[]{2.5,2.5,2.5,3.0},TransitionSchedule.Build(file,settings,123,false).holds);
            Assert.That(TransitionSchedule.ClockSeed(),Is.InRange(0L,(long)int.MaxValue));
        }
        [Test] public void RecordingTimeStandsStillInHoldsAndAdvancesAtTheRateBetweenHoldPoints()
        {
            var file=ThreeTransitions();
            foreach(float rate in new[]{1f,2f,.5f})
            {
                var settings=new TransitionSettings{first=1,last=3,rate=rate,holdMinSeconds=1,holdMaxSeconds=2,firstHoldExtraSeconds=.5f,finalHoldSeconds=1.5f};
                var plan=TransitionSchedule.Build(file,settings,11,false);
                CollectionAssert.AreEqual(new[]{2.0,5.0,9.0,12.0},plan.points);Assert.AreEqual(3,plan.Count);Assert.AreEqual(0,plan.starts[0]);
                for(int i=0;i<3;i++)
                {
                    double hold=plan.starts[i],resume=hold+plan.holds[i],next=plan.starts[i+1];
                    Assert.AreEqual(resume+(plan.points[i+1]-plan.points[i])/rate,next,1e-9,"The stretch between two hold points takes its length divided by the rate.");
                    foreach(double u in new[]{hold,hold+plan.holds[i]/2,resume-1e-6})
                    {
                        var s=plan.At(u);Assert.AreEqual(plan.points[i],s.rec);Assert.AreEqual(TransitionSchedule.HoldPhase,s.phase);Assert.AreEqual(i,s.order);Assert.AreEqual(i+1,s.index);
                        Assert.AreEqual(resume-u,s.holdRemaining,1e-9);Assert.IsFalse(s.finished);
                    }
                    foreach(double fraction in new[]{0,.25,.5,.999})
                    {
                        double u=resume+(next-resume)*fraction;var s=plan.At(u);
                        Assert.AreEqual(plan.points[i]+(u-resume)*rate,s.rec,1e-9);Assert.AreEqual(TransitionSchedule.PlayPhase,s.phase);Assert.AreEqual(i+1,s.index);
                        Assert.AreEqual(u,plan.TrialTime(i,s.rec),1e-9,"TrialTime inverts the mapping while the transition is played.");
                    }
                    // No jump where the playback freezes again.
                    Assert.AreEqual(plan.points[i+1],plan.At(next-1e-9).rec,1e-6);Assert.AreEqual(plan.points[i+1],plan.At(next).rec);
                }
                var last=plan.At(plan.starts[3]+.1);
                Assert.AreEqual(12,last.rec);Assert.AreEqual(TransitionSchedule.FinalPhase,last.phase);Assert.AreEqual(3,last.index);Assert.AreEqual(2,last.order);Assert.IsFalse(last.finished);
                Assert.AreEqual(plan.starts[3]+1.5,plan.total_s,1e-9);Assert.IsFalse(plan.At(plan.total_s-1e-6).finished);Assert.IsTrue(plan.At(plan.total_s).finished);Assert.AreEqual(12,plan.At(plan.total_s+5).rec);
                Assert.AreEqual(2,plan.At(-1).rec,"Before the trial starts the first hold point is shown.");
            }
            // A range inside the file ends at the next transition's hold point; only the last transition ends at the final hold point.
            var middle=TransitionSchedule.Build(file,new TransitionSettings{first=2,last=2},3,false);
            CollectionAssert.AreEqual(new[]{5.0,9.0},middle.points);Assert.AreEqual(2,middle.At(0).index);Assert.AreEqual(2,middle.At(middle.total_s).index);
            CollectionAssert.AreEqual(new[]{5.0,9.0,12.0},TransitionSchedule.Build(file,new TransitionSettings{first=2,last=3},3,false).points);
        }
        [Test] public void SettingsAndRangesOutsideTheirLimitsAreRefused()
        {
            var file=ThreeTransitions();
            Assert.DoesNotThrow(()=>new TransitionSettings().Validate());
            foreach(Action<TransitionSettings> change in new Action<TransitionSettings>[]{s=>s.rate=.2f,s=>s.rate=4.5f,s=>s.rate=float.NaN,s=>s.holdMinSeconds=5,s=>s.holdMaxSeconds=61,s=>s.holdMinSeconds=-1,s=>s.firstHoldExtraSeconds=-.1f,s=>s.finalHoldSeconds=float.PositiveInfinity})
            {var settings=new TransitionSettings();change(settings);Assert.Throws<ArgumentException>(()=>settings.Validate());}
            Assert.DoesNotThrow(()=>new TransitionSettings{rate=.25f}.Validate());Assert.DoesNotThrow(()=>new TransitionSettings{rate=4}.Validate());
            foreach(var (first,last) in new[]{(0,1),(1,4),(3,2),(4,4)})
                Assert.Throws<ArgumentException>(()=>TransitionSchedule.Build(file,new TransitionSettings{first=first,last=last},1,false),first+"–"+last);
            Assert.Throws<InvalidOperationException>(()=>TransitionSchedule.Build(new TransitionFile(),new TransitionSettings(),1,false));
            // The application's settings as a whole refuse them too, so a trial cannot start with them.
            var config=new AppConfig{skeleton=Skeleton.Mock()};config.transition.rate=9;Assert.Throws<ArgumentException>(()=>config.ValidateSettings());
            config.transition=null;Assert.Throws<ArgumentException>(()=>config.ValidateSettings());
            foreach(Action<TransitionDetection> change in new Action<TransitionDetection>[]{d=>d.speedThreshold=0,d=>d.speedWindowSeconds=-1,d=>d.minDisplacement=float.NaN,d=>d.leadSeconds=-1})
            {var detection=new TransitionDetection();change(detection);Assert.Throws<ArgumentException>(()=>detection.Validate());}
            Assert.Throws<ArgumentException>(()=>new TransitionView{viewHalfVerticalDeg=90}.Validate());
        }

        private sealed class TestSource:QueuedSource
        {
            public override void Start(){connected=true;}public override void Tick(double now){}
            public void Emit(RawFrame f){Enqueue(f);}
            public override void Dispose(){connected=false;}
        }
        private static AppConfig Config()=>new AppConfig{skeleton=Skeleton.Mock(),input=InputKind.Synthetic,participantId="P01",countdownSeconds=0};
        // An aligned engine with one received frame, ready to follow.
        private static SessionEngine Ready(AppConfig config,SessionClock clock,string root,out TestSource source)
        {
            var engine=new SessionEngine(config,clock,root,.3f);source=new TestSource();engine.Connect(source);
            source.Emit(RawFrame.Identity(Vector3.up,100));engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);engine.SetManualAlignment(default);return engine;
        }
        // Feeds the three still seconds; the trial then starts at the returned session time (the countdown is zero).
        private static double StartTrial(SessionEngine engine,SessionClock clock,TestSource source)
        {
            double begin=clock.Now;
            for(int i=0;i<200;i++){var f=RawFrame.Identity(Vector3.up,200+i*17);f.recvTime=begin+i/60.0;source.Emit(f);}
            double start=begin+4;engine.Tick(start,Vector3.up,Quaternion.identity,true);
            Assert.AreEqual(SessionPhase.Following,engine.Phase);return start;
        }
        private static string SampleWithSavedTransitions(string root,out TransitionFile file)
        {
            string recording=TransitionDemo.Write(root);var loaded=Recording.Load(recording);
            file=TransitionAnalysis.Analyze(loaded,new VertexDefinition(),new TransitionDetection(),new TransitionView());file.Save(recording);return recording;
        }
        private static List<Dictionary<string,string>> ReadCsv(string path)
        {
            var lines=File.ReadAllLines(path);var header=lines[0].Split(',');var rows=new List<Dictionary<string,string>>();
            foreach(var line in lines.Skip(1)){var v=line.Split(',');var row=new Dictionary<string,string>();for(int i=0;i<header.Length;i++)row[header[i]]=v[i];rows.Add(row);}
            return rows;
        }
        private static double Number(Dictionary<string,string> row,string column)=>Csv.Double(row[column]);
        // events.csv rows of one type: the time and the unquoted JSON payload.
        private static List<(double time,string json)> Events(string folder,string type)
        {
            var found=new List<(double,string)>();
            foreach(var line in File.ReadAllLines(Path.Combine(folder,"events.csv")).Skip(1))
            {
                int first=line.IndexOf(',');string rest=line.Substring(first+1);string quoted="\""+type+"\",";
                if(!rest.StartsWith(quoted))continue;
                string json=rest.Substring(quoted.Length);found.Add((Csv.Double(line.Substring(0,first)),json.Substring(1,json.Length-2).Replace("\"\"","\"")));
            }
            return found;
        }
        [Serializable] private sealed class HoldPayload {public int order,transition_index;public double hold_s,rec_time_s;public bool final;public double logged_at_s;}
        [Serializable] private sealed class ResumePayload {public int order,transition_index;public double rec_time_s,rate,logged_at_s;}
        [Serializable] private sealed class SchedulePayload {public double trial_start_s;public TransitionSchedule schedule;}

        [Test] public void TrialInTransitionModeFreezesThePartnerInHoldsAndWritesItsLogs()
        {
            string recording=SampleWithSavedTransitions(directory,out var file);var config=Config();
            config.transition=new TransitionSettings{enabled=true,first=1,last=2,rate=2,holdMinSeconds=.5f,holdMaxSeconds=1,firstHoldExtraSeconds=.25f,finalHoldSeconds=.5f,seed=7};
            var expected=TransitionSchedule.Build(file,config.transition,7,false);var clock=new SessionClock();string folder;double start;
            var shown=new List<(double u,TransitionSample state,Vector3[] other)>();
            using(var engine=Ready(config,clock,directory,out var source))
            {
                engine.BeginTransitionFollowing(recording);folder=engine.LastSavedDirectory;
                Assert.AreEqual(expected.total_s,engine.Transitions.total_s,1e-12);
                start=StartTrial(engine,clock,source);engine.LogRender(start+.001,Vector3.up,Quaternion.identity,true);
                for(int k=1;engine.Phase==SessionPhase.Following && k<2000;k++)
                {
                    double now=start+k/90.0;engine.Tick(now,Vector3.up,Quaternion.identity,true);
                    shown.Add((now-start,engine.TransitionState,(Vector3[])engine.Other.Clone()));
                    engine.LogRender(now+.001,Vector3.up,Quaternion.identity,true);
                }
                Assert.AreEqual(SessionPhase.Setup,engine.Phase,"The trial ends by itself after the final hold.");Assert.IsNull(engine.Transitions);
            }
            // What was shown: the same pose throughout a hold, the recording's own pose at the mapped time, no jump at a hold point.
            var playback=new Playback(Recording.Load(recording),config.vertices);
            for(int k=0;k<shown.Count;k++)
            {
                var (u,state,other)=shown[k];var planned=expected.At(u);
                Assert.AreEqual(planned.rec,state.rec,1e-12);Assert.AreEqual(planned.phase,state.phase);Assert.AreEqual(planned.index,state.index);
                var pose=playback.Sample(state.rec,default);
                // The leader stood where the follower stands (both at the origin), so the placement is the identity.
                for(int j=0;j<5;j++)Assert.Less(Vector3.Distance(pose[j],other[j]),1e-5f,"frame "+k+" vertex "+j);
                if(k>0 && state.phase!=TransitionSchedule.PlayPhase && shown[k-1].state.phase==state.phase && shown[k-1].state.order==state.order)
                    CollectionAssert.AreEqual(shown[k-1].other,other,"The partner must not move during a hold (frame "+k+").");
                if(k>0)Assert.Less(Vector3.Distance(shown[k-1].other[RightHand],other[RightHand]),.05f,"No jump between consecutive frames.");
            }
            Assert.IsTrue(shown.Any(s=>s.state.phase==TransitionSchedule.HoldPhase && s.state.order==1));Assert.IsTrue(shown.Any(s=>s.state.phase==TransitionSchedule.FinalPhase));
            // The right hand really moved while playing: transition 1 of the sample lifts it by more than 0.3 m.
            Assert.Greater(Vector3.Distance(shown.First().other[RightHand],shown.Last(s=>s.state.order==0).other[RightHand]),.3f);

            var meta=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(folder,"meta.json")));
            Assert.AreEqual("transitions",meta.playback_mode);Assert.AreEqual(1,meta.transition_first);Assert.AreEqual(2,meta.transition_last);Assert.AreEqual(7,meta.transition_seed);Assert.IsFalse(meta.transition_seed_auto);
            Assert.AreEqual(2,meta.playback_rate);Assert.AreEqual("1.4.0",meta.app_version);Assert.IsTrue(meta.completed);Assert.IsTrue(meta.trial_valid);
            Assert.AreEqual(file.transitions[0].start_s,meta.clip_start_s,1e-12);Assert.AreEqual(file.transitions[2].start_s,meta.clip_end_s,1e-12);Assert.AreEqual(start,meta.playback_start_session_s,1e-12);
            Assert.IsTrue(meta.settings.transition.enabled);Assert.AreEqual(7,meta.settings.transition.seed);
            Assert.AreEqual(File.ReadAllText(TransitionFile.PathIn(recording)),File.ReadAllText(Path.Combine(folder,TransitionFile.CopyName)),"The trial keeps the file it was played from.");

            // transitions.csv: every time follows from the plan (spec §6.2).
            var rows=ReadCsv(Path.Combine(folder,"transitions.csv"));Assert.AreEqual(2,rows.Count);
            for(int i=0;i<2;i++)
            {
                var row=rows[i];var t=file.transitions[i];double resume=start+expected.starts[i]+expected.holds[i];
                Assert.AreEqual(i.ToString(),row["order"]);Assert.AreEqual((i+1).ToString(),row["transition_index"]);Assert.AreEqual("1",row["completed"]);Assert.AreEqual(2,Number(row,"rate"));
                Assert.AreEqual(expected.holds[i],Number(row,"hold_s"),1e-12);Assert.AreEqual(start+expected.starts[i],Number(row,"hold_start_s"),1e-9);Assert.AreEqual(resume,Number(row,"resume_s"),1e-9);
                Assert.AreEqual(resume+(t.onset_s-t.start_s)/2,Number(row,"leader_onset_s"),1e-9);Assert.AreEqual(resume+(t.end_s-t.start_s)/2,Number(row,"leader_end_s"),1e-9);
                Assert.AreEqual(start+expected.starts[i+1],Number(row,"next_hold_start_s"),1e-9);
                Assert.AreEqual(t.start_s,Number(row,"rec_start_s"),1e-12);Assert.AreEqual(t.onset_s,Number(row,"rec_onset_s"),1e-12);Assert.AreEqual(t.end_s,Number(row,"rec_end_s"),1e-12);
                Assert.AreEqual(file.transitions[i+1].start_s,Number(row,"rec_next_hold_s"),1e-12);
                Assert.AreEqual("1",row["rhand_moved"]);Assert.AreEqual(t.parts[RightHand].onset_s,Number(row,"rhand_rec_onset_s"),1e-12);
                Assert.AreEqual(resume+(t.parts[RightHand].onset_s-t.start_s)/2,Number(row,"rhand_onset_s"),1e-9);Assert.AreEqual(resume+(t.parts[RightHand].end_s-t.start_s)/2,Number(row,"rhand_end_s"),1e-9);
                Assert.AreEqual("0",row["head_moved"]);Assert.AreEqual("NaN",row["head_rec_onset_s"]);Assert.AreEqual("NaN",row["head_onset_s"]);Assert.AreEqual("NaN",row["lfoot_end_s"]);
                Assert.AreEqual(i==1?"1":"0",row["lhand_moved"]);
            }
            Assert.AreEqual(resumeOf(1)+(file.transitions[1].parts[LeftHand].onset_s-file.transitions[1].start_s)/2,Number(rows[1],"lhand_onset_s"),1e-9);
            double resumeOf(int i)=>start+expected.starts[i]+expected.holds[i];

            // events.csv: the plan once, then each hold and resume at its own time.
            var schedule=Events(folder,"transition_schedule");Assert.AreEqual(1,schedule.Count);Assert.AreEqual(start,schedule[0].time,1e-9);
            var logged=JsonUtility.FromJson<SchedulePayload>(schedule[0].json);
            Assert.AreEqual(start,logged.trial_start_s,1e-9);Assert.AreEqual(7,logged.schedule.seed);Assert.IsFalse(logged.schedule.seed_auto);Assert.AreEqual(2,logged.schedule.rate);
            Assert.That(logged.schedule.points,Is.EqualTo(expected.points).Within(1e-12));Assert.That(logged.schedule.holds,Is.EqualTo(expected.holds).Within(1e-12));Assert.That(logged.schedule.starts,Is.EqualTo(expected.starts).Within(1e-12));
            Assert.AreEqual(expected.total_s,logged.schedule.total_s,1e-12);
            var holds=Events(folder,"transition_hold_start");var resumes=Events(folder,"transition_resume");Assert.AreEqual(3,holds.Count);Assert.AreEqual(2,resumes.Count);
            for(int i=0;i<3;i++)
            {
                var payload=JsonUtility.FromJson<HoldPayload>(holds[i].json);
                Assert.AreEqual(start+expected.starts[i],holds[i].time,1e-9);Assert.AreEqual(expected.holds[i],payload.hold_s,1e-12);Assert.AreEqual(expected.points[i],payload.rec_time_s,1e-12);
                Assert.AreEqual(i==2,payload.final);Assert.AreEqual(Math.Min(i,1),payload.order);Assert.AreEqual(Math.Min(i+1,2),payload.transition_index);
                Assert.That(payload.logged_at_s,Is.InRange(holds[i].time,holds[i].time+1/90.0+1e-9),"Written at the first update after the boundary.");
            }
            for(int i=0;i<2;i++)
            {
                var payload=JsonUtility.FromJson<ResumePayload>(resumes[i].json);
                Assert.AreEqual(resumeOf(i),resumes[i].time,1e-9);Assert.AreEqual(i,payload.order);Assert.AreEqual(i+1,payload.transition_index);Assert.AreEqual(expected.points[i],payload.rec_time_s,1e-12);Assert.AreEqual(2,payload.rate);
            }

            // render_frames.csv: the three columns at the end, consistent with the plan and with the older playback column.
            var header=File.ReadLines(Path.Combine(folder,"render_frames.csv")).First().Split(',');
            CollectionAssert.AreEqual(new[]{"playback_rec_time_s","transition_index","transition_phase"},header.Skip(header.Length-3).ToArray());
            var render=ReadCsv(Path.Combine(folder,"render_frames.csv"));var following=render.Where(r=>r["other_shown"]=="1").ToList();
            Assert.AreEqual(shown.Count+1,following.Count);
            CollectionAssert.AreEquivalent(new[]{"0","1","2"},following.Select(r=>r["transition_phase"]).Distinct().ToArray());CollectionAssert.AreEquivalent(new[]{"1","2"},following.Select(r=>r["transition_index"]).Distinct().ToArray());
            foreach(var row in following)
            {
                // Each row carries the state of the update just before it (0.001 s earlier here).
                var planned=expected.At(Number(row,"time_s")-.001-start);
                Assert.AreEqual(planned.rec,Number(row,"playback_rec_time_s"),1e-9);Assert.AreEqual(planned.phase.ToString(),row["transition_phase"]);Assert.AreEqual(planned.index.ToString(),row["transition_index"]);
                Assert.AreEqual(planned.rec-expected.points[0],Number(row,"playback_time_s"),1e-9);
            }
            foreach(var group in following.Where(r=>r["transition_phase"]!="1").GroupBy(r=>r["transition_phase"]+"/"+r["transition_index"]))
                Assert.AreEqual(1,group.Select(r=>r["other_rhand_x"]+" "+r["other_rhand_y"]+" "+r["other_rhand_z"]).Distinct().Count(),"The logged partner is frozen in hold "+group.Key);
        }
        [Test] public void TrialStoppedEarlyMarksUnfinishedTransitionsAndOneStoppedBeforePlaybackWritesNoRows()
        {
            string recording=SampleWithSavedTransitions(directory,out var file);var config=Config();
            config.transition=new TransitionSettings{enabled=true,first=1,last=3,holdMinSeconds=.5f,holdMaxSeconds=.5f,firstHoldExtraSeconds=0,finalHoldSeconds=.5f,seed=1};
            var clock=new SessionClock();
            using(var engine=Ready(config,clock,directory,out var source))
            {
                engine.BeginTransitionFollowing(recording);var plan=engine.Transitions;double start=StartTrial(engine,clock,source);
                // Into the middle of the second transition, then the operator stops.
                double reached=(plan.starts[1]+plan.holds[1]+plan.starts[2])/2;
                for(double u=0;u<=reached;u+=1/60.0)engine.Tick(start+u,Vector3.up,Quaternion.identity,true);
                string folder=engine.LastSavedDirectory;engine.Stop();
                var rows=ReadCsv(Path.Combine(folder,"transitions.csv"));
                CollectionAssert.AreEqual(new[]{"1","0","0"},rows.Select(r=>r["completed"]).ToArray());
                // Unfinished rows still carry the planned times.
                Assert.AreEqual(start+plan.starts[3],Number(rows[2],"next_hold_start_s"),1e-9);
                Assert.AreEqual(2,Events(folder,"transition_hold_start").Count);Assert.AreEqual(2,Events(folder,"transition_resume").Count);
                Assert.IsTrue(JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(folder,"meta.json"))).completed);

                engine.BeginTransitionFollowing(recording);folder=engine.LastSavedDirectory;engine.Stop();
                Assert.IsFalse(File.Exists(Path.Combine(folder,"transitions.csv")),"Nothing was played, so there are no rows to write.");
                Assert.IsTrue(File.Exists(Path.Combine(folder,TransitionFile.CopyName)));CollectionAssert.IsEmpty(Events(folder,"transition_schedule"));
                CollectionAssert.Contains(JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(folder,"meta.json"))).invalid_reason,"stopped_before_motion");
            }
        }
        [Test] public void AutomaticSeedIsDrawnPerTrialAndLogged()
        {
            string recording=SampleWithSavedTransitions(directory,out _);var config=Config();
            config.transition=new TransitionSettings{enabled=true,first=1,last=4,seed=-1};var clock=new SessionClock();
            using(var engine=Ready(config,clock,directory,out _))
            {
                engine.BeginTransitionFollowing(recording);var plan=engine.Transitions;string folder=engine.LastSavedDirectory;engine.Stop();
                Assert.IsTrue(plan.seed_auto);Assert.That(plan.seed,Is.InRange(0L,(long)int.MaxValue));
                var meta=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(folder,"meta.json")));
                Assert.AreEqual(plan.seed,meta.transition_seed);Assert.IsTrue(meta.transition_seed_auto);Assert.AreEqual(-1,meta.settings.transition.seed);
                // The last transition of the file ends at the final hold point.
                Assert.AreEqual(TransitionFile.Load(recording).final_hold_s,meta.clip_end_s,1e-12);
            }
        }
        [Test] public void ContinuousPlaybackLogsTheRecordingTimeAndNoTransition()
        {
            string recording=SampleWithSavedTransitions(directory,out _);var config=Config();var clock=new SessionClock();
            using(var engine=Ready(config,clock,directory,out var source))
            {
                engine.BeginFollowing(recording,1.5,2.5);string folder=engine.LastSavedDirectory;Assert.IsNull(engine.Transitions);
                engine.LogRender(clock.Now,Vector3.up,Quaternion.identity,true);
                double start=StartTrial(engine,clock,source);
                for(int k=0;engine.Phase==SessionPhase.Following && k<500;k++){double now=start+k/90.0;engine.Tick(now,Vector3.up,Quaternion.identity,true);engine.LogRender(now+.001,Vector3.up,Quaternion.identity,true);}
                Assert.AreEqual(SessionPhase.Setup,engine.Phase);
                var render=ReadCsv(Path.Combine(folder,"render_frames.csv"));
                Assert.AreEqual("NaN",render[0]["playback_rec_time_s"],"No partner is shown before the trial starts.");Assert.AreEqual("-1",render[0]["transition_index"]);Assert.AreEqual("-1",render[0]["transition_phase"]);
                var following=render.Where(r=>r["other_shown"]=="1").ToList();Assert.Greater(following.Count,80);
                foreach(var row in following)
                {
                    Assert.AreEqual(1.5+Number(row,"playback_time_s"),Number(row,"playback_rec_time_s"),1e-9);Assert.AreEqual("-1",row["transition_index"]);Assert.AreEqual("-1",row["transition_phase"]);
                }
                Assert.AreEqual(2.5,Number(following.Last(),"playback_rec_time_s"),1e-9);
                var meta=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(folder,"meta.json")));
                Assert.AreEqual("continuous",meta.playback_mode);Assert.AreEqual(1,meta.playback_rate);
                Assert.IsFalse(File.Exists(Path.Combine(folder,"transitions.csv")));Assert.IsFalse(File.Exists(Path.Combine(folder,TransitionFile.CopyName)));CollectionAssert.IsEmpty(Events(folder,"transition_schedule"));
            }
        }
        [Test] public void TransitionModeNeedsTheSavedFileOfThisRecordingAndVertexDefinition()
        {
            string recording=TransitionDemo.Write(directory);var config=Config();var clock=new SessionClock();
            using(var engine=Ready(config,clock,directory,out _))
            {
                var missing=Assert.Throws<InvalidDataException>(()=>engine.BeginTransitionFollowing(recording));StringAssert.Contains("Check Recording",missing.Message);
                Assert.IsFalse(engine.Active,"A refused start must not leave a session open.");Assert.IsFalse(Directory.Exists(Path.Combine(directory,"trials")));
                var loaded=Recording.Load(recording);
                TransitionAnalysis.Analyze(loaded,new VertexDefinition{useWrists=true},new TransitionDetection(),new TransitionView()).Save(recording);
                Assert.Throws<InvalidDataException>(()=>engine.BeginTransitionFollowing(recording),"Saved with wrists, displayed with hands.");Assert.IsFalse(engine.Active);
                var file=TransitionAnalysis.Analyze(loaded,new VertexDefinition(),new TransitionDetection(),new TransitionView());file.Save(recording);
                config.transition.first=2;config.transition.last=9;
                Assert.Throws<ArgumentException>(()=>engine.BeginTransitionFollowing(recording));Assert.IsFalse(engine.Active);
                config.transition.last=3;Assert.DoesNotThrow(()=>engine.BeginTransitionFollowing(recording));Assert.IsTrue(engine.Active);
                // Continuous playback of the same recording does not need the file and ignores it.
                engine.Stop();File.Delete(TransitionFile.PathIn(recording));Assert.DoesNotThrow(()=>engine.BeginFollowing(recording,0,1));
            }
        }
    }
}
