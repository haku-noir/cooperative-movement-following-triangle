using System;
using UnityEngine;

namespace FollowingTriangle.Core
{
    /// <summary>
    /// 合成運動のパラメータ（仕様書 §8.2）。
    /// すべて既知の値なので、ここから作った運動に対する誤差量は解析的に予測できる。
    /// </summary>
    [Serializable]
    public struct SyntheticMotionParameters
    {
        [Tooltip("床から CenterEye までの高さ [m]。")]
        public float eyeHeight;

        [Tooltip("首頂点の重力方向オフセット d [m] (§2.2)。")]
        public float neckOffsetD;

        [Tooltip("首頂点から手までの左右方向の距離 [m]。")]
        public float armSpan;

        [Tooltip("首頂点から手までの前方向の距離 [m]。真上から見て 3 点が一直線にならないために必要。")]
        public float armForward;

        [Tooltip("首頂点から手までの下方向の距離 [m]。安静時に手が首より何 m 下にあるか。\n" +
                 "0 にすると手が首と同じ高さになり、人間の姿勢ではなくなる。")]
        public float armDrop;

        [Tooltip("頭部並進の振幅 [m]。")]
        public float headTranslationAmplitude;

        [Tooltip("頭部並進の周波数 [Hz]。")]
        public float headTranslationFrequencyHz;

        [Tooltip("頭部ヨーの振幅 [度]。V0 には影響しない (§2.2)。")]
        public float headYawAmplitudeDegrees;

        [Tooltip("頭部ピッチの振幅 [度]。V0 には影響しない (§2.2)。")]
        public float headPitchAmplitudeDegrees;

        [Tooltip("手の運動の振幅 [m]。")]
        public float handAmplitude;

        [Tooltip("手の運動の周波数 [Hz]。")]
        public float handFrequencyHz;

        [Tooltip("位相のずれ [rad]。刺激どうしを別物にするために使う。")]
        public float phaseOffsetRadians;

        [Tooltip("この区間 ID では片手だけを動かす。空なら常に両手を動かす。例: segment_4")]
        public string oneHandSegmentId;

        [Tooltip("片手だけ動かす区間で、動かすのが右手か。false なら左手。")]
        public bool oneHandIsRight;

        [Tooltip("手の運動周波数にかける倍率。1 で素のまま、0.5 で速度が半分。\n" +
                 "刺激ごとに周波数をずらす処理のあとに掛けるので、3 本すべてが同じ割合で遅くなる。")]
        public float handFrequencyScale;

        /// <summary>仕様書 §9 の暫定値に沿った既定パラメータ。</summary>
        public static SyntheticMotionParameters Default => new SyntheticMotionParameters
        {
            eyeHeight = 1.60f,
            neckOffsetD = 0.15f,
            armSpan = 0.40f,
            armForward = 0.20f,

            // 実機で記録した被験者の基準姿勢では、手が首の 0.05-0.10 m 下にあった
            // （首高 / 手幅 の比で 0.18-0.30）。0 にすると三角形が水平になり、
            // 実在しない形の刺激になる。**§9 の暫定値。**
            armDrop = 0.08f,
            headTranslationAmplitude = 0.15f,
            headTranslationFrequencyHz = 0.25f,
            headYawAmplitudeDegrees = 25f,
            headPitchAmplitudeDegrees = 12f,
            handAmplitude = 0.18f,
            handFrequencyHz = 0.35f,
            phaseOffsetRadians = 0f,
            oneHandSegmentId = "",
            oneHandIsRight = true,
            handFrequencyScale = 1f,
        };

        /// <summary>
        /// 両手の間隔を狭めたパラメータ。
        ///
        /// 2 頂点を同時に注視できないという報告を受けて用意した。
        ///
        /// 開きの角度は、目から見た左右方向の見開き角で評価する。
        /// 手は首頂点から (±armSpan, _, armForward)、目は首頂点の neckOffsetD 上にあるので
        ///
        ///     開き = 2 * atan( armSpan / sqrt(neckOffsetD^2 + armForward^2) )
        ///
        /// 目から手までの直線距離で割るのではないことに注意（左右軸に垂直な成分で割る）。
        ///
        ///   Default      2 * atan(0.40 / 0.250) = 約 116 度
        ///   NarrowHands  2 * atan(0.20 / 0.381) = 約 55 度
        ///
        /// Quest 3 の水平視野は約 110 度なので、Default では静止時点で両手が視野の端か
        /// その外に来る。報告された症状と一致する。
        ///
        /// 変更点と根拠
        ///   armSpan       0.40 → 0.20  両手の間隔を 0.40 m に。開きが 116 度から 55 度へ
        ///   armForward    0.20 → 0.35  横に詰めた分を前に出し、三角形がつぶれるのを防ぐ
        ///                              （§7.2 の退化を避ける。底辺 0.40 m / 高さ 0.35 m）
        ///   handAmplitude 0.18 → 0.12  手の振れで開きが広がり戻るのを抑える
        ///
        /// **これらは暫定値である。** 仕様書 §9 は運動の振幅をパイロットで確定すると
        /// しており、ここで決めた値に測定上の根拠はない。見やすさの確認用。
        /// </summary>
        public static SyntheticMotionParameters NarrowHands
        {
            get
            {
                var parameters = Default;
                parameters.armSpan = 0.20f;
                parameters.armForward = 0.35f;
                parameters.handAmplitude = 0.12f;
                return parameters;
            }
        }

        /// <summary>
        /// <see cref="NarrowHands"/> に片手だけ動かす区間を加えたもの。
        ///
        /// 区間 4 を「頭部は静止、右手だけ動かす」に差し替える。幾何は NarrowHands と同一。
        ///
        /// 区間 4 を選んだ理由：仕様書 §5.4 の区間 4 は区間 1 と同じ「複合」の繰り返しで、
        /// 他の区間と違って固有の運動成分を持たない。ここを置き換えれば
        ///   区間1 複合（両手）
        ///   区間2 並進のみ
        ///   区間3 手のみ（両手）
        ///   区間4 手のみ（右手だけ）   ← 追加分
        /// となり、**区間 3 と 4 の対比が「両手 対 片手」になる**。
        /// 区間を増やすのではなくここを使うのは、区間数を変えると
        /// 設定側の segmentCount と録画の長さが食い違い、再生スケジュールが
        /// ずれるため（刺激と設定の区間長は一致させる必要がある）。
        ///
        /// **区間 4 が §5.4 の定義と違う運動になる。** この変種で取った記録は
        /// 区間 4 を区間 1 と同じものとして扱えない。録画メタデータに変種が残る。
        /// </summary>
        public static SyntheticMotionParameters NarrowHandsOneHand
        {
            get
            {
                var parameters = NarrowHands;
                parameters.oneHandSegmentId = "segment_4";
                parameters.oneHandIsRight = true;

                // 手が速すぎて追えないという報告により半分にした。
                // 刺激 3 本すべてに同じ倍率がかかる。
                // 振幅は変えていないので、可動範囲は同じで速度だけ落ちる
                // （正弦波の最大速度は 2*pi*f*A なので、周波数半分で速度半分）。
                // **§9 の暫定値であり、パイロットで確定する対象。**
                parameters.handFrequencyScale = 0.5f;
                return parameters;
            }
        }
    }

    /// <summary>
    /// 既知の正弦波運動（仕様書 §8.2）。
    ///
    /// 仕様書 §5.4 の区間構成をそのまま再現する。
    ///
    ///   基準姿勢  静止
    ///   導入      複合（頭部並進 + 手）
    ///   区間1     複合
    ///   区間2     並進のみ（手は身体に対して静止。身体と一緒に並進はする）
    ///   区間3     手のみ（頭部は静止）
    ///   区間4     複合
    ///
    /// 区間の切れ目で位置が飛ばないよう、各区間の運動には
    /// 両端で 0 になる包絡（sin^2）を掛けている。これにより
    /// 周波数と区間長の関係に制約を設けずに連続性が保たれる。
    ///
    /// **頭部の回転は V0 に一切影響しない。** V0 は必ず
    /// <see cref="VertexMath.NeckVertex"/> 経由で作られ、回転は渡されない（§2.2）。
    /// 合成運動でヨーとピッチを大きく振っているのは、その性質を
    /// 生成された録画でも確認できるようにするため。
    /// </summary>
    public sealed class SyntheticMotion
    {
        private readonly SyntheticMotionParameters parameters;
        private readonly RecordingSchedule schedule;

        public SyntheticMotionParameters Parameters => parameters;

        public RecordingSchedule Schedule => schedule;

        /// <summary>静止時の首頂点。スケールの基準にもなる。</summary>
        public Vector3 RestNeck => VertexMath.NeckVertex(RestHead, parameters.neckOffsetD);

        public Vector3 RestHead => new Vector3(0f, parameters.eyeHeight, 0f);

        /// <summary>静止姿勢での首-手距離。キャリブレーションの L に一致する。</summary>
        public float RestCharacteristicLength =>
            Mathf.Sqrt(parameters.armSpan * parameters.armSpan
                       + parameters.armForward * parameters.armForward
                       + parameters.armDrop * parameters.armDrop);

        public SyntheticMotion(SyntheticMotionParameters parameters, RecordingSchedule schedule)
        {
            this.parameters = parameters;
            this.schedule = schedule ?? throw new ArgumentNullException(nameof(schedule));
        }

        /// <summary>
        /// 実際に使う手の運動周波数 [Hz]。倍率を掛けたあとの値。
        ///
        /// 倍率はここで掛ける。生成側だけで掛けると、SyntheticMotion を直接使った場合に
        /// 効かない（実際にテストで検出した）。ここに置けばどの経路でも同じ速度になる。
        ///
        /// 0 以下は 1 として扱う。<see cref="SyntheticMotionParameters"/> は
        /// シリアライズされるので、この項目を追加する前に保存されたアセットでは
        /// 0 が入る。そのまま使うと手が完全に止まり、原因の分かりにくい不具合になる。
        /// </summary>
        public float EffectiveHandFrequencyHz =>
            parameters.handFrequencyHz
            * (parameters.handFrequencyScale > 0f ? parameters.handFrequencyScale : 1f);

        /// <summary>
        /// 経過時刻におけるサンプル。
        /// </summary>
        /// <param name="elapsedSeconds">録画開始からの経過時刻 [s]。</param>
        /// <param name="absoluteTimestamp">サンプルに書き込むタイムスタンプ [s]。</param>
        public BodyTriangleSample Sample(double elapsedSeconds, double absoluteTimestamp)
        {
            ResolveMotionGates(elapsedSeconds, out bool headMoves,
                out bool leftHandMoves, out bool rightHandMoves, out float tau,
                out float segmentDuration);

            float envelope = Envelope(tau, segmentDuration);

            float headPhase = 2f * Mathf.PI * parameters.headTranslationFrequencyHz * tau
                              + parameters.phaseOffsetRadians;
            float handPhase = 2f * Mathf.PI * EffectiveHandFrequencyHz * tau
                              + parameters.phaseOffsetRadians;

            float headShift = headMoves
                ? parameters.headTranslationAmplitude * Mathf.Sin(headPhase) * envelope
                : 0f;

            Vector3 head = RestHead + new Vector3(headShift, 0f, 0f);

            // 頭部の回転。V0 の算出には使わない（§2.2）。
            var headRotation = headMoves
                ? Quaternion.Euler(
                    parameters.headPitchAmplitudeDegrees * Mathf.Cos(headPhase) * envelope,
                    parameters.headYawAmplitudeDegrees * Mathf.Sin(headPhase) * envelope,
                    0f)
                : Quaternion.identity;

            Vector3 neck = VertexMath.NeckVertex(head, parameters.neckOffsetD);

            // 手は首頂点からの相対位置で決める。区間2 では相対位置が固定され、
            // 身体の並進にそのまま乗る（「手を静止させ身体だけ並進させる」）。
            //
            // 左右を別に判定する。片手だけ動かす区間では、動かさない側の
            // 相対位置が固定され、身体の並進にだけ乗る。
            float lift = parameters.handAmplitude * Mathf.Cos(handPhase) * envelope;
            float leftLift = leftHandMoves ? lift : 0f;
            float rightLift = rightHandMoves ? -lift : 0f;

            // 手は安静時に首より armDrop だけ下にある。ここを 0 にすると
            // 三角形が水平になり、実在しない姿勢の刺激になる（実際にそうなっていた）。
            // 人の基準姿勢は首の 5-10 cm 下に手が来るので、形が合わず
            // Registration の残差が首の高さのずれとして出る。
            float rest = -parameters.armDrop;

            var leftOffset = new Vector3(
                -parameters.armSpan, rest + leftLift, parameters.armForward);
            var rightOffset = new Vector3(
                parameters.armSpan, rest + rightLift, parameters.armForward);

            return new BodyTriangleSample
            {
                timestampSeconds = absoluteTimestamp,
                headPosition = head,
                headRotation = headRotation,
                v0 = neck,
                v1 = neck + leftOffset,
                v2 = neck + rightOffset,
                leftHand = new HandTrackingState
                {
                    isTracked = true, confidence = HandConfidence.High,
                },
                rightHand = new HandTrackingState
                {
                    isTracked = true, confidence = HandConfidence.High,
                },
            };
        }

        /// <summary>
        /// その時刻でどの部位が動くかを、仕様書 §5.4 の区間定義から決める。
        /// </summary>
        private void ResolveMotionGates(
            double elapsedSeconds, out bool headMoves,
            out bool leftHandMoves, out bool rightHandMoves,
            out float segmentRelativeTime, out float segmentDuration)
        {
            headMoves = false;
            leftHandMoves = false;
            rightHandMoves = false;
            segmentRelativeTime = 0f;
            segmentDuration = 1f;

            if (!schedule.TryGetPhaseAt((float)elapsedSeconds, out var phase)) return;

            segmentRelativeTime = (float)elapsedSeconds - phase.StartSeconds;
            segmentDuration = phase.DurationSeconds;

            // 片手だけ動かす区間。頭部は静止させ、指定した側の手だけ動かす。
            // 区間 ID で指定するので、どの区間を片手にするかがデータ側から明示される。
            if (!string.IsNullOrEmpty(parameters.oneHandSegmentId)
                && phase.Id == parameters.oneHandSegmentId)
            {
                leftHandMoves = !parameters.oneHandIsRight;
                rightHandMoves = parameters.oneHandIsRight;
                return;
            }

            switch (phase.Id)
            {
                case RecordingSchedule.BaselinePhaseId:
                    // 基準姿勢は静止（§5.3-1）。Registration の基準になるので動かしてはいけない。
                    break;

                case "segment_2":
                    // 並進のみ：手は身体に対して静止させ、身体だけ並進させる。
                    headMoves = true;
                    break;

                case "segment_3":
                    // 手のみ：頭部を静止させ、手だけ動かす。
                    leftHandMoves = true;
                    rightHandMoves = true;
                    break;

                default:
                    // 導入・区間1・区間4 は複合。
                    headMoves = true;
                    leftHandMoves = true;
                    rightHandMoves = true;
                    break;
            }
        }

        /// <summary>
        /// 区間の両端で 0 になる包絡。区間の切れ目で位置が飛ばないようにする。
        /// 微分も両端で 0 になるので、速度も不連続にならない。
        /// </summary>
        private static float Envelope(float tau, float duration)
        {
            if (duration <= 0f) return 0f;

            float normalized = Mathf.Clamp01(tau / duration);
            float s = Mathf.Sin(Mathf.PI * normalized);
            return s * s;
        }
    }
}
