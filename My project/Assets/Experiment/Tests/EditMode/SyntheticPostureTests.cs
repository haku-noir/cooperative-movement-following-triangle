using FollowingTriangle.Core;
using NUnit.Framework;
using UnityEngine;

namespace FollowingTriangle.Tests
{
    /// <summary>
    /// 合成刺激の基準姿勢が、人の姿勢として成り立っているか。
    ///
    /// **実機のデータから見つかった不具合のテスト。** 合成刺激は安静時に手が首と
    /// まったく同じ高さにあり、三角形が水平だった（首高 / 手幅 の比が 0.000）。
    /// 実際の被験者は手が首の 0.05-0.10 m 下にある（比 0.18-0.30）。
    ///
    /// 形が違う三角形どうしは、一様スケール + ヨー + 平行移動では重ならない。
    /// その食い違いが Registration の残差として残り、**首の高さのずれ**として
    /// 画面に出ていた（V0 の Y 差が系統的に出る一方、V1 / V2 はほぼ 0 だった）。
    /// </summary>
    public class SyntheticPostureTests
    {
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

        /// <summary>基準姿勢の中央でのサンプル。基準姿勢は静止しているのでどこでもよい。</summary>
        private BodyTriangleSample BaselineSample(SyntheticStimulusVariant variant)
        {
            var motion = new SyntheticMotion(variant.Parameters(), schedule);

            foreach (var phase in schedule.Phases)
            {
                if (phase.Id != RecordingSchedule.BaselinePhaseId) continue;
                float t = phase.StartSeconds + phase.DurationSeconds * 0.5f;
                return motion.Sample(t, t);
            }

            Assert.Fail("基準姿勢が見つかりません");
            return default;
        }

        /// <summary>手の中点から見た首の高さ ÷ 両手の間隔。三角形の「立ち方」。</summary>
        private static float NeckHeightRatio(in BodyTriangleSample sample)
        {
            float width = Vector3.Distance(sample.v1, sample.v2);
            float height = sample.v0.y - (sample.v1.y + sample.v2.y) * 0.5f;

            return width > 0f ? height / width : float.NaN;
        }

        [TestCase(SyntheticStimulusVariant.Default)]
        [TestCase(SyntheticStimulusVariant.NarrowHands)]
        [TestCase(SyntheticStimulusVariant.NarrowHandsOneHand)]
        public void BaselineHands_SitBelowTheNeck(SyntheticStimulusVariant variant)
        {
            var sample = BaselineSample(variant);

            Assert.That(sample.v1.y, Is.LessThan(sample.v0.y), "左手は首より下");
            Assert.That(sample.v2.y, Is.LessThan(sample.v0.y), "右手は首より下");
        }

        /// <summary>
        /// 首の立ち方が、実測した被験者の範囲に入っていること。
        ///
        /// 実機で記録した基準姿勢の比は 0.18-0.30 だった。合成刺激がこの範囲から
        /// 外れていると、形の違いが Registration の残差として出てしまう。
        /// </summary>
        [TestCase(SyntheticStimulusVariant.Default)]
        [TestCase(SyntheticStimulusVariant.NarrowHands)]
        [TestCase(SyntheticStimulusVariant.NarrowHandsOneHand)]
        public void BaselineShape_IsWithinTheRangeMeasuredFromRealParticipants(
            SyntheticStimulusVariant variant)
        {
            float ratio = NeckHeightRatio(BaselineSample(variant));

            Assert.That(ratio, Is.GreaterThan(0.10f),
                $"三角形が水平に近すぎる（比 {ratio:F3}）。人の姿勢になっていない");
            Assert.That(ratio, Is.LessThan(0.60f),
                $"三角形が立ちすぎている（比 {ratio:F3}）");
        }

        /// <summary>
        /// 水平な三角形に戻ったら気づけるようにする。これが元の不具合そのもの。
        /// </summary>
        [Test]
        public void ZeroArmDrop_WouldMakeTheTriangleFlat()
        {
            var parameters = SyntheticMotionParameters.Default;
            parameters.armDrop = 0f;

            var motion = new SyntheticMotion(parameters, schedule);
            float t = schedule.Phases[0].DurationSeconds * 0.5f;

            Assert.That(NeckHeightRatio(motion.Sample(t, t)), Is.EqualTo(0f).Within(1e-5f),
                "armDrop が 0 だと三角形が水平になる");
        }

        /// <summary>
        /// 体格指標 L は首から手までの距離。下方向の成分も含める。
        /// 含め忘れると L が実際より小さく出て、体格正規化のスケールがずれる。
        /// </summary>
        [Test]
        public void CharacteristicLength_IncludesTheDownwardComponent()
        {
            var parameters = SyntheticMotionParameters.Default;
            var motion = new SyntheticMotion(parameters, schedule);

            float expected = Mathf.Sqrt(
                parameters.armSpan * parameters.armSpan
                + parameters.armForward * parameters.armForward
                + parameters.armDrop * parameters.armDrop);

            Assert.That(motion.RestCharacteristicLength, Is.EqualTo(expected).Within(1e-6f));

            // 実際の首から手までの距離と一致すること。
            var sample = BaselineSample(SyntheticStimulusVariant.Default);
            Assert.That(Vector3.Distance(sample.v0, sample.v1),
                Is.EqualTo(expected).Within(1e-4f));
        }

        /// <summary>
        /// 基準姿勢では左右の手が同じ高さにあること。
        /// 運動中は逆位相で上下するが、基準姿勢は静止している（§5.3-1）。
        /// </summary>
        [Test]
        public void BaselineHands_AreLevelWithEachOther()
        {
            var sample = BaselineSample(SyntheticStimulusVariant.Default);

            Assert.That(sample.v1.y, Is.EqualTo(sample.v2.y).Within(1e-5f));
        }
    }
}
