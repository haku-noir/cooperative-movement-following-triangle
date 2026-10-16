using System.Collections.Generic;
using System.IO;
using System.Text;
using FollowingTriangle.Core;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

namespace FollowingTriangle.Editor
{
    /// <summary>
    /// 日本語表示のためのフォント設定。
    ///
    /// TextMeshPro の既定フォント（LiberationSans SDF）はラテン文字しか持たないため、
    /// 日本語はすべて豆腐（□）になる。教示文（§0.2）も HUD の案内もすべて日本語なので、
    /// これは実験が成立しない状態を意味する。
    ///
    /// アトラスは **Dynamic**（動的）にする。理由は仕様書 §7.4 で、
    /// 教示文は実験者が外部 JSON で自由に調整できなければならない。
    /// 静的アトラスだと、文言に新しい漢字を足した瞬間にそこだけ豆腐になる。
    /// 動的なら実行時にグリフを生成するので、どんな文字でも出る。
    ///
    /// フォントは M PLUS 1p Regular（SIL Open Font License 1.1）。
    /// 再配布可能なライセンスであり、ライセンス全文を Assets/Experiment/Fonts/OFL.txt に同梱している。
    /// </summary>
    public static class JapaneseFontSetup
    {
        public const string SourceFontPath = "Assets/Experiment/Fonts/MPLUS1p-Regular.ttf";
        public const string FontAssetPath = "Assets/Experiment/Fonts/MPLUS1p-Regular SDF.asset";

        // 動的アトラスなので、初期サイズは小さくてよい。足りなくなれば拡張される。
        private const int SamplingPointSize = 48;
        private const int AtlasPadding = 5;
        private const int AtlasSize = 1024;

        [MenuItem("Following Triangle/Create Japanese Font Asset")]
        public static void CreateFontAsset() => EnsureFontAsset();

        /// <summary>
        /// 日本語フォントアセットを用意し、TMP の既定に設定する。
        ///
        /// シーン生成の各メニューから呼ばれる。手動実行を前提にすると、
        /// 実行し忘れたまま実機に持っていって「全部豆腐」で気づくことになる。
        /// 実際にそうなった。
        ///
        /// 戻り値を bool にしてあるのは、呼び出し側のアセンブリに TMP への参照を
        /// 強要しないため。TMP_FontAsset を返すと、フォントを使わない
        /// FollowingTriangle.Editor.Device まで Unity.TextMeshPro を参照する必要が出る。
        /// </summary>
        /// <returns>用意できたら true。</returns>
        public static bool EnsureFontAsset()
        {
            const string title = "Japanese Font";

            var source = AssetDatabase.LoadAssetAtPath<Font>(SourceFontPath);
            if (source == null)
            {
                Debug.LogError(
                    $"[{title}] {SourceFontPath} が見つかりません。" +
                    "フォントファイルがリポジトリに入っているか確認してください。");
                return false;
            }

            var existing = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontAssetPath);
            if (existing != null)
            {
                ApplyAsDefault(existing, title);
                return true;
            }

            var fontAsset = TMP_FontAsset.CreateFontAsset(
                source, SamplingPointSize, AtlasPadding, GlyphRenderMode.SDFAA,
                AtlasSize, AtlasSize, AtlasPopulationMode.Dynamic, enableMultiAtlasSupport: true);

            if (fontAsset == null)
            {
                Debug.LogError($"[{title}] フォントアセットを生成できませんでした。");
                return false;
            }

            fontAsset.name = Path.GetFileNameWithoutExtension(FontAssetPath);

            AssetDatabase.CreateAsset(fontAsset, FontAssetPath);

            // アトラステクスチャとマテリアルはフォントアセットの子として保存する。
            // これをしないと、参照先が消えてフォントが壊れる。
            if (fontAsset.atlasTextures != null)
            {
                foreach (var texture in fontAsset.atlasTextures)
                {
                    if (texture == null) continue;
                    texture.name = fontAsset.name + " Atlas";
                    AssetDatabase.AddObjectToAsset(texture, fontAsset);
                }
            }

            if (fontAsset.material != null)
            {
                fontAsset.material.name = fontAsset.name + " Material";
                AssetDatabase.AddObjectToAsset(fontAsset.material, fontAsset);
            }

            EditorUtility.SetDirty(fontAsset);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            Debug.Log($"[{title}] フォントアセットを生成しました: {FontAssetPath}");

            var created = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontAssetPath);
            ApplyAsDefault(created, title);
            return created != null;
        }

        /// <summary>
        /// TMP の既定フォントに設定する。
        /// HUD は実行時に TextMeshPro を生成するので、既定を差し替えるのが確実。
        /// </summary>
        private static void ApplyAsDefault(TMP_FontAsset fontAsset, string title)
        {
            if (fontAsset == null) return;

            var settings = TMP_Settings.instance;
            if (settings == null)
            {
                Debug.LogWarning(
                    $"[{title}] TMP Settings がありません。" +
                    "Following Triangle > Import TMP Essential Resources を先に実行してください。");
                return;
            }

            var serialized = new SerializedObject(settings);
            var property = serialized.FindProperty("m_defaultFontAsset");

            if (property == null)
            {
                Debug.LogError($"[{title}] TMP Settings の既定フォント項目が見つかりません。");
                return;
            }

            property.objectReferenceValue = fontAsset;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();

            Debug.Log($"[{title}] TMP の既定フォントに設定しました: {fontAsset.name}");
        }

        /// <summary>
        /// 教示ファイルと HUD が使う文字が、フォントに含まれているかを確認する。
        ///
        /// 動的アトラスなので実行時にグリフは作られるが、**元フォントに字が無ければ
        /// 何をしても豆腐になる**。教示文を編集したあとに実機へ持っていく前の確認用。
        /// </summary>
        [MenuItem("Following Triangle/Verify Japanese Font Coverage")]
        public static void VerifyCoverage()
        {
            const string title = "Japanese Font";

            var fontAsset = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontAssetPath);
            if (fontAsset == null)
            {
                Debug.LogError(
                    $"[{title}] {FontAssetPath} がありません。" +
                    "Create Japanese Font Asset を先に実行してください。");
                return;
            }

            var texts = new List<string>();
            string instructionPath = Path.Combine(
                Application.streamingAssetsPath, InstructionFileName);

            if (File.Exists(instructionPath))
            {
                string json = File.ReadAllText(instructionPath, Encoding.UTF8);
                if (InstructionSet.TryParse(json, out var set, out _))
                {
                    foreach (Condition condition in System.Enum.GetValues(typeof(Condition)))
                    {
                        texts.Add(set.TextFor(condition));
                    }

                    texts.Add(set.baselinePrompt);
                    texts.Add(set.readyPrompt);
                    texts.Add(set.trialCompletePrompt);
                    texts.Add(set.sessionCompletePrompt);
                }
            }
            else
            {
                Debug.LogWarning($"[{title}] 教示ファイルが見つかりません: {instructionPath}");
            }

            texts.AddRange(HudPhrases);

            var missing = MissingCharacters(fontAsset, texts);

            if (missing.Count == 0)
            {
                Debug.Log(
                    $"[{title}] 確認した文字はすべてフォントに含まれています " +
                    $"({fontAsset.name})。");
                return;
            }

            Debug.LogError(
                $"[{title}] フォントに含まれていない文字があります " +
                $"({fontAsset.name}): {string.Join(" ", missing)}\n" +
                "これらは実機で豆腐（□）になります。教示文の文言を変えるか、" +
                "別のフォントに差し替えてください。");
        }

        public const string InstructionFileName = "instructions.json";

        /// <summary>
        /// HUD がコードから出す文言のうち、日本語を含むもの。
        /// 教示文と違って外部化されていないので、ここに列挙して確認対象にする。
        /// </summary>
        public static readonly string[] HudPhrases =
        {
            "トラッキングが取得できていません",
            "教示文を読み込んでいます...",
            "実験を継続できません",
            "被験者",
            "割付行",
            "マーカーキーで番号を進める / 確定キーで開始",
            "秒",
            "やり直します",
            "モードを選択してください",
            "実験モード（被験者の追従課題）",
            "記録モード（刺激の撮影）",
            "マーカーキーで切替 / 確定キーで開始",
            "基準姿勢を保持してください",
            "有効サンプル",
            "キャリブレーション完了",
            "眼高",
            "体格指標",
            "確定キーで録画を開始します",
            "録画中",
            "残り",
            "全体",
            "区間の切れ目でマーカーボタンを押してください",
            "保存しました",
            "保存に失敗しました",
            "確定キーで次のテイクへ",
            "両手のトラッキングが不安定です。手を視野内に戻してください",
            "左手のトラッキングが不安定です。手を視野内に戻してください",
            "右手のトラッキングが不安定です。手を視野内に戻してください",
            "区間1：頭部を並進させながら、同時に手も動かしてください",
            "区間2：手は止めたまま、身体だけを並進させてください",
            "区間3：頭部は止めたまま、手だけを動かしてください",
            "区間4：頭部を並進させながら、同時に手も動かしてください",
            "基準姿勢：両手を前方に開いて静止してください",
            "導入：動きはじめてください（この区間は解析に使いません）",

            // トラッキングが取れないときの原因表示（OvrVertexSource）。
            // 原因を名指しする文言なので字種が多く、豆腐になると実機でしか気づけない。
            "シーンの配線が未設定です",
            "左手: 骨格が初期化されていません。" +
            "ハンドトラッキングがランタイム側で有効になっていない可能性があります" +
            "（Quest Link なら「開発者ランタイム機能 > Link 経由のハンドトラッキング」）",
            "右手: 追跡されていません。" +
            "コントローラを握っていませんか（握った手は骨格を返しません）。" +
            "手をカメラの視野内に入れてください",
            "左手: 骨格データが無効です。手を視野内に入れてください",
            "右手: 指定のボーン (MiddleMcp) が骨格に見つかりません",
            "モック入力の配線が未設定です",
            "合成運動が設定されていません",
        };

        /// <summary>
        /// フォントに含まれていない文字を列挙する。
        ///
        /// 動的アトラスのフォントでは、引数なしの HasCharacter は
        /// **既に生成済みの文字テーブルしか見ない**。生成前は全滅と報告されてしまう。
        /// TryAddCharacters は元フォントから実際にグリフを引けるかを試すので、
        /// 「元フォントに字があるか」を正しく判定できる。
        /// </summary>
        public static List<string> MissingCharacters(
            TMP_FontAsset fontAsset, IEnumerable<string> texts)
        {
            var seen = new HashSet<char>();
            var builder = new StringBuilder();

            foreach (string text in texts)
            {
                if (string.IsNullOrEmpty(text)) continue;

                foreach (char c in text)
                {
                    if (char.IsWhiteSpace(c) || c == '\n' || c == '\r') continue;
                    if (seen.Add(c)) builder.Append(c);
                }
            }

            var missing = new List<string>();
            if (builder.Length == 0) return missing;

            if (fontAsset.TryAddCharacters(builder.ToString(), out string missingCharacters))
            {
                return missing;
            }

            if (string.IsNullOrEmpty(missingCharacters)) return missing;

            foreach (char c in missingCharacters) missing.Add(c.ToString());
            return missing;
        }
    }
}
