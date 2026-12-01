using System;
using System.IO;
using UnityEditor;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;

namespace FullBodyFollow.Editor
{
    /// <summary>Reproducible project settings only; experiment scenes are implemented separately.</summary>
    public static class ProjectSetup
    {
        private const string SettingsPath = "Assets/XR/XRGeneralSettingsPerBuildTarget.asset";

        [MenuItem("Full Body Follow/Apply Basic Project Settings")]
        public static void Configure()
        {
            // Batch-created empty projects lack the local search index until the first GUI setup.
            // Supply the standard asset index so Unity Search does not throw on entering Play mode.
            Directory.CreateDirectory("UserSettings");
            if(!File.Exists("UserSettings/Search.index"))
                File.WriteAllText("UserSettings/Search.index", "{\"name\":\"Assets\",\"roots\":[\"Assets\"],\"includes\":[],\"excludes\":[],\"options\":{\"types\":true,\"properties\":true,\"extended\":false,\"dependencies\":true},\"baseScore\":999}");
            if (!EditorUserBuildSettings.SwitchActiveBuildTarget(
                    BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64))
                throw new InvalidOperationException("Could not select Windows x64.");

            PlayerSettings.productName = "FullBodyFollow";
            PlayerSettings.bundleVersion = "1.3.0";
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 1600;
            PlayerSettings.defaultScreenHeight = 900;
            PlayerSettings.runInBackground = true;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64,
                new[] { GraphicsDeviceType.Direct3D11 });

            // OpenXR requires the new Input System. Serialized because Unity has no public setter.
            var playerSettings = new SerializedObject(
                AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset")[0]);
            var inputHandler = playerSettings.FindProperty("activeInputHandler");
            if (inputHandler == null)
                throw new InvalidOperationException("Active Input Handling setting was not found.");
            inputHandler.intValue = 1;
            playerSettings.ApplyModifiedPropertiesWithoutUndo();

            if (!AssetDatabase.IsValidFolder("Assets/XR"))
                AssetDatabase.CreateFolder("Assets", "XR");
            if (!EditorBuildSettings.TryGetConfigObject<XRGeneralSettingsPerBuildTarget>(
                    XRGeneralSettings.k_SettingsKey, out var settings))
            {
                settings = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(SettingsPath);
                if (settings == null)
                {
                    settings = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                    AssetDatabase.CreateAsset(settings, SettingsPath);
                }
                EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, settings, true);
            }

            if (!settings.HasManagerSettingsForBuildTarget(BuildTargetGroup.Standalone))
                settings.CreateDefaultManagerSettingsForBuildTarget(BuildTargetGroup.Standalone);
            var general = settings.SettingsForBuildTarget(BuildTargetGroup.Standalone);
            // Runtime HeadView initializes XR for device scenes; editor mock scenes never start XR.
            general.InitManagerOnStart = false;
            if (!XRPackageMetadataStore.AssignLoader(general.Manager,
                    typeof(OpenXRLoader).FullName, BuildTargetGroup.Standalone))
                throw new InvalidOperationException("Could not enable the OpenXR loader.");

            EditorUtility.SetDirty(settings);
            EditorUtility.SetDirty(general);
            EditorUtility.SetDirty(general.Manager);
            AssetDatabase.SaveAssets();
            Validate();
        }

        [MenuItem("Full Body Follow/Validate Basic Project Settings")]
        public static void Validate()
        {
            var general = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(
                BuildTargetGroup.Standalone);
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64 ||
                general == null || general.InitManagerOnStart || general.Manager == null ||
                general.Manager.activeLoaders.Count != 1 ||
                !(general.Manager.activeLoaders[0] is OpenXRLoader))
                throw new InvalidOperationException("Expected Windows x64 with only OpenXR enabled.");

            var playerSettings = new SerializedObject(
                AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset")[0]);
            if (playerSettings.FindProperty("activeInputHandler").intValue != 1)
                throw new InvalidOperationException("Expected Input System Package (New).");

            Debug.Log("FullBodyFollow: basic settings validated (Windows x64, OpenXR, Input System).");
        }
    }
}
