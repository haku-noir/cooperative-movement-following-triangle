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
        // Body-surface dimensions used only by the contact calibration (docs/fullbody_follow_spec.md §2.4.2). 0 = not measured.
        public float handThickness, ankleBreadth;
        public string provenance = "Measured in metres; no inferred anthropometric ratios";
        public LandmarkMeasurements landmarks = new LandmarkMeasurements();
        public ContactAdjustment contactAdjustment = new ContactAdjustment();
    }

    // Which lengths a contact calibration replaced, and the measured values they replaced (§2.4.2).
    [Serializable] public sealed class ContactAdjustment
    {
        public bool applied;
        public string session = "", appliedUtc = "";
        public string[] names = Array.Empty<string>();
        public float[] measured = Array.Empty<float>(), estimated = Array.Empty<float>();
        public int contacts;
        public float rmsBefore, rmsAfter;
        /// <summary>The measurements as they were measured: every length a contact calibration replaced is put back.</summary>
        public static BodyMeasurements Measured(BodyMeasurements m)
        {
            var copy = JsonCopy.Of(m); var a = m.contactAdjustment;
            if (a != null && a.applied)
                for (int i = 0; i < a.names.Length; i++) typeof(BodyMeasurements).GetField(a.names[i]).SetValue(copy, a.measured[i]);
            copy.contactAdjustment = new ContactAdjustment();
            return copy;
        }
    }

    // File exported by Tools/body_measure.html. Values are metres.
    [Serializable] public sealed class LandmarkFile
    {
        public const string Format = "fullbodyfollow-landmarks", ConventionId = "landmarks-v1";
        public string format = "", convention = "", unit = "", subjectId = "", measuredAt = "", measuredBy = "", note = "";
        public LandmarkMeasurements landmarks;
        public static LandmarkFile Parse(string json)
        {
            var file = JsonUtility.FromJson<LandmarkFile>(json);
            if (file == null || file.format != Format || file.landmarks == null) throw new ArgumentException("Not a landmark file exported by Tools/body_measure.html.");
            if (file.convention != ConventionId) throw new ArgumentException("Unsupported landmark convention: " + file.convention);
            if (file.unit != "m") throw new ArgumentException("Landmark file values must be metres.");
            return file;
        }
        public BodyMeasurements ToBodyMeasurements()
        {
            var m = landmarks.ToBodyMeasurements();
            m.provenance = LandmarkMeasurements.Convention + " | file: subject=" + subjectId + ", measured=" + measuredAt + ", by=" + measuredBy + (string.IsNullOrEmpty(note) ? "" : ", note=" + note);
            return m;
        }
    }

    // Surface-landmark measurements (docs/fullbody_follow_spec.md §2.4.1). Heights are from the floor, standing upright.
    [Serializable] public sealed class LandmarkMeasurements
    {
        public const string Convention = "landmarks-v1: heights from floor; spine = (C7 height - trochanter height) in 4 equal parts; hipDrop = 0; shoulderRise = 0; hipWidth = ASIS breadth; shoulderWidth = acromion breadth; collarWidth = breadth between the sternal ends of the clavicles";
        public bool used;
        public float stature, ankleHeight, kneeHeight, trochanterHeight, c7Height, acromionHeight, earHeight;
        public float acromionBreadth, asisBreadth, sternalBreadth, upperArm, forearm, hand;
        public float footLength, footWidth, heelBehindAnkle, ankleToToe;
        // Caliper measurements for the contact calibration (§2.4.2). Optional: 0 = not measured; they do not enter the 22 fields.
        public float handThickness, ankleBreadth;
        public BodyMeasurements ToBodyMeasurements()
        {
            foreach (float x in new[] { handThickness, ankleBreadth })
                if (!float.IsFinite(x) || x < 0) throw new ArgumentException("Hand thickness and ankle breadth must be positive metres, or 0 when not measured.");
            foreach (float x in new[] { stature, ankleHeight, kneeHeight, trochanterHeight, c7Height, acromionHeight, earHeight,
                acromionBreadth, asisBreadth, sternalBreadth, upperArm, forearm, hand, footLength, footWidth, heelBehindAnkle, ankleToToe })
                if (!float.IsFinite(x) || x <= 0) throw new ArgumentException("Every landmark measurement must be a positive number of metres.");
            if (!(ankleHeight < kneeHeight && kneeHeight < trochanterHeight && trochanterHeight < c7Height && c7Height < earHeight && earHeight < stature))
                throw new ArgumentException("Landmark heights must increase: ankle < knee < trochanter < C7 < ear < stature.");
            float part = (c7Height - trochanterHeight) / 4, spine3Height = trochanterHeight + 3 * part;
            if (acromionHeight < spine3Height || acromionHeight >= earHeight)
                throw new ArgumentException("Acromion height must lie between the third spine joint (trochanter + 3/4 of trochanter-to-C7) and the ear.");
            if (acromionBreadth <= sternalBreadth) throw new ArgumentException("Acromion breadth must exceed the breadth between the sternal ends of the clavicles.");
            if (heelBehindAnkle >= footLength) throw new ArgumentException("Heel-to-ankle distance must be shorter than the foot length.");
            used = true;
            return new BodyMeasurements
            {
                height = stature, shoulderWidth = acromionBreadth, hipWidth = asisBreadth,
                upperArm = upperArm, forearm = forearm, hand = hand,
                thigh = trochanterHeight - kneeHeight, shank = kneeHeight - ankleHeight, ankleHeight = ankleHeight,
                footLength = footLength, footWidth = footWidth,
                pelvisToSpine1 = part, spine1ToSpine2 = part, spine2ToSpine3 = part, spine3ToNeck = part,
                neckToHead = earHeight - c7Height,
                collarWidth = sternalBreadth, collarRise = acromionHeight - spine3Height, shoulderRise = 0, hipDrop = 0,
                ankleToToe = ankleToToe, heelBehindAnkle = heelBehindAnkle,
                handThickness = handThickness, ankleBreadth = ankleBreadth,
                provenance = Convention, landmarks = this
            };
        }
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
            if(measurements==null)throw new ArgumentException("Body measurement record is missing.");
        }
        public static Skeleton FromMeasurements(BodyMeasurements m)
        {
            float[] required = { m.height, m.shoulderWidth, m.hipWidth, m.upperArm, m.forearm, m.hand,
                m.thigh, m.shank, m.ankleHeight, m.footLength, m.footWidth, m.pelvisToSpine1,
                m.spine1ToSpine2, m.spine2ToSpine3, m.spine3ToNeck, m.neckToHead, m.collarWidth, m.ankleToToe };
            foreach (float x in required) if (!float.IsFinite(x) || x <= 0) throw new ArgumentException("All required body measurements must be positive metres.");
            foreach(float x in new[]{m.collarRise,m.shoulderRise,m.hipDrop,m.heelBehindAnkle})
                if(!float.IsFinite(x) || x<0)throw new ArgumentException("Body offsets must be finite nonnegative metres.");
            if (m.shoulderWidth <= m.collarWidth || m.heelBehindAnkle < 0 || m.heelBehindAnkle >= m.footLength)
                throw new ArgumentException("Invalid collar/shoulder or heel/foot dimensions.");
            foreach (float x in new[] { m.handThickness, m.ankleBreadth })
                if (!float.IsFinite(x) || x < 0) throw new ArgumentException("Hand thickness and ankle breadth must be positive metres, or 0 when not measured.");
            var s = new Skeleton { measurements = m, provenance = m.provenance, offsets = OffsetsFor(m) };
            s.Validate(); return s;
        }
        /// <summary>The 24 offsets as a function of the measurements, without checking them. Every offset is linear in the measurements.</summary>
        public static Vector3[] OffsetsFor(BodyMeasurements m)
        {
            var o = new Vector3[24];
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
            return o;
        }
        public static Skeleton Mock()
        {
            var s = FromMeasurements(new BodyMeasurements { height = 1.75f, shoulderWidth = .4f, hipWidth = .2f,
                upperArm = .28f, forearm = .25f, hand = .09f, thigh = .43f, shank = .43f, ankleHeight = .08f,
                footLength = .25f, footWidth = .1f, pelvisToSpine1 = .1f, spine1ToSpine2 = .12f,
                spine2ToSpine3 = .12f, spine3ToNeck = .12f, neckToHead = .15f,
                collarWidth = .16f, collarRise = .06f, shoulderRise = .02f, hipDrop = .04f,
                ankleToToe = .15f, heelBehindAnkle = .06f, handThickness = .028f, ankleBreadth = .07f, provenance = "Synthetic test fixture; NOT anthropometric defaults" });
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
        public int samples, hmdSamples;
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
        // Where the values came from: "manual", or RebocapClientFiles.Source with the report of what was read.
        public string source = "manual", sourceNote = "";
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
        // Midpoint markers: explicit size and per-side colors, logged with the rest of the appearance.
        // Midpoint lines (inner pentagon) share the edge width and the side color.
        public float midpointDiameter = .03f;
        public Color selfMidpointColor = Color.black, otherMidpointColor = Color.white;
        public Color floorColor = new Color(.42f,.42f,.42f), gridColor = new Color(.37f,.37f,.37f), skyColor = new Color(.5f,.5f,.5f);
        public float floorSize = 100, gridSpacing = .5f, gridWidth = .008f;
    }

    [Serializable] public sealed class AppConfig
    {
        public uint port = 7690;
        // Connection id passed to the REBOCAP SDK. The client accepts one connection per id, and its own 3D view
        // already uses 0 (observed 2026-11-25 with the client installed on 2025-12-03), so the default is 1.
        public long sdkUid = 1;
        public InputKind input = InputKind.Rebocap;
        public MotionKind motion = MotionKind.Sine;
        public PoseConvention convention = new PoseConvention();
        public VertexDefinition vertices = new VertexDefinition();
        public Skeleton skeleton = new Skeleton();
        public ClientChecklist client = new ClientChecklist();
        public Appearance appearance = new Appearance();
        public DisplayState display = new DisplayState();
        public ContactSettings contact = new ContactSettings();
        // Playback of posture transitions with holds in between (docs/posture_transition_spec.md §6.4).
        public TransitionSettings transition = new TransitionSettings();
        public PlacementMode placement;
        public Vector3 eyeOffset;
        public float discontinuityThreshold = .2f, headWarningThreshold = .05f;
        // Editor mock only: distance between the two simulated eye viewpoints. Not a measurement of any person or headset.
        public float mockEyeSeparation = .063f;
        public double countdownSeconds = 3;
        public string registrationAxes = "";
        public bool registrationVerified;
        public bool performerWearsHmd = true;
        public string participantId = "", performerId = "";
        public int trialIndex = 1;
        public string replayDirectory = "";
        public void ValidateSettings()
        {
            if(convention==null || vertices==null || skeleton==null || client==null || appearance==null || display==null || contact==null || transition==null)
                throw new ArgumentException("Incomplete configuration.");
            contact.Validate();transition.Validate();
            if(port<1 || port>65535 || !Enum.IsDefined(typeof(InputKind),input) || !Enum.IsDefined(typeof(PlacementMode),placement) ||
                !Enum.IsDefined(typeof(QuaternionOrder),convention.order) || !Enum.IsDefined(typeof(RotationSpace),convention.rotationSpace))
                throw new ArgumentException("Invalid port or enum setting.");
            PoseMath.RequireFinite(vertices.headOffset);PoseMath.RequireFinite(eyeOffset);
            foreach(float v in new[]{discontinuityThreshold,headWarningThreshold,appearance.sphereDiameter,appearance.edgeWidth,appearance.midpointDiameter,appearance.floorSize,appearance.gridSpacing,appearance.gridWidth})
                if(!float.IsFinite(v) || v<=0)throw new ArgumentException("Thresholds and visual dimensions must be positive finite values.");
            if(!double.IsFinite(countdownSeconds) || countdownSeconds<0)throw new ArgumentException("Invalid countdown duration.");
            foreach(var side in new[]{display.self,display.other})
                if(side==null || side.vertices==null || side.edges==null || side.midpoints==null || side.midlines==null ||
                    side.vertices.Length!=5 || side.edges.Length!=10 || side.midpoints.Length!=10 || side.midlines.Length!=5)
                    throw new ArgumentException("Expected five vertices, ten edges, ten midpoints and five midpoint lines per side.");
            if(!float.IsFinite(mockEyeSeparation) || mockEyeSeparation<0)throw new ArgumentException("Mock eye separation must be a finite nonnegative distance.");
            foreach(var color in new[]{appearance.selfColor,appearance.otherColor,appearance.selfMidpointColor,appearance.otherMidpointColor,appearance.floorColor,appearance.gridColor,appearance.skyColor})
                if(!float.IsFinite(color.r) || !float.IsFinite(color.g) || !float.IsFinite(color.b) || color.r<0 || color.r>1 || color.g<0 || color.g>1 || color.b<0 || color.b>1)throw new ArgumentException("Colors require RGB values from zero to one.");
        }
    }

    public static class JsonCopy
    {
        public static T Of<T>(T value) => JsonUtility.FromJson<T>(JsonUtility.ToJson(value));
    }
}
