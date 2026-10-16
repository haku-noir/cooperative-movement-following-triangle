namespace FollowingTriangle.Core
{
    /// <summary>
    /// トラッキングが取れないときに HUD へ出す文言を組み立てる。
    ///
    /// 「トラッキングが取得できていません」だけを出していたが、原因は複数ある。
    ///   * コントローラを握っている（握った手は骨格を返さない）
    ///   * ランタイム側でハンドトラッキングが無効（Quest Link の開発者ランタイム機能）
    ///   * 手がカメラの視野外
    ///   * シーンの参照の配線漏れ
    /// どれも HMD をかぶっている人にしか症状が見えないため、原因を区別しないと
    /// 実機を見られない者には切り分けができない。
    /// </summary>
    public static class TrackingMessages
    {
        /// <summary>原因が分からないときの文言。</summary>
        public const string Generic = "トラッキングが取得できていません";

        /// <summary>
        /// 供給元が返した理由を添えた文言を作る。
        /// 理由が空（供給元が理由を持たない古い実装など）なら従来の文言に戻す。
        /// </summary>
        public static string Unavailable(string reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return Generic;

            return Generic + "\n" + reason.Trim();
        }
    }
}
