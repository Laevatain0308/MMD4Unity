// Play Mode: unity command script eval --file AgentScripts/Tests/MmdRendererBenchmark.cs --timeout 120
using System;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEngine.Rendering;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using Unity.Profiling;
using MMD.Runtime.Animation;
using MMD.Runtime.Assets;
using Object = UnityEngine.Object;
using SW = System.Diagnostics.Stopwatch;

static T[] Read<T>(GraphicsBuffer buffer) where T : struct
{
    using (buffer)
    {
        var request = AsyncGPUReadback.Request(buffer);
        request.WaitForCompletion();
        if (request.hasError)
            throw new Exception("GPU readback failure");
        return request.GetData<T>().ToArray();
    }
}

static Vector3[] ReadPositions(GraphicsBuffer buffer)
{
    return buffer.stride == 24
        ? Read<MmdSkin.GpuVertexNoTangents>(buffer).Select(v => v.position).ToArray()
        : Read<MmdSkin.GpuVertex>(buffer).Select(v => v.position).ToArray();
}

if (!Application.isPlaying) throw new Exception("Requires Play Mode");
var log = new System.Text.StringBuilder();
var bytes = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Vertex Buffer Upload In Frame Bytes", 512);
var draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count", 512);
var vis = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Visible Skinned Meshes Count", 512);
var main = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 512);
var gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 512);
try
{
    foreach (var g in AssetDatabase.FindAssets("t:PmxAsset", new[] { "Assets/MMDLocal" }))
    {
        var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(g)));
        var skin = root.GetComponent<MmdSkinnedMeshRenderer>();
        var actor = skin.animator;
        var host = new GameObject("Benchmark");
        var cam = host.AddComponent<Camera>();
        var rt = RenderTexture.GetTemporary(512, 512, 24);
        var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
        var track = timeline.CreateTrack<MmdTrack>();
        var clip = track.CreateClip<MmdClip>();
        var director = host.AddComponent<PlayableDirector>();
        var bake = new Mesh();
        try
        {
            var pos = new Vector3(1000, 0, 0);
            root.layer = 29;
            root.transform.position = pos;
            cam.targetTexture = rt;
            cam.orthographic = true;
            cam.orthographicSize = 15;
            cam.cullingMask = 1 << 29;
            cam.transform.position = skin.bounds.center - Vector3.forward * 35;
            var go = new GameObject("Native comparison");
            go.transform.SetParent(root.transform, false);
            go.layer = 29;
            var nat = go.AddComponent<SkinnedMeshRenderer>();
            nat.enabled = false;
            nat.bones = actor.Bones.ToArray();
            nat.rootBone = root.transform;
            nat.sharedMesh = skin.sharedMesh;
            nat.sharedMaterials = skin.sharedMaterials;
            nat.localBounds = skin.sharedMesh.bounds;
            nat.quality = SkinQuality.Bone4;
            nat.updateWhenOffscreen = false;
            skin.quality = SkinQuality.Bone4;
            skin.localBounds = nat.localBounds;
            actor.applyPhysics = false;
            actor.applyMorphs = false;
            var motion = AssetDatabase.FindAssets("t:VmdAsset", new[] { "Assets/MMDLocal" })
                .Select(x => AssetDatabase.LoadAssetAtPath<VmdAsset>(AssetDatabase.GUIDToAssetPath(x)))
                .First(x => x.name.Contains("vivideba"));
            ((MmdClip)clip.asset).motion = motion;
            clip.duration = 20;
            director.playableAsset = timeline;
            director.timeUpdateMode = DirectorUpdateMode.Manual;
            director.SetGenericBinding(track, actor);
            log.AppendLine($"{root.name} {skin.sharedMesh.vertexCount} vertices {skin.sharedMesh.subMeshCount} submeshes {actor.Bones.Count} bones {motion.name}");
            void Eval(int i)
            {
                director.time = 1 + i / 30.0;
                director.Evaluate();
            }
            Eval(0);
            var t = new double[60];
            var f = new double[60];
            var b = new long[60];
            var drawsA = new long[60];
            var vs = new long[60];
            var mt = new long[60];
            var gt = new long[60];
            foreach (var mode in new[] { "pose", "native", "mmd", "mmdOff", "nativeOff", "mmd", "native" })
            {
                skin.enabled = mode.StartsWith("mmd");
                nat.enabled = mode.StartsWith("native");
                root.transform.position = pos + (mode.EndsWith("Off") ? Vector3.right * 300 : Vector3.zero);
                int startDispatches = skin.skinningDispatches;
                for (int k = -15; k < t.Length; k++)
                {
                    long a = SW.GetTimestamp();
                    Eval(k + 15);
                    long end = SW.GetTimestamp();
                    if (k >= 0)
                        t[k] = (end - a) * 1000.0 / SW.Frequency;
                    await Awaitable.NextFrameAsync();
                    if (k < 0)
                        continue;
                    f[k] = (SW.GetTimestamp() - a) * 1000.0 / SW.Frequency;
                    b[k] = bytes.LastValue;
                    drawsA[k] = draws.LastValue;
                    vs[k] = vis.LastValue;
                    mt[k] = main.LastValue;
                    gt[k] = gc.LastValue;
                }
                Array.Sort(t);
                Array.Sort(f);
                Array.Sort(b);
                Array.Sort(drawsA);
                Array.Sort(vs);
                Array.Sort(mt);
                Array.Sort(gt);
                log.AppendLine($"{mode} Eval={t[30]:F3}/{t[56]:F3} frame={f[30]:F3}/{f[56]:F3} frameGC={gt[30]} upload={b[30]} draws={drawsA[30]} vis={vs[30]} main={mt[30] / 1e6:F3} dispatches={skin.skinningDispatches - startDispatches}");
            }
            nat.enabled = false;
            skin.enabled = true;
            Eval(10);
            await Awaitable.NextFrameAsync();
            var prev = ReadPositions(skin.GetVertexBuffer());
            Eval(11);
            await Awaitable.NextFrameAsync();
            var current = ReadPositions(skin.GetVertexBuffer());
            var velocity = Read<Vector3>(skin.GetVelocityBuffer());
            float peak = 0, error = 0;
            for (int i = 0; i < velocity.Length; i++)
            {
                var expected = current[i] - prev[i];
                peak = Math.Max(peak, expected.magnitude);
                error = Math.Max(error, (expected - velocity[i]).magnitude);
            }
            log.AppendLine($"motion peak={peak} maxError={error}");
            if (!(peak > 0 && error < .0001f))
                throw new Exception(log.ToString());
            Eval(10);
            for (int i = 0; i < 2; i++)
            {
                bool custom = i == 0;
                if (custom)
                    skin.BakeMesh(bake);
                else
                    nat.BakeMesh(bake);
                long a = SW.GetTimestamp();
                for (int j = 0; j < 5; j++)
                    if (custom)
                        skin.BakeMesh(bake);
                    else
                        nat.BakeMesh(bake);
                long end = SW.GetTimestamp();
                log.AppendLine($"bake custom={custom} ms={(end - a) * 200.0 / SW.Frequency:F3}");
            }
            var arm = actor.Bones[Array.IndexOf(skin.Model.boneNames, "左腕")];
            foreach (var mode in new[] { "late", "scale" })
            {
                if (mode == "scale")
                    director.Stop();
                skin.BakeMesh(bake);
                var before = bake.vertices;
                nat.BakeMesh(bake);
                var nBefore = bake.vertices;
                if (mode == "late")
                    arm.localRotation *= Quaternion.Euler(0, 0, 45);
                else
                    arm.localScale = Vector3.one * 1.5f;
                skin.BakeMesh(bake);
                var after = bake.vertices;
                nat.BakeMesh(bake);
                var nAfter = bake.vertices;
                float max = 0, nMax = 0;
                for (int j = 0; j < before.Length; j++)
                {
                    max = Mathf.Max(max, Vector3.Distance(before[j], after[j]));
                    nMax = Mathf.Max(nMax, Vector3.Distance(nBefore[j], nAfter[j]));
                }
                log.AppendLine($"{mode} max change MMD={max} native={nMax}");
                if (!(nMax > .01f && Math.Abs(max - nMax) < .001f))
                    throw new Exception(log.ToString());
            }
        }
        finally
        {
            director.Stop();
            cam.targetTexture = null;
            RenderTexture.ReleaseTemporary(rt);
            Object.Destroy(root);
            Object.Destroy(host);
            Object.Destroy(bake);
            Object.Destroy(clip.asset);
            Object.Destroy(track);
            Object.Destroy(timeline);
        }
        await Awaitable.NextFrameAsync();
    }
}
finally
{
    bytes.Dispose();
    draws.Dispose();
    vis.Dispose();
    main.Dispose();
    gc.Dispose();
}
return log.ToString();
