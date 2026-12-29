// unity command script eval --file Packages/com.laevatain0308.mmd4unity/Tests/Performance~/MmdCheckpointPerformance.cs --timeout 180 --caller plugin --skill unity-pipeline
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using MMD.Runtime.Animation;
using MMD.Runtime.Assets;
using Object = UnityEngine.Object;

if (Application.isPlaying) throw new InvalidOperationException("Run in Edit Mode.");
var scene = EditorSceneManager.NewPreviewScene();
var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
GameObject root = null;
void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
var cacheRoot = Path.Combine(Path.GetTempPath(), "MmdStage4Bench-" + Guid.NewGuid().ToString("N"));
try
{
    var asm = typeof(MmdCharacterAnimator).Assembly;
    var bulletType = asm.GetType("MMD.Runtime.Animation.MmdBullet");
    int abi = (int)bulletType.GetMethod("mmd_abi", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
    var modelPath = AssetDatabase.FindAssets("t:PmxAsset", new[] { "Assets/MMDLocal" })
        .Select(AssetDatabase.GUIDToAssetPath)
        .First(p => AssetDatabase.LoadAssetAtPath<PmxAsset>(p).rigidBodies.Length == 314);
    var motion = AssetDatabase.FindAssets("t:VmdAsset", new[] { "Assets/MMDLocal" })
        .Select(AssetDatabase.GUIDToAssetPath)
        .Select(AssetDatabase.LoadAssetAtPath<VmdAsset>)
        .First(m => m.HasCharacterMotion && m.bones.Length > 0);
    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
    root = (GameObject)Object.Instantiate(prefab, scene);
    var actor = root.GetComponent<MmdCharacterAnimator>();
    const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
    var cacheProp = typeof(MmdCharacterAnimator).GetProperty("PhysicsCacheRoot", flags);
    cacheProp.SetValue(actor, cacheRoot);
    var director = root.AddComponent<PlayableDirector>();
    var track = timeline.CreateTrack<MmdCharacterTrack>();
    var clip = track.CreateClip<MmdClip>();
    ((MmdClip)clip.asset).motion = motion;
    clip.duration = 20;
    director.playableAsset = timeline;
    director.timeUpdateMode = DirectorUpdateMode.Manual;
    director.SetGenericBinding(track, actor);

    actor.applyPhysics = true;
    actor.physicsMode = MmdPhysicsMode.Cached;
    actor.physicsDiskCache = true;
    actor.physicsBackgroundPrecompute = actor.physicsSeekPreview = false;
    actor.physicsLookAhead = 0;

    var log = new System.Text.StringBuilder($"NativeAbi={abi}, {actor.Bones.Count} bones, {actor.Model.rigidBodies.Length} bodies, {motion.name}\n");
    var sw = new System.Diagnostics.Stopwatch();
    void Seek(double t)
    {
        director.time = t;
        director.Evaluate();
        Check(actor.PhysicsError == null, $"abi={abi}, {actor.PhysicsError}");
        Check(actor.CompletePhysics(), actor.PhysicsError ?? "Seek failed");
        Check(typeof(MmdCharacterAnimator).GetField("session", flags).GetValue(actor) != null, "No physics session");
    }

    // 1. PERF-02: Cache boundary extension after full session teardown & reload (2s, 6s, 12s).
    foreach (int seconds in new[] { 2, 6, 12 })
    {
        string dir = Path.Combine(cacheRoot, $"s{seconds}");
        cacheProp.SetValue(actor, dir);
        // Simulate continuously to frame (seconds * 60) first to get exact reference pose
        Seek(seconds);
        var refPos = actor.Bones.Select(b => b.localPosition).ToArray();
        var refRot = actor.Bones.Select(b => b.localRotation).ToArray();
        director.Stop();
        actor.ClearPhysicsCache();
        MmdCharacterAnimator.PendingPhysicsCleanup().GetAwaiter().GetResult();

        // Build a cache ending strictly at frame (seconds * 60 - 1) = exact full chunks [0..seconds/2 - 1]
        string dir2 = Path.Combine(cacheRoot, $"c{seconds}");
        cacheProp.SetValue(actor, dir2);
        Seek((seconds * 60 - 1.5) / 60.0);
        director.Stop();
        actor.ClearPhysicsCache();
        MmdCharacterAnimator.PendingPhysicsCleanup().GetAwaiter().GetResult();

        // Simulate the follower receiving the producer's completed chunks.
        // Refresh while idle, exactly as Compute does after the owner releases.
        for (int trial = 0; trial < 3; trial++)
        {
            var follower = Path.Combine(cacheRoot, $"f{seconds}-{trial}");
            cacheProp.SetValue(actor, follower);
            Seek(1);
            Check(System.Threading.SpinWait.SpinUntil(() => !actor.PhysicsDiskCacheBusy, 5000), "Follower busy");
            var session = typeof(MmdCharacterAnimator).GetField("session", flags).GetValue(actor);
            Check(session != null, "Missing follower session");
            var st = session.GetType();
            int Head() => (int)st.GetField("simHead", flags).GetValue(session);
            Check(Head() == 60, $"Unexpected initial head {Head()}");
            int Counter(string name) => (int)st.GetProperty(name, flags).GetValue(session);
            int steps = Counter("SimulatedFrames");
            var src = Directory.GetDirectories(dir2).Single();
            var dst = Directory.GetDirectories(follower).Single();
            Check(Path.GetFileName(src) == Path.GetFileName(dst), "Content hash mismatch");
            foreach (string file in Directory.GetFiles(src, "*.bin"))
                File.Copy(file, Path.Combine(dst, Path.GetFileName(file)), true);
            st.GetMethod("InitializeDisk", flags).Invoke(session, null);
            sw.Restart();
            Seek(seconds);
            double elapsed = sw.Elapsed.TotalMilliseconds;
            Check(Head() == seconds * 60, "Unexpected final head");
            Check(Counter("LastRestoredFrame") == seconds * 60 - 1 &&
                Counter("SimulatedFrames") == steps + 1, "Follower replayed verified history");
            Check(refPos.SequenceEqual(actor.Bones.Select(b => b.localPosition)), "Follower position mismatch");
            Check(refRot.SequenceEqual(actor.Bones.Select(b => b.localRotation)), "Follower rotation mismatch");
            log.AppendLine($"Follower 1->{seconds}s: {elapsed:F2}ms");
            director.Stop();
            actor.ClearPhysicsCache();
            MmdCharacterAnimator.PendingPhysicsCleanup().GetAwaiter().GetResult();
        }
        cacheProp.SetValue(actor, dir2);

        // Reload cache to end of cached history, then step 1 frame past the boundary!
        sw.Restart();
        Seek((seconds * 60 - 1.5) / 60.0);
        double reloadMs = sw.Elapsed.TotalMilliseconds;

        sw.Restart();
        Seek(seconds);
        double stepPastMs = sw.Elapsed.TotalMilliseconds;

        float maxDeg = 0;
        for (int i = 0; i < refRot.Length; i++)
            maxDeg = Mathf.Max(maxDeg, Quaternion.Angle(refRot[i], actor.Bones[i].localRotation));
        Check(maxDeg < 1e-3f, $"Checkpoint drift at {seconds}s: {maxDeg:F6} deg");

        sw.Restart();
        Seek((seconds * 60 + 1) / 60.0);
        double nextFrameMs = sw.Elapsed.TotalMilliseconds;

        int ckptCount = Directory.GetFiles(dir2, "ckpt_*.bin", SearchOption.AllDirectories).Length;
        log.AppendLine($"Extend {seconds,2}s: reload {reloadMs:F2}ms | +1f {stepPastMs:F2}ms | +2f {nextFrameMs:F2}ms | drift {maxDeg:F4}deg | ckpt {ckptCount}");
        director.Stop();
        actor.ClearPhysicsCache();
        MmdCharacterAnimator.PendingPhysicsCleanup().GetAwaiter().GetResult();
    }

    // 2. Partial invalidation after 12s (extend clip 12s -> 15s, seek 12.05s)
    string partialDir = Path.Combine(cacheRoot, "partial");
    cacheProp.SetValue(actor, partialDir);
    clip.duration = 12;
    director.RebuildGraph();
    Seek(718.5 / 60); // Last full chunk, before Timeline drops clip weight at its end.
    director.Stop();
    MmdCharacterAnimator.PendingPhysicsCleanup().GetAwaiter().GetResult();

    clip.duration = 15;
    director.RebuildGraph();
    sw.Restart();
    Seek(12.05);
    double partialMs = sw.Elapsed.TotalMilliseconds;
    log.AppendLine($"Partial inv 12->15s @12.05s: {partialMs:F2}ms");
    director.Stop();
    actor.ClearPhysicsCache();
    MmdCharacterAnimator.PendingPhysicsCleanup().GetAwaiter().GetResult();

    // 3. PERF-01: Parallel bake throughput across 3 independent characters while main thread ticks live physics.
    clip.duration = 6;
    var tick = (Func<double, bool, bool>)typeof(MmdCharacterAnimator).GetMethod("TickPhysics", flags)
        .CreateDelegate(typeof(Func<double, bool, bool>), actor);
    var bakers = new System.Collections.Generic.List<(GameObject go, MmdCharacterAnimator a, PlayableDirector d)>();
    for (int i = 0; i < 3; i++)
    {
        var go = (GameObject)Object.Instantiate(prefab, scene);
        var a = go.GetComponent<MmdCharacterAnimator>();
        a.applyPhysics = true;
        a.physicsMode = MmdPhysicsMode.Cached;
        a.physicsDiskCache = true;
        a.physicsBackgroundPrecompute = a.physicsSeekPreview = false;
        a.physicsLookAhead = 0;
        cacheProp.SetValue(a, Path.Combine(cacheRoot, $"bake_{i}"));
        var d = go.AddComponent<PlayableDirector>();
        d.playableAsset = timeline;
        d.timeUpdateMode = DirectorUpdateMode.Manual;
        d.SetGenericBinding(track, a);
        d.time = 0;
        d.Evaluate();
        bakers.Add((go, a, d));
    }
    sw.Restart();
    foreach (var b in bakers) b.a.BakePhysics();
    var liveTimes = new System.Collections.Generic.List<double>();
    var tickSw = new System.Diagnostics.Stopwatch();
    while (bakers.Any(b => b.a.PhysicsBaking || b.a.PhysicsDiskCacheProgress < 1f))
    {
        if (sw.Elapsed.TotalSeconds > 45) throw new TimeoutException("Parallel bake exceeded 45 seconds");
        foreach (var b in bakers)
            Check(b.a.PhysicsError == null && b.a.PhysicsDiskCacheError == null,
                b.a.PhysicsError ?? b.a.PhysicsDiskCacheError);
        tickSw.Restart();
        tick(1d / 60, false);
        Check(actor.PhysicsError == null, actor.PhysicsError);
        liveTimes.Add(tickSw.Elapsed.TotalMilliseconds);
        System.Threading.Thread.Sleep(5);
    }
    double bakeWallMs = sw.Elapsed.TotalMilliseconds;
    liveTimes.Sort();
    double p50 = liveTimes.Count > 0 ? liveTimes[liveTimes.Count / 2] : 0;
    double p95 = liveTimes.Count > 0 ? liveTimes[(int)(liveTimes.Count * .95)] : 0;
    log.AppendLine($"3x6s bakes: wall {bakeWallMs:F1}ms | live p50 {p50:F3}ms p95 {p95:F3}ms (n={liveTimes.Count})");
    foreach (var b in bakers) { b.d.Stop(); Object.DestroyImmediate(b.go); }

    return log.ToString();
}
finally
{
    if (root) Object.DestroyImmediate(root);
    EditorSceneManager.ClosePreviewScene(scene);
    Object.DestroyImmediate(timeline);
    MmdCharacterAnimator.PendingPhysicsCleanup().GetAwaiter().GetResult();
    if (Directory.Exists(cacheRoot)) Directory.Delete(cacheRoot, true);
}
