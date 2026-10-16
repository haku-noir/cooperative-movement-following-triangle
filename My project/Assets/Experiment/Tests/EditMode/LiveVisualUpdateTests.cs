using FollowingTriangle.Core;
using NUnit.Framework;
using UnityEngine;

namespace FollowingTriangle.Tests
{
    /// <summary>
    /// 設定を変えたら見え方がその場で変わること。
    ///
    /// 見え方を詰めるシーン（AppearanceDevice）は、毎フレーム
    /// <see cref="ConditionVisuals.For"/> を作り直して前回と比べ、違っていたら
    /// 描画に反映する。つまり **変更を検出できるかどうかは
    /// <see cref="TriangleVisualConfig.Equals"/> が全項目を見ているかに依存する。**
    ///
    /// 項目を足したときに Equals へ足し忘れると、その設定だけ無言で反映されなくなる。
    /// 「なぜか色だけ変わらない」という形でしか表に出ず、原因が分かりにくい。
    /// ここで全項目を 1 つずつ確かめておく。
    /// </summary>
    public class LiveVisualUpdateTests
    {
        private ExperimentSettings settings;

        [SetUp]
        public void SetUp() => settings = SettingsEditing.CreateDefault();

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(settings);

        private TriangleVisualConfig Current(TriangleRole role = TriangleRole.Self) =>
            ConditionVisuals.For(Condition.C1, settings, role);

        private void AssertChangeIsDetected(string description, System.Action change)
        {
            var before = Current();
            change();
            var after = Current();

            Assert.That(after, Is.Not.EqualTo(before),
                $"{description} を変えても設定が同じだと判定されている。"
                + "TriangleVisualConfig.Equals に項目が足りない。");
        }

        // ------------------------------------------------------------------
        // 各項目を変えたら検出されること
        // ------------------------------------------------------------------

        [Test]
        public void VertexSphereDiameter_IsDetected() =>
            AssertChangeIsDetected("頂点球の直径",
                () => SettingsEditing.SetFloat(settings, "vertexSphereDiameter", 0.05f));

        [Test]
        public void EdgeLineWidth_IsDetected() =>
            AssertChangeIsDetected("辺の線幅",
                () => SettingsEditing.SetFloat(settings, "edgeLineWidth", 0.03f));

        [Test]
        public void SelfColour_IsDetected() =>
            AssertChangeIsDetected("自分の色", () =>
                SettingsEditing.SetPrivateColor(settings, "selfColor", Color.red));

        [Test]
        public void OtherColour_IsDetected()
        {
            var before = Current(TriangleRole.Other);
            SettingsEditing.SetPrivateColor(settings, "otherColor", Color.blue);

            Assert.That(Current(TriangleRole.Other), Is.Not.EqualTo(before));
        }

        [Test]
        public void ColourDistinctionToggle_IsDetected() =>
            AssertChangeIsDetected("自他の色差", () =>
                SettingsEditing.SetPrivateBool(settings, "distinguishSelfAndOtherByColor", false));

        [Test]
        public void MidpointToggle_IsDetected() =>
            AssertChangeIsDetected("中点の表示", () =>
                SettingsEditing.SetPrivateBool(settings, "showMidpointsSelf", true));

        /// <summary>
        /// 中点三角形は C3 でのみ描かれるので、検出も C3 で確かめる。
        /// C1 で見ると設定を変えても描画は変わらない（それが正しい）。
        /// </summary>
        [Test]
        public void MedialTriangleToggle_IsDetected()
        {
            var before = ConditionVisuals.For(Condition.C3, settings, TriangleRole.Self);
            SettingsEditing.SetPrivateBool(settings, "showMedialTriangleSelf", true);
            var after = ConditionVisuals.For(Condition.C3, settings, TriangleRole.Self);

            Assert.That(after, Is.Not.EqualTo(before),
                "中点三角形の表示 を変えても設定が同じだと判定されている。"
                + "TriangleVisualConfig.Equals に項目が足りない。");
        }

        /// <summary>
        /// C1 / C2 では中点三角形の設定を変えても描画は変わらない。
        /// 変わってしまうと C1 に「三角形という枠組み」が入る（§0.2）。
        /// </summary>
        [TestCase(Condition.C1)]
        [TestCase(Condition.C2)]
        public void MedialTriangleToggle_ChangesNothingInC1AndC2(Condition condition)
        {
            var before = ConditionVisuals.For(condition, settings, TriangleRole.Self);
            SettingsEditing.SetPrivateBool(settings, "showMedialTriangleSelf", true);

            Assert.That(ConditionVisuals.For(condition, settings, TriangleRole.Self),
                Is.EqualTo(before));
        }

        [Test]
        public void MidpointSphereDiameter_IsDetected() =>
            AssertChangeIsDetected("中点球の直径",
                () => SettingsEditing.SetFloat(settings, "midpointSphereDiameter", 0.04f));

        [Test]
        public void MedialLineWidth_IsDetected() =>
            AssertChangeIsDetected("中点三角形の線幅",
                () => SettingsEditing.SetFloat(settings, "medialLineWidth", 0.02f));

        [Test]
        public void MedialLineStyle_IsDetected() =>
            AssertChangeIsDetected("点線か実線か", () =>
                SettingsEditing.SetEnum(settings, "medialLineStyle", (int)MedialLineStyle.Solid));

        [Test]
        public void MedialDashLength_IsDetected() =>
            AssertChangeIsDetected("点線の線の長さ",
                () => SettingsEditing.SetFloat(settings, "medialDashLength", 0.05f));

        [Test]
        public void MedialGapLength_IsDetected() =>
            AssertChangeIsDetected("点線の隙間の長さ",
                () => SettingsEditing.SetFloat(settings, "medialGapLength", 0.05f));

        [Test]
        public void ConditionChange_IsDetected()
        {
            // 条件で変わってよいのは辺の有無だけ。C1 -> C3 で検出されること。
            Assert.That(
                ConditionVisuals.For(Condition.C3, settings, TriangleRole.Self),
                Is.Not.EqualTo(ConditionVisuals.For(Condition.C1, settings, TriangleRole.Self)));
        }

        // ------------------------------------------------------------------
        // 変えていなければ検出されないこと（毎フレーム再設定しない）
        // ------------------------------------------------------------------

        /// <summary>
        /// 何も変えなければ等しいと判定されること。ここが壊れると毎フレーム
        /// Configure が走り、マテリアルと LineRenderer を作り直し続ける。
        /// </summary>
        [Test]
        public void NoChange_IsNotDetected()
        {
            Assert.That(Current(), Is.EqualTo(Current()));
        }

        /// <summary>
        /// C1 と C2 は等しいと判定されること。等しくないと、条件を切り替えた
        /// つもりがないのに再設定が走る。
        /// </summary>
        [Test]
        public void C1AndC2_AreNotDetectedAsAChange()
        {
            Assert.That(
                ConditionVisuals.For(Condition.C2, settings, TriangleRole.Self),
                Is.EqualTo(ConditionVisuals.For(Condition.C1, settings, TriangleRole.Self)));
        }
    }
}
