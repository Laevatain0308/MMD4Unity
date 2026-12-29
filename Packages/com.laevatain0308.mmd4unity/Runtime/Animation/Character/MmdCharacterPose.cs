using System;
using System.Collections.Generic;
using UnityEngine;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    sealed class MmdCharacterBinding
    {
        delegate int Find(string name, out IReadOnlyList<int> ambiguous);
        readonly int[] bones, morphs, ik;
        readonly VmdAsset.Track[] tracks, morphTracks, ikTracks;
        readonly MmdSampler.Keys keys;
        public readonly VmdAsset motion;
        public readonly List<string> issues = new();
        public bool Current => motion && tracks == motion.boneTracks &&
            morphTracks == motion.morphTracks && ikTracks == motion.ikTracks && keys.Current(motion);
        public MmdCharacterBinding(VmdAsset v, MmdTrackLookup lookup)
        {
            motion = v;
            tracks = v.boneTracks;
            morphTracks = v.morphTracks;
            ikTracks = v.ikTracks;
            keys = new MmdSampler.Keys(v);
            bones = Map(tracks, lookup.Bone, "Bone");
            morphs = Map(v.morphTracks, lookup.Morph, "Morph");
            ik = Map(v.ikTracks, lookup.IK, "IK");
        }

        int[] Map(VmdAsset.Track[] rows, Find find, string label)
        {
            var ids = new int[rows.Length];
            var used = new Dictionary<int, int>();
            for (int i = 0; i < ids.Length; i++)
            {
                var t = rows[i];
                int id = ids[i] = find(t.name, out var candidates);
                if (id < 0)
                {
                    string reason = candidates.Count > 0 ? "ambiguous " + string.Join(",", candidates) :
                        string.IsNullOrEmpty(t.name) ? "unresolved " + t.sourceHex : "unmatched";
                    issues.Add($"{motion.name} / {label} {t.name} ({reason})");
                }
                else if (!used.TryAdd(id, i))
                {
                    ids[used[id]] = ids[i] = -1;
                    issues.Add($"{motion.name} / {label} ambiguous tracks for #{id}");
                }
            }
            return ids;
        }

        public void Sample(MmdCharacterPose pose, double frame, float weight)
        {
            for (int i = 0; i < bones.Length; i++)
            {
                int id = bones[i];
                if (id < 0)
                    continue;
                MmdSampler.Bone(keys, tracks[i], frame, out var p, out var q);
                pose.offset[id] += p * weight;
                float total = pose.mass[id] += weight;
                pose.rotation[id] = Quaternion.Slerp(pose.rotation[id], q, weight / total);
            }
            for (int i = 0; i < morphs.Length; i++)
                if (morphs[i] >= 0)
                    pose.morph[morphs[i]] += weight * MmdSampler.Morph(keys, morphTracks[i], frame);
            for (int i = 0; i < ik.Length; i++)
                if (ik[i] >= 0 && !MmdSampler.IK(keys, ikTracks[i], frame))
                    pose.disabled[ik[i]] += weight;
            if (!MmdSampler.Visible(keys, frame))
                pose.hidden += weight;
        }
    }

    sealed class MmdCharacterPose
    {
        public readonly Vector3[] offset, morphOffset;
        public readonly Quaternion[] rotation, morphRotation;
        public readonly float[] mass, morph, disabled;
        public float hidden;
        readonly bool[] visiting;
        readonly PmxAsset.Morph[] definitions;

        public MmdCharacterPose(PmxAsset p)
        {
            definitions = p.morphs;
            int n = p.bones.Length;
            offset = new Vector3[n];
            morphOffset = new Vector3[n];
            morphRotation = new Quaternion[n];
            rotation = new Quaternion[n];
            mass = new float[n];
            disabled = new float[n];
            morph = new float[p.morphs.Length];
            visiting = new bool[morph.Length];
        }

        public bool SameInput(MmdCharacterPose other) =>
            hidden == other.hidden && offset.AsSpan().SequenceEqual(other.offset) &&
            rotation.AsSpan().SequenceEqual(other.rotation) && disabled.AsSpan().SequenceEqual(other.disabled) &&
            morph.AsSpan().SequenceEqual(other.morph) && morphOffset.AsSpan().SequenceEqual(other.morphOffset) &&
            morphRotation.AsSpan().SequenceEqual(other.morphRotation);

        public void Clear()
        {
            hidden = 0;
            Array.Clear(offset, 0, offset.Length);
            Array.Fill(rotation, Quaternion.identity);
            Array.Clear(morphOffset, 0, morphOffset.Length);
            Array.Fill(morphRotation, Quaternion.identity);
            Array.Clear(mass, 0, mass.Length);
            Array.Clear(disabled, 0, disabled.Length);
            Array.Clear(morph, 0, morph.Length);
        }

        public void Finish(bool useMorphs)
        {
            for (int i = 0; i < mass.Length; i++)
                if (mass[i] < 1)
                    rotation[i] = Quaternion.Slerp(Quaternion.identity, rotation[i], mass[i]);
            if (!useMorphs)
            {
                Array.Clear(morph, 0, morph.Length);
                return;
            }
            for (int i = 0; i < morph.Length; i++)
                if (morph[i] != 0 && definitions[i].type is 0 or 9)
                    Expand(i, morph[i]);
            for (int i = 0; i < morph.Length; i++)
            {
                if (morph[i] == 0 || definitions[i].type != 2)
                    continue;
                foreach (var o in definitions[i].offsets)
                {
                    if ((uint)o.index >= mass.Length)
                        continue;
                    morphOffset[o.index] += o.translation * morph[i];
                    morphRotation[o.index] *= MmdSkeleton.Weighted(MmdSampler.Rotation(o.rotation), morph[i]);
                }
            }
        }

        void Expand(int i, float weight)
        {
            if ((uint)i >= morph.Length || visiting[i])
                return;
            if (definitions[i].type is not (0 or 9))
            {
                morph[i] += weight;
                return;
            }
            visiting[i] = true;
            foreach (var o in definitions[i].offsets)
                Expand(o.index, weight * o.weight);
            visiting[i] = false;
        }
    }
}
