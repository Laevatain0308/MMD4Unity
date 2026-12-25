using System;
using System.IO;
using System.Linq;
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
    public static class MmdBulletTests
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }

        // Optional reference is the standalone 2.75 trace from the A/B trial.
        sealed class Reference : IMmdPhysicsStage
        {
            public PmxAsset model;
            public string path;
            public void Reset() { }
            public void Evaluate(double time, Pose[] animated, Pose[] solved, byte[] modes)
            {
                using var reader = new BinaryReader(File.OpenRead(path));
                reader.BaseStream.Position = (long)Math.Round(time * 60) * model.rigidBodies.Length * 28;
                foreach (var r in model.rigidBodies)
                {
                    var p = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    var q = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    if (r.mode == 0 || r.bone < 0) continue;
                    q *= Quaternion.Inverse(Quaternion.Euler(r.rotation * Mathf.Rad2Deg));
                    solved[r.bone] = new Pose(p - q * (r.position - model.bones[r.bone].position), q);
                    modes[r.bone] = r.mode;
                }
            }
        }

        public static string All()
        {
            var models = AssetDatabase.FindAssets("t:PmxAsset", new[] {"Assets/MMDLocal"});
            var motions = AssetDatabase.FindAssets("t:VmdAsset", new[] {"Assets/MMDLocal"});
            Check(models.Length > 0 && motions.Length >= 2, "Need local fixtures");
            return string.Join("\n", from p in models from v in motions select Pair(p, v, motions.First(x => x != v)));
        }

        static string Pair(string pmx, string vmd, string other)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            try
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(pmx));
                VmdAsset Motion(string id) => AssetDatabase.LoadAssetAtPath<VmdAsset>(AssetDatabase.GUIDToAssetPath(id));
                var actor = ((GameObject)Object.Instantiate(prefab, scene)).GetComponent<MmdAnimator>();
                var director = actor.gameObject.AddComponent<PlayableDirector>();
                var track = timeline.CreateTrack<MmdTrack>();
                var a = track.CreateClip<MmdClip>();
                var clip = (MmdClip)a.asset;
                clip.motion = Motion(vmd);
                a.duration = 21;
                director.playableAsset = timeline;
                director.timeUpdateMode = DirectorUpdateMode.Manual;
                director.SetGenericBinding(track, actor);
                Pose[] Snapshot() => actor.Bones.Select(t => new Pose(t.localPosition, t.localRotation)).ToArray();
                float Diff(Pose[] expected)
                {
                    float max = 0;
                    for (int i = 0; i < expected.Length; i++)
                    {
                        var t = actor.Bones[i];
                        var q = t.localRotation * Quaternion.Inverse(expected[i].rotation);
                        max = Mathf.Max(max, Vector3.Distance(t.localPosition, expected[i].position));
                        max = Mathf.Max(max, new Vector3(q.x,q.y,q.z).magnitude);
                    }
                    return max;
                }
                var rest = Snapshot();
                void Seek(double seconds, bool wait = true)
                {
                    director.time = seconds;
                    director.Evaluate();
                    Check(actor.PhysicsError == null, actor.PhysicsError);
                    if (wait) Check(actor.CompletePhysics() && !actor.PhysicsPending, "Incomplete "+actor.PhysicsError);
                }

                Check(actor.applyPhysics, "Default off");
                Seek(0);
                var timer = System.Diagnostics.Stopwatch.StartNew();
                Seek(10, false);
                double cold = timer.Elapsed.TotalMilliseconds;
                Check(actor.PhysicsPending, "Seek blocked or missing worker");
                Check(actor.CompletePhysics(), actor.PhysicsError);
                var original = Snapshot();
                int gen = actor.PhysicsGeneration;
                timer.Restart();
                Seek(3); Seek(8.007); Seek(10);
                double cached = timer.Elapsed.TotalMilliseconds;
                Check(gen == actor.PhysicsGeneration && Diff(original) < .00001f, "Cache miss or unstable replay");
                actor.applyPhysics = false;
                Seek(10);
                Check(Diff(original) > .01f && actor.PhysicsCacheBytes == 0, "No change or cache survived disable");
                actor.applyPhysics = true;
                string path = $"Temp/MmdPhysics/{pmx}-{vmd}.bullet";
                string comparison = "no independent trace";
                if (File.Exists(path))
                {
                    actor.PhysicsStage = new Reference{model=actor.Model,path=path};
                    Seek(10);
                    float error = Diff(original);
                    comparison = "reference error "+error;
                    Check(error < .0001f, comparison);
                    actor.PhysicsStage = null;
                }

                actor.physicsCacheMiB = 1;
                Seek(.5);
                var early = Snapshot();
                Seek(4);
                Check(actor.PhysicsCacheBytes <= 1048576 && actor.PhysicsCacheBytes > 900000, "Budget");
                Seek(.5);
                Check(Diff(early) < .00001f, "Evicted replay");
                Seek(19, false);
                director.Stop();
                Check(actor.PhysicsCacheBytes == 0 && !actor.PhysicsPending && Diff(rest) < .00001f, "Stop");

                a.duration = 4;
                a.clipIn = 1;
                a.timeScale = 2;
                var b = track.CreateClip<MmdClip>();
                ((MmdClip)b.asset).motion = Motion(other);
                b.start = 2;
                b.duration = 4;
                a.blendOutDuration = b.blendInDuration = 2;
                director.RebuildGraph();
                actor.physicsCacheMiB = 16;
                Seek(3);
                var blend = Snapshot();
                gen = actor.PhysicsGeneration;
                Seek(1); Seek(3);
                Check(gen == actor.PhysicsGeneration && Diff(blend) < .00001f, "Blend replay");
                a.clipIn += .2;
                Seek(3);
                Check(actor.PhysicsGeneration > gen && Diff(blend) > .001f, "Trim edit");
                gen = actor.PhysicsGeneration;
                a.timeScale = 1;
                Seek(2.5);
                Check(actor.PhysicsGeneration > gen, "Speed edit");
                gen = actor.PhysicsGeneration;
                clip.motion = Motion(other);
                Seek(2);
                Check(actor.PhysicsGeneration > gen, "Replacement");
                gen = actor.PhysicsGeneration;
                a.mixOutCurve = AnimationCurve.Linear(0,1,1,0);
                Seek(3);
                Check(actor.PhysicsGeneration > gen, "Curve edit");
                gen = actor.PhysicsGeneration;
                actor.applyIK = false;
                Seek(3);
                Check(actor.PhysicsGeneration > gen, "Rig options");
                director.Stop();
                b.start = 9;
                a.blendOutDuration = b.blendInDuration = 0;
                director.RebuildGraph();
                Seek(1);
                gen = actor.PhysicsGeneration;
                Seek(9.25);
                Check(actor.PhysicsGeneration > gen && actor.PhysicsCacheBytes < 1500000, "Gap seek");
                Seek(7);
                Check(!actor.PhysicsPending && actor.PhysicsCacheBytes == 0 && Diff(rest) < .00001f, "Gap restore");
                return $"{prefab.name} {Motion(vmd).name} {comparison}, cold request {cold:F2}ms, 3 hits {cached:F2}ms";
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                Object.DestroyImmediate(timeline);
            }
        }
    }
}
