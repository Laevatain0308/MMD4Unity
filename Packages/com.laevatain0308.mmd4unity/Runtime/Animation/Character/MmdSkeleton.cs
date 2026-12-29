using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    sealed class MmdSkeleton
    {
        const int IK = 0x20, Local = 0x80, Rotate = 0x100, Move = 0x200, Fixed = 0x400,
            AfterPhysics = 0x1000, External = 0x2000;
        struct Joint
        {
            public Pose input, grant, local, world;
            public Quaternion correction;
            public int stamp;
        }
        readonly PmxAsset.Bone[] bones;
        readonly int[] order, parents, path;
        readonly Vector3[] rest;
        readonly Joint[] joints;
        readonly int split;
        int version;
        internal ulong Revision { get; private set; }

        // The physics pass mutates joint inputs and IK corrections. Preserve the
        // pre-physics state separately from the published pose, only on live rigs.
        Joint[] prepared;
        int preparedVersion;
        bool preparedValid, preparedIK, preparedGrants;
        Pose[] animated, solved;
        byte[] modes;
        int[] hierarchy;
        public bool Current(PmxAsset p) => p && p.bones == bones;

        public MmdSkeleton(PmxAsset p)
        {
            bones = p.bones;
            int n = bones.Length;
            parents = new int[n];
            Array.Fill(parents, -1);
            path = new int[n];
            rest = new Vector3[n];
            joints = new Joint[n];
            for (int i = 0; i < n; i++)
            {
                int parent = bones[i].parent;
                if ((uint)parent < n)
                {
                    int j = parent;
                    while (j >= 0 && j != i)
                        j = parents[j];
                    if (j < 0)
                        parents[i] = parent;
                }
                rest[i] = bones[i].position - (parents[i] < 0 ? Vector3.zero : bones[parent].position);
            }
            order = Enumerable.Range(0, n).OrderBy(i => bones[i].flags & AfterPhysics).ThenBy(i => bones[i].layer).ToArray();
            while (split < n && (bones[order[split]].flags & AfterPhysics) == 0)
                split++;
        }

        // Rebuild only the missing part of the parent path. No recursion or scene reads.
        internal Pose World(int i)
        {
            int count = 0, j = i;
            while (j >= 0 && joints[j].stamp != version)
            {
                path[count++] = j;
                j = parents[j];
            }
            var p = j < 0 ? Pose.identity : joints[j].world;
            while (count > 0)
            {
                j = path[--count];
                ref var s = ref joints[j];
                p = new Pose(p.position + p.rotation * (rest[j] + s.local.position), p.rotation * s.local.rotation);
                s.world = p;
                s.stamp = version;
            }
            return p;
        }

        // Explicit quaternion power preserves the angle for negative grants
        // and extrapolation, including when the input quaternion changes sign.
        internal static Quaternion Weighted(Quaternion q, float weight)
        {
            if (weight == 1)
                return q;
            if (q.w < 0)
                q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
            float length = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z);
            if (length < 1e-12f)
                return Quaternion.identity;
            float half = weight * Mathf.Atan2(length, q.w);
            float scale = Mathf.Sin(half) / length;
            return new Quaternion(q.x * scale, q.y * scale, q.z * scale, Mathf.Cos(half));
        }

        Quaternion Project(int i, Quaternion q)
        {
            ref var b = ref bones[i];
            if ((b.flags & Fixed) == 0 || b.fixedAxis.sqrMagnitude < 1e-12f)
                return q;
            var v = Vector3.Project(new Vector3(q.x, q.y, q.z), b.fixedAxis);
            return new Quaternion(v.x, v.y, v.z, q.w).normalized;
        }

        public void Solve(MmdCharacterPose pose, Transform[] transforms, bool ik, bool grants, Dictionary<int, Pose> external,
            IMmdPhysicsStage stage, double time)
        {
            preparedValid = false;
            Prepare(pose, ik, grants, external);
            if (stage != null) Simulate(stage, time, false);
            Finish(pose, transforms, ik, grants, external);
        }

        internal void SolveLive(MmdCharacterPose pose, Transform[] transforms, bool ik, bool grants,
            Dictionary<int, Pose> external, MmdLivePhysics stage, bool inputChanged)
        {
            bool reuse = !inputChanged && preparedValid && preparedIK == ik && preparedGrants == grants;
            if (reuse)
            {
                Array.Copy(prepared, joints, joints.Length);
                version = preparedVersion;
            }
            else
            {
                Prepare(pose, ik, grants, external);
                prepared ??= new Joint[joints.Length];
                Array.Copy(joints, prepared, joints.Length);
                preparedVersion = version;
                preparedIK = ik;
                preparedGrants = grants;
                preparedValid = true;
            }
            Simulate(stage, 0, reuse);
            Finish(pose, transforms, ik, grants, external);
        }

        void Finish(MmdCharacterPose pose, Transform[] transforms, bool ik, bool grants, Dictionary<int, Pose> external)
        {
            Pass(split, order.Length, pose, ik, grants, external);
            Revision++;
            if (transforms == null) return; // Non-serialized Editor preview.
            for (int i = 0; i < bones.Length; i++)
            {
                var local = joints[i].local;
                transforms[i].SetLocalPositionAndRotation(rest[i] + local.position, local.rotation);
            }
        }

        internal bool Matches(Transform[] transforms)
        {
            for (int i = 0; i < joints.Length; i++)
            {
                var bone = transforms[i];
                if (!bone) return false;
                bone.GetLocalPositionAndRotation(out var p, out var q);
                var local = LocalPose(i);
                if (!p.Equals(local.position) && (p - local.position).sqrMagnitude > 1e-12f) return false;
                if (!q.Equals(local.rotation))
                {
                    // Transform may normalize or flip a quaternion during assignment.
                    var d = Quaternion.Inverse(q) * local.rotation;
                    if (d.x * d.x + d.y * d.y + d.z * d.z > 1e-12f) return false;
                }
            }
            return true;
        }

        internal Pose LocalPose(int i) => new(rest[i] + joints[i].local.position, joints[i].local.rotation);
        internal Vector3 Offset(int i, Vector3 position) => position - rest[i];

        internal void Prepare(MmdCharacterPose pose, bool ik, bool grants, Dictionary<int, Pose> external)
        {
            version = 1;
            for (int i = 0; i < bones.Length; i++)
            {
                ref var s = ref joints[i];
                s.stamp = 0;
                s.grant = Pose.identity;
                s.correction = Quaternion.identity;
                s.local = s.input = new Pose(pose.offset[i] + pose.morphOffset[i],
                    pose.morphRotation[i] * Project(i, pose.rotation[i]));
            }
            Pass(0, split, pose, ik, grants, external);
        }

        void Simulate(IMmdPhysicsStage stage, double time, bool reuseAnimated)
        {
            if (animated == null)
            {
                animated = new Pose[bones.Length];
                solved = new Pose[bones.Length];
                modes = new byte[bones.Length];
                int Depth(int i)
                {
                    int depth = 0;
                    while ((i = parents[i]) >= 0) depth++;
                    return depth;
                }
                hierarchy = Enumerable.Range(0, bones.Length).OrderBy(Depth).ToArray();
            }
            if (!reuseAnimated)
                for (int i = 0; i < bones.Length; i++) animated[i] = World(i);
            Array.Clear(modes, 0, modes.Length);
            stage.Evaluate(time, animated, solved, modes);
            // Compute locals against already updated parents. Mode 2 keeps
            // animated local translation while taking the simulated rotation.
            version++;
            foreach (int i in hierarchy)
            {
                if (modes[i] == 0) continue;
                var parent = parents[i] < 0 ? Pose.identity : World(parents[i]);
                var inv = Quaternion.Inverse(parent.rotation);
                ref var joint = ref joints[i];
                if (modes[i] == 1)
                    joint.local.position = inv * (solved[i].position - parent.position) - rest[i];
                // Inverse assumes a unit quaternion. Without normalization the
                // parent's norm error doubles at each link of long hair chains.
                joint.local.rotation = (inv * solved[i].rotation).normalized;
                joint.input = joint.local;
                joint.correction = Quaternion.identity;
            }
        }

        void Pass(int begin, int end, MmdCharacterPose pose, bool ik, bool grants, Dictionary<int, Pose> external)
        {
            for (int k = begin; k < end; k++)
            {
                int i = order[k];
                ref var b = ref bones[i];
                ref var s = ref joints[i];
                int j = b.inheritParent;
                if (grants && (b.flags & (Rotate | Move)) != 0 && (uint)j < bones.Length && j != i)
                {
                    var source = joints[j].local;
                    if ((b.flags & Local) != 0)
                    {
                        source = World(j);
                        source.position -= bones[j].position;
                    }
                    if ((b.flags & Rotate) != 0)
                        s.grant.rotation = Weighted(source.rotation, b.inheritWeight);
                    if ((b.flags & Move) != 0)
                        s.grant.position = source.position * b.inheritWeight;
                    s.local.position = s.input.position + s.grant.position;
                    s.local.rotation = Project(i, s.correction * (s.input.rotation * s.grant.rotation));
                    version++;
                }
                if ((b.flags & External) != 0 && external.TryGetValue(b.externalKey, out var delta))
                {
                    var world = World(i);
                    var parent = parents[i] < 0 ? Pose.identity : World(parents[i]);
                    var inv = Quaternion.Inverse(parent.rotation);
                    s.local.position = inv * (delta.position + delta.rotation * world.position - parent.position) - rest[i];
                    s.local.rotation = Project(i, inv * delta.rotation * world.rotation);
                    version++;
                }
                if (ik && (b.flags & IK) != 0 && pose.disabled[i] < .5f && (uint)b.target < bones.Length && b.links != null)
                    CCD(i);
            }
        }

        static Vector3 Unit(int k) => k == 0 ? Vector3.right : k == 1 ? Vector3.up : Vector3.forward;
        static Quaternion Turn(int k, float radians) => Quaternion.AngleAxis(radians * Mathf.Rad2Deg, Unit(k));

        // Choose a bounded middle axis. All three products are anti-cyclic.
        static Quaternion Limit(Quaternion q, Vector3 lo, Vector3 hi)
        {
            const float half = Mathf.PI * .5f;
            int b = lo.x > -half && hi.x < half ? 0 : lo.y > -half && hi.y < half ? 1 : 2;
            int a = (b + 1) % 3, c = (b + 2) % 3;
            var m = Matrix4x4.Rotate(q);
            float middle = Mathf.Asin(Mathf.Clamp(-m[a, c], -1, 1));
            bool singular = Mathf.Abs(m[a, c]) > .999999f;
            float first = singular ? Mathf.Atan2(-m[c, b], m[b, b]) : Mathf.Atan2(m[b, c], m[c, c]);
            float last = singular ? 0 : Mathf.Atan2(m[a, b], m[a, a]);
            return Turn(a, Mathf.Clamp(first, lo[a], hi[a])) * Turn(b, Mathf.Clamp(middle, lo[b], hi[b])) *
                Turn(c, Mathf.Clamp(last, lo[c], hi[c]));
        }

        static float Signed(float angle) => Mathf.Atan2(Mathf.Sin(angle), Mathf.Cos(angle));

        // Work in the parent frame. Projecting both directions onto the hinge
        // plane avoids Euler flips for knees bending past 90 degrees.
        static Quaternion Hinge(Quaternion q, Vector3 from, Vector3 to, int k, float lo, float hi, float step)
        {
            var axis = Unit(k);
            float current = Signed(2 * Mathf.Atan2(q[k], q.w));
            if (current < lo && current + 2 * Mathf.PI <= hi)
                current += 2 * Mathf.PI;
            else if (current > hi && current - 2 * Mathf.PI >= lo)
                current -= 2 * Mathf.PI;
            var x = Vector3.ProjectOnPlane(Quaternion.Inverse(q) * from, axis);
            var y = Vector3.ProjectOnPlane(to, axis);
            float target = current;
            if (x.sqrMagnitude > 1e-12f && y.sqrMagnitude > 1e-12f)
            {
                float angle = Mathf.Atan2(Vector3.Dot(axis, Vector3.Cross(x, y)), Vector3.Dot(x, y));
                target = current + Signed(angle - current);
                if (target > hi && target - 2 * Mathf.PI >= lo)
                    target -= 2 * Mathf.PI;
                if (target < lo && target + 2 * Mathf.PI <= hi)
                    target += 2 * Mathf.PI;
            }
            return Turn(k, Mathf.Clamp(Mathf.MoveTowards(current, target, step), lo, hi));
        }

        void CCD(int i)
        {
            ref var b = ref bones[i];
            var goal = World(i).position;
            for (int pass = 0; pass < Math.Min(256, b.iterations); pass++)
            {
                bool moved = false;
                for (int index = 0; index < b.links.Length; index++)
                {
                    ref var link = ref b.links[index];
                    int j = link.bone;
                    if ((uint)j >= bones.Length)
                        continue;
                    var end = World(b.target).position;
                    if ((goal - end).sqrMagnitude < 1e-10f)
                        return;
                    var pivot = World(j).position;
                    var inv = parents[j] < 0 ? Quaternion.identity : Quaternion.Inverse(World(parents[j]).rotation);
                    var from = inv * (end - pivot);
                    var to = inv * (goal - pivot);
                    if (from.sqrMagnitude < 1e-12f || to.sqrMagnitude < 1e-12f)
                        continue;
                    ref var s = ref joints[j];
                    var old = s.local.rotation;
                    float step = Mathf.Clamp(b.angleLimit * (index + 1), 0, Mathf.PI);
                    var lo = Vector3.Min(link.lower, link.upper);
                    var hi = Vector3.Max(link.lower, link.upper);
                    int mask = link.limited == 0 ? 7 : ((lo.x != 0 || hi.x != 0) ? 1 : 0) |
                        ((lo.y != 0 || hi.y != 0) ? 2 : 0) | ((lo.z != 0 || hi.z != 0) ? 4 : 0);
                    Quaternion q;
                    if (mask == 0)
                        q = Quaternion.identity;
                    else if (mask is 1 or 2 or 4)
                    {
                        int axis = mask >> 1;
                        // A straight two-link chain has zero cross product even
                        // when the goal is inside its reach. Seed the permitted bend.
                        if (pass == 0 && index == 0 && b.links.Length > 1 && to.sqrMagnitude < from.sqrMagnitude &&
                            Vector3.Dot(from, to) > 0 && Vector3.Cross(from, to).sqrMagnitude < 1e-12f &&
                            Mathf.Abs(old[axis]) < 1e-6f && parents[j] == b.links[1].bone)
                        {
                            float bend = Mathf.Min(step, .05f) * (hi[axis] > -lo[axis] ? 1 : -1);
                            q = Turn(axis, Mathf.Clamp(bend, lo[axis], hi[axis]));
                        }
                        else
                            q = Hinge(old, from, to, axis, lo[axis], hi[axis], step);
                    }
                    else
                    {
                        var delta = Quaternion.FromToRotation(from, to);
                        q = Quaternion.RotateTowards(Quaternion.identity, delta, step * Mathf.Rad2Deg) * old;
                        if (link.limited != 0)
                            q = Limit(q, lo, hi);
                    }
                    q = Project(j, q).normalized;
                    var change = q * Quaternion.Inverse(old);
                    if (change.x * change.x + change.y * change.y + change.z * change.z < 1e-14f)
                        continue;
                    s.correction = (change * s.correction).normalized;
                    s.local.rotation = q;
                    moved = true;
                    version++;
                }
                if (!moved)
                    break;
            }
        }
    }
}
