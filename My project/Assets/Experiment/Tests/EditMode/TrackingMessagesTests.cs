using FollowingTriangle.Core;
using NUnit.Framework;

namespace FollowingTriangle.Tests
{
    /// <summary>
    /// トラッキング不能時の文言。
    ///
    /// 原因を区別せずに「取得できていません」とだけ出していたため、
    /// 実機をかぶっている人しか症状を見られない状況で切り分けができなかった。
    /// 理由を添えること、かつ理由が無い場合も文言が壊れないことを固定する。
    /// </summary>
    public class TrackingMessagesTests
    {
        [Test]
        public void WithReason_KeepsBothTheHeadlineAndTheReason()
        {
            string message = TrackingMessages.Unavailable("左手: 追跡されていません");

            Assert.That(message, Does.StartWith(TrackingMessages.Generic),
                "見出しは従来どおり先頭に置く");
            Assert.That(message, Does.Contain("左手: 追跡されていません"));
            Assert.That(message, Does.Contain("\n"), "理由は改行して別行に出す");
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("\n")]
        public void WithoutReason_FallsBackToTheGenericMessage(string reason)
        {
            // 理由を持たない供給元（録画再生など）でも文言が壊れないこと。
            // 末尾に裸の改行が残ると HUD に空行が出る。
            Assert.That(TrackingMessages.Unavailable(reason),
                Is.EqualTo(TrackingMessages.Generic));
        }

        [Test]
        public void Reason_IsTrimmed()
        {
            string message = TrackingMessages.Unavailable("  右手: 視野外  ");

            Assert.That(message, Is.EqualTo(TrackingMessages.Generic + "\n右手: 視野外"));
        }
    }
}
