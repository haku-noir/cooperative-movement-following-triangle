using FollowingTriangle.Core;
using NUnit.Framework;
using UnityEngine;

namespace FollowingTriangle.Tests
{
    /// <summary>
    /// 片手だけ動かす区間を持つ合成刺激（NarrowHandsOneHand）。
    ///
    /// NarrowHands の区間 4 を「頭部は静止、右手だけ動かす」に差し替えたもの。
    /// 区間 4 を使うのは、§5.4 でそこが区間 1 と同じ「複合」の繰り返しであり
    /// 固有の運動成分を持たないため。区間を増やすと設定側の segmentCount と
    /// 録画の長さが食い違い、再生スケジュールがずれる。
    ///
    /// **区間 4 が §5.4 の定義と違う運動になる。** この変種で取った記録は
    /// 区間 4 を区間 1 と同じものとして扱えない。
    /// </summary>
    public class OneHandSegmentTests
    {
        private const float SampleRateHz = 72f;

        private ExperimentSettings settings;
        private RecordingSchedule schedule;

        [SetUp]
        public void SetUp()
        {
            settings = SettingsEditing.CreateDefault();
            schedule = RecordingSchedule.FromSettings(settings);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(settings);

        private SyntheticMotion Motion(SyntheticStimulusVariant variant) =>
            new SyntheticMotion(variant.Parameters(), schedule);

        private (float start, float duration) SegmentSpan(string segmentId)
        {
            foreach (var phase in schedule.Phases)
            {
                if (phase.Id == segmentId) return (phase.StartSeconds, phase.DurationSeconds);
            }

            Assert.Fail($"区間 {segmentId} が見つかりません");
            return (0f, 0f);
        }

        /// <summary>
        /// 区間中の手の上下の振れ幅（最大 - 最小）。静止していれば 0。
        ///
        /// 首からの相対位置の**絶対値**ではなく**振れ幅**を見る。安静時の手は
        /// 首より armDrop だけ下にあるので、絶対値だと静止していても 0 にならない。
        ///
        /// 1 点だけ見てもいけない。正弦波なのでその時刻にたまたま 0 を通ることがある。
        /// 実際、手の周波数を半分にしたら区間の中央でちょうど cos が 0 になり、
        /// 「動いていない」と誤判定した。
        /// </summary>
        private (float left, float right) HandVerticalRange(
            SyntheticStimulusVariant variant, string segmentId)
        {
            var motion = Motion(variant);
            var (start, duration) = SegmentSpan(segmentId);

            const float step = 1f / SampleRateHz;
            float leftMin = float.MaxValue, leftMax = float.MinValue;
            float rightMin = float.MaxValue, rightMax = float.MinValue;

            // 端は包絡線で振幅が落ちるので中央寄りだけを見る。
            for (float t = start + duration * 0.2f; t <= start + duration * 0.8f; t += step)
            {
                var sample = motion.Sample(t, t);

                float left = sample.v1.y - sample.v0.y;
                float right = sample.v2.y - sample.v0.y;

                leftMin = Mathf.Min(leftMin, left);
                leftMax = Mathf.Max(leftMax, left);
                rightMin = Mathf.Min(rightMin, right);
                rightMax = Mathf.Max(rightMax, right);
            }

            return (leftMax - leftMin, rightMax - rightMin);
        }

        /// <summary>区間中の首頂点の左右方向の移動量の最大値。頭部が静止していれば 0。</summary>
        private float MaxAbsNeckShift(SyntheticStimulusVariant variant, string segmentId)
        {
            var motion = Motion(variant);
            var (start, duration) = SegmentSpan(segmentId);

            const float step = 1f / SampleRateHz;
            float peak = 0f;

            for (float t = start + duration * 0.2f; t <= start + duration * 0.8f; t += step)
            {
                peak = Mathf.Max(peak, Mathf.Abs(motion.Sample(t, t).v0.x - motion.RestNeck.x));
            }

            return peak;
        }

        // ------------------------------------------------------------------
        // 区間 4：片手だけ動く
        // ------------------------------------------------------------------

        [Test]
        public void OneHandVariant_MovesOnlyTheRightHandInSegment4()
        {
            var (left, right) = HandVerticalRange(
                SyntheticStimulusVariant.NarrowHandsOneHand, "segment_4");

            Assert.That(left, Is.EqualTo(0f).Within(1e-5f), "左手は動かない");
            Assert.That(right, Is.GreaterThan(0.01f), "右手は動く");
        }

        [Test]
        public void OneHandVariant_KeepsTheHeadStillInSegment4()
        {
            Assert.That(
                MaxAbsNeckShift(SyntheticStimulusVariant.NarrowHandsOneHand, "segment_4"),
                Is.EqualTo(0f).Within(1e-5f));
        }

        /// <summary>
        /// 既定の変種では区間 4 は両手が動く（§5.4 どおりの「複合」）。
        /// 片手化が他の変種に漏れていないこと。
        /// </summary>
        [TestCase(SyntheticStimulusVariant.Default)]
        [TestCase(SyntheticStimulusVariant.NarrowHands)]
        public void OtherVariants_StillMoveBothHandsInSegment4(SyntheticStimulusVariant variant)
        {
            var (left, right) = HandVerticalRange(variant, "segment_4");

            Assert.That(left, Is.GreaterThan(0.01f), "左手も動く");
            Assert.That(right, Is.GreaterThan(0.01f), "右手も動く");
        }

        // ------------------------------------------------------------------
        // 他の区間は変えていない
        // ------------------------------------------------------------------

        /// <summary>
        /// 区間 3（手のみ）は両手のまま。区間 3 と 4 の対比が
        /// 「両手 対 片手」になることが、この変種を作った目的。
        /// </summary>
        [Test]
        public void OneHandVariant_StillMovesBothHandsInSegment3()
        {
            var (left, right) = HandVerticalRange(
                SyntheticStimulusVariant.NarrowHandsOneHand, "segment_3");

            Assert.That(left, Is.GreaterThan(0.01f));
            Assert.That(right, Is.GreaterThan(0.01f));
        }

        [Test]
        public void OneHandVariant_StillKeepsHandsStillInSegment2()
        {
            // 区間 2 は並進のみ。手は身体に対して静止している。
            var (left, right) = HandVerticalRange(
                SyntheticStimulusVariant.NarrowHandsOneHand, "segment_2");

            Assert.That(left, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(right, Is.EqualTo(0f).Within(1e-5f));
        }

        [Test]
        public void OneHandVariant_StillHoldsStillDuringBaseline()
        {
            // 基準姿勢が動くと Registration の基準が汚染される（§5.3-1）。
            var variant = SyntheticStimulusVariant.NarrowHandsOneHand;
            var (left, right) = HandVerticalRange(variant, RecordingSchedule.BaselinePhaseId);

            Assert.That(left, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(right, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(MaxAbsNeckShift(variant, RecordingSchedule.BaselinePhaseId),
                Is.EqualTo(0f).Within(1e-5f));
        }

        // ------------------------------------------------------------------
        // 幾何は NarrowHands と同一
        // ------------------------------------------------------------------

        [Test]
        public void OneHandVariant_SharesTheNarrowGeometry()
        {
            var narrow = SyntheticStimulusVariant.NarrowHands.Parameters();
            var oneHand = SyntheticStimulusVariant.NarrowHandsOneHand.Parameters();

            Assert.That(oneHand.armSpan, Is.EqualTo(narrow.armSpan).Within(1e-6f));
            Assert.That(oneHand.armForward, Is.EqualTo(narrow.armForward).Within(1e-6f));
            Assert.That(oneHand.handAmplitude, Is.EqualTo(narrow.handAmplitude).Within(1e-6f));
        }

        [Test]
        public void TheThreeVariants_HaveDistinctIds()
        {
            var ids = new System.Collections.Generic.HashSet<string>();

            foreach (SyntheticStimulusVariant variant in
                     System.Enum.GetValues(typeof(SyntheticStimulusVariant)))
            {
                foreach (string id in variant.IdsFor("qt"))
                {
                    Assert.That(ids.Add(id), Is.True, $"{id} が重複している");
                }
            }

            Assert.That(ids.Count, Is.EqualTo(9), "3 変種 x 3 本");
        }

        [Test]
        public void OneHandVariant_UsesItsOwnIds()
        {
            Assert.That(SyntheticStimulusVariant.NarrowHandsOneHand.IdsFor("qt"),
                Is.EqualTo(new[] { "qtnh1", "qtnh2", "qtnh3" }));
        }

        // ------------------------------------------------------------------
        // 手の速度
        // ------------------------------------------------------------------

        /// <summary>
        /// 手の最大速度を、生成パラメータから直接測る。
        ///
        /// プリセットの handFrequencyHz を比べても意味がない。
        /// SyntheticRecordingGenerator が刺激ごとに周波数をずらして上書きするため、
        /// 生成された録画の速度はプリセットの値とは違う。
        /// 速度は handFrequencyScale でのみ変わる。
        /// </summary>
        private float PeakHandSpeed(SyntheticStimulusVariant variant, int stimulusIndex)
        {
            var parameters = variant.Parameters();

            // 生成側が刺激ごとに周波数を上書きする。倍率はこの値に対して
            // SyntheticMotion が掛けるので、実際の速度は motion 側から取る。
            parameters.handFrequencyHz = 0.35f - 0.04f * stimulusIndex;

            var motion = new SyntheticMotion(parameters, schedule);

            // 正弦波の最大速度は 2*pi*f*A。
            return 2f * Mathf.PI * motion.EffectiveHandFrequencyHz * parameters.handAmplitude;
        }

        /// <summary>
        /// 手が速すぎるという報告により、この変種だけ速度を半分にした。
        /// 刺激 3 本すべてに同じ倍率がかかること。
        /// </summary>
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void OneHandVariant_MovesTheHandsAtHalfSpeed(int stimulusIndex)
        {
            float narrow = PeakHandSpeed(SyntheticStimulusVariant.NarrowHands, stimulusIndex);
            float oneHand = PeakHandSpeed(
                SyntheticStimulusVariant.NarrowHandsOneHand, stimulusIndex);

            Assert.That(oneHand, Is.EqualTo(narrow * 0.5f).Within(1e-5f),
                $"刺激 {stimulusIndex + 1} 本目");
        }

        /// <summary>
        /// 速度だけを落とし、可動範囲は変えていないこと。
        /// 振幅まで縮めると課題の難易度が別の意味で変わる。
        /// </summary>
        [Test]
        public void OneHandVariant_KeepsTheHandAmplitude()
        {
            Assert.That(
                SyntheticStimulusVariant.NarrowHandsOneHand.Parameters().handAmplitude,
                Is.EqualTo(SyntheticStimulusVariant.NarrowHands.Parameters().handAmplitude)
                    .Within(1e-6f));
        }

        /// <summary>
        /// 頭部の運動は遅くしていないこと。報告は手についてのものだった。
        /// </summary>
        [Test]
        public void OneHandVariant_DoesNotSlowTheHeadMotion()
        {
            var narrow = SyntheticStimulusVariant.NarrowHands.Parameters();
            var oneHand = SyntheticStimulusVariant.NarrowHandsOneHand.Parameters();

            Assert.That(oneHand.headTranslationAmplitude,
                Is.EqualTo(narrow.headTranslationAmplitude).Within(1e-6f));
            Assert.That(oneHand.headYawAmplitudeDegrees,
                Is.EqualTo(narrow.headYawAmplitudeDegrees).Within(1e-6f));
        }

        /// <summary>
        /// 倍率が 0 のまま使われても手が止まらないこと。
        ///
        /// SyntheticMotionParameters はシリアライズされるので、この項目を追加する前に
        /// 保存されたアセットでは 0 が入る。そのまま掛けると手が完全に止まり、
        /// 「なぜか手が動かない」という原因の分かりにくい不具合になる。
        /// </summary>
        [TestCase(0f)]
        [TestCase(-1f)]
        public void NonPositiveScale_IsTreatedAsNoScaling(float scale)
        {
            var parameters = SyntheticMotionParameters.NarrowHands;
            parameters.handFrequencyScale = scale;

            var motion = new SyntheticMotion(parameters, schedule);

            Assert.That(motion.EffectiveHandFrequencyHz,
                Is.EqualTo(parameters.handFrequencyHz).Within(1e-6f));
        }

        /// <summary>
        /// 生成された録画のフレーム列から実測した手の速度でも半分になっていること。
        /// 式の確認ではなく、実際に出てくるデータで確かめる。
        /// </summary>
        [Test]
        public void GeneratedRecording_ShowsTheHalvedHandSpeed()
        {
            float narrow = MeasurePeakHandSpeedInSegment3(SyntheticStimulusVariant.NarrowHands);
            float oneHand = MeasurePeakHandSpeedInSegment3(
                SyntheticStimulusVariant.NarrowHandsOneHand);

            Assert.That(oneHand, Is.GreaterThan(0f), "手は動いている");
            Assert.That(oneHand / narrow, Is.EqualTo(0.5f).Within(0.05f),
                $"実測した速度比（{oneHand:F4} / {narrow:F4} m/s）");
        }

        /// <summary>区間 3（両手が動く）で、右手の最大速度をフレーム差分から測る。</summary>
        private float MeasurePeakHandSpeedInSegment3(SyntheticStimulusVariant variant)
        {
            var motion = Motion(variant);
            float start = 0f, duration = 0f;

            foreach (var phase in schedule.Phases)
            {
                if (phase.Id != "segment_3") continue;
                start = phase.StartSeconds;
                duration = phase.DurationSeconds;
            }

            const float step = 1f / SampleRateHz;
            float peak = 0f;
            Vector3 previous = Vector3.zero;
            bool hasPrevious = false;

            // 端は包絡線で振幅が落ちるので、中央寄りだけを見る。
            for (float t = start + duration * 0.25f; t <= start + duration * 0.75f; t += step)
            {
                var sample = motion.Sample(t, t);

                // 首頂点からの相対位置で見る。身体の並進を速度に混ぜない。
                Vector3 hand = sample.v2 - sample.v0;

                if (hasPrevious) peak = Mathf.Max(peak, (hand - previous).magnitude / step);

                previous = hand;
                hasPrevious = true;
            }

            return peak;
        }

        /// <summary>
        /// 録画の全長は変種によって変わらないこと。変わると設定側の区間長と
        /// 食い違い、再生スケジュールがずれる。
        /// </summary>
        [Test]
        public void AllVariants_ProduceRecordingsOfTheSameLength()
        {
            int? expectedFrames = null;

            foreach (SyntheticStimulusVariant variant in
                     System.Enum.GetValues(typeof(SyntheticStimulusVariant)))
            {
                var file = SyntheticRecordingBuilder.Build(
                    Motion(variant), SampleRateHz, variant.IdFor("qt", 1));

                if (expectedFrames == null) expectedFrames = file.frames.Count;
                else Assert.That(file.frames.Count, Is.EqualTo(expectedFrames.Value), $"{variant}");
            }
        }
    }
}
