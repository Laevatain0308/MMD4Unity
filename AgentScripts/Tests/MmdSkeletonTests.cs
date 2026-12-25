using System;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using UnityEngine.SceneManagement;
using MMD.Runtime.Animation;
using MMD.Runtime.Assets;
using Object = UnityEngine.Object;

namespace MMD.Tests
{
    public static class MmdSkeletonTests
    {
        static void Near(Vector3 actual, Vector3 expected, string name, float tolerance = .0001f)
        {
            if (!((actual - expected).magnitude < tolerance))
                throw new Exception($"{name}: {actual:F6} expected {expected:F6}");
        }
        static void Near(Quaternion actual, Quaternion expected, string name)
        {
            Near(actual * Vector3.right, expected * Vector3.right, name);
            Near(actual * Vector3.up, expected * Vector3.up, name);
        }
        static Quaternion Z(float a) => Quaternion.AngleAxis(a, Vector3.forward);
        static Vector4 V(Quaternion q) => new(q.x, q.y, q.z, q.w);
        public static string All()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var p = ScriptableObject.CreateInstance<PmxAsset>();
            var v = ScriptableObject.CreateInstance<VmdAsset>();
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            try
            {
                var root = new GameObject("Skeleton test");
                SceneManager.MoveGameObjectToScene(root, scene);
                var actor = root.AddComponent<MmdAnimator>();
                var director = root.AddComponent<PlayableDirector>();
                const int n = 24;
                var t = new Transform[n];
                var b = p.bones = new PmxAsset.Bone[n];
                p.boneNames = new string[n];
                v.boneTracks = new VmdAsset.Track[n];
                v.bones = new VmdAsset.BoneKey[n];
                for (int i = 0; i < n; i++)
                {
                    string name = p.boneNames[i] = "joint" + i;
                    b[i] = new PmxAsset.Bone { parent = -1, inheritParent = -1, target = -1, names = new() { local = name } };
                    t[i] = new GameObject(name).transform;
                    t[i].SetParent(root.transform, false);
                    v.boneTracks[i] = new VmdAsset.Track { name = name, indices = new[] { i } };
                    v.bones[i].rotation = V(Quaternion.identity);
                }
                void Child(int i, int parent, Vector3 pos)
                {
                    b[i].parent = parent;
                    b[i].position = pos;
                    t[i].SetParent(t[parent], false);
                    t[i].localPosition = pos - b[parent].position;
                }
                void Grant(int i, int source, float w, int flags)
                {
                    b[i].flags = (ushort)flags;
                    b[i].inheritParent = source;
                    b[i].inheritWeight = w;
                }
                void IK(int i, int target, Vector3 goal, params PmxAsset.Link[] links)
                {
                    b[i].flags = 32;
                    b[i].target = target;
                    b[i].position = t[i].localPosition = goal;
                    b[i].iterations = 128;
                    b[i].angleLimit = Mathf.PI;
                    b[i].links = links;
                }
                var x = Vector3.right;
                var y = Vector3.up;
                var z = Vector3.forward;
                v.bones[0].rotation = V(Z(90));
                v.bones[0].translation = 2 * x;
                Child(1, 0, x);
                v.bones[1].rotation = V(Z(40));
                v.bones[1].translation = x;
                Grant(2, 1, -.6f, 0x300);
                Grant(3, 1, .5f, 0x380);
                Grant(4, 2, .5f, 0x1300);
                v.bones[2].rotation = V(Z(10));
                b[2].layer = 2;
                b[4].layer = 0;
                Child(6, 5, x);
                IK(7, 6, Z(135) * x, new PmxAsset.Link { bone = 5, limited = 1, upper = z * 2.8f });
                Grant(8, 5, .5f, 0x100);
                Child(10, 9, x);
                Child(11, 10, 2 * x);
                IK(12, 11, 1.5f * x, new PmxAsset.Link { bone = 10, limited = 1, lower = -z * 2.8f }, new PmxAsset.Link { bone = 9 });
                Child(14, 13, x);
                IK(15, 14, y, new PmxAsset.Link { bone = 13, limited = 1, lower = new Vector3(-.3f, -.1f, 0), upper = new Vector3(.3f, .1f, .5f) });
                b[16].flags = 0x400;
                b[16].fixedAxis = x;
                v.bones[16].rotation = V(Z(40) * Quaternion.AngleAxis(20, x));
                Child(17, 0, x);
                b[17].flags = 0x2000;
                b[17].externalKey = 22;
                v.bones[18].rotation = V(Z(35));
                Grant(19, 18, 1, 0x300);
                Child(21, 20, x);
                IK(22, 21, y, new PmxAsset.Link { bone = 20 });
                b[22].angleLimit = .25f;
                b[22].iterations = 1;
                Grant(23, 1, 1.5f, 0x100);
                p.morphNames = new[] { "shape" };
                var morphQ = Quaternion.AngleAxis(50, x);
                p.morphs = new[] { new PmxAsset.Morph { type = 2, offsets = new[] { new PmxAsset.Offset { index = 18, translation = y, rotation = V(morphQ) } } } };
                v.morphTracks = new[] { new VmdAsset.Track { name = "shape", indices = new[] { 0 } } };
                v.morphs = new[] { new VmdAsset.MorphKey { weight = 1 } };
                v.visibilityOrder = new[] { 0, 1 };
                v.visibility = new[]{
                    new VmdAsset.VisibilityKey{frame=60,visible=1,ik=new[]{new VmdAsset.Switch{enabled=0}}},
                    new VmdAsset.VisibilityKey{frame=90,visible=1,ik=new[]{new VmdAsset.Switch{enabled=1}}}
                };
                v.ikTracks = new[] { new VmdAsset.Track { name = p.boneNames[7], indices = new[] { 0, 1 }, switchIndices = new[] { 0, 0 } } };
                actor.Initialize(p, t);
                actor.SetExternalParentDelta(22, new Pose(z, Z(90)));
                var track = timeline.CreateTrack<MmdTrack>();
                var clip = track.CreateClip<MmdClip>();
                ((MmdClip)clip.asset).motion = v;
                clip.duration = 10;
                director.playableAsset = timeline;
                director.timeUpdateMode = DirectorUpdateMode.Manual;
                director.SetGenericBinding(track, actor);
                void Seek(double time)
                {
                    director.time = time;
                    director.Evaluate();
                }
                Seek(1);
                Near(t[1].position, 2 * x + 2 * y, "FK");
                Near(t[1].rotation, Z(130), "FK rotation");
                Near(t[2].rotation, Z(-14), "negative grant");
                Near(t[2].position, -.6f * x, "translation grant");
                Near(t[3].position, .5f * x + y, "local grant");
                Near(t[3].rotation, Z(65), "local rotation");
                Near(t[4].rotation, Z(-7), "post phase grant");
                Near(t[4].position, -.3f * x, "post phase offset");
                Near(t[6].position, b[7].position, "135 degree hinge");
                Near(t[8].rotation, Z(67.5f), "IK to grant");
                Near(t[11].position, b[12].position, "straight knee", .001f);
                Near(t[13].rotation, Z(.5f * Mathf.Rad2Deg), "multi-axis limit");
                Near(t[16].rotation, Quaternion.AngleAxis(20, x), "fixed axis");
                Near(t[17].position, z - x + 2 * y, "external parent");
                Near(t[19].rotation, morphQ * Z(35), "morph to grant");
                Near(t[19].position, y, "morph translation");
                Near(t[20].rotation, Z(.25f * Mathf.Rad2Deg), "iteration limit");
                Near(t[23].rotation, Z(60), "extrapolation");
                Seek(2);
                Near(t[6].position, x, "individual switch off");
                Near(t[8].rotation, Quaternion.identity, "no stale grant from disabled IK");
                Near(t[11].position, b[12].position, "other IK remains active", .001f);
                Seek(3);
                Near(t[6].position, b[7].position, "individual switch on");
                actor.applyIK = false;
                actor.applyGrants = false;
                actor.ClearExternalParentDelta(22);
                Seek(5);
                Near(t[6].position, x, "IK off");
                Near(t[2].rotation, Z(10), "grant off");
                Near(t[17].position, 2 * x + y, "external off");
                actor.applyIK = actor.applyGrants = true;
                Seek(1);
                Near(t[8].rotation, Z(67.5f), "seek correction");
                Near(t[4].rotation, Z(-7), "seek grant");
                director.Stop();
                Near(t[6].position, x, "stop");
                return "FK, negative/local/chained/post grants, hinge, straight knee, multi-axis, fixed, external, morph, step, seek passed";
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                Object.DestroyImmediate(timeline);
                Object.DestroyImmediate(v);
                Object.DestroyImmediate(p);
            }
        }
    }
}
