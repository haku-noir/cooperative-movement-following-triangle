using System;
using UnityEngine;

namespace FollowingTriangle.Core
{
    /// <summary>
    /// 三角形の描画パラメータ一式。自己三角形と相手三角形は同一の値を共有する
    /// （仕様書 §4.2：頂点球のサイズ・色・シェーダは完全に同一、§4.3：辺は自他両方に描画）。
    /// </summary>
    [Serializable]
    public struct TriangleVisualConfig : IEquatable<TriangleVisualConfig>
    {
        public float vertexSphereDiameter;
        public float edgeLineWidth;
        public Color vertexColor;
        public Color edgeColor;
        public bool drawEdges;

        // --- 中点と中点三角形（仕様書にない追加要素。既定は off）-------------
        //
        // 条件に依存させてはいけない。条件で変わってよいのは drawEdges だけで、
        // ここが条件で変わると C1 と C2 の同一性が壊れる（§0.2）。

        /// <summary>各辺の中点に球を描く。</summary>
        public bool drawMidpoints;

        /// <summary>中点を結ぶ三角形（上下反転・半分の大きさ）を描く。</summary>
        public bool drawMedialTriangle;

        public float midpointSphereDiameter;
        public float medialLineWidth;
        public MedialLineStyle medialLineStyle;
        public float medialDashLength;
        public float medialGapLength;

        public bool Equals(TriangleVisualConfig other)
        {
            return vertexSphereDiameter.Equals(other.vertexSphereDiameter)
                   && edgeLineWidth.Equals(other.edgeLineWidth)
                   && vertexColor.Equals(other.vertexColor)
                   && edgeColor.Equals(other.edgeColor)
                   && drawEdges == other.drawEdges
                   && drawMidpoints == other.drawMidpoints
                   && drawMedialTriangle == other.drawMedialTriangle
                   && midpointSphereDiameter.Equals(other.midpointSphereDiameter)
                   && medialLineWidth.Equals(other.medialLineWidth)
                   && medialLineStyle == other.medialLineStyle
                   && medialDashLength.Equals(other.medialDashLength)
                   && medialGapLength.Equals(other.medialGapLength);
        }

        public override bool Equals(object obj) => obj is TriangleVisualConfig other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = vertexSphereDiameter.GetHashCode();
                hash = (hash * 397) ^ edgeLineWidth.GetHashCode();
                hash = (hash * 397) ^ vertexColor.GetHashCode();
                hash = (hash * 397) ^ edgeColor.GetHashCode();
                hash = (hash * 397) ^ drawEdges.GetHashCode();
                hash = (hash * 397) ^ drawMidpoints.GetHashCode();
                hash = (hash * 397) ^ drawMedialTriangle.GetHashCode();
                hash = (hash * 397) ^ midpointSphereDiameter.GetHashCode();
                hash = (hash * 397) ^ medialLineWidth.GetHashCode();
                hash = (hash * 397) ^ medialLineStyle.GetHashCode();
                hash = (hash * 397) ^ medialDashLength.GetHashCode();
                hash = (hash * 397) ^ medialGapLength.GetHashCode();
                return hash;
            }
        }

        public override string ToString() =>
            $"sphere={vertexSphereDiameter} edge={edgeLineWidth} " +
            $"vertexColor={vertexColor} edgeColor={edgeColor} drawEdges={drawEdges} " +
            $"midpoints={drawMidpoints} medial={drawMedialTriangle}/{medialLineStyle}";
    }

    /// <summary>
    /// 条件から描画パラメータを決める唯一の場所。
    ///
    /// 「C1 と C2 の表示が 1 ピクセルも違わない」ことを実装者の注意深さではなく構造で保証するため、
    /// 条件が描画に影響しうる経路を <see cref="DrawsEdges"/> ただ一つに絞っている。
    /// C1 と C2 はここで同じ分岐結果になるので、以降の描画コードは両者を区別する手段を持たない。
    ///
    /// さらに <see cref="For"/> は「自己か相手か」を引数に取らない。自他で異なる見た目を
    /// 作ろうとしても、呼び出し側から渡せる情報が存在しない（仕様書 §4.2, §4.3）。
    ///
    /// C1 と C2 の同一性は ConditionVisualsTests で固定してある。
    /// </summary>
    public static class ConditionVisuals
    {
        /// <summary>辺を描くのは C3 のみ（仕様書 §4.1, §4.3）。条件が描画に触れる唯一の分岐。</summary>
        public static bool DrawsEdges(Condition condition) => condition == Condition.C3;

        /// <summary>自己三角形・相手三角形の双方に、区別なく適用される描画パラメータ。</summary>
        public static TriangleVisualConfig For(
            Condition condition, ExperimentSettings settings, TriangleRole role)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            // 色だけが役割に依存する。大きさ・線幅・辺の有無は自他で同一のまま
            // （§4.3「自他非対称にしてはならない」は辺の有無についての要求）。
            var color = settings.ColorFor(role);

            return new TriangleVisualConfig
            {
                vertexSphereDiameter = settings.VertexSphereDiameter,
                edgeLineWidth = settings.EdgeLineWidth,

                // 辺は頂点と同じ色にする。
                vertexColor = color,
                edgeColor = color,

                drawEdges = DrawsEdges(condition),

                // 中点の球は条件に依存しない。点であることは C1 / C2 の
                // 「頂点のみ」と矛盾しないため。
                drawMidpoints = settings.ShowMidpoints(role),

                // 中点三角形は**辺とまったく同じ条件規則に従う**。つまり C3 でのみ描く。
                //
                // 線で結んだ時点で「三角形」という枠組みを与えてしまうので、
                // C1 / C2 では描いてはいけない。C1 は頂点のみで枠組みを与えないことが
                // 条件の定義であり、C2 との差は教示だけでなければならない（§0.2）。
                //
                // DrawsEdges を経由させているので、条件が描画に影響する経路は
                // 依然として DrawsEdges ただ一つ。C1 と C2 が同一になることは
                // 設定値に関わらず構造として保たれる。
                drawMedialTriangle = settings.ShowMedialTriangle(role) && DrawsEdges(condition),
                midpointSphereDiameter = settings.MidpointSphereDiameter,
                medialLineWidth = settings.MedialLineWidth,
                medialLineStyle = settings.MedialLineStyle,
                medialDashLength = settings.MedialDashLength,
                medialGapLength = settings.MedialGapLength,
            };
        }

        /// <summary>
        /// 試行が始まる前（被験者番号の選択・キャリブレーション）の見え方。
        ///
        /// **辺を描かない。** 辺は C3 のみの要因（§4.1）なので、教示より前に見せると
        /// 「3 点は三角形である」という枠組みを被験者に与えてしまう。それは
        /// C1 → C2 の差（教示＝認知的枠組みの効果, §0.2）として測ろうとしている
        /// ものそのものであり、先に与えてしまえば C1 が C1 でなくなる。
        ///
        /// 頂点の見え方（球の大きさ・色）は条件に依存しないので、本番と同じにする。
        /// キャリブレーションでは被験者が基準姿勢を取る必要があり、
        /// 自分の頂点が見えていたほうがよい。
        /// </summary>
        public static TriangleVisualConfig ForSetup(ExperimentSettings settings, TriangleRole role)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            var color = settings.ColorFor(role);

            return new TriangleVisualConfig
            {
                vertexSphereDiameter = settings.VertexSphereDiameter,
                edgeLineWidth = settings.EdgeLineWidth,
                vertexColor = color,
                edgeColor = color,
                drawEdges = false,

                // 試行前は中点も描かない。教示より前に三角形の構造を見せない。
                drawMidpoints = false,
                drawMedialTriangle = false,
                midpointSphereDiameter = settings.MidpointSphereDiameter,
                medialLineWidth = settings.MedialLineWidth,
                medialLineStyle = settings.MedialLineStyle,
                medialDashLength = settings.MedialDashLength,
                medialGapLength = settings.MedialGapLength,
            };
        }
    }
}
