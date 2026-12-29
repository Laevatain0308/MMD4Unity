using UnityEngine.Scripting.APIUpdating;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.Rendering;
using MMD.Runtime.Assets;
using MMD.Runtime.Animation;
using MMD.Runtime.Rendering;
using MMD.Editor.Readers;
using MMD.Editor.Naming;

namespace MMD.Editor.Importers
{
    [MovedFrom("MMD.Editor")]
    [ScriptedImporter(18, "pmx")]
    public sealed class PmxImporter : ScriptedImporter
    {
        const string SkinPath = "../../Runtime/Animation/Skinning/MmdSkinning.compute";
        const string ClassicShaderPath = "../../Runtime/Rendering/Shaders/MmdClassic.shader";
        const string StylizedToonShaderPath = "../../Runtime/Rendering/Shaders/MmdStylizedToon.shader";
        const string LitShaderPath = "../../Runtime/Rendering/Shaders/MmdLit.shader";
        const string UnlitShaderPath = "../../Runtime/Rendering/Shaders/MmdUnlit.shader";
        const string SharedToonDir = "../../Runtime/Rendering/Textures/Toons/";
        const int AlphaProbeMaxSize = 256;

        public enum TangentMode
        {
            [InspectorName("Calculate (MikkTSpace weighting)")] Calculate = 0,
            None = 1
        }

        [Tooltip("Calculate a tangent frame from normals and UV0 for normal maps. None omits tangents from the mesh and both skinning paths.")]
        public TangentMode tangents = TangentMode.Calculate;

        [Tooltip("Built-in MMD shader preset used for imported materials when Custom Shader is empty.")]
        public MmdShaderPreset shaderPreset = MmdShaderPreset.Classic;

        [Tooltip("Optional override shader for imported materials. Takes priority over Shader Preset when assigned.")]
        public Shader customShader;

        static string PresetShaderRelativePath(MmdShaderPreset preset) => preset switch
        {
            MmdShaderPreset.StylizedToon => StylizedToonShaderPath,
            MmdShaderPreset.Lit => LitShaderPath,
            MmdShaderPreset.Unlit => UnlitShaderPath,
            _ => ClassicShaderPath
        };

        // Declare artifacts before import. Shader.Find can miss an already
        // imported shader while Unity is rebuilding its global shader registry.
        static string[] GatherDependenciesFromSourceFile(string assetPath)
        {
            var deps = new List<string>(16);
            void Add(string relative)
            {
                string resolved = MmdPluginPaths.AssetPath(relative);
                if (!string.IsNullOrEmpty(resolved))
                    deps.Add(resolved);
            }
            Add(ClassicShaderPath);
            Add(StylizedToonShaderPath);
            Add(LitShaderPath);
            Add(UnlitShaderPath);
            Add(SkinPath);
            for (int i = 0; i <= 10; i++)
                Add($"{SharedToonDir}toon{i:D2}.png");
            return deps.ToArray();
        }

        public override void OnImportAsset(AssetImportContext ctx)
        {
            foreach (var path in NameConversion.Files)
                ctx.DependsOnSourceAsset(path);
            var p = MmdReader.Parse<PmxAsset>(File.ReadAllBytes(ctx.assetPath));
            var warnings = new List<string>(p.warnings);
            var modelIcon = EditorGUIUtility.IconContent("PrefabModel Icon").image as Texture2D;
            ctx.AddObjectToAsset("data", p, modelIcon);
            UnityEngine.Object main = p;
            string[] textureFiles = null;
            string[] textureAssetPaths = null;
            if (p.textures != null)
            {
                p.resolvedTextures = new Texture2D[p.textures.Length];
                textureFiles = new string[p.textures.Length];
                textureAssetPaths = new string[p.textures.Length];
                for (int i = 0; i < p.textures.Length; i++)
                {
                    p.resolvedTextures[i] = Resolve(ctx, p.textures[i], out textureFiles[i], out textureAssetPaths[i]);
                    if (!p.resolvedTextures[i])
                        warnings.Add($"Unresolved texture [{i}] {p.textures[i]}");
                }
            }
            if (p.boneNames != null && p.vertices.Length > 0 && p.bones.Length > 0)
            {
                try
                {
                    main = Build(ctx, p, textureFiles, textureAssetPaths);
                }
                catch (Exception e) { warnings.Add($"Rig unavailable: {e.Message}"); }
            }
            p.warnings = warnings.ToArray();
            foreach (string warning in warnings)
                ctx.LogImportWarning(warning);
            ctx.SetMainObject(main);
        }

        static Texture2D Resolve(AssetImportContext ctx, string path, out string fullPath, out string assetPath)
        {
            fullPath = null;
            assetPath = null;
            if (string.IsNullOrEmpty(path))
                return null;
            path = path.Replace('\\', '/');
            if (Path.IsPathRooted(path) || path.Contains(':') || path.Contains('\0'))
                return null;
            string full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ctx.assetPath), path)).Replace('\\', '/');
            if (!full.StartsWith(Application.dataPath + "/", StringComparison.Ordinal))
                return null;
            string relative = "Assets" + full.Substring(Application.dataPath.Length);
            if (relative == ctx.assetPath || relative.EndsWith(".vmd", StringComparison.OrdinalIgnoreCase)
                || relative.EndsWith(".pmx", StringComparison.OrdinalIgnoreCase))
                return null;
            ctx.DependsOnSourceAsset(relative);
            fullPath = full;
            assetPath = relative;
            return AssetDatabase.LoadAssetAtPath<Texture2D>(relative);
        }

        static Texture2D[] LoadSharedToons()
        {
            var toons = new Texture2D[11];
            for (int i = 0; i < toons.Length; i++)
            {
                string path = MmdPluginPaths.AssetPath($"{SharedToonDir}toon{i:D2}.png");
                if (!string.IsNullOrEmpty(path))
                    toons[i] = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            }
            return toons;
        }

        struct AlphaImage
        {
            public byte[] alpha;
            public int width, height;
            public bool loaded;
        }

        // Layer 1 fast check: determine whether a source texture can contain non-opaque alpha without full decode.
        static bool SourceMayHaveAlpha(string assetPath, string fullPath)
        {
            if (!string.IsNullOrEmpty(assetPath) && AssetImporter.GetAtPath(assetPath) is TextureImporter ti)
                return ti.DoesSourceTextureHaveAlpha();

            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
                return false;
            string ext = Path.GetExtension(fullPath);
            if (ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
                return false;

            if (ext.Equals(".png", StringComparison.OrdinalIgnoreCase))
            {
                // Inspect PNG IHDR (first 33 bytes): colorType 0=Gray, 2=RGB have no alpha unless a tRNS chunk exists.
                using var fs = File.OpenRead(fullPath);
                var header = new byte[33];
                if (fs.Read(header, 0, header.Length) == header.Length
                    && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
                {
                    byte colorType = header[25];
                    if (colorType == 4 || colorType == 6)
                        return true;
                    // Check for tRNS chunk before IDAT for indexed/RGB/Gray PNGs
                    var chunkHeader = new byte[8];
                    while (fs.Read(chunkHeader, 0, 8) == 8)
                    {
                        uint len = ((uint)chunkHeader[0] << 24) | ((uint)chunkHeader[1] << 16)
                            | ((uint)chunkHeader[2] << 8) | chunkHeader[3];
                        if (chunkHeader[4] == 't' && chunkHeader[5] == 'R' && chunkHeader[6] == 'N' && chunkHeader[7] == 'S')
                            return true;
                        if (chunkHeader[4] == 'I' && chunkHeader[5] == 'D' && chunkHeader[6] == 'A' && chunkHeader[7] == 'T')
                            return false;
                        fs.Seek(len + 4, SeekOrigin.Current);
                    }
                    return false;
                }
            }
            return true;
        }

        // Layer 2: GPU downsampled 256x256 alpha probe from imported Texture2D (all Unity formats, ~1ms).
        static AlphaImage ProbeAlphaMap(Texture2D importedTex, string assetPath, string fullPath)
        {
            if (!SourceMayHaveAlpha(assetPath, fullPath))
                return default;

            if (importedTex && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
            {
                int w = Math.Min(importedTex.width, AlphaProbeMaxSize);
                int h = Math.Min(importedTex.height, AlphaProbeMaxSize);
                if (w > 0 && h > 0)
                {
                    var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                    var prev = RenderTexture.active;
                    var scratch = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
                    try
                    {
                        Graphics.Blit(importedTex, rt);
                        RenderTexture.active = rt;
                        scratch.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                        var raw = scratch.GetRawTextureData<Color32>();
                        return ExtractAlpha(raw, w, h);
                    }
                    finally
                    {
                        RenderTexture.active = prev;
                        RenderTexture.ReleaseTemporary(rt);
                        DestroyImmediate(scratch);
                    }
                }
            }

            // Headless / no-GPU fallback
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
                return default;
            var cpuTex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (!cpuTex.LoadImage(File.ReadAllBytes(fullPath)))
                    return default;
                var raw = cpuTex.GetRawTextureData<Color32>();
                return ExtractAlpha(raw, cpuTex.width, cpuTex.height);
            }
            finally
            {
                DestroyImmediate(cpuTex);
            }
        }

        static AlphaImage ExtractAlpha(Unity.Collections.NativeArray<Color32> raw, int width, int height)
        {
            var alpha = new byte[raw.Length];
            bool hasTransparency = false;
            for (int i = 0; i < raw.Length; i++)
            {
                byte a = raw[i].a;
                alpha[i] = a;
                if (a < 250)
                    hasTransparency = true;
            }
            if (!hasTransparency)
                return default;
            return new AlphaImage { alpha = alpha, width = width, height = height, loaded = true };
        }

        static MmdSurfaceMode ClassifySurface(
            PmxAsset p,
            in PmxAsset.Surface s,
            int indexStart,
            bool hasTargetedAlphaMorph,
            AlphaImage[] alphaCache,
            bool[] alphaChecked,
            string[] textureFiles,
            string[] textureAssetPaths,
            out bool transparentZWrite)
        {
            transparentZWrite = false;
            if (s.diffuse.w < 0.999f || hasTargetedAlphaMorph)
                return MmdSurfaceMode.Transparent;
            if (textureFiles == null || (uint)s.texture >= textureFiles.Length || s.indexCount < 3)
                return MmdSurfaceMode.Opaque;

            int texIdx = s.texture;
            if (!alphaChecked[texIdx])
            {
                alphaChecked[texIdx] = true;
                var importedTex = p.resolvedTextures != null && (uint)texIdx < p.resolvedTextures.Length
                    ? p.resolvedTextures[texIdx]
                    : null;
                alphaCache[texIdx] = ProbeAlphaMap(importedTex, textureAssetPaths[texIdx], textureFiles[texIdx]);
            }
            var img = alphaCache[texIdx];
            if (!img.loaded)
                return MmdSurfaceMode.Opaque;

            int triCount = s.indexCount / 3;
            int step = Math.Max(1, triCount / 4096);
            int cZero = 0, cMid = 0, cFull = 0, total = 0;
            byte Sample(Vector2 uv)
            {
                float u = uv.x - Mathf.Floor(uv.x);
                float v = 1f - uv.y;
                v -= Mathf.Floor(v);
                int x = Mathf.Clamp((int)(u * img.width), 0, img.width - 1);
                int y = Mathf.Clamp((int)(v * img.height), 0, img.height - 1);
                return img.alpha[y * img.width + x];
            }
            void Accumulate(Vector2 uv)
            {
                byte a = Sample(uv);
                if (a <= 4) cZero++;
                else if (a >= 250) cFull++;
                else cMid++;
                total++;
            }
            for (int t = 0; t < triCount; t += step)
            {
                int k = indexStart + t * 3;
                var u0 = p.vertices[p.indices[k]].uv;
                var u1 = p.vertices[p.indices[k + 1]].uv;
                var u2 = p.vertices[p.indices[k + 2]].uv;
                var center = (u0 + u1 + u2) * (1f / 3f);
                Accumulate(center);
                Accumulate(Vector2.Lerp(u0, center, 0.15f));
                Accumulate(Vector2.Lerp(u1, center, 0.15f));
                Accumulate(Vector2.Lerp(u2, center, 0.15f));
            }
            if (total == 0)
                return MmdSurfaceMode.Opaque;
            float midRatio = (float)cMid / total;
            float zeroRatio = (float)cZero / total;
            float fullRatio = (float)cFull / total;
            if (midRatio >= 0.02f)
            {
                transparentZWrite = fullRatio >= 0.55f;
                return MmdSurfaceMode.Transparent;
            }
            if (zeroRatio >= 0.005f)
                return MmdSurfaceMode.Cutout;
            return MmdSurfaceMode.Opaque;
        }

        static void AnalyzeMaterialMorphs(PmxAsset p, out bool[] targetedAlphaMorph, out bool[] additiveEdgeMorph)
        {
            int matCount = p.materials.Length;
            targetedAlphaMorph = new bool[matCount];
            additiveEdgeMorph = new bool[matCount];
            if (p.morphs == null)
                return;
            for (int i = 0; i < p.morphs.Length; i++)
            {
                ref var m = ref p.morphs[i];
                if (m.type != 8 || m.offsets == null)
                    continue;
                foreach (var o in m.offsets)
                {
                    if (o.index >= 0 && o.index < matCount)
                    {
                        bool lowersAlpha = (o.operation == 0 && o.diffuse.w < 0.999f)
                            || (o.operation == 1 && o.diffuse.w < -0.001f);
                        if (lowersAlpha)
                            targetedAlphaMorph[o.index] = true;
                        if (o.operation == 1 && o.edgeSize > 0.001f)
                            additiveEdgeMorph[o.index] = true;
                    }
                    else if (o.index == -1 && o.operation == 1 && o.edgeSize > 0.001f)
                    {
                        for (int j = 0; j < matCount; j++)
                            additiveEdgeMorph[j] = true;
                    }
                }
            }
        }

        public static string MaterialAssetName(int index, in PmxAsset.Surface s) => $"{index:D3} {s.names.local}";

        // MikkTSpace weights the projected unit tangent by each projected corner angle.
        // PMX morphs and SDEF address original vertex indices. Never split or weld them:
        // keep Unity's fallback for degenerate UVs and vertices shared by opposite UV charts.
        // Group triangle corners by vertex. Walk each group in source order so the
        // weighted sum and fallback match the serial importer, even on thin triangles.
        static void RefineTangents(Mesh mesh, Vector3[] positions, Vector3[] normals, Vector2[] uv, int[] indices)
        {
            var starts = new int[positions.Length + 1];
            foreach (int vertex in indices)
                starts[vertex]++;
            for (int i = 1; i < starts.Length; i++)
                starts[i] += starts[i - 1];
            var corners = new int[indices.Length];
            for (int i = indices.Length - 1; i >= 0; i--)
                corners[--starts[indices[i]]] = i;

            var tangents = mesh.tangents;
            void Refine(int k)
            {
                var n = normals[k].normalized;
                Vector3 sum = default;
                float sign = 0;
                for (int i = starts[k]; i < starts[k + 1]; i++)
                {
                    int corner = corners[i];
                    int j = corner % 3;
                    int first = corner - j;
                    int a = indices[first], b = indices[first + 1], c = indices[first + 2];
                    var ab = positions[b] - positions[a];
                    var ac = positions[c] - positions[a];
                    var s = uv[b] - uv[a];
                    var t = uv[c] - uv[a];
                    float det = s.x * t.y - t.x * s.y;
                    if (det == 0 || Vector3.Cross(ab, ac).sqrMagnitude == 0)
                        continue;
                    float orientation = Mathf.Sign(det);
                    if (sign != 0 && sign != orientation)
                        return;

                    var du = (ab * t.y - ac * s.y) * orientation;
                    var tangent = du - n * Vector3.Dot(n, du);
                    if (tangent.sqrMagnitude < 1e-30f)
                        continue;
                    var e1 = positions[indices[first + (j + 1) % 3]] - positions[k];
                    var e2 = positions[indices[first + (j + 2) % 3]] - positions[k];
                    var u = (e1 - n * Vector3.Dot(n, e1)).normalized;
                    var v = (e2 - n * Vector3.Dot(n, e2)).normalized;
                    float angle = Mathf.Acos(Mathf.Clamp(Vector3.Dot(u, v), -1, 1));
                    sum += tangent * (angle / tangent.magnitude);
                    sign = orientation;
                }
                if (sign == 0)
                    return;
                var direction = sum.normalized;
                if (direction == Vector3.zero)
                    direction = tangents[k];
                tangents[k] = new Vector4(direction.x, direction.y, direction.z, sign);
            }

            System.Threading.Tasks.Parallel.For(0, positions.Length, Refine);
            mesh.tangents = tangents;
        }

        GameObject Build(AssetImportContext ctx, PmxAsset p, string[] textureFiles, string[] textureAssetPaths)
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

            string presetRelative = PresetShaderRelativePath(shaderPreset);
            string shaderPath = MmdPluginPaths.AssetPath(presetRelative);
            var shader = customShader ? customShader : (string.IsNullOrEmpty(shaderPath) ? null : AssetDatabase.LoadAssetAtPath<Shader>(shaderPath));
            if (!shader)
                throw new InvalidDataException($"Cannot load shader at {shaderPath ?? presetRelative}");

            var mesh = new Mesh { name = "Rest pose", indexFormat = IndexFormat.UInt32 };
            ctx.AddObjectToAsset("mesh", mesh);
            var positions = new Vector3[p.vertices.Length];
            var normals = new Vector3[positions.Length];
            var uv = new Vector2[positions.Length];
            var edgeOffsets = new Vector2[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                var v = p.vertices[i];
                positions[i] = v.position;
                normals[i] = v.normal;
                uv[i] = new Vector2(v.uv.x, 1 - v.uv.y);
                edgeOffsets[i] = new Vector2(v.edgeScale - 1f, 0f);
            }
            mesh.vertices = positions;
            mesh.normals = normals;
            mesh.uv = uv;
            mesh.SetUVs(6, edgeOffsets);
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
                m.deltas = Array.ConvertAll(m.offsets, o => new PmxAsset.Delta { index = o.index, translation = o.translation });
                m.offsets = Array.Empty<PmxAsset.Offset>();
            }
            mesh.bindposes = Array.ConvertAll(p.bones, b => Matrix4x4.Translate(-b.position));
            mesh.boneWeights = weights;
            mesh.subMeshCount = p.materials.Length;

            var remaps = GetExternalObjectMap();
            var sharedToons = LoadSharedToons();
            AnalyzeMaterialMorphs(p, out var targetedAlphaMorph, out var additiveEdgeMorph);
            int texCount = textureFiles?.Length ?? 0;
            var alphaCache = new AlphaImage[texCount];
            var alphaChecked = new bool[texCount];
            var materials = new Material[p.materials.Length];
            int start = 0;
            int transparentOrder = 0;
            for (int i = 0; i < materials.Length; i++)
            {
                var s = p.materials[i];
                mesh.SetTriangles(p.indices, start, s.indexCount, i, false);
                string matName = MaterialAssetName(i, s);
                var remapId = new SourceAssetIdentifier(typeof(Material), matName);
                if (remaps.TryGetValue(remapId, out var externalObj) && externalObj is Material externalMat && externalMat)
                {
                    start += s.indexCount;
                    materials[i] = externalMat;
                    continue;
                }

                var mode = ClassifySurface(p, s, start, targetedAlphaMorph[i], alphaCache, alphaChecked, textureFiles, textureAssetPaths, out bool transparentZWrite);
                start += s.indexCount;

                var mat = new Material(shader) { name = matName };
                ctx.AddObjectToAsset($"surface{i}", mat);

                if (mat.HasProperty(MmdShaderProperties.BaseColorId))
                    mat.SetColor(MmdShaderProperties.BaseColorId, s.diffuse);
                if (mat.HasProperty(MmdShaderProperties.AmbientColorId))
                    mat.SetColor(MmdShaderProperties.AmbientColorId, new Color(s.ambient.x, s.ambient.y, s.ambient.z, 1f));
                if (mat.HasProperty(MmdShaderProperties.SpecularColorId))
                    mat.SetColor(MmdShaderProperties.SpecularColorId, new Color(s.specular.x, s.specular.y, s.specular.z, 1f));
                if (mat.HasProperty(MmdShaderProperties.SpecularPowerId))
                    mat.SetFloat(MmdShaderProperties.SpecularPowerId, s.power);
                if (mat.HasProperty(MmdShaderProperties.SmoothnessId))
                {
                    float specLum = 0.2126f * s.specular.x + 0.7152f * s.specular.y + 0.0722f * s.specular.z;
                    float powerNorm = Mathf.Clamp01(Mathf.Log(Mathf.Max(s.power, 1f), 2f) / 7f);
                    mat.SetFloat(MmdShaderProperties.SmoothnessId, Mathf.Clamp(0.12f + specLum * powerNorm * 0.65f, 0.12f, 0.82f));
                }

                if (mat.HasProperty(MmdShaderProperties.BaseMapId)
                    && p.resolvedTextures != null && (uint)s.texture < p.resolvedTextures.Length && p.resolvedTextures[s.texture])
                    mat.SetTexture(MmdShaderProperties.BaseMapId, p.resolvedTextures[s.texture]);

                bool hasSphere = s.sphereMode >= 1 && s.sphereMode <= 3
                    && p.resolvedTextures != null && (uint)s.sphere < p.resolvedTextures.Length && p.resolvedTextures[s.sphere];
                if (mat.HasProperty(MmdShaderProperties.SphereModeId))
                    mat.SetFloat(MmdShaderProperties.SphereModeId, hasSphere ? s.sphereMode : 0f);
                if (hasSphere && mat.HasProperty(MmdShaderProperties.SphereMapId))
                    mat.SetTexture(MmdShaderProperties.SphereMapId, p.resolvedTextures[s.sphere]);

                Texture2D toonTex = null;
                if (s.sharedToon == 1)
                {
                    int toonIdx = s.toon >= 0 && s.toon <= 9 ? s.toon + 1 : 0;
                    toonTex = sharedToons[toonIdx];
                }
                else if (p.resolvedTextures != null && (uint)s.toon < p.resolvedTextures.Length)
                {
                    toonTex = p.resolvedTextures[s.toon];
                }
                if (mat.HasProperty(MmdShaderProperties.UseToonId))
                    mat.SetFloat(MmdShaderProperties.UseToonId, toonTex ? 1f : 0f);
                if (toonTex && mat.HasProperty(MmdShaderProperties.ToonMapId))
                    mat.SetTexture(MmdShaderProperties.ToonMapId, toonTex);

                bool doubleSided = (s.flags & 1) != 0;
                bool castShadows = (s.flags & 4) != 0;
                bool receiveShadows = (s.flags & 8) != 0;
                bool drawEdge = (s.flags & 16) != 0 && s.edgeSize > 0f && s.edge.w > 0f;

                if (mat.HasProperty(MmdShaderProperties.CullId))
                    mat.SetFloat(MmdShaderProperties.CullId, doubleSided ? 0f : 2f);
                if (mat.HasProperty(MmdShaderProperties.CastShadowsId))
                    mat.SetFloat(MmdShaderProperties.CastShadowsId, castShadows ? 1f : 0f);
                if (mat.HasProperty(MmdShaderProperties.ReceiveShadowsId))
                    mat.SetFloat(MmdShaderProperties.ReceiveShadowsId, receiveShadows ? 1f : 0f);
                if (mat.HasProperty(MmdShaderProperties.EdgeEnableId))
                    mat.SetFloat(MmdShaderProperties.EdgeEnableId, drawEdge ? 1f : 0f);
                if (mat.HasProperty(MmdShaderProperties.EdgeColorId))
                    mat.SetColor(MmdShaderProperties.EdgeColorId, s.edge);
                if (mat.HasProperty(MmdShaderProperties.EdgeWidthId))
                    mat.SetFloat(MmdShaderProperties.EdgeWidthId, s.edgeSize);
                if (mat.HasProperty(MmdShaderProperties.CutoffId))
                    mat.SetFloat(MmdShaderProperties.CutoffId, 0.5f);

                int queueOffset = mode switch
                {
                    MmdSurfaceMode.Transparent => transparentOrder++,       // 半透材质按 PMX 材质槽顺序绘制，防止错误排序混合
                    MmdSurfaceMode.Opaque => doubleSided ? 1 : 0,           // 不透明材质双面排在单面后绘制，避免破坏 SRP Batch
                    MmdSurfaceMode.Cutout => 0,
                    _ => 0
                };
                MmdShaderProperties.ApplySurfaceMode(mat, mode, transparentZWrite, queueOffset, updateRenderQueue: true);

                if (mat.HasProperty(MmdShaderProperties.AddPrecomputedVelocityId))
                    mat.SetFloat(MmdShaderProperties.AddPrecomputedVelocityId, 1f);

                MmdShaderProperties.SyncMaterialState(mat, forceKeepOutlinePass: additiveEdgeMorph[i]);
                materials[i] = mat;
            }
            // Use the final winding, imported normals and Unity-space UV0 for tangent handedness.
            if (tangents == TangentMode.Calculate)
            {
                mesh.RecalculateTangents();
                RefineTangents(mesh, positions, normals, uv, p.indices);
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
            root.AddComponent<MmdCharacterAnimator>().Initialize(p, bones);
            string skinPath = MmdPluginPaths.AssetPath(SkinPath);
            var skinShader = string.IsNullOrEmpty(skinPath) ? null : AssetDatabase.LoadAssetAtPath<ComputeShader>(skinPath);
            if (!skinShader)
                ctx.LogImportWarning($"Cannot load skinning compute shader at {skinPath ?? SkinPath}");
            root.AddComponent<MmdSkinnedMeshRenderer>().Initialize(mesh, materials, skinShader);
            p.name = "PMX Model";
            ctx.AddObjectToAsset("preview", root);
            return root;
        }
    }
}
