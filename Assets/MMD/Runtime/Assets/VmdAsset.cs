using UnityEngine.Scripting.APIUpdating;
using System;
using UnityEngine;

namespace MMD.Runtime.Assets
{
    [MovedFrom("MMD")]
    public sealed class VmdAsset : MmdAsset
    {
        public string signature, model;
        public int version, sections;
        public BoneKey[] bones;
        public MorphKey[] morphs;
        public CameraKey[] cameras;
        public LightKey[] lights;
        public ShadowKey[] shadows;
        public VisibilityKey[] visibility;
        public Track[] boneTracks, morphTracks, ikTracks;
        public string[] nameDiagnostics;

        [Serializable] public sealed class Track
        {
            public string name, sourceHex;
            // Ordered by frame, ties retain file order. IK addresses visibility[i].ik[j].
            public int[] indices, switchIndices;
        }

        // The original record order is immutable. Read fields including NUL padding
        // directly from the retained source, without a second byte[] per key.
        int HeaderSize => version==1 ? 40 : 50;
        public ReadOnlySpan<byte> ModelField => source.AsSpan(30,HeaderSize-30);
        public ReadOnlySpan<byte> BoneField(int index)
        {
            if ((uint)index>=bones.Length) throw new ArgumentOutOfRangeException(nameof(index));
            return source.AsSpan(HeaderSize+4+111*index,15);
        }
        public ReadOnlySpan<byte> MorphField(int index)
        {
            if ((uint)index>=morphs.Length) throw new ArgumentOutOfRangeException(nameof(index));
            return source.AsSpan(HeaderSize+8+111*bones.Length+23*index,15);
        }
        public ReadOnlySpan<byte> IkField(int key, int index)
        {
            var row=visibility[key];
            if ((uint)index>=row.ik.Length) throw new ArgumentOutOfRangeException(nameof(index));
            return source.AsSpan(row.ikOffset+21*index,20);
        }

        [Serializable] public struct BoneKey
        {
            public string bone;
            public uint frame;
            public Vector3 translation;
            public Vector4 rotation;
            public byte[] interpolation;
        }
        [Serializable] public struct MorphKey { public string morph; public uint frame; public float weight; }
        [Serializable] public struct CameraKey
        {
            public uint frame;
            public float distance;
            public Vector3 target, rotation;
            public byte[] interpolation;
            public uint viewAngle;
            public byte perspectiveOff;
        }
        [Serializable] public struct LightKey { public uint frame; public Vector3 color, direction; }
        [Serializable] public struct ShadowKey { public uint frame; public byte mode; public float distance; }
        [Serializable] public struct VisibilityKey { public uint frame; public byte visible; public int ikOffset; public Switch[] ik; }
        [Serializable] public struct Switch { public string bone; public byte enabled; }
    }
}
