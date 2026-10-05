using FollowingTriangle.Core;
using TMPro;
using UnityEngine;

namespace FollowingTriangle.Runtime
{
    /// <summary>
    /// 記録モード中に演者 A へ出すガイド表示。
    ///
    /// これは記録（刺激作成）専用であり、実験モードの刺激提示には一切使わない。
    /// 実験モードで被験者 B に余計な視覚要素を足さないという方針は、
    /// この HUD がそちらのシーンに存在しないことで担保する。
    ///
    /// 頭部に追従させる。演者は区間2 で大きく並進するため、ワールド固定にすると
    /// 視野から外れてガイドとして機能しなくなる。
    /// </summary>
    [DisallowMultipleComponent]
    public class RecorderHud : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("追従対象の頭部 Transform。実機では CenterEyeAnchor。")]
        private Transform headTransform;

        [SerializeField]
        [Tooltip("頭部からテキストまでの距離 [m]。文字サイズの計算にも使う。\n" +
                 "headTransform が未設定（ワールド固定）の場合でも、" +
                 "想定視距離としてサイズ計算に使われる。")]
        private float distanceMeters = 1.5f;

        [SerializeField] private float verticalOffsetMeters = -0.35f;

        [Header("文字サイズ（視角で指定）")]
        [SerializeField]
        [Tooltip("1 行の高さを視角（度）で指定する。距離を変えても見た目の大きさが変わらない。\n" +
                 "2.4 度は 1.5 m 先で約 6.3 cm、文字そのものは約 1.6 度に相当する。\n" +
                 "Quest 3 なら漢字 1 文字あたり約 40 px。小さくするほど画数の多い漢字が潰れる。")]
        [Range(0.5f, 8f)]
        private float lineHeightDegrees = 2.4f;

        [SerializeField]
        [Tooltip("折り返し幅を視角（度）で指定する。30 度なら日本語で 1 行あたり約 19 文字。")]
        [Range(10f, 80f)]
        private float panelWidthDegrees = 30f;

        [Header("色")]
        [SerializeField] private Color normalColor = new Color(0.9f, 0.9f, 0.9f, 1f);
        [SerializeField] private Color warningColor = new Color(1f, 0.55f, 0.2f, 1f);

        private TextMeshPro mainText;
        private TextMeshPro warningText;
        private bool built;

        /// <summary>直前に適用した寸法。インスペクタでの変更を実行中に反映するために持つ。</summary>
        private Vector3 appliedSizing = Vector3.negativeInfinity;

        public Transform HeadTransform
        {
            get => headTransform;
            set => headTransform = value;
        }

        private void Awake() => EnsureBuilt();

        private void LateUpdate()
        {
            EnsureBuilt();

            // インスペクタで値を変えたら実行中でも反映する。実機で見ながら
            // 大きさを詰める作業が、Play を止めずに回せる。
            var sizing = new Vector3(lineHeightDegrees, panelWidthDegrees, distanceMeters);
            if (sizing != appliedSizing) ApplySizing();

            if (headTransform == null) return;

            // ヨーのみ追従させる。ピッチまで追うと、うなずき動作のたびに
            // 文字が視野内で上下に流れて読みにくい。
            Vector3 forward = headTransform.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 1e-6f) forward = Vector3.forward;
            forward.Normalize();

            transform.position = headTransform.position
                                 + forward * distanceMeters
                                 + Vector3.up * verticalOffsetMeters;
            transform.rotation = Quaternion.LookRotation(forward, Vector3.up);
        }

        public void SetMessage(string message)
        {
            EnsureBuilt();
            mainText.text = message ?? "";
        }

        public void SetWarning(string message)
        {
            EnsureBuilt();
            bool hasWarning = !string.IsNullOrEmpty(message);
            warningText.text = message ?? "";
            warningText.gameObject.SetActive(hasWarning);
        }

        public void SetVisible(bool visible)
        {
            EnsureBuilt();
            mainText.gameObject.SetActive(visible);
            if (!visible) warningText.gameObject.SetActive(false);
        }

        private void EnsureBuilt()
        {
            if (built) return;
            built = true;

            mainText = CreateText("Main", normalColor);
            warningText = CreateText("Warning", warningColor);
            warningText.gameObject.SetActive(false);

            ApplySizing();
        }

        /// <summary>
        /// 文字サイズを視角から決める。
        ///
        /// TextMeshPro の 3D テキストは、行の高さが world 単位で
        ///   lineHeight / pointSize * faceInfo.scale * 0.1 * fontSize
        /// になる（TMP_Text の fontScale 計算より）。fontSize をそのまま指定すると
        /// 「どれくらいの大きさに見えるか」が距離に依存してしまうため、
        /// 視角（度）を入力にして fontSize を逆算する。
        ///
        /// 視角で持つ理由は 2 つある。
        ///   * 読みやすさは網膜像の大きさで決まる。world 単位では距離を変えた瞬間に崩れる
        ///   * 実験記録として「被験者に何度の大きさで見せたか」を言える
        /// </summary>
        private void ApplySizing()
        {
            if (mainText == null) return;

            float worldLineHeight =
                HudTextSizing.AngularSizeToMeters(lineHeightDegrees, distanceMeters);
            float worldWidth =
                HudTextSizing.AngularSizeToMeters(panelWidthDegrees, distanceMeters);

            ApplySizingTo(mainText, worldLineHeight, worldWidth);
            ApplySizingTo(warningText, worldLineHeight, worldWidth);

            // 警告は本文の下に置く。間隔も行の高さに比例させる。
            // 固定値にすると、文字を小さくしたときだけ不自然に離れる。
            mainText.transform.localPosition = Vector3.zero;
            warningText.transform.localPosition =
                new Vector3(0f, -3f * worldLineHeight, 0f);

            appliedSizing = new Vector3(lineHeightDegrees, panelWidthDegrees, distanceMeters);
        }

        private void ApplySizingTo(TextMeshPro text, float worldLineHeight, float worldWidth)
        {
            if (text == null) return;

            text.fontSize = FontSizeForLineHeight(text, worldLineHeight);

            // 高さは折り返しに影響しない（overflow が既定の Overflow なので溢れても消えない）。
            // 複数行でも中央揃えが崩れない程度に確保しておく。
            text.rectTransform.sizeDelta = new Vector2(worldWidth, worldLineHeight * 6f);
        }

        /// <summary>
        /// 目的の行高 [m] を得るための fontSize。フォントの実測値から逆算する。
        /// 計算そのものは Core 側にあり、単体テストで固定してある。
        /// </summary>
        private static float FontSizeForLineHeight(TextMeshPro text, float worldLineHeight)
        {
            var face = text.font != null ? text.font.faceInfo : default;

            return HudTextSizing.FontSizeForLineHeight(
                worldLineHeight, face.lineHeight, face.pointSize, face.scale);
        }

        /// <summary>
        /// 日本語が出せるフォントかを実行時に確認する。
        ///
        /// 教示文（§0.2）も HUD の案内もすべて日本語なので、日本語グリフが無いと
        /// 画面は豆腐（□）だらけになる。C1 と C2 の差は教示文だけなので、
        /// それが読めないなら条件操作が存在しないのと同じ状態になる。
        ///
        /// 黙って豆腐が出るより、ログに理由と対処が出るほうが早く気づける。
        /// 実際、フォント設定を忘れたまま実機で走らせて豆腐になった。
        /// </summary>
        private void VerifyFont(TextMeshPro text)
        {
            if (fontChecked) return;
            fontChecked = true;

            if (text.font == null)
            {
                Debug.LogError(
                    $"[{nameof(RecorderHud)}] TextMeshPro のフォントが解決できません。" +
                    "メニュー Following Triangle > Import TMP Essential Resources を実行してください。",
                    this);
                return;
            }

            // 代表的な日本語 3 種（ひらがな・カタカナ・漢字）で判定する。
            // 動的アトラスでは未生成の文字を問い合わせるだけでは false になるため、
            // tryAddCharacter で実際にグリフを引けるかを試す。
            bool canRenderJapanese =
                text.font.HasCharacter('あ', searchFallbacks: true, tryAddCharacter: true)
                && text.font.HasCharacter('ア', searchFallbacks: true, tryAddCharacter: true)
                && text.font.HasCharacter('三', searchFallbacks: true, tryAddCharacter: true);

            if (canRenderJapanese) return;

            Debug.LogError(
                $"[{nameof(RecorderHud)}] フォント \"{text.font.name}\" は日本語グリフを持ちません。" +
                "画面の文字はすべて豆腐（□）になります。\n" +
                "メニュー Following Triangle > Create Japanese Font Asset を実行してください。",
                this);
        }

        private bool fontChecked;

        private TextMeshPro CreateText(string textName, Color color)
        {
            var host = new GameObject(textName);
            host.transform.SetParent(transform, worldPositionStays: false);

            var text = host.AddComponent<TextMeshPro>();
            text.alignment = TextAlignmentOptions.Center;
            text.color = color;

            // enableWordWrapping は TMP で非推奨。textWrappingMode が後継。
            text.textWrappingMode = TextWrappingModes.Normal;

            // fontSize と rectTransform は ApplySizing が視角から決める。ここでは触らない。

            VerifyFont(text);

            var renderer = host.GetComponent<MeshRenderer>();
            if (renderer != null)
            {
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }

            return text;
        }
    }
}
