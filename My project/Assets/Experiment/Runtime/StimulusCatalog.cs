using System.Collections.Generic;
using System.IO;
using FollowingTriangle.Core;
using UnityEngine;

namespace FollowingTriangle.Runtime
{
    /// <summary>
    /// 刺激番号と録画ファイルの対応（仕様書 §5.5：3 条件 × 3 録画刺激）。
    ///
    /// 対応はファイル名ではなく録画メタデータの recordingId で決める。
    /// ファイル名は日時を含むため撮り直すたびに変わるが、recordingId は
    /// 実験者が意図して付けた識別子なので安定している。
    /// </summary>
    [DisallowMultipleComponent]
    public class StimulusCatalog : MonoBehaviour
    {
        [SerializeField] private ExperimentSettings settings;

        [SerializeField]
        [Tooltip("刺激 ID をどこから決めるか。\n" +
                 "Explicit: 下の Stimulus Ids をそのまま使う（本番）。\n" +
                 "SyntheticVariant: ExperimentSettings の Synthetic Stimulus Variant から\n" +
                 "毎回導出する（見え方確認用）。シーンを作り直さずに切り替えられる。")]
        private StimulusIdSource stimulusIdSource = StimulusIdSource.Explicit;

        [SerializeField]
        [Tooltip("刺激の recordingId を提示順とは無関係に 3 つ並べる。" +
                 "ここでの並び順が刺激番号 1, 2, 3 になる。" +
                 "Stimulus Id Source が SyntheticVariant のときは使われない。")]
        private string[] stimulusIds = { "take1", "take2", "take3" };

        [SerializeField]
        [Tooltip("SyntheticVariant のときの ID の接頭辞。qt → qt1.. / qtn1..")]
        private string syntheticIdPrefix = "qt";

        private readonly Dictionary<string, string> pathById = new Dictionary<string, string>();
        private bool scanned;

        /// <summary>
        /// 実際に使う刺激 ID。
        ///
        /// SyntheticVariant のときは設定から毎回導出する。シーンに焼き込むと、
        /// 設定を変えてもシーンを作り直すまで効かず、「切り替えたのに前のまま」
        /// という状態になる（実際にそうなった）。
        /// </summary>
        public string[] EffectiveStimulusIds
        {
            get
            {
                if (stimulusIdSource == StimulusIdSource.SyntheticVariant && settings != null)
                {
                    return settings.SyntheticStimulusVariant.IdsFor(syntheticIdPrefix);
                }

                return stimulusIds ?? new string[0];
            }
        }

        public int DeclaredCount => EffectiveStimulusIds.Length;

        /// <summary>
        /// 宣言した刺激がすべて揃っているか。
        /// 揃っていない状態で実験を走らせるとカウンターバランスが成立しないため、
        /// この値は CSV ヘッダにも書き出す。
        /// </summary>
        public bool IsComplete { get; private set; }

        public string LastScanSummary { get; private set; } = "";

        public void SetSettings(ExperimentSettings value) => settings = value;

        /// <summary>
        /// 録画フォルダを走査して recordingId とファイルの対応を作る。
        /// セッション開始時に 1 回呼ぶ。
        /// </summary>
        public void Scan()
        {
            pathById.Clear();
            scanned = true;

            var found = new List<string>();
            var missing = new List<string>();
            var invalid = new List<string>();

            foreach (string path in RecordingStorage.ListRecordings(settings))
            {
                if (!RecordingStorage.TryLoad(path, out var recording, out _)) continue;

                string id = recording.metadata.recordingId;
                if (string.IsNullOrWhiteSpace(id)) continue;

                if (!recording.metadata.valid)
                {
                    // 無効フラグ付きの録画は刺激として使えない（§1）。
                    // 黙って採用すると、再センタリング後の座標系で取った運動を刺激にしてしまう。
                    invalid.Add($"{id} ({Path.GetFileName(path)}): {recording.metadata.invalidReason}");
                    continue;
                }

                // 同じ recordingId が複数あれば、新しいほう（一覧の後ろ）で上書きする。
                pathById[id] = path;
            }

            foreach (string id in EffectiveStimulusIds)
            {
                if (pathById.ContainsKey(id)) found.Add(id);
                else missing.Add(id);
            }

            // 宣言した刺激がすべて揃っているか。本数そのものは問わない。
            // 本数が割付に足りるかは CounterbalanceDesign 側の問題で、
            // ここで 3 本固定にすると条件を減らした構成を弾いてしまう。
            IsComplete = missing.Count == 0 && DeclaredCount > 0;

            LastScanSummary =
                $"見つかった刺激 {found.Count}/{DeclaredCount}" +
                (stimulusIdSource == StimulusIdSource.SyntheticVariant && settings != null
                    ? $"（変種 {settings.SyntheticStimulusVariant}: " +
                      $"{string.Join(" / ", EffectiveStimulusIds)}）"
                    : "") +
                (missing.Count > 0 ? $"、不足: {string.Join(", ", missing)}" : "") +
                (invalid.Count > 0 ? $"、無効フラグ付きで除外: {string.Join(" / ", invalid)}" : "");

            if (IsComplete)
            {
                // どの刺激で走っているかを毎回出す。変種を切り替えたつもりで
                // 前のまま走っていても気づけるようにする。
                Debug.Log($"[{nameof(StimulusCatalog)}] {LastScanSummary}");
                return;
            }

            // 足りないときは「何をすれば用意できるか」まで出す。
            // ID だけ出しても、生成メニューを知らなければ手が止まる。
            string remedy = stimulusIdSource == StimulusIdSource.SyntheticVariant
                ? "Following Triangle > Device (Quest) > Build Preview Scene を実行すると生成されます。"
                : "実機の記録モード（RecorderDevice）で撮影し、Recording Id を一致させてください。";

            Debug.LogError($"[{nameof(StimulusCatalog)}] {LastScanSummary}\n{remedy}");
        }

        /// <summary>
        /// 刺激番号（0 始まり）から録画を読み込む。
        /// </summary>
        public bool TryLoad(int stimulusIndex, out RecordingFile recording, out string stimulusId,
            out string path, out string error)
        {
            recording = null;
            stimulusId = null;
            path = null;

            if (!scanned) Scan();

            var ids = EffectiveStimulusIds;
            if (ids.Length == 0)
            {
                error = "刺激 ID が 1 つも設定されていません。";
                return false;
            }

            // 刺激が 3 本揃っていない場合でも、エディタ検証のために循環させて動かす。
            // ただし IsComplete が false のまま本番データを取ってはならない。
            // その状態は CSV ヘッダの stimulus_catalog_complete に残る。
            stimulusId = ids[stimulusIndex % ids.Length];

            if (!pathById.TryGetValue(stimulusId, out path))
            {
                // 宣言した ID が見つからないときは、走査で見つかった何かで代用する。
                // これも検証用の逃げ道であり、IsComplete は false のまま。
                foreach (var pair in pathById)
                {
                    stimulusId = pair.Key;
                    path = pair.Value;
                    break;
                }

                if (path == null)
                {
                    error = $"録画が 1 つもありません: {RecordingStorage.DirectoryFor(settings)}";
                    return false;
                }
            }

            return RecordingStorage.TryLoad(path, out recording, out error);
        }
    }
}
