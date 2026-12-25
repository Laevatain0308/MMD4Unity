using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class MmdAnimator : MonoBehaviour
    {
        [SerializeField, HideInInspector] PmxAsset model;
        [SerializeField, HideInInspector] Transform[] bones;
        public PmxAsset Model => model;
        public IReadOnlyList<Transform> Bones => bones;
        public bool applyIK = true, applyGrants = true, applyMorphs = true;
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
            externalParents[key] = delta;
        }
        public void ClearExternalParentDelta(int key) => externalParents.Remove(key);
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
            externalParents.Clear();
            model = definition;
            bones = instances;
        }

        void OnDisable() => Restore();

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
            skeleton.Solve(pose, bones, applyIK, applyGrants, externalParents);
            PoseApplied?.Invoke(pose);
        }
    }
}
