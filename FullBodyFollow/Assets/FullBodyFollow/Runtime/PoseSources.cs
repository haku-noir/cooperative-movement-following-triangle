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
        public SyntheticSource(SessionClock clock,Skeleton skeleton,MotionKind motion){this.clock=clock;this.skeleton=skeleton;this.motion=motion;}
        public override void Start(){start=next=clock.Now;frame=0;connected=true;}
        public override void Tick(double now)
        {
            while(connected && next<=now)
            {
                var f=Generate(frame/60.0,skeleton,Static?MotionKind.TPose:motion);
                f.tpMs=1700000000000L+(long)Math.Round(frame*1000.0/60);f.recvTime=next;f.callbackThreadId=Thread.CurrentThread.ManagedThreadId;Enqueue(f);
                frame++;next=start+frame/60.0;
            }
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
        private readonly SessionClock clock;private readonly uint port;private readonly long uid;private RebocapWsSdk.RebocapWsSdk sdk;
        private volatile bool closing;
        public RebocapSource(SessionClock clock,uint port,long uid=1){this.clock=clock;this.port=port;this.uid=uid;}
        public override void Start()
        {
            if(port==0 || port>65535)throw new ArgumentException("Port must be 1–65535.");
            closing=false;sdk=new RebocapWsSdk.RebocapWsSdk(CoordinateSpaceType.UnityCoordinate);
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
            }
            catch(Exception e){Notice(received,"callback_error: "+e.Message);}
        }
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
