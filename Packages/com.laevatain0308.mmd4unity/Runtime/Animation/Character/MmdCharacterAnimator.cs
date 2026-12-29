using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using MMD.Runtime.Assets;
using Debug = UnityEngine.Debug;

namespace MMD.Runtime.Animation
{
    public enum MmdPhysicsMode
    {
        Realtime,
        Cached
    }

    // Poses are in PMX model space. Input is read-only for the duration of
    // Evaluate. Write results by PMX bone index. The caller owns the backend.
    public interface IMmdPhysicsStage
    {
        void Evaluate(double timelineSeconds, Pose[] animated, Pose[] solved, byte[] modes);
        void Reset();
    }

    [ExecuteAlways, DisallowMultipleComponent, Icon("UnityEngine/Animator Icon")]
    [UnityEngine.Scripting.APIUpdating.MovedFrom(true, "MMD.Runtime.Animation", null, "MmdAnimator")]
    public sealed class MmdCharacterAnimator : MonoBehaviour
    {
        // Manual evaluation has no reliable frame delta. Allow one VMD frame in either direction.
        const double ManualStep = 1.0 / 30 + 1e-5;
        const double WarmupSeconds = 0.25;
        const int WarmupSteps = 15;
        const double ScrubWindow = 0.1;
        const double ScrubSettleDelay = 0.08;

        [SerializeField, HideInInspector] PmxAsset model;
        [SerializeField, HideInInspector] Transform[] bones;
        public PmxAsset Model => model;
        public IReadOnlyList<Transform> Bones => bones;
        internal Transform[] BoneArray => bones;
        public bool applyIK = true, applyGrants = true, applyMorphs = true;
        public bool applyPhysics = true;
        public bool physicsSleep = true;
        public MmdPhysicsMode physicsMode = MmdPhysicsMode.Realtime;
        [Range(1, 256)] public int physicsCacheMiB = 16;
        [Range(0, 10)] public int physicsLookAhead = 2;
        public bool physicsDiskCache = true;
        public bool physicsBackgroundPrecompute = true;
        public bool physicsSeekPreview = true;
        MmdPhysicsSession session;
        MmdPhysicsSession.PrefixRecord lastPrefix;
        [NonSerialized] double sampleTime;
        [NonSerialized] float sampleWeight;
        [NonSerialized] bool hasTimelineSample;
        public bool PhysicsSleeping => live?.Sleeping == true;
        public bool PhysicsPending => session?.Pending == true || warmup != null || warmupPending;
        public bool PhysicsPrecomputing => session?.Precomputing == true;
        public bool PhysicsBaking => session?.Baking == true;
        public bool PhysicsPreviewing => session?.UsingPreview == true;
        public float PhysicsCacheProgress => session?.CacheProgress ?? 0f;
        public long PhysicsCacheBytes => session?.Bytes ?? 0;
        internal string PhysicsCacheRoot { get; set; }
        public string PhysicsDiskCacheError => session?.DiskError;
        public float PhysicsDiskCacheProgress => session?.DiskProgress ?? 0f;
        public bool PhysicsDiskCacheBusy => session?.DiskBusy == true;
        public long PhysicsChunkBufferBytes => session?.ChunkBufferBytes ?? 0;
        public long PhysicsDiskCacheBytes => session?.DiskBytes ?? 0;
        public int PhysicsFrameBytes => session?.FrameBytes ?? 0;
        public double PhysicsIntervalStart => session?.Origin ?? 0;
        public double PhysicsIntervalEnd => session?.End ?? 0;
        public double PhysicsThrough => session?.Through ?? 0;
        [field: NonSerialized] public string PhysicsError { get; private set; }
        [field: NonSerialized] public int PhysicsGeneration { get; private set; }

        readonly Dictionary<VmdAsset, MmdCharacterBinding> bindings = new();
        readonly List<string> diagnostics = new();
        readonly List<VmdAsset> expired = new();
        readonly HashSet<VmdAsset> connected = new();
        public IReadOnlyList<string> Diagnostics => diagnostics;
        public int BindingCount => bindings.Count;
        // Supplied in model space, relative to the external parent's bind pose.
        readonly Dictionary<int, Pose> externalParents = new();
        public void SetExternalParentDelta(int key, Pose delta)
        {
            delta.rotation = delta.rotation.normalized;
            if (externalParents.TryGetValue(key, out var old) && old.position.Equals(delta.position) &&
                old.rotation.Equals(delta.rotation)) return;
            externalParents[key] = delta;
            InvalidatePhysics();
        }
        public void ClearExternalParentDelta(int key)
        {
            if (externalParents.Remove(key)) InvalidatePhysics();
        }
        IMmdPhysicsStage physicsStage;
        public IMmdPhysicsStage PhysicsStage
        {
            get => physicsStage;
            set
            {
                if (physicsStage == value) return;
                physicsStage?.Reset();
                physicsStage = value;
                InvalidatePhysics();
            }
        }
        MmdCharacterMixer owner;
        MmdTrackLookup lookup;
        MmdCharacterPose pose, heldSample;
        bool sampledIK, sampledGrants, sampledMorphs;
        MmdSkeleton skeleton;
        internal event Action<MmdCharacterPose> PoseApplied;
        internal event Action PoseRestored;
        internal void Sync(Action<MmdCharacterPose> receiver)
        {
            if (owner != null)
                receiver(pose);
        }
        Vector3[] savedPositions;
        Quaternion[] savedRotations;

        public void Initialize(PmxAsset definition, Transform[] instances)
        {
            Restore();
            PhysicsStage = null;
            externalParents.Clear();
            model = definition;
            bones = instances;
        }

        MmdLivePhysics live;
        Pose lastRoot;
        double lastSeekClock = double.NegativeInfinity;
        double scrubIdleSeconds;
        bool warmupPending;
        MmdLivePhysics.WarmupJob warmup;
#if UNITY_EDITOR
        double lastTick;
#endif
        internal MmdSkeleton PreviewRig { get; private set; }

        static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        void OnEnable()
        {
            lastRoot = new Pose(transform.position, transform.rotation);
#if UNITY_EDITOR
            lastTick = UnityEditor.EditorApplication.timeSinceStartup;
            UnityEditor.EditorApplication.update += EditorTick;
#endif
        }

        void OnDisable()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= EditorTick;
#endif
            Restore();
            lastPrefix = null;
        }

        void StopLive()
        {
            warmup?.Cancel();
            warmup = null;
            live?.Reset();
            live = null;
            PreviewRig = null;
            warmupPending = false;
            scrubIdleSeconds = 0;
        }

        void StopSession(bool keepPrefix = false)
        {
            if (session != null)
            {
                session.Reset();
                if (keepPrefix) lastPrefix = session.CapturePrefix();
                session = null;
            }
        }

        public void InvalidatePhysics()
        {
#if UNITY_EDITOR
            lastTick = UnityEditor.EditorApplication.timeSinceStartup;
#endif
            StopLive();
            StopSession();
            hasTimelineSample = false;
            lastSeekClock = double.NegativeInfinity;
            PhysicsError = null;
        }

        // Clear both memory cache and this interval's persisted disk cache.
        public void ClearPhysicsCache()
        {
            var current = session;
            session = null;
            lastPrefix = null;
            current?.DeleteDiskCache();
            InvalidatePhysics();
        }

        // Explicit barrier for offline consumers and tools deleting isolated cache roots.
        public static System.Threading.Tasks.Task PendingPhysicsCleanup() => MmdPhysicsScheduler.Barrier();

        public static void ClearAllPhysicsDiskCache()
        {
            PendingPhysicsCleanup().GetAwaiter().GetResult();
            MmdPhysicsCache.DeleteAll();
        }
        public static System.Threading.Tasks.Task<long> MeasurePhysicsDiskCacheAsync()
        {
            string root = MmdPhysicsCache.RootDirectory;
            return System.Threading.Tasks.Task.Run(() => MmdPhysicsCache.TotalDiskBytes(root));
        }
        public static long TotalPhysicsDiskCacheBytes() => MmdPhysicsCache.TotalDiskBytes();

        // A paused graph may not evaluate again after Inspector invalidation.
        bool EnsureCachedSample()
        {
            if (session != null || owner == null || physicsStage != null || !applyPhysics ||
                physicsMode != MmdPhysicsMode.Cached || !model || PhysicsError != null ||
                model.rigidBodies == null || model.rigidBodies.Length == 0) return false;
            StopLive();
            if (skeleton == null || !skeleton.Current(model)) return false;
            var stage = Stage(owner, sampleTime, sampleWeight);
            if (stage == null) return false;
            skeleton.Solve(pose, bones, applyIK, applyGrants, externalParents, stage, sampleTime);
            if (session?.Failure != null) FailPhysics(session.Failure);
            PoseApplied?.Invoke(pose);
            return true;
        }

        public void BakePhysics()
        {
            if (owner == null || physicsMode != MmdPhysicsMode.Cached || !applyPhysics || physicsStage != null) return;
            if (session != null && !session.Current(this, owner.Clips, sampleTime, sampleWeight))
                StopSession(keepPrefix: true);
            EnsureCachedSample();
            session?.StartBake();
        }

        public void CancelBakePhysics() => session?.CancelBake();

        void FailPhysics(string reason)
        {
            InvalidatePhysics();
            PhysicsError = string.IsNullOrEmpty(reason) ? "Unknown physics simulation error." : reason;
            Debug.LogError("MMD physics disabled for this session. " + PhysicsError, this);
        }

        IMmdPhysicsStage Stage(MmdCharacterMixer mixer, double time, float weight)
        {
            if (physicsStage != null) return physicsStage;
            if (!applyPhysics || physicsMode != MmdPhysicsMode.Cached ||
                model.rigidBodies == null || model.rigidBodies.Length == 0)
            {
                if (session != null || !string.IsNullOrEmpty(PhysicsError)) InvalidatePhysics();
                return null;
            }
            MmdPhysicsSession previous = null;
            if (session != null && !session.Current(this, mixer.Clips, time, weight))
            {
                previous = session;
                session = null;
                previous.Reset();
            }
            if (session == null && string.IsNullOrEmpty(PhysicsError))
            {
                try
                {
                    session = new MmdPhysicsSession(this, mixer.Clips, time, weight, lookup, externalParents,
                        previous, lastPrefix);
                    lastPrefix = null;
                    PhysicsGeneration++;
                }
                catch (Exception e) { FailPhysics(e.Message); }
            }
            return session;
        }

        // Interactive preview never blocks on a cold seek. Explicit offline
        // consumers can wait for the current sample without advancing the graph.
        public bool CompletePhysics()
        {
            if (live != null && owner != null && physicsMode == MmdPhysicsMode.Realtime && applyPhysics)
            {
                try
                {
                    if (warmupPending) StartWarmup(new Pose(transform.position, transform.rotation));
                    return PublishWarmup(true, true);
                }
                catch (Exception e) { FailPhysics(e.Message); return false; }
            }
            EnsureCachedSample();
            return PublishPhysics(true);
        }

        bool PublishPhysics(bool wait)
        {
            if (session == null) return string.IsNullOrEmpty(PhysicsError);
            bool previewUpdate = !wait && session.ConsumePreviewUpdate();
            if (!session.Pending && !previewUpdate && session.Failure == null) return true;
            if (!applyPhysics || owner == null || physicsMode != MmdPhysicsMode.Cached ||
                !session.Current(this, owner.Clips, sampleTime, sampleWeight))
            {
                InvalidatePhysics();
                return false;
            }
            bool exactReady = session.Ready(wait);
            if (!exactReady && !previewUpdate) return false;
            if (session.Failure != null) { FailPhysics(session.Failure); return false; }
            skeleton.Solve(pose, bones, applyIK, applyGrants, externalParents, session, sampleTime);
            PoseApplied?.Invoke(pose);
            return wait ? !session.Pending : true;
        }

        static bool ClipInterval(TimelineClip[] clips, double time, out double start, out double end)
        {
            start = end = time;
            if (clips == null || clips.Length == 0) return false;
            bool found = false, changed;
            do
            {
                changed = false;
                foreach (var c in clips)
                {
                    if (c.asset is not MmdClip a || !a.motion || !a.motion.HasCharacterMotion ||
                        c.start > end || c.end < start) continue;
                    found = true;
                    if (c.start < start) { start = c.start; changed = true; }
                    if (c.end > end) { end = c.end; changed = true; }
                }
            } while (changed);
            return found;
        }

        void StartWarmup(Pose root)
        {
            warmupPending = false;
            scrubIdleSeconds = 0;
            double start = sampleTime;
            if (ClipInterval(owner.Clips, sampleTime, out double intervalStart, out _))
                start = Math.Max(intervalStart, sampleTime - WarmupSeconds);
            var clips = new MmdPhysicsSession.Clip[owner.Clips.Length];
            for (int i = 0; i < clips.Length; i++)
                clips[i] = new MmdPhysicsSession.Clip(owner.Clips[i], lookup, bindings);
            warmup = new MmdLivePhysics.WarmupJob(model, root, clips, start, sampleTime, WarmupSteps,
                sampleWeight, pose, applyIK, applyGrants, applyMorphs, externalParents);
        }

        bool PublishWarmup(bool wait, bool writeTransforms)
        {
            if (warmup == null) return true;
            if (!warmup.Publish(live, wait)) return false;
            warmup = null;
            live.ApplyWarmup(writeTransforms, applyIK, applyGrants, externalParents);
            if (!writeTransforms) PreviewRig = live.Rig;
            PoseApplied?.Invoke(pose);
            return true;
        }

        void LateUpdate()
        {
            if (Application.IsPlaying(gameObject)) TickPhysics(Time.unscaledDeltaTime, true);
        }

#if UNITY_EDITOR
        void EditorTick()
        {
            double now = UnityEditor.EditorApplication.timeSinceStartup;
            double elapsed = now - lastTick;
            lastTick = now;
            if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode || !this ||
                !isActiveAndEnabled || !gameObject.scene.isLoaded ||
                UnityEditor.SceneManagement.PrefabStageUtility.GetPrefabStage(gameObject) != null) return;
            if (TickPhysics(elapsed, false)) UnityEditor.SceneView.RepaintAll();
        }
#endif

        bool TickPhysics(double elapsed, bool writeTransforms)
        {
            var root = new Pose(transform.position, transform.rotation);
            var prior = lastRoot;
            if (owner == null) lastRoot = root;
            if (!applyPhysics || physicsStage != null || !model || model.rigidBodies == null ||
                model.rigidBodies.Length == 0 || bones == null || bones.Length != model.bones.Length)
            {
                if (live == null && session == null) return false;
                InvalidatePhysics();
                if (owner != null && model && skeleton.Current(model))
                    skeleton.Solve(pose, bones, applyIK, applyGrants, externalParents, null, sampleTime);
                return true;
            }
            if (PhysicsError != null) return false;

            // Cached mode under Timeline follows Timeline time strictly:
            // pausing freezes physics rather than spawning a live world.
            if (owner != null && physicsMode == MmdPhysicsMode.Cached)
            {
                bool changed = EnsureCachedSample();
                if (session != null && (session.Pending || session.HasPreviewUpdate || session.Failure != null))
                    return PublishPhysics(false) || changed;
                return changed;
            }

            // Outside Timeline, or under Timeline in Realtime mode: wall-clock live physics.
            if (session != null) StopSession();
            float scale = Mathf.Abs(transform.lossyScale.y);
            if (live != null && !live.Current(model, scale))
            {
                StopLive();
                prior = lastRoot = root;
            }
            if (scale < 1e-6f) return false;
            try
            {
                if (live == null)
                {
                    foreach (var bone in bones) if (!bone) return false;
                    if (owner != null)
                    {
                        live = new MmdLivePhysics(model, bones, root, scale, pose, skeleton, writeTransforms);
                        live.Preview(pose, writeTransforms, applyIK, applyGrants, externalParents);
                        StartWarmup(root);
                        lastRoot = root;
                        if (!writeTransforms) PreviewRig = live.Rig;
                        return true;
                    }
                    live = new MmdLivePhysics(model, bones, prior, scale, null, null, writeTransforms);
                }
                if (warmupPending)
                {
                    scrubIdleSeconds += Math.Max(0, elapsed);
                    if (scrubIdleSeconds < ScrubSettleDelay) return false;
                    StartWarmup(root);
                }
                if (warmup != null && !PublishWarmup(false, writeTransforms)) return false;
                if (!live.Tick(elapsed, root, writeTransforms, applyIK, applyGrants, externalParents, physicsSleep))
                    return false;
                if (owner != null) lastRoot = root;
                // Editing a root must never serialize simulated locals into the scene.
                if (!writeTransforms) PreviewRig = live.Rig;
                return true;
            }
            catch (Exception e) { FailPhysics(e.Message); return true; }
        }

        internal void Release(MmdCharacterMixer mixer)
        {
            if (owner == mixer)
                Restore();
        }

        void Restore()
        {
            if (owner == null)
            {
                StopLive();
                return;
            }
            owner = null;
            lastRoot = new Pose(transform.position, transform.rotation);
            StopLive();
            StopSession(keepPrefix: true);
            hasTimelineSample = false;
            lastSeekClock = double.NegativeInfinity;
            PhysicsError = null;
            physicsStage?.Reset();
            for (int i = 0; i < savedPositions.Length && i < bones.Length; i++)
                if (bones[i])
                    bones[i].SetLocalPositionAndRotation(savedPositions[i], savedRotations[i]);
            PoseRestored?.Invoke();
            bindings.Clear();
            connected.Clear();
            diagnostics.Clear();
            lookup = null;
            pose = heldSample = null;
            skeleton = null;
        }

        void Capture(MmdCharacterMixer mixer)
        {
            StopLive();
            hasTimelineSample = false;
            lastSeekClock = double.NegativeInfinity;
            savedPositions = new Vector3[bones.Length];
            savedRotations = new Quaternion[bones.Length];
            for (int i = 0; i < bones.Length; i++)
                bones[i].GetLocalPositionAndRotation(out savedPositions[i], out savedRotations[i]);
            lookup = new MmdTrackLookup(model);
            pose = new MmdCharacterPose(model);
            skeleton = new MmdSkeleton(model);
            owner = mixer;
        }

        internal void Evaluate(MmdCharacterMixer mixer, Playable playable, FrameData info)
        {
            if (owner != null && owner != mixer)
                return;
            if (!isActiveAndEnabled || !model || !gameObject.scene.IsValid())
            {
                Restore();
                return;
            }
            if (owner != null && !skeleton.Current(model))
                Restore();
            // A clip field may change without a graph rebuild. Keep inactive clips
            // cached while they still belong to this graph, prune replaced assets.
            connected.Clear();
            float sum = 0;
            for (int i = 0; i < playable.GetInputCount(); i++)
            {
                var motion = MmdInput.Motion(playable, i);
                if (!motion || !motion.HasCharacterMotion)
                    continue;
                connected.Add(motion);
                sum += playable.GetInputWeight(i);
            }
            foreach (var pair in bindings)
                if (!pair.Value.Current || !connected.Contains(pair.Key))
                    expired.Add(pair.Key);
            connected.Clear();
            if (expired.Count > 0)
            {
                foreach (var key in expired)
                    bindings.Remove(key);
                expired.Clear();
                diagnostics.Clear();
                foreach (var binding in bindings.Values)
                    diagnostics.AddRange(binding.issues);
            }
            float weight = info.effectiveWeight;
            if (sum <= 0 || weight <= 0)
            {
                if (owner != null) Restore();
                return;
            }
            if (owner == null)
                Capture(mixer);
            double nextTime = mixer.Time(playable);
            bool compare = (live != null || session != null) && hasTimelineSample && nextTime == sampleTime;
            if (compare)
            {
                heldSample ??= new MmdCharacterPose(model);
                (pose, heldSample) = (heldSample, pose);
            }
            pose.Clear();
            for (int i = 0; i < playable.GetInputCount(); i++)
            {
                float w = weight * playable.GetInputWeight(i) / Mathf.Max(1, sum);
                if (w <= 0)
                    continue;
                var input = (ScriptPlayable<MmdInput>)playable.GetInput(i);
                var v = MmdInput.Motion(playable, i);
                if (!v || !v.HasCharacterMotion)
                    continue;
                if (!bindings.TryGetValue(v, out var binding))
                {
                    binding = new MmdCharacterBinding(v, lookup);
                    bindings.Add(v, binding);
                    diagnostics.AddRange(binding.issues);
                }
                binding.Sample(pose, input.GetTime() * 30.0, w);
            }
            pose.Finish(applyMorphs);

            double delta = nextTime - sampleTime;
            // Director.Evaluate can report Playback + seekOccurred even for a single manual
            // step. Only a ticking graph supplies a meaningful expected displacement.
            bool playback = info.evaluationType == FrameData.EvaluationType.Playback && info.deltaTime != 0;
            bool discontinuous = !hasTimelineSample || (playback && info.timeLooped) ||
                (delta != 0 && (playback
                    ? info.seekOccurred || Math.Abs(delta - info.deltaTime * info.effectiveSpeed) > 1e-4
                    : Math.Abs(delta) > ManualStep));
            bool changed = !hasTimelineSample || delta != 0 || weight != sampleWeight ||
                (compare && (!pose.SameInput(heldSample) || sampledIK != applyIK ||
                    sampledGrants != applyGrants || sampledMorphs != applyMorphs));
            sampledIK = applyIK;
            sampledGrants = applyGrants;
            sampledMorphs = applyMorphs;
            sampleTime = nextTime;
            sampleWeight = weight;
            hasTimelineSample = true;

            if (physicsStage != null || !applyPhysics || physicsMode == MmdPhysicsMode.Cached ||
                model.rigidBodies == null || model.rigidBodies.Length == 0)
            {
                if (live != null) StopLive();
                var previous = session;
                var stage = Stage(mixer, sampleTime, weight);
                // Reuse only an exact, still-published sample. A manual Transform
                // edit must be restored on the next cached evaluation.
                if (!changed && compare && session != null && previous == session &&
                    !session.Pending && !session.HasPreviewUpdate && session.Failure == null &&
                    skeleton.Matches(bones)) return;
                skeleton.Solve(pose, bones, applyIK, applyGrants, externalParents, stage, sampleTime);
                if (session?.Failure != null) FailPhysics(session.Failure);
                PoseApplied?.Invoke(pose);
                return;
            }

            if (session != null) StopSession();
            if (PhysicsError != null)
            {
                skeleton.Solve(pose, bones, applyIK, applyGrants, externalParents, null, sampleTime);
                PoseApplied?.Invoke(pose);
                return;
            }

            var root = new Pose(transform.position, transform.rotation);
            float scale = Mathf.Abs(transform.lossyScale.y);
            if (live != null && !live.Current(model, scale))
                StopLive();
            bool validBones = scale >= 1e-6f && bones != null && bones.Length == model.bones.Length;
            if (validBones && live == null)
            {
                foreach (var bone in bones)
                    if (!bone) { validBones = false; break; }
            }
            if (!validBones)
            {
                StopLive();
                skeleton.Solve(pose, bones, applyIK, applyGrants, externalParents, null, sampleTime);
                PoseApplied?.Invoke(pose);
                return;
            }

            try
            {
                bool created = live == null;
                if (created)
                    live = new MmdLivePhysics(model, bones, root, scale, pose, skeleton, Application.IsPlaying(gameObject));

                if (created || discontinuous || (warmupPending && changed) || (warmup != null && changed && delta == 0))
                {
                    double now = Now();
                    bool rapidScrub = !created && (!playback || discontinuous) &&
                        (now - lastSeekClock) < ScrubWindow;
                    lastSeekClock = now;
                    warmup?.Cancel();
                    warmup = null;
                    live.Preview(pose, true, applyIK, applyGrants, externalParents);
                    warmupPending = rapidScrub;
                    scrubIdleSeconds = 0;
                    if (!rapidScrub) StartWarmup(root);
                    lastRoot = root;
                }
                else if (changed)
                {
                    warmupPending = false;
                    scrubIdleSeconds = 0;
                    if (warmup != null)
                        live.Preview(pose, true, applyIK, applyGrants, externalParents);
                    else
                        live.UpdatePose(pose, true, applyIK, applyGrants, externalParents);
                }

                if (!Application.IsPlaying(gameObject))
                    PreviewRig = live.Rig;
            }
            catch (Exception e)
            {
                FailPhysics(e.Message);
                skeleton.Solve(pose, bones, applyIK, applyGrants, externalParents, null, sampleTime);
            }
            PoseApplied?.Invoke(pose);
        }
    }
}
