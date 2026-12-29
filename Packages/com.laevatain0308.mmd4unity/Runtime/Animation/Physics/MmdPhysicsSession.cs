using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Timeline;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    // A session owns one uninterrupted interval of one mixer.
    // Playhead reads (wanted/requested) are decoupled from the forward-only
    // Bullet simulation head (simHead). L1 holds an LRU memory working set of
    // compact frames; L2 persists chunked history on disk. Cold seeks far ahead
    // of the cache can display a one-shot 0.5 s lookback temporary preview while
    // the exact deterministic simulation catches up in the background.
    sealed class MmdPhysicsSession : IMmdPhysicsStage
    {
        internal sealed class Clip
        {
            public readonly MmdClip asset;
            readonly MmdCharacterBinding binding;
            public readonly double start, end, speed, trim, fadeIn, fadeOut;
            readonly AnimationCurve enter, exit;

            public Clip(TimelineClip c, MmdTrackLookup lookup, Dictionary<VmdAsset, MmdCharacterBinding> map)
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
                if (!asset || !asset.motion || !asset.motion.HasCharacterMotion) return;
                if (!map.TryGetValue(asset.motion, out binding))
                    map.Add(asset.motion, binding = new MmdCharacterBinding(asset.motion, lookup));
            }

            public bool HasMotion => binding != null;

            public bool Current(TimelineClip c) =>
                asset == c.asset && start == c.start && end == c.end && speed == c.timeScale && trim == c.clipIn &&
                fadeIn == c.mixInDuration && fadeOut == c.mixOutDuration &&
                (enter == null || enter.Equals(c.mixInCurve)) && (exit == null || exit.Equals(c.mixOutCurve)) &&
                (binding == null ? !asset || !asset.motion || !asset.motion.HasCharacterMotion : asset && binding.Current && asset.motion == binding.motion);

            public bool IdenticalTo(Clip other) =>
                asset == other.asset && start == other.start && end == other.end && speed == other.speed &&
                trim == other.trim && fadeIn == other.fadeIn && fadeOut == other.fadeOut &&
                (enter == null ? other.enter == null : other.enter != null && enter.Equals(other.enter)) &&
                (exit == null ? other.exit == null : other.exit != null && exit.Equals(other.exit)) &&
                (binding == null ? other.binding == null : other.binding != null && binding.motion == other.binding.motion && binding.Current);

            public bool SameStartAndBody(Clip other) =>
                asset == other.asset && start == other.start && speed == other.speed &&
                trim == other.trim && fadeIn == other.fadeIn &&
                (enter == null ? other.enter == null : other.enter != null && enter.Equals(other.enter)) &&
                (binding != null && other.binding != null && binding.motion == other.binding.motion && binding.Current);

            public float Weight(double time)
            {
                if (binding == null || time < start || time >= end) return 0;
                float a = enter == null ? 1 : Mathf.Clamp01(enter.Evaluate((float)(time - start) / (float)fadeIn));
                float b = exit == null ? 1 : Mathf.Clamp01(exit.Evaluate((float)(time - end + fadeOut) / (float)fadeOut));
                return a * b;
            }

            public void Sample(double time, MmdCharacterPose pose, float weight) =>
                binding.Sample(pose, ((time - start) * speed + trim) * 30, weight);
        }

        sealed class Block
        {
            public readonly byte[] data;
            public int index, count;
            public long lastUse;
            public Block(byte[] data) { this.data = data; }
        }

        enum WorkKind { None, LoadBlock, Preview, StepHigh, StepBake, StepLow }

        const int Rate = 60;
        const int BlockFrames = 15;          // 0.25 s; 8 L1 blocks = 1 L2 disk chunk (120 frames)
        const int PreviewLeadThreshold = 60; // Only preview when > 1.0 s ahead of cached history
        const int PreviewLookbackSteps = 30; // 0.50 s lookback (best accuracy/latency tradeoff)
        const double PreviewSettleDelay = 0.08;

        readonly PmxAsset model;
        readonly Clip[] clips;
        readonly float[] weights;
        readonly MmdCharacterPose pose;
        readonly MmdSkeleton rig;
        readonly MmdBullet bullet;
        readonly Dictionary<int, Pose> external;
        readonly bool ik, grants, morphs, diskEnabled, backgroundPrecompute, seekPreviewEnabled;
        readonly int budget, ahead, last, frameBytes, blockBytes, maxBlocks;
        readonly float trackWeight;
        readonly double origin, end;
        readonly PmxAsset.Rigid[] rigidBodies;
        readonly PmxAsset.Joint[] constraints;
        readonly PmxAsset.Morph[] definitions;

        readonly Dictionary<int, Block> l1 = new();
        readonly MmdPhysicsCache disk;
        readonly byte[] frameScratch, previewData;
        byte[] staging, loadScratch, ckptScratch;
        Timer flushTimer;
        const double FlushDelay = .3;
        double flushAfter;
        volatile bool probeRequested;
        readonly long[] chunkDiskSizes, ckptDiskSizes;
        readonly object gate = new();

        // Worker-owned temporary preview resources (allocated lazily on first cold seek).
        MmdBullet previewBullet;
        MmdCharacterPose previewPose;
        MmdSkeleton previewRig;
        byte[] previewScratch;

        int stagingChunk = -1, stagingCount, fullDiskChunks;
        int simHead = -1, diskThrough = -1;
        int resumeChunk = -1;
#if UNITY_EDITOR
        internal int LastRestoredFrame { get; private set; } = -1;
        internal int SimulatedFrames { get; private set; }
#endif
        int wanted, requested, highLimit = -1;
        int previewTargetFrame = -1, completeWaiters;
        double requestTime, requestClock = double.NegativeInfinity;
        long lruClock, diskBytes;
        volatile bool cancelled;
        readonly Task predecessor = Task.CompletedTask;
        TaskCompletionSource<bool> stopped, wakeFollower;
        bool ownsBake, followedBake;
        bool hasRequest, running, precomputing, bakeRequested, previewDirty, usingPreview;
        string failure;

        MmdPhysicsCache prefixSource;
        int prefixFrames;
        bool diskInitialized;
        string diskError;
        int loadedChunk = -1, loadedCount;

        static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        bool DiskAvailable => disk != null && diskError == null;
        int CachedThroughLocked => DiskAvailable ? Math.Max(simHead, diskThrough) : simHead;
        public string DiskError { get { lock (gate) return diskError; } }
        public float DiskProgress { get { lock (gate) return (diskThrough + 1) / (float)(last + 1); } }

        public string Failure { get { lock (gate) return failure; } }
        public long Bytes { get { lock (gate) return l1.Count * (long)blockBytes; } }
        public long ChunkBufferBytes => (staging?.LongLength ?? 0) + (loadScratch?.LongLength ?? 0);
        public bool DiskBusy
        {
            get { lock (gate) return DiskAvailable && !cancelled && failure == null && (running || simHead > diskThrough); }
        }
        public long DiskBytes { get { lock (gate) return diskBytes; } }
        public double Origin => origin;
        public double End => end;
        public int FrameBytes => frameBytes;
        public double Through { get { lock (gate) return origin + Math.Max(0, CachedThroughLocked) / (double)Rate; } }
        public float CacheProgress { get { lock (gate) return last <= 0 ? 1f : Mathf.Clamp01((CachedThroughLocked + 1) / (float)(last + 1)); } }
        public bool Pending { get; private set; }
        public bool Precomputing { get { lock (gate) return precomputing; } }
        public bool Baking { get { lock (gate) return bakeRequested && running && CachedThroughLocked < last; } }
        public bool UsingPreview { get { lock (gate) return usingPreview && Pending; } }
        public bool HasPreviewUpdate { get { lock (gate) return previewDirty; } }

        public bool ConsumePreviewUpdate()
        {
            lock (gate)
            {
                if (!previewDirty) return false;
                previewDirty = false;
                return true;
            }
        }

        internal sealed class PrefixRecord
        {
            public readonly Clip[] clips;
            public readonly double origin, end;
            public readonly float trackWeight;
            public readonly bool ik, grants, morphs;
            public readonly Dictionary<int, Pose> external;
            public readonly PmxAsset.Rigid[] rigidBodies;
            public readonly PmxAsset.Joint[] constraints;
            public readonly PmxAsset.Morph[] definitions;
            public readonly PmxAsset.Bone[] bones;
            public readonly int frameBytes;
            public readonly MmdPhysicsCache disk;

            public PrefixRecord(MmdPhysicsSession s)
            {
                clips = s.clips;
                origin = s.origin;
                end = s.end;
                trackWeight = s.trackWeight;
                ik = s.ik;
                grants = s.grants;
                morphs = s.morphs;
                external = s.external;
                rigidBodies = s.rigidBodies;
                constraints = s.constraints;
                definitions = s.definitions;
                bones = s.model.bones;
                frameBytes = s.frameBytes;
                disk = s.disk;
            }
        }

        internal PrefixRecord CapturePrefix() => frameBytes > 0 && disk != null ? new PrefixRecord(this) : null;

        public MmdPhysicsSession(MmdCharacterAnimator actor, TimelineClip[] source, double time, float weight,
            MmdTrackLookup lookup, Dictionary<int, Pose> parents, MmdPhysicsSession previous = null,
            PrefixRecord previousPrefix = null)
        {
            model = actor.Model;
            rigidBodies = model.rigidBodies;
            constraints = model.joints;
            definitions = model.morphs;
            budget = actor.physicsCacheMiB;
            ahead = actor.physicsLookAhead;
            diskEnabled = actor.physicsDiskCache;
            backgroundPrecompute = actor.physicsBackgroundPrecompute;
            seekPreviewEnabled = actor.physicsSeekPreview;
            ik = actor.applyIK;
            grants = actor.applyGrants;
            morphs = actor.applyMorphs;
            trackWeight = weight;
            external = new Dictionary<int, Pose>(parents);
            pose = new MmdCharacterPose(model);
            rig = new MmdSkeleton(model);
            clips = new Clip[source.Length];
            weights = new float[clips.Length];
            var map = new Dictionary<VmdAsset, MmdCharacterBinding>();
            for (int i = 0; i < source.Length; i++) clips[i] = new Clip(source[i], lookup, map);

            // Gaps start a fresh simulation even if the user never evaluated the gap.
            double low = time, high = time;
            bool changed;
            do
            {
                changed = false;
                foreach (var c in source)
                {
                    if (c.asset is not MmdClip a || !a.motion || !a.motion.HasCharacterMotion || c.start > high || c.end < low) continue;
                    if (c.start < low) { low = c.start; changed = true; }
                    if (c.end > high) { high = c.end; changed = true; }
                }
            } while (changed);
            origin = low;
            end = high;
            last = checked((int)Math.Ceiling((end - origin) * Rate));

            bullet = new MmdBullet(model);
            frameBytes = bullet.FrameBytes;
            blockBytes = BlockFrames * frameBytes;
            maxBlocks = blockBytes > 0
                ? Math.Max(2, (int)((long)Mathf.Clamp(budget, 1, 256) * 1024 * 1024 / blockBytes))
                : 0;

            if (frameBytes > 0)
            {
                frameScratch = new byte[frameBytes];
                previewData = new byte[frameBytes];
                if (diskEnabled)
                {
                    string hash = MmdPhysicsCache.ComputeHash(model, source, origin, end, trackWeight,
                        ik, grants, morphs, external, Rate, frameBytes);
                    disk = new MmdPhysicsCache(hash, frameBytes, last, actor.PhysicsCacheRoot);
                    int chunks = last / MmdPhysicsCache.ChunkFrames + 1;
                    chunkDiskSizes = new long[chunks];
                    ckptDiskSizes = new long[chunks];
                }

                // Partial cache invalidation: when a previous session or metadata record
                // is supplied (including across Timeline RebuildGraph), preserve all
                // cached frames strictly before the earliest changed animation input.
                var prefix = previous != null ? new PrefixRecord(previous) : previousPrefix;
                if (prefix != null)
                    SeedFromPrevious(prefix, previous);
                if (disk != null)
                    predecessor = MmdPhysicsScheduler.Barrier(disk.DirectoryPath, prefixSource?.DirectoryPath);
            }
        }

        // Reuse one verified chunk for adjacent L1 blocks. Writes borrow the same scratch space.
        int LoadChunk(int index)
        {
            if (index != loadedChunk)
            {
                loadedCount = disk.ReadChunk(index, ref loadScratch);
                loadedChunk = loadedCount > 0 ? index : -1;
            }
            return loadedCount;
        }

        bool Persist(int index, int count, out long bytes)
        {
            loadedChunk = -1;
            if (disk.WriteChunk(index, staging, count, ref loadScratch, out bytes)) return true;
            DisableDisk();
            return false;
        }

        void DisableDisk()
        {
            lock (gate)
            {
                diskError = disk.WriteError ?? "Unable to write physics cache.";
                bakeRequested = precomputing = false;
            }
        }

        // Random reads publish only verified L1 blocks. They cannot advance the
        // contiguous disk frontier or imply that Bullet can resume from that pose.
        void ProbePlayhead()
        {
            int a, b;
            lock (gate)
            {
                a = wanted;
                b = requested;
                probeRequested = false;
                if (cancelled || (HasFrameLocked(a) && HasFrameLocked(b))) return;
                // Once initialized, normal LoadBlock handles the contiguous prefix and
                // the in-flight staging chunk. Probe beyond it only for sparse hits.
                if (diskInitialized && (b <= CachedThroughLocked ||
                    (b / MmdPhysicsCache.ChunkFrames == stagingChunk && stagingCount > 0))) return;
            }
            for (int c = a / MmdPhysicsCache.ChunkFrames; c <= b / MmdPhysicsCache.ChunkFrames; c++)
            {
                int count = LoadChunk(c);
                if (count == 0) continue;
                int first = c * MmdPhysicsCache.ChunkFrames;
                lock (gate)
                {
                    if (cancelled || a != wanted || b != requested) return;
                    PrefillLocked(a, first, count, loadScratch);
                    PrefillLocked(b, first, count, loadScratch);
                    if (HasFrameLocked(a) && HasFrameLocked(b)) Monitor.PulseAll(gate);
                }
            }
        }

        // One producer owns both buffers. Never hold the publication lock during file I/O.
        void InitializeDisk()
        {
            // Followers resume verification at their first incomplete chunk.
            loadedChunk = -1;
            for (int c = fullDiskChunks; c < chunkDiskSizes.Length && !cancelled; c++)
            {
                // Re-check between chunks so dragging can preempt a long validation scan.
                if (probeRequested) ProbePlayhead();
                if (cancelled) break;
                int count = LoadChunk(c);
                var data = loadScratch;
                long bytes = MmdPhysicsCache.HeaderBytes + count * (long)frameBytes;
                int first = c * MmdPhysicsCache.ChunkFrames;
                if (prefixSource != null && first + count < prefixFrames && count < MmdPhysicsCache.ChunkFrames)
                {
                    int copy = Math.Min(prefixFrames - first, prefixSource.ReadChunk(c, ref staging));
                    if (copy > count && !cancelled)
                    {
                        if (!Persist(c, copy, out bytes)) break;
                        data = staging;
                        count = copy;
                        if (copy == MmdPhysicsCache.ChunkFrames)
                        {
                            int ckptLen = prefixSource.ReadCheckpoint(c, out int ckptFrame, ref ckptScratch);
                            if (ckptLen > 0 && ckptFrame < prefixFrames &&
                                disk.WriteCheckpoint(c, ckptFrame, ckptScratch, ckptLen, out long ckptBytes))
                            {
                                lock (gate)
                                {
                                    diskBytes += ckptBytes - ckptDiskSizes[c];
                                    ckptDiskSizes[c] = ckptBytes;
                                }
                            }
                        }
                    }
                }
                if (count == 0) break;
                long existingCkpt = count == MmdPhysicsCache.ChunkFrames ? disk.CheckpointDiskSize(c) : 0;
                lock (gate)
                {
                    if (cancelled) break;
                    if (first + count - 1 < diskThrough) break;
                    diskThrough = first + count - 1;
                    diskBytes += bytes - chunkDiskSizes[c];
                    chunkDiskSizes[c] = bytes;
                    if (existingCkpt > 0 && ckptDiskSizes[c] == 0)
                    {
                        diskBytes += existingCkpt;
                        ckptDiskSizes[c] = existingCkpt;
                    }
                    if (count == MmdPhysicsCache.ChunkFrames) fullDiskChunks++;
                    // Publish the playhead as soon as its chunk arrives, even on a long bake.
                    if (hasRequest)
                    {
                        PrefillLocked(wanted, first, count, data);
                        PrefillLocked(requested, first, count, data);
                        if (HasFrameLocked(wanted) && HasFrameLocked(requested)) Monitor.PulseAll(gate);
                    }
                }
                if (count < MmdPhysicsCache.ChunkFrames) break;
            }
            // Only a disk scan can discover history ahead of our own world.
            // Consume the hint once, including after a follower takes ownership.
            resumeChunk = fullDiskChunks - 1;
            prefixSource = null;
            lock (gate) diskInitialized = true;
        }

        void PrefillLocked(int frame, int first, int count, byte[] data)
        {
            if (frame < first || frame >= first + count || HasFrameLocked(frame)) return;
            int bi = frame / BlockFrames;
            int offset = bi * BlockFrames - first;
            var block = AcquireBlockLocked(bi, wanted / BlockFrames, requested / BlockFrames);
            block.count = Math.Min(BlockFrames, count - offset);
            Buffer.BlockCopy(data, offset * frameBytes, block.data, 0, block.count * frameBytes);
        }

        // Compute the earliest Timeline time where inputs differ between previous and this session.
        int ComputePreservedFrames(PrefixRecord prev)
        {
            if (prev.frameBytes != frameBytes || prev.origin != origin || prev.trackWeight != trackWeight ||
                prev.ik != ik || prev.grants != grants || prev.morphs != morphs ||
                prev.rigidBodies != rigidBodies || prev.constraints != constraints ||
                prev.definitions != definitions || prev.bones != model.bones ||
                !SameExternalParents(prev.external, external))
                return 0;

            double invalidFrom = Math.Min(prev.end, end);
            var oldActive = new List<Clip>();
            foreach (var c in prev.clips)
                if (c.HasMotion && c.start <= prev.end && c.end >= prev.origin) oldActive.Add(c);
            var newActive = new List<Clip>();
            foreach (var c in clips)
                if (c.HasMotion && c.start <= end && c.end >= origin) newActive.Add(c);

            // Remove identical clips first.
            for (int i = oldActive.Count - 1; i >= 0; i--)
            {
                for (int j = newActive.Count - 1; j >= 0; j--)
                {
                    if (oldActive[i].IdenticalTo(newActive[j]))
                    {
                        oldActive.RemoveAt(i);
                        newActive.RemoveAt(j);
                        break;
                    }
                }
            }

            // Match clips whose start/body/mixIn are identical and only end/mixOut changed.
            for (int i = oldActive.Count - 1; i >= 0; i--)
            {
                for (int j = newActive.Count - 1; j >= 0; j--)
                {
                    if (oldActive[i].SameStartAndBody(newActive[j]))
                    {
                        double oldSafeEnd = oldActive[i].end - oldActive[i].fadeOut;
                        double newSafeEnd = newActive[j].end - newActive[j].fadeOut;
                        invalidFrom = Math.Min(invalidFrom, Math.Min(oldSafeEnd, newSafeEnd));
                        oldActive.RemoveAt(i);
                        newActive.RemoveAt(j);
                        break;
                    }
                }
            }

            // Any remaining unmatched clip (added, removed, moved, trimmed at start, or speed-changed)
            // invalidates from its start time onward.
            foreach (var c in oldActive) invalidFrom = Math.Min(invalidFrom, c.start);
            foreach (var c in newActive) invalidFrom = Math.Min(invalidFrom, c.start);

            if (invalidFrom <= origin) return 0;
            return Math.Clamp((int)Math.Floor((invalidFrom - origin) * Rate), 0, last + 1);
        }

        static bool SameExternalParents(Dictionary<int, Pose> a, Dictionary<int, Pose> b)
        {
            if (a.Count != b.Count) return false;
            foreach (var kv in a)
                if (!b.TryGetValue(kv.Key, out var p) || !p.position.Equals(kv.Value.position) ||
                    !p.rotation.Equals(kv.Value.rotation)) return false;
            return true;
        }

        void SeedFromPrevious(PrefixRecord prev, MmdPhysicsSession prevSession)
        {
            int keepFrames = ComputePreservedFrames(prev);
            if (keepFrames <= 0) return;

            if (disk != null && prev.disk != null && disk.DirectoryPath != prev.disk.DirectoryPath)
            {
                prefixSource = prev.disk;
                prefixFrames = keepFrames;
            }

            // Transfer L1 memory blocks strictly within [0 .. keepFrames - 1] when session is in memory.
            if (prevSession == null) return;
            int maxAvailable = Math.Min(keepFrames - 1, Math.Max(prevSession.simHead, prevSession.diskThrough));
            if (maxAvailable < 0) return;
            foreach (var kv in prevSession.l1)
            {
                int bi = kv.Key;
                int firstFrame = bi * BlockFrames;
                if (firstFrame > maxAvailable) continue;
                int copyCount = Math.Min(kv.Value.count, maxAvailable - firstFrame + 1);
                if (copyCount <= 0) continue;
                if (l1.Count >= maxBlocks) break;
                var block = new Block(new byte[blockBytes]) { index = bi, count = copyCount, lastUse = ++lruClock };
                Buffer.BlockCopy(kv.Value.data, 0, block.data, 0, copyCount * frameBytes);
                l1.Add(bi, block);
            }
        }

        public bool Current(MmdCharacterAnimator actor, TimelineClip[] source, double time, float weight)
        {
            if (time < origin || time > end || clips.Length != source.Length || weight != trackWeight ||
                budget != actor.physicsCacheMiB || ahead != actor.physicsLookAhead ||
                diskEnabled != actor.physicsDiskCache || backgroundPrecompute != actor.physicsBackgroundPrecompute ||
                seekPreviewEnabled != actor.physicsSeekPreview ||
                ik != actor.applyIK || grants != actor.applyGrants || morphs != actor.applyMorphs ||
                rigidBodies != actor.Model.rigidBodies || constraints != actor.Model.joints ||
                definitions != actor.Model.morphs || !rig.Current(actor.Model)) return false;
            for (int i = 0; i < clips.Length; i++)
                if (!clips[i].Current(source[i])) return false;
            return true;
        }

        public void StartBake()
        {
            if (frameBytes == 0) return;
            lock (gate)
            {
                if (!DiskAvailable || cancelled || failure != null || diskThrough >= last) return;
                bakeRequested = true;
                if (!running)
                {
                    running = true;
                    Task.Run(StartProducer);
                }
            }
        }

        public void CancelBake()
        {
            lock (gate)
            {
                bakeRequested = false;
                wakeFollower?.TrySetResult(true);
            }
        }

        bool HasFrameLocked(int frame)
        {
            if (frameBytes == 0) return true;
            int bi = frame / BlockFrames;
            int off = frame % BlockFrames;
            return l1.TryGetValue(bi, out var b) && off < b.count;
        }

        Block AcquireBlockLocked(int bi, int pinA, int pinB)
        {
            if (l1.TryGetValue(bi, out var existing))
            {
                existing.lastUse = ++lruClock;
                return existing;
            }
            if (l1.Count < maxBlocks)
            {
                var created = new Block(new byte[blockBytes]) { index = bi, count = 0, lastUse = ++lruClock };
                l1.Add(bi, created);
                return created;
            }
            Block victim = null;
            foreach (var candidate in l1.Values)
            {
                if (candidate.index == pinA || candidate.index == pinB) continue;
                if (victim == null || candidate.lastUse < victim.lastUse) victim = candidate;
            }
            if (victim == null)
            {
                foreach (var candidate in l1.Values)
                    if (victim == null || candidate.lastUse < victim.lastUse) victim = candidate;
            }
            l1.Remove(victim.index);
            victim.index = bi;
            victim.count = 0;
            victim.lastUse = ++lruClock;
            l1.Add(bi, victim);
            return victim;
        }

        bool HasWorkLocked()
        {
            if (cancelled || failure != null || frameBytes == 0) return false;
            if (DiskAvailable && !diskInitialized) return true;
            int cachedThrough = CachedThroughLocked;
            if (hasRequest)
            {
                if (!HasFrameLocked(wanted) || !HasFrameLocked(requested)) return true;
                if (highLimit > requested)
                {
                    if (highLimit > cachedThrough) return true;
                    if (DiskAvailable)
                    {
                        int endBlock = Math.Min(highLimit, cachedThrough) / BlockFrames;
                        for (int bi = requested / BlockFrames; bi <= endBlock; bi++)
                        {
                            int checkFrame = Math.Min(Math.Min(highLimit, cachedThrough), (bi + 1) * BlockFrames - 1);
                            if (!HasFrameLocked(checkFrame)) return true;
                        }
                    }
                }
            }
            return DiskAvailable && (bakeRequested || backgroundPrecompute) && cachedThrough < last;
        }

        // Non-blocking playhead evaluation: hits L1 directly, applies a ready
        // temporary preview on cold miss while scheduling async L2 load or
        // forward Bullet simulation. Never blocks on disk or Bullet.
        public void Evaluate(double time, Pose[] animated, Pose[] solved, byte[] modes)
        {
            if (frameBytes == 0) { Pending = false; return; }
            double frame = Math.Clamp((time - origin) * Rate, 0, last);
            int a = (int)Math.Floor(frame), b = (int)Math.Ceiling(frame);
            lock (gate)
            {
                if (cancelled || failure != null) { Pending = false; usingPreview = false; return; }
                bool targetChanged = !hasRequest || b != requested;
                bool pairChanged = targetChanged || a != wanted;
                hasRequest = true;
                wanted = a;
                requested = b;
                requestTime = Math.Clamp(time, origin, end);
                if (targetChanged)
                {
                    requestClock = Now();
                    previewTargetFrame = -1;
                    previewDirty = false;
                }
                int maxAheadFrames = Math.Max(0, (maxBlocks - 2) * BlockFrames);
                int extra = Math.Min(Mathf.Clamp(ahead, 0, 10) * Rate, maxAheadFrames);
                highLimit = Math.Min(last, b + extra);

                int ba = a / BlockFrames, bb = b / BlockFrames;
                int oa = a % BlockFrames, ob = b % BlockFrames;
                bool hitA = l1.TryGetValue(ba, out var blockA) && oa < blockA.count;
                bool hitB = l1.TryGetValue(bb, out var blockB) && ob < blockB.count;
                Pending = !(hitA && hitB);
                if (Pending && DiskAvailable && (pairChanged || !running)) probeRequested = true;
                if (!Pending)
                {
                    usingPreview = false;
                    previewTargetFrame = -1;
                    previewDirty = false;
                    blockA.lastUse = ++lruClock;
                    blockB.lastUse = ++lruClock;
                    bullet.ApplyCompact(
                        blockA.data.AsSpan(oa * frameBytes, frameBytes),
                        blockB.data.AsSpan(ob * frameBytes, frameBytes),
                        (float)(frame - a), solved, modes);
                }
                else if (seekPreviewEnabled && previewTargetFrame == b)
                {
                    usingPreview = true;
                    var span = previewData.AsSpan(0, frameBytes);
                    bullet.ApplyCompact(span, span, 0f, solved, modes);
                }
                else
                {
                    usingPreview = false;
                }
                if (Pending || (pairChanged && highLimit > requested)) wakeFollower?.TrySetResult(true);
                if (!running && HasWorkLocked())
                {
                    running = true;
                    Task.Run(StartProducer);
                }
            }
        }

        // Timer callbacks use the same single-producer protocol as Evaluate and Bake.
        // A callback racing a new sample leaves rearming to the active producer.
        void OnFlushTimer(object state)
        {
            lock (gate)
            {
                if (cancelled || running || !DiskAvailable || failure != null) return;
                running = true;
            }
            _ = StartProducer();
        }

        void FlushStaging()
        {
            if (!DiskAvailable || staging == null || stagingChunk < 0 || stagingCount <= 0) return;
            int tailThrough = stagingChunk * MmdPhysicsCache.ChunkFrames + stagingCount - 1;
            int currentDiskThrough;
            lock (gate) currentDiskThrough = diskThrough;
            if (tailThrough <= currentDiskThrough) return;
            if (!Persist(stagingChunk, stagingCount, out long written)) return;
            lock (gate)
            {
                diskThrough = Math.Max(diskThrough, tailThrough);
                diskBytes += written - chunkDiskSizes[stagingChunk];
                chunkDiskSizes[stagingChunk] = written;
                if (stagingCount == MmdPhysicsCache.ChunkFrames)
                    fullDiskChunks = Math.Max(fullDiskChunks, stagingChunk + 1);
            }
        }

        void SampleAt(double time, MmdCharacterPose targetPose)
        {
            double t = Math.Min(time, Math.Max(origin, end - 1e-9));
            targetPose.Clear();
            float total = 0;
            for (int i = 0; i < clips.Length; i++) total += weights[i] = clips[i].Weight(t);
            float scale = trackWeight / Mathf.Max(1, total);
            for (int i = 0; i < clips.Length; i++)
                if (weights[i] > 0) clips[i].Sample(t, targetPose, weights[i] * scale);
            targetPose.Finish(morphs);
        }

        void ComputeTemporaryPreview(int targetReq, double targetTime)
        {
            previewBullet ??= new MmdBullet(model) { Priority = MmdPhysicsPriority.Playhead };
            previewPose ??= new MmdCharacterPose(model);
            previewRig ??= new MmdSkeleton(model);
            previewScratch ??= new byte[frameBytes];

            double startT = Math.Max(origin, targetTime - PreviewLookbackSteps / (double)Rate);
            int animSteps = Math.Clamp((int)Math.Round((targetTime - startT) * Rate), 0, PreviewLookbackSteps);
            int settleSteps = PreviewLookbackSteps - animSteps;

            SampleAt(startT, previewPose);
            previewRig.Prepare(previewPose, ik, grants, external);
            previewBullet.Targets(previewRig, true);

            for (int s = 0; s < settleSteps; s++)
            {
                lock (gate) if (cancelled || completeWaiters > 0 || requested != targetReq) return;
                previewBullet.Step(null);
            }
            for (int s = 1; s <= animSteps; s++)
            {
                lock (gate) if (cancelled || completeWaiters > 0 || requested != targetReq) return;
                double t = s == animSteps ? targetTime : startT + s / (double)Rate;
                SampleAt(t, previewPose);
                previewRig.Prepare(previewPose, ik, grants, external);
                previewBullet.Targets(previewRig, false);
                previewBullet.Step(previewPose.morph);
            }

            previewBullet.Pack(previewScratch);
            lock (gate)
            {
                if (cancelled || requested != targetReq || HasFrameLocked(targetReq)) return;
                Buffer.BlockCopy(previewScratch, 0, previewData, 0, frameBytes);
                previewTargetFrame = targetReq;
                previewDirty = true;
            }
        }

        // Single background producer owning Bullet and disk I/O.
        // Priority 1a: playhead L2->L1 load.
        // Priority 1.5: one-shot 0.5 s lookback preview when settled cold seek is > 1 s away.
        // Priority 1b: playhead forward simulation.
        // Priority 2: lookahead L2->L1 preload or simulation.
        // Priority 2.5: full-speed Bake Physics.
        // Priority 3: low-priority background precomputation into disk staging.
        async Task StartProducer()
        {
            try
            {
                await predecessor.ConfigureAwait(false);
                await Compute().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                lock (gate)
                {
                    failure = ex.ToString();
                    FinishLocked();
                }
            }
        }

        void FinishLocked()
        {
            if (ownsBake)
            {
                MmdPhysicsScheduler.Notify(disk.DirectoryPath, this, true);
                ownsBake = false;
            }
            running = precomputing = false;
            stopped?.TrySetResult(true);
            Monitor.PulseAll(gate);
        }

        async Task Compute()
        {
            int lowBatch = 0;
            try
            {
                if (DiskAvailable && !diskInitialized) InitializeDisk();
                while (true)
                {
                    if (DiskAvailable && probeRequested) ProbePlayhead();
                    WorkKind kind = WorkKind.None;
                    int targetBlock = -1;
                    int nextFrame = -1;
                    int availableCount = 0;
                    int previewReq = -1;
                    double previewT = 0;

                    lock (gate)
                    {
                        if (cancelled) break;
                        if (DiskAvailable && probeRequested) continue;
                        int cachedThrough = CachedThroughLocked;
                        if (cachedThrough >= last) bakeRequested = false;

                        // Priority 1: Satisfy active playhead pair (wanted, requested).
                        if (hasRequest)
                        {
                            if (!HasFrameLocked(wanted))
                            {
                                if (DiskAvailable && wanted <= cachedThrough)
                                {
                                    kind = WorkKind.LoadBlock;
                                    targetBlock = wanted / BlockFrames;
                                    int first = targetBlock * BlockFrames;
                                    availableCount = Math.Min(Math.Min(BlockFrames, last - first + 1), cachedThrough - first + 1);
                                }
                                else if (seekPreviewEnabled && completeWaiters == 0 &&
                                    requested > cachedThrough + PreviewLeadThreshold &&
                                    previewTargetFrame != requested &&
                                    (Now() - requestClock) >= PreviewSettleDelay)
                                {
                                    kind = WorkKind.Preview;
                                    previewReq = requested;
                                    previewT = requestTime;
                                }
                                else
                                {
                                    if (!DiskAvailable && wanted <= simHead)
                                    {
                                        // Memory-only eviction rewind.
                                        simHead = -1;
                                        l1.Clear();
                                    }
                                    if (simHead < requested)
                                    {
                                        kind = WorkKind.StepHigh;
                                        nextFrame = simHead + 1;
                                    }
                                }
                            }
                            else if (!HasFrameLocked(requested))
                            {
                                if (DiskAvailable && requested <= cachedThrough)
                                {
                                    kind = WorkKind.LoadBlock;
                                    targetBlock = requested / BlockFrames;
                                    int first = targetBlock * BlockFrames;
                                    availableCount = Math.Min(Math.Min(BlockFrames, last - first + 1), cachedThrough - first + 1);
                                }
                                else if (seekPreviewEnabled && completeWaiters == 0 &&
                                    requested > cachedThrough + PreviewLeadThreshold &&
                                    previewTargetFrame != requested &&
                                    (Now() - requestClock) >= PreviewSettleDelay)
                                {
                                    kind = WorkKind.Preview;
                                    previewReq = requested;
                                    previewT = requestTime;
                                }
                                else
                                {
                                    if (!DiskAvailable && requested <= simHead)
                                    {
                                        simHead = -1;
                                        l1.Clear();
                                    }
                                    if (simHead < requested)
                                    {
                                        kind = WorkKind.StepHigh;
                                        nextFrame = simHead + 1;
                                    }
                                }
                            }
                        }

                        // Priority 2: High-priority lookahead ahead of playhead.
                        if (kind == WorkKind.None && hasRequest && highLimit > requested)
                        {
                            if (DiskAvailable)
                            {
                                int limitCached = Math.Min(highLimit, cachedThrough);
                                int endBlock = limitCached / BlockFrames;
                                for (int bi = requested / BlockFrames; bi <= endBlock; bi++)
                                {
                                    int first = bi * BlockFrames;
                                    int checkFrame = Math.Min(limitCached, first + BlockFrames - 1);
                                    if (!HasFrameLocked(checkFrame))
                                    {
                                        kind = WorkKind.LoadBlock;
                                        targetBlock = bi;
                                        availableCount = Math.Min(Math.Min(BlockFrames, last - first + 1), cachedThrough - first + 1);
                                        break;
                                    }
                                }
                            }
                            if (kind == WorkKind.None && highLimit > cachedThrough && simHead < highLimit)
                            {
                                kind = WorkKind.StepHigh;
                                nextFrame = simHead + 1;
                            }
                        }

                        // Priority 2.5: Explicit full-speed Bake Physics into disk cache.
                        if (kind == WorkKind.None && DiskAvailable && bakeRequested && cachedThrough < last)
                        {
                            kind = WorkKind.StepBake;
                            nextFrame = simHead + 1;
                        }

                        // Priority 3: Low-priority background precomputation into disk cache.
                        if (kind == WorkKind.None && DiskAvailable && backgroundPrecompute && cachedThrough < last)
                        {
                            kind = WorkKind.StepLow;
                            nextFrame = simHead + 1;
                        }

                        precomputing = kind == WorkKind.StepLow;
                        bullet.Priority = kind == WorkKind.StepHigh && nextFrame <= requested
                            ? MmdPhysicsPriority.Playhead : kind == WorkKind.StepBake
                                ? MmdPhysicsPriority.Bake : MmdPhysicsPriority.Precompute;
                    }

                    if (!ownsBake && (kind == WorkKind.StepBake || kind == WorkKind.StepLow))
                    {
                        Task shared;
                        Task interrupted = null;
                        lock (gate)
                        {
                            if (cancelled) break;
                            if (probeRequested || (!bakeRequested && !backgroundPrecompute)) continue;
                            shared = MmdPhysicsScheduler.Claim(disk.DirectoryPath, this);
                            ownsBake = shared == null;
                            if (!ownsBake)
                            {
                                followedBake = true;
                                wakeFollower = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                                interrupted = wakeFollower.Task;
                            }
                        }
                        if (!ownsBake)
                        {
                            await Task.WhenAny(shared, interrupted).ConfigureAwait(false);
                            lock (gate) wakeFollower = null;
                            if (shared.IsCompleted && !cancelled) InitializeDisk();
                            continue;
                        }
                        if (followedBake)
                        {
                            // A final commit can race the transition from follower to owner.
                            followedBake = false;
                            InitializeDisk();
                            continue;
                        }
                    }

                    if (kind == WorkKind.None)
                    {
                        if (Now() >= flushAfter) FlushStaging();
                        lock (gate)
                        {
                            if (!cancelled && HasWorkLocked()) continue;
                            if (!cancelled && DiskAvailable && stagingCount > 0 &&
                                stagingChunk * MmdPhysicsCache.ChunkFrames + stagingCount - 1 > diskThrough)
                            {
                                flushTimer ??= new Timer(OnFlushTimer, null, Timeout.Infinite, Timeout.Infinite);
                                flushTimer.Change(Math.Max(1, (int)Math.Ceiling((flushAfter - Now()) * 1000)), Timeout.Infinite);
                            }
                            if (CachedThroughLocked >= last) bakeRequested = false;
                            FinishLocked();
                            return;
                        }
                    }

                    if (kind == WorkKind.Preview)
                    {
                        lowBatch = 0;
                        ComputeTemporaryPreview(previewReq, previewT);
                        continue;
                    }

                    if (kind == WorkKind.LoadBlock)
                    {
                        lowBatch = 0;
                        int firstFrame = targetBlock * BlockFrames;
                        int chunkIdx = firstFrame / MmdPhysicsCache.ChunkFrames;
                        int chunkOffset = firstFrame % MmdPhysicsCache.ChunkFrames;
                        int required = chunkOffset + availableCount;
                        byte[] source = chunkIdx == stagingChunk && required <= stagingCount ? staging :
                            LoadChunk(chunkIdx) >= required ? loadScratch : null;

                        lock (gate)
                        {
                            if (cancelled) break;
                            if (source != null)
                            {
                                int pinA = hasRequest ? wanted / BlockFrames : -1;
                                int pinB = hasRequest ? requested / BlockFrames : -1;
                                var block = AcquireBlockLocked(targetBlock, pinA, pinB);
                                Buffer.BlockCopy(source, chunkOffset * frameBytes, block.data, 0, availableCount * frameBytes);
                                block.count = availableCount;
                                if (hasRequest && HasFrameLocked(wanted) && HasFrameLocked(requested))
                                    Monitor.PulseAll(gate);
                            }
                            else
                            {
                                // Self-heal if external tool removed or corrupted a disk chunk.
                                diskThrough = -1;
                                fullDiskChunks = 0;
                                resumeChunk = -1;
                                diskBytes = 0;
                                Array.Clear(chunkDiskSizes, 0, chunkDiskSizes.Length);
                                Array.Clear(ckptDiskSizes, 0, ckptDiskSizes.Length);
                                simHead = -1;
                                stagingChunk = -1;
                                stagingCount = 0;
                                l1.Clear();
                            }
                        }
                        continue;
                    }

                    if (resumeChunk >= 0 && DiskAvailable)
                    {
                        int latest = resumeChunk;
                        resumeChunk = -1;
                        for (int c = latest; c >= nextFrame / MmdPhysicsCache.ChunkFrames && !cancelled; c--)
                        {
                            int len = disk.ReadCheckpoint(c, out int frame, ref ckptScratch);
                            if (len > 0 && bullet.LoadCheckpoint(ckptScratch, len))
                            {
                                // Every skipped frame is already on disk. Do not flush
                                // or serve the follower's previous partial staging block.
                                stagingChunk = -1;
                                stagingCount = 0;
                                lock (gate) simHead = frame;
#if UNITY_EDITOR
                                LastRestoredFrame = frame;
#endif
                                nextFrame = frame + 1;
                                break;
                            }
                            lock (gate)
                            {
                                diskBytes -= ckptDiskSizes[c];
                                ckptDiskSizes[c] = 0;
                            }
                        }
                        if (cancelled) break;
                        if (nextFrame > last) continue;
                    }

                    // StepHigh, StepBake, or StepLow: advance Bullet strictly forward by 1 frame.
                    SampleAt(origin + nextFrame / (double)Rate, pose);
                    rig.Prepare(pose, ik, grants, external);
                    bullet.Targets(rig, nextFrame == 0);
                    if (nextFrame == 0)
                        for (int i = 1; i < Rate; i++)
                        {
                            lock (gate) if (cancelled) break;
                            bullet.Step(null);
                        }
                    if (cancelled) break;
                    bullet.Step(pose.morph);
#if UNITY_EDITOR
                    SimulatedFrames++;
#endif
                    bullet.Pack(frameScratch);

                    int stepChunk = nextFrame / MmdPhysicsCache.ChunkFrames;
                    int slotInChunk = nextFrame % MmdPhysicsCache.ChunkFrames;
                    bool flushedChunk = false;
                    int flushedThrough = -1;
                    long flushedBytes = 0;
                    long savedCkptBytes = 0;
                    bool savedCkpt = false;
                    if (DiskAvailable && stepChunk >= fullDiskChunks)
                    {
                        if (stagingChunk != stepChunk)
                        {
                            stagingChunk = stepChunk;
                            stagingCount = 0;
                        }
                        if (slotInChunk == stagingCount)
                        {
                            staging ??= disk.RentChunk();
                            flushAfter = Now() + FlushDelay;
                            Buffer.BlockCopy(frameScratch, 0, staging, slotInChunk * frameBytes, frameBytes);
                            stagingCount = slotInChunk + 1;
                            bool chunkComplete = stagingCount == MmdPhysicsCache.ChunkFrames;
                            if (chunkComplete || nextFrame == last)
                            {
                                if (Persist(stepChunk, stagingCount, out flushedBytes))
                                {
                                    flushedChunk = true;
                                    flushedThrough = stepChunk * MmdPhysicsCache.ChunkFrames + stagingCount - 1;
                                    if (chunkComplete)
                                    {
                                        fullDiskChunks = Math.Max(fullDiskChunks, stepChunk + 1);
                                        int ckptLen = bullet.CaptureCheckpoint(ref ckptScratch);
                                        if (ckptLen > 0 && disk.WriteCheckpoint(stepChunk, nextFrame, ckptScratch, ckptLen, out savedCkptBytes))
                                            savedCkpt = true;
                                    }
                                }
                            }
                        }
                    }
                    else if (DiskAvailable &&
                        slotInChunk == MmdPhysicsCache.ChunkFrames - 1 && ckptDiskSizes[stepChunk] == 0)
                    {
                        // Self-heal a missing or corrupted checkpoint while re-simulating past a full chunk.
                        int ckptLen = bullet.CaptureCheckpoint(ref ckptScratch);
                        if (ckptLen > 0 && disk.WriteCheckpoint(stepChunk, nextFrame, ckptScratch, ckptLen, out savedCkptBytes))
                            savedCkpt = true;
                    }

                    lock (gate)
                    {
                        if (cancelled) break;
                        simHead = nextFrame;
                        if (flushedChunk)
                        {
                            diskThrough = Math.Max(diskThrough, flushedThrough);
                            diskBytes += flushedBytes - chunkDiskSizes[stepChunk];
                            chunkDiskSizes[stepChunk] = flushedBytes;
                            if (ownsBake) MmdPhysicsScheduler.Notify(disk.DirectoryPath, this, false);
                        }
                        if (savedCkpt)
                        {
                            diskBytes += savedCkptBytes - ckptDiskSizes[stepChunk];
                            ckptDiskSizes[stepChunk] = savedCkptBytes;
                        }
                        if (CachedThroughLocked >= last) bakeRequested = false;

                        // Populate L1 for high-priority frames (and active window frames),
                        // keeping bake/low-priority background precomputation out of L1 so it
                        // never evicts the playhead working set.
                        bool putInL1 = kind == WorkKind.StepHigh ||
                            (hasRequest && nextFrame >= wanted && nextFrame <= highLimit);
                        if (putInL1)
                        {
                            int bi = nextFrame / BlockFrames;
                            int slotInBlock = nextFrame % BlockFrames;
                            int pinA = hasRequest ? wanted / BlockFrames : -1;
                            int pinB = hasRequest ? requested / BlockFrames : -1;
                            if (l1.TryGetValue(bi, out var existing) && existing.count == slotInBlock)
                            {
                                Buffer.BlockCopy(frameScratch, 0, existing.data, slotInBlock * frameBytes, frameBytes);
                                existing.count = slotInBlock + 1;
                                existing.lastUse = ++lruClock;
                            }
                            else if (slotInBlock == 0)
                            {
                                var block = AcquireBlockLocked(bi, pinA, pinB);
                                Buffer.BlockCopy(frameScratch, 0, block.data, 0, frameBytes);
                                block.count = 1;
                            }
                            else if (DiskAvailable && stepChunk == stagingChunk)
                            {
                                int blockStartInChunk = (bi * BlockFrames) % MmdPhysicsCache.ChunkFrames;
                                if (blockStartInChunk + slotInBlock < stagingCount)
                                {
                                    var block = AcquireBlockLocked(bi, pinA, pinB);
                                    Buffer.BlockCopy(staging, blockStartInChunk * frameBytes, block.data, 0,
                                        (slotInBlock + 1) * frameBytes);
                                    block.count = slotInBlock + 1;
                                }
                            }
                        }

                        if (hasRequest && HasFrameLocked(wanted) && HasFrameLocked(requested))
                            Monitor.PulseAll(gate);
                    }

                    if (kind == WorkKind.StepLow)
                    {
                        if (++lowBatch >= 4)
                        {
                            lowBatch = 0;
                            Thread.Sleep(1);
                        }
                    }
                    else lowBatch = 0;
                }
            }
            catch (Exception e)
            {
                lock (gate) failure = e.ToString();
            }
            lock (gate)
            {
                bakeRequested = false;
                FinishLocked();
            }
        }

        public bool Ready(bool wait)
        {
            lock (gate)
            {
                if (wait) completeWaiters++;
                try
                {
                    while (wait && running && !cancelled && failure == null &&
                        (!HasFrameLocked(wanted) || !HasFrameLocked(requested)))
                        Monitor.Wait(gate);
                    return failure != null || (HasFrameLocked(wanted) && HasFrameLocked(requested));
                }
                finally
                {
                    if (wait) completeWaiters--;
                }
            }
        }

        public void Reset() => Retire(true);

        Task Retire(bool persist)
        {
            Task finished;
            lock (gate)
            {
                cancelled = true;
                wakeFollower?.TrySetResult(true);
                flushTimer?.Dispose();
                flushTimer = null;
                bakeRequested = false;
                if (running) stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                finished = stopped?.Task ?? Task.CompletedTask;
            }
            var retirement = Task.Run(async () =>
            {
                await finished.ConfigureAwait(false);
                try
                {
                    await predecessor.ConfigureAwait(false);
                    if (persist && failure == null) FlushStaging();
                }
                finally
                {
                    MmdPhysicsCache.ReturnChunk(ref staging);
                    MmdPhysicsCache.ReturnChunk(ref loadScratch);
                    ckptScratch = null;
                    previewBullet?.Dispose();
                    bullet.Dispose();
                }
            });
            MmdPhysicsScheduler.Track(retirement, disk?.DirectoryPath);
            return retirement;
        }

        public void DeleteDiskCache()
        {
            Retire(false).GetAwaiter().GetResult();
            disk?.Delete();
        }
    }
}
