using System;
using System.Collections.Generic;
using UnityEngine;

namespace FullBodyFollow
{
    public enum QuaternionOrder { XYZW, WXYZ }
    public enum RotationSpace { Local, Global }
    public enum HeadOffsetSpace { Gravity, HeadLocal }
    public enum PlacementMode { StartPose, Room }
    public enum InputKind { Rebocap, Synthetic, File }
    public enum MotionKind { TPose, Sine, Stepping }

    [Serializable] public sealed class PoseConvention
    {
        public QuaternionOrder order;
        public RotationSpace rotationSpace;
        public bool hardwareVerified;
        public string verificationNote = "";
    }

    [Serializable] public sealed class RawFrame
    {
        public long index;
        public double recvTime;
        public long tpMs;
        public int staticIndex = -1;
        public Vector3 trans;
        public float[] q = new float[96];
        public int callbackThreadId;
        public RawFrame Copy() => new RawFrame { index = index, recvTime = recvTime, tpMs = tpMs,
            staticIndex = staticIndex, trans = trans, q = (float[])q.Clone(), callbackThreadId = callbackThreadId };
        public static RawFrame Identity(Vector3 pelvis, long timeMs = 0)
        {
            var f = new RawFrame { trans = pelvis, tpMs = timeMs };
            for (int i = 0; i < 24; i++) f.q[i * 4 + 3] = 1;
            return f;
        }
    }

    [Serializable] public sealed class VertexDefinition
    {
        public bool useWrists;
        public bool useFootJoints;
        public Vector3 headOffset;
        public HeadOffsetSpace headOffsetSpace;
    }

    [Serializable] public sealed class BodyMeasurements
    {
        public float height, shoulderWidth, hipWidth;
        public float upperArm, forearm, hand, thigh, shank, ankleHeight, footLength, footWidth;
        public float pelvisToSpine1, spine1ToSpine2, spine2ToSpine3, spine3ToNeck, neckToHead;
        public float collarWidth, collarRise, shoulderRise, hipDrop, ankleToToe, heelBehindAnkle;
        public string provenance = "Measured in metres; no inferred anthropometric ratios";
    }

    [Serializable] public sealed class Skeleton
    {
        public Vector3[] offsets = new Vector3[24];
        public BodyMeasurements measurements = new BodyMeasurements();
        public bool mockOnly;
        public string provenance = "";
        public void Validate()
        {
            if (offsets == null || offsets.Length != 24) throw new ArgumentException("Skeleton requires 24 offsets.");
            foreach (var o in offsets) PoseMath.RequireFinite(o);
            if (offsets[0] != Vector3.zero) throw new ArgumentException("Root offset must be zero (Trans is the root position).");
            for (int i = 1; i < 24; i++)
                if (offsets[i].sqrMagnitude < 1e-10f) throw new ArgumentException("Missing offset for joint " + i);
        }
        public static Skeleton FromMeasurements(BodyMeasurements m)
        {
            float[] required = { m.height, m.shoulderWidth, m.hipWidth, m.upperArm, m.forearm, m.hand,
                m.thigh, m.shank, m.ankleHeight, m.footLength, m.footWidth, m.pelvisToSpine1,
                m.spine1ToSpine2, m.spine2ToSpine3, m.spine3ToNeck, m.neckToHead, m.collarWidth, m.ankleToToe };
            foreach (float x in required) if (!float.IsFinite(x) || x <= 0) throw new ArgumentException("All required body measurements must be positive metres.");
            if (m.shoulderWidth <= m.collarWidth || m.heelBehindAnkle < 0 || m.heelBehindAnkle >= m.footLength)
                throw new ArgumentException("Invalid collar/shoulder or heel/foot dimensions.");
            var s = new Skeleton { measurements = m, provenance = m.provenance };
            var o = s.offsets;
            o[1] = new Vector3(-m.hipWidth / 2, -m.hipDrop, 0); o[2] = new Vector3(m.hipWidth / 2, -m.hipDrop, 0);
            o[3] = Vector3.up * m.pelvisToSpine1; o[6] = Vector3.up * m.spine1ToSpine2;
            o[9] = Vector3.up * m.spine2ToSpine3; o[12] = Vector3.up * m.spine3ToNeck; o[15] = Vector3.up * m.neckToHead;
            o[4] = o[5] = Vector3.down * m.thigh; o[7] = o[8] = Vector3.down * m.shank;
            o[10] = o[11] = Vector3.forward * m.ankleToToe;
            o[13] = new Vector3(-m.collarWidth / 2, m.collarRise, 0); o[14] = new Vector3(m.collarWidth / 2, m.collarRise, 0);
            o[16] = new Vector3(-(m.shoulderWidth - m.collarWidth) / 2, m.shoulderRise, 0);
            o[17] = new Vector3((m.shoulderWidth - m.collarWidth) / 2, m.shoulderRise, 0);
            o[18] = Vector3.left * m.upperArm; o[19] = Vector3.right * m.upperArm;
            o[20] = Vector3.left * m.forearm; o[21] = Vector3.right * m.forearm;
            o[22] = Vector3.left * m.hand; o[23] = Vector3.right * m.hand;
            s.Validate(); return s;
        }
        public static Skeleton Mock()
        {
            var s = FromMeasurements(new BodyMeasurements { height = 1.75f, shoulderWidth = .4f, hipWidth = .2f,
                upperArm = .28f, forearm = .25f, hand = .09f, thigh = .43f, shank = .43f, ankleHeight = .08f,
                footLength = .25f, footWidth = .1f, pelvisToSpine1 = .1f, spine1ToSpine2 = .12f,
                spine2ToSpine3 = .12f, spine3ToNeck = .12f, neckToHead = .15f,
                collarWidth = .16f, collarRise = .06f, shoulderRise = .02f, hipDrop = .04f,
                ankleToToe = .15f, heelBehindAnkle = .06f, provenance = "Synthetic test fixture; NOT anthropometric defaults" });
            s.mockOnly = true; return s;
        }
    }

    [Serializable] public struct RoomTransform
    {
        public float yawDegrees;
        public Vector3 translation;
        public Quaternion Rotation => Quaternion.AngleAxis(yawDegrees, Vector3.up);
        public Vector3 Apply(Vector3 p) => Rotation * p + translation;
        public Quaternion Apply(Quaternion q) => Rotation * q;
    }

    [Serializable] public sealed class Baseline
    {
        public double startTime, endTime;
        public int samples;
        public Vector3 pelvis, head, hmdPosition;
        public float pelvisYaw, headYaw, hmdYaw;
        public float heightDifference;
    }

    [Serializable] public sealed class ClientChecklist
    {
        public string mode = "PC";
        public bool sixAxis, antiMagnetic, aiEngine, groundIk, autoReset, doubleTapReset;
        public float magneticTolerance, bufferMs;
        public string magneticCalibrationUtc = "";
        public bool confirmed;
        public void Validate()
        {
            if (!confirmed || mode != "PC" || autoReset || doubleTapReset || string.IsNullOrWhiteSpace(magneticCalibrationUtc))
                throw new InvalidOperationException("Confirm PC client settings, reset options OFF, and magnetic calibration date.");
        }
    }

    [Serializable] public sealed class Appearance
    {
        public float sphereDiameter = .03f, edgeWidth = .01f;
        public Color selfColor = Color.black, otherColor = Color.white;
        public Color floorColor = new Color(.42f,.42f,.42f), gridColor = new Color(.37f,.37f,.37f), skyColor = new Color(.5f,.5f,.5f);
        public float floorSize = 100, gridSpacing = .5f, gridWidth = .008f;
    }

    [Serializable] public sealed class AppConfig
    {
        public uint port = 7690;
        public InputKind input = InputKind.Rebocap;
        public MotionKind motion = MotionKind.Sine;
        public PoseConvention convention = new PoseConvention();
        public VertexDefinition vertices = new VertexDefinition();
        public Skeleton skeleton = new Skeleton();
        public ClientChecklist client = new ClientChecklist();
        public Appearance appearance = new Appearance();
        public DisplayState display = new DisplayState();
        public PlacementMode placement;
        public Vector3 eyeOffset;
        public float discontinuityThreshold = .2f, headWarningThreshold = .05f;
        public double countdownSeconds = 3;
        public string registrationAxes = "";
        public bool registrationVerified;
        public bool performerWearsHmd = true;
        public string participantId = "", performerId = "";
        public int trialIndex = 1;
        public string replayDirectory = "";
    }

    public static class JsonCopy
    {
        public static T Of<T>(T value) => JsonUtility.FromJson<T>(JsonUtility.ToJson(value));
    }
}
