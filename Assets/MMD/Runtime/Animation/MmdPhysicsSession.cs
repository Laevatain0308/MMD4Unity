using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Timeline;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    // A session owns one uninterrupted interval of one mixer. Imported key and
    // definition arrays are immutable. All Timeline objects are read on the main
    // thread, including when validating an existing session after an edit.
    sealed class MmdPhysicsSession : IMmdPhysicsStage
    {
        sealed class Clip
        {
            readonly MmdClip asset;
            readonly MmdBinding binding;
            readonly double start, end, speed, trim, fadeIn, fadeOut;
            readonly AnimationCurve enter, exit;

            public Clip(TimelineClip c, MmdTrackLookup lookup, Dictionary<VmdAsset, MmdBinding> map)
            {
                asset = c.asset as MmdClip;
                start = c.start;
                end = c.end;
                speed = c.timeScale;
                trim = c.clipIn;
                fadeIn = c.mixInDuration;
                fadeOut = c.mixOutDuration;
                if (fadeIn > 0) enter = new AnimationCurve(c.mixInCurve.keys);
                if (fadeOut > 0) exit = new AnimationCurve(c.mixOutCurve.keys);
                if (!asset || !asset.motion || asset.motion.boneTracks == null) return;
                if (!map.TryGetValue(asset.motion, out binding))
                    map.Add(asset.motion, binding = new MmdBinding(asset.motion, lookup));
            }

            public bool Current(TimelineClip c) =>
                asset == c.asset && start == c.start && end == c.end && speed == c.timeScale && trim == c.clipIn &&
                fadeIn == c.mixInDuration && fadeOut == c.mixOutDuration &&
                (enter == null || enter.Equals(c.mixInCurve)) && (exit == null || exit.Equals(c.mixOutCurve)) &&
                (binding == null ? !asset || !asset.motion : asset && binding.Current && asset.motion == binding.motion);

            public float Weight(double time)
            {
                if (binding == null || time < start || time >= end) return 0;
                float a = enter == null ? 1 : Mathf.Clamp01(enter.Evaluate((float)(time - start) / (float)fadeIn));
                float b = exit == null ? 1 : Mathf.Clamp01(exit.Evaluate((float)(time - end + fadeOut) / (float)fadeOut));
                return a * b;
            }

            public void Sample(double time, MmdPose pose, float weight) =>
                binding.Sample(pose, ((time - start) * speed + trim) * 30, weight);
        }

        const int Rate = 60;
        readonly Clip[] clips;
        readonly float[] weights;
        readonly MmdPose pose;
        readonly MmdSkeleton rig;
        readonly MmdBullet bullet;
        readonly Dictionary<int, Pose> external;
        readonly bool ik, grants, morphs;
        readonly int budget, ahead, last;
        readonly float trackWeight;
        readonly double origin, end;
        readonly Pose[][] ring;
        readonly object gate = new();
        readonly PmxAsset.Rigid[] rigidBodies;
        readonly PmxAsset.Joint[] constraints;
        readonly PmxAsset.Morph[] definitions;
        int first, head = -1, wanted, requested, limit, allocated;
        bool running, cancelled;
        string failure;

        public string Failure { get { lock (gate) return failure; } }
        public long Bytes { get { lock (gate) return allocated * (long)rigidBodies.Length * 28; } }
        public double Through { get { lock (gate) return origin + Math.Max(0, head) / (double)Rate; } }
        public bool Pending { get; private set; }

        public MmdPhysicsSession(MmdAnimator actor, TimelineClip[] source, double time, float weight,
            MmdTrackLookup lookup, Dictionary<int, Pose> parents)
        {
            var model = actor.Model;
            rigidBodies = model.rigidBodies;
            constraints = model.joints;
            definitions = model.morphs;
            budget = actor.physicsCacheMiB;
            ahead = actor.physicsLookAhead;
            ik = actor.applyIK;
            grants = actor.applyGrants;
            morphs = actor.applyMorphs;
            trackWeight = weight;
            external = new Dictionary<int, Pose>(parents);
            pose = new MmdPose(model);
            rig = new MmdSkeleton(model);
            clips = new Clip[source.Length];
            weights = new float[clips.Length];
            var map = new Dictionary<VmdAsset, MmdBinding>();
            for (int i = 0; i < source.Length; i++) clips[i] = new Clip(source[i], lookup, map);

            // Gaps start a fresh simulation even if the user never evaluated the gap.
            double low = time, high = time;
            bool changed;
            do
            {
                changed = false;
                foreach (var c in source)
                {
                    if (c.asset is not MmdClip a || !a.motion || c.start > high || c.end < low) continue;
                    if (c.start < low) { low = c.start; changed = true; }
                    if (c.end > high) { high = c.end; changed = true; }
                }
            } while (changed);
            origin = low;
            end = high;
            last = checked((int)Math.Ceiling((end - origin) * Rate));
            int capacity = (int)((long)Mathf.Clamp(budget, 1, 256) * 1024 * 1024 / (28L * rigidBodies.Length));
            ring = new Pose[Math.Min(last + 1, Math.Max(3, capacity))][];
            bullet = new MmdBullet(model);
        }

        public bool Current(MmdAnimator actor, TimelineClip[] source, double time, float weight)
        {
            if (time < origin || time > end || clips.Length != source.Length || weight != trackWeight ||
                budget != actor.physicsCacheMiB || ahead != actor.physicsLookAhead ||
                ik != actor.applyIK || grants != actor.applyGrants || morphs != actor.applyMorphs ||
                rigidBodies != actor.Model.rigidBodies || constraints != actor.Model.joints ||
                definitions != actor.Model.morphs || !rig.Current(actor.Model)) return false;
            for (int i = 0; i < clips.Length; i++)
                if (!clips[i].Current(source[i])) return false;
            return true;
        }

        // The cache contains output poses, never partial snapshots of a Bullet
        // world. Rebuilding from the origin preserves contact and impulse history.
        public void Evaluate(double time, Pose[] animated, Pose[] solved, byte[] modes)
        {
            double frame = Math.Clamp((time - origin) * Rate, 0, last);
            int a = (int)Math.Floor(frame), b = (int)Math.Ceiling(frame);
            lock (gate)
            {
                if (cancelled || failure != null) { Pending = false; return; }
                wanted = a;
                requested = b;
                int extra = Math.Min(Mathf.Clamp(ahead, 0, 10) * Rate, ring.Length / 2);
                limit = Math.Min(last, b + extra);
                Pending = a < first || b > head;
                if (!Pending) bullet.Apply(ring[a % ring.Length], ring[b % ring.Length], (float)(frame - a), solved, modes);
                if (!running && (Pending || head < limit))
                {
                    running = true;
                    Task.Run(Compute);
                }
            }
        }

        // A single producer, independent of render rate. The worker owns all
        // native state. No lock is held while sampling or stepping.
        void Compute()
        {
            try
            {
                while (true)
                {
                    int next;
                    lock (gate)
                    {
                        if (cancelled) break;
                        if (wanted < first) { first = 0; head = -1; }
                        if (head >= limit)
                        {
                            running = false;
                            Monitor.PulseAll(gate);
                            return;
                        }
                        next = head + 1;
                    }
                    double t = Math.Min(origin + next / (double)Rate, Math.Max(origin, end - 1e-9));
                    pose.Clear();
                    float total = 0;
                    for (int i = 0; i < clips.Length; i++) total += weights[i] = clips[i].Weight(t);
                    float scale = trackWeight / Mathf.Max(1, total);
                    for (int i = 0; i < clips.Length; i++)
                        if (weights[i] > 0) clips[i].Sample(t, pose, weights[i] * scale);
                    pose.Finish(morphs);
                    rig.Prepare(pose, ik, grants, external);
                    bullet.Targets(rig, next == 0);
                    if (next == 0)
                        for (int i = 1; i < Rate; i++)
                        {
                            lock (gate) if (cancelled) break;
                            bullet.Step(null);
                        }
                    bullet.Step(pose.morph);
                    lock (gate)
                    {
                        if (cancelled) break;
                        // A backward seek can arrive mid-step. Never evict the
                        // requested pair without first scheduling a deterministic rewind.
                        int slot = next % ring.Length;
                        if (ring[slot] == null)
                        {
                            ring[slot] = new Pose[rigidBodies.Length];
                            allocated++;
                        }
                        Array.Copy(bullet.Result, ring[slot], rigidBodies.Length);
                        head = next;
                        first = Math.Max(0, head - ring.Length + 1);
                        if (head >= requested) Monitor.PulseAll(gate);
                    }
                }
            }
            catch (Exception e)
            {
                lock (gate) failure = e.ToString();
            }
            lock (gate)
            {
                running = false;
                Monitor.PulseAll(gate);
            }
        }

        public bool Ready(bool wait)
        {
            lock (gate)
            {
                while (wait && running && !cancelled && (wanted < first || requested > head))
                    Monitor.Wait(gate);
                return failure != null || (wanted >= first && requested <= head);
            }
        }

        public void Reset()
        {
            lock (gate)
            {
                cancelled = true;
                while (running) Monitor.Wait(gate);
            }
            bullet.Dispose();
        }
    }
}
