using UnityEngine.Scripting.APIUpdating;
using System;
using UnityEngine;

namespace MMD.Runtime.Assets
{
    [MovedFrom("MMD")]
    public sealed class PmxAsset : MmdAsset
    {
        public float version;
        public int vertexCount, indexCount, displayCount, textureCount;
        public byte[] deform;
        public Sdef[] sdef;
        [Serializable]
        public struct Sdef
        {
            public int vertex, a, b;
            public float weight;
            public Vector3 c, r0, r1;
        }
        [Serializable]
        public struct Delta
        {
            public int index; public Vector3 translation;
        }
        public byte extraUVCount;
        [NonSerialized] public byte encoding, vertexSize, textureSize, materialSize, boneSize, morphSize, rigidSize;
        [System.NonSerialized] public byte[] extraGlobals;
        public Names title;
        [NonSerialized] public Names comment;
        [System.NonSerialized] public Vertex[] vertices;
        // Vertex-major, with extraUVCount entries per vertex.
        [System.NonSerialized] public Vector4[] extraUV;
        [System.NonSerialized] public int[] indices;
        [System.NonSerialized] public string[] textures;
        [System.NonSerialized] public Texture2D[] resolvedTextures;
        public Surface[] materials;
        public Bone[] bones;
        // Aligned with PMX indices. IK controllers share their bone's name.
        public string[] boneNames, morphNames, nameDiagnostics;
        public Morph[] morphs;
        [System.NonSerialized] public Display[] displays;
        public Rigid[] rigidBodies;
        public Joint[] joints;
        public bool hasSoftBodySection;
        public Soft[] softBodies;

        [Serializable]
        public struct Names
        {
            public string local, english;
        }
        [Serializable]
        public struct Vertex
        {
            public Vector3 position, normal;
            public Vector2 uv;
            public byte deform;
            public int bone0, bone1, bone2, bone3;
            public Vector4 weights;
            public Vector3 c, r0, r1;
            public float edgeScale;
        }
        [Serializable]
        public struct Surface
        {
            public Names names;
            public Vector4 diffuse, edge;
            public Vector3 specular, ambient;
            public float power, edgeSize;
            public byte flags, sphereMode, sharedToon;
            public int texture, sphere, toon, indexCount;
            [System.NonSerialized] public string memo;
        }
        [Serializable]
        public struct Bone
        {
            public Names names;
            public Vector3 position, tailOffset, fixedAxis, axisX, axisZ;
            public int parent, layer, tail, inheritParent, externalKey, target, iterations;
            public ushort flags;
            public float inheritWeight, angleLimit;
            public Link[] links;
        }
        [Serializable]
        public struct Link
        {
            public int bone;
            public byte limited;
            public Vector3 lower, upper;
        }
        [Serializable]
        public struct Morph
        {
            public Names names;
            public byte panel, type;
            public Offset[] offsets;
            public Delta[] deltas;
        }
        // Discriminated by Morph.type. Index addresses the original PMX table.
        [Serializable]
        public struct Offset
        {
            public int index;
            public float weight, power, edgeSize;
            public Vector3 translation, specular, ambient, velocity, torque;
            public Vector4 rotation, uv, diffuse, edge, textureTint, sphereTint, toonTint;
            public byte operation, local;
        }
        [Serializable]
        public struct Display
        {
            public Names names;
            public byte special;
            public Element[] elements;
        }
        [Serializable]
        public struct Element
        {
            public byte kind; public int index;
        }
        [Serializable]
        public struct Rigid
        {
            public Names names;
            public int bone;
            public byte group, shape, mode;
            public ushort mask;
            public Vector3 size, position, rotation;
            public float mass, linearDamping, angularDamping, restitution, friction;
        }
        [Serializable]
        public struct Joint
        {
            public Names names;
            public byte type;
            public int bodyA, bodyB;
            public Vector3 position, rotation, linearLower, linearUpper, angularLower, angularUpper,
                linearSpring, angularSpring;
        }
        [Serializable]
        public struct Soft
        {
            public Names names;
            public byte shape, group, flags;
            public int material, linkDistance, clusters, aeroModel;
            public ushort mask;
            public float mass, margin;
            public float vcf, dp, dg, lf, pr, vc, df, mt, chr, khr, shr, ahr;
            public float srhrCl, skhrCl, sshrCl, srSplitCl, skSplitCl, ssSplitCl;
            public int vIt, pIt, dIt, cIt;
            public float lst, ast, vst;
            public Anchor[] anchors;
            public int[] pins;
        }
        [Serializable]
        public struct Anchor
        {
            public int rigid, vertex; public byte nearMode;
        }
    }
}
