// Run Export to capture solver inputs for an independent solver, or Compare to
// verify the same Timeline against post-solve model-space reference transforms.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using UnityEditor;
using UnityEditor.SceneManagement;
using MMD.Runtime.Animation;
using MMD.Runtime.Assets;
using Object = UnityEngine.Object;

namespace MMD.Tests
{
    public static class MmdPoseComparison
    {
        [Serializable]
        public class Sample
        {
            public int frame;
            public Vector3[] positions, offset, morphOffset;
            public Quaternion[] rotations, rotation, morphRotation;
            public float[] disabled;
        }
        [Serializable]
        public class Data
        {
            public string pmx, vmd;
            public PmxAsset.Bone[] bones;
            [NonSerialized] public Sample[] samples;
        }

        const string Folder = "Temp/MmdPoseComparison";
        public static string Export()
        {
            Directory.CreateDirectory(Folder);
            int count = 0;
            foreach (var p in AssetDatabase.FindAssets("t:PmxAsset", new[] { "Assets/MMDLocal" }))
                foreach (var v in AssetDatabase.FindAssets("t:VmdAsset", new[] { "Assets/MMDLocal" }))
                {
                    var data = new Data
                    {
                        pmx = p,
                        vmd = v,
                        samples = new[] { 0, 1, 15, 30, 60, 90, 150, 240, 360, 600 }
                        .Select(frame => new Sample { frame = frame }).ToArray()
                    };
                    Evaluate(data, true, out _);
                    File.WriteAllLines($"{Folder}/{p}-{v}.jsonl", new[] { JsonUtility.ToJson(data) }.Concat(data.samples.Select(s => JsonUtility.ToJson(s))));
                    count++;
                }
            if (count == 0)
                throw new InvalidDataException("Missing local assets");
            return count + " pairs in " + Folder;
        }

        public static string Compare()
        {
            var files = Directory.GetFiles(Folder, "*.reference.jsonl");
            if (files.Length == 0)
                throw new InvalidDataException("Missing *.reference.jsonl");
            bool failed = false;
            var report = string.Join("\n", files.OrderBy(path => path).Select(path =>
            {
                var lines = File.ReadAllLines(path);
                var data = JsonUtility.FromJson<Data>(lines[0]);
                data.samples = lines.Skip(1).Select(line => JsonUtility.FromJson<Sample>(line)).ToArray();
                string result = Evaluate(data, false, out int failures);
                failed |= failures != 0;
                return Path.GetFileName(path) + " " + result;
            }));
            if (failed)
                throw new InvalidDataException(report);
            return report;
        }

        static string Evaluate(Data data, bool export, out int failures)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            try
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(data.pmx));
                var motion = AssetDatabase.LoadAssetAtPath<VmdAsset>(AssetDatabase.GUIDToAssetPath(data.vmd));
                if (!prefab || !motion || data.samples.Length == 0)
                    throw new InvalidDataException("Unknown pair or empty frames");
                var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                go.GetComponent<MmdSkinnedMeshRenderer>().enabled = false;
                var actor = go.GetComponent<MmdAnimator>();
            actor.applyPhysics = false; // Isolate the pre-physics reference pose.
                var director = go.AddComponent<PlayableDirector>();
                var track = timeline.CreateTrack<MmdTrack>();
                var clip = track.CreateClip<MmdClip>();
                ((MmdClip)clip.asset).motion = motion;
                clip.duration = Math.Max(motion.lastFrame, data.samples.Max(s => s.frame)) / 30.0 + 1;
                director.playableAsset = timeline;
                director.timeUpdateMode = DirectorUpdateMode.Manual;
                director.SetGenericBinding(track, actor);
                data.bones = actor.Model.bones;
                var n = data.bones.Length;
                float maxP = 0, maxQ = 0;
                string worstP = "", worstQ = "";
                failures = 0;
                foreach (var s in data.samples)
                {
                    if (s.frame < 0)
                        throw new InvalidDataException("negative frame");
                    director.time = s.frame / 30.0;
                    director.Evaluate();
                    if (actor.BindingCount != 1)
                        throw new Exception("Inactive motion");
                    if (export)
                    {
                        var pose = typeof(MmdAnimator).GetField("pose", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(actor);
                        foreach (var f in pose.GetType().GetFields())
                            if (f.FieldType.IsArray)
                                typeof(Sample).GetField(f.Name)?.SetValue(s, ((Array)f.GetValue(pose)).Clone());
                        s.positions = new Vector3[n];
                        s.rotations = new Quaternion[n];
                    }
                    if (s.positions.Length != n || s.rotations.Length != n)
                        throw new InvalidDataException("Expected PMX bone order");
                    for (int i = 0; i < n; i++)
                    {
                        var t = actor.Bones[i];
                        var p = go.transform.InverseTransformPoint(t.position);
                        var q = Quaternion.Inverse(go.transform.rotation) * t.rotation;
                        if (export)
                        {
                            s.positions[i] = p;
                            s.rotations[i] = q;
                            continue;
                        }
                        float dp = Vector3.Distance(p, s.positions[i]);
                        var expected = s.rotations[i];
                        if (Mathf.Abs(Quaternion.Dot(expected, expected) - 1) > .001f)
                            throw new InvalidDataException("Non-unit reference");
                        var d = q * Quaternion.Inverse(expected);
                        float dq = 2 * Mathf.Atan2(new Vector3(d.x, d.y, d.z).magnitude, Mathf.Abs(d.w)) * Mathf.Rad2Deg;
                        if (!float.IsFinite(dp) || !float.IsFinite(dq))
                            throw new InvalidDataException("Invalid pose");
                        if (dp > maxP)
                        {
                            maxP = dp;
                            worstP = $"{i} {actor.Model.boneNames[i]} @{s.frame}";
                        }
                        if (dq > maxQ)
                        {
                            maxQ = dq;
                            worstQ = $"{i} {actor.Model.boneNames[i]} @{s.frame}";
                        }
                        if (dp > .001f || dq > .1f)
                            failures++;
                    }
                }
                director.Stop();
                return $"{prefab.name}/{motion.name}: {failures}/{n * data.samples.Length} outside tolerance, max position {maxP} {worstP}, angle {maxQ} {worstQ}";
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                Object.DestroyImmediate(timeline);
            }
        }
    }
}
