// Optional integration test. Uses all git-ignored fixtures under Assets/MMDLocal.
using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using UnityEngine.Timeline;
using MMD.Runtime.Assets;
using MMD.Editor.Readers;
using MMD.Editor.Importers;
using MMD.Runtime.Animation;
using Object = UnityEngine.Object;

namespace MMD.Tests
{
    public static class MmdLocalCheck
    {
        static void Require(bool ok, string message)
        {
            if (!ok)
                throw new InvalidDataException(message);
        }

        // Compare large flat arrays without constructing a giant JSON string.
        static void Same(object a, object b, string path)
        {
            if (a == null && b is Array empty && empty.Length == 0)
                return;
            if (a is Array array && b is Array other)
            {
                Require(array.Length == other.Length, path);
                if (a is byte[] bytes)
                    Require(bytes.SequenceEqual((byte[])b), path);
                else if (a is int[] ids)
                    Require(ids.SequenceEqual((int[])b), path);
                else if (a is PmxAsset.Vertex[] vertices)
                    Require(vertices.SequenceEqual((PmxAsset.Vertex[])b), path);
                else if (a is PmxAsset.Offset[] offsets)
                    Require(offsets.SequenceEqual((PmxAsset.Offset[])b), path);
                else
                    for (int i = 0; i < array.Length; i++)
                        Same(array.GetValue(i), other.GetValue(i), path + "[" + i + "]");
            }
            else if (a != null && a.GetType().Namespace == typeof(MmdAsset).Namespace)
            {
                foreach (var f in a.GetType().GetFields())
                {
                    if (f.IsNotSerialized || f.Name is "deform" or "sdef")
                        continue;
                    Same(f.GetValue(a), f.GetValue(b), path + "." + f.Name);
                }
            }
            else
                Require(Equals(a, b), path + " expected " + a + " got " + b);
        }

        public static void CheckRig(string path)
        {
            var root = AssetDatabase.LoadMainAssetAtPath(path) as GameObject;
            Require(root && root.GetComponent<MmdAnimator>(), path + " missing PMX character");
            Require(root.GetComponentsInChildren<Renderer>(true).Length == 0 &&
                root.GetComponentsInChildren<MeshFilter>(true).Length == 0, "native renderer or filter on PMX");
            var skin = root.GetComponent<MmdSkinnedMeshRenderer>();
            Require(skin && skin.animator == root.GetComponent<MmdAnimator>() && skin.sharedMesh &&
                skin.bones.Count == skin.sharedMesh.bindposes.Length, path + " missing renderer binding");
            var materials = root.GetComponent<MmdSkinnedMeshRenderer>().sharedMaterials;
            Require(materials.Length > 0 && materials.All(m => m && m.shader &&
                AssetDatabase.GetAssetPath(m.shader) == "Packages/com.unity.render-pipelines.universal/Shaders/Unlit.shader"),
                path + " missing URP Unlit material");
        }

        static T Reload<T>(string path) where T : MmdAsset
        {
            // A warm reimport can hide a broken initial import.
            if (typeof(T) == typeof(PmxAsset))
                CheckRig(path);
            var id = GlobalObjectId.GetGlobalObjectIdSlow(AssetDatabase.LoadAssetAtPath<T>(path));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            if (typeof(T) == typeof(PmxAsset))
                CheckRig(path);
            Resources.UnloadAsset(AssetDatabase.LoadAssetAtPath<T>(path));
            var data = AssetDatabase.LoadAssetAtPath<T>(path);
            Require(id.Equals(GlobalObjectId.GetGlobalObjectIdSlow(data)), path + " file ID");
            Require(data.sourceBytes == data.parsedBytes && data.warnings.Length == 0, string.Join("/", data.warnings));
            string other = typeof(T) == typeof(PmxAsset) ? ".vmd" : ".pmx";
            Require(!AssetDatabase.GetDependencies(path).Any(f => f.EndsWith(other, StringComparison.OrdinalIgnoreCase)), "cross dependency");
            var parsed = MmdReader.Parse<T>(File.ReadAllBytes(path));
            try
            {
                Require(data.source == null, "source copy");
                if (parsed is PmxAsset raw && data is PmxAsset model)
                {
                    var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                    Require(mesh.triangles.SequenceEqual(raw.indices) && mesh.vertices.SequenceEqual(raw.vertices.Select(x => x.position)), "geometry");
                    CheckTangentLayout(path, mesh);
                    Require(model.deform.SequenceEqual(raw.vertices.Select(x => x.deform)), "skin modes");
                    Require(model.sdef.Length == raw.vertices.Count(x => x.deform == 3), "SDEF count");
                    foreach (var s in model.sdef)
                    {
                        var v = raw.vertices[s.vertex];
                        Require(v.c == s.c && v.r0 == s.r0 && v.r1 == s.r1 && s.a == v.bone0 && s.b == v.bone1 && s.weight == v.weights.x, "SDEF parameters");
                    }
                    for (int i = 0; i < raw.morphs.Length; i++)
                    {
                        ref var m = ref raw.morphs[i];
                        if (m.type != 1)
                            continue;
                        m.deltas = Array.ConvertAll(m.offsets, x => new PmxAsset.Delta { index = x.index, translation = x.translation });
                        m.offsets = Array.Empty<PmxAsset.Offset>();
                    }
                }
                Same(parsed, data, path);
            }
            finally { Object.DestroyImmediate(parsed); }
            return data;
        }

        public static string All()
        {
            var models = Directory.GetFiles("Assets/MMDLocal", "*.pmx", SearchOption.AllDirectories).Select(Reload<PmxAsset>).ToArray();
            var motions = Directory.GetFiles("Assets/MMDLocal", "*.vmd", SearchOption.AllDirectories).Select(Reload<VmdAsset>).ToArray();
            Require(models.Length > 0 && motions.Length > 0, "Missing local PMX or VMD");
            return string.Join("\n", from p in models from v in motions select Pair(p, v, motions.FirstOrDefault(other => other != v)));
        }

        static Color32[] Render(Camera camera, Bounds bounds, bool visible = true)
        {
            camera.enabled = false;
            camera.scene = camera.gameObject.scene;
            camera.orthographic = true;
            camera.orthographicSize = bounds.extents.magnitude * 1.15f;
            camera.transform.position = bounds.center - Vector3.forward * camera.orthographicSize * 3;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            var previous = RenderTexture.active;
            var rt = RenderTexture.GetTemporary(128, 128, 24);
            var texture = new Texture2D(128, 128, TextureFormat.RGBA32, false);
            try
            {
                camera.targetTexture = rt;
                camera.Render();
                RenderTexture.active = rt;
                texture.ReadPixels(new Rect(0, 0, 128, 128), 0, 0);
                var pixels = texture.GetPixels32();
                int count = pixels.Count(x => x.r + x.g + x.b > 30);
                Require(visible ? count > 50 : count == 0, $"expected visibility {visible}, got {count} pixels");
                return pixels;
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(texture);
            }
        }


        // Independent of the material preset and of the local VMD selection.
        public static string Tangents()
        {
            var paths = Directory.GetFiles("Assets/MMDLocal", "*.pmx", SearchOption.AllDirectories);
            Require(paths.Length > 0, "Missing local PMX");
            return string.Join("\n", paths.Select(CheckTangents));
        }

        static void CheckTangentLayout(string path, Mesh mesh)
        {
            var importer = (PmxImporter)AssetImporter.GetAtPath(path);
            bool expected = importer.tangents == PmxImporter.TangentMode.Calculate;
            Require(mesh.HasVertexAttribute(VertexAttribute.Tangent) == expected &&
                (!expected || mesh.GetVertexAttributeDimension(VertexAttribute.Tangent) == 4), "PMX tangent layout " + path);
        }

        static string CheckTangents(string path)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var baked = new Mesh();
            var rt = RenderTexture.GetTemporary(32, 32, 24);
            var previous = RenderTexture.active;
            try
            {
                var root = (GameObject)Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path), scene);
                var skin = root.GetComponent<MmdSkinnedMeshRenderer>();
                var source = skin.sharedMesh;
                var tangents = source.tangents;
                CheckTangentLayout(path, source);
                Require(source.vertexCount == skin.Model.vertexCount, "imported vertex count " + path);
                skin.BakeMesh(baked);
                Require(tangents.SequenceEqual(baked.tangents), "rest tangents " + path);
                var camera = root.AddComponent<Camera>();
                camera.enabled = false;
                camera.scene = scene;
                camera.targetTexture = rt;
                skin.forceCPU = false;
                skin.updateWhenOffscreen = true;
                skin.forceRenderingOff = true;
                var bone = skin.bones[0];
                bone.localRotation *= Quaternion.Euler(13, 25, 41);
                camera.Render();
                float error = CheckGpu(skin);
                skin.BakeMesh(baked);
                var posed = baked.tangents;
                Require(posed.Length == tangents.Length && (posed.Length == 0 || !posed.SequenceEqual(tangents)), "posed tangents " + path);
                for (int i = 0; i < posed.Length; i++)
                    Require(Mathf.Abs(tangents[i].w) == 1 && posed[i].w == tangents[i].w, "handedness");
                camera.targetTexture = null;
                return $"{path} vertices={source.vertexCount} maximum GPU/CPU error={error}";
            }
            finally
            {
                RenderTexture.active = previous;
                EditorSceneManager.ClosePreviewScene(scene);
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(baked);
            }
        }

        static float CheckGpu(MmdSkinnedMeshRenderer skin)
        {
            Require(skin.gpuSkinning && skin.skinningDispatches > 0, "GPU skinning unavailable");
            var snapshot = skin.currentMesh;
            var positions = snapshot.vertices;
            var normals = snapshot.normals;
            var tangents = snapshot.tangents;
            using var stream = skin.GetVertexBuffer();
            var request = AsyncGPUReadback.Request(stream);
            request.WaitForCompletion();
            bool hasTangents = skin.sharedMesh.HasVertexAttribute(VertexAttribute.Tangent);
            Require(!request.hasError && stream.stride == (hasTangents ? 40 : 24) &&
                tangents.Length == (hasTangents ? positions.Length : 0), "GPU readback");
            var result = hasTangents ? request.GetData<MmdSkin.GpuVertex>() : default;
            var compact = hasTangents ? default : request.GetData<MmdSkin.GpuVertexNoTangents>();
            float error = 0;
            for (int i = 0; i < positions.Length; i++)
            {
                var point = hasTangents ? result[i].position : compact[i].position;
                float dp = Vector3.Distance(positions[i], point);
                float dn = Vector3.Distance(normals[i], hasTangents ? result[i].normal : compact[i].normal);
                float dt = hasTangents ? Vector4.Distance(tangents[i], result[i].tangent) : 0;
                if (!(dp < .0002f && dn < .0002f && dt < .0002f))
                    throw new Exception($"GPU vertex {i} type={skin.Model.deform[i]} position error={dp}, normal error={dn}, tangent error={dt} expected={positions[i]} actual={point}");
                error = Math.Max(error, Math.Max(dt, Math.Max(dp, dn)));
            }
            using var tex = skin.GetUVBuffer();
            var texRequest = AsyncGPUReadback.Request(tex);
            texRequest.WaitForCompletion();
            Require(!texRequest.hasError, "UV readback");
            var texData = texRequest.GetData<float>();
            var uvs = snapshot.uv;
            int step = tex.stride / 4;
            for (int i = 0; i < uvs.Length; i++)
                if (Math.Abs(texData[i * step] - uvs[i].x) > 1e-5f || Math.Abs(texData[i * step + 1] - uvs[i].y) > 1e-5f)
                    throw new Exception($"UV mismatch {i}");
            return error;
        }

        static string Evaluate(GameObject root, PmxAsset p, VmdAsset v, VmdAsset other, MmdTrackLookup lookup)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var character = (GameObject)Object.Instantiate(root, scene);
            var host = EditorUtility.CreateGameObjectWithHideFlags("MMD test", HideFlags.HideAndDontSave);
            SceneManager.MoveGameObjectToScene(host, scene);
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            var track = timeline.CreateTrack<MmdTrack>();
            var director = host.AddComponent<PlayableDirector>();
            var actor = character.GetComponent<MmdAnimator>();
            actor.applyPhysics = false; // Isolate the pre-physics reference pose.
            var skin = character.GetComponent<MmdSkinnedMeshRenderer>();
            var original = skin.currentMesh;
            var before = actor.Bones.Select(t => t.localPosition).ToArray();
            var rotations = actor.Bones.Select(t => t.localRotation).ToArray();
            var isolated = ScriptableObject.CreateInstance<VmdAsset>();
            var a = track.CreateClip<MmdClip>();
            var b = track.CreateClip<MmdClip>();
            try
            {
                var camera = host.AddComponent<Camera>();
                var still = Render(camera, original.bounds);
                skin.forceRenderingOff = true;
                Render(camera, original.bounds, false);
                skin.forceRenderingOff = false;
                camera.cullingMask = 0;
                Render(camera, original.bounds, false);
                camera.cullingMask = -1;
                ((MmdClip)a.asset).motion = v;
                ((MmdClip)b.asset).motion = v;
                a.start = 0;
                a.duration = 4;
                a.clipIn = 1;
                a.timeScale = 2;
                b.start = 2;
                b.duration = 5;
                b.clipIn = 8;
                a.blendOutDuration = b.blendInDuration = 2;
                director.playableAsset = timeline;
                director.timeUpdateMode = DirectorUpdateMode.Manual;
                director.SetGenericBinding(track, actor);
                void Seek(double time)
                {
                    director.time = time;
                    director.Evaluate();
                }
                Seek(1);
                Require(actor.BindingCount == 1 && skin.currentMesh != original, "Timeline evaluation");
                bool yyb = p.title.local.StartsWith("YYB");
                int id = lookup.Bone(yyb ? "左足D" : "左腕W");
                int arm = lookup.Bone("左腕");
                var sample = v.boneTracks.First(t => lookup.Bone(t.name) == arm);
                Quaternion At(double seconds)
                {
                    MmdSampler.Bone(v, sample, seconds * 30, out _, out var q);
                    return q;
                }
                Require(Quaternion.Angle(At(3), actor.Bones[arm].localRotation) < .1f, "speed and trim");
                skin.enabled = false;
                Render(camera, original.bounds, false);
                Require(skin.currentMesh == original && actor.BindingCount == 1, "renderer release");
                Seek(2);
                Require(Quaternion.Angle(At(5), actor.Bones[arm].localRotation) < .1f && skin.currentMesh == original, "independent pose");
                skin.enabled = true;
                Require(skin.currentMesh != original, "renderer resynchronization");
                Seek(1);
                var driven = actor.Bones[id].localRotation;
                if (yyb)
                    actor.applyGrants = false;
                else
                    actor.applyIK = false;
                Seek(1);
                float difference = Quaternion.Angle(driven, actor.Bones[id].localRotation);
                Require(difference > .01f, "inactive chain " + p.boneNames[id] + " " + difference);
                actor.applyGrants = actor.applyIK = true;
                Seek(3);
                int dispatches = skin.skinningDispatches;
                skin.localBounds = new Bounds(new Vector3(200, 0, 0), Vector3.one);
                Render(camera, original.bounds, false);
                Require(skin.skinningDispatches == dispatches, "offscreen dispatch");
                skin.updateWhenOffscreen = true;
                Render(camera, original.bounds, false);
                Require(skin.skinningDispatches == dispatches + 1, "update offscreen");
                skin.updateWhenOffscreen = false;
                skin.ResetLocalBounds();
                Render(camera, original.bounds);
                Require(skin.skinningDispatches == dispatches + 1, "duplicate dispatch");
                float gpuError = CheckGpu(skin);
                actor.Bones[arm].localScale = new Vector3(1.2f, 1.1f, 1.3f);
                actor.Bones[arm].localRotation *= Quaternion.Euler(0, 0, 30);
                Render(camera, original.bounds);
                CheckGpu(skin);
                actor.Bones[arm].localScale = Vector3.one;
                Seek(3);
                var mixed = actor.Bones[arm].localRotation;
                var expected = Quaternion.Slerp(At(7), At(9), .5f);
                Require(Quaternion.Angle(expected, mixed) < .1f, "blend " + Quaternion.Angle(expected, mixed));
                var vertices = skin.currentMesh.vertices;
                Require(!still.SequenceEqual(Render(camera, original.bounds)), "unchanged character render");
                Require(vertices.All(x => float.IsFinite(x.sqrMagnitude)) && !vertices.SequenceEqual(original.vertices), "deformation");
                foreach (var asset in new MmdAsset[] { v, p })
                {
                    AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(asset), ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                    Seek(3);
                    Require(vertices.SequenceEqual(skin.currentMesh.vertices), "live reimport " + asset.name);
                }
                Seek(5);
                Seek(3);
                Require(vertices.SequenceEqual(skin.currentMesh.vertices) && actor.BindingCount == 1, "round trip");
                if (other)
                {
                    ((MmdClip)b.asset).motion = other;
                    Seek(3);
                    Require(actor.BindingCount == 2 && actor.Diagnostics.Count > 0, "distinct overlapping VMD bindings");
                    ((MmdClip)a.asset).motion = other;
                    Seek(3);
                    Require(actor.BindingCount == 1, "release replaced VMD");
                    ((MmdClip)a.asset).motion = ((MmdClip)b.asset).motion = v;
                    Seek(3);
                    Require(vertices.SequenceEqual(skin.currentMesh.vertices), "motion switch");
                }
                director.Stop();
                Require(actor.BindingCount == 0 && skin.currentMesh == original && before.SequenceEqual(actor.Bones.Select(t => t.localPosition))
                    && rotations.SequenceEqual(actor.Bones.Select(t => t.localRotation)), $"restore {actor.BindingCount} {skin.currentMesh == original} {before.SequenceEqual(actor.Bones.Select(t => t.localPosition))}");
                int face = Array.FindIndex(p.morphs, m => m.type == 1 && m.deltas.Length > 0);
                var baked = new Mesh();
                try
                {
                    actor.Bones[arm].localRotation = Quaternion.Euler(0, 0, 25);
                    skin.BakeMesh(baked);
                    Require(!baked.vertices.SequenceEqual(original.vertices), "manual FK");
                    actor.Bones[arm].localRotation = rotations[arm];
                    skin.SetBlendShapeWeight(face, 75);
                    skin.BakeMesh(baked);
                    var expectedFace = original.vertices;
                    foreach (var d in p.morphs[face].deltas)
                        expectedFace[d.index] += d.translation * .75f;
                    var positions = baked.vertices;
                    for (int i = 0; i < positions.Length; i++)
                        Require((positions[i] - expectedFace[i]).sqrMagnitude < 1e-8f, "manual blend shape");
                    skin.SetBlendShapeWeight(face, 0);
                    skin.BakeMesh(baked);
                    Require(baked.vertices.SequenceEqual(original.vertices), "reset manual shape");
                }
                finally { Object.DestroyImmediate(baked); }
                isolated.boneTracks = isolated.ikTracks = Array.Empty<VmdAsset.Track>();
                isolated.visibilityOrder = Array.Empty<int>();
                isolated.morphTracks = new[] { new VmdAsset.Track { name = p.morphNames[face], indices = new[] { 0 } } };
                isolated.morphs = new[] { new VmdAsset.MorphKey { weight = .75f } };
                ((MmdClip)a.asset).motion = isolated;
                actor.applyIK = actor.applyMorphs = false;
                Seek(1);
                var rest = original.vertices;
                var actual = skin.currentMesh.vertices;
                for (int i = 0; i < actual.Length; i++)
                    Require((actual[i] - rest[i]).sqrMagnitude < 1e-8f, "bind pose");
                actor.applyMorphs = true;
                Seek(1);
                Render(camera, original.bounds);
                CheckGpu(skin);
                foreach (var d in p.morphs[face].deltas)
                    rest[d.index] += d.translation * .75f;
                actual = skin.currentMesh.vertices;
                for (int i = 0; i < actual.Length; i++)
                    Require((actual[i] - rest[i]).sqrMagnitude < 1e-8f, "vertex morph");
                director.Stop();
                ((MmdClip)a.asset).motion = v;
                actor.applyIK = true;
                director.Play();
                Seek(1);
                Require(skin.currentMesh != original, "play");
                director.Stop();
                Require(skin.currentMesh == original, "play stop");
                return $"GPU max {gpuError:G3} {p.boneNames[id]} delta {difference:F2}° ";
            }
            finally
            {
                director.Stop();
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(isolated);
                Object.DestroyImmediate(character);
                Object.DestroyImmediate(a.asset);
                Object.DestroyImmediate(b.asset);
                Object.DestroyImmediate(track);
                Object.DestroyImmediate(timeline);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        static string Pair(PmxAsset p, VmdAsset v, VmdAsset other)
        {
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GetAssetPath(p));
            var mesh = root.GetComponent<MmdSkinnedMeshRenderer>().sharedMesh;
            Require(mesh.vertexCount == p.vertexCount && mesh.subMeshCount == p.materials.Length &&
                mesh.bindposes.Length == p.bones.Length && mesh.boneWeights.Length == mesh.vertexCount, "mesh");
            Require(root.GetComponent<MmdAnimator>().Model == p && !root.GetComponent<Animator>(), "rig");
            var materials = root.GetComponent<MmdSkinnedMeshRenderer>().sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                int t = p.materials[i].texture;
                if (t >= 0)
                    Require(materials[i].GetTexture("_BaseMap"), "base map " + i);
            }
            var lookup = new MmdTrackLookup(p);
            if (p.title.local.StartsWith("YYB"))
            {
                Require(p.boneNames[6] == "右つま先ＩＫ調" && p.boneNames[8] == "左つま先ＩＫ調", "toe repair");
                Require(p.morphNames[69] == "Earphone switch" && p.morphNames[70] == "Earphone switc2" &&
                        p.morphNames[87] == "Headphone light" && p.morphNames[88] == "Headphone ligh2", "suffix repair");
            }
            Require(lookup.Morph("ｳｨﾝｸ２右") >= 0, "community spelling");
            Require(v.boneTracks.SelectMany(t => t.indices).OrderBy(i => i).SequenceEqual(Enumerable.Range(0, v.bones.Length)), "bone coverage");
            Require(v.morphTracks.SelectMany(t => t.indices).OrderBy(i => i).SequenceEqual(Enumerable.Range(0, v.morphs.Length)), "morph coverage");
            foreach (var track in v.ikTracks)
                for (int j = 0; j < track.indices.Length; j++)
                    Require(track.switchIndices[j] < v.visibility[track.indices[j]].ik.Length, "IK address");
            string Stats(VmdAsset.Track[] tracks, Func<string, int> find, Func<int, bool> active)
            {
                var matches = tracks.Where(t => find(t.name) >= 0).ToArray();
                return $"{matches.Length}/{tracks.Length} active {matches.Count(t => t.indices.Any(active))}/{tracks.Count(t => t.indices.Any(active))}";
            }
            var detail = Evaluate(root, p, v, other, lookup);
            return detail + $"{p.title.local} / {v.model}: bones " + Stats(v.boneTracks, lookup.Bone, i =>
                v.bones[i].translation.sqrMagnitude > 1e-10f || ((Vector3)v.bones[i].rotation).sqrMagnitude > 1e-10f)
                + " morphs " + Stats(v.morphTracks, lookup.Morph, i => v.morphs[i].weight != 0)
                + " IK " + Stats(v.ikTracks, lookup.IK, i => true);
        }
    }
}
