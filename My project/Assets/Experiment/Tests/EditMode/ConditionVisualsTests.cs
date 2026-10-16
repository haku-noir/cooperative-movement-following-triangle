using FollowingTriangle.Core;
using NUnit.Framework;
using UnityEngine;

namespace FollowingTriangle.Tests
{
    /// <summary>
    /// 「C1 と C2 は教示文以外に一切の差があってはならない」という統制条件を、
    /// レビュー時の注意ではなくテストで固定する。
    ///
    /// このテストが落ちるということは、条件が描画に影響する経路が
    /// ConditionVisuals.DrawsEdges 以外に増えたということであり、実験の妥当性が壊れている。
    /// </summary>
    public class ConditionVisualsTests
    {
        private ExperimentSettings settings;

        [SetUp]
        public void SetUp()
        {
            settings = ScriptableObject.CreateInstance<ExperimentSettings>();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(settings);
        }

        [Test]
        public void C1AndC2_ProduceIdenticalVisualConfig()
        {
            var c1 = ConditionVisuals.For(Condition.C1, settings, TriangleRole.Self);
            var c2 = ConditionVisuals.For(Condition.C2, settings, TriangleRole.Self);

            Assert.That(c2, Is.EqualTo(c1),
                $"C1 と C2 の表示が異なります。\nC1: {c1}\nC2: {c2}");
        }

        [Test]
        public void C1AndC2_DoNotDrawEdges()
        {
            Assert.That(ConditionVisuals.DrawsEdges(Condition.C1), Is.False);
            Assert.That(ConditionVisuals.DrawsEdges(Condition.C2), Is.False);
        }

        [Test]
        public void C3_DrawsEdges()
        {
            Assert.That(ConditionVisuals.DrawsEdges(Condition.C3), Is.True);
        }

        /// <summary>
        /// 条件間で変わってよいのは辺の有無だけ。球の大きさ・色・線幅は 3 条件で共通でなければならない
        /// （仕様書 §4.1, §4.2）。C3 で球が小さくなるといった差は、C2 → C3 の比較を無効にする。
        /// </summary>
        [Test]
        public void OnlyEdgeVisibilityDiffersAcrossConditions()
        {
            var c1 = ConditionVisuals.For(Condition.C1, settings, TriangleRole.Self);
            var c3 = ConditionVisuals.For(Condition.C3, settings, TriangleRole.Self);

            Assert.That(c3.vertexSphereDiameter, Is.EqualTo(c1.vertexSphereDiameter));
            Assert.That(c3.vertexColor, Is.EqualTo(c1.vertexColor));
            Assert.That(c3.edgeLineWidth, Is.EqualTo(c1.edgeLineWidth));
            Assert.That(c3.edgeColor, Is.EqualTo(c1.edgeColor));
            Assert.That(c3.drawEdges, Is.Not.EqualTo(c1.drawEdges));
        }

        /// <summary>
        /// 自他で違えられるのは色だけ。
        ///
        /// **自他の色差は仕様書 §0.3 でスコープ外（実験2の要因）、
        /// §4.2 は実験1で自他同色を求めている。** 依頼により既定で色差を付けたが、
        /// 色以外（頂点球の大きさ・線幅・辺の有無）が自他で変わる経路は作らない。
        /// §4.3 の「自他非対称にしてはならない」は辺の有無についての要求。
        /// </summary>
        [Test]
        public void SelfAndOther_DifferOnlyInColour()
        {
            foreach (Condition condition in System.Enum.GetValues(typeof(Condition)))
            {
                var forSelf = ConditionVisuals.For(condition, settings, TriangleRole.Self);
                var forOther = ConditionVisuals.For(condition, settings, TriangleRole.Other);

                Assert.That(forSelf.vertexSphereDiameter, Is.EqualTo(forOther.vertexSphereDiameter),
                    $"頂点球の大きさ (condition = {condition})");
                Assert.That(forSelf.edgeLineWidth, Is.EqualTo(forOther.edgeLineWidth),
                    $"線幅 (condition = {condition})");
                Assert.That(forSelf.drawEdges, Is.EqualTo(forOther.drawEdges),
                    $"辺の有無 (condition = {condition})");
            }
        }

        /// <summary>辺は頂点と同じ色にする（依頼どおり）。</summary>
        [Test]
        public void EdgesUseTheSameColourAsTheVertices()
        {
            foreach (var role in new[] { TriangleRole.Self, TriangleRole.Other })
            {
                var visuals = ConditionVisuals.For(Condition.C3, settings, role);

                Assert.That(visuals.edgeColor, Is.EqualTo(visuals.vertexColor), $"role = {role}");
            }
        }

        [Test]
        public void DefaultColours_AreBlackForSelfAndWhiteForOther()
        {
            var self = ConditionVisuals.For(Condition.C1, settings, TriangleRole.Self);
            var other = ConditionVisuals.For(Condition.C1, settings, TriangleRole.Other);

            Assert.That(self.vertexColor, Is.EqualTo(new Color(0f, 0f, 0f, 1f)));
            Assert.That(other.vertexColor, Is.EqualTo(new Color(0.95f, 0.95f, 0.95f, 1f)));
        }

        /// <summary>
        /// 色差を off にすれば仕様書 §4.2 どおりの自他同色に戻れること。
        /// 逸脱を取り消す道が残っていることを固定する。
        /// </summary>
        [Test]
        public void TurningOffTheColourDistinction_RestoresIdenticalAppearance()
        {
            SettingsEditing.SetPrivateBool(settings, "distinguishSelfAndOtherByColor", false);

            foreach (Condition condition in System.Enum.GetValues(typeof(Condition)))
            {
                var forSelf = ConditionVisuals.For(condition, settings, TriangleRole.Self);
                var forOther = ConditionVisuals.For(condition, settings, TriangleRole.Other);

                Assert.That(forOther, Is.EqualTo(forSelf), $"condition = {condition}");
            }
        }

        /// <summary>
        /// C1 と C2 は役割の扱いまで含めて完全に同一であること。
        /// 色差を入れたことで C1 / C2 の同一性が壊れていないかを確かめる（§0.2）。
        /// </summary>
        [Test]
        public void C1AndC2_StayIdenticalForBothRoles()
        {
            foreach (var role in new[] { TriangleRole.Self, TriangleRole.Other })
            {
                Assert.That(
                    ConditionVisuals.For(Condition.C2, settings, role),
                    Is.EqualTo(ConditionVisuals.For(Condition.C1, settings, role)),
                    $"role = {role}");
            }
        }

        [Test]
        public void DefaultSettings_MatchSpecifiedProvisionalValues()
        {
            // 仕様書 §2.2 / §4.1 / §4.3 の暫定値。パイロットで変えてよいが、
            // 既定値が黙って変わっていないことは確認しておく。
            Assert.That(settings.NeckOffsetD, Is.EqualTo(0.15f).Within(1e-6f));
            Assert.That(settings.VertexSphereDiameter, Is.EqualTo(0.03f).Within(1e-6f));
            Assert.That(settings.EdgeLineWidth, Is.EqualTo(0.01f).Within(1e-6f));
            Assert.That(settings.HandVertexBone, Is.EqualTo(HandVertexBone.MiddleMcp));
        }

        [Test]
        public void TrialDuration_MatchesSpecTable()
        {
            // 仕様書 §5.4：基準姿勢 3 s + 導入 10 s + 区間 20 s × 4 = 93 s
            Assert.That(settings.TrialDurationSeconds, Is.EqualTo(93f).Within(1e-4f));
        }

        [Test]
        public void Experiment2Parameters_AreDisabledByDefault()
        {
            // 仕様書 §0.3：実験2の要因は実装しない。既定で有効になっていてはならない。
            Assert.That(settings.Experiment2.AnyEnabled, Is.False);
        }
    }
}
