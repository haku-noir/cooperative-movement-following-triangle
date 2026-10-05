using UnityEngine;

namespace FollowingTriangle.Core
{
    /// <summary>
    /// HUD の文字サイズを視角から決める計算。
    ///
    /// なぜ視角で持つのか
    ///   * 読みやすさは網膜像の大きさで決まる。world 単位で持つと、提示距離を
    ///     変えた瞬間に見た目の大きさが変わってしまう
    ///   * 実験記録として「被験者に何度の大きさで見せたか」を言える必要がある
    ///
    /// TextMeshPro の 3D テキストは、1 行の高さが world 単位で
    ///   lineHeight / pointSize * faceScale * 0.1 * fontSize
    /// になる（TMP_Text の fontScale 計算より。0.1 は非 orthographic のときの係数）。
    /// この関係に依存しているので、純関数として切り出して単体テストで固定してある。
    /// TMP 側が係数を変えたらテストが落ちる。
    /// </summary>
    public static class HudTextSizing
    {
        /// <summary>TMP が非 orthographic カメラ向けに掛ける固定係数。</summary>
        public const float NonOrthographicScale = 0.1f;

        /// <summary>視角 [度] を、その距離での実寸 [m] に変換する。</summary>
        public static float AngularSizeToMeters(float degrees, float distanceMeters)
        {
            float distance = Mathf.Max(0.01f, distanceMeters);
            return 2f * distance * Mathf.Tan(0.5f * degrees * Mathf.Deg2Rad);
        }

        /// <summary>実寸 [m] を、その距離での視角 [度] に変換する。</summary>
        public static float MetersToAngularSize(float meters, float distanceMeters)
        {
            float distance = Mathf.Max(0.01f, distanceMeters);
            return 2f * Mathf.Atan2(0.5f * meters, distance) * Mathf.Rad2Deg;
        }

        /// <summary>
        /// 目的の行高 [m] を得るための TMP の fontSize。
        ///
        /// フォントの実測値（faceInfo）から逆算するので、フォントを差し替えても
        /// 見た目の大きさは変わらない。定数を埋め込まないのはそのため。
        /// </summary>
        /// <param name="worldLineHeight">目的の 1 行の高さ [m]。</param>
        /// <param name="lineHeightFontUnits">faceInfo.lineHeight。</param>
        /// <param name="pointSize">faceInfo.pointSize。</param>
        /// <param name="faceScale">faceInfo.scale。</param>
        public static float FontSizeForLineHeight(
            float worldLineHeight, float lineHeightFontUnits, float pointSize, float faceScale)
        {
            float resolvedPointSize = pointSize > 0f ? pointSize : 1f;
            float resolvedFaceScale = faceScale > 0f ? faceScale : 1f;
            float resolvedLineHeight =
                lineHeightFontUnits > 0f ? lineHeightFontUnits : resolvedPointSize;

            float worldPerPoint =
                resolvedLineHeight / resolvedPointSize * resolvedFaceScale * NonOrthographicScale;

            // フォント情報が異常な場合に 0 除算で NaN や無限大を出さない。
            // 画面から文字が消えるより、だいたいの大きさで出るほうがまし。
            if (worldPerPoint < 1e-6f) return worldLineHeight / NonOrthographicScale;

            return worldLineHeight / worldPerPoint;
        }
    }
}
