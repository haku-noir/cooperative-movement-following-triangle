namespace FollowingTriangle.Core
{
    /// <summary>
    /// 三角形が自分のものか相手のものか。
    ///
    /// **仕様書 §4.2 は実験1で自他を同一の見え方にすることを求めており、
    /// 自他の色差は §0.3 でスコープ外（実験2の要因）とされている。**
    /// 色差を使った記録は実験1の仕様どおりのデータではない。
    /// 判別できるよう CSV ヘッダと録画メタデータに残す。
    ///
    /// この区別は <see cref="ConditionVisuals"/> だけが解釈する。
    /// TriangleView 自身は役割を知らないので、描画側に自他で分岐する経路はない。
    /// C1 と C2 はこの役割の扱いまで含めて完全に同一になる。
    /// </summary>
    public enum TriangleRole
    {
        /// <summary>被験者自身の三角形（記録モードでは演者自身）。</summary>
        Self = 0,

        /// <summary>相手（録画された演者 A）の三角形。</summary>
        Other = 1,
    }
}
