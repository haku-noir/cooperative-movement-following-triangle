using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using UnityEngine;
using RebocapWsSdk;

namespace FullBodyFollow
{
    public sealed class SessionClock
    {
        private readonly Stopwatch watch=Stopwatch.StartNew();
        public double Now=>watch.Elapsed.TotalSeconds;
    }
    public sealed class SourceNotice { public double time; public string reason; }
    public interface IPoseSource : IDisposable
    {
        bool Connected {get;}
        void Start();
        void Tick(double now);
        void Drain(List<RawFrame> frames,List<SourceNotice> notices);
    }
    public abstract class QueuedSource : IPoseSource
    {
        protected readonly object gate=new object();
        private readonly Queue<RawFrame> queue=new Queue<RawFrame>();
        private readonly Queue<SourceNotice> notices=new Queue<SourceNotice>();
        private long sequence;
        protected volatile bool connected;
        public bool Connected=>connected;
        protected void Enqueue(RawFrame frame){lock(gate){frame.index=sequence++;queue.Enqueue(frame);}}
        protected void Notice(double time,string reason){lock(gate)notices.Enqueue(new SourceNotice{time=time,reason=reason});}
        public void Drain(List<RawFrame> frames,List<SourceNotice> events)
        {
            lock(gate){while(queue.Count>0)frames.Add(queue.Dequeue());while(notices.Count>0)events.Add(notices.Dequeue());}
        }
        public abstract void Start();
        public abstract void Tick(double now);
        public abstract void Dispose();
    }
    public sealed class SyntheticSource : QueuedSource
    {
        private readonly SessionClock clock;
        private readonly Skeleton skeleton;
        private readonly MotionKind motion;
        private double next,start;
        private long frame;
        public bool Static;
        // Contact calibration check: while this is zero or more, the synthetic body moves into that contact step's pose and holds it
        // (ContactDemo). The application sets it from the open step; -1 gives the ordinary motion.
        public int ContactStep=-1;
        public const double ContactTransitionSeconds=1.2;
        private const int NoBlend=int.MinValue,Leaving=int.MinValue+1;
        private Skeleton contactBody;
        private RawFrame blendFrom,blendTo,last;
        private int blendStep=NoBlend;
        private double blendStart;
        public SyntheticSource(SessionClock clock,Skeleton skeleton,MotionKind motion){this.clock=clock;this.skeleton=skeleton;this.motion=motion;}
        public override void Start(){start=next=clock.Now;frame=0;connected=true;}
        public override void Tick(double now)
        {
            while(connected && next<=now)
            {
                var f=Next(frame/60.0);last=f;
                f.tpMs=1700000000000L+(long)Math.Round(frame*1000.0/60);f.recvTime=next;f.callbackThreadId=Thread.CurrentThread.ManagedThreadId;Enqueue(f);
                frame++;next=start+frame/60.0;
            }
        }
        private RawFrame Next(double time)
        {
            if(ContactStep<0)
            {
                var plain=Generate(time,skeleton,Static?MotionKind.TPose:motion);
                if(blendStep==NoBlend)return plain;
                // Leaving the contact poses: return to the ordinary motion without a jump of the pelvis.
                if(blendStep!=Leaving){blendStep=Leaving;blendFrom=last;blendStart=time;}
                float back=(float)((time-blendStart)/ContactTransitionSeconds);
                if(back>=1){blendStep=NoBlend;return plain;}
                return ContactDemo.Blend(blendFrom,plain,Mathf.SmoothStep(0,1,back));
            }
            if(ContactStep!=blendStep)
            {
                if(contactBody==null)contactBody=ContactDemo.Body(skeleton);
                blendFrom=last??Generate(time,skeleton,MotionKind.TPose);blendTo=ContactDemo.Pose(ContactStep,contactBody);blendStep=ContactStep;blendStart=time;
            }
            return ContactDemo.Blend(blendFrom,blendTo,Mathf.SmoothStep(0,1,(float)((time-blendStart)/ContactTransitionSeconds)));
        }
        public static RawFrame Generate(double time,Skeleton skeleton,MotionKind motion)
        {
            var m=skeleton.measurements;
            var f=RawFrame.Identity(Vector3.up*(m.hipDrop+m.thigh+m.shank+m.ankleHeight));
            float wave=Mathf.Sin((float)time*2*Mathf.PI*.35f);
            if(motion==MotionKind.Sine){Set(f,16,Quaternion.Euler(0,55,45+15*wave));Set(f,17,Quaternion.Euler(0,-55,-45+15*wave));Set(f,4,Quaternion.Euler(10*(1+wave),0,0));Set(f,5,Quaternion.Euler(10*(1-wave),0,0));}
            if(motion==MotionKind.Stepping){Set(f,1,Quaternion.Euler(-25*Mathf.Max(0,wave),0,0));Set(f,2,Quaternion.Euler(-25*Mathf.Max(0,-wave),0,0));Set(f,4,Quaternion.Euler(45*Mathf.Max(0,wave),0,0));Set(f,5,Quaternion.Euler(45*Mathf.Max(0,-wave),0,0));}
            return f;
        }
        private static void Set(RawFrame f,int joint,Quaternion q){int i=joint*4;f.q[i]=q.x;f.q[i+1]=q.y;f.q[i+2]=q.z;f.q[i+3]=q.w;}
        public override void Dispose(){connected=false;}
    }
    public sealed class FileSource : QueuedSource
    {
        private readonly List<RawFrame> frames;private readonly SessionClock clock;private double start;private int cursor;
        public bool Completed {get;private set;}
        public FileSource(SessionClock clock,List<RawFrame> frames)
        {
            if(frames.Count==0)throw new ArgumentException("Empty frame file.");
            for(int i=1;i<frames.Count;i++)if(frames[i].tpMs<=frames[i-1].tpMs)throw new ArgumentException("File input requires increasing timestamps.");
            this.clock=clock;this.frames=frames;
        }
        public override void Start(){start=clock.Now;cursor=0;connected=true;Completed=false;}
        public override void Tick(double now)
        {
            while(connected && cursor<frames.Count && (frames[cursor].tpMs-frames[0].tpMs)/1000.0<=now-start)
            {var f=frames[cursor++].Copy();f.recvTime=now;Enqueue(f);}
            if(cursor==frames.Count && !Completed){Completed=true;Notice(now,"file_input_completed");}
        }
        public override void Dispose(){connected=false;}
    }
    public sealed class RebocapSource : QueuedSource
    {
        private readonly SessionClock clock;private readonly uint port;private readonly long uid;private readonly bool globalRotations;private RebocapWsSdk.RebocapWsSdk sdk;
        private volatile bool spaceMismatchReported;
        private volatile bool closing;
        public RebocapSource(SessionClock clock,uint port,long uid=1,bool globalRotations=false){this.clock=clock;this.port=port;this.uid=uid;this.globalRotations=globalRotations;}
        public override void Start()
        {
            if(port==0 || port>65535)throw new ArgumentException("Port must be 1–65535.");
            // Ask the SDK explicitly for the rotation space the application will compute with (see Install-RebocapSdk.ps1 for the wrapper patch).
            closing=false;spaceMismatchReported=false;sdk=new RebocapWsSdk.RebocapWsSdk(CoordinateSpaceType.UnityCoordinate,globalRotations);
            sdk.SetPoseMsgCallback(OnPose);sdk.SetExceptionCloseCallback(OnDisconnect);
            // The client rejects other names and a connection id that is already in use (observed 2026-11-25:
            // "reborn_app" with id 1 opens, id 0 is taken by the client's own 3D view, other names return 3).
            int result=sdk.Open(port,"reborn_app",uid);
            if(result!=0){Dispose();throw new InvalidOperationException("REBOCAP Open returned "+result+" (1=state, 2=connection: is the client running in PC mode on this port?, 3=authentication: connection id "+uid+" may be in use; try another SDK connection id).");}
            connected=true;
        }
        private void OnPose(PoseMsg msg,RebocapWsSdk.RebocapWsSdk self)
        {
            if(closing)return;
            double received=clock.Now;
            try
            {
                var f=new RawFrame {recvTime=received,tpMs=(msg.Tp.Ticks-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).Ticks)/TimeSpan.TicksPerMillisecond,
                    staticIndex=msg.StaticIndex,trans=new Vector3(msg.Trans[0],msg.Trans[1],msg.Trans[2]),callbackThreadId=Thread.CurrentThread.ManagedThreadId};
                for(int j=0;j<24;j++)for(int k=0;k<4;k++)f.q[j*4+k]=msg.Pose24[j,k];Enqueue(f);
                // Checked on every frame: the native library keeps the choice per process, so it must not change under a running session.
                if(!spaceMismatchReported)
                {
                    bool? sent=SentGlobalRotations(f.q);
                    if(sent.HasValue && sent.Value!=globalRotations){spaceMismatchReported=true;Notice(received,"rotation_space_mismatch");}
                }
            }
            catch(Exception e){Notice(received,"callback_error: "+e.Message);}
        }
        /// <summary>
        /// Tells from one frame which rotation space the SDK is sending. The toe and finger joints (10, 11, 22, 23) have no sensor:
        /// with global rotations the SDK repeats the parent's rotation there, with local rotations it sends identity.
        /// Returns null while the parents (feet 7, 8 and hands 20, 21) are themselves at identity, or if the joints disagree.
        /// </summary>
        public static bool? SentGlobalRotations(float[] q)
        {
            int global=0,local=0;
            foreach(var (parent,child) in new[]{(7,10),(8,11),(20,22),(21,23)})
            {
                if(IsIdentity(q,parent))continue;
                bool same=true;for(int k=0;k<4;k++)if(Mathf.Abs(q[parent*4+k]-q[child*4+k])>1e-5f)same=false;
                if(same)global++;else if(IsIdentity(q,child))local++;
            }
            if(global>0 && local==0)return true;
            if(local>0 && global==0)return false;
            return null;
        }
        private static bool IsIdentity(float[] q,int joint)=>Mathf.Abs(q[joint*4])<1e-5f && Mathf.Abs(q[joint*4+1])<1e-5f && Mathf.Abs(q[joint*4+2])<1e-5f && Mathf.Abs(Mathf.Abs(q[joint*4+3])-1)<1e-5f;
        private void OnDisconnect(RebocapWsSdk.RebocapWsSdk self){connected=false;if(!closing)Notice(clock.Now,"disconnected");}
        public int Register(Skeleton skeleton,string axes)
        {
            if(!connected)throw new InvalidOperationException("Connect before registration.");
            if(axes!="-xyz" && axes!="-xy-z")throw new ArgumentException("Select explicit registration axes for hardware verification.");
            var pose=PoseMath.RegistrationPose(skeleton);
            var contacts=PoseMath.FootContacts(skeleton);var left=contacts.GetRange(0,6);var right=contacts.GetRange(6,6);
            var normals=new List<Vector3>();for(int i=0;i<6;i++)normals.Add(Vector3.down);
            return sdk.CalculateFootVertexAndRegisterAvatar(new List<Vector3>(pose.positions),left,right,normals,normals,contacts,axes);
        }
        public override void Tick(double now){}
        public override void Dispose()
        {
            closing=true;connected=false;
            if(sdk!=null){sdk.Dispose();sdk.SetPoseMsgCallback(null);sdk.SetExceptionCloseCallback(null);GC.KeepAlive(sdk);sdk=null;}
        }
    }
}
