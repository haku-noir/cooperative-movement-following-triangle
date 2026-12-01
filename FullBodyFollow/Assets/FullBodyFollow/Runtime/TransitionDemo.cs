using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace FullBodyFollow
{
    /// <summary>
    /// A synthetic recording with known posture transitions (docs/posture_transition_spec.md §9.2), for checking the detection and the
    /// playback without hardware. The body stands still and only the arms move, each move following a minimum-jerk course between two
    /// arm directions, so every start time, duration and moved part below is the ground truth the tests compare against.
    /// </summary>
    public static class TransitionDemo
    {
        public const int FramesPerSecond=60,BaselineFrames=180;
        public const double MotionSeconds=12;
        // Arm direction as two angles in degrees: yaw swings the arm from sideways (0) to forward (90), negative is behind the body;
        // roll lowers it (positive) or raises it (negative) from horizontal. Both arms start here.
        public const float StartYaw=60,StartRoll=10;
        public sealed class ArmMove { public int transition; public bool right; public double start,duration; public float yaw,roll; }
        // The body rests 0.8 s between two moves, so that the stillness the check finds (about one second) lies inside the limits it warns about.
        public static readonly ArmMove[] Moves=
        {
            // 1: the right hand rises in front of the body.
            new ArmMove{transition=1,right=true,start=2.0,duration=1.5,yaw=60,roll=-30},
            // 2: both hands move in different directions; the left hand starts 0.1 s later.
            new ArmMove{transition=2,right=true,start=4.3,duration=1.2,yaw=75,roll=0},
            new ArmMove{transition=2,right=false,start=4.4,duration=1.2,yaw=80,roll=-20},
            // 3: the right hand goes round to behind the body.
            new ArmMove{transition=3,right=true,start=6.4,duration=1.5,yaw=-40,roll=20},
            // 4: the right hand comes back to another place in front.
            new ArmMove{transition=4,right=true,start=8.7,duration=1.5,yaw=65,roll=-15},
        };
        public const int TransitionCount=4;
        private static float MinimumJerk(float s)=>s<=0?0:s>=1?1:s*s*s*(10+s*(-15+6*s));
        /// <summary>Arm angles at a recording time (seconds from the motion start; the starting posture before that).</summary>
        public static void Arm(bool right,double time,out float yaw,out float roll)
        {
            yaw=StartYaw;roll=StartRoll;
            foreach(var move in Moves)
            {
                if(move.right!=right || time<=move.start)continue;
                float s=MinimumJerk((float)((time-move.start)/move.duration));
                yaw=Mathf.Lerp(yaw,move.yaw,s);roll=Mathf.Lerp(roll,move.roll,s);
            }
        }
        public static RawFrame Pose(double time,Skeleton skeleton)
        {
            var m=skeleton.measurements;var f=RawFrame.Identity(Vector3.up*(m.hipDrop+m.thigh+m.shank+m.ankleHeight));
            Arm(false,time,out float leftYaw,out float leftRoll);Arm(true,time,out float rightYaw,out float rightRoll);
            Set(f,16,Quaternion.Euler(0,leftYaw,leftRoll));Set(f,17,Quaternion.Euler(0,-rightYaw,-rightRoll));
            return f;
        }
        private static void Set(RawFrame f,int joint,Quaternion q){int i=joint*4;f.q[i]=q.x;f.q[i+1]=q.y;f.q[i+2]=q.z;f.q[i+3]=q.w;}
        /// <summary>All frames: three seconds standing in the starting posture (the baseline), then the motion. Poses are generated at the millisecond timestamps that are stored.</summary>
        public static List<RawFrame> Frames(Skeleton skeleton,out long motionStartTpMs)
        {
            const long origin=1700000000000L;int count=BaselineFrames+(int)Math.Round(MotionSeconds*FramesPerSecond)+1;
            motionStartTpMs=origin+(long)Math.Round(BaselineFrames*1000.0/FramesPerSecond);var frames=new List<RawFrame>(count);
            for(int i=0;i<count;i++)
            {
                long tp=origin+(long)Math.Round(i*1000.0/FramesPerSecond);
                var f=Pose((tp-motionStartTpMs)/1000.0,skeleton);f.index=i;f.tpMs=tp;f.recvTime=i/(double)FramesPerSecond;frames.Add(f);
            }
            return frames;
        }
        /// <summary>The sample as an in-memory recording, with the metadata a recorded session would have.</summary>
        public static Recording Sample(string id="TRANSITION-SAMPLE")
        {
            var config=new AppConfig{input=InputKind.Synthetic,skeleton=Skeleton.Mock(),performerId="SAMPLE"};
            var frames=Frames(config.skeleton,out long motionStart);var baseline=new BaselineAccumulator();
            foreach(var f in frames)
                if(f.tpMs<=motionStart)baseline.Add(f.recvTime,PoseMath.Forward(f,config.skeleton,config.convention),Vector3.zero,Quaternion.identity,config.eyeOffset,default,false);
            var meta=new SessionMetadata{kind="recording",recording_id=id,participant_id="",performer_id=config.performerId,started_utc=DateTime.UtcNow.ToString("O"),unity_version=Application.unityVersion,
                input_source=config.input.ToString(),performer_wears_hmd=false,settings=config,room_alignment_method="manual_horizontal",registration_axes="",
                start_baseline=baseline.Finish(2.9),recording_motion_start_tp_ms=motionStart,playback_start_session_s=BaselineFrames/(double)FramesPerSecond};
            return new Recording{meta=meta,frames=frames};
        }
        /// <summary>Writes the sample into recordings/ under the output folder and returns its folder.</summary>
        public static string Write(string outputRoot)
        {
            string id="TRANSITION-SAMPLE_"+DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff");var recording=Sample(id);
            string directory=Path.Combine(outputRoot,"recordings",id);var config=recording.meta.settings;
            using(var writer=new SessionWriter(directory,recording.meta))
            {
                writer.Event(0,"session_open","{}");
                foreach(var f in recording.frames)writer.Frame(f,PoseMath.Vertices(PoseMath.Forward(f,config.skeleton,config.convention),config.vertices,default));
                writer.Event(recording.meta.playback_start_session_s,"recording_start","{}");
                writer.Finish(recording.frames[recording.frames.Count-1].recvTime);
            }
            return directory;
        }
    }
}
