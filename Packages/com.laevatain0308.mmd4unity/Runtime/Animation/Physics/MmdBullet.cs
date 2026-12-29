using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    // Blittable, model-space bridge. One native call per tick for a whole rig.
    sealed class MmdBullet : IDisposable
    {
        const string Library = "MmdBullet";
        public const int AbiVersion = 27502;
        [StructLayout(LayoutKind.Sequential)]
        struct Rigid
        {
            public Pose rest;
            public int mode, shape, group, mask;
            public Vector3 size;
            public float mass, linear, angular, bounce, friction;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Joint
        {
            public Pose rest;
            public int a, b;
            public Vector3 min, minAngle, max, maxAngle, spring, angularSpring;
        }
        struct CacheEntry
        {
            public int body, bone, offset;
            public byte mode;
        }

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int mmd_abi();
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr mmd_create(int count, [In] Rigid[] bodies, int constraints, [In] Joint[] joints, IntPtr initial);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int mmd_step(IntPtr world, int count, IntPtr targets, IntPtr result);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void mmd_destroy(IntPtr world);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void mmd_impulse(IntPtr world, int index, int local, float x, float y, float z, float a, float b, float c);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int mmd_checkpoint_capture(IntPtr world);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int mmd_checkpoint_read(IntPtr world, [Out] byte[] buffer, int capacity);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int mmd_checkpoint_load(IntPtr world, [In] byte[] buffer, int size, IntPtr output);

        readonly Rigid[] bodies;
        readonly Joint[] joints;
        readonly Pose[] offsets, targets;
        readonly int[] bones, impulses;
        readonly CacheEntry[] cacheEntries;
        readonly PmxAsset.Morph[] morphs;
        internal readonly Pose[] Result;
        internal readonly int FrameBytes;
        IntPtr world;
        bool rebuild;
        GCHandle inputPin, outputPin;

        static bool Valid(Vector3 v) => float.IsFinite(v.sqrMagnitude);
        static Pose Rest(Vector3 p, Vector3 r)
        {
            if (!Valid(p) || !Valid(r)) throw new ArgumentException("Non-finite PMX transform");
            return new Pose(p, Quaternion.Euler(r * Mathf.Rad2Deg));
        }

        public MmdBullet(PmxAsset p)
        {
            if (Marshal.SizeOf<Rigid>() != 76 || Marshal.SizeOf<Joint>() != 108 ||
                Marshal.SizeOf<Pose>() != 28 || mmd_abi() != AbiVersion)
                throw new InvalidOperationException("Incompatible MmdBullet plug-in");
            int n = p.rigidBodies.Length;
            bodies = new Rigid[n];
            offsets = new Pose[n];
            targets = new Pose[n];
            Result = new Pose[n];
            bones = new int[n];
            int mode1Count = 0, mode2Count = 0;
            for (int i = 0; i < n; i++)
            {
                ref var r = ref p.rigidBodies[i];
                if (r.bone < -1 || r.bone >= p.bones.Length || r.shape > 2 || r.group > 15 || r.mode > 2 ||
                    !Valid(r.size) || r.size.x <= 0 || (r.shape == 1 && (r.size.y <= 0 || r.size.z <= 0)) ||
                    (r.shape == 2 && r.size.y < 0) || (r.mode != 0 && r.mass <= 0) ||
                    !float.IsFinite(r.mass + r.linearDamping + r.angularDamping + r.friction + r.restitution))
                    throw new ArgumentException($"Invalid PMX rigid body {i}");
                var rest = Rest(r.position, r.rotation);
                bodies[i] = new Rigid {
                    rest = rest, mode = r.mode, shape = r.shape, group = r.group, mask = r.mask, size = r.size,
                    mass = r.mass, linear = Mathf.Clamp01(r.linearDamping), angular = Mathf.Clamp01(r.angularDamping),
                    bounce = r.restitution, friction = r.friction
                };
                bones[i] = r.bone;
                if (r.bone >= 0)
                {
                    rest.position -= p.bones[r.bone].position;
                    if (r.mode == 1) mode1Count++;
                    else if (r.mode == 2) mode2Count++;
                }
                offsets[i] = rest;
            }
            // Mode 0 and unbound bodies never write skeleton output (0 B).
            // Mode 1 needs position + rotation (28 B); Mode 2 only needs rotation (16 B).
            cacheEntries = new CacheEntry[mode1Count + mode2Count];
            int entryIdx = 0, m1Offset = 0, m2Offset = mode1Count * 28;
            for (int i = 0; i < n; i++)
            {
                int bone = bones[i];
                byte mode = (byte)bodies[i].mode;
                if (bone < 0 || mode == 0) continue;
                int offset = mode == 1 ? m1Offset : m2Offset;
                if (mode == 1) m1Offset += 28;
                else m2Offset += 16;
                cacheEntries[entryIdx++] = new CacheEntry { body = i, bone = bone, offset = offset, mode = mode };
            }
            FrameBytes = m2Offset;
            var links = new List<Joint>();
            foreach (var j in p.joints ?? Array.Empty<PmxAsset.Joint>())
            {
                if (j.type != 0) throw new NotSupportedException($"Unsupported PMX joint type {j.type}");
                if ((uint)j.bodyA >= n || (uint)j.bodyB >= n || j.bodyA == j.bodyB ||
                    !Valid(j.linearLower) || !Valid(j.linearUpper) || !Valid(j.angularLower) ||
                    !Valid(j.angularUpper) || !Valid(j.linearSpring) || !Valid(j.angularSpring))
                    throw new ArgumentException($"Invalid PMX joint {links.Count}");
                if (bodies[j.bodyA].mode == 0 && bodies[j.bodyB].mode == 0) continue;
                links.Add(new Joint {
                    rest = Rest(j.position, j.rotation), a = j.bodyA, b = j.bodyB,
                    min = j.linearLower, max = j.linearUpper, minAngle = j.angularLower, maxAngle = j.angularUpper,
                    spring = j.linearSpring, angularSpring = j.angularSpring
                });
            }
            joints = links.ToArray();
            morphs = p.morphs;
            var ids = new List<int>();
            for (int i = 0; i < morphs.Length; i++)
                if (morphs[i].type == 10) ids.Add(i);
            impulses = ids.ToArray();
        }

        public void Targets(MmdSkeleton rig, bool initialize)
        {
            for (int i = 0; i < bodies.Length; i++)
                if (initialize || bodies[i].mode == 0)
                    targets[i] = bones[i] < 0 ? offsets[i] : offsets[i].GetTransformedBy(rig.World(bones[i]));
            if (initialize) Create();
        }

        // Keep the joint rest frames in bind space. Only the initial body poses
        // and kinematic targets are transformed into the live world's frame.
        public void LiveTargets(Pose[] animated, Pose root, bool initialize, int remaining = 1)
        {
            for (int i = 0; i < bodies.Length; i++)
            {
                if (bodies[i].mode == 0 || initialize)
                {
                    var local = bones[i] < 0 ? offsets[i] : offsets[i].GetTransformedBy(animated[bones[i]]);
                    var next = local.GetTransformedBy(root);
                    // Spread both bone edits and root motion across catch-up ticks.
                    if (!initialize && remaining > 1 && !rebuild)
                    {
                        float t = 1f / remaining;
                        next.position = Vector3.Lerp(targets[i].position, next.position, t);
                        next.rotation = Quaternion.Slerp(targets[i].rotation, next.rotation, t);
                    }
                    targets[i] = next;
                }
                else if (rebuild) targets[i] = Result[i];
            }
            if (initialize || rebuild) Create();
            rebuild = false;
        }

        // The shipped ABI fixes body modes at creation. Switch only at grab/release,
        // retaining current body transforms, never once per drag sample.
        public void SetLiveMode(int body, int mode)
        {
            if (bodies[body].mode == mode) return;
            bodies[body].mode = mode;
            rebuild = true;
        }

        internal MmdPhysicsPriority Priority;

        void Create()
        {
            using var lease = MmdPhysicsScheduler.Enter(Priority);
            if (world != IntPtr.Zero) mmd_destroy(world);
            world = IntPtr.Zero;
            if (!inputPin.IsAllocated) inputPin = GCHandle.Alloc(targets, GCHandleType.Pinned);
            if (!outputPin.IsAllocated) outputPin = GCHandle.Alloc(Result, GCHandleType.Pinned);
            world = mmd_create(bodies.Length, bodies, joints.Length, joints, inputPin.AddrOfPinnedObject());
            if (world == IntPtr.Zero) throw new InvalidOperationException("Bullet world creation failed");
            Array.Copy(targets, Result, bodies.Length);
        }

        public void Step(float[] weights)
        {
            using var lease = MmdPhysicsScheduler.Enter(Priority);
            if (weights != null)
                foreach (int i in impulses)
                {
                    if (weights[i] == 0) continue;
                    foreach (var o in morphs[i].offsets)
                    {
                        var v = weights[i] * o.velocity;
                        var t = weights[i] * o.torque;
                        mmd_impulse(world, o.index, o.local, v.x, v.y, v.z, t.x, t.y, t.z);
                    }
                }
            if (mmd_step(world, bodies.Length, inputPin.AddrOfPinnedObject(), outputPin.AddrOfPinnedObject()) == 0)
                throw new InvalidOperationException("Invalid Bullet simulation result");
        }

        public int CaptureCheckpoint(ref byte[] buffer)
        {
            if (world == IntPtr.Zero) return 0;
            using var lease = MmdPhysicsScheduler.Enter(Priority);
            int size = mmd_checkpoint_capture(world);
            if (size <= 0) return 0;
            if (buffer == null || buffer.Length < size) buffer = new byte[size];
            return mmd_checkpoint_read(world, buffer, buffer.Length);
        }

        public bool LoadCheckpoint(byte[] buffer, int size)
        {
            if (buffer == null || size <= 0 || size > buffer.Length) return false;
            if (world == IntPtr.Zero)
            {
                for (int i = 0; i < bodies.Length; i++) targets[i] = bodies[i].rest;
                Create();
                using var first = MmdPhysicsScheduler.Enter(Priority);
                return mmd_checkpoint_load(world, buffer, size, outputPin.AddrOfPinnedObject()) != 0;
            }
            // A follower already has a usable world. Restore into a separate one
            // so even a late native validation failure leaves it able to advance.
            using var lease = MmdPhysicsScheduler.Enter(Priority);
            var candidate = mmd_create(bodies.Length, bodies, joints.Length, joints, inputPin.AddrOfPinnedObject());
            if (candidate == IntPtr.Zero) return false;
            try
            {
                if (mmd_checkpoint_load(candidate, buffer, size, outputPin.AddrOfPinnedObject()) == 0) return false;
                (world, candidate) = (candidate, world);
                return true;
            }
            finally { mmd_destroy(candidate); }
        }

        // Pack only Mode 1 (28 B) and Mode 2 (16 B) rigid bodies into a compact frame slice.
        public void Pack(Span<byte> destination)
        {
            for (int k = 0; k < cacheEntries.Length; k++)
            {
                ref var e = ref cacheEntries[k];
                if (e.mode == 1)
                {
                    var p = Result[e.body];
                    MemoryMarshal.Write(destination.Slice(e.offset, 28), ref p);
                }
                else
                {
                    var q = Result[e.body].rotation;
                    MemoryMarshal.Write(destination.Slice(e.offset, 16), ref q);
                }
            }
        }

        // Apply interpolated compact cache frames in exact PMX rigid-body order.
        public void ApplyCompact(ReadOnlySpan<byte> frameA, ReadOnlySpan<byte> frameB, float t, Pose[] solved, byte[] modes)
        {
            for (int k = 0; k < cacheEntries.Length; k++)
            {
                ref var e = ref cacheEntries[k];
                if (e.mode == 1)
                {
                    var a = MemoryMarshal.Read<Pose>(frameA.Slice(e.offset, 28));
                    var b = MemoryMarshal.Read<Pose>(frameB.Slice(e.offset, 28));
                    var q = Quaternion.Slerp(a.rotation, b.rotation, t) * Quaternion.Inverse(offsets[e.body].rotation);
                    var p = Vector3.Lerp(a.position, b.position, t) - q * offsets[e.body].position;
                    solved[e.bone] = new Pose(p, q);
                    modes[e.bone] = 1;
                }
                else
                {
                    var qa = MemoryMarshal.Read<Quaternion>(frameA.Slice(e.offset, 16));
                    var qb = MemoryMarshal.Read<Quaternion>(frameB.Slice(e.offset, 16));
                    var q = Quaternion.Slerp(qa, qb, t) * Quaternion.Inverse(offsets[e.body].rotation);
                    solved[e.bone] = new Pose(Vector3.zero, q);
                    modes[e.bone] = 2;
                }
            }
        }

        // Live output applies one full pose array directly.
        public void Apply(Pose[] a, Pose[] b, float t, Pose[] solved, byte[] modes)
        {
            for (int i = 0; i < bodies.Length; i++)
            {
                int id = bones[i];
                if (id < 0 || bodies[i].mode == 0) continue;
                var q = Quaternion.Slerp(a[i].rotation, b[i].rotation, t) * Quaternion.Inverse(offsets[i].rotation);
                var p = Vector3.Lerp(a[i].position, b[i].position, t) - q * offsets[i].position;
                solved[id] = new Pose(p, q);
                modes[id] = (byte)bodies[i].mode;
            }
        }

        public void Dispose()
        {
            if (world != IntPtr.Zero)
            {
                using var lease = MmdPhysicsScheduler.Enter(Priority);
                mmd_destroy(world);
            }
            world = IntPtr.Zero;
            if (inputPin.IsAllocated) inputPin.Free();
            if (outputPin.IsAllocated) outputPin.Free();
        }
    }
}
