using FollowingTriangle.Core;
using NUnit.Framework;
using UnityEngine;

namespace FollowingTriangle.Tests
{
    /// <summary>
    /// 合成刺激の変種。
    ///
    /// 既定の運動は両手が 0.80 m 離れており、目から見た左右の開きが約 116 度になる。
    /// Quest 3 の水平視野は約 110 度なので、静止時点で両手が視野の端かその外に来る。
    /// 2 頂点を同時に注視できないという報告と一致する。
    ///
    /// 狭い変種を用意したので、実際に狭くなっていること、
    /// 狭めたことで三角形が退化していないこと（§7.2）を確かめる。
    /// </summary>
    public class SyntheticStimulusVariantTests
    {
        /// <summary>
        /// 目から見た両手の見開き角 [度]。
        ///
        /// 手は首頂点から (±armSpan, _, armForward)、目は首頂点の neckOffsetD 上。
        ///   開き = 2 * atan( armSpan / sqrt(neckOffsetD^2 + armForward^2) )
        ///
        /// 目から手までの直線距離で割るのは誤り（左右軸に垂直な成分で割る）。
        /// 最初それを間違えて 81 度と見積もり、このテストで気づいた。
        /// </summary>
        private static float HandSeparationDegrees(SyntheticMotionParameters p)
        {
            float perpendicular = Mathf.Sqrt(
                p.neckOffsetD * p.neckOffsetD + p.armForward * p.armForward);

            return 2f * Mathf.Atan2(p.armSpan, perpendicular) * Mathf.Rad2Deg;
        }

        /// <summary>Quest 3 の水平視野 [度]（概算）。</summary>
        private const float Quest3HorizontalFovDegrees = 110f;

        [Test]
        public void NarrowHands_PutsTheHandsCloserTogether()
        {
            var wide = SyntheticMotionParameters.Default;
            var narrow = SyntheticMotionParameters.NarrowHands;

            Assert.That(narrow.armSpan, Is.LessThan(wide.armSpan));
            Assert.That(narrow.armSpan * 2f, Is.EqualTo(0.40f).Within(1e-5f),
                "両手の間隔 0.40 m");
            Assert.That(wide.armSpan * 2f, Is.EqualTo(0.80f).Within(1e-5f),
                "既定は 0.80 m");
        }

        [Test]
        public void NarrowHands_ReducesTheAngularSeparation()
        {
            float wide = HandSeparationDegrees(SyntheticMotionParameters.Default);
            float narrow = HandSeparationDegrees(SyntheticMotionParameters.NarrowHands);

            Assert.That(narrow, Is.LessThan(wide));

            // 数値が動いたら気づけるように固定する。
            Assert.That(wide, Is.EqualTo(116f).Within(2f));
            Assert.That(narrow, Is.EqualTo(55f).Within(2f));
        }

        /// <summary>
        /// 既定の運動が「同時に見られない」ことの正体。
        /// 両手が視野の外に出ているので、これは注意の問題ではなく幾何の問題。
        /// </summary>
        [Test]
        public void DefaultVariant_PutsTheHandsAtOrBeyondTheEdgeOfTheView()
        {
            Assert.That(
                HandSeparationDegrees(SyntheticMotionParameters.Default),
                Is.GreaterThan(Quest3HorizontalFovDegrees));
        }

        /// <summary>
        /// 狭い変種は視野に十分収まること。両端に余裕を持たせる。
        /// </summary>
        [Test]
        public void NarrowHands_FitsComfortablyInsideTheView()
        {
            Assert.That(
                HandSeparationDegrees(SyntheticMotionParameters.NarrowHands),
                Is.LessThan(Quest3HorizontalFovDegrees * 0.6f));
        }

        /// <summary>
        /// 横に詰めた分を前に出しているので、三角形がつぶれていないこと（§7.2 の退化）。
        /// 面積が小さくなりすぎると形状の比較が意味を失う。
        /// </summary>
        [Test]
        public void NarrowHands_DoesNotDegenerateTheTriangle()
        {
            var narrow = SyntheticMotionParameters.NarrowHands;

            // 上から見た三角形。底辺 = 両手の間隔、高さ = 前方向の距離。
            float area = 0.5f * (narrow.armSpan * 2f) * narrow.armForward;

            Assert.That(narrow.armForward, Is.GreaterThan(SyntheticMotionParameters.Default.armForward),
                "横に詰めた分を前に出している");
            Assert.That(area, Is.GreaterThan(0.05f),
                $"上から見た面積 {area:F4} m^2 が小さすぎない");
        }

        [Test]
        public void NarrowHands_KeepsTheHandMotionFromWideningTheSpread()
        {
            Assert.That(
                SyntheticMotionParameters.NarrowHands.handAmplitude,
                Is.LessThan(SyntheticMotionParameters.Default.handAmplitude));
        }

        /// <summary>
        /// 変種を変えても体格以外は同じであること。
        ///
        /// 注意：handFrequencyHz と headTranslationFrequencyHz は
        /// SyntheticRecordingGenerator が刺激ごとにずらして**上書きする**ので、
        /// プリセットの値を比べても生成される録画の速度は分からない。
        /// 速度は handFrequencyScale で変え、実際の検証は
        /// <see cref="OneHandSegmentTests"/> が生成後の録画で行う。
        /// </summary>
        [Test]
        public void NarrowHands_KeepsTheAmplitudesAndBodyUnchanged()
        {
            var wide = SyntheticMotionParameters.Default;
            var narrow = SyntheticMotionParameters.NarrowHands;

            Assert.That(narrow.headTranslationAmplitude,
                Is.EqualTo(wide.headTranslationAmplitude).Within(1e-6f));
            Assert.That(narrow.eyeHeight, Is.EqualTo(wide.eyeHeight).Within(1e-6f));
            Assert.That(narrow.neckOffsetD, Is.EqualTo(wide.neckOffsetD).Within(1e-6f));
        }

        [Test]
        public void HandFrequencyScale_IsNeutralExceptForTheOneHandVariant()
        {
            Assert.That(SyntheticMotionParameters.Default.handFrequencyScale,
                Is.EqualTo(1f).Within(1e-6f));
            Assert.That(SyntheticMotionParameters.NarrowHands.handFrequencyScale,
                Is.EqualTo(1f).Within(1e-6f));

            // 手が速すぎるという報告により半分にした。
            Assert.That(SyntheticMotionParameters.NarrowHandsOneHand.handFrequencyScale,
                Is.EqualTo(0.5f).Within(1e-6f));
        }

        // ------------------------------------------------------------------
        // 刺激 ID
        // ------------------------------------------------------------------

        [Test]
        public void DefaultVariant_KeepsTheExistingIds()
        {
            // 既存の ID と互換にしておく。生成済みの刺激が使えなくなるのを避ける。
            Assert.That(SyntheticStimulusVariant.Default.IdsFor("qt"),
                Is.EqualTo(new[] { "qt1", "qt2", "qt3" }));
        }

        [Test]
        public void NarrowVariant_UsesDistinctIds()
        {
            Assert.That(SyntheticStimulusVariant.NarrowHands.IdsFor("qt"),
                Is.EqualTo(new[] { "qtn1", "qtn2", "qtn3" }));
        }

        [Test]
        public void TheTwoVariants_NeverShareAnId()
        {
            // 同じ ID だと後から生成したほうで上書きされ、
            // どちらを見ていたのか分からなくなる。
            var wide = SyntheticStimulusVariant.Default.IdsFor("qt");
            var narrow = SyntheticStimulusVariant.NarrowHands.IdsFor("qt");

            foreach (string id in wide) Assert.That(narrow, Does.Not.Contain(id));
        }

        [Test]
        public void EachVariant_MapsToItsOwnParameters()
        {
            Assert.That(SyntheticStimulusVariant.Default.Parameters().armSpan,
                Is.EqualTo(SyntheticMotionParameters.Default.armSpan).Within(1e-6f));
            Assert.That(SyntheticStimulusVariant.NarrowHands.Parameters().armSpan,
                Is.EqualTo(SyntheticMotionParameters.NarrowHands.armSpan).Within(1e-6f));
        }
    }
}
