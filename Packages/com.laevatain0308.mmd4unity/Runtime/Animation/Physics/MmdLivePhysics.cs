using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    // A wall-clock Bullet world for idle characters and Realtime Timeline mode.
    // Reuse the normal skeleton passes, including mode 2 and after-physics IK.
    sealed class MmdLivePhysics : IMmdPhysicsStage
    {
        const double Step = 1.0 / 60;
        const int MaxSteps = 4;
        const int ReleaseTicks = 9; // 150 ms without a new local edit.
        MmdBullet bullet;
        readonly PmxAsset.Rigid[] bodies;
        readonly PmxAsset.Joint[] joints;
        readonly PmxAsset.Morph[] morphs;
        readonly MmdCharacterPose input;
        readonly Pose[] expected, animated, local;
        readonly int[] grabTicks;
        readonly Transform[] bones;
        readonly Pose[] original;
        readonly float scale;
        internal readonly MmdSkeleton Rig;
        Vector3 origin;
        Pose initial, current;
        float[] pendingMorph;
        bool initialized;
        double remainder;
        int steps;
        bool lastIK, lastGrants, lastWrite, trackingGrab, allowSleep;
        internal bool Sleeping { get; private set; }
        int quietSteps;
        Motion[] motion;

        // The native PMX world disables Bullet deactivation. Contact corrections
        // can keep reversing even on a settled rig. Compare excursion to the sum
        // of squared step deltas to distinguish those reversals from slow drift.
        const int WindowSteps = 120;
        struct Motion
        {
            Pose start, previous, eightStepsAgo;
            float travel, turn, range, swing, coarseTravel, coarseTurn;

            // Squared quaternion chord (4 * sin^2(theta / 2) ~= theta^2 in rad^2),
            // invariant to a change of hemisphere.
            static float AngleSq(Quaternion a, Quaternion b)
            {
                float sign = Quaternion.Dot(a, b) < 0 ? -1 : 1;
                float x = a.x - sign * b.x, y = a.y - sign * b.y;
                float z = a.z - sign * b.z, w = a.w - sign * b.w;
                return x * x + y * y + z * z + w * w;
            }

            public void Begin(Pose pose)
            {
                start = previous = eightStepsAgo = pose;
                travel = turn = range = swing = coarseTravel = coarseTurn = 0;
            }

            public void Observe(Pose pose, bool coarse)
            {
                // Eight aligned steps give up to 8x the summed squared one-step deltas.
                // Cancels high-frequency contact sub-harmonics while keeping 0.5-2 Hz swings awake.
                if (coarse)
                {
                    coarseTravel += (pose.position - eightStepsAgo.position).sqrMagnitude;
                    coarseTurn += AngleSq(pose.rotation, eightStepsAgo.rotation);
                    eightStepsAgo = pose;
                }
                travel += (pose.position - previous.position).sqrMagnitude;
                turn += AngleSq(pose.rotation, previous.rotation);
                range = Mathf.Max(range, (pose.position - start.position).sqrMagnitude);
                swing = Mathf.Max(swing, AngleSq(pose.rotation, start.rotation));
                previous = pose;
            }

            // Absolute caps in model space (0.12 PMX units and ~12 degrees: 2*sin(6 deg) ~= 0.21).
            // Floors: 0.001 PMX units (1e-6) and ~0.1 degrees (3.1e-6 in rad^2).
            // Even below the caps, coherent drift or smooth oscillation keeps the world awake.
            public bool Quiet => range <= .12f * .12f && swing <= .21f * .21f &&
                (range <= 1e-6f || (range <= 2 * travel && coarseTravel <= 5 * travel)) &&
                (swing <= 3.1e-6f || (swing <= 2 * turn && coarseTurn <= 5 * turn));
        }

        void Wake()
        {
            Sleeping = false;
            quietSteps = 0;
        }

        internal MmdLivePhysics(PmxAsset model, Transform[] bones, Pose root, float scale,
            MmdCharacterPose held, MmdSkeleton displayed, bool writeTransforms)
        {
            bodies = model.rigidBodies;
            joints = model.joints;
            morphs = model.morphs;
            Rig = new MmdSkeleton(model);
            this.bones = bones;
            this.scale = scale;
            origin = root.position;
            initial = current = new Pose(Vector3.zero, root.rotation);
            input = new MmdCharacterPose(model);
            input.Clear();
            expected = new Pose[bones.Length];
            animated = new Pose[bones.Length];
            grabTicks = new int[bones.Length];
            if (held == null && writeTransforms) original = new Pose[bones.Length];
            if (held != null)
            {
                CopyPose(held);
                for (int i = 0; i < bones.Length; i++)
                    expected[i] = displayed != null ? displayed.LocalPose(i) : ReadLocal(i);
            }
            else
            {
                for (int i = 0; i < bones.Length; i++)
                {
                    expected[i] = ReadLocal(i);
                    if (original != null) original[i] = expected[i];
                    input.offset[i] = Rig.Offset(i, expected[i].position);
                    input.rotation[i] = expected[i].rotation;
                }
            }
            local = new Pose[bodies.Length];
            bullet = new MmdBullet(model);
        }

        internal bool Current(PmxAsset model, float size) => Rig.Current(model) &&
            bodies == model.rigidBodies && joints == model.joints && morphs == model.morphs &&
            Mathf.Approximately(scale, size);

        Pose ReadLocal(int i)
        {
            bones[i].GetLocalPositionAndRotation(out var p, out var q);
            return new Pose(p, q);
        }

        void SyncExpected()
        {
            for (int i = 0; i < bones.Length; i++)
                expected[i] = ReadLocal(i);
        }

        void CopyPose(MmdCharacterPose source) => CopyPose(source, input);

        static void CopyPose(MmdCharacterPose source, MmdCharacterPose input)
        {
            Array.Copy(source.offset, input.offset, source.offset.Length);
            Array.Copy(source.morphOffset, input.morphOffset, source.morphOffset.Length);
            Array.Copy(source.rotation, input.rotation, source.rotation.Length);
            Array.Copy(source.morphRotation, input.morphRotation, source.morphRotation.Length);
            Array.Copy(source.disabled, input.disabled, source.disabled.Length);
            Array.Copy(source.morph, input.morph, source.morph.Length);
        }

        // A seek owns its own world until the main thread takes it. Only captured
        // arrays, copied curves and model-space poses are accessed by the worker.
        internal sealed class WarmupJob
        {
            readonly MmdBullet world;
            readonly MmdSkeleton rig;
            readonly MmdCharacterPose sample, finalPose;
            readonly Pose[] animated;
            readonly MmdPhysicsSession.Clip[] clips;
            readonly Dictionary<int, Pose> external;
            readonly bool ik, grants, morphs;
            readonly float weight;
            readonly double start, target;
            readonly int steps;
            readonly Pose root;
            readonly Task task;
            volatile bool cancelled;

            internal WarmupJob(PmxAsset model, Pose root, MmdPhysicsSession.Clip[] clips, double start,
                double target, int steps, float weight, MmdCharacterPose finalPose, bool ik, bool grants,
                bool morphs, Dictionary<int, Pose> external)
            {
                this.root = root;
                this.clips = clips;
                this.start = start;
                this.target = target;
                this.steps = steps;
                this.weight = weight;
                this.ik = ik;
                this.grants = grants;
                this.morphs = morphs;
                this.external = new Dictionary<int, Pose>(external);
                this.finalPose = new MmdCharacterPose(model);
                CopyPose(finalPose, this.finalPose);
                sample = new MmdCharacterPose(model);
                rig = new MmdSkeleton(model);
                animated = new Pose[model.bones.Length];
                world = new MmdBullet(model) { Priority = MmdPhysicsPriority.Playhead };
                task = Task.Run(Run);
            }

            void Prepare(double time, bool final, bool initialize)
            {
                var pose = final ? finalPose : sample;
                if (!final)
                {
                    sample.Clear();
                    float total = 0;
                    foreach (var clip in clips) total += clip.Weight(time);
                    float scale = weight / Mathf.Max(1, total);
                    foreach (var clip in clips)
                    {
                        float w = clip.Weight(time);
                        if (w > 0) clip.Sample(time, sample, w * scale);
                    }
                    sample.Finish(morphs);
                }
                rig.Prepare(pose, ik, grants, external);
                for (int i = 0; i < animated.Length; i++) animated[i] = rig.World(i);
                world.LiveTargets(animated, new Pose(Vector3.zero, root.rotation), initialize);
            }

            void Run()
            {
                if (cancelled) return;
                int moving = Math.Clamp((int)Math.Round((target - start) / Step), 0, steps);
                Prepare(start, moving == 0, true);
                for (int i = 1; i <= steps && !cancelled; i++)
                {
                    int frame = i - (steps - moving);
                    if (frame > 0) Prepare(start + frame * Step, i == steps, false);
                    if (cancelled) return;
                    world.Step(i == steps ? finalPose.morph : frame > 0 ? sample.morph : null);
                }
            }

            internal void Cancel()
            {
                cancelled = true;
                MmdPhysicsScheduler.Track(task.ContinueWith(done =>
                {
                    _ = done.Exception;
                    world.Dispose();
                }, TaskScheduler.Default));
            }

            internal bool Publish(MmdLivePhysics live, bool wait)
            {
                if (!wait && !task.IsCompleted) return false;
                task.GetAwaiter().GetResult();
                var old = live.bullet;
                live.bullet = world;
                world.Priority = MmdPhysicsPriority.Live;
                old.Priority = MmdPhysicsPriority.Precompute;
                MmdPhysicsScheduler.Track(Task.Run(old.Dispose));
                live.initial = live.current = new Pose(Vector3.zero, root.rotation);
                live.origin = root.position;
                live.initialized = true;
                live.remainder = 0;
                live.steps = 0;
                live.Wake();
                return true;
            }
        }

        internal void Preview(MmdCharacterPose source, bool writeTransforms, bool ik, bool grants,
            Dictionary<int, Pose> external)
        {
            Wake();
            trackingGrab = false;
            CopyPose(source);
            pendingMorph = null;
            Array.Clear(grabTicks, 0, grabTicks.Length);
            Rig.Solve(input, writeTransforms ? bones : null, ik, grants, external, null, 0);
            SyncExpected();
        }

        internal void ApplyWarmup(bool writeTransforms, bool ik, bool grants, Dictionary<int, Pose> external)
        {
            // Detect edits made while the worker ran, before writing any simulated locals.
            ReadEdits();
            Rig.SolveLive(input, writeTransforms ? bones : null, ik, grants, external, this, true);
            if (writeTransforms) SyncExpected();
        }

        // Feed a continuous Timeline animation frame into the running Bullet
        // world without resetting velocity or contact history.
        internal void UpdatePose(MmdCharacterPose source, bool writeTransforms, bool ik, bool grants, Dictionary<int, Pose> external)
        {
            Wake();
            CopyPose(source);
            pendingMorph = input.morph;
            steps = 0;
            Rig.SolveLive(input, writeTransforms ? bones : null, ik, grants, external, this, true);
            if (writeTransforms) SyncExpected();
        }

        // Track local edits, not world changes propagated from a parent. Only
        // override the edited channel and keep the other animation channels.
        bool ReadEdits()
        {
            bool changed = false, grabbed = false;
            for (int i = 0; i < bones.Length; i++)
            {
                bones[i].GetLocalPositionAndRotation(out var p, out var q);
                ref var last = ref expected[i];
                bool move = (last.position - p).sqrMagnitude > 1e-12f;
                // Quaternion.operator == ignores small drags. Compare the vector
                // part of the relative rotation, invariant under q -> -q.
                bool rotate = !last.rotation.Equals(q);
                if (rotate)
                {
                    var delta = Quaternion.Inverse(last.rotation) * q;
                    rotate = delta.x * delta.x + delta.y * delta.y + delta.z * delta.z > 1e-12f;
                }
                if (move)
                {
                    input.offset[i] = Rig.Offset(i, p);
                    input.morphOffset[i] = Vector3.zero;
                    if (original != null) original[i].position = p;
                }
                if (rotate)
                {
                    input.rotation[i] = q;
                    input.morphRotation[i] = Quaternion.identity;
                    if (original != null) original[i].rotation = q;
                }
                if (move || rotate)
                {
                    changed = true;
                    last = new Pose(p, q);
                    grabTicks[i] = ReleaseTicks;
                }
                else if (grabTicks[i] > 0) grabTicks[i] = Math.Max(0, grabTicks[i] - steps);
                grabbed |= grabTicks[i] > 0;
            }
            if (!grabbed && !trackingGrab) return changed;
            trackingGrab = grabbed;
            for (int i = 0; i < bodies.Length; i++)
            {
                ref var body = ref bodies[i];
                if (body.mode == 0 || body.bone < 0) continue;
                bullet.SetLiveMode(i, grabTicks[body.bone] > 0 ? 0 : body.mode);
            }
            return changed;
        }

        internal bool Tick(double elapsed, Pose root, bool writeTransforms,
            bool ik, bool grants, Dictionary<int, Pose> external, bool sleep)
        {
            allowSleep = sleep;
            if (!sleep) Wake();
            remainder += Math.Clamp(elapsed, 0, MaxSteps * Step);
            steps = (int)(remainder / Step);
            if (steps == 0) return false;
            remainder -= steps * Step;
            var next = new Pose((root.position - origin) / scale, root.rotation);
            bool edited = ReadEdits();
            if (edited || trackingGrab || !next.position.Equals(current.position) ||
                !next.rotation.Equals(current.rotation) || ik != lastIK || grants != lastGrants || lastWrite != writeTransforms)
                Wake();
            if (Sleeping) return false;
            lastWrite = writeTransforms;
            lastIK = ik;
            lastGrants = grants;
            current = next;
            Rig.SolveLive(input, writeTransforms ? bones : null, ik, grants, external, this, edited);
            if (writeTransforms) SyncExpected();
            return true;
        }

        public void Evaluate(double time, Pose[] animated, Pose[] solved, byte[] modes)
        {
            if (!initialized)
            {
                bullet.LiveTargets(animated, initial, true);
                initialized = true;
            }
            for (int remaining = steps; remaining > 0; remaining--)
            {
                bullet.LiveTargets(animated, current, false, remaining);
                // Fire impulse morphs at most once per advanced Timeline frame, never on held frames.
                bool monitor = allowSleep && pendingMorph == null && !trackingGrab;
                if (monitor && quietSteps == 0)
                {
                    motion ??= new Motion[bodies.Length];
                    for (int i = 0; i < motion.Length; i++) motion[i].Begin(bullet.Result[i]);
                }
                bullet.Step(pendingMorph);
                pendingMorph = null;
                if (!monitor) continue;
                for (int i = 0; i < motion.Length; i++)
                    if (bodies[i].mode != 0) motion[i].Observe(bullet.Result[i], (quietSteps & 7) == 7);
                if (++quietSteps == WindowSteps)
                {
                    quietSteps = 0;
                    Sleeping = true;
                    for (int i = 0; i < motion.Length; i++)
                        if (!motion[i].Quiet) { Sleeping = false; break; }
                    if (Sleeping) break;
                }
            }
            var inverse = Quaternion.Inverse(current.rotation);
            for (int i = 0; i < local.Length; i++)
            {
                var body = bullet.Result[i];
                local[i] = new Pose(inverse * (body.position - current.position), inverse * body.rotation);
            }
            bullet.Apply(local, local, 0, solved, modes);
        }

        public void Reset()
        {
            bullet.Priority = MmdPhysicsPriority.Precompute;
            MmdPhysicsScheduler.Track(Task.Run(bullet.Dispose));
            if (original == null) return;
            for (int i = 0; i < original.Length; i++)
                if (bones[i]) bones[i].SetLocalPositionAndRotation(original[i].position, original[i].rotation);
        }
    }
}
