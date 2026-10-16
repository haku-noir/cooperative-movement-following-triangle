using FollowingTriangle.Core;
using FollowingTriangle.Runtime;
using NUnit.Framework;
using UnityEngine;

namespace FollowingTriangle.Tests
{
    /// <summary>
    /// 刺激 ID の決め方。
    ///
    /// 以前は ID をシーンに焼き込んでいたため、設定で刺激の変種を切り替えても
    /// シーンを作り直すまで効かず、「切り替えたのに前のまま」という状態になった。
    /// 見え方確認用のシーンでは設定から毎回導出し、Play し直すだけで切り替わること、
    /// 本番のシーンは明示した ID をそのまま使うことを固定する。
    /// </summary>
    public class StimulusIdSourceTests
    {
        private ExperimentSettings settings;
        private GameObject host;
        private StimulusCatalog catalog;

        [SetUp]
        public void SetUp()
        {
            settings = SettingsEditing.CreateDefault();
            host = new GameObject("Stimulus Catalog under test");
            catalog = host.AddComponent<StimulusCatalog>();
            catalog.SetSettings(settings);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(host);
            Object.DestroyImmediate(settings);
        }

        private void UseSyntheticVariantSource()
        {
            SettingsEditing.SetPrivateInt(
                catalog, "stimulusIdSource", (int)StimulusIdSource.SyntheticVariant);
            SettingsEditing.SetPrivateString(catalog, "syntheticIdPrefix", "qt");
        }

        // ------------------------------------------------------------------
        // 本番：明示した ID をそのまま使う
        // ------------------------------------------------------------------

        [Test]
        public void ExplicitSource_IsTheDefault_AndUsesTheDeclaredIds()
        {
            // 本番のシーンは take1 / take2 / take3 をそのまま使う。
            // 合成刺激の設定に引きずられてはいけない。
            Assert.That(catalog.EffectiveStimulusIds,
                Is.EqualTo(new[] { "take1", "take2", "take3" }));
        }

        [Test]
        public void ExplicitSource_IgnoresTheSyntheticVariantSetting()
        {
            SettingsEditing.SetPrivateInt(
                settings, "syntheticStimulusVariant", (int)SyntheticStimulusVariant.NarrowHands);

            Assert.That(catalog.EffectiveStimulusIds,
                Is.EqualTo(new[] { "take1", "take2", "take3" }));
        }

        // ------------------------------------------------------------------
        // 見え方確認：設定から導出し、シーンを触らず切り替わる
        // ------------------------------------------------------------------

        [Test]
        public void SyntheticVariantSource_FollowsTheSettingWithoutTouchingTheScene()
        {
            UseSyntheticVariantSource();

            SettingsEditing.SetPrivateInt(
                settings, "syntheticStimulusVariant", (int)SyntheticStimulusVariant.Default);
            Assert.That(catalog.EffectiveStimulusIds,
                Is.EqualTo(new[] { "qt1", "qt2", "qt3" }));

            // シーンには一切触らず、設定だけを変える。
            SettingsEditing.SetPrivateInt(
                settings, "syntheticStimulusVariant", (int)SyntheticStimulusVariant.NarrowHands);
            Assert.That(catalog.EffectiveStimulusIds,
                Is.EqualTo(new[] { "qtn1", "qtn2", "qtn3" }),
                "設定を変えたらシーンを作り直さずに切り替わること");
        }

        [Test]
        public void SyntheticVariantSource_StillReportsThreeStimuli()
        {
            UseSyntheticVariantSource();

            Assert.That(catalog.DeclaredCount, Is.EqualTo(3));
        }

        /// <summary>
        /// 設定が無い状態でも落ちないこと。シーンの配線漏れで
        /// NullReferenceException になるより、明示した ID で動くほうがよい。
        /// </summary>
        [Test]
        public void SyntheticVariantSource_WithoutSettings_FallsBackToTheDeclaredIds()
        {
            UseSyntheticVariantSource();
            catalog.SetSettings(null);

            Assert.That(catalog.EffectiveStimulusIds,
                Is.EqualTo(new[] { "take1", "take2", "take3" }));
        }
    }
}
