using System.Collections.Generic;
using FollowingTriangle.Core;
using NUnit.Framework;
using UnityEngine;

namespace FollowingTriangle.Tests
{
    /// <summary>
    /// 各辺の中点と、それを結ぶ中点三角形（トライフォースの内側）。
    ///
    /// **仕様書 §4 は頂点と辺しか定義していない。** これは表示要素の追加であり、
    /// 実験 1 の刺激仕様からの逸脱にあたる。既定は off。
    ///
    /// 中点三角形が「上下反転・半分の大きさ」になるのは幾何の性質であって
    /// パラメータではない。そのことをここで固定する。
    /// </summary>
    public class MedialTriangleTests
    {
        private static readonly Vector3 V0 = new Vector3(0f, 1.45f, 0f);
        private static readonly Vector3 V1 = new Vector3(-0.20f, 1.30f, 0.35f);
        private static readonly Vector3 V2 = new Vector3(0.20f, 1.30f, 0.35f);

        // ------------------------------------------------------------------
        // 幾何
        // ------------------------------------------------------------------

        [Test]
        public void Midpoints_AreTheMidpointsOfEachEdge()
        {
            MedialTriangle.Midpoints(V0, V1, V2, out var m01, out var m12, out var m20);

            Assert.That(m01, Is.EqualTo((V0 + V1) * 0.5f));
            Assert.That(m12, Is.EqualTo((V1 + V2) * 0.5f));
            Assert.That(m20, Is.EqualTo((V2 + V0) * 0.5f));
        }

        /// <summary>中点三角形の各辺は、元の三角形の対応する辺のちょうど半分。</summary>
        [Test]
        public void MedialTriangle_IsHalfTheSize()
        {
            MedialTriangle.Midpoints(V0, V1, V2, out var m01, out var m12, out var m20);

            Assert.That(Vector3.Distance(m01, m12),
                Is.EqualTo(Vector3.Distance(V0, V2) * 0.5f).Within(1e-5f));
            Assert.That(Vector3.Distance(m12, m20),
                Is.EqualTo(Vector3.Distance(V1, V0) * 0.5f).Within(1e-5f));
            Assert.That(Vector3.Distance(m20, m01),
                Is.EqualTo(Vector3.Distance(V2, V1) * 0.5f).Within(1e-5f));
        }

        /// <summary>
        /// 上下が反転していること。
        ///
        /// 正確には「重心に対する点対称かつ 1/2 倍」であり、各頂点の対辺の中点が
        ///     m = g - (V - g) / 2        （g は重心）
        /// を満たす。マイナス符号が反転、1/2 が縮小にあたる。
        ///
        /// **面の法線は反転しない。** 平面内の 180 度回転は向きを保つため、
        /// 外向き / 内向きは元の三角形と同じになる。見た目が逆さに見えるのは
        /// この点対称のことであって、法線の反転ではない。
        /// </summary>
        [Test]
        public void MedialTriangle_IsThePointReflectionThroughTheCentroidAtHalfScale()
        {
            MedialTriangle.Midpoints(V0, V1, V2, out var m01, out var m12, out var m20);
            Vector3 centroid = (V0 + V1 + V2) / 3f;

            // 各頂点と「その対辺の中点」が、重心を挟んで反対側に半分の距離で並ぶ。
            var pairs = new[] { (V0, m12), (V1, m20), (V2, m01) };

            foreach (var (vertex, opposite) in pairs)
            {
                Vector3 expected = centroid - (vertex - centroid) * 0.5f;
                Assert.That(Vector3.Distance(opposite, expected), Is.LessThan(1e-5f),
                    $"頂点 {vertex} の対辺の中点");
            }
        }

        /// <summary>
        /// 頂点とその対辺の中点は、重心から見て逆向きに並ぶ。
        /// 「上下逆」が成り立っていることの直接の確認。
        /// </summary>
        [Test]
        public void EachMidpoint_SitsOppositeItsVertexAcrossTheCentroid()
        {
            MedialTriangle.Midpoints(V0, V1, V2, out var m01, out var m12, out var m20);
            Vector3 centroid = (V0 + V1 + V2) / 3f;

            foreach (var (vertex, opposite) in new[] { (V0, m12), (V1, m20), (V2, m01) })
            {
                Vector3 toVertex = (vertex - centroid).normalized;
                Vector3 toMidpoint = (opposite - centroid).normalized;

                Assert.That(Vector3.Dot(toVertex, toMidpoint), Is.EqualTo(-1f).Within(1e-4f));
            }
        }

        /// <summary>重心は元の三角形と一致する。トライフォースの形になる条件。</summary>
        [Test]
        public void MedialTriangle_SharesTheCentroid()
        {
            MedialTriangle.Midpoints(V0, V1, V2, out var m01, out var m12, out var m20);

            Vector3 outer = (V0 + V1 + V2) / 3f;
            Vector3 inner = (m01 + m12 + m20) / 3f;

            Assert.That(Vector3.Distance(outer, inner), Is.LessThan(1e-5f));
        }

        // ------------------------------------------------------------------
        // 破線
        // ------------------------------------------------------------------

        private static (List<Vector3> starts, List<Vector3> ends) Dash(
            Vector3 a, Vector3 b, float dash, float gap)
        {
            var starts = new List<Vector3>();
            var ends = new List<Vector3>();
            MedialTriangle.DashSegments(a, b, dash, gap, starts, ends);
            return (starts, ends);
        }

        /// <summary>
        /// 破線は必ず両端が「線」で終わる。端が中途半端に切れると三角形の角が
        /// 欠けて見えて、形の知覚に影響しうる。
        /// </summary>
        [Test]
        public void Dashes_StartAndEndOnTheLineEnds()
        {
            var a = new Vector3(0f, 0f, 0f);
            var b = new Vector3(0.3f, 0f, 0f);
            var (starts, ends) = Dash(a, b, 0.012f, 0.008f);

            Assert.That(starts.Count, Is.GreaterThan(1), "分割されている");
            Assert.That(Vector3.Distance(starts[0], a), Is.LessThan(1e-5f), "始点から始まる");
            Assert.That(Vector3.Distance(ends[ends.Count - 1], b), Is.LessThan(1e-5f),
                "終点で終わる");
        }

        /// <summary>線と隙間を足すと、ちょうど元の長さになる。</summary>
        [Test]
        public void Dashes_TileTheWholeLineExactly()
        {
            var a = Vector3.zero;
            var b = new Vector3(0.237f, 0f, 0f);
            var (starts, ends) = Dash(a, b, 0.012f, 0.008f);

            float drawn = 0f;
            for (int i = 0; i < starts.Count; i++) drawn += Vector3.Distance(starts[i], ends[i]);

            float gaps = 0f;
            for (int i = 1; i < starts.Count; i++) gaps += Vector3.Distance(ends[i - 1], starts[i]);

            Assert.That(drawn + gaps, Is.EqualTo(Vector3.Distance(a, b)).Within(1e-4f));
        }

        [Test]
        public void Dashes_DoNotOverlapAndKeepAGap()
        {
            var (starts, ends) = Dash(Vector3.zero, new Vector3(0.3f, 0f, 0f), 0.012f, 0.008f);

            for (int i = 1; i < starts.Count; i++)
            {
                float gap = Vector3.Distance(ends[i - 1], starts[i]);
                Assert.That(gap, Is.GreaterThan(0f), $"{i} 番目の隙間が潰れている");
            }
        }

        /// <summary>短すぎる辺は割らずに 1 本の実線にする。角が消えるのを避ける。</summary>
        [Test]
        public void VeryShortLine_StaysASingleSegment()
        {
            var (starts, _) = Dash(Vector3.zero, new Vector3(0.005f, 0f, 0f), 0.012f, 0.008f);

            Assert.That(starts.Count, Is.EqualTo(1));
        }

        [TestCase(0f, 0.008f)]
        [TestCase(0.012f, 0f)]
        [TestCase(-1f, 0.008f)]
        public void NonPositiveDashOrGap_FallsBackToSolid(float dash, float gap)
        {
            var (starts, ends) = Dash(Vector3.zero, new Vector3(0.3f, 0f, 0f), dash, gap);

            Assert.That(starts.Count, Is.EqualTo(1));
            Assert.That(ends[0], Is.EqualTo(new Vector3(0.3f, 0f, 0f)));
        }

        // ------------------------------------------------------------------
        // 3 辺ぶんの組み立て
        // ------------------------------------------------------------------

        [Test]
        public void SolidStyle_ProducesExactlyThreeSegments()
        {
            var starts = new List<Vector3>();
            var ends = new List<Vector3>();
            MedialTriangle.BuildSegments(V0, V1, V2, MedialLineStyle.Solid,
                0.012f, 0.008f, starts, ends);

            Assert.That(starts.Count, Is.EqualTo(3));
        }

        [Test]
        public void DottedStyle_ProducesMoreSegmentsThanSolid()
        {
            var starts = new List<Vector3>();
            var ends = new List<Vector3>();
            MedialTriangle.BuildSegments(V0, V1, V2, MedialLineStyle.Dotted,
                0.012f, 0.008f, starts, ends);

            Assert.That(starts.Count, Is.GreaterThan(3));
        }

        /// <summary>組み立ては呼ぶたびにリストを作り直す。前回の残りが混ざらないこと。</summary>
        [Test]
        public void BuildSegments_ClearsPreviousContents()
        {
            var starts = new List<Vector3> { Vector3.one, Vector3.one };
            var ends = new List<Vector3> { Vector3.one, Vector3.one };

            MedialTriangle.BuildSegments(V0, V1, V2, MedialLineStyle.Solid,
                0.012f, 0.008f, starts, ends);

            Assert.That(starts.Count, Is.EqualTo(3));
            Assert.That(starts, Has.No.Member(Vector3.one));
        }

        /// <summary>
        /// 線分は中点三角形の辺の上にある。元の三角形の頂点を結んでいないこと。
        /// </summary>
        [Test]
        public void Segments_LieOnTheMedialTriangle()
        {
            var starts = new List<Vector3>();
            var ends = new List<Vector3>();
            MedialTriangle.BuildSegments(V0, V1, V2, MedialLineStyle.Solid,
                0.012f, 0.008f, starts, ends);

            MedialTriangle.Midpoints(V0, V1, V2, out var m01, out var m12, out var m20);
            var corners = new[] { m01, m12, m20 };

            foreach (var point in starts)
            {
                bool onCorner = false;
                foreach (var corner in corners)
                {
                    if (Vector3.Distance(point, corner) < 1e-5f) onCorner = true;
                }

                Assert.That(onCorner, Is.True, "実線の端は中点に一致する");
            }
        }
    }
}
