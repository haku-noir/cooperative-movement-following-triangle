using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace FullBodyFollow
{
    // Contact calibration (docs/fullbody_follow_spec.md §2.4.2): two points on the body surface are brought together,
    // and the segment lengths are estimated so that the same two points coincide in the computed body.
    public enum ContactPoint { LeftPalm, RightPalm, HeadTop, LeftInnerAnkle, RightInnerAnkle, LeftOuterAnkle, RightOuterAnkle }
    public enum ContactStatus { Pending, Captured, Skipped }

    [Serializable] public sealed class ContactSettings
    {
        // Lengths the contacts may change. Every other length keeps its measured value.
        public string[] estimate = { "shoulderWidth", "collarRise", "upperArm", "forearm", "hand", "hipWidth" };
        // A combination of lengths is estimated only if the contacts respond to it at least this strongly
        // (square root of the eigenvalue of JᵀJ: metres of gap per metre of that combination). Otherwise it keeps its measured value.
        public float minSensitivity = .5f;
        // A change larger than this is reported as a warning (metres).
        public float warnChange = .05f;
        // Operator mode: the pose must stay within the tolerance (metres) from this long before to this long after the capture.
        public float operatorHalfWindow = .5f, operatorStillTolerance = .02f;
        // Solo mode: wait after the start and after each capture, then capture once the pose has moved by more than
        // soloMoveThreshold since the step began, the two points are closer than soloGate, and it has been held within soloStillTolerance for soloHoldSeconds.
        public float soloStartSeconds = 5, soloPauseSeconds = 1, soloHoldSeconds = 2, soloStillTolerance = .015f, soloMoveThreshold = .05f, soloGate = .25f;
        public void Validate()
        {
            if (estimate == null || estimate.Length == 0) throw new ArgumentException("Choose at least one length for the contact calibration to estimate.");
            foreach (string name in estimate)
                if (Array.IndexOf(ContactGeometry.Estimable, name) < 0) throw new ArgumentException("The contact calibration cannot estimate: " + name);
            if (estimate.Distinct().Count() != estimate.Length) throw new ArgumentException("A length is listed twice for the contact calibration.");
            foreach (float v in new[] { minSensitivity, warnChange, operatorHalfWindow, operatorStillTolerance, soloHoldSeconds, soloStillTolerance, soloMoveThreshold, soloGate })
                if (!float.IsFinite(v) || v <= 0) throw new ArgumentException("Contact calibration thresholds must be positive finite values.");
            foreach (float v in new[] { soloStartSeconds, soloPauseSeconds })
                if (!float.IsFinite(v) || v < 0) throw new ArgumentException("Contact calibration waiting times must be zero or more.");
        }
    }

    public sealed class ContactStep
    {
        public readonly string id, label;
        public readonly ContactPoint a, b;
        private ContactStep(string id, ContactPoint a, ContactPoint b, string label) { this.id = id; this.a = a; this.b = b; this.label = label; }
        // "Palm" is the palm side of the base joint of the middle finger. The order is the order of the procedure; the bending poses come last.
        public static readonly ContactStep[] All =
        {
            new ContactStep("palms_chest", ContactPoint.LeftPalm, ContactPoint.RightPalm, "Palms together in front of the chest, fingers up"),
            new ContactStep("palms_forward", ContactPoint.LeftPalm, ContactPoint.RightPalm, "Palms together, arms stretched forward"),
            new ContactStep("palms_overhead", ContactPoint.LeftPalm, ContactPoint.RightPalm, "Palms together above the head"),
            new ContactStep("palms_down", ContactPoint.LeftPalm, ContactPoint.RightPalm, "Palms together, arms down in front of the body"),
            // Off the midline the two arms take different shapes, which separates the arm lengths from the shoulder width.
            new ContactStep("palms_left", ContactPoint.LeftPalm, ContactPoint.RightPalm, "Palms together in front of the left shoulder, fingers up"),
            new ContactStep("palms_right", ContactPoint.LeftPalm, ContactPoint.RightPalm, "Palms together in front of the right shoulder, fingers up"),
            new ContactStep("lpalm_head", ContactPoint.LeftPalm, ContactPoint.HeadTop, "Left palm (base of the middle finger) on the top of the head"),
            new ContactStep("rpalm_head", ContactPoint.RightPalm, ContactPoint.HeadTop, "Right palm (base of the middle finger) on the top of the head"),
            new ContactStep("feet_together", ContactPoint.LeftInnerAnkle, ContactPoint.RightInnerAnkle, "Stand upright, inner ankle bones touching"),
            new ContactStep("lpalm_lankle", ContactPoint.LeftPalm, ContactPoint.LeftOuterAnkle, "Left palm (base of the middle finger) on the left outer ankle bone (skip if hard)"),
            new ContactStep("rpalm_rankle", ContactPoint.RightPalm, ContactPoint.RightOuterAnkle, "Right palm (base of the middle finger) on the right outer ankle bone (skip if hard)"),
        };
    }

    public static class ContactGeometry
    {
        public static readonly string[] Estimable = { "shoulderWidth", "collarWidth", "collarRise", "shoulderRise", "upperArm", "forearm", "hand",
            "hipWidth", "hipDrop", "thigh", "shank", "pelvisToSpine1", "spine1ToSpine2", "spine2ToSpine3", "spine3ToNeck", "neckToHead" };
        private static readonly FieldInfo[] lengths = typeof(BodyMeasurements).GetFields().Where(f => f.FieldType == typeof(float)).ToArray();
        public static FieldInfo Field(string name) => typeof(BodyMeasurements).GetField(name);
        /// <summary>A copy that carries the same lengths, bit for bit. The measurement record (landmarks, provenance) is shared, not copied.</summary>
        public static BodyMeasurements CopyLengths(BodyMeasurements m)
        {
            var copy = new BodyMeasurements { provenance = m.provenance, landmarks = m.landmarks, contactAdjustment = m.contactAdjustment };
            foreach (var field in lengths) field.SetValue(copy, field.GetValue(m));
            return copy;
        }
        /// <summary>A skeleton for computing with lengths that are not checked (they may be mid-estimate).</summary>
        public static Skeleton Unchecked(BodyMeasurements m) => new Skeleton { measurements = m, offsets = Skeleton.OffsetsFor(m), provenance = m.provenance };
        /// <summary>Distance from the head joint up to the top of the head: stature minus the height of the head joint in the upright pose.</summary>
        public static float HeadTop(Skeleton s) => s.measurements.height - PoseMath.RegistrationPose(s).positions[15].y;
        /// <summary>
        /// Position of a point on the body surface. The palm point lies half a hand thickness from the hand point, on the palm side
        /// (palms face down in the T pose). The ankle bones lie half an ankle breadth to either side of the ankle joint and move with the shank.
        /// </summary>
        public static Vector3 Point(ContactPoint point, JointPose p, BodyMeasurements m, float headTop)
        {
            float t = m.handThickness / 2, w = m.ankleBreadth / 2;
            switch (point)
            {
                case ContactPoint.LeftPalm: return p.positions[22] + p.rotations[20] * new Vector3(0, -t, 0);
                case ContactPoint.RightPalm: return p.positions[23] + p.rotations[21] * new Vector3(0, -t, 0);
                case ContactPoint.HeadTop: return p.positions[15] + p.rotations[15] * new Vector3(0, headTop, 0);
                case ContactPoint.LeftInnerAnkle: return p.positions[7] + p.rotations[4] * new Vector3(w, 0, 0);
                case ContactPoint.RightInnerAnkle: return p.positions[8] + p.rotations[5] * new Vector3(-w, 0, 0);
                case ContactPoint.LeftOuterAnkle: return p.positions[7] + p.rotations[4] * new Vector3(-w, 0, 0);
                case ContactPoint.RightOuterAnkle: return p.positions[8] + p.rotations[5] * new Vector3(w, 0, 0);
                default: throw new ArgumentException("Unknown contact point.");
            }
        }
        /// <summary>Vector from point b to point a of a step in the computed body. It is zero when the computed body agrees with the contact.</summary>
        public static Vector3 Gap(ContactStep step, RawFrame frame, Skeleton s, PoseConvention c)
        {
            var pose = PoseMath.Forward(frame, s, c); float top = HeadTop(s);
            return Point(step.a, pose, s.measurements, top) - Point(step.b, pose, s.measurements, top);
        }
        public static void RequireMeasured(Skeleton s)
        {
            s.Validate(); var m = s.measurements;
            if (!(m.handThickness > 0) || !(m.ankleBreadth > 0)) throw new InvalidOperationException("Enter the hand thickness and the ankle breadth (caliper) before the contact calibration.");
            var expected = Skeleton.OffsetsFor(m);
            for (int j = 0; j < 24; j++)
                if (Vector3.Distance(expected[j], s.offsets[j]) > 1e-5f) throw new InvalidOperationException("The contact calibration needs a skeleton built from body measurements (the 24 offsets do not match the measurement record).");
            if (!(HeadTop(s) > 0)) throw new InvalidOperationException("Stature must exceed the height of the head joint.");
        }
    }

    [Serializable] public sealed class ContactParameter
    {
        public string name;
        // determined: 1 when the contacts fix this length, 0 when it keeps its measured value. standardError is -1 when it cannot be computed.
        public float measured, estimated, standardError, determined;
    }
    [Serializable] public sealed class ContactFit
    {
        public bool valid;
        public ContactParameter[] parameters = Array.Empty<ContactParameter>();
        // Square roots of the eigenvalues of JᵀJ, largest first; the first `directions` of them were estimated.
        public float[] sensitivities = Array.Empty<float>();
        public int contacts, equations, directions;
        // Root mean square, over the contacts used, of the distance between the two points (metres). rmsLeaveOneOut is -1 with fewer than two contacts.
        public float rmsBefore, rmsAfter, rmsLeaveOneOut;
        public string[] warnings = Array.Empty<string>();
    }
    public sealed class ContactSample
    {
        public ContactStep step;
        public RawFrame frame;
        public bool used = true;
        public Vector3 before, after;
        // Distance predicted for this contact by the lengths estimated from the other contacts; -1 when there are no other contacts.
        public float leaveOneOut = -1;
    }

    public static class ContactFitter
    {
        /// <summary>
        /// The gap of every contact is linear in the lengths, so the lengths that close the gaps are a linear least-squares problem.
        /// Combinations of lengths that the contacts barely respond to are left at their measured values.
        /// </summary>
        public static ContactFit Solve(BodyMeasurements measured, PoseConvention convention, IList<ContactSample> samples, ContactSettings settings)
        {
            settings.Validate();
            var used = samples.Where(s => s.used).ToList();
            int n = settings.estimate.Length, k = used.Count, rows = 3 * k;
            var fields = settings.estimate.Select(ContactGeometry.Field).ToArray();
            var start = ContactGeometry.Unchecked(measured);
            foreach (var s in samples) s.before = ContactGeometry.Gap(s.step, s.frame, start, convention);
            var r = new double[rows]; var jacobian = new double[rows, n];
            for (int s = 0; s < k; s++) for (int c = 0; c < 3; c++) r[3 * s + c] = used[s].before[c];
            // Exact for a linear function, whatever the step; a large step keeps the rounding of single-precision positions small.
            const float step = .5f;
            for (int i = 0; i < n; i++)
            {
                var moved = ContactGeometry.CopyLengths(measured); fields[i].SetValue(moved, (float)fields[i].GetValue(measured) + step);
                var skeleton = ContactGeometry.Unchecked(moved);
                for (int s = 0; s < k; s++)
                {
                    var gap = ContactGeometry.Gap(used[s].step, used[s].frame, skeleton, convention);
                    for (int c = 0; c < 3; c++) jacobian[3 * s + c, i] = (gap[c] - r[3 * s + c]) / step;
                }
            }
            var all = Enumerable.Repeat(true, k).ToArray();
            var delta = Reduce(jacobian, r, all, settings.minSensitivity, out var values, out var vectors, out var kept);
            var estimated = ContactGeometry.CopyLengths(measured);
            for (int i = 0; i < n; i++) fields[i].SetValue(estimated, (float)((float)fields[i].GetValue(measured) + delta[i]));
            var end = ContactGeometry.Unchecked(estimated);
            foreach (var s in samples) { s.after = ContactGeometry.Gap(s.step, s.frame, end, convention); s.leaveOneOut = s.used ? -1 : s.after.magnitude; }
            double before = 0, after = 0, left = 0;
            for (int s = 0; s < k; s++)
            {
                before += used[s].before.sqrMagnitude; after += used[s].after.sqrMagnitude;
                if (k < 2) continue;
                var mask = (bool[])all.Clone(); mask[s] = false;
                var without = Reduce(jacobian, r, mask, settings.minSensitivity, out _, out _, out _);
                var predicted = Vector3.zero;
                for (int c = 0; c < 3; c++) { double v = r[3 * s + c]; for (int i = 0; i < n; i++) v += jacobian[3 * s + c, i] * without[i]; predicted[c] = (float)v; }
                used[s].leaveOneOut = predicted.magnitude; left += predicted.sqrMagnitude;
            }
            int directions = kept.Count(x => x);
            var order = Enumerable.Range(0, n).OrderByDescending(e => values[e]).ToArray();
            var fit = new ContactFit { contacts = k, equations = rows, directions = directions,
                sensitivities = order.Select(e => (float)Math.Sqrt(Math.Max(0, values[e]))).ToArray(),
                rmsBefore = k > 0 ? (float)Math.Sqrt(before / k) : 0, rmsAfter = k > 0 ? (float)Math.Sqrt(after / k) : 0,
                rmsLeaveOneOut = k > 1 ? (float)Math.Sqrt(left / k) : -1, parameters = new ContactParameter[n] };
            // Residual variance per equation; undefined when the kept directions use up every equation.
            double variance = rows > directions ? after / (rows - directions) : double.NaN;
            var warnings = new List<string>();
            for (int i = 0; i < n; i++)
            {
                double share = 0, spread = 0;
                for (int e = 0; e < n; e++) if (kept[e]) { share += vectors[i, e] * vectors[i, e]; spread += vectors[i, e] * vectors[i, e] / values[e]; }
                float from = (float)fields[i].GetValue(measured), to = (float)fields[i].GetValue(estimated);
                fit.parameters[i] = new ContactParameter { name = settings.estimate[i], measured = from, estimated = to, determined = (float)share, standardError = double.IsNaN(variance) ? -1 : (float)Math.Sqrt(variance * spread) };
                if (Mathf.Abs(to - from) > settings.warnChange)
                    warnings.Add(settings.estimate[i] + " changes by " + ((to - from) * 100).ToString("F1") + " cm: check the contacts and the sensor calibration before applying.");
            }
            if (directions == 0) warnings.Add("These contacts do not determine any of the chosen lengths.");
            fit.valid = directions > 0;
            try { Skeleton.FromMeasurements(JsonCopy.Of(estimated)); }
            catch (Exception e) { fit.valid = false; warnings.Add("The estimated lengths are not a valid body: " + e.Message); }
            fit.warnings = warnings.ToArray();
            return fit;
        }
        /// <summary>Least-squares change of the lengths from the rows of the chosen samples, restricted to the eigen-directions with enough sensitivity.</summary>
        private static double[] Reduce(double[,] jacobian, double[] r, bool[] useSample, double minSensitivity, out double[] values, out double[,] vectors, out bool[] kept)
        {
            int n = jacobian.GetLength(1);
            var normal = new double[n, n]; var right = new double[n];
            for (int s = 0; s < useSample.Length; s++)
            {
                if (!useSample[s]) continue;
                for (int row = 3 * s; row < 3 * s + 3; row++)
                    for (int i = 0; i < n; i++)
                    {
                        right[i] -= jacobian[row, i] * r[row];
                        for (int j = 0; j < n; j++) normal[i, j] += jacobian[row, i] * jacobian[row, j];
                    }
            }
            Eigen(normal, out values, out vectors);
            var delta = new double[n]; kept = new bool[n];
            for (int e = 0; e < n; e++)
            {
                kept[e] = values[e] > 0 && Math.Sqrt(values[e]) >= minSensitivity;
                if (!kept[e]) continue;
                double dot = 0; for (int i = 0; i < n; i++) dot += vectors[i, e] * right[i];
                for (int i = 0; i < n; i++) delta[i] += vectors[i, e] * dot / values[e];
            }
            return delta;
        }
        /// <summary>Eigenvalues and eigenvectors (columns) of a symmetric matrix, by cyclic Jacobi rotations.</summary>
        public static void Eigen(double[,] matrix, out double[] values, out double[,] vectors)
        {
            int n = matrix.GetLength(0);
            var m = (double[,])matrix.Clone(); var v = new double[n, n];
            for (int i = 0; i < n; i++) v[i, i] = 1;
            for (int sweep = 0; sweep < 100; sweep++)
            {
                double off = 0, diagonal = 0;
                for (int p = 0; p < n; p++) { diagonal += m[p, p] * m[p, p]; for (int q = p + 1; q < n; q++) off += m[p, q] * m[p, q]; }
                if (off <= 1e-30 * diagonal || off == 0) break;
                for (int p = 0; p < n - 1; p++)
                    for (int q = p + 1; q < n; q++)
                    {
                        if (m[p, q] == 0) continue;
                        double theta = (m[q, q] - m[p, p]) / (2 * m[p, q]);
                        double t = theta == 0 ? 1 : Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                        double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                        for (int i = 0; i < n; i++) { double x = m[i, p], y = m[i, q]; m[i, p] = c * x - s * y; m[i, q] = s * x + c * y; }
                        for (int i = 0; i < n; i++) { double x = m[p, i], y = m[q, i]; m[p, i] = c * x - s * y; m[q, i] = s * x + c * y; }
                        for (int i = 0; i < n; i++) { double x = v[i, p], y = v[i, q]; v[i, p] = c * x - s * y; v[i, q] = s * x + c * y; }
                    }
            }
            values = new double[n];
            for (int i = 0; i < n; i++) values[i] = m[i, i];
            vectors = v;
        }
    }

    [Serializable] public sealed class ContactStepReport
    {
        public string id, label, pointA, pointB, status;
        public bool used;
        public double time_s;
        public long frame_index, tp_ms;
        // Largest movement of either point, relative to the pelvis, inside the capture window (metres).
        public float moved_m;
        public Vector3 gapBefore, gapAfter;
        public float gapBeforeM, gapAfterM, leaveOneOutM;
        // The raw frame the contact was computed from. Present only when status is "Captured".
        public RawFrame frame;
    }
    [Serializable] public sealed class ContactReport
    {
        public string format = "fullbodyfollow-contacts";
        public int version = 1;
        public bool solo, hasFit;
        public string fitError = "";
        public ContactSettings settings;
        public PoseConvention convention;
        // The lengths as measured, before any contact calibration.
        public BodyMeasurements measured;
        public ContactStepReport[] steps;
        public ContactFit fit;
    }

    /// <summary>One run of the contact procedure: which step is open, the captured frames, and the current estimate.</summary>
    public sealed class ContactSession
    {
        private struct Entry { public double time; public Vector3 a, b; public RawFrame frame; }
        [Serializable] private sealed class CaptureEvent { public string id; public long frame_index, tp_ms; public double time_s; public float moved_m; public Vector3 gap; }
        public static ContactStep[] Steps => ContactStep.All;
        public readonly bool Solo;
        public readonly BodyMeasurements Measured;
        public readonly string MeasuredJson;
        public readonly ContactStatus[] Status = new ContactStatus[ContactStep.All.Length];
        public readonly ContactSample[] Samples = new ContactSample[ContactStep.All.Length];
        public readonly double[] Times = new double[ContactStep.All.Length];
        public readonly float[] Moved = new float[ContactStep.All.Length];
        /// <summary>The open step; Steps.Length when every step is captured or skipped.</summary>
        public int Index { get; private set; }
        public bool Finished => Index >= Steps.Length;
        public bool Closed { get; private set; }
        public ContactFit Fit { get; private set; }
        public string FitError { get; private set; } = "";
        /// <summary>Gap of the open step for the latest frame, with the skeleton in use.</summary>
        public Vector3 Live { get; private set; }
        public string Prompt { get; private set; } = "";
        public float HoldProgress { get; private set; }
        // Counters the application turns into sounds: a new step opened (solo), half a second of holding, a capture, a rejected capture, the last step done.
        public int StepStarts { get; private set; }
        public int Ticks { get; private set; }
        public int Captures { get; private set; }
        public int Rejections { get; private set; }
        public int Finishes { get; private set; }
        private readonly Skeleton skeleton;
        private readonly PoseConvention convention;
        private readonly ContactSettings settings;
        private readonly Action<string, string> log;
        private readonly float headTop;
        private readonly List<Entry> buffer = new List<Entry>();
        private double pendingCapture = -1, resumeTime, stillStart = -1, noticeUntil = -1;
        private Vector3 startA, startB, stillA, stillB;
        private bool stepStarted, armed, announced;
        private int ticksInHold;

        public ContactSession(Skeleton current, PoseConvention convention, ContactSettings settings, bool solo, double now, Action<string, string> log = null)
        {
            settings.Validate(); ContactGeometry.RequireMeasured(current);
            skeleton = current; this.convention = JsonCopy.Of(convention); this.settings = JsonCopy.Of(settings); Solo = solo; this.log = log ?? ((type, data) => { });
            Measured = ContactAdjustment.Measured(current.measurements); MeasuredJson = JsonUtility.ToJson(Measured);
            headTop = ContactGeometry.HeadTop(current);
            resumeTime = now + (solo ? settings.soloStartSeconds : 0);
            Prompt = solo ? "Get ready." : "Hold the contact still, then capture.";
        }
        private static float Farthest(Vector3 a, Vector3 fromA, Vector3 b, Vector3 fromB) => Mathf.Max(Vector3.Distance(a, fromA), Vector3.Distance(b, fromB));
        /// <summary>Feeds one received frame and its computed pose. In solo mode this is where a held pose is captured.</summary>
        public void Add(RawFrame frame, JointPose pose)
        {
            if (Closed || Finished) return;
            var step = Steps[Index]; var m = skeleton.measurements; double now = frame.recvTime;
            // Positions relative to the pelvis: walking or drifting as a whole is not movement of the pose.
            Vector3 a = ContactGeometry.Point(step.a, pose, m, headTop) - pose.positions[0], b = ContactGeometry.Point(step.b, pose, m, headTop) - pose.positions[0];
            Live = a - b;
            buffer.Add(new Entry { time = now, a = a, b = b, frame = frame });
            double keep = Math.Max(2 * settings.operatorHalfWindow, settings.soloHoldSeconds) + 1;
            int stale = 0; while (stale < buffer.Count && buffer[stale].time < now - keep) stale++;
            if (stale > 0) buffer.RemoveRange(0, stale);
            if (pendingCapture >= 0)
            {
                if (now < pendingCapture + settings.operatorHalfWindow) return;
                double centre = pendingCapture; pendingCapture = -1;
                Evaluate(centre, settings.operatorHalfWindow, settings.operatorStillTolerance, true);
                return;
            }
            if (!Solo) { if (now >= noticeUntil) Prompt = "Hold the contact still, then capture."; return; }
            // Movement counts from the first frame of the step (the moment of the previous capture), so that a person who moves on
            // during the waiting time has still "moved into the pose". Either point moved, or the two moved towards each other
            // (feet brought together move each ankle only a little).
            if (!stepStarted) { stepStarted = true; armed = false; announced = false; startA = a; startB = b; stillStart = -1; }
            if (!armed && Mathf.Max(Farthest(a, startA, b, startB), Vector3.Distance(a - b, startA - startB)) > settings.soloMoveThreshold) armed = true;
            if (now < resumeTime) { Prompt = "Next pose in " + Math.Ceiling(resumeTime - now).ToString("F0") + " s"; HoldProgress = 0; return; }
            if (!announced) { announced = true; StepStarts++; }
            if (!armed) { Prompt = "Move into the pose."; HoldProgress = 0; return; }
            if (Live.magnitude >= settings.soloGate) { stillStart = -1; HoldProgress = 0; Prompt = "Bring the two points together."; return; }
            if (stillStart < 0 || Farthest(a, stillA, b, stillB) > settings.soloStillTolerance) { stillStart = now; stillA = a; stillB = b; ticksInHold = 0; }
            double held = now - stillStart;
            HoldProgress = Mathf.Clamp01((float)(held / settings.soloHoldSeconds));
            int due = (int)Math.Floor(held / .5);
            if (due > ticksInHold) { ticksInHold = due; if (held < settings.soloHoldSeconds) Ticks++; }
            Prompt = "Hold still: " + Math.Max(0, settings.soloHoldSeconds - held).ToString("F1") + " s";
            if (held >= settings.soloHoldSeconds) Evaluate(stillStart + settings.soloHoldSeconds / 2, settings.soloHoldSeconds / 2, 2 * settings.soloStillTolerance, false);
        }
        /// <summary>Operator mode: capture the open step around this moment. The decision follows once the frames after it have arrived.</summary>
        public void RequestCapture(double now)
        {
            if (Closed || Finished) throw new InvalidOperationException("No contact step is open.");
            pendingCapture = now; Prompt = "Capturing: keep still.";
        }
        private void Evaluate(double centre, double half, float tolerance, bool operatorRequest)
        {
            int best = -1;
            for (int i = 0; i < buffer.Count; i++) if (best < 0 || Math.Abs(buffer[i].time - centre) < Math.Abs(buffer[best].time - centre)) best = i;
            // The window must be covered by frames: one within 0.1 s of its start, and the chosen frame within 0.1 s of its centre.
            if (best < 0 || Math.Abs(buffer[best].time - centre) > .1 || buffer[0].time > centre - half + .1)
            { Reject("No frames cover the capture window: wait a moment, then capture again.", -1); return; }
            float moved = 0; var chosen = buffer[best];
            foreach (var e in buffer) if (Math.Abs(e.time - centre) <= half) moved = Mathf.Max(moved, Farthest(e.a, chosen.a, e.b, chosen.b));
            if (moved > tolerance) { Reject("Moved " + (moved * 100).ToString("F1") + " cm during the capture: hold still and capture again.", moved); return; }
            int index = Index;
            Status[index] = ContactStatus.Captured; Samples[index] = new ContactSample { step = Steps[index], frame = chosen.frame.Copy() }; Times[index] = chosen.time; Moved[index] = moved; Captures++;
            log("contact_captured", JsonUtility.ToJson(new CaptureEvent { id = Steps[index].id, frame_index = chosen.frame.index, tp_ms = chosen.frame.tpMs, time_s = chosen.time, moved_m = moved, gap = chosen.a - chosen.b }));
            Refit(); Advance(chosen.time + half);
        }
        private void Reject(string reason, float moved)
        {
            // The reason stays on the operator's screen for a few seconds.
            Rejections++; Prompt = reason; stillStart = -1; HoldProgress = 0;
            if (buffer.Count > 0) noticeUntil = buffer[buffer.Count - 1].time + 4;
            log("contact_rejected", JsonUtility.ToJson(new CaptureEvent { id = Steps[Index].id, moved_m = moved }));
        }
        public void Skip(double now)
        {
            if (Closed || Finished) throw new InvalidOperationException("No contact step is open.");
            Status[Index] = ContactStatus.Skipped; Samples[Index] = null;
            log("contact_skipped", JsonUtility.ToJson(new CaptureEvent { id = Steps[Index].id }));
            Refit(); Advance(now);
        }
        /// <summary>Opens a step again, discarding what was captured for it.</summary>
        public void Reopen(int index, double now)
        {
            if (Closed) throw new InvalidOperationException("The contact calibration is closed.");
            if (index < 0 || index >= Steps.Length) throw new ArgumentOutOfRangeException(nameof(index));
            Status[index] = ContactStatus.Pending; Samples[index] = null; Index = index; ResetStep(now);
            log("contact_reopened", JsonUtility.ToJson(new CaptureEvent { id = Steps[index].id }));
            Refit();
        }
        /// <summary>Opens the step before the open one again.</summary>
        public void Back(double now) => Reopen(Mathf.Clamp(Index - 1, 0, Steps.Length - 1), now);
        /// <summary>Keeps a captured contact in the record but leaves it out of the estimate, or puts it back in.</summary>
        public void SetUsed(int index, bool used)
        {
            if (Closed) throw new InvalidOperationException("The contact calibration is closed.");
            if (Samples[index] == null || Samples[index].used == used) return;
            Samples[index].used = used;
            log("contact_use_changed", JsonUtility.ToJson(new CaptureEvent { id = Steps[index].id, moved_m = used ? 1 : 0 }));
            Refit();
        }
        private void Advance(double now)
        {
            int next = -1;
            for (int i = Index + 1; i < Steps.Length && next < 0; i++) if (Status[i] == ContactStatus.Pending) next = i;
            for (int i = 0; i < Steps.Length && next < 0; i++) if (Status[i] == ContactStatus.Pending) next = i;
            Index = next < 0 ? Steps.Length : next; ResetStep(now);
            if (Finished) { Finishes++; Live = Vector3.zero; Prompt = "Every pose is done. Review the table, then STOP AND SAVE."; }
        }
        private void ResetStep(double now)
        {
            buffer.Clear(); pendingCapture = -1; noticeUntil = -1; stepStarted = false; armed = false; stillStart = -1; HoldProgress = 0;
            resumeTime = now + (Solo ? settings.soloPauseSeconds : 0);
        }
        private void Refit()
        {
            var captured = Samples.Where(s => s != null).ToList();
            Fit = null; FitError = "";
            if (!captured.Any(s => s.used)) return;
            try { Fit = ContactFitter.Solve(Measured, convention, captured, settings); }
            catch (Exception e) { FitError = e.Message; }
        }
        public void Close() { Closed = true; pendingCapture = -1; }
        public ContactReport Report()
        {
            var report = new ContactReport { solo = Solo, settings = settings, convention = convention, measured = Measured, hasFit = Fit != null, fit = Fit, fitError = FitError, steps = new ContactStepReport[Steps.Length] };
            for (int i = 0; i < Steps.Length; i++)
            {
                var step = Steps[i]; var sample = Samples[i];
                var row = new ContactStepReport { id = step.id, label = step.label, pointA = step.a.ToString(), pointB = step.b.ToString(), status = Status[i].ToString(), frame_index = -1 };
                if (sample != null)
                {
                    row.used = sample.used; row.time_s = Times[i]; row.frame_index = sample.frame.index; row.tp_ms = sample.frame.tpMs; row.moved_m = Moved[i]; row.frame = sample.frame;
                    row.gapBefore = sample.before; row.gapAfter = sample.after; row.gapBeforeM = sample.before.magnitude; row.gapAfterM = sample.after.magnitude; row.leaveOneOutM = sample.leaveOneOut;
                }
                report.steps[i] = row;
            }
            return report;
        }
        /// <summary>The measurements with the estimated lengths put in, and the record of what they replaced.</summary>
        public BodyMeasurements Estimated(string sessionName)
        {
            if (Fit == null || !Fit.valid) throw new InvalidOperationException("There is no valid contact estimate to apply.");
            var m = JsonCopy.Of(Measured);
            foreach (var p in Fit.parameters) ContactGeometry.Field(p.name).SetValue(m, p.estimated);
            m.contactAdjustment = new ContactAdjustment { applied = true, session = sessionName, appliedUtc = DateTime.UtcNow.ToString("O"),
                names = Fit.parameters.Select(p => p.name).ToArray(), measured = Fit.parameters.Select(p => p.measured).ToArray(), estimated = Fit.parameters.Select(p => p.estimated).ToArray(),
                contacts = Fit.contacts, rmsBefore = Fit.rmsBefore, rmsAfter = Fit.rmsAfter };
            return m;
        }
    }
}
