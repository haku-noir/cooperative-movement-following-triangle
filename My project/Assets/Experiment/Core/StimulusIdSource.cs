namespace FollowingTriangle.Core
{
    /// <summary>
    /// 刺激 ID をどこから決めるか。
    ///
    /// シーンに ID を焼き込むと、設定で刺激を切り替えてもシーンを作り直すまで
    /// 効かない。「切り替えたのに前のまま」という状態になるため、
    /// 見え方確認用のシーンでは設定から毎回導出する。
    /// </summary>
    public enum StimulusIdSource
    {
        /// <summary>シーンに並べた ID をそのまま使う（本番。take1 / take2 / take3）。</summary>
        Explicit = 0,

        /// <summary>設定の <see cref="SyntheticStimulusVariant"/> から導出する（見え方確認用）。</summary>
        SyntheticVariant = 1,
    }
}
