using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;

namespace FullBodyFollow.Editor
{
    public static class SceneBuilder
    {
        public const string DeviceScene="Assets/FullBodyFollow/Scenes/Device.unity";
        public const string MockScene="Assets/FullBodyFollow/Scenes/Mock.unity";
        [MenuItem("Full Body Follow/Generate Device and Mock Scenes")]
        public static void Generate()
        {
            if(!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())return;
            ProjectSetup.Configure();EnsureFolder("Assets/FullBodyFollow/Scenes");EnsureFolder("Assets/FullBodyFollow/Materials");
            Build(false);Build(true);EditorBuildSettings.scenes=new[]{new EditorBuildSettingsScene(DeviceScene,true)};
            AssetDatabase.SaveAssets();Debug.Log("FullBodyFollow: device/mock scenes generated and references validated.");
        }
        private static void EnsureFolder(string path)
        {
            if(AssetDatabase.IsValidFolder(path))return;string parent=Path.GetDirectoryName(path).Replace('\\','/');EnsureFolder(parent);AssetDatabase.CreateFolder(parent,Path.GetFileName(path));
        }
        private static void Build(bool mock)
        {
            var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            var root=new GameObject("Full Body Follow");var app=root.AddComponent<ExperimentApp>();app.editorMock=mock;
            var origin=new GameObject("Room origin (Floor)");
            var cameraGo=new GameObject("HMD viewpoint");cameraGo.transform.SetParent(origin.transform,false);cameraGo.transform.localPosition=new Vector3(0,1.59f,0);
            var camera=cameraGo.AddComponent<Camera>();cameraGo.tag="MainCamera";cameraGo.AddComponent<AudioListener>();
            camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.gray;camera.allowHDR=false;
            app.head=cameraGo.AddComponent<HeadView>();app.head.headCamera=camera;app.head.mock=mock;
            var mirrorGo=new GameObject("Desktop mirror camera");app.mirrorCamera=mirrorGo.AddComponent<Camera>();app.mirrorCamera.stereoTargetEye=StereoTargetEyeMask.None;app.mirrorCamera.allowHDR=false;
            Shader unlit=Shader.Find("Unlit/Color"),grid=Shader.Find("FullBodyFollow/GridFloor");
            if(unlit==null || grid==null){Debug.LogError("Required unlit/grid shader missing.");throw new InvalidOperationException("Missing shader.");}
            app.selfView=new GameObject("Self five points").AddComponent<BodyView>();app.selfView.unlitShader=unlit;
            app.otherView=new GameObject("Partner five points").AddComponent<BodyView>();app.otherView.unlitShader=unlit;
            var floor=GameObject.CreatePrimitive(PrimitiveType.Plane);floor.name="Grid floor (y = 0, 100 m)";UnityEngine.Object.DestroyImmediate(floor.GetComponent<Collider>());floor.transform.localScale=new Vector3(10,1,10);
            const string materialPath="Assets/FullBodyFollow/Materials/GridFloor.mat";var material=AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            if(material==null){material=new Material(grid);AssetDatabase.CreateAsset(material,materialPath);}else material.shader=grid;
            app.floor=floor.GetComponent<MeshRenderer>();app.floor.sharedMaterial=material;app.floor.shadowCastingMode=ShadowCastingMode.Off;app.floor.receiveShadows=false;
            var panel=root.AddComponent<OperatorPanel>();panel.app=app;
            if(mock)root.AddComponent<QuickCheck>().app=app;
            RenderSettings.skybox=null;RenderSettings.ambientMode=AmbientMode.Flat;RenderSettings.ambientLight=Color.white;QualitySettings.shadows=ShadowQuality.Disable;
            try{app.ValidateReferences();if(panel.app==null)throw new InvalidOperationException("Panel app missing.");}
            catch(Exception e){Debug.LogError("Scene validation: "+e.Message);throw;}
            EditorSceneManager.SaveScene(scene,mock?MockScene:DeviceScene);
        }
        [MenuItem("Full Body Follow/One Minute Check (record then follow)")]
        public static void QuickCheckMenu()
        {
            Generate();EditorSceneManager.OpenScene(MockScene);
            SessionState.SetBool("FullBodyFollow.QuickCheck",true);EditorApplication.isPlaying=true;
        }
        [MenuItem("Full Body Follow/Build Windows x64 Player")]
        public static void BuildWindows()
        {
            Generate();Directory.CreateDirectory("Builds/Windows");
            var report=BuildPipeline.BuildPlayer(new BuildPlayerOptions {scenes=new[]{DeviceScene},target=BuildTarget.StandaloneWindows64,locationPathName="Builds/Windows/FullBodyFollow.exe",options=BuildOptions.None});
            if(report.summary.result!=BuildResult.Succeeded)throw new InvalidOperationException("Windows build failed: "+report.summary.result);
            Debug.Log("FullBodyFollow: Windows x64 build succeeded.");
        }
        public static void RunBatchSmoke()
        {
            Generate();EditorSceneManager.OpenScene(MockScene);Directory.CreateDirectory("Logs");
            string result=Path.GetFullPath("Logs/quick-check-result.json");if(File.Exists(result))File.Delete(result);
            SessionState.SetBool("FullBodyFollow.BatchSmoke",true);SessionState.SetString("FullBodyFollow.SmokeStart",DateTime.UtcNow.ToString("O"));
            SessionState.SetBool("FullBodyFollow.QuickCheck",true);EditorApplication.isPlaying=true;InstallBatchPoll();
        }
        [InitializeOnLoadMethod] private static void InstallBatchPoll()
        {
            EditorApplication.update-=Poll;
            if(SessionState.GetBool("FullBodyFollow.BatchSmoke",false))EditorApplication.update+=Poll;
        }
        private static void Poll()
        {
            string file="Logs/quick-check-result.json";
            if(File.Exists(file))
            {
                var r=JsonUtility.FromJson<QuickCheck.Result>(File.ReadAllText(file));SessionState.SetBool("FullBodyFollow.BatchSmoke",false);
                EditorApplication.update-=Poll;Debug.Log("FullBodyFollow quick check: "+r.success+" "+r.message);EditorApplication.Exit(r.success?0:1);
            }
            else if(DateTime.UtcNow-DateTime.Parse(SessionState.GetString("FullBodyFollow.SmokeStart",DateTime.UtcNow.ToString("O")))>TimeSpan.FromSeconds(160))
            {SessionState.SetBool("FullBodyFollow.BatchSmoke",false);Debug.LogError("Quick check timed out.");EditorApplication.Exit(1);}
        }
    }
}
