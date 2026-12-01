using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace FullBodyFollow
{
    [Serializable] public sealed class SessionMetadata
    {
        public int schema_version = 1;
        public string kind, recording_id, participant_id, performer_id, started_utc, completed_utc;
        public string app_version = "1.4.0", unity_version, sdk_version = "C# SDK v2", coordinate_space = "UnityCoordinate";
        public string input_source, registration_axes, room_alignment_method;
        public bool performer_wears_hmd, trial_valid = true, completed;
        public List<string> invalid_reason = new List<string>();
        public int trial_index;
        public AppConfig settings;
        public Skeleton leader_skeleton;
        public PoseConvention leader_convention;
        public RoomTransform room_transform, leader_room_transform, placement_transform;
        public Baseline room_alignment_baseline, start_baseline, leader_start_baseline;
        public double clip_start_s, clip_end_s, playback_start_session_s;
        // Trials only: "continuous" or "transitions" (docs/posture_transition_spec.md §7.4). The transition fields describe the latter.
        public string playback_mode = "";
        public double playback_rate = 1;
        public int transition_first, transition_last;
        public long transition_seed;
        public bool transition_seed_auto;
        // Trials run from a sequence (docs/trial_sequence_spec.md §6.3); empty and 0 for any other trial.
        public string session_id = "", sequence_kind = "", condition = "", display_name = "";
        public int sequence_row, sequence_block, attempt;
        public long recording_motion_start_tp_ms;
        public double mean_frame_interval_s, max_frame_interval_s, mean_frame_rate_hz;
        public long received_frames, render_frames;
        public float camera_near_clip, camera_far_clip;
        // Where the per-eye matrices in render_frames.csv come from: EyeMath.XrSource, MockSource or NoSource.
        public string eye_source = EyeMath.NoSource;
        public List<Marker> markers = new List<Marker>();
    }
    [Serializable] public sealed class Marker { public double time_s; public string label; }
    [Serializable] public sealed class EventRecord { public double time_s; public string type, data; }
    public sealed class RenderFrame
    {
        public double time, playbackTime;
        public bool hmdValid, selfShown, otherShown;
        public Vector3 hmdPosition, headDelta;
        public Quaternion hmdRotation = Quaternion.identity;
        public Vector3[] self = new Vector3[5], other = new Vector3[5];
        public long sourceIndex = -1;
        public int displayRevision;
        public Vector3 headReference;
        // REBOCAP head joint rotation in room coordinates for the displayed frame.
        public Quaternion headReferenceRotation = Quaternion.identity;
        public bool headReferenceValid;
        public EyeViews eyes;
        // Recording time of the partner pose that is shown (NaN while no partner is shown), and in transition mode which
        // transition the frame belongs to and whether the playback is held or running (-1 otherwise).
        public double playbackRecTime = double.NaN;
        public int transitionIndex = -1, transitionPhase = -1;
    }
    /// <summary>Column layout of render_frames.csv. New columns are only ever appended.</summary>
    public static class RenderCsv
    {
        public static readonly string[] Sides={"other","self"},Eyes={"left","right"},Vertices={"head","lhand","rhand","lfoot","rfoot"};
        /// <summary>Names of the fifteen points flagged per eye and side: five vertices, then mid_&lt;a&gt;_&lt;b&gt; for the ten edges.</summary>
        public static string[] PointNames()
        {
            var names=new List<string>(Vertices);
            for(int i=0;i<DisplayState.EdgeCount;i++){var pair=DisplayState.Edge(i);names.Add("mid_"+Vertices[pair.a]+"_"+Vertices[pair.b]);}
            return names.ToArray();
        }
        public static List<string> Header()
        {
            var h=new List<string>{"time_s","hmd_valid","hmd_x","hmd_y","hmd_z","hmd_qx","hmd_qy","hmd_qz","hmd_qw","playback_time_s"};
            foreach(string side in Sides)foreach(string point in Vertices)h.AddRange(Csv.VectorHeaders(side+"_"+point));
            h.AddRange(new[]{"source_frame_index","head_delta_x","head_delta_y","head_delta_z","head_delta_m","display_state_id","self_shown","other_shown"});
            // Per-eye record: validity, then each eye's view and projection matrix (row r, column c as m<r><c>), then the in-frustum flags.
            h.Add("eyes_valid");
            foreach(string eye in Eyes)foreach(string matrix in new[]{"view","proj"})for(int r=0;r<4;r++)for(int c=0;c<4;c++)h.Add(eye+"_"+matrix+"_m"+r+c);
            foreach(string eye in Eyes)foreach(string side in Sides)foreach(string point in PointNames())h.Add(eye+"_in_"+side+"_"+point);
            // Orientation counterpart of head_delta: the REBOCAP head joint rotation (room coordinates) and how the HMD rotation differs from it.
            h.AddRange(new[]{"rebocap_head_qx","rebocap_head_qy","rebocap_head_qz","rebocap_head_qw","head_yaw_delta_deg","head_angle_delta_deg"});
            // Which moment of the recording the partner pose shows, and the transition and phase it belongs to (docs/posture_transition_spec.md §7.3).
            h.AddRange(new[]{"playback_rec_time_s","transition_index","transition_phase"});
            return h;
        }
        public static void Matrix(List<string> row,Matrix4x4 m){for(int r=0;r<4;r++)for(int c=0;c<4;c++)row.Add(Csv.Number(m[r,c]));}
    }
    public static class Csv
    {
        public static string Number(double v) => v.ToString("R",CultureInfo.InvariantCulture);
        public static string Number(float v) => v.ToString("R",CultureInfo.InvariantCulture);
        public static double Double(string v) => double.Parse(v,CultureInfo.InvariantCulture);
        public static float Float(string v) => float.Parse(v,CultureInfo.InvariantCulture);
        public static string Quote(string text) => "\""+(text??"").Replace("\"","\"\"").Replace("\r","\\r").Replace("\n","\\n")+"\"";
        public static void Vector(List<string> row,Vector3 v) { row.Add(Number(v.x));row.Add(Number(v.y));row.Add(Number(v.z)); }
        public static string[] VectorHeaders(string prefix) => new[]{prefix+"_x",prefix+"_y",prefix+"_z"};
    }
    public static class FrameCsv
    {
        public static string Header()
        {
            var columns=new List<string>{"frame_index","recv_time_s","tp_ms","static_index","trans_x","trans_y","trans_z"};
            for(int j=0;j<24;j++)foreach(char c in "abcd")columns.Add("q"+j+"_"+c);
            foreach(string name in new[]{"head","lhand","rhand","lfoot","rfoot"})columns.AddRange(Csv.VectorHeaders(name));
            columns.Add("callback_thread_id");return string.Join(",",columns);
        }
        public static string Write(RawFrame f,Vector3[] vertices)
        {
            var row=new List<string>{f.index.ToString(CultureInfo.InvariantCulture),Csv.Number(f.recvTime),f.tpMs.ToString(CultureInfo.InvariantCulture),f.staticIndex.ToString(CultureInfo.InvariantCulture)};
            Csv.Vector(row,f.trans);foreach(float q in f.q)row.Add(Csv.Number(q));
            foreach(var v in vertices)Csv.Vector(row,v);row.Add(f.callbackThreadId.ToString(CultureInfo.InvariantCulture));
            return string.Join(",",row);
        }
        public static List<RawFrame> Read(string path)
        {
            using(var r=new StreamReader(path))
            {
                string header=r.ReadLine();
                if(header==null || !header.Split(',').Take(118).SequenceEqual(Header().Split(',').Take(118)))throw new InvalidDataException("Unsupported frame CSV header or quaternion column order.");
                var result=new List<RawFrame>();string line;int lineNumber=1;
                while((line=r.ReadLine())!=null)
                {
                    lineNumber++;if(string.IsNullOrWhiteSpace(line))continue;var v=line.Split(',');
                    if(v.Length<118)throw new InvalidDataException("Truncated CSV row "+lineNumber);
                    var f=new RawFrame {index=long.Parse(v[0],CultureInfo.InvariantCulture),recvTime=Csv.Double(v[1]),tpMs=long.Parse(v[2],CultureInfo.InvariantCulture),staticIndex=int.Parse(v[3],CultureInfo.InvariantCulture),trans=new Vector3(Csv.Float(v[4]),Csv.Float(v[5]),Csv.Float(v[6]))};
                    for(int i=0;i<96;i++)f.q[i]=Csv.Float(v[7+i]);
                    if(v.Length>118)f.callbackThreadId=int.Parse(v[118],CultureInfo.InvariantCulture);
                    result.Add(f);
                }
                return result;
            }
        }
    }
    public sealed class SessionWriter : IDisposable
    {
        public readonly string DirectoryPath;
        public readonly SessionMetadata Metadata;
        private StreamWriter frames,render,events;
        private double lastRender=double.NaN,totalInterval;
        private long intervals;
        private bool closed;
        public SessionWriter(string directory,SessionMetadata meta)
        {
            if(Directory.Exists(directory))throw new IOException("Session directory already exists; refusing to overwrite: "+directory);
            Directory.CreateDirectory(directory);DirectoryPath=directory;Metadata=meta;
            try
            {
                frames=New("rebocap_frames.csv");render=New("render_frames.csv");events=New("events.csv");
                frames.WriteLine(FrameCsv.Header());events.WriteLine("time_s,type,data_json");
                render.WriteLine(string.Join(",",RenderCsv.Header()));SaveMetadata();
            }
            catch{frames?.Dispose();render?.Dispose();events?.Dispose();throw;}
        }
        private StreamWriter New(string name)=>new StreamWriter(Path.Combine(DirectoryPath,name),false,new UTF8Encoding(false)){AutoFlush=true};
        public void Frame(RawFrame f,Vector3[] v){frames.WriteLine(FrameCsv.Write(f,v));Metadata.received_frames++;}
        public void Event(double time,string type,string json)
        {
            events.WriteLine(Csv.Number(time)+","+Csv.Quote(type)+","+Csv.Quote(json));
        }
        public void Invalidate(string reason,double time)
        {
            Metadata.trial_valid=false;
            if(!Metadata.invalid_reason.Contains(reason))Metadata.invalid_reason.Add(reason);
            Event(time,"invalidated",JsonUtility.ToJson(new EventRecord{type=reason}));SaveMetadata();
        }
        public void Render(RenderFrame f)
        {
            var r=new List<string>{Csv.Number(f.time),f.hmdValid?"1":"0"};Csv.Vector(r,f.hmdPosition);
            r.AddRange(new[]{Csv.Number(f.hmdRotation.x),Csv.Number(f.hmdRotation.y),Csv.Number(f.hmdRotation.z),Csv.Number(f.hmdRotation.w),Csv.Number(f.playbackTime)});
            foreach(var v in f.other)Csv.Vector(r,v);foreach(var v in f.self)Csv.Vector(r,v);
            r.Add(f.sourceIndex.ToString(CultureInfo.InvariantCulture));Csv.Vector(r,f.headDelta);
            r.Add(Csv.Number(f.headDelta.magnitude));r.Add(f.displayRevision.ToString(CultureInfo.InvariantCulture));r.Add(f.selfShown?"1":"0");r.Add(f.otherShown?"1":"0");
            // The matrices are the primary record; the flags are computed here from exactly those matrices and the displayed points.
            r.Add(f.eyes.valid?"1":"0");
            foreach(bool right in new[]{false,true}){RenderCsv.Matrix(r,f.eyes.View(right));RenderCsv.Matrix(r,f.eyes.Projection(right));}
            foreach(bool right in new[]{false,true})foreach(var vertices in new[]{f.other,f.self})
                foreach(bool inside in EyeMath.Flags(f.eyes,right,Metadata.camera_near_clip,Metadata.camera_far_clip,vertices))r.Add(inside?"1":"0");
            // NaN marks "not available": no valid pose for the quaternion; additionally no valid HMD pose (or a vertical heading) for the differences.
            var head=f.headReferenceRotation;float none=float.NaN;bool both=f.hmdValid && f.headReferenceValid;
            foreach(float v in new[]{head.x,head.y,head.z,head.w})r.Add(Csv.Number(f.headReferenceValid?v:none));
            r.Add(Csv.Number(both?PoseMath.YawDelta(head,f.hmdRotation):none));r.Add(Csv.Number(both?PoseMath.AngleBetween(head,f.hmdRotation):none));
            r.Add(Csv.Number(f.playbackRecTime));r.Add(f.transitionIndex.ToString(CultureInfo.InvariantCulture));r.Add(f.transitionPhase.ToString(CultureInfo.InvariantCulture));
            render.WriteLine(string.Join(",",r));Metadata.render_frames++;
            if(!double.IsNaN(lastRender)){double dt=f.time-lastRender;totalInterval+=dt;intervals++;Metadata.max_frame_interval_s=Math.Max(Metadata.max_frame_interval_s,dt);}
            lastRender=f.time;
        }
        public void SaveMetadata()
        {
            string path=Path.Combine(DirectoryPath,"meta.json"),temp=path+".tmp";
            File.WriteAllText(temp,JsonUtility.ToJson(Metadata,true),new UTF8Encoding(false));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }
        public void Finish(double time)
        {
            if(closed)return;
            Event(time,"stop","{}");Metadata.completed=true;Metadata.completed_utc=DateTime.UtcNow.ToString("O");
            Metadata.mean_frame_interval_s=intervals>0?totalInterval/intervals:0;
            Metadata.mean_frame_rate_hz=totalInterval>0?intervals/totalInterval:0;SaveMetadata();Dispose();
        }
        public void Dispose(){if(closed)return;closed=true;frames?.Dispose();render?.Dispose();events?.Dispose();}
    }

    public sealed class Recording
    {
        public SessionMetadata meta;
        public List<RawFrame> frames;
        /// <summary>
        /// Loads raw frames to feed them back through the editor's File input, for looking at a capture afterwards.
        /// Unlike Load, it also accepts a diagnostic capture or a contact calibration (no baseline). It is never used to choose a partner for a trial.
        /// </summary>
        public static Recording LoadForReplay(string directory)
        {
            if(string.IsNullOrWhiteSpace(directory) || !File.Exists(Path.Combine(directory,"meta.json")))
                throw new InvalidDataException("Choose one session folder inside recordings/, diagnostics/ or contacts/ (the folder that contains meta.json), not the output folder itself.");
            var r=new Recording {meta=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(directory,"meta.json"))),frames=FrameCsv.Read(Path.Combine(directory,"rebocap_frames.csv"))};
            if(r.meta==null || r.meta.schema_version!=1 || (r.meta.kind!="recording" && r.meta.kind!="diagnostic" && r.meta.kind!="contacts") || r.meta.settings==null)throw new InvalidDataException("Not a recording, diagnostic capture or contact calibration.");
            if(r.frames.Count<2)throw new InvalidDataException("Capture needs at least two frames.");
            r.meta.settings.skeleton.Validate();return r;
        }
        public static Recording Load(string directory)
        {
            var r=new Recording {meta=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(directory,"meta.json"))),frames=FrameCsv.Read(Path.Combine(directory,"rebocap_frames.csv"))};
            if(r.meta==null || r.meta.schema_version!=1 || r.meta.kind!="recording" || r.meta.settings==null || r.meta.start_baseline==null)throw new InvalidDataException("Not a supported recording with baseline metadata.");
            if(r.frames.Count<2)throw new InvalidDataException("Recording needs at least two frames.");
            r.meta.settings.skeleton.Validate();return r;
        }
    }
    public sealed class Playback
    {
        private readonly double[] times;
        private readonly Vector3[][] vertices;
        public double Duration=>times[times.Length-1];
        public Playback(Recording recording,VertexDefinition definition)
        {
            int n=recording.frames.Count;if(n<2)throw new InvalidDataException("Need at least two frames.");
            times=new double[n];vertices=new Vector3[n][];
            for(int i=0;i<n;i++)
            {
                long origin=recording.meta.recording_motion_start_tp_ms!=0?recording.meta.recording_motion_start_tp_ms:recording.frames[0].tpMs;
                times[i]=(recording.frames[i].tpMs-origin)/1000.0;
                if(i>0 && times[i]<=times[i-1])throw new InvalidDataException("Duplicate or decreasing REBOCAP timestamps; original recording retained for inspection.");
                vertices[i]=PoseMath.Vertices(PoseMath.Forward(recording.frames[i],recording.meta.settings.skeleton,recording.meta.settings.convention),definition,recording.meta.room_transform);
            }
        }
        public Vector3[] Sample(double time,RoomTransform placement)
        {
            time=Math.Max(0,Math.Min(Duration,time));int hi=Array.BinarySearch(times,time);
            if(hi<0)hi=~hi;hi=Math.Min(hi,times.Length-1);int lo=Math.Max(0,hi-1);
            float alpha=hi==lo?0:(float)((time-times[lo])/(times[hi]-times[lo]));var v=new Vector3[5];
            for(int j=0;j<5;j++)v[j]=placement.Apply(Vector3.LerpUnclamped(vertices[lo][j],vertices[hi][j],alpha));return v;
        }
    }
}
