using System;
using System.Collections.Generic;
using UnityEngine;

namespace FullBodyFollow
{
    public sealed class JointPose
    {
        public readonly Vector3[] positions = new Vector3[24];
        public readonly Quaternion[] rotations = new Quaternion[24];
    }
    public static class PoseMath
    {
        private static readonly int[] parents = { -1,0,0,0,1,2,3,4,5,6,7,8,9,9,9,12,13,14,16,17,18,19,20,21 };
        public static int Parent(int joint) => parents[joint];
        public static void RequireFinite(Vector3 p)
        {
            if (!float.IsFinite(p.x) || !float.IsFinite(p.y) || !float.IsFinite(p.z)) throw new ArgumentException("Non-finite position.");
        }
        public static Quaternion Decode(float[] raw, int joint, QuaternionOrder order)
        {
            int i = joint * 4;
            var q = order == QuaternionOrder.XYZW ? new Quaternion(raw[i],raw[i+1],raw[i+2],raw[i+3]) : new Quaternion(raw[i+1],raw[i+2],raw[i+3],raw[i]);
            float n = Quaternion.Dot(q,q);
            if (!float.IsFinite(n)) throw new ArgumentException("Non-finite quaternion.");
            // SDK's untracked terminal joints may contain four zero components.
            if (n < 1e-12f)
            {
                if (joint == 10 || joint == 11 || joint == 22 || joint == 23) return Quaternion.identity;
                throw new ArgumentException("Zero quaternion at nonterminal joint " + joint);
            }
            return q.normalized;
        }
        public static JointPose Forward(RawFrame f, Skeleton s, PoseConvention c)
        {
            if (f.q == null || f.q.Length != 96) throw new ArgumentException("Expected 96 raw quaternion components.");
            s.Validate(); RequireFinite(f.trans);
            var p = new JointPose();
            for (int j = 0; j < 24; j++)
            {
                var q = Decode(f.q,j,c.order);
                int parent = parents[j];
                p.rotations[j] = parent < 0 || c.rotationSpace == RotationSpace.Global ? q : p.rotations[parent] * q;
                p.positions[j] = parent < 0 ? f.trans : p.positions[parent] + p.rotations[parent] * s.offsets[j];
            }
            return p;
        }
        public static Vector3[] Vertices(JointPose p, VertexDefinition d, RoomTransform room)
        {
            var offset = d.headOffsetSpace == HeadOffsetSpace.HeadLocal ? p.rotations[15] * d.headOffset : d.headOffset;
            return new[] { room.Apply(p.positions[15] + offset), room.Apply(p.positions[d.useWrists ? 20 : 22]),
                room.Apply(p.positions[d.useWrists ? 21 : 23]), room.Apply(p.positions[d.useFootJoints ? 10 : 7]),
                room.Apply(p.positions[d.useFootJoints ? 11 : 8]) };
        }
        public static float Yaw(Quaternion rotation)
        {
            var forward = rotation * Vector3.forward;
            if (forward.x * forward.x + forward.z * forward.z < 1e-6f) throw new ArgumentException("Forward direction is vertical; face horizontally for alignment.");
            return Mathf.Atan2(forward.x,forward.z) * Mathf.Rad2Deg;
        }
        /// <summary>Heading of <paramref name="to"/> minus heading of <paramref name="from"/>, in degrees within ±180; NaN when either faces straight up or down.</summary>
        public static float YawDelta(Quaternion from, Quaternion to)
        {
            Vector3 a = from * Vector3.forward, b = to * Vector3.forward;
            if (a.x * a.x + a.z * a.z < 1e-6f || b.x * b.x + b.z * b.z < 1e-6f) return float.NaN;
            return Mathf.DeltaAngle(Mathf.Atan2(a.x,a.z) * Mathf.Rad2Deg, Mathf.Atan2(b.x,b.z) * Mathf.Rad2Deg);
        }
        /// <summary>Angle of the rotation taking <paramref name="from"/> to <paramref name="to"/>, 0–180°. Unlike Quaternion.Angle it does not round small angles to zero.</summary>
        public static float AngleBetween(Quaternion from, Quaternion to)
        {
            var d = Quaternion.Inverse(from) * to;
            return 2 * Mathf.Atan2(new Vector3(d.x,d.y,d.z).magnitude, Mathf.Abs(d.w)) * Mathf.Rad2Deg;
        }
        public static RoomTransform Align(Vector3 from, float fromYaw, Vector3 to, float toYaw)
        {
            var result = new RoomTransform { yawDegrees = Mathf.DeltaAngle(fromYaw,toYaw) };
            var delta = to - result.Rotation * from;
            result.translation = new Vector3(delta.x,0,delta.z);
            return result;
        }
        public static List<Vector3> FootContacts(Skeleton s)
        {
            var m = s.measurements;
            if (m.footLength <= 0 || m.footWidth <= 0 || m.ankleHeight <= 0 || m.heelBehindAnkle < 0 || m.heelBehindAnkle >= m.footLength)
                throw new ArgumentException("Measured foot dimensions and ankle height are required.");
            var p = RegistrationPose(s);
            var points = new List<Vector3>();
            foreach (int ankle in new[] {7,8})
                foreach (float z in new[] {m.footLength-m.heelBehindAnkle,-m.heelBehindAnkle})
                    foreach (float x in new[] {-m.footWidth/2,0,m.footWidth/2})
                        points.Add(p.positions[ankle] + new Vector3(x,-m.ankleHeight,z));
            return points;
        }
        public static JointPose RegistrationPose(Skeleton s)
        {
            // Direct-offset skeletons need not duplicate every segment length in the measurement record.
            // Derive root height from the actual stored offsets, using measured ankle height as floor reference.
            var originPose=Forward(RawFrame.Identity(Vector3.zero),s,new PoseConvention());
            float rootHeight=s.measurements.ankleHeight-Mathf.Min(originPose.positions[7].y,originPose.positions[8].y);
            return Forward(RawFrame.Identity(Vector3.up*rootHeight),s,new PoseConvention());
        }
    }

    public sealed class BaselineAccumulator
    {
        private readonly Baseline value = new Baseline();
        private Vector2 pelvisDirection, headDirection, hmdDirection;
        public int Count => value.samples;
        public double Duration => value.samples == 0 ? 0 : value.endTime - value.startTime;
        public void Add(double time, JointPose pose, Vector3 hmd, Quaternion hmdRotation, Vector3 eyeOffset, RoomTransform room, bool hmdValid = true)
        {
            // Compute every heading first so a rejected sample leaves the accumulator unchanged.
            var pelvisYaw = Direction(PoseMath.Yaw(room.Apply(pose.rotations[0])));
            var headYaw = Direction(PoseMath.Yaw(room.Apply(pose.rotations[15])));
            var hmdYaw = hmdValid ? Direction(PoseMath.Yaw(hmdRotation)) : Vector2.zero;
            if (value.samples == 0) value.startTime = time;
            value.endTime = time; value.samples++;
            value.pelvis += room.Apply(pose.positions[0]);
            value.head += room.Apply(pose.positions[15] + pose.rotations[15]*eyeOffset);
            pelvisDirection += pelvisYaw; headDirection += headYaw;
            // An idle or untracked headset (performer without HMD) contributes nothing.
            if (hmdValid) { value.hmdSamples++; value.hmdPosition += hmd; hmdDirection += hmdYaw; }
        }
        private static Vector2 Direction(float yaw) => new Vector2(Mathf.Sin(yaw*Mathf.Deg2Rad),Mathf.Cos(yaw*Mathf.Deg2Rad));
        private static float MeanYaw(Vector2 d)
        {
            if (d.sqrMagnitude < 1e-6f) throw new InvalidOperationException("Unstable heading during baseline.");
            return Mathf.Atan2(d.x,d.y)*Mathf.Rad2Deg;
        }
        public Baseline Finish(double minimumSeconds = 3)
        {
            if (value.samples < 2 || Duration < minimumSeconds) throw new InvalidOperationException("Need three seconds of received baseline frames.");
            var result = JsonCopy.Of(value);
            result.pelvis /= value.samples; result.head /= value.samples;
            result.pelvisYaw = MeanYaw(pelvisDirection); result.headYaw = MeanYaw(headDirection);
            if (value.hmdSamples > 0)
            {
                result.hmdPosition /= value.hmdSamples; result.hmdYaw = MeanYaw(hmdDirection);
                result.heightDifference = result.hmdPosition.y-result.head.y;
            }
            return result;
        }
    }
}
