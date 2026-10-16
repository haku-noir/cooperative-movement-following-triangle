using FollowingTriangle.Core;
using FollowingTriangle.Runtime;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace FollowingTriangle.Tests
{
    /// <summary>
    /// 頂点球と辺の実寸。
    ///
    /// ここが守るのは「Unity の既定値のまま描かれない」という性質。
    /// 球プリミティブは scale 1 で直径 1 m、LineRenderer は enabled = true で線幅 1 m。
    /// Configure を忘れると、仕様書 §4.1 の 0.03 m の 33 倍で出て、
    /// さらに条件に関係なく辺が出る。実際にその状態で実機まで行った。
    ///
    /// 辺が意図せず出ることは見た目の問題では済まない。辺は C3 のみの要因（§4.1）で、
    /// 教示より前に見せると C1 → C2 で測ろうとしている枠組みの効果（§0.2）を
    /// 先に与えてしまう。
    /// </summary>
    public class TriangleViewTests
    {
        private ExperimentSettings settings;
        private GameObject host;
        private TriangleView view;

        [SetUp]
        public void SetUp()
        {
            settings = SettingsEditing.CreateDefault();
            host = new GameObject("TriangleView under test");
            view = host.AddComponent<TriangleView>();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(host);
            Object.DestroyImmediate(settings);
        }

        private Transform[] Spheres()
        {
            var spheres = new Transform[3];
            for (int i = 0; i < 3; i++) spheres[i] = host.transform.Find($"V{i}");
            return spheres;
        }

        private LineRenderer Edges() =>
            host.transform.Find("Edges").GetComponent<LineRenderer>();

        // ------------------------------------------------------------------
        // Configure を忘れた場合
        // ------------------------------------------------------------------

        /// <summary>
        /// Configure していない状態では何も描かれない。
        /// 黙って Unity の既定値（直径 1 m・辺あり）で描いてはならない。
        /// </summary>
        [Test]
        public void WithoutConfigure_NothingIsDrawnAtUnityDefaults()
        {
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(
                "Configure を呼ぶ前に描画しようとしました"));

            view.SetVisible(true);
            view.SetVertices(Vector3.zero, Vector3.right, Vector3.forward);

            foreach (var sphere in Spheres())
            {
                Assert.That(sphere, Is.Not.Null);
                Assert.That(sphere.localScale.x, Is.EqualTo(0f).Within(1e-6f),
                    "既定の 1 m ではなく 0 であること");
            }

            Assert.That(Edges().enabled, Is.False, "条件未設定で辺を出してはならない");
        }

        // ------------------------------------------------------------------
        // 仕様どおりの実寸（§4.1, §4.3）
        // ------------------------------------------------------------------

        [TestCase(Condition.C1)]
        [TestCase(Condition.C2)]
        [TestCase(Condition.C3)]
        public void ConfiguredSphereDiameter_MatchesSpec(Condition condition)
        {
            view.Configure(ConditionVisuals.For(condition, settings, TriangleRole.Self));
            view.SetVisible(true);

            foreach (var sphere in Spheres())
            {
                // Unity の球プリミティブは scale 1 で直径 1 m なので、
                // localScale がそのまま直径 [m] になる。
                Assert.That(sphere.localScale.x,
                    Is.EqualTo(settings.VertexSphereDiameter).Within(1e-6f));
                Assert.That(sphere.localScale.x, Is.EqualTo(0.03f).Within(1e-6f),
                    "仕様書 §4.1 の 0.03 m");
            }
        }

        [Test]
        public void ConfiguredEdgeWidth_MatchesSpec()
        {
            view.Configure(ConditionVisuals.For(Condition.C3, settings, TriangleRole.Self));
            view.SetVisible(true);

            Assert.That(Edges().widthMultiplier,
                Is.EqualTo(0.01f).Within(1e-6f), "仕様書 §4.3 の 0.01 m");
        }

        // ------------------------------------------------------------------
        // 辺の有無（§4.1）
        // ------------------------------------------------------------------

        [TestCase(Condition.C1, false)]
        [TestCase(Condition.C2, false)]
        [TestCase(Condition.C3, true)]
        public void EdgeVisibility_FollowsCondition(Condition condition, bool expectEdges)
        {
            view.Configure(ConditionVisuals.For(condition, settings, TriangleRole.Self));
            view.SetVisible(true);

            Assert.That(Edges().enabled, Is.EqualTo(expectEdges));
        }

        /// <summary>
        /// 非表示のときに Configure しても辺だけ復活させない。
        /// Configure は見え方を決めるだけで、表示状態は変えない。
        /// </summary>
        [Test]
        public void ConfigureWhileHidden_DoesNotRevealEdges()
        {
            view.Configure(ConditionVisuals.For(Condition.C1, settings, TriangleRole.Self));
            view.SetVisible(false);

            view.Configure(ConditionVisuals.For(Condition.C3, settings, TriangleRole.Self));

            Assert.That(Edges().enabled, Is.False);

            view.SetVisible(true);
            Assert.That(Edges().enabled, Is.True, "表示にすれば C3 の辺は出る");
        }

        [Test]
        public void SetVisibleFalse_HidesEverything()
        {
            view.Configure(ConditionVisuals.For(Condition.C3, settings, TriangleRole.Self));
            view.SetVisible(true);
            view.SetVisible(false);

            foreach (var sphere in Spheres())
            {
                Assert.That(sphere.gameObject.activeSelf, Is.False);
            }

            Assert.That(Edges().enabled, Is.False);
        }

        // ------------------------------------------------------------------
        // 試行前フェーズの見え方
        // ------------------------------------------------------------------

        /// <summary>
        /// 試行が始まる前（被験者番号の選択・キャリブレーション）は辺を描かない。
        ///
        /// 辺は C3 のみの要因なので、教示より前に見せると
        /// 「3 点は三角形である」という枠組みを与えてしまい、
        /// C1 → C2 の差（§0.2）が測れなくなる。
        /// </summary>
        [Test]
        public void SetupAppearance_ShowsVerticesWithoutEdges()
        {
            view.Configure(ConditionVisuals.ForSetup(settings, TriangleRole.Self));
            view.SetVisible(true);

            foreach (var sphere in Spheres())
            {
                Assert.That(sphere.gameObject.activeSelf, Is.True, "頂点は見える");
                Assert.That(sphere.localScale.x, Is.EqualTo(0.03f).Within(1e-6f));
            }

            Assert.That(Edges().enabled, Is.False, "辺は出さない");
        }

        /// <summary>
        /// 試行前の見え方は、頂点については C1 / C2 と完全に同一。
        /// 球の大きさや色が試行の開始前後で変わると、それ自体が手がかりになる。
        /// </summary>
        [Test]
        public void SetupAppearance_MatchesC1AndC2ForVertices()
        {
            var setup = ConditionVisuals.ForSetup(settings, TriangleRole.Self);
            var c1 = ConditionVisuals.For(Condition.C1, settings, TriangleRole.Self);
            var c2 = ConditionVisuals.For(Condition.C2, settings, TriangleRole.Self);

            Assert.That(setup, Is.EqualTo(c1));
            Assert.That(setup, Is.EqualTo(c2));
        }
    }
}
