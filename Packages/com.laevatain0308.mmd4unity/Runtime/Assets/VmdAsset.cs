using UnityEngine.Scripting.APIUpdating;
using System;
using UnityEngine;

namespace MMD.Runtime.Assets
{
    [MovedFrom("MMD")]
    public sealed class VmdAsset : MmdAsset
    {
        public string signature, model;
        public uint lastFrame;
        public int[] visibilityOrder;
        public int cameraCount, lightCount, shadowCount;
        public int version, sections;
        public BoneKey[] bones;
        public MorphKey[] morphs;
        public CameraKey[] cameras;
        public int[] cameraOrder;
        public uint cameraLastFrame;
        public bool HasCameraMotion => cameraOrder?.Length > 0;
        public bool HasCharacterMotion => boneTracks != null &&
            (boneTracks.Length > 0 || morphTracks?.Length > 0 || visibility?.Length > 0);
        [System.NonSerialized] public LightKey[] lights;
        [System.NonSerialized] public ShadowKey[] shadows;
        public VisibilityKey[] visibility;
        public Track[] boneTracks, morphTracks, ikTracks;
        public string[] nameDiagnostics;

        [Serializable]
        public sealed class Track
        {
            public string name, sourceHex;
            // Ordered by frame, ties retain file order. IK addresses visibility[i].ik[j].
            public int[] indices, switchIndices;
        }

        // The original record order is immutable. Read fields including NUL padding
        // during parsing only. Imported tracks retain significant bytes as sourceHex.
        int HeaderSize => version == 1 ? 40 : 50;
        public ReadOnlySpan<byte> ModelField => source.AsSpan(30, HeaderSize - 30);
        public ReadOnlySpan<byte> BoneField(int index)
        {
            if ((uint)index >= bones.Length)
                throw new ArgumentOutOfRangeException(nameof(index));
            return source.AsSpan(HeaderSize + 4 + 111 * index, 15);
        }
        public ReadOnlySpan<byte> MorphField(int index)
        {
            if ((uint)index >= morphs.Length)
                throw new ArgumentOutOfRangeException(nameof(index));
            return source.AsSpan(HeaderSize + 8 + 111 * bones.Length + 23 * index, 15);
        }
        public ReadOnlySpan<byte> IkField(int key, int index)
        {
            var row = visibility[key];
            if ((uint)index >= row.ik.Length)
                throw new ArgumentOutOfRangeException(nameof(index));
            return source.AsSpan(row.ikOffset + 21 * index, 20);
        }

        [Serializable]
        public struct BoneKey
        {
            [System.NonSerialized] public string bone;
            public uint frame;
            public Vector3 translation;
            public Vector4 rotation;
            [NonSerialized] public byte[] interpolation;
            public Curve x, y, z, r;
        }
        [Serializable]
        public struct Curve
        {
            public byte x1, y1, x2, y2;
            // Camera channels are packed as x1,x2,y1,y2, unlike the strided bone layout.
            public static Curve Camera(byte[] block, int i) => new Curve
                { x1 = block[i], x2 = block[i + 1], y1 = block[i + 2], y2 = block[i + 3] };

            public Curve(byte[] block, int offset)
            {
                x1 = block[offset];
                y1 = block[offset + 4];
                x2 = block[offset + 8];
                y2 = block[offset + 12];
            }
        }
        [Serializable]
        public struct MorphKey
        {
            [System.NonSerialized] public string morph; public uint frame; public float weight;
        }
        [Serializable]
        public struct CameraKey
        {
            public uint frame;
            public float distance;
            public Vector3 target, rotation;
            [NonSerialized] public byte[] interpolation;
            public Curve x, y, z, r, d, fov;
            public uint viewAngle;
            public byte perspectiveOff;
        }
        [Serializable]
        public struct LightKey
        {
            public uint frame; public Vector3 color, direction;
        }
        [Serializable]
        public struct ShadowKey
        {
            public uint frame; public byte mode; public float distance;
        }
        [Serializable]
        public struct VisibilityKey
        {
            public uint frame; public byte visible; [System.NonSerialized] public int ikOffset; public Switch[] ik;
        }
        [Serializable]
        public struct Switch
        {
            [System.NonSerialized] public string bone; public byte enabled;
        }
    }
}
