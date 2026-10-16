using System.Text;
using FollowingTriangle.Core;
using UnityEditor;
using UnityEngine;

namespace FollowingTriangle.Editor
{
    /// <summary>
    /// Meta Quest 向けのプロジェクト設定（仕様書 §1）。
    ///
    /// 仕様書が要求する設定のうち、プロジェクト全体に関わるものをここでまとめて適用し、
    /// 適用できたかを検証して報告する。設定して終わりにしないのは、
    /// 要求どおりになっていないことに気づかないまま本番データを取る事態を避けるため。
    ///
    /// ハンドトラッキング関連はとくに重要で、ControllersOnly のままだと
    /// OVRSkeleton が骨格データを返さず V1/V2（両手の頂点）が取れない。
    /// エディタ上のモック検証ではこの問題が一切現れないため、実機で初めて発覚する。
    /// </summary>
    public static class MetaQuestProjectSetup
    {
        // Quest 3 の Horizon OS が要求する最小 API レベル。
        private const int MinimumAndroidSdkVersion = 32;

        [MenuItem("Following Triangle/Device (Quest)/Configure Project For Quest")]
        public static void Configure()
        {
            var report = new StringBuilder("[Quest Setup] 設定を適用しました\n");

            ApplyHandTracking(report);
            ApplyAndroidSettings(report);
            RegenerateAndroidManifest(report);

            report.AppendLine();
            report.Append(BuildVerificationReport(out bool allSatisfied));

            if (allSatisfied) Debug.Log(report.ToString());
            else Debug.LogError(report.ToString());
        }

        [MenuItem("Following Triangle/Device (Quest)/Verify Quest Configuration")]
        public static void Verify()
        {
            string report = BuildVerificationReport(out bool allSatisfied);

            if (allSatisfied) Debug.Log("[Quest Setup] 設定の検証\n" + report);
            else Debug.LogError("[Quest Setup] 設定の検証\n" + report);
        }

        private static void ApplyHandTracking(StringBuilder report)
        {
            var config = OVRProjectConfig.CachedProjectConfig;
            if (config == null)
            {
                report.AppendLine("  OVRProjectConfig を取得できませんでした。");
                return;
            }

            // 仕様書 §1：Hand Tracking Support = Controllers And Hands
            // 演者 A / 被験者 B は素手、実験者はコントローラ、という運用のため両方必要。
            config.handTrackingSupport = OVRProjectConfig.HandTrackingSupport.ControllersAndHands;

            OVRProjectConfig.CommitProjectConfig(config);
            report.AppendLine("  Hand Tracking Support = ControllersAndHands");
        }

        /// <summary>
        /// AndroidManifest.xml を現在のプロジェクト設定から作り直す。
        ///
        /// handTrackingSupport を変えても、manifest を再生成しないと
        /// oculus.software.handtracking と com.oculus.permission.HAND_TRACKING が
        /// APK に入らない。結果として **ビルドした APK ではハンドトラッキングが
        /// 動かず、V1/V2 が取れない**（§2.3）。
        ///
        /// Quest Link 経由では PC 側のランタイムが権限を扱うため、この不備は
        /// Link で試しているあいだは一切症状として現れない。実機ビルドで初めて
        /// 発覚する種類の抜けなので、設定と manifest を必ず同時に更新する。
        /// </summary>
        private static void RegenerateAndroidManifest(StringBuilder report)
        {
            try
            {
                if (OVRManifestPreprocessor.DoesAndroidManifestExist())
                {
                    // 既存の独自記述を保ったまま OVR 関連のタグだけ更新する。
                    OVRManifestPreprocessor.UpdateAndroidManifest();
                    report.AppendLine("  AndroidManifest.xml を更新しました");
                }
                else
                {
                    OVRManifestPreprocessor.GenerateManifestForSubmission();
                    report.AppendLine("  AndroidManifest.xml を生成しました");
                }
            }
            catch (System.Exception exception)
            {
                report.AppendLine(
                    $"  AndroidManifest.xml を更新できませんでした: {exception.Message}");
            }
        }

        private static void ApplyAndroidSettings(StringBuilder report)
        {
            // Quest は ARM64 のみ。
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.SetScriptingBackend(
                UnityEditor.Build.NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);

            if ((int)PlayerSettings.Android.minSdkVersion < MinimumAndroidSdkVersion)
            {
                PlayerSettings.Android.minSdkVersion =
                    (AndroidSdkVersions)MinimumAndroidSdkVersion;
            }

            PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;

            // 色空間は Linear。Quest 向けの推奨設定で、刺激の見え方にも影響する。
            PlayerSettings.colorSpace = ColorSpace.Linear;

            report.AppendLine(
                $"  Android: ARM64 / IL2CPP / minSdk {(int)PlayerSettings.Android.minSdkVersion} / " +
                $"ColorSpace {PlayerSettings.colorSpace}");
        }

        private static string BuildVerificationReport(out bool allSatisfied)
        {
            var report = new StringBuilder();
            allSatisfied = true;

            var config = OVRProjectConfig.CachedProjectConfig;
            bool handsOk = config != null
                           && config.handTrackingSupport
                           != OVRProjectConfig.HandTrackingSupport.ControllersOnly;

            // ハンドトラッキングが必要かどうかは、手の頂点をどこから取るかで決まる。
            // コントローラ運用ならこの 2 項目は不要なので、満たしていなくても
            // 「設定が足りない」と報告してはいけない（実際には正しく構成されている）。
            var settings = AssetDatabase.LoadAssetAtPath<ExperimentSettings>(
                SceneBuildUtility.SettingsPath);
            var inputSource = settings != null
                ? settings.VertexInputSource
                : VertexInputSource.HandTracking;
            bool handTrackingNeeded = inputSource == VertexInputSource.HandTracking;

            Line(report, true,
                "§2.3 手の頂点の入力源",
                inputSource.ToString(),
                handTrackingNeeded
                    ? "ハンドトラッキングが必要"
                    : "コントローラから取るため、以下 2 項目は不要");

            allSatisfied &= Line(report, handsOk || !handTrackingNeeded,
                "§1 Hand Tracking Support",
                config != null ? config.handTrackingSupport.ToString() : "不明",
                handTrackingNeeded
                    ? "ControllersAndHands（ControllersOnly だと V1/V2 が取れない）"
                    : "不問（コントローラ運用。切り戻せるよう有効のままでも害はない）");

            // manifest にハンドトラッキングの許可が入っているか。
            // プロジェクト設定だけ直して manifest を忘れると、APK でだけ手が取れない。
            bool manifestOk = HandTrackingDeclaredInManifest(out string manifestState);
            allSatisfied &= Line(report, manifestOk || !handsOk || !handTrackingNeeded,
                "§2.3 AndroidManifest のハンドトラッキング許可",
                manifestState,
                handTrackingNeeded
                    ? "oculus.software.handtracking と com.oculus.permission.HAND_TRACKING"
                    : "不問（コントローラ運用）");

            bool architectureOk = PlayerSettings.Android.targetArchitectures == AndroidArchitecture.ARM64;
            allSatisfied &= Line(report, architectureOk,
                "Android アーキテクチャ",
                PlayerSettings.Android.targetArchitectures.ToString(), "ARM64");

            bool backendOk = PlayerSettings.GetScriptingBackend(
                UnityEditor.Build.NamedBuildTarget.Android) == ScriptingImplementation.IL2CPP;
            allSatisfied &= Line(report, backendOk,
                "スクリプティングバックエンド",
                PlayerSettings.GetScriptingBackend(
                    UnityEditor.Build.NamedBuildTarget.Android).ToString(), "IL2CPP");

            bool sdkOk = (int)PlayerSettings.Android.minSdkVersion >= MinimumAndroidSdkVersion;
            allSatisfied &= Line(report, sdkOk,
                "Android minSdkVersion",
                ((int)PlayerSettings.Android.minSdkVersion).ToString(),
                MinimumAndroidSdkVersion + " 以上");

            bool platformOk = EditorUserBuildSettings.activeBuildTarget == BuildTarget.Android;
            allSatisfied &= Line(report, platformOk,
                "アクティブなビルドターゲット",
                EditorUserBuildSettings.activeBuildTarget.ToString(),
                "Android（File > Build Profiles で切替）");

            // XR Plug-in Management のローダー登録はアセット側の状態なので、
            // ここでは存在確認のみ行う。詳細は docs/device_setup.md を参照。
            bool loaderAssetExists =
                AssetDatabase.LoadAssetAtPath<Object>("Assets/XR/Loaders/OpenXRLoader.asset") != null;
            allSatisfied &= Line(report, loaderAssetExists,
                "§1 OpenXR ローダー資産",
                loaderAssetExists ? "あり" : "なし",
                "XR Plug-in Management の Android タブで OpenXR を有効化");

            return report.ToString();
        }

        /// <summary>
        /// AndroidManifest.xml にハンドトラッキングの宣言があるかを、ファイルの実内容で確認する。
        /// プロジェクト設定を見るだけでは、manifest が古いままの状態を見逃す。
        /// </summary>
        private static bool HandTrackingDeclaredInManifest(out string state)
        {
            const string manifestPath = "Assets/Plugins/Android/AndroidManifest.xml";

            if (!System.IO.File.Exists(manifestPath))
            {
                state = "manifest が未生成";
                return false;
            }

            string xml = System.IO.File.ReadAllText(manifestPath);

            bool hasFeature = xml.Contains("oculus.software.handtracking");
            bool hasPermission = xml.Contains("com.oculus.permission.HAND_TRACKING");

            state = hasFeature && hasPermission
                ? "あり"
                : $"不足 (feature={hasFeature}, permission={hasPermission})";

            return hasFeature && hasPermission;
        }

        private static bool Line(
            StringBuilder report, bool ok, string label, string actual, string expected)
        {
            report.AppendLine($"  [{(ok ? "OK" : "NG")}] {label}: {actual}（期待: {expected}）");
            return ok;
        }
    }
}
