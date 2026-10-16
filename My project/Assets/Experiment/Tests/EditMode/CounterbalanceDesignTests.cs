using System;
using System.Collections.Generic;
using FollowingTriangle.Core;
using NUnit.Framework;

namespace FollowingTriangle.Tests
{
    /// <summary>
    /// 条件を減らしたときの割付（仕様書 §5.5 とその一般化）。
    ///
    /// 3 条件なら 3 次のグレコ・ラテン方格で「条件順序」「刺激順序」
    /// 「条件-刺激対応」の 3 つが同時に均衡する。条件を減らすとこれが崩れる。
    /// とくに **2 次のグレコ・ラテン方格は存在しない**ので、2 条件では
    /// 条件順序と条件-刺激対応を 1 周期で同時に均衡させることは原理的にできない。
    ///
    /// ここでは「均衡している」と主張するのではなく、実際に数えて確かめる。
    /// </summary>
    public class CounterbalanceDesignTests
    {
        private static readonly Condition[] All =
            { Condition.C1, Condition.C2, Condition.C3 };

        private static readonly Condition[] WithoutC2 =
            { Condition.C1, Condition.C3 };

        // ------------------------------------------------------------------
        // 3 条件のときは従来の挙動を変えない
        // ------------------------------------------------------------------

        [Test]
        public void ThreeConditions_MatchTheGraecoLatinSquareExactly()
        {
            for (int participant = 1; participant <= 9; participant++)
            {
                var viaDesign = CounterbalanceDesign.For(participant, All, 3);
                var viaSquare = GraecoLatinSquare.For(participant);

                Assert.That(viaDesign.Length, Is.EqualTo(viaSquare.Length));

                for (int i = 0; i < viaDesign.Length; i++)
                {
                    Assert.That(viaDesign[i].Condition, Is.EqualTo(viaSquare[i].Condition),
                        $"被験者 {participant} の {i + 1} 試行目の条件");
                    Assert.That(viaDesign[i].StimulusIndex, Is.EqualTo(viaSquare[i].StimulusIndex),
                        $"被験者 {participant} の {i + 1} 試行目の刺激");
                }
            }
        }

        [Test]
        public void ThreeConditions_AreRecognisedAsTheSpecDesign()
        {
            Assert.That(CounterbalanceDesign.IsFullSpecDesign(All, 3), Is.True);
            Assert.That(CounterbalanceDesign.CycleLength(All, 3), Is.EqualTo(3));
        }

        // ------------------------------------------------------------------
        // 条件を減らしたとき
        // ------------------------------------------------------------------

        [Test]
        public void SkippingC2_LeavesTwoTrialsPerParticipant()
        {
            var assignments = CounterbalanceDesign.For(1, WithoutC2, 3);

            Assert.That(assignments.Length, Is.EqualTo(2));
            Assert.That(CounterbalanceDesign.IsFullSpecDesign(WithoutC2, 3), Is.False,
                "2 条件は仕様書 §5.5 の構成ではない");
        }

        [Test]
        public void SkippingC2_NeverPresentsC2()
        {
            for (int participant = 1; participant <= 12; participant++)
            {
                foreach (var assignment in CounterbalanceDesign.For(participant, WithoutC2, 3))
                {
                    Assert.That(assignment.Condition, Is.Not.EqualTo(Condition.C2));
                }
            }
        }

        /// <summary>
        /// 条件の提示順序は均衡する。n 名で各条件が各位置にちょうど 1 回。
        /// 巡回ラテン方格なので条件数に関わらず成立する。
        /// </summary>
        [TestCase(2)]
        [TestCase(3)]
        public void ConditionOrder_IsBalancedWithinOneCycleOfConditions(int conditionCount)
        {
            var conditions = conditionCount == 2 ? WithoutC2 : All;
            var counts = new Dictionary<string, int>();

            for (int participant = 1; participant <= conditionCount; participant++)
            {
                foreach (var a in CounterbalanceDesign.For(participant, conditions, 3))
                {
                    string key = a.Position + ":" + a.Condition;
                    counts.TryGetValue(key, out int current);
                    counts[key] = current + 1;
                }
            }

            foreach (var condition in conditions)
            {
                for (int position = 0; position < conditionCount; position++)
                {
                    counts.TryGetValue(position + ":" + condition, out int count);
                    Assert.That(count, Is.EqualTo(1),
                        $"{condition} が {position + 1} 番目に現れた回数");
                }
            }
        }

        /// <summary>
        /// 刺激の提示順序も均衡する。刺激の本数ぶんの被験者で各刺激が各位置に 1 回。
        /// </summary>
        [Test]
        public void StimulusOrder_IsBalancedWithinOneCycleOfStimuli()
        {
            const int stimulusCount = 3;
            var counts = new Dictionary<string, int>();

            for (int participant = 1; participant <= stimulusCount; participant++)
            {
                foreach (var a in CounterbalanceDesign.For(participant, WithoutC2, stimulusCount))
                {
                    string key = a.Position + ":" + a.StimulusIndex;
                    counts.TryGetValue(key, out int current);
                    counts[key] = current + 1;
                }
            }

            for (int position = 0; position < WithoutC2.Length; position++)
            {
                for (int stimulus = 0; stimulus < stimulusCount; stimulus++)
                {
                    counts.TryGetValue(position + ":" + stimulus, out int count);
                    Assert.That(count, Is.EqualTo(1),
                        $"S{stimulus + 1} が {position + 1} 番目に現れた回数");
                }
            }
        }

        [Test]
        public void CycleLength_IsTheLeastCommonMultipleOfConditionsAndStimuli()
        {
            // 2 条件 x 3 刺激 → 6 名で両方が 1 周する。
            Assert.That(CounterbalanceDesign.CycleLength(WithoutC2, 3), Is.EqualTo(6));

            // 1 条件 x 3 刺激 → 3 名。
            Assert.That(
                CounterbalanceDesign.CycleLength(new[] { Condition.C1 }, 3), Is.EqualTo(3));
        }

        /// <summary>
        /// 2 条件 x 3 刺激の 1 周期（6 名）で、条件-刺激の組が実際に何回出るか。
        ///
        /// 主張ではなく計算で確かめる。6 名 x 2 試行 = 12 枠を 6 通りの組で分けるので、
        /// 均衡していれば各組 2 回になる。崩れたら設計を変えたということなので、
        /// 気づけるように固定する。
        /// </summary>
        [Test]
        public void ConditionStimulusPairs_OverAFullCycle_AppearEquallyOften()
        {
            const int stimulusCount = 3;
            int cycle = CounterbalanceDesign.CycleLength(WithoutC2, stimulusCount);
            var counts = new Dictionary<string, int>();

            for (int participant = 1; participant <= cycle; participant++)
            {
                foreach (var a in CounterbalanceDesign.For(participant, WithoutC2, stimulusCount))
                {
                    string key = a.Condition + ":" + a.StimulusIndex;
                    counts.TryGetValue(key, out int current);
                    counts[key] = current + 1;
                }
            }

            int totalSlots = 0;
            foreach (int count in counts.Values) totalSlots += count;

            Assert.That(totalSlots, Is.EqualTo(cycle * WithoutC2.Length),
                "全枠が数えられている");
            Assert.That(counts.Count, Is.EqualTo(WithoutC2.Length * stimulusCount),
                "6 通りの組すべてが現れる");

            foreach (var entry in counts)
            {
                Assert.That(entry.Value, Is.EqualTo(2), $"{entry.Key} の回数");
            }
        }

        // ------------------------------------------------------------------
        // 入力の検証
        // ------------------------------------------------------------------

        [Test]
        public void NoEnabledConditions_IsRejected()
        {
            Assert.Throws<ArgumentException>(
                () => CounterbalanceDesign.For(1, new Condition[0], 3));
        }

        [Test]
        public void ParticipantNumberBelowOne_IsRejected()
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => CounterbalanceDesign.For(0, All, 3));
        }

        [Test]
        public void SameParticipant_AlwaysGetsTheSameAssignment()
        {
            // 中断して再開しても割付が変わらないこと。乱数を使っていないことの確認。
            var first = CounterbalanceDesign.For(7, WithoutC2, 3);
            var second = CounterbalanceDesign.For(7, WithoutC2, 3);

            for (int i = 0; i < first.Length; i++)
            {
                Assert.That(first[i].Condition, Is.EqualTo(second[i].Condition));
                Assert.That(first[i].StimulusIndex, Is.EqualTo(second[i].StimulusIndex));
            }
        }

        // ------------------------------------------------------------------
        // 表示
        // ------------------------------------------------------------------

        [Test]
        public void Describe_WarnsThatTwoConditionsCannotBeFullyOrthogonal()
        {
            string text = CounterbalanceDesign.Describe(WithoutC2, 3);

            Assert.That(text, Does.Contain("C1"));
            Assert.That(text, Does.Contain("C3"));
            Assert.That(text, Does.Not.Contain("C2"));
            Assert.That(text, Does.Contain("2 次のグレコ・ラテン方格は存在しない"),
                "原理的な制約を明示する");
            Assert.That(text, Does.Contain("6 の倍数"), "必要な被験者数を出す");
        }

        [Test]
        public void Describe_ForThreeConditions_UsesTheSpecTable()
        {
            string text = CounterbalanceDesign.Describe(All, 3);

            Assert.That(text, Does.Contain("グレコ・ラテン方格"));
            Assert.That(text, Does.Contain("3 の倍数"));
        }
    }
}
