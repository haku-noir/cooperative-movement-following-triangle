using FollowingTriangle.Core;
using FollowingTriangle.Runtime;
using FollowingTriangle.Xr;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace FollowingTriangle.Editor
{
    /// <summary>
    /// Meta Quest 実機で走らせるシーンを生成する。
    ///
    /// エディタ用シーンとの違いは 2 箇所だけ。
    ///   頂点供給元  MockVertexSource   → OvrVertexSource
    ///   入力        KeyboardRecorderInput → OvrRecorderInput
    /// これに XR ランタイムの検証（XrRuntimeConfig）と OVRCameraRig が加わる。
    /// ExperimentDriver 以下のロジックはエディタとまったく同じものが走る。
    ///
    /// 手のメッシュは描画しない（後述）。
    /// </summary>
    public static class DeviceSceneBuilder
    {
        private const string CameraRigPrefabPath =
            "Packages/com.meta.xr.sdk.core/Prefabs/OVRCameraRig.prefab";

        private const string HandPrefabPath =
            "Packages/com.meta.xr.sdk.core/Prefabs/OVRHandPrefab.prefab";

        private const string ExperimentScenePath =
            SceneBuildUtility.SceneDirectory + "/ExperimentDevice.unity";

        private const string RecorderScenePath =
            SceneBuildUtility.SceneDirectory + "/RecorderDevice.unity";

        /// <summary>見え方を確認するための短い試行のシーン（実機・本番データ用ではない）。</summary>
        private const string PreviewScenePath =
            SceneBuildUtility.SceneDirectory + "/ExperimentDevicePreview.unity";

        /// <summary>見え方確認用の記録シーン（短い試行で自分の運動を録る）。</summary>
        private const string PreviewRecorderScenePath =
            SceneBuildUtility.SceneDirectory + "/RecorderDevicePreview.unity";

        /// <summary>見え方を詰めるためのシーン。自分の三角形だけを出す。</summary>
        private const string AppearanceScenePath =
            SceneBuildUtility.SceneDirectory + "/AppearanceDevice.unity";

        private const string PreviewSettingsPath =
            SceneBuildUtility.SettingsDirectory + "/ExperimentSettings.QuickTest.asset";

        // 仕様書 §1 / §2.3 が要求する設定値。SDK のソースから確認した数値。
        private const int TrackingOriginFloorLevel = 1;   // OVRPlugin.TrackingOrigin.FloorLevel
        private const int HandLeft = 0;                   // OVRPlugin.Hand / SkeletonType / MeshType
        private const int HandRight = 1;
        private const int OvrHandTypeLeft = 0;            // OVRPlugin.Hand.HandLeft
        private const int OvrHandTypeRight = 1;

        [MenuItem("Following Triangle/Device (Quest)/Build Device Scenes")]
        public static void BuildDeviceScenes()
        {
            const string title = "Build Device Scenes";
            if (!SceneBuildUtility.CanBuildScene(title)) return;

            TmpEssentialResourcesInstaller.WarnIfMissing(title);

            // 日本語フォントが無いと HUD も教示文もすべて豆腐（□）になる。
            // 手動実行を前提にすると忘れたまま実機へ持っていくことになるため、
            // シーン生成のたびに用意する。
            JapaneseFontSetup.EnsureFontAsset();
            SceneBuildUtility.EnsureSettingsAsset();

            if (AssetDatabase.LoadAssetAtPath<GameObject>(CameraRigPrefabPath) == null)
            {
                Debug.LogError(
                    $"[{title}] {CameraRigPrefabPath} が見つかりません。" +
                    "Meta XR SDK が導入されているか確認してください。");
                return;
            }

            BuildExperimentScene();
            BuildRecorderScene();
            RegisterScenes();

            Debug.Log(
                $"[{title}] 実機用シーンを生成しました。\n" +
                $"  {ExperimentScenePath}\n" +
                $"  {RecorderScenePath}\n" +
                "Build Settings にも登録しました。Boot シーンのモード選択から遷移します。");
        }

        /// <summary>
        /// 見え方を確認するための実機シーンを作る（仕様書 §4 の確認用、本番データ用ではない）。
        ///
        /// 本番は 1 試行 93 秒 × 3 で約 5 分かかり、順序も割付（§5.5）で固定されるため
        /// 「C1 と C3 を見比べる」には向かない。そこで短い試行の設定と、それに合わせて
        /// 生成した刺激を使う。走るコードは本番とまったく同じ ExperimentDriver で、
        /// 差は設定アセットと刺激 ID だけ。
        ///
        /// 本番と分けてあるもの
        ///   設定     ExperimentSettings.QuickTest.asset（1 試行 16 秒）
        ///   刺激     qt1 / qt2 / qt3（短い区間長に合わせて生成）
        ///   被験者   PV01…（本番のプロファイルを上書きしない, §5.2）
        ///   ログ     logs-quicktest/
        /// </summary>
        [MenuItem("Following Triangle/Device (Quest)/Build Preview Scene (short trials)")]
        public static void BuildPreviewScene()
        {
            const string title = "Build Preview Scene";
            if (!SceneBuildUtility.CanBuildScene(title)) return;

            TmpEssentialResourcesInstaller.WarnIfMissing(title);
            JapaneseFontSetup.EnsureFontAsset();

            if (AssetDatabase.LoadAssetAtPath<GameObject>(CameraRigPrefabPath) == null)
            {
                Debug.LogError(
                    $"[{title}] {CameraRigPrefabPath} が見つかりません。" +
                    "Meta XR SDK が導入されているか確認してください。");
                return;
            }

            // 短い設定と、それに合わせた刺激を用意する。
            // 刺激の区間長が設定と食い違うと、「区間2（並進のみ）」のつもりの時間帯に
            // 別の運動が再生される。
            var settings = QuickTestSetup.EnsurePreviewSettings();
            if (settings == null)
            {
                Debug.LogError($"[{title}] プレビュー用の設定を用意できませんでした。");
                return;
            }

            // 両方の変種を作る。ID が別なので、設定を変えるだけで切り替えられる。
            foreach (SyntheticStimulusVariant variant in
                     System.Enum.GetValues(typeof(SyntheticStimulusVariant)))
            {
                if (SyntheticRecordingGenerator.GenerateThreeStimuli(settings, "qt", variant)) continue;

                Debug.LogError($"[{title}] 刺激の生成に失敗しました（変種 {variant}）。");
                return;
            }

            var stimulusIds = settings.SyntheticStimulusVariant.IdsFor("qt");
            BuildExperimentScene(PreviewSettingsPath, PreviewScenePath, stimulusIds);
            RegisterScene(PreviewScenePath);

            // 自分の運動を短い試行で録るためのシーンも作る。
            // 合成刺激は既知の正弦波で、人の運動とは質が違う。
            // 自分で一度動いて録れば、実際の運動で見え方を確認できる。
            BuildRecorderScene(PreviewSettingsPath, PreviewRecorderScenePath);
            RegisterScene(PreviewRecorderScenePath);

            var reloaded = AssetDatabase.LoadAssetAtPath<ExperimentSettings>(PreviewSettingsPath);
            float trial = reloaded != null ? reloaded.TrialDurationSeconds : 0f;

            var conditions = settings.EnabledConditions;
            var order = conditions.Length > 0
                ? CounterbalanceDesign.For(1, conditions, stimulusIds.Length)
                : new TrialAssignment[0];

            Debug.Log(
                $"[{title}] 見え方確認用のシーンを生成しました。\n" +
                $"  {PreviewScenePath}\n" +
                $"  1 試行 {trial:F0} 秒 × {conditions.Length} 試行" +
                $"（{string.Join(" → ", System.Array.ConvertAll(order, a => a.Condition.ToString()))}）\n" +
                $"  刺激 {string.Join(" / ", stimulusIds)}" +
                $"（変種 {settings.SyntheticStimulusVariant}）  被験者 PV01\n" +
                "\n" +
                $"  {PreviewRecorderScenePath}\n" +
                "    自分の運動を短い試行で録るシーン。録ったものを刺激に使うには\n" +
                "    Stimulus Catalog の Stimulus Id Source を Explicit にして、\n" +
                "    Stimulus Ids に録画時の Recording Id を入れる。\n" +
                "\n" +
                "上のシーンを開いて Play してください。\n" +
                "  条件の ON/OFF と刺激の変種は ExperimentSettings.QuickTest で切り替え、\n" +
                "  Play し直すだけで効きます（シーンの作り直しは不要）。\n" +
                "  本番データには使えません（区間長が本番と違います）");
        }


        /// <summary>
        /// 見え方を詰めるためのシーンを作る。
        ///
        /// 相手の三角形を出さず、自分の三角形だけを常時表示する。試行フローも
        /// Registration も無いので、かぶったまま自由に動いて見え方だけを確かめられる。
        ///
        /// **設定を変えると実行中でもその場で反映される。** 色・中点・中点三角形・
        /// 球の大きさ・線の太さを ExperimentSettings で動かしながら決められる。
        /// 本番の試行ではこうはならない。試行の途中で見え方が変わってはいけないので、
        /// ExperimentDriver は試行の開始時に 1 回だけ設定する。
        ///
        /// 本番の ExperimentSettings に結び付けてある。ここで詰めた値が
        /// そのまま本番の見え方になる。
        /// **見え方確認用のシーン（Build Preview Scene）は QuickTest の設定を読むので、
        /// そちらにも同じ値を入れないと反映されない。**
        /// </summary>
        [MenuItem("Following Triangle/Device (Quest)/Build Appearance Scene (self only)")]
        public static void BuildAppearanceScene()
        {
            const string title = "Build Appearance Scene";
            if (!SceneBuildUtility.CanBuildScene(title)) return;

            TmpEssentialResourcesInstaller.WarnIfMissing(title);
            JapaneseFontSetup.EnsureFontAsset();
            SceneBuildUtility.EnsureSettingsAsset();

            if (AssetDatabase.LoadAssetAtPath<GameObject>(CameraRigPrefabPath) == null)
            {
                Debug.LogError(
                    $"[{title}] {CameraRigPrefabPath} が見つかりません。" +
                    "Meta XR SDK が導入されているか確認してください。");
                return;
            }

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // NewScene の後に読み直す。持ち越したインスタンスを配線すると
            // 保存時に {fileID: 0} になる。
            var settings = AssetDatabase.LoadAssetAtPath<ExperimentSettings>(
                SceneBuildUtility.SettingsPath);
            if (settings == null)
            {
                Debug.LogError($"[{title}] {SceneBuildUtility.SettingsPath} を読み込めませんでした。");
                return;
            }

            SceneBuildUtility.ApplyCommonRenderSettings();

            // 背景は外さない。自分の運動を知覚するために必要で（§4.4）、
            // 頂点の色が背景に対して見えるか（§10-1）もここで確かめる。
            SceneBuildUtility.CreateBackgroundRoom();

            var rig = CreateOvrRig(settings, out var vertexSource, out _, out _,
                out var centerEyeAnchor);

            var selfView = new GameObject("Self Triangle (B)").AddComponent<TriangleView>();

            var hud = new GameObject("HUD").AddComponent<RecorderHud>();
            SceneBuildUtility.SetPrivateObjectField(hud, "headTransform", centerEyeAnchor);

            var presenter = new GameObject("Self Triangle Presenter")
                .AddComponent<SelfTrianglePresenter>();
            SceneBuildUtility.SetPrivateObjectField(presenter, "settings", settings);
            SceneBuildUtility.SetPrivateObjectField(presenter, "vertexSourceBehaviour", vertexSource);
            SceneBuildUtility.SetPrivateObjectField(presenter, "selfTriangleView", selfView);
            SceneBuildUtility.SetPrivateObjectField(presenter, "hud", hud);

            rig.name = "OVRCameraRig";
            SceneBuildUtility.SaveScene(scene, AppearanceScenePath);
            RegisterScene(AppearanceScenePath);

            Debug.Log(
                $"[{title}] 見え方を詰めるシーンを生成しました。\n" +
                $"  {AppearanceScenePath}\n" +
                "  相手の三角形は出ません。自分の三角形だけが常時出ます。\n" +
                "\n" +
                $"  設定: {SceneBuildUtility.SettingsPath}\n" +
                "  Play 中に変えた値がその場で反映されます（色・中点・中点三角形・\n" +
                "  球の大きさ・線の太さ・条件 C1/C2/C3）。\n" +
                "  条件は Self Triangle Presenter の Condition で切り替えます。\n" +
                "\n" +
                "  注意: 見え方確認用のシーン（Build Preview Scene）は\n" +
                "  ExperimentSettings.QuickTest を読みます。そちらにも同じ値を入れてください。");
        }

        private static void BuildExperimentScene() =>
            BuildExperimentScene(SceneBuildUtility.SettingsPath, ExperimentScenePath, null);

        /// <summary>
        /// 実験モードの実機シーンを組み立てる。
        ///
        /// 本番とプレビューで同じ経路を通す。差は与える設定アセットと刺激 ID だけで、
        /// ExperimentDriver 以下は同一のコードが走る。
        /// </summary>
        /// <param name="stimulusIds">刺激 ID。null なら StimulusCatalog の既定のまま。</param>
        private static void BuildExperimentScene(
            string settingsPath, string scenePath, string[] stimulusIds)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // NewScene の後に読み直す。持ち越したインスタンスを配線すると
            // 保存時に {fileID: 0} になる。
            var settings = AssetDatabase.LoadAssetAtPath<ExperimentSettings>(settingsPath);
            if (settings == null)
            {
                Debug.LogError($"[DeviceSceneBuilder] {settingsPath} を読み込めませんでした。");
                return;
            }

            SceneBuildUtility.ApplyCommonRenderSettings();
            SceneBuildUtility.CreateBackgroundRoom();

            var rig = CreateOvrRig(settings, out var vertexSource, out var input, out var xrRuntime,
                out var centerEyeAnchor);

            var selfView = new GameObject("Self Triangle (B)").AddComponent<TriangleView>();
            var otherView = new GameObject("Other Triangle (A, recorded)").AddComponent<TriangleView>();

            var presenter = new GameObject("Stimulus Presenter").AddComponent<StimulusPresenter>();
            SceneBuildUtility.SetPrivateObjectField(presenter, "settings", settings);
            SceneBuildUtility.SetPrivateObjectField(presenter, "otherTriangleView", otherView);

            var logger = new GameObject("Trial Logger").AddComponent<TrialLogger>();
            SceneBuildUtility.SetPrivateObjectField(logger, "settings", settings);

            var instructions = new GameObject("Instruction Loader").AddComponent<InstructionLoader>();

            var catalog = new GameObject("Stimulus Catalog").AddComponent<StimulusCatalog>();
            SceneBuildUtility.SetPrivateObjectField(catalog, "settings", settings);

            if (stimulusIds != null)
            {
                // ID をシーンに焼き込まず、設定から毎回導出させる。
                // 焼き込むと設定で変種を切り替えてもシーンを作り直すまで効かず、
                // 「切り替えたのに前のまま」になる（実際にそうなった）。
                SceneBuildUtility.SetPrivateInt(
                    catalog, "stimulusIdSource", (int)StimulusIdSource.SyntheticVariant);
                SceneBuildUtility.SetPrivateString(catalog, "syntheticIdPrefix", "qt");
            }

            var hud = new GameObject("HUD").AddComponent<RecorderHud>();
            SceneBuildUtility.SetPrivateObjectField(hud, "headTransform", centerEyeAnchor);

            var driver = new GameObject("Experiment Driver").AddComponent<ExperimentDriver>();
            SceneBuildUtility.SetPrivateObjectField(driver, "settings", settings);
            SceneBuildUtility.SetPrivateObjectField(driver, "vertexSourceBehaviour", vertexSource);
            SceneBuildUtility.SetPrivateObjectField(driver, "inputBehaviour", input);
            SceneBuildUtility.SetPrivateObjectField(driver, "recenterMonitorBehaviour", xrRuntime);
            SceneBuildUtility.SetPrivateObjectField(driver, "xrRuntimeInfoBehaviour", xrRuntime);
            SceneBuildUtility.SetPrivateObjectField(driver, "selfTriangleView", selfView);
            SceneBuildUtility.SetPrivateObjectField(driver, "stimulusPresenter", presenter);
            SceneBuildUtility.SetPrivateObjectField(driver, "trialLogger", logger);
            SceneBuildUtility.SetPrivateObjectField(driver, "instructionLoader", instructions);
            SceneBuildUtility.SetPrivateObjectField(driver, "stimulusCatalog", catalog);
            SceneBuildUtility.SetPrivateObjectField(driver, "hud", hud);

            // プレビューでは被験者 ID の接頭辞を分ける。本番のプロファイルを
            // 上書きしてしまうと、同一被験者で L が変わり条件間比較が崩れる（§5.2）。
            if (stimulusIds != null)
            {
                SceneBuildUtility.SetPrivateString(driver, "participantIdPrefix", "PV");
            }

            rig.name = "OVRCameraRig";
            SceneBuildUtility.SaveScene(scene, scenePath);
        }

        private static void BuildRecorderScene() =>
            BuildRecorderScene(SceneBuildUtility.SettingsPath, RecorderScenePath);

        /// <summary>
        /// 記録モードの実機シーンを組み立てる。
        /// 本番と見え方確認用で同じ経路を通す。差は与える設定アセットだけ。
        /// </summary>
        private static void BuildRecorderScene(string settingsPath, string scenePath)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // NewScene の後に読み直す。持ち越したインスタンスを配線すると
            // 保存時に {fileID: 0} になる。
            var settings = AssetDatabase.LoadAssetAtPath<ExperimentSettings>(settingsPath);
            if (settings == null)
            {
                Debug.LogError($"[DeviceSceneBuilder] {settingsPath} を読み込めませんでした。");
                return;
            }

            SceneBuildUtility.ApplyCommonRenderSettings();
            SceneBuildUtility.CreateBackgroundRoom();

            var rig = CreateOvrRig(settings, out var vertexSource, out var input, out var xrRuntime,
                out var centerEyeAnchor);

            var performerView = new GameObject("Performer Triangle").AddComponent<TriangleView>();

            var hud = new GameObject("HUD").AddComponent<RecorderHud>();
            SceneBuildUtility.SetPrivateObjectField(hud, "headTransform", centerEyeAnchor);

            var controller = new GameObject("Recorder Controller").AddComponent<RecorderController>();
            SceneBuildUtility.SetPrivateObjectField(controller, "settings", settings);
            SceneBuildUtility.SetPrivateObjectField(controller, "vertexSourceBehaviour", vertexSource);
            SceneBuildUtility.SetPrivateObjectField(controller, "recorderInputBehaviour", input);
            SceneBuildUtility.SetPrivateObjectField(controller, "recenterMonitorBehaviour", xrRuntime);
            SceneBuildUtility.SetPrivateObjectField(controller, "xrRuntimeInfoBehaviour", xrRuntime);
            SceneBuildUtility.SetPrivateObjectField(controller, "performerTriangleView", performerView);
            SceneBuildUtility.SetPrivateObjectField(controller, "hud", hud);

            rig.name = "OVRCameraRig";
            SceneBuildUtility.SaveScene(scene, scenePath);
        }

        /// <summary>
        /// OVRCameraRig と両手を配置し、実機用の頂点供給元・入力・ランタイム検証を作る。
        /// </summary>
        private static GameObject CreateOvrRig(
            ExperimentSettings settings, out MonoBehaviour vertexSource, out MonoBehaviour input,
            out MonoBehaviour xrRuntime, out Transform centerEyeAnchor)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CameraRigPrefabPath);
            var rig = (GameObject)PrefabUtility.InstantiatePrefab(prefab);

            // 仕様書 §1：トラッキング原点は Floor Level。
            // 眼高 h の計測（§5.1-1）が CenterEye のワールド Y に依存しているため、
            // ここが Eye Level だとキャリブレーションが成立しない。
            var manager = rig.GetComponent<OVRManager>();
            if (manager != null)
            {
                SceneBuildUtility.SetPrivateInt(manager, "_trackingOriginType", TrackingOriginFloorLevel);
            }

            centerEyeAnchor = FindDeep(rig.transform, "CenterEyeAnchor");
            var leftAnchor = FindDeep(rig.transform, "LeftHandAnchor");
            var rightAnchor = FindDeep(rig.transform, "RightHandAnchor");

            // コントローラを使う設定なら、ハンドトラッキングの部品を作らない。
            // OVRHand と OVRSkeleton は毎フレーム更新され、骨格の取得自体が
            // 負荷の大きい処理なので、置いたままにすると負荷を落とす目的を果たせない。
            bool useControllers = settings.VertexInputSource == VertexInputSource.Controllers;

            var leftHand = useControllers
                ? default
                : CreateHand(leftAnchor, "LeftHand", OvrHandTypeLeft, HandLeft);
            var rightHand = useControllers
                ? default
                : CreateHand(rightAnchor, "RightHand", OvrHandTypeRight, HandRight);

            var xrRuntimeObject = new GameObject("XR Runtime Config");
            var runtimeConfig = xrRuntimeObject.AddComponent<XrRuntimeConfig>();
            SceneBuildUtility.SetPrivateObjectField(runtimeConfig, "settings", settings);
            xrRuntime = runtimeConfig;

            var sourceObject = new GameObject("OVR Vertex Source");
            var ovrSource = sourceObject.AddComponent<OvrVertexSource>();
            SceneBuildUtility.SetPrivateObjectField(ovrSource, "settings", settings);
            SceneBuildUtility.SetPrivateObjectField(ovrSource, "centerEyeAnchor", centerEyeAnchor);
            SceneBuildUtility.SetPrivateObjectField(ovrSource, "leftHand", leftHand.hand);
            SceneBuildUtility.SetPrivateObjectField(ovrSource, "leftHandSkeleton", leftHand.skeleton);
            SceneBuildUtility.SetPrivateObjectField(ovrSource, "rightHand", rightHand.hand);
            SceneBuildUtility.SetPrivateObjectField(ovrSource, "rightHandSkeleton", rightHand.skeleton);

            // コントローラの頂点はこのアンカーから取る。OVRCameraRig が
            // OVRInput.GetLocalControllerPosition で毎フレーム更新している。
            SceneBuildUtility.SetPrivateObjectField(ovrSource, "leftControllerAnchor", leftAnchor);
            SceneBuildUtility.SetPrivateObjectField(ovrSource, "rightControllerAnchor", rightAnchor);
            vertexSource = ovrSource;

            Debug.Log(
                $"[DeviceSceneBuilder] 手の頂点の入力源: {settings.VertexInputSource}" +
                (useControllers
                    ? "（ハンドトラッキングの部品は作っていません）"
                    : "（OVRHandPrefab を配置しました）"));

            var inputObject = new GameObject("Session Input (OVR Controller)");
            input = inputObject.AddComponent<OvrRecorderInput>();

            return rig;
        }

        /// <summary>
        /// 片手ぶんの OVRHandPrefab を配置する。
        ///
        /// **手のメッシュは描画しない。** 仕様書 §4 が提示すると定めているのは
        /// 頂点球と（C3 では）辺、そして背景だけである。手が見えていると、
        /// 三角形を介さずに相手の手と自分の手を直接見比べられてしまい、
        /// 三角形提示の効果を測るという実験の目的が成立しない。
        /// 骨格データ（OVRSkeleton / OVRHand）は必要なので、描画だけを止める。
        /// </summary>
        private static (OVRHand hand, OVRSkeleton skeleton) CreateHand(
            Transform anchor, string handName, int handType, int skeletonAndMeshType)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(HandPrefabPath);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, anchor);
            instance.name = handName;

            var hand = instance.GetComponent<OVRHand>();
            var skeleton = instance.GetComponent<OVRSkeleton>();

            if (hand != null) SceneBuildUtility.SetPrivateInt(hand, "HandType", handType);
            if (skeleton != null)
            {
                SceneBuildUtility.SetPrivateInt(skeleton, "_skeletonType", skeletonAndMeshType);
            }

            var mesh = instance.GetComponent<OVRMesh>();
            if (mesh != null) SceneBuildUtility.SetPrivateInt(mesh, "_meshType", skeletonAndMeshType);

            // 描画コンポーネントを無効化する。骨格データの取得には影響しない。
            foreach (var renderer in instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                renderer.enabled = false;
            }

            var meshRenderer = instance.GetComponent<OVRMeshRenderer>();
            if (meshRenderer != null) meshRenderer.enabled = false;

            var skeletonRenderer = instance.GetComponent<OVRSkeletonRenderer>();
            if (skeletonRenderer != null) skeletonRenderer.enabled = false;

            return (hand, skeleton);
        }

        private static Transform FindDeep(Transform root, string childName)
        {
            var found = SearchDeep(root, childName);

            if (found == null)
            {
                Debug.LogError(
                    $"[DeviceSceneBuilder] {childName} が OVRCameraRig 内に見つかりません。" +
                    "Meta XR SDK のプレハブ構造が変わった可能性があります。");
            }

            return found;
        }

        /// <summary>
        /// 再帰の途中でログを出さない探索。見つからない部分木ごとにエラーを出すと、
        /// 全体としては成功していても大量のエラーが出て成否が判別できなくなる。
        /// </summary>
        private static Transform SearchDeep(Transform root, string childName)
        {
            if (root.name == childName) return root;

            foreach (Transform child in root)
            {
                var found = SearchDeep(child, childName);
                if (found != null) return found;
            }

            return null;
        }

        private static void RegisterScenes()
        {
            foreach (string path in new[] { ExperimentScenePath, RecorderScenePath })
            {
                RegisterScene(path);
            }
        }

        private static void RegisterScene(string scenePath)
        {
            var scenes = new System.Collections.Generic.List<EditorBuildSettingsScene>(
                EditorBuildSettings.scenes);

            if (scenes.Exists(s => s.path == scenePath)) return;

            scenes.Add(new EditorBuildSettingsScene(scenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }
    }
}
