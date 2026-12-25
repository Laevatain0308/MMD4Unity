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

        readonly Rigid[] bodies;
        readonly Joint[] joints;
        readonly Pose[] offsets, targets;
        readonly int[] bones, impulses;
        readonly PmxAsset.Morph[] morphs;
        internal readonly Pose[] Result;
        IntPtr world;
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
                Marshal.SizeOf<Pose>() != 28 || mmd_abi() != 27501)
                throw new InvalidOperationException("Incompatible MmdBullet plug-in");
            int n = p.rigidBodies.Length;
            bodies = new Rigid[n];
            offsets = new Pose[n];
            targets = new Pose[n];
            Result = new Pose[n];
            bones = new int[n];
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
                if (r.bone >= 0) rest.position -= p.bones[r.bone].position;
                offsets[i] = rest;
            }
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
            if (!initialize) return;
            if (world != IntPtr.Zero) mmd_destroy(world);
            world = IntPtr.Zero;
            if (!inputPin.IsAllocated) inputPin = GCHandle.Alloc(targets, GCHandleType.Pinned);
            if (!outputPin.IsAllocated) outputPin = GCHandle.Alloc(Result, GCHandleType.Pinned);
            world = mmd_create(bodies.Length, bodies, joints.Length, joints, inputPin.AddrOfPinnedObject());
            if (world == IntPtr.Zero) throw new InvalidOperationException("Bullet world creation failed");
        }

        public void Step(float[] weights)
        {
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

        // Only the main thread writes solved bone poses. The worker owns the native world.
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
            if (world != IntPtr.Zero) mmd_destroy(world);
            world = IntPtr.Zero;
            if (inputPin.IsAllocated) inputPin.Free();
            if (outputPin.IsAllocated) outputPin.Free();
        }
    }
}
