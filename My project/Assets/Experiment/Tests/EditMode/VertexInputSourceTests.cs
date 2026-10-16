using System.Collections.Generic;
using FollowingTriangle.Core;
using NUnit.Framework;
using UnityEngine;

namespace FollowingTriangle.Tests
{
    /// <summary>
    /// 手の頂点の入力源（ハンドトラッキング / コントローラ）。
    ///
    /// 入力源が変わると頂点の定義そのものが変わる。
    ///   ハンドトラッキング  中指 MCP（§2.3 既定）
    ///   コントローラ        追跡原点＝握った拳のあたり
    /// どちらも §2.1 の「手首または MCP」の幅に入るが、同じ点ではない。
    /// **演者 A と被験者 B で入力源が違う記録を比較すると、追従誤差に
    /// 系統的なオフセットが乗る。** 後から判別できるよう記録に残すことを固定する。
    /// </summary>
    public class VertexInputSourceTests
    {
        private const float SampleRateHz = 72f;

        private ExperimentSettings settings;

        [SetUp]
        public void SetUp() => settings = SettingsEditing.CreateDefault();

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(settings);

        [Test]
        public void Default_IsControllers()
        {
            // ハンドトラッキングの処理負荷が大きいため既定をコントローラにした。
            Assert.That(settings.VertexInputSource, Is.EqualTo(VertexInputSource.Controllers));
        }

        [Test]
        public void ControllerVertexOffset_DefaultsToZero()
        {
            // 既定では追跡原点をそのまま頂点にする。中指 MCP 相当へ寄せる値は
            // 実測して決めるものなので、根拠のない数値を既定にしない。
            Assert.That(settings.ControllerVertexOffset, Is.EqualTo(Vector3.zero));
        }

        [Test]
        public void TrialCsvHeader_RecordsTheInputSource()
        {
            var header = new TrialLogHeader
            {
                vertexInputSource = VertexInputSource.Controllers.ToString(),
                handVertexBone = HandVertexBone.MiddleMcp.ToString(),
            };

            string csv = TrialCsvWriter.Write(header, new List<TrialLogRow>());

            Assert.That(csv, Does.Contain("vertex_input_source"));
            Assert.That(csv, Does.Contain("Controllers"));
        }

        [Test]
        public void SyntheticRecording_IsMarkedSoItCannotBeMistakenForADeviceRecording()
        {
            var schedule = RecordingSchedule.FromSettings(settings);
            var motion = new SyntheticMotion(SyntheticMotionParameters.Default, schedule);
            var recording = SyntheticRecordingBuilder.Build(motion, SampleRateHz, "qt1");

            Assert.That(recording.metadata.vertexInputSource, Is.EqualTo("SYNTHETIC"),
                "合成刺激は実機の入力源を持たない");
        }

        [TestCase(VertexInputSource.HandTracking)]
        [TestCase(VertexInputSource.Controllers)]
        public void InputSource_SurvivesARoundTripThroughTheRecordingFile(VertexInputSource source)
        {
            var schedule = RecordingSchedule.FromSettings(settings);
            var motion = new SyntheticMotion(SyntheticMotionParameters.Default, schedule);
            var recording = SyntheticRecordingBuilder.Build(motion, SampleRateHz, "qt1");

            recording.metadata.vertexInputSource = source.ToString();

            string json = RecordingSerializer.ToJson(recording, prettyPrint: false);
            Assert.That(RecordingSerializer.TryFromJson(json, out var loaded, out string error),
                Is.True, error);

            Assert.That(loaded.metadata.vertexInputSource, Is.EqualTo(source.ToString()));
        }
    }
}
