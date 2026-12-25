using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    // Poses are in PMX model space. Input is read-only for the duration of
    // Evaluate. Write results by PMX bone index. The caller owns the backend.
    public interface IMmdPhysicsStage
    {
        void Evaluate(double timelineSeconds, Pose[] animated, Pose[] solved, byte[] modes);
        void Reset();
    }

    [ExecuteAlways, DisallowMultipleComponent, Icon("UnityEngine/Animator Icon")]
    public sealed class MmdAnimator : MonoBehaviour
    {
        [SerializeField, HideInInspector] PmxAsset model;
        [SerializeField, HideInInspector] Transform[] bones;
        public PmxAsset Model => model;
        public IReadOnlyList<Transform> Bones => bones;
        public bool applyIK = true, applyGrants = true, applyMorphs = true;
        public bool applyPhysics = true;
        [Range(1, 256)] public int physicsCacheMiB = 16;
        [Range(0, 10)] public int physicsLookAhead = 2;
        MmdPhysicsSession session;
        [System.NonSerialized] double sampleTime;
        [System.NonSerialized] float sampleWeight;
        public bool PhysicsPending => session?.Pending == true;
        public long PhysicsCacheBytes => session?.Bytes ?? 0;
        public double PhysicsThrough => session?.Through ?? 0;
        [field: System.NonSerialized] public string PhysicsError { get; private set; }
        [field: System.NonSerialized] public int PhysicsGeneration { get; private set; }

        readonly Dictionary<VmdAsset, MmdBinding> bindings = new();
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
        MmdMixer owner;
        MmdTrackLookup lookup;
        MmdPose pose;
        MmdSkeleton skeleton;
        internal event System.Action<MmdPose> PoseApplied;
        internal event System.Action PoseRestored;
        internal void Sync(System.Action<MmdPose> receiver)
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

        void OnDisable() => Restore();

        public void InvalidatePhysics()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= EditorPhysics;
            watched = null;
#endif
            session?.Reset();
            session = null;
            PhysicsError = null;
        }

        void FailPhysics(string reason)
        {
            InvalidatePhysics();
            PhysicsError = string.IsNullOrEmpty(reason) ? "Unknown physics simulation error." : reason;
            Debug.LogError("MMD physics disabled for this session. " + PhysicsError, this);
        }

        IMmdPhysicsStage Stage(MmdMixer mixer, double time, float weight)
        {
            if (physicsStage != null) return physicsStage;
            if (!applyPhysics || model.rigidBodies == null || model.rigidBodies.Length == 0)
            {
                if (session != null || !string.IsNullOrEmpty(PhysicsError)) InvalidatePhysics();
                return null;
            }
            if (session != null && !session.Current(this, mixer.Clips, time, weight)) InvalidatePhysics();
            if (session == null && string.IsNullOrEmpty(PhysicsError))
            {
                try
                {
                    session = new MmdPhysicsSession(this, mixer.Clips, time, weight, lookup, externalParents);
                    PhysicsGeneration++;
                }
                catch (System.Exception e) { FailPhysics(e.Message); }
            }
            return session;
        }

        // Interactive preview never blocks on a cold seek. Explicit offline
        // consumers can wait for the current sample without advancing the graph.
        public bool CompletePhysics() => PublishPhysics(true);

        bool PublishPhysics(bool wait)
        {
            if (session == null) return string.IsNullOrEmpty(PhysicsError);
            if (!session.Pending && session.Failure == null) return true;
            if (!applyPhysics || owner == null || !session.Current(this, owner.Clips, sampleTime, sampleWeight))
            {
                InvalidatePhysics();
                return false;
            }
            if (!session.Ready(wait)) return false;
            if (session.Failure != null) { FailPhysics(session.Failure); return false; }
            skeleton.Solve(pose, bones, applyIK, applyGrants, externalParents, session, sampleTime);
            PoseApplied?.Invoke(pose);
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= EditorPhysics;
#endif
            return !session.Pending;
        }

        void LateUpdate()
        {
            if (Application.isPlaying && session != null && (session.Pending || session.Failure != null))
                PublishPhysics(false);
        }

#if UNITY_EDITOR
        MmdPhysicsSession watched;
        void EditorPhysics()
        {
            if (PublishPhysics(false)) UnityEditor.SceneView.RepaintAll();
        }
#endif

        internal void Release(MmdMixer mixer)
        {
            if (owner == mixer)
                Restore();
        }

        void Restore()
        {
            if (owner == null)
                return;
            owner = null;
            InvalidatePhysics();
            physicsStage?.Reset();
            for (int i = 0; i < savedPositions.Length && i < bones.Length; i++)
                if (bones[i])
                    bones[i].SetLocalPositionAndRotation(savedPositions[i], savedRotations[i]);
            PoseRestored?.Invoke();
            bindings.Clear();
            connected.Clear();
            diagnostics.Clear();
            lookup = null;
            pose = null;
            skeleton = null;
        }

        void Capture(MmdMixer mixer)
        {
            savedPositions = new Vector3[bones.Length];
            savedRotations = new Quaternion[bones.Length];
            for (int i = 0; i < bones.Length; i++)
                bones[i].GetLocalPositionAndRotation(out savedPositions[i], out savedRotations[i]);
            lookup = new MmdTrackLookup(model);
            pose = new MmdPose(model);
            skeleton = new MmdSkeleton(model);
            owner = mixer;
        }

        static VmdAsset Motion(Playable playable, int index)
        {
            var input = (ScriptPlayable<MmdInput>)playable.GetInput(index);
            var clip = input.GetBehaviour().clip;
            return clip ? clip.motion : null;
        }

        internal void Evaluate(MmdMixer mixer, Playable playable, float weight)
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
                var motion = Motion(playable, i);
                if (!motion || motion.boneTracks == null)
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
            if (sum <= 0 || weight <= 0)
            {
                Restore();
                return;
            }
            if (owner == null)
                Capture(mixer);
            pose.Clear();
            for (int i = 0; i < playable.GetInputCount(); i++)
            {
                float w = weight * playable.GetInputWeight(i) / Mathf.Max(1, sum);
                if (w <= 0)
                    continue;
                var input = (ScriptPlayable<MmdInput>)playable.GetInput(i);
                var v = Motion(playable, i);
                if (!v || v.boneTracks == null)
                    continue;
                if (!bindings.TryGetValue(v, out var binding))
                {
                    binding = new MmdBinding(v, lookup);
                    bindings.Add(v, binding);
                    diagnostics.AddRange(binding.issues);
                }
                binding.Sample(pose, input.GetTime() * 30.0, w);
            }
            pose.Finish(applyMorphs);
            sampleTime = mixer.Time(playable);
            sampleWeight = weight;
            bool wasPending = PhysicsPending;
            var stage = Stage(mixer, sampleTime, weight);
            skeleton.Solve(pose, bones, applyIK, applyGrants, externalParents, stage, sampleTime);
            if (session?.Failure != null) FailPhysics(session.Failure);
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                if (PhysicsPending && (!wasPending || watched != session))
                {
                    UnityEditor.EditorApplication.update -= EditorPhysics;
                    UnityEditor.EditorApplication.update += EditorPhysics;
                    watched = session;
                }
                else if (wasPending && !PhysicsPending) UnityEditor.EditorApplication.update -= EditorPhysics;
            }
#endif
            PoseApplied?.Invoke(pose);
        }
    }
}
