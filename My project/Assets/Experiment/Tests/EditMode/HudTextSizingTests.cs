using FollowingTriangle.Core;
using NUnit.Framework;
using UnityEngine;

namespace FollowingTriangle.Tests
{
    /// <summary>
    /// HUD の文字サイズ計算。
    ///
    /// 文字が読めないと教示（§0.2）が伝わらず、C1 と C2 の差が存在しないのと
    /// 同じ状態になる。大きすぎても視野を塞いで刺激の観察を妨げる。
    /// 「何度の大きさで見せたか」を言えることは実験記録としても必要。
    ///
    /// TMP の 0.1 係数とフォントの lineHeight / pointSize 比に依存しているので、
    /// その関係をここで固定する。TMP 側が変えたらこのテストが落ちる。
    /// </summary>
    public class HudTextSizingTests
    {
        private const float Tolerance = 1e-4f;

        // ------------------------------------------------------------------
        // 視角と実寸の変換
        // ------------------------------------------------------------------

        [Test]
        public void AngularSizeToMeters_MatchesTrigonometry()
        {
            // 1.5 m 先の 1.8 度 = 2 * 1.5 * tan(0.9 度)
            float expected = 2f * 1.5f * Mathf.Tan(0.9f * Mathf.Deg2Rad);

            Assert.That(HudTextSizing.AngularSizeToMeters(1.8f, 1.5f),
                Is.EqualTo(expected).Within(Tolerance));

            // 既定値の実寸。目視確認の際の目安として固定しておく。
            Assert.That(HudTextSizing.AngularSizeToMeters(1.8f, 1.5f),
                Is.EqualTo(0.0471f).Within(5e-4f));
        }

        [Test]
        public void AngularSizeRoundTrips()
        {
            foreach (float degrees in new[] { 0.5f, 1.8f, 5f, 30f, 60f })
            {
                foreach (float distance in new[] { 0.5f, 1.5f, 3f })
                {
                    float meters = HudTextSizing.AngularSizeToMeters(degrees, distance);
                    float back = HudTextSizing.MetersToAngularSize(meters, distance);

                    Assert.That(back, Is.EqualTo(degrees).Within(1e-3f),
                        $"{degrees} 度 / {distance} m");
                }
            }
        }

        /// <summary>
        /// 視角で指定する意味そのもの：距離を変えても見た目の大きさが変わらない。
        /// world 単位で持っていると、提示距離を変えた瞬間にここが崩れる。
        /// </summary>
        [Test]
        public void SameAngularSize_LooksTheSameAtAnyDistance()
        {
            const float degrees = 1.8f;

            foreach (float distance in new[] { 0.5f, 1.0f, 1.5f, 2.5f, 4f })
            {
                float meters = HudTextSizing.AngularSizeToMeters(degrees, distance);

                Assert.That(HudTextSizing.MetersToAngularSize(meters, distance),
                    Is.EqualTo(degrees).Within(1e-3f), $"{distance} m");

                // 実寸は距離に比例して大きくなる。
                Assert.That(meters, Is.EqualTo(distance * 2f * Mathf.Tan(0.9f * Mathf.Deg2Rad))
                    .Within(Tolerance));
            }
        }

        [Test]
        public void ZeroOrNegativeDistance_DoesNotProduceNaN()
        {
            foreach (float distance in new[] { 0f, -1f })
            {
                float meters = HudTextSizing.AngularSizeToMeters(1.8f, distance);

                Assert.That(float.IsNaN(meters), Is.False);
                Assert.That(float.IsInfinity(meters), Is.False);
                Assert.That(meters, Is.GreaterThan(0f));
            }
        }

        // ------------------------------------------------------------------
        // fontSize の逆算
        // ------------------------------------------------------------------

        /// <summary>
        /// TMP の 3D テキストは、行高が fontSize * (lineHeight / pointSize) * scale * 0.1。
        /// lineHeight == pointSize の素直なフォントなら fontSize = 行高 * 10 になる。
        /// </summary>
        [Test]
        public void FontSizeForLineHeight_InvertsTmpScaling()
        {
            float fontSize = HudTextSizing.FontSizeForLineHeight(
                worldLineHeight: 0.05f, lineHeightFontUnits: 48f, pointSize: 48f, faceScale: 1f);

            Assert.That(fontSize, Is.EqualTo(0.5f).Within(Tolerance));
        }

        /// <summary>
        /// 逆算した fontSize を TMP と同じ式に戻すと、目的の行高になる。
        /// フォントの比率が 1 でない場合も含めて確認する。
        /// </summary>
        [TestCase(48f, 48f, 1f)]
        [TestCase(58f, 48f, 1f)]
        [TestCase(90f, 100f, 1f)]
        [TestCase(48f, 48f, 0.8f)]
        public void FontSizeForLineHeight_ProducesRequestedLineHeight(
            float lineHeightFontUnits, float pointSize, float faceScale)
        {
            const float target = 0.047f;

            float fontSize = HudTextSizing.FontSizeForLineHeight(
                target, lineHeightFontUnits, pointSize, faceScale);

            // TMP_Text の fontScale 計算をそのまま再現する。
            float reproduced = fontSize
                               * (lineHeightFontUnits / pointSize)
                               * faceScale
                               * HudTextSizing.NonOrthographicScale;

            Assert.That(reproduced, Is.EqualTo(target).Within(Tolerance));
        }

        [Test]
        public void BrokenFaceInfo_DoesNotProduceNaN()
        {
            foreach (var face in new[]
                     {
                         new Vector3(0f, 0f, 0f),
                         new Vector3(0f, 48f, 1f),
                         new Vector3(48f, 0f, 1f),
                         new Vector3(48f, 48f, 0f),
                         new Vector3(-1f, -1f, -1f),
                     })
            {
                float fontSize = HudTextSizing.FontSizeForLineHeight(
                    0.05f, face.x, face.y, face.z);

                Assert.That(float.IsNaN(fontSize), Is.False, face.ToString());
                Assert.That(float.IsInfinity(fontSize), Is.False, face.ToString());
                Assert.That(fontSize, Is.GreaterThan(0f), face.ToString());
            }
        }

        // ------------------------------------------------------------------
        // 修正前の値がどれだけ大きかったか
        // ------------------------------------------------------------------

        /// <summary>
        /// 以前は fontSize を 6 に固定していた。実機で過大だと報告された状態。
        ///
        /// M PLUS 1p の実測値（pointSize 48 / lineHeight 71.28）で計算すると、
        /// 行高は 0.89 m、1.5 m 先で視角 33 度になる。文字 1 つが視野の
        /// 3 分の 1 近くを占める大きさだった。
        ///
        /// 「なぜ視角指定に変えたのか」と「なぜフォントの実測値から逆算するのか」を
        /// 数値で残しておく。lineHeight == pointSize と仮定していたら 22 度と
        /// 見積もってしまい、1.5 倍外していた。
        /// </summary>
        [Test]
        public void PreviousFixedFontSize_WasFarTooLarge()
        {
            const float previousFontSize = 6f;
            const float distance = 1.5f;

            // M PLUS 1p Regular の faceInfo。
            const float pointSize = 48f;
            const float lineHeightFontUnits = 71.28f;

            float worldLineHeight = previousFontSize
                                    * (lineHeightFontUnits / pointSize)
                                    * HudTextSizing.NonOrthographicScale;
            float degrees = HudTextSizing.MetersToAngularSize(worldLineHeight, distance);

            Assert.That(worldLineHeight, Is.EqualTo(0.891f).Within(1e-3f));
            Assert.That(degrees, Is.EqualTo(33.1f).Within(0.2f));

            // 現在の既定 2.4 度との比。
            Assert.That(degrees / 2.4f, Is.GreaterThan(10f));
        }

        /// <summary>
        /// 現在の既定（行高 2.4 度）が、1.5 m 先でどれくらいの実寸になるか。
        /// 目視で大きさを詰めるときの基準として固定しておく。
        /// </summary>
        [Test]
        public void CurrentDefault_ProducesReadableSize()
        {
            const float pointSize = 48f;
            const float lineHeightFontUnits = 71.28f;
            const float distance = 1.5f;
            const float lineHeightDegrees = 2.4f;

            float worldLineHeight =
                HudTextSizing.AngularSizeToMeters(lineHeightDegrees, distance);

            Assert.That(worldLineHeight, Is.EqualTo(0.0628f).Within(5e-4f), "行高 約 6.3 cm");

            float fontSize = HudTextSizing.FontSizeForLineHeight(
                worldLineHeight, lineHeightFontUnits, pointSize, faceScale: 1f);

            // 文字そのもの（em）は行高を lineHeight 比で割った大きさ。
            float emMeters = worldLineHeight / (lineHeightFontUnits / pointSize);
            float emDegrees = HudTextSizing.MetersToAngularSize(emMeters, distance);

            Assert.That(emDegrees, Is.EqualTo(1.6f).Within(0.1f), "文字そのものは約 1.6 度");

            // 漢字が読める下限（経験的に 0.5 度程度）より十分大きいこと。
            Assert.That(emDegrees, Is.GreaterThan(1f));

            // 旧設定より一桁小さいこと。
            Assert.That(fontSize, Is.LessThan(1f));
        }
    }
}
