using UnityEngine.Scripting.APIUpdating;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.Rendering;
using MMD.Runtime.Assets;
using MMD.Runtime.Animation;
using MMD.Editor.Readers;
using MMD.Editor.Naming;

namespace MMD.Editor.Importers
{
    [MovedFrom("MMD.Editor")]
    [ScriptedImporter(11, "pmx")]
    public sealed class PmxImporter : ScriptedImporter
    {
        const string SkinPath = "Assets/MMD/Runtime/Animation/MmdSkinning.compute";
        const string UnlitPath = "Packages/com.unity.render-pipelines.universal/Shaders/Unlit.shader";

        // Declare the artifact before import. Shader.Find can miss an already
        // imported shader while Unity is rebuilding its global shader registry.
        static string[] GatherDependenciesFromSourceFile(string assetPath) => new[] { UnlitPath, SkinPath };

        public override void OnImportAsset(AssetImportContext ctx)
        {
            foreach (var path in NameConversion.Files)
                ctx.DependsOnSourceAsset(path);
            var p = MmdReader.Parse<PmxAsset>(File.ReadAllBytes(ctx.assetPath));
            var warnings = new List<string>(p.warnings);
            ctx.AddObjectToAsset("data", p);
            Object main = p;
            if (p.textures != null)
            {
                p.resolvedTextures = new Texture2D[p.textures.Length];
                for (int i = 0; i < p.textures.Length; i++)
                {
                    p.resolvedTextures[i] = Resolve(ctx, p.textures[i]);
                    if (!p.resolvedTextures[i])
                        warnings.Add($"Unresolved texture [{i}] {p.textures[i]}");
                }
            }
            if (p.boneNames != null && p.vertices.Length > 0 && p.bones.Length > 0)
            {
                try
                {
                    main = Build(ctx, p);
                }
                catch (System.Exception e) { warnings.Add($"Rig unavailable: {e.Message}"); }
            }
            p.warnings = warnings.ToArray();
            foreach (string warning in warnings)
                ctx.LogImportWarning(warning);
            ctx.SetMainObject(main);
        }

        static Texture2D Resolve(AssetImportContext ctx, string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;
            path = path.Replace('\\', '/');
            if (Path.IsPathRooted(path) || path.Contains(':') || path.Contains('\0'))
                return null;
            string full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ctx.assetPath), path)).Replace('\\', '/');
            if (!full.StartsWith(Application.dataPath + "/", System.StringComparison.Ordinal))
                return null;
            string relative = "Assets" + full.Substring(Application.dataPath.Length);
            if (relative == ctx.assetPath || relative.EndsWith(".vmd", System.StringComparison.OrdinalIgnoreCase)
                || relative.EndsWith(".pmx", System.StringComparison.OrdinalIgnoreCase))
                return null;
            ctx.DependsOnSourceAsset(relative);
            return AssetDatabase.LoadAssetAtPath<Texture2D>(relative);
        }

        static GameObject Build(AssetImportContext ctx, PmxAsset p)
        {
            long total = 0;
            foreach (var s in p.materials)
            {
                if (s.indexCount < 0 || s.indexCount % 3 != 0)
                    throw new InvalidDataException("Invalid triangle range");
                total += s.indexCount;
            }
            if (total != p.indices.Length)
                throw new InvalidDataException("Material ranges do not cover faces");
            foreach (int i in p.indices)
                if ((uint)i >= p.vertices.Length)
                    throw new InvalidDataException($"Invalid vertex {i}");

            var shader = AssetDatabase.LoadAssetAtPath<Shader>(UnlitPath);
            if (!shader)
                throw new InvalidDataException($"Cannot load shader at {UnlitPath}");
            var mesh = new Mesh { name = "Rest pose", indexFormat = IndexFormat.UInt32 };
            ctx.AddObjectToAsset("mesh", mesh);
            var positions = new Vector3[p.vertices.Length];
            var normals = new Vector3[positions.Length];
            var uv = new Vector2[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                var v = p.vertices[i];
                positions[i] = v.position;
                normals[i] = v.normal;
                uv[i] = new Vector2(v.uv.x, 1 - v.uv.y);
            }
            mesh.vertices = positions;
            mesh.normals = normals;
            mesh.uv = uv;
            for (int channel = 0; channel < p.extraUVCount; channel++)
            {
                var data = new Vector4[positions.Length];
                for (int i = 0; i < data.Length; i++)
                    data[i] = p.extraUV[i * p.extraUVCount + channel];
                mesh.SetUVs(channel + 1, data);
            }
            var weights = new BoneWeight[positions.Length];
            p.deform = new byte[positions.Length];
            var special = new List<PmxAsset.Sdef>();
            int Id(int id, float weight)
            {
                if ((uint)id < p.bones.Length)
                    return id;
                if (weight != 0)
                    throw new InvalidDataException($"Invalid weighted bone {id}");
                return 0;
            }
            for (int i = 0; i < weights.Length; i++)
            {
                ref var v = ref p.vertices[i];
                var w = v.weights;
                p.deform[i] = v.deform;
                var bw = new BoneWeight
                {
                    boneIndex0 = Id(v.bone0, w.x),
                    boneIndex1 = Id(v.bone1, w.y),
                    boneIndex2 = Id(v.bone2, w.z),
                    boneIndex3 = Id(v.bone3, w.w),
                    weight0 = w.x,
                    weight1 = w.y,
                    weight2 = w.z,
                    weight3 = w.w
                };
                weights[i] = bw;
                if (v.deform == 3)
                    special.Add(new PmxAsset.Sdef
                    {
                        vertex = i,
                        a = bw.boneIndex0,
                        b = bw.boneIndex1,
                        weight = w.x,
                        c = v.c,
                        r0 = v.r0,
                        r1 = v.r1
                    });
            }
            p.sdef = special.ToArray();
            for (int i = 0; i < p.morphs.Length; i++)
            {
                ref var m = ref p.morphs[i];
                if (m.type != 1)
                    continue;
                m.deltas = System.Array.ConvertAll(m.offsets, o => new PmxAsset.Delta { index = o.index, translation = o.translation });
                m.offsets = System.Array.Empty<PmxAsset.Offset>();
            }
            mesh.bindposes = System.Array.ConvertAll(p.bones, b => Matrix4x4.Translate(-b.position));
            mesh.boneWeights = weights;
            mesh.subMeshCount = p.materials.Length;
            var materials = new Material[p.materials.Length];
            int start = 0;
            for (int i = 0; i < materials.Length; i++)
            {
                var s = p.materials[i];
                mesh.SetTriangles(p.indices, start, s.indexCount, i, false);
                start += s.indexCount;
                var mat = new Material(shader) { name = $"{i:D3} {s.names.local}" };
                ctx.AddObjectToAsset($"surface{i}", mat);
                mat.SetColor("_BaseColor", s.diffuse);
                if ((uint)s.texture < p.resolvedTextures.Length)
                    mat.SetTexture("_BaseMap", p.resolvedTextures[s.texture]);
                mat.SetFloat("_Cull", (s.flags & 1) != 0 ? 0 : 2);
                mat.SetFloat("_AlphaClip", 1);
                mat.SetFloat("_Cutoff", 0.1f);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.EnableKeyword("_ADD_PRECOMPUTED_VELOCITY");
                mat.SetFloat("_AddPrecomputedVelocity", 1);
                mat.renderQueue = (int)RenderQueue.AlphaTest;
                materials[i] = mat;
            }
            mesh.RecalculateBounds();
            var root = new GameObject(Path.GetFileNameWithoutExtension(ctx.assetPath));

            var bones = new Transform[p.bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                bones[i] = new GameObject(p.boneNames[i]).transform;
                bones[i].SetParent(root.transform, false);
                bones[i].localPosition = p.bones[i].position;
            }
            for (int i = 0; i < bones.Length; i++)
            {
                int parent = p.bones[i].parent;
                if ((uint)parent < bones.Length && !bones[parent].IsChildOf(bones[i]))
                    bones[i].SetParent(bones[parent], true);
            }
            root.AddComponent<MmdAnimator>().Initialize(p, bones);
            root.AddComponent<MmdSkinnedMeshRenderer>().Initialize(mesh, materials, AssetDatabase.LoadAssetAtPath<ComputeShader>(SkinPath));
            p.name = "PMX Model";
            ctx.AddObjectToAsset("preview", root);
            return root;
        }
    }
}
