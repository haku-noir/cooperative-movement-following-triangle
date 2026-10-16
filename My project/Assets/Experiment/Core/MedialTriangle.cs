using System.Collections.Generic;
using UnityEngine;

namespace FollowingTriangle.Core
{
    /// <summary>中点を結ぶ線の引き方。</summary>
    public enum MedialLineStyle
    {
        /// <summary>点線。</summary>
        Dotted = 0,

        /// <summary>実線。</summary>
        Solid = 1,
    }

    /// <summary>
    /// 各辺の中点と、それを結ぶ三角形（中点三角形）。
    ///
    /// 中点三角形は元の三角形を**重心に対して点対称にし、1/2 倍したもの**になる。
    /// 各頂点の対辺の中点が m = g - (V - g) / 2 （g は重心）を満たす。
    /// マイナス符号が「上下逆」、1/2 が「縮小」にあたる。
    /// 2 つ重ねるとトライフォースの形になる。
    /// これは幾何の性質なので、反転も縮小も別途パラメータを持たせる必要はない。
    ///
    /// なお**面の法線は反転しない**。平面内の 180 度回転は向きを保つため。
    /// 見た目が逆さに見えるのは点対称のことであって、法線の反転ではない。
    ///
    /// **仕様書は頂点と辺しか定義していない（§4.1-4.3）。** これは表示要素の追加であり、
    /// 実験 1 の刺激仕様からの逸脱にあたる。使うかどうかは設定で選べるようにし、
    /// 既定は off。使った場合は CSV ヘッダに残す。
    /// </summary>
    public static class MedialTriangle
    {
        /// <summary>
        /// 3 辺の中点。並びは「その中点が属する辺」で決まる。
        ///   [0] = v0-v1 の中点
        ///   [1] = v1-v2 の中点
        ///   [2] = v2-v0 の中点
        /// この 3 点を [0]-[1]-[2]-[0] と結ぶと中点三角形になる。
        /// </summary>
        public static void Midpoints(
            Vector3 v0, Vector3 v1, Vector3 v2,
            out Vector3 m01, out Vector3 m12, out Vector3 m20)
        {
            m01 = (v0 + v1) * 0.5f;
            m12 = (v1 + v2) * 0.5f;
            m20 = (v2 + v0) * 0.5f;
        }

        /// <summary>
        /// 1 本の線分を破線に割る。
        ///
        /// 両端が必ず「線」で終わるように周期を少しだけ詰める。端が中途半端な
        /// 切れ方をすると、三角形の角が欠けて見えて形の知覚に影響しうるため。
        ///
        /// n 本の線と n-1 個の隙間でちょうど長さを埋める：
        ///   n            = round((length + gap) / (dash + gap))   最低 1
        ///   実際の周期    = (length + gap) / n
        ///   実際の線の長さ = 実際の周期 - gap
        /// これで n*線 + (n-1)*隙間 = length になる。
        ///
        /// dash か gap が 0 以下、または線分が短すぎる場合は 1 本の実線にする。
        /// </summary>
        public static void DashSegments(
            Vector3 from, Vector3 to, float dashLength, float gapLength,
            List<Vector3> starts, List<Vector3> ends)
        {
            float length = Vector3.Distance(from, to);

            if (dashLength <= 0f || gapLength <= 0f || length <= 0f
                || length <= dashLength + gapLength)
            {
                starts.Add(from);
                ends.Add(to);
                return;
            }

            int count = Mathf.Max(1, Mathf.RoundToInt((length + gapLength) / (dashLength + gapLength)));
            float period = (length + gapLength) / count;
            float dash = period - gapLength;

            Vector3 direction = (to - from) / length;

            for (int i = 0; i < count; i++)
            {
                float start = i * period;
                starts.Add(from + direction * start);
                ends.Add(from + direction * (start + dash));
            }
        }

        /// <summary>
        /// 中点三角形の 3 辺を、描く線分の列にする。
        /// 実線なら 3 本、点線なら辺ごとに分割された本数になる。
        /// </summary>
        public static void BuildSegments(
            Vector3 v0, Vector3 v1, Vector3 v2,
            MedialLineStyle style, float dashLength, float gapLength,
            List<Vector3> starts, List<Vector3> ends)
        {
            starts.Clear();
            ends.Clear();

            Midpoints(v0, v1, v2, out var m01, out var m12, out var m20);

            var corners = new[] { m01, m12, m20 };
            for (int i = 0; i < 3; i++)
            {
                Vector3 a = corners[i];
                Vector3 b = corners[(i + 1) % 3];

                if (style == MedialLineStyle.Solid)
                {
                    starts.Add(a);
                    ends.Add(b);
                }
                else
                {
                    DashSegments(a, b, dashLength, gapLength, starts, ends);
                }
            }
        }
    }
}
