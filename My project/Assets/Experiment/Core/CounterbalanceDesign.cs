using System;
using System.Text;

namespace FollowingTriangle.Core
{
    /// <summary>
    /// 有効な条件の数に応じて割付を決める（仕様書 §5.5 とその一般化）。
    ///
    /// 仕様書は 3 条件を前提に「条件順序と条件-刺激対応の両方をカウンターバランス」を
    /// 求めており、3 次のグレコ・ラテン方格でそれが同時に成立する（<see cref="GraecoLatinSquare"/>）。
    ///
    /// 条件を減らすとこれが崩れる。特に **2 条件では直交する 2 つのラテン方格が存在しない**
    /// （2 次のグレコ・ラテン方格は存在しない。よく知られた事実）。したがって
    /// 条件順序と条件-刺激対応を 1 周期で同時に均衡させることは原理的に不可能である。
    ///
    /// ここでの扱い
    ///   * 条件の提示順序は巡回ラテン方格で均衡させる（n 名で各条件が各位置に 1 回）
    ///   * 刺激の提示順序も巡回ラテン方格で均衡させる（S 名で各刺激が各位置に 1 回）
    ///   * 条件-刺激の組の均衡は**保証しない**。実際の出現回数は
    ///     <see cref="Describe"/> が数えて表示するので、使う前に目で確認すること
    ///   * 両方が揃う周期は lcm(n, S) 名
    ///
    /// 3 条件・3 刺激のときは従来どおりグレコ・ラテン方格に委譲し、挙動を変えない。
    /// </summary>
    public static class CounterbalanceDesign
    {
        /// <summary>
        /// 被験者番号から試行の並びを決める。
        /// 同じ入力なら必ず同じ並びが返る（乱数も実行時状態も使わない）。
        /// </summary>
        /// <param name="enabledConditions">有効な条件。提示順はこの配列の順序に依存しない。</param>
        /// <param name="stimulusCount">刺激の本数。</param>
        public static TrialAssignment[] For(
            int participantNumber, Condition[] enabledConditions, int stimulusCount)
        {
            if (participantNumber < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(participantNumber), participantNumber,
                    "被験者番号は 1 以上である必要があります。");
            }

            if (enabledConditions == null || enabledConditions.Length == 0)
            {
                throw new ArgumentException(
                    "有効な条件が 1 つもありません。少なくとも 1 つ有効にしてください。",
                    nameof(enabledConditions));
            }

            if (stimulusCount < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(stimulusCount), stimulusCount, "刺激は 1 本以上必要です。");
            }

            // 仕様書どおりの構成が使える場合はそちらに委譲する。
            if (IsFullSpecDesign(enabledConditions, stimulusCount))
            {
                return GraecoLatinSquare.For(participantNumber);
            }

            int n = enabledConditions.Length;
            int row = (participantNumber - 1) % n;
            var assignments = new TrialAssignment[n];

            for (int position = 0; position < n; position++)
            {
                // 条件順序：巡回ラテン方格。n 名で各条件が各位置にちょうど 1 回。
                var condition = enabledConditions[(row + position) % n];

                // 刺激順序：被験者ごとにずらす巡回。S 名で各刺激が各位置にちょうど 1 回。
                int stimulusIndex = (participantNumber - 1 + position) % stimulusCount;

                assignments[position] = new TrialAssignment(position, condition, stimulusIndex);
            }

            return assignments;
        }

        /// <summary>仕様書 §5.5 そのままの構成（3 条件・3 刺激）か。</summary>
        public static bool IsFullSpecDesign(Condition[] enabledConditions, int stimulusCount) =>
            enabledConditions != null
            && enabledConditions.Length == GraecoLatinSquare.Order
            && stimulusCount == GraecoLatinSquare.Order;

        /// <summary>割付が 1 周して戻るまでの被験者数。被験者数はこの倍数にすること。</summary>
        public static int CycleLength(Condition[] enabledConditions, int stimulusCount)
        {
            if (IsFullSpecDesign(enabledConditions, stimulusCount)) return GraecoLatinSquare.Order;

            return LeastCommonMultiple(enabledConditions.Length, stimulusCount);
        }

        private static int LeastCommonMultiple(int a, int b)
        {
            int gcd = a, other = b;
            while (other != 0)
            {
                int remainder = gcd % other;
                gcd = other;
                other = remainder;
            }

            return a / gcd * b;
        }

        /// <summary>
        /// 割付表を人間が読める形にする。実験前に紙で確認するため。
        ///
        /// 条件-刺激の組の出現回数も数えて出す。均衡していると主張するのではなく、
        /// 実際の回数を見せて使う側が判断できるようにする。
        /// </summary>
        public static string Describe(Condition[] enabledConditions, int stimulusCount)
        {
            if (IsFullSpecDesign(enabledConditions, stimulusCount))
            {
                return GraecoLatinSquare.DescribeCycle();
            }

            int n = enabledConditions.Length;
            int cycle = CycleLength(enabledConditions, stimulusCount);
            var builder = new StringBuilder();

            builder.AppendLine(
                $"割付（有効な条件 {n} / 刺激 {stimulusCount} 本、{cycle} 名 1 周期）");
            builder.AppendLine(
                "有効な条件: " + string.Join(", ", Array.ConvertAll(enabledConditions, c => c.ToString())));
            builder.AppendLine();

            builder.Append("被験者番号");
            for (int position = 0; position < n; position++) builder.Append($"  {position + 1}試行目    ");
            builder.AppendLine();

            // 条件-刺激の組の出現回数。
            var pairCounts = new int[n, stimulusCount];

            for (int participant = 1; participant <= cycle; participant++)
            {
                builder.Append($"{participant,8}  ");

                foreach (var assignment in For(participant, enabledConditions, stimulusCount))
                {
                    builder.Append($"  {assignment.Condition}/S{assignment.StimulusIndex + 1}     ");

                    int conditionIndex = Array.IndexOf(enabledConditions, assignment.Condition);
                    pairCounts[conditionIndex, assignment.StimulusIndex]++;
                }

                builder.AppendLine();
            }

            builder.AppendLine();
            builder.AppendLine("条件 x 刺激 の出現回数（1 周期ぶん）");
            builder.Append("          ");
            for (int s = 0; s < stimulusCount; s++) builder.Append($"  S{s + 1}");
            builder.AppendLine();

            bool balanced = true;
            int first = pairCounts[0, 0];

            for (int c = 0; c < n; c++)
            {
                builder.Append($"  {enabledConditions[c],8}");
                for (int s = 0; s < stimulusCount; s++)
                {
                    builder.Append($"  {pairCounts[c, s],2}");
                    if (pairCounts[c, s] != first) balanced = false;
                }

                builder.AppendLine();
            }

            builder.AppendLine();

            if (balanced)
            {
                builder.AppendLine(
                    $"すべての組が {first} 回ずつ。この周期では条件-刺激対応も均衡している。");
            }
            else
            {
                builder.AppendLine(
                    "**組の出現回数が揃っていない。** 条件-刺激対応は均衡していないので、" +
                    "刺激を要因として扱う解析はできない。");
            }

            if (n == 2)
            {
                builder.AppendLine(
                    "注意: 2 次のグレコ・ラテン方格は存在しないため、条件順序と" +
                    "条件-刺激対応を 1 周期で同時に均衡させることは原理的にできない。");
            }

            builder.AppendLine($"被験者数は {cycle} の倍数にすること。");
            return builder.ToString();
        }
    }
}
