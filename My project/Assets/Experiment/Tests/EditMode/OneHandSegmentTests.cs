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

        /// <summary>その区間の途中の時刻。端は包絡線で振幅が 0 になるので中央を取る。</summary>
        private float MidpointOf(string segmentId)
        {
            foreach (var phase in schedule.Phases)
            {
                if (phase.Id == segmentId) return phase.StartSeconds + phase.DurationSeconds * 0.5f;
            }

            Assert.Fail($"区間 {segmentId} が見つかりません");
            return 0f;
        }

        /// <summary>首頂点から見た手の上下方向の変位。静止していれば 0。</summary>
        private static (float left, float right) HandLift(in BodyTriangleSample sample)
        {
            return (sample.v1.y - sample.v0.y, sample.v2.y - sample.v0.y);
        }

        // ------------------------------------------------------------------
        // 区間 4：片手だけ動く
        // ------------------------------------------------------------------

        [Test]
        public void OneHandVariant_MovesOnlyTheRightHandInSegment4()
        {
            var motion = Motion(SyntheticStimulusVariant.NarrowHandsOneHand);
            float t = MidpointOf("segment_4");

            var sample = motion.Sample(t, t);
            var (left, right) = HandLift(sample);

            Assert.That(left, Is.EqualTo(0f).Within(1e-5f), "左手は動かない");
            Assert.That(Mathf.Abs(right), Is.GreaterThan(0.01f), "右手は動く");
        }

        [Test]
        public void OneHandVariant_KeepsTheHeadStillInSegment4()
        {
            var motion = Motion(SyntheticStimulusVariant.NarrowHandsOneHand);
            float t = MidpointOf("segment_4");

            var sample = motion.Sample(t, t);

            // 頭部が静止していれば、首頂点は安静位置と一致する。
            Assert.That(sample.v0.x, Is.EqualTo(motion.RestNeck.x).Within(1e-5f));
            Assert.That(sample.headRotation, Is.EqualTo(Quaternion.identity));
        }

        /// <summary>
        /// 既定の変種では区間 4 は両手が動く（§5.4 どおりの「複合」）。
        /// 片手化が他の変種に漏れていないこと。
        /// </summary>
        [TestCase(SyntheticStimulusVariant.Default)]
        [TestCase(SyntheticStimulusVariant.NarrowHands)]
        public void OtherVariants_StillMoveBothHandsInSegment4(SyntheticStimulusVariant variant)
        {
            var motion = Motion(variant);
            float t = MidpointOf("segment_4");

            var (left, right) = HandLift(motion.Sample(t, t));

            Assert.That(Mathf.Abs(left), Is.GreaterThan(0.01f), "左手も動く");
            Assert.That(Mathf.Abs(right), Is.GreaterThan(0.01f), "右手も動く");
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
            var motion = Motion(SyntheticStimulusVariant.NarrowHandsOneHand);
            float t = MidpointOf("segment_3");

            var (left, right) = HandLift(motion.Sample(t, t));

            Assert.That(Mathf.Abs(left), Is.GreaterThan(0.01f));
            Assert.That(Mathf.Abs(right), Is.GreaterThan(0.01f));
        }

        [Test]
        public void OneHandVariant_StillKeepsHandsStillInSegment2()
        {
            // 区間 2 は並進のみ。手は身体に対して静止している。
            var motion = Motion(SyntheticStimulusVariant.NarrowHandsOneHand);
            float t = MidpointOf("segment_2");

            var (left, right) = HandLift(motion.Sample(t, t));

            Assert.That(left, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(right, Is.EqualTo(0f).Within(1e-5f));
        }

        [Test]
        public void OneHandVariant_StillHoldsStillDuringBaseline()
        {
            // 基準姿勢が動くと Registration の基準が汚染される（§5.3-1）。
            var motion = Motion(SyntheticStimulusVariant.NarrowHandsOneHand);
            float t = MidpointOf(RecordingSchedule.BaselinePhaseId);

            var sample = motion.Sample(t, t);
            var (left, right) = HandLift(sample);

            Assert.That(left, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(right, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(sample.v0.x, Is.EqualTo(motion.RestNeck.x).Within(1e-5f));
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
