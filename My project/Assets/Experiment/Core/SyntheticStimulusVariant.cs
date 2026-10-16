namespace FollowingTriangle.Core
{
    /// <summary>
    /// どの合成刺激を使うか。見え方の確認用（本番は実機で撮った録画を使う）。
    ///
    /// 刺激 ID は「接頭辞 + 変種の記号 + 連番」で作る。両方を生成しておけば、
    /// 設定を変えるだけで切り替えられる。
    ///   Default      qt1  / qt2  / qt3
    ///   NarrowHands  qtn1 / qtn2 / qtn3
    /// </summary>
    public enum SyntheticStimulusVariant
    {
        /// <summary>仕様書 §9 の暫定値どおり。両手の間隔 0.80 m（見開き約 116 度。視野の外に出る）。</summary>
        Default = 0,

        /// <summary>両手の間隔 0.40 m（見開き約 55 度）。2 頂点を同時に見やすい。</summary>
        NarrowHands = 1,
    }

    public static class SyntheticStimulusVariants
    {
        /// <summary>ID に差し込む記号。Default は記号なしで、既存の ID と互換にする。</summary>
        public static string Mark(this SyntheticStimulusVariant variant) =>
            variant == SyntheticStimulusVariant.NarrowHands ? "n" : "";

        /// <summary>この変種の運動パラメータ。</summary>
        public static SyntheticMotionParameters Parameters(this SyntheticStimulusVariant variant) =>
            variant == SyntheticStimulusVariant.NarrowHands
                ? SyntheticMotionParameters.NarrowHands
                : SyntheticMotionParameters.Default;

        /// <summary>刺激 ID を 1 本作る（index は 1 始まり）。</summary>
        public static string IdFor(this SyntheticStimulusVariant variant, string prefix, int index) =>
            prefix + variant.Mark() + index;

        /// <summary>刺激 ID を 3 本作る。</summary>
        public static string[] IdsFor(this SyntheticStimulusVariant variant, string prefix) =>
            new[] { variant.IdFor(prefix, 1), variant.IdFor(prefix, 2), variant.IdFor(prefix, 3) };
    }
}
