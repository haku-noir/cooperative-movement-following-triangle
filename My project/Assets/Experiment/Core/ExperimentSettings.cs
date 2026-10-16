using System;
using UnityEngine;

namespace FollowingTriangle.Core
{
    /// <summary>手の頂点として使うボーン（仕様書 §2.3）。</summary>
    public enum HandVertexBone
    {
        /// <summary>手首（OVRSkeleton.BoneId.Hand_WristRoot 相当）。</summary>
        WristRoot = 0,

        /// <summary>中指 MCP（OVRSkeleton.BoneId.Hand_Middle1 相当）。指の開閉で動きにくいため既定。</summary>
        MiddleMcp = 1,
    }

    /// <summary>
    /// 実験の設定値を一箇所に集めた ScriptableObject。
    ///
    /// 仕様書 §9 の「パイロットで確定する事項」はすべてここに置き、コードに定数を埋め込まない。
    /// 再現性のため、ここの値は試行ごとに CSV ヘッダへ書き出される（段階4で実装）。
    /// </summary>
    [CreateAssetMenu(
        fileName = "ExperimentSettings",
        menuName = "Following Triangle/Experiment Settings",
        order = 0)]
    public class ExperimentSettings : ScriptableObject
    {
        // ------------------------------------------------------------------
        // §2 頂点定義
        // ------------------------------------------------------------------
        [Header("頂点定義 (仕様書 §2)")]
        [SerializeField]
        [Tooltip("首頂点 V0 の重力方向オフセット d [m]。暫定値 0.15、パイロットで確定する (§9)。")]
        private float neckOffsetD = 0.15f;

        [SerializeField]
        [Tooltip("手の頂点 V1 / V2 を何から取るか。\n" +
                 "Controllers: 左右コントローラの追跡原点。処理負荷が小さく、" +
                 "カメラ視野外でも追跡が続く（§7.1 の制約が緩む）。\n" +
                 "HandTracking: 中指 MCP などのボーン（仕様書 §2.3 の既定）。\n" +
                 "演者 A と被験者 B は必ず同じ入力源で測ること。")]
        private VertexInputSource vertexInputSource = VertexInputSource.Controllers;

        [SerializeField]
        [Tooltip("手の頂点に使うボーン。既定は中指 MCP（指の開閉で頂点が動きにくいため, §2.3）。\n" +
                 "Vertex Input Source が HandTracking のときだけ使われる。")]
        private HandVertexBone handVertexBone = HandVertexBone.MiddleMcp;

        [SerializeField]
        [Tooltip("コントローラ追跡原点から頂点までのオフセット [m]（コントローラ基準の局所座標）。\n" +
                 "既定は 0。追跡原点をそのまま頂点にする（§2.1 の「手首または MCP」の範囲）。\n" +
                 "中指 MCP 相当へ寄せたい場合に使うが、値は実測して決めること。")]
        private Vector3 controllerVertexOffset = Vector3.zero;

        // ------------------------------------------------------------------
        // §4 提示仕様 / §9 パイロットで確定
        // ------------------------------------------------------------------
        [Header("描画 (仕様書 §4, §9)")]
        [SerializeField]
        [Tooltip("頂点球の直径 [m]。暫定 0.03 (§4.1)。自己・相手で共通。")]
        private float vertexSphereDiameter = 0.03f;

        [SerializeField]
        [Tooltip("辺の線幅 [m]。暫定 0.01 (§4.3)。C3 でのみ使用、自己・相手で共通。")]
        private float edgeLineWidth = 0.01f;

        [SerializeField]
        [Tooltip("頂点球の色。仕様書 §10-1 が未確定のためプレースホルダ。背景との視認性は要確認。")]
        private Color vertexColor = new Color(0.95f, 0.95f, 0.95f, 1f);

        [SerializeField]
        [Tooltip("辺の色。実験1では自他同色 (§4.2)。仕様書 §10-1 が未確定のためプレースホルダ。")]
        private Color edgeColor = new Color(0.95f, 0.95f, 0.95f, 1f);

        // ------------------------------------------------------------------
        // §1 技術要件
        // ------------------------------------------------------------------
        [Header("XR ランタイム (仕様書 §1)")]
        [SerializeField]
        [Tooltip("要求するディスプレイリフレッシュレート [Hz]。起動時に設定し、実効値を検証してログに残す。")]
        private float targetDisplayFrequencyHz = 90f;

        // ------------------------------------------------------------------
        // §5.4 試行の構成
        // ------------------------------------------------------------------
        [Header("試行タイミング (仕様書 §5.4, §9)")]
        [SerializeField]
        [Tooltip("基準姿勢の保持時間 [s]。この間に Registration を行う (§5.3)。")]
        private float baselineHoldSeconds = 3f;

        [SerializeField]
        [Tooltip("導入区間の長さ [s]。解析から除外される。")]
        private float leadInSeconds = 10f;

        [SerializeField]
        [Tooltip("1 区間の長さ [s]。暫定 20 (§9)。")]
        private float segmentSeconds = 20f;

        [SerializeField]
        [Tooltip("区間数。仕様書 §5.4 では 4（複合・並進のみ・手のみ・複合）。")]
        private int segmentCount = 4;

        // ------------------------------------------------------------------
        // §3.1 / §5.1 / §5.4 記録モード
        // ------------------------------------------------------------------
        [Header("記録モード (仕様書 §3.1, §5.1, §5.4)")]
        [SerializeField]
        [Tooltip("キャリブレーションの基準姿勢保持時間 [s] (§5.1)。")]
        private float calibrationHoldSeconds = 3f;

        [SerializeField]
        [Tooltip("区間マーカーの打ち方 (§5.4)。")]
        private SegmentMarkerMode segmentMarkerMode = SegmentMarkerMode.TimeBased;

        [SerializeField]
        [Tooltip("記録中、演者 A に自分の三角形を表示する。実験モードの刺激提示とは別物。")]
        private bool showPerformerTriangle = true;

        [SerializeField]
        [Tooltip("記録中、手のトラッキング信頼度が低下したら演者 A に警告する (§7.1)。" +
                 "収録後に低信頼区間が判明するより、その場で撮り直せるほうが安全。")]
        private bool showPerformerTrackingWarning = true;

        [SerializeField]
        [Tooltip("録画 JSON を整形して出力する (§3.1 可読性優先)。" +
                 "93 s の録画で 10 MB 前後になる。off にすると 1/3 程度。")]
        private bool prettyPrintRecordingJson = true;

        [SerializeField]
        [Tooltip("録画の保存先ディレクトリ名。Application.persistentDataPath 直下 (§3.1)。")]
        private string recordingsDirectoryName = "recordings";

        [SerializeField]
        [Tooltip("試行 CSV ログの保存先ディレクトリ名。Application.persistentDataPath 直下 (§6.2)。")]
        private string logsDirectoryName = "logs";

        // ------------------------------------------------------------------
        // §5.2 / §5.3 / §7.3 再生・位置合わせ
        // ------------------------------------------------------------------
        [Header("再生と位置合わせ (仕様書 §5.2, §5.3, §7.3)")]
        [SerializeField]
        [Tooltip("Registration の推定法 (§5.3)。仕様書が解法を指定していないため選択式。" +
                 "使用した手法は試行ログのヘッダに記録される。")]
        private RegistrationMethod registrationMethod = RegistrationMethod.ThreeVertexLeastSquares;

        [SerializeField]
        [Tooltip("再生時に A の首頂点を head pose と現在の d から引き直す。" +
                 "off なら録画時の V0 をそのまま使う。録画には両方の情報が入っている。")]
        private bool recomputeNeckVertexOnPlayback = true;

        [SerializeField]
        [Tooltip("基準姿勢フェーズ中に相手三角形を表示する。" +
                 "既定は off。表示すると B が A に寄せに行き、基準姿勢が自然な姿勢でなくなって " +
                 "Registration 自体が汚染される。")]
        private bool showOtherTriangleDuringBaseline = false;

        [SerializeField]
        [Tooltip("追従中に残り時間を被験者に表示する (§10-3)。" +
                 "既定は off。残り時間が見えると注意配分が課題から時間へ移る。")]
        private bool showProgressToParticipant = false;

        // ------------------------------------------------------------------
        // 実施する条件 / 刺激の選択
        // ------------------------------------------------------------------
        [Header("実施する条件 (仕様書 §0.2, §5.5)")]
        [SerializeField]
        [Tooltip("C1 頂点のみ + 「3つの点を合わせてください」")]
        private bool useC1 = true;

        [SerializeField]
        [Tooltip("C2 頂点のみ + 「3点を三角形と見なし、その三角形を合わせてください」\n" +
                 "C1 と見え方は完全に同一で、教示文だけが違う。\n" +
                 "C1 と C2 の差が §0.2 の中心的な問い（教示＝認知的枠組みの効果）。")]
        private bool useC2 = true;

        [SerializeField]
        [Tooltip("C3 頂点 + 辺 + 「三角形を合わせてください」")]
        private bool useC3 = true;

        [Header("合成刺激の選択（見え方の確認用。本番は実機の録画を使う）")]
        [SerializeField]
        [Tooltip("どの合成刺激を使うか。\n" +
                 "Default: 両手の間隔 0.80 m（見開き約 116 度）。仕様書 §9 の暫定値どおりだが視野の外に出る。\n" +
                 "NarrowHands: 両手の間隔 0.40 m（見開き約 55 度）。2 頂点を同時に見やすい。\n" +
                 "切り替えたら Build Preview Scene を実行し直すこと。")]
        private SyntheticStimulusVariant syntheticStimulusVariant =
            SyntheticStimulusVariant.NarrowHands;

        // ------------------------------------------------------------------
        // §0.3 スコープ外
        // ------------------------------------------------------------------
        [Header("実験2の要因 (仕様書 §0.3：本実装では未実装のパラメータ枠)")]
        [SerializeField]
        private Experiment2Parameters experiment2 = new Experiment2Parameters();

        /// <summary>
        /// 実施する条件。設定の並び順ではなく C1, C2, C3 の順で返す。
        ///
        /// 条件を減らすと §5.5 の割付が成立しなくなる点に注意。
        /// 詳細は <see cref="CounterbalanceDesign"/> を参照。
        /// </summary>
        public Condition[] EnabledConditions
        {
            get
            {
                var enabled = new System.Collections.Generic.List<Condition>(3);
                if (useC1) enabled.Add(Condition.C1);
                if (useC2) enabled.Add(Condition.C2);
                if (useC3) enabled.Add(Condition.C3);
                return enabled.ToArray();
            }
        }

        /// <summary>どの合成刺激を使うか（見え方の確認用）。</summary>
        public SyntheticStimulusVariant SyntheticStimulusVariant => syntheticStimulusVariant;

        public float NeckOffsetD => neckOffsetD;
        public HandVertexBone HandVertexBone => handVertexBone;

        /// <summary>手の頂点の入力源（§2.3 からの変更点。CSV ヘッダに必ず出す）。</summary>
        public VertexInputSource VertexInputSource => vertexInputSource;

        /// <summary>コントローラ追跡原点から頂点までの局所オフセット [m]。既定 0。</summary>
        public Vector3 ControllerVertexOffset => controllerVertexOffset;
        public float VertexSphereDiameter => vertexSphereDiameter;
        public float EdgeLineWidth => edgeLineWidth;
        public Color VertexColor => vertexColor;
        public Color EdgeColor => edgeColor;
        public float TargetDisplayFrequencyHz => targetDisplayFrequencyHz;
        public float BaselineHoldSeconds => baselineHoldSeconds;
        public float LeadInSeconds => leadInSeconds;
        public float SegmentSeconds => segmentSeconds;
        public int SegmentCount => segmentCount;
        public float CalibrationHoldSeconds => calibrationHoldSeconds;
        public SegmentMarkerMode SegmentMarkerMode => segmentMarkerMode;
        public bool ShowPerformerTriangle => showPerformerTriangle;
        public bool ShowPerformerTrackingWarning => showPerformerTrackingWarning;
        public bool PrettyPrintRecordingJson => prettyPrintRecordingJson;
        public string RecordingsDirectoryName => recordingsDirectoryName;
        public string LogsDirectoryName => logsDirectoryName;
        public RegistrationMethod RegistrationMethod => registrationMethod;
        public bool RecomputeNeckVertexOnPlayback => recomputeNeckVertexOnPlayback;
        public bool ShowOtherTriangleDuringBaseline => showOtherTriangleDuringBaseline;
        public bool ShowProgressToParticipant => showProgressToParticipant;
        public Experiment2Parameters Experiment2 => experiment2;

        /// <summary>仕様書 §5.4 の 1 試行の総時間 [s]（教示フェーズは被験者ペースなので含まない）。</summary>
        public float TrialDurationSeconds =>
            baselineHoldSeconds + leadInSeconds + segmentSeconds * segmentCount;

        private void OnValidate()
        {
            neckOffsetD = Mathf.Max(0f, neckOffsetD);
            vertexSphereDiameter = Mathf.Max(0.001f, vertexSphereDiameter);
            edgeLineWidth = Mathf.Max(0.001f, edgeLineWidth);
            targetDisplayFrequencyHz = Mathf.Max(1f, targetDisplayFrequencyHz);
            baselineHoldSeconds = Mathf.Max(0f, baselineHoldSeconds);
            leadInSeconds = Mathf.Max(0f, leadInSeconds);
            segmentSeconds = Mathf.Max(0f, segmentSeconds);
            segmentCount = Mathf.Max(0, segmentCount);
            calibrationHoldSeconds = Mathf.Max(0.1f, calibrationHoldSeconds);

            if (string.IsNullOrWhiteSpace(recordingsDirectoryName))
            {
                recordingsDirectoryName = "recordings";
            }

            if (string.IsNullOrWhiteSpace(logsDirectoryName))
            {
                logsDirectoryName = "logs";
            }

            experiment2.WarnIfEnabled(name);
        }
    }

    /// <summary>
    /// 仕様書 §0.3 が実験2の要因として挙げた項目。
    /// 「パラメータとしてインスペクタに公開し、後から変更可能にしておくこと」との指示に従って
    /// 枠だけを用意してあるが、実験1の実装ではどれも参照されない。
    /// 誤って有効化したまま本番を走らせないよう、true にすると OnValidate が警告を出す。
    /// </summary>
    [Serializable]
    public class Experiment2Parameters
    {
        [Tooltip("頂点オフセット量 d を試行内で変動させる。実験1では固定値のため未実装。")]
        public bool varyNeckOffset = false;

        [Tooltip("三角形を半透明面で塗りつぶす。未実装。")]
        public bool fillTriangle = false;

        [Tooltip("自己と相手を色で区別する。実験1では自他同色 (§4.2)。未実装。")]
        public bool distinguishSelfAndOtherByColor = false;

        [Tooltip("双方向リアルタイム通信。実験1は録画再生の一方向のみ。未実装。")]
        public bool bidirectionalRealtime = false;

        [Tooltip("パススルー映像を使う。実験1は完全な VR 空間内 (§0.3, §4.4)。未実装。")]
        public bool usePassthrough = false;

        public bool AnyEnabled =>
            varyNeckOffset || fillTriangle || distinguishSelfAndOtherByColor
            || bidirectionalRealtime || usePassthrough;

        public void WarnIfEnabled(string assetName)
        {
            if (!AnyEnabled) return;

            Debug.LogWarning(
                $"[{assetName}] 実験2の要因が有効化されていますが、実験1の実装では参照されません " +
                "(仕様書 §0.3)。本番前に無効へ戻してください。");
        }
    }
}
