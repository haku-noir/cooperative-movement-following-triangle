using System;
using System.Collections;
using System.IO;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace FullBodyFollow
{
    public sealed class QuickCheck : MonoBehaviour
    {
        public ExperimentApp app;
        private string runtimeError;
        private void OnEnable(){Application.logMessageReceived+=OnLog;}
        private void OnDisable(){Application.logMessageReceived-=OnLog;}
        private void OnLog(string condition,string stack,LogType type)
        {
            if(type==LogType.Error || type==LogType.Exception || type==LogType.Assert)runtimeError=condition+"\n"+stack;
        }
        [Serializable] public sealed class Result {public bool success;public string message,recording,trial;}
        private IEnumerator Start()
        {
#if UNITY_EDITOR
            if(!SessionState.GetBool("FullBodyFollow.QuickCheck",false))yield break;
            SessionState.SetBool("FullBodyFollow.QuickCheck",false);
            var routine=Run();
            while(true)
            {
                object next;
                try{if(!routine.MoveNext())break;next=routine.Current;}
                catch(Exception e){Write(new Result{success=false,message=e.ToString()});yield break;}
                yield return next;
            }
#else
            yield break;
#endif
        }
        private IEnumerator Run()
        {
            yield return null;
            var e=app.Engine;e.BeginAlignment(true);
            yield return new WaitUntil(()=>e.Phase==SessionPhase.Setup);
            e.BeginRecording();yield return new WaitUntil(()=>e.Phase==SessionPhase.RecordingReady);
            e.StartMotion();yield return new WaitForSecondsRealtime(1);
            e.Mark("quick-check");yield return new WaitForSecondsRealtime(4);
            app.Stop();string recording=e.LastSavedDirectory;
            var loaded=Recording.Load(recording);var playback=new Playback(loaded,app.config.vertices);
            if(loaded.frames.Count<400 || !loaded.meta.completed || !loaded.meta.trial_valid)throw new InvalidOperationException("Recording incomplete, invalid, or missing received frames.");
            e.BeginFollowing(recording,0,playback.Duration);
            yield return new WaitUntil(()=>e.Phase==SessionPhase.Following);
            // Pilot preset "points + lines + midpoints" on both sides: perimeter edges, their midpoint markers and the inner pentagon.
            // The colors below only make the two sides and the markers tell apart in the captured image; they are logged as events.
            e.ChangeDisplay(s=>{s.Link(true);s.Preset(8,false);});e.ChangeColor(true,Color.cyan);e.ChangeMidpointColor(true,Color.yellow);e.ChangeMidpointColor(false,Color.red);
            // Look down at the five-point display; this changes only the mock HMD viewpoint.
            app.head.transform.rotation=Quaternion.Euler(59,0,0);
            yield return null;
            yield return null;
            CaptureMirror();
            // Sweep the mock viewpoint (yaw, then roll) so vertices and midpoints cross the simulated eye frusta
            // and the per-eye columns of render_frames.csv take both values. Tools/audit_smoke_logs.py recomputes them.
            double sweepStart=Time.realtimeSinceStartupAsDouble;
            while(e.Active)
            {
                float t=(float)(Time.realtimeSinceStartupAsDouble-sweepStart);
                float yaw=t<2?60*Mathf.Sin(Mathf.PI*t):0,roll=90*Mathf.Clamp01((t-2)/1.5f);
                app.head.transform.rotation=Quaternion.Euler(59,yaw,roll);
                yield return null;
            }
            var trial=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(e.LastSavedDirectory,"meta.json")));
            if(!trial.completed || !trial.trial_valid || trial.render_frames<10 || trial.received_frames<300)throw new InvalidOperationException("Trial incomplete, invalid, or missing logs.");
            if(trial.eye_source!=EyeMath.MockSource)throw new InvalidOperationException("Mock trial must record the mock eye source.");
            string events=File.ReadAllText(Path.Combine(e.LastSavedDirectory,"events.csv"));
            if(!events.Contains("display_changed") || !events.Contains("color_changed"))throw new InvalidOperationException("Missing visual-change events.");
            if(!events.Contains("midpoints") || !events.Contains("midlines"))throw new InvalidOperationException("Display events do not carry midpoint markers and midpoint lines.");
            using(var reader=new StreamReader(Path.Combine(e.LastSavedDirectory,"render_frames.csv")))
            {
                var header=new System.Collections.Generic.List<string>(reader.ReadLine().Split(','));
                int valid=header.IndexOf("eyes_valid");
                if(valid<0 || !header.Contains("left_view_m00") || !header.Contains("right_proj_m33") || !header.Contains("right_in_other_mid_lhand_rhand"))
                    throw new InvalidOperationException("Per-eye columns are missing from render_frames.csv.");
                string line;long rows=0,withEyes=0;
                while((line=reader.ReadLine())!=null){rows++;if(line.Split(',')[valid]=="1")withEyes++;}
                if(rows==0 || withEyes!=rows)throw new InvalidOperationException("Every mock render row must carry eye matrices: "+withEyes+" of "+rows);
            }
            if(!string.IsNullOrEmpty(runtimeError))throw new InvalidOperationException("Runtime error during check: "+runtimeError);
            if(!string.IsNullOrEmpty(app.Error))throw new InvalidOperationException(app.Error);
            Write(new Result{success=true,message="Synthetic record → save/load → following → raw/render/event logs passed.",recording=recording,trial=e.LastSavedDirectory});
        }
        private void CaptureMirror()
        {
            var previous=RenderTexture.active;RenderTexture.active=app.Mirror;
            var image=new Texture2D(app.Mirror.width,app.Mirror.height,TextureFormat.RGB24,false);
            image.ReadPixels(new Rect(0,0,image.width,image.height),0,0);image.Apply();RenderTexture.active=previous;
            Directory.CreateDirectory("Logs");File.WriteAllBytes("Logs/mock-mirror.png",image.EncodeToPNG());Destroy(image);
        }
        private static void Write(Result result)
        {
            Directory.CreateDirectory("Logs");File.WriteAllText("Logs/quick-check-result.json",JsonUtility.ToJson(result,true));
            if(result.success)Debug.Log(result.message);else Debug.LogError(result.message);
        }
    }
}
