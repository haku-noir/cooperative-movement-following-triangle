using System;
using UnityEngine;

namespace FullBodyFollow
{
    /// <summary>
    /// Synthetic input for checking the contact calibration without hardware: joint rotations in which the two points of a contact step
    /// coincide exactly on a given body. The synthetic body differs from the application's skeleton by the known amounts in Differences,
    /// so a correct estimate has to return exactly those amounts. These numbers are a test fixture, not measurements of anyone.
    /// </summary>
    public static class ContactDemo
    {
        public static readonly (string name, float metres)[] Differences =
            { ("shoulderWidth", .03f), ("collarRise", -.02f), ("upperArm", .02f), ("forearm", -.015f), ("hand", .01f), ("hipWidth", -.04f) };
        /// <summary>The body the synthetic input moves: the measured lengths of the application's skeleton plus Differences.</summary>
        public static Skeleton Body(Skeleton application)
        {
            var m = ContactAdjustment.Measured(application.measurements);
            foreach (var (name, metres) in Differences) { var field = ContactGeometry.Field(name); field.SetValue(m, (float)field.GetValue(m) + metres); }
            return ContactGeometry.Unchecked(m);
        }

        // Global joint rotations; a joint that is not set keeps its parent's rotation (local identity).
        private sealed class Rig
        {
            private readonly Quaternion?[] global = new Quaternion?[24];
            public readonly Skeleton body;
            public Rig(Skeleton body) { this.body = body; }
            public Quaternion Global(int joint) => global[joint] ?? (PoseMath.Parent(joint) < 0 ? Quaternion.identity : Global(PoseMath.Parent(joint)));
            public void Set(Quaternion rotation, params int[] joints) { foreach (int joint in joints) global[joint] = rotation; }
            /// <summary>Position relative to the pelvis.</summary>
            public Vector3 Position(int joint) => joint == 0 ? Vector3.zero : Position(PoseMath.Parent(joint)) + Global(PoseMath.Parent(joint)) * body.offsets[joint];
            /// <summary>Local rotations in x, y, z, w order, with the pelvis at the height that puts the lower ankle at the measured ankle height.</summary>
            public RawFrame Frame()
            {
                var frame = RawFrame.Identity(Vector3.up * (body.measurements.ankleHeight - Mathf.Min(Position(7).y, Position(8).y)));
                for (int joint = 0; joint < 24; joint++)
                {
                    int parent = PoseMath.Parent(joint), i = joint * 4;
                    var local = parent < 0 ? Global(joint) : Quaternion.Inverse(Global(parent)) * Global(joint);
                    frame.q[i] = local.x; frame.q[i + 1] = local.y; frame.q[i + 2] = local.z; frame.q[i + 3] = local.w;
                }
                return frame;
            }
        }
        // Rotation that takes the local x axis to `x` and the local y axis as close to `yHint` as a right angle to x allows.
        private static Quaternion Axis(Vector3 x, Vector3 yHint)
        {
            var z = Vector3.Cross(x, yHint).normalized;
            return Quaternion.LookRotation(z, Vector3.Cross(z, x));
        }
        // Two-segment arm: places the wrist at `wrist` with the given hand rotation; the elbow leaves the shoulder–wrist line towards `elbowHint`.
        private static void Reach(Rig rig, bool left, Vector3 wrist, Quaternion hand, Vector3 elbowHint)
        {
            int shoulder = left ? 16 : 17, elbow = left ? 18 : 19, wristJoint = left ? 20 : 21, tip = left ? 22 : 23;
            float sign = left ? -1 : 1, upper = rig.body.offsets[elbow].magnitude, fore = rig.body.offsets[wristJoint].magnitude;
            Vector3 origin = rig.Position(shoulder), to = wrist - origin;
            float distance = to.magnitude;
            if (distance > upper + fore - 1e-3f || distance < Mathf.Abs(upper - fore) + 1e-3f) throw new InvalidOperationException("A synthetic contact pose is out of reach for this body.");
            float along = (upper * upper - fore * fore + distance * distance) / (2 * distance), away = Mathf.Sqrt(upper * upper - along * along);
            Vector3 direction = to / distance, side = (elbowHint - direction * Vector3.Dot(elbowHint, direction)).normalized;
            Vector3 elbowPosition = origin + direction * along + side * away, normal = Vector3.Cross(direction, side);
            rig.Set(Axis(sign * (elbowPosition - origin).normalized, normal), shoulder);
            rig.Set(Axis(sign * (wrist - elbowPosition).normalized, normal), elbow);
            rig.Set(hand, wristJoint, tip);
        }
        // Puts the palm point of one hand at `contact`, fingers along `fingers`, the palm facing along `facing` (unit vectors at a right angle).
        private static void Palm(Rig rig, bool left, Vector3 contact, Vector3 fingers, Vector3 facing, Vector3 elbowHint)
        {
            float sign = left ? -1 : 1, half = rig.body.measurements.handThickness / 2, length = rig.body.offsets[left ? 22 : 23].magnitude;
            Reach(rig, left, contact - facing * half - fingers * length, Axis(sign * fingers, -facing), elbowHint);
        }
        private static void Together(Rig rig, Vector3 contact, Vector3 fingers, Vector3 rightElbow)
        {
            Palm(rig, true, contact, fingers, Vector3.right, new Vector3(-rightElbow.x, rightElbow.y, rightElbow.z));
            Palm(rig, false, contact, fingers, Vector3.left, rightElbow);
        }
        private static void Legs(Rig rig, float degrees)
        {
            rig.Set(Quaternion.AngleAxis(degrees, Vector3.forward), 1, 4, 7, 10);
            rig.Set(Quaternion.AngleAxis(-degrees, Vector3.forward), 2, 5, 8, 11);
        }
        private static float Square(float x) => x * x;
        /// <summary>The frame for a contact step on this body. Any other step number gives the upright T pose.</summary>
        public static RawFrame Pose(int step, Skeleton body)
        {
            var rig = new Rig(body); var m = body.measurements;
            string id = step >= 0 && step < ContactStep.All.Length ? ContactStep.All[step].id : "";
            Vector3 shoulder = rig.Position(17);
            // Sideways distance from a shoulder to its wrist while the palms meet on the midline.
            float arm = m.upperArm + m.forearm, sideways = shoulder.x - m.handThickness / 2;
            switch (id)
            {
                case "palms_chest":
                    Together(rig, new Vector3(0, shoulder.y - .12f, shoulder.z + .22f), Vector3.up, new Vector3(1, -1, 0)); break;
                case "palms_forward":
                    Together(rig, new Vector3(0, shoulder.y, shoulder.z + m.hand + Mathf.Sqrt(Square(.93f * arm) - Square(sideways))), Vector3.forward, new Vector3(1, -1, 0)); break;
                case "palms_overhead":
                    Together(rig, new Vector3(0, shoulder.y + m.hand + Mathf.Sqrt(Square(.9f * arm) - Square(sideways)), shoulder.z), Vector3.up, new Vector3(1, 0, .3f)); break;
                case "palms_down":
                    Together(rig, new Vector3(0, shoulder.y - m.hand - Mathf.Sqrt(Square(.85f * arm) - Square(sideways) - Square(.15f)), shoulder.z + .15f), Vector3.down, new Vector3(1, 0, -.3f)); break;
                case "palms_left": case "palms_right":
                    Together(rig, new Vector3(id == "palms_left" ? -.12f : .12f, shoulder.y - .1f, shoulder.z + .25f), Vector3.up, new Vector3(1, -1, 0)); break;
                case "lpalm_head": case "rpalm_head":
                {
                    bool left = id[0] == 'l';
                    var top = rig.Position(15) + rig.Global(15) * new Vector3(0, ContactGeometry.HeadTop(body), 0);
                    Palm(rig, left, top, left ? Vector3.right : Vector3.left, Vector3.down, new Vector3(left ? -1 : 1, 0, .5f)); break;
                }
                case "feet_together":
                {
                    // Swing both straight legs inwards until the inner ankle bones meet on the midline.
                    float low = 0, high = 60;
                    for (int i = 0; i < 50; i++)
                    {
                        float angle = (low + high) / 2; Legs(rig, angle);
                        if ((rig.Position(7) + rig.Global(4) * new Vector3(m.ankleBreadth / 2, 0, 0)).x < 0) low = angle; else high = angle;
                    }
                    Legs(rig, (low + high) / 2); break;
                }
                case "lpalm_lankle": case "rpalm_rankle":
                {
                    // Deep crouch with the trunk bent forward, so that the hand reaches the ankle.
                    bool left = id[0] == 'l';
                    rig.Set(Quaternion.Euler(-90, 0, 0), 1, 2); rig.Set(Quaternion.Euler(10, 0, 0), 4, 5); rig.Set(Quaternion.identity, 7, 8);
                    rig.Set(Quaternion.Euler(60, 0, 0), 0); rig.Set(Quaternion.Euler(90, 0, 0), 3); rig.Set(Quaternion.Euler(110, 0, 0), 6); rig.Set(Quaternion.Euler(130, 0, 0), 9);
                    var bone = rig.Position(left ? 7 : 8) + rig.Global(left ? 4 : 5) * new Vector3((left ? -1 : 1) * m.ankleBreadth / 2, 0, 0);
                    Palm(rig, left, bone, Vector3.down, left ? Vector3.right : Vector3.left, new Vector3(left ? -1 : 1, 0, -.2f)); break;
                }
            }
            return rig.Frame();
        }
        /// <summary>A frame between two frames: joint rotations interpolated on the sphere, pelvis position linearly.</summary>
        public static RawFrame Blend(RawFrame from, RawFrame to, float t)
        {
            if (t >= 1) return to.Copy();
            var frame = RawFrame.Identity(Vector3.Lerp(from.trans, to.trans, t));
            for (int joint = 0; joint < 24; joint++)
            {
                int i = joint * 4;
                var q = Quaternion.Slerp(PoseMath.Decode(from.q, joint, QuaternionOrder.XYZW), PoseMath.Decode(to.q, joint, QuaternionOrder.XYZW), t);
                frame.q[i] = q.x; frame.q[i + 1] = q.y; frame.q[i + 2] = q.z; frame.q[i + 3] = q.w;
            }
            return frame;
        }
    }
}
