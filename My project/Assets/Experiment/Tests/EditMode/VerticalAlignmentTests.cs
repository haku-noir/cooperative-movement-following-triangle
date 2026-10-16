using FollowingTriangle.Core;
using NUnit.Framework;
using UnityEngine;

namespace FollowingTriangle.Tests
{
    /// <summary>
    /// 身長差があるときの高さ合わせ。
    ///
    /// **実機で報告された症状のテスト。** 身長の違う人どうしだと、自分の三角形と
    /// 相手の三角形の高さがずれていた。
    ///
    /// 原因は、鉛直位置を基準姿勢の当てはめから決めていたこと。当てはめに任せると
    /// 鉛直位置が**そのときの腕の構え方**で決まるうえ、首頂点のオフセット d が
    /// 全員 0.15 m 固定（§2.2）で腕の長さだけが体格で変わるため、三角形の形が
    /// 相似にならず、一様スケールでは重ならない。残差が首の高さのずれとして出る。
    ///
    /// 眼高はキャリブレーション（§5.1）で測った身体そのものの寸法なので、
    /// 腕の構えに左右されない。これを使って鉛直方向を決める。
    /// </summary>
    public class VerticalAlignmentTests
    {
        private const float NeckOffsetD = 0.15f;

        /// <summary>
        /// 眼高 h の人の基準姿勢。手は首から span 横・forward 前・drop 下。
        /// 腕の長さは身長に比例させるが、**首頂点のオフセット d は固定**（§2.2）。
        /// この「d だけ比例しない」ことが形の違いを生む。
        /// </summary>
        private static (Triangle triangle, PerformerCalibration calibration) Person(
            float eyeHeight, float span, float forward, float drop, float x = 0f, float z = 0f)
        {
            var head = new Vector3(x, eyeHeight, z);
            var neck = new Vector3(x, eyeHeight - NeckOffsetD, z);

            var v1 = neck + new Vector3(-span, -drop, forward);
            var v2 = neck + new Vector3(span, -drop, forward);

            float length = Mathf.Sqrt(span * span + forward * forward + drop * drop);

            var calibration = new PerformerCalibration
            {
                eyeHeightMeters = eyeHeight,
                neckToLeftHandMeters = length,
                neckToRightHandMeters = length,
                characteristicLength = length,
                sampleCount = 100,
            };

            return (new Triangle(neck, v1, v2), calibration);
        }

        private static float NeckHeightError(StimulusTransform transform, Triangle a, Triangle b) =>
            transform.Apply(a.V0).y - b.V0.y;

        // ------------------------------------------------------------------
        // 症状の再現
        // ------------------------------------------------------------------

        /// <summary>
        /// 形が相似なら、当てはめでも首の高さは合う。
        ///
        /// **最初このケースで症状を再現しようとして失敗した。** 身長差があっても
        /// 三角形が相似なら一様スケールで厳密に重なるので、ずれは出ない。
        /// 症状の原因は身長差そのものではなく、**形が相似でないこと**だった。
        /// </summary>
        [Test]
        public void BaselineFit_IsAlreadyCorrectWhenTheShapesAreSimilar()
        {
            // 腕の長さを身長にきれいに比例させた 2 人。三角形は相似になる。
            var (a, calibrationA) = Person(1.75f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.266f, 0.266f, 0.0886f);

            var transform = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.FromBaselineFit,
                a, b, calibrationA, calibrationB);

            Assert.That(Mathf.Abs(NeckHeightError(transform, a, b)), Is.LessThan(0.001f));
        }

        /// <summary>
        /// 形が相似でないと、当てはめでは首の高さがずれる。これが報告された症状。
        ///
        /// 実際の人の三角形は相似にならない。首頂点のオフセット d が全員 0.15 m 固定
        /// （§2.2）で腕の長さだけが体格で変わるうえ、腕の構え方も人によって違う。
        /// 3 点最小二乗は残差を 3 頂点に配分するので、形の食い違いが首の高さに出る。
        /// </summary>
        [Test]
        public void BaselineFit_LeavesAVerticalErrorWhenTheShapesDiffer()
        {
            // B は腕を前に出して構えている。大きさではなく形が違う。
            var (a, calibrationA) = Person(1.75f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.266f, 0.40f, 0.02f);

            var transform = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.FromBaselineFit,
                a, b, calibrationA, calibrationB);

            Assert.That(Mathf.Abs(NeckHeightError(transform, a, b)), Is.GreaterThan(0.005f),
                "形が違うと当てはめでは首の高さがずれる（これが報告された症状）");
        }

        /// <summary>
        /// 首の高さで合わせれば、形が違っていても首は一致する。
        /// 食い違いは手側へ移る。
        /// </summary>
        [Test]
        public void NeckHeight_RemovesTheVerticalError()
        {
            var (a, calibrationA) = Person(1.75f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.266f, 0.40f, 0.02f);

            var transform = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.NeckHeight,
                a, b, calibrationA, calibrationB);

            Assert.That(Mathf.Abs(NeckHeightError(transform, a, b)), Is.LessThan(1e-4f),
                "首の高さはぴたりと合う");
        }

        /// <summary>
        /// A の首頂点が B の首頂点の高さにちょうど移ること。これがこの方式の定義。
        /// 形がどうであれ成り立つ。
        /// </summary>
        [TestCase(1.50f, 1.80f)]
        [TestCase(1.80f, 1.50f)]
        [TestCase(1.65f, 1.65f)]
        public void NeckHeight_MapsNeckToNeck(float heightA, float heightB)
        {
            var (a, calibrationA) = Person(heightA, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(heightB, 0.28f, 0.42f, 0.03f);

            var transform = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.NeckHeight,
                a, b, calibrationA, calibrationB);

            Assert.That(transform.Apply(a.V0).y, Is.EqualTo(b.V0.y).Within(1e-4f));
        }

        /// <summary>
        /// 首の高さの差は、そのまま身長差になる。
        /// 首頂点は頭部位置から決まる（V0 = head - d·up）ので d が打ち消し合う。
        /// 「身長差でそのまま高さをシフトする」という要求がこの形で満たされる。
        /// </summary>
        [Test]
        public void NeckHeightShift_EqualsTheHeightDifference()
        {
            const float heightA = 1.80f;
            const float heightB = 1.55f;

            var (a, calibrationA) = Person(heightA, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(heightB, 0.28f, 0.42f, 0.03f);

            var transform = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.NeckHeight,
                a, b, calibrationA, calibrationB);

            Assert.That(transform.translation.y, Is.EqualTo(heightB - heightA).Within(1e-4f));
        }

        // ------------------------------------------------------------------
        // 水平方向には触らない
        // ------------------------------------------------------------------

        [Test]
        public void VerticalAlignment_DoesNotChangeTheHorizontalFit()
        {
            var (a, calibrationA) = Person(1.75f, 0.30f, 0.30f, 0.10f, x: 0.4f, z: -0.3f);
            var (b, calibrationB) = Person(1.55f, 0.266f, 0.266f, 0.0886f, x: -0.2f, z: 0.5f);

            var fit = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.FromBaselineFit,
                a, b, calibrationA, calibrationB);
            var eye = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.NeckHeight,
                a, b, calibrationA, calibrationB);

            Assert.That(eye.translation.x, Is.EqualTo(fit.translation.x).Within(1e-5f));
            Assert.That(eye.translation.z, Is.EqualTo(fit.translation.z).Within(1e-5f));
            Assert.That(eye.yawDegrees, Is.EqualTo(fit.yawDegrees).Within(1e-4f));
            Assert.That(eye.scale, Is.EqualTo(fit.scale).Within(1e-6f));
        }

        [Test]
        public void VerticalAlignment_ChangesOnlyTheVerticalTranslation()
        {
            var (a, calibrationA) = Person(1.80f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.26f, 0.26f, 0.087f);

            var fit = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.FromBaselineFit,
                a, b, calibrationA, calibrationB);
            var eye = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.NeckHeight,
                a, b, calibrationA, calibrationB);

            Assert.That(eye.translation.y, Is.Not.EqualTo(fit.translation.y).Within(1e-4f));
        }

        // ------------------------------------------------------------------
        // 鉛直方向をスケールしない（VerticalShiftOnly）
        // ------------------------------------------------------------------

        /// <summary>
        /// 首も両手も、A の高さ関係を保ったまま同じ量だけ上下する。
        /// 「身長差に合わせてそのままシフトする」という要求がこの形で満たされる。
        /// </summary>
        [Test]
        public void VerticalShiftOnly_MovesAllThreeVerticesByTheSameAmount()
        {
            var (a, calibrationA) = Person(1.80f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.26f, 0.40f, 0.03f);

            var transform = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.VerticalShiftOnly,
                a, b, calibrationA, calibrationB);

            float shiftV0 = transform.Apply(a.V0).y - a.V0.y;
            float shiftV1 = transform.Apply(a.V1).y - a.V1.y;
            float shiftV2 = transform.Apply(a.V2).y - a.V2.y;

            Assert.That(shiftV1, Is.EqualTo(shiftV0).Within(1e-5f), "左手も同じ量だけ動く");
            Assert.That(shiftV2, Is.EqualTo(shiftV0).Within(1e-5f), "右手も同じ量だけ動く");
        }

        /// <summary>シフト量は身長差そのもの。</summary>
        [Test]
        public void VerticalShiftOnly_ShiftsByTheHeightDifference()
        {
            const float heightA = 1.80f;
            const float heightB = 1.55f;

            var (a, calibrationA) = Person(heightA, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(heightB, 0.26f, 0.40f, 0.03f);

            var transform = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.VerticalShiftOnly,
                a, b, calibrationA, calibrationB);

            Assert.That(transform.Apply(a.V0).y - a.V0.y,
                Is.EqualTo(heightB - heightA).Within(1e-4f));
        }

        /// <summary>
        /// A の上下方向の構えがそのまま残ること。
        /// 首から手までの高さの差が A のまま保たれる。
        /// </summary>
        [Test]
        public void VerticalShiftOnly_PreservesTheVerticalShapeOfA()
        {
            var (a, calibrationA) = Person(1.80f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.26f, 0.40f, 0.03f);

            var transform = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.VerticalShiftOnly,
                a, b, calibrationA, calibrationB);

            float before = a.V0.y - a.V1.y;
            float after = transform.Apply(a.V0).y - transform.Apply(a.V1).y;

            Assert.That(after, Is.EqualTo(before).Within(1e-5f));
        }

        /// <summary>
        /// NeckHeight では手の高さにスケールが掛かる。2 方式の違いはここだけ。
        /// </summary>
        [Test]
        public void NeckHeight_ScalesTheHandHeightWhileVerticalShiftOnlyDoesNot()
        {
            var (a, calibrationA) = Person(1.80f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.26f, 0.40f, 0.03f);

            var scaled = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.NeckHeight,
                a, b, calibrationA, calibrationB);
            var shifted = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.VerticalShiftOnly,
                a, b, calibrationA, calibrationB);

            // 首はどちらも同じ高さに来る。
            Assert.That(shifted.Apply(a.V0).y, Is.EqualTo(scaled.Apply(a.V0).y).Within(1e-5f));

            // 手の高さは違う。スケールが 1 でない限り一致しない。
            Assert.That(scaled.scale, Is.Not.EqualTo(1f).Within(0.01f), "前提: スケールが 1 でない");
            Assert.That(shifted.Apply(a.V1).y,
                Is.Not.EqualTo(scaled.Apply(a.V1).y).Within(1e-3f));
        }

        /// <summary>
        /// 水平方向にはどの方式でもスケールが掛かる。鉛直だけの違いに留めている。
        /// </summary>
        [Test]
        public void VerticalShiftOnly_StillScalesHorizontally()
        {
            var (a, calibrationA) = Person(1.80f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.26f, 0.40f, 0.03f);

            var transform = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.VerticalShiftOnly,
                a, b, calibrationA, calibrationB);

            // 両手の間隔は水平方向なのでスケールされる。
            float before = Vector3.Distance(a.V1, a.V2);
            float after = Vector3.Distance(transform.Apply(a.V1), transform.Apply(a.V2));

            Assert.That(after, Is.EqualTo(before * transform.scale).Within(1e-4f));
        }

        [Test]
        public void ScaleVerticalFlag_RecordsWhichWayWasUsed()
        {
            var (a, calibrationA) = Person(1.80f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.26f, 0.40f, 0.03f);

            foreach (var (alignment, expected) in new[]
                     {
                         (VerticalAlignment.FromBaselineFit, true),
                         (VerticalAlignment.NeckHeight, true),
                         (VerticalAlignment.VerticalShiftOnly, false),
                     })
            {
                var transform = Registration.Solve(
                    RegistrationMethod.ThreeVertexLeastSquares, alignment,
                    a, b, calibrationA, calibrationB);

                Assert.That(transform.scaleVertical, Is.EqualTo(expected), $"{alignment}");
            }
        }

        /// <summary>Identity は鉛直方向もスケールする側（従来どおり）。</summary>
        [Test]
        public void Identity_ScalesVertically()
        {
            Assert.That(StimulusTransform.Identity.scaleVertical, Is.True);
        }

        // ------------------------------------------------------------------
        // スケールなし + 縦シフト（体格正規化を切る）
        // ------------------------------------------------------------------

        private static StimulusTransform SolveNoScale(
            Triangle a, Triangle b, PerformerCalibration ca, PerformerCalibration cb) =>
            Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.VerticalShiftOnly,
                BodySizeNormalization.None, a, b, ca, cb);

        [Test]
        public void NoNormalization_LeavesTheScaleAtOne()
        {
            var (a, calibrationA) = Person(1.80f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.26f, 0.40f, 0.03f);

            Assert.That(SolveNoScale(a, b, calibrationA, calibrationB).scale,
                Is.EqualTo(1f).Within(1e-6f));
        }

        /// <summary>
        /// A の三角形がそのままの形・大きさで出ること。
        /// 辺の長さが 3 本とも変わらない = 合同。
        /// </summary>
        [Test]
        public void NoNormalization_PreservesTheTriangleExactly()
        {
            var (a, calibrationA) = Person(1.80f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.26f, 0.40f, 0.03f);

            var transform = SolveNoScale(a, b, calibrationA, calibrationB);

            var moved = new Triangle(
                transform.Apply(a.V0), transform.Apply(a.V1), transform.Apply(a.V2));

            Assert.That(Vector3.Distance(moved.V0, moved.V1),
                Is.EqualTo(Vector3.Distance(a.V0, a.V1)).Within(1e-4f));
            Assert.That(Vector3.Distance(moved.V1, moved.V2),
                Is.EqualTo(Vector3.Distance(a.V1, a.V2)).Within(1e-4f));
            Assert.That(Vector3.Distance(moved.V2, moved.V0),
                Is.EqualTo(Vector3.Distance(a.V2, a.V0)).Within(1e-4f));
        }

        /// <summary>高さは身長差ぶんだけ動くこと。これが要求そのもの。</summary>
        [Test]
        public void NoNormalization_ShiftsByTheHeightDifference()
        {
            const float heightA = 1.80f;
            const float heightB = 1.55f;

            var (a, calibrationA) = Person(heightA, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(heightB, 0.26f, 0.40f, 0.03f);

            var transform = SolveNoScale(a, b, calibrationA, calibrationB);

            foreach (var v in new[] { a.V0, a.V1, a.V2 })
            {
                Assert.That(transform.Apply(v).y - v.y,
                    Is.EqualTo(heightB - heightA).Within(1e-4f));
            }
        }

        /// <summary>
        /// スケールが 1 なので、鉛直方向をスケールするかどうかで結果が変わらないこと。
        /// 2 つの設定が独立していることの確認。
        /// </summary>
        [Test]
        public void WithoutNormalization_TheTwoNeckAlignmentsAgree()
        {
            var (a, calibrationA) = Person(1.80f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.26f, 0.40f, 0.03f);

            var shift = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.VerticalShiftOnly,
                BodySizeNormalization.None, a, b, calibrationA, calibrationB);
            var neck = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.NeckHeight,
                BodySizeNormalization.None, a, b, calibrationA, calibrationB);

            foreach (var v in new[] { a.V0, a.V1, a.V2 })
            {
                Assert.That(shift.Apply(v).y, Is.EqualTo(neck.Apply(v).y).Within(1e-5f));
            }
        }

        /// <summary>
        /// 体格正規化を入れれば従来どおりスケールが掛かること。
        /// 切り替えが効いていることの確認。
        /// </summary>
        [Test]
        public void NormalizationCanStillBeApplied()
        {
            var (a, calibrationA) = Person(1.80f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.26f, 0.40f, 0.03f);

            var applied = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.VerticalShiftOnly,
                BodySizeNormalization.Apply, a, b, calibrationA, calibrationB);

            Assert.That(applied.scale, Is.Not.EqualTo(1f).Within(0.01f));
        }

        [Test]
        public void Settings_DefaultToNoNormalization()
        {
            var settings = SettingsEditing.CreateDefault();

            try
            {
                Assert.That(settings.BodySizeNormalization,
                    Is.EqualTo(BodySizeNormalization.None));
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        /// <summary>
        /// 引数 6 つの古い呼び出しは、従来どおり体格正規化を適用すること。
        /// 既存の呼び出し元の挙動を黙って変えない。
        /// </summary>
        [Test]
        public void LegacyOverload_StillAppliesNormalization()
        {
            var (a, calibrationA) = Person(1.80f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.26f, 0.40f, 0.03f);

            var legacy = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.VerticalShiftOnly,
                a, b, calibrationA, calibrationB);

            Assert.That(legacy.scale, Is.Not.EqualTo(1f).Within(0.01f));
        }

        // ------------------------------------------------------------------
        // 退避の経路
        // ------------------------------------------------------------------

        /// <summary>
        /// キャリブレーションが欠けていても首の高さ合わせは成り立つこと。
        ///
        /// 首の高さは基準姿勢の三角形そのものから取るので、眼高の記録が無い録画でも
        /// 使える。眼高を使う実装にしていたときは、ここが 0 だと三角形が床の下へ
        /// 飛ぶ危険があった。
        /// </summary>
        [Test]
        public void MissingCalibration_StillAlignsTheNeckHeight()
        {
            var (a, _) = Person(1.75f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.266f, 0.266f, 0.0886f);

            var invalid = new PerformerCalibration
            {
                eyeHeightMeters = 0f,
                characteristicLength = 0.42f,
                neckToLeftHandMeters = 0.42f,
                neckToRightHandMeters = 0.42f,
                sampleCount = 100,
            };

            var transform = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.NeckHeight,
                a, b, invalid, calibrationB);

            Assert.That(transform.Apply(a.V0).y, Is.EqualTo(b.V0.y).Within(1e-4f));
        }

        /// <summary>
        /// 引数 4 つの古い呼び出しは、従来どおり当てはめで解くこと。
        /// 既存の呼び出し元の挙動を黙って変えない。
        /// </summary>
        [Test]
        public void LegacyOverload_StillUsesTheBaselineFit()
        {
            var (a, calibrationA) = Person(1.75f, 0.30f, 0.30f, 0.10f);
            var (b, calibrationB) = Person(1.55f, 0.266f, 0.266f, 0.0886f);

            var legacy = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, a, b, calibrationA, calibrationB);
            var explicitFit = Registration.Solve(
                RegistrationMethod.ThreeVertexLeastSquares, VerticalAlignment.FromBaselineFit,
                a, b, calibrationA, calibrationB);

            Assert.That(legacy.translation, Is.EqualTo(explicitFit.translation));
        }

        // ------------------------------------------------------------------
        // 既定値
        // ------------------------------------------------------------------

        [Test]
        public void Settings_DefaultToVerticalShiftOnly()
        {
            var settings = SettingsEditing.CreateDefault();

            try
            {
                Assert.That(settings.VerticalAlignment,
                    Is.EqualTo(VerticalAlignment.VerticalShiftOnly));
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }
    }
}
