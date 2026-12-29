using System;
using NUnit.Framework;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using MMD.Runtime.Animation;
using MMD.Runtime.Assets;
using Object = UnityEngine.Object;

namespace MMD.Tests
{
    public sealed class CheckpointTests
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        string temp;
        UnityEngine.SceneManagement.Scene scene;
        TimelineAsset timeline;
        PmxAsset model;
        VmdAsset motion;
        MmdCharacterAnimator actor;
        PlayableDirector director;
        TimelineClip clip;
        Transform bob;
        MmdPhysicsSession Session => (MmdPhysicsSession)typeof(MmdCharacterAnimator)
            .GetField("session", Private).GetValue(actor);

        [SetUp]
        public void SetUp()
        {
            if (Application.platform != RuntimePlatform.OSXEditor && Application.platform != RuntimePlatform.WindowsEditor)
                Assert.Ignore("Requires the bundled Bullet plugin");
            temp = Path.Combine(Path.GetTempPath(), "MmdCheckpoints-" + Guid.NewGuid().ToString("N"));
            scene = EditorSceneManager.NewPreviewScene();
            timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            model = ScriptableObject.CreateInstance<PmxAsset>();
            motion = ScriptableObject.CreateInstance<VmdAsset>();
            GameObject Create(string name)
            {
                var go = new GameObject(name);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
                return go;
            }
            var root = Create("Stage4 Rig");
            var pivot = Create("pivot").transform;
            bob = Create("bob").transform;
            pivot.SetParent(root.transform, false);
            bob.SetParent(pivot, false);
            bob.localPosition = Vector3.down;
            var bones = new[] { pivot, bob };
            model.boneNames = new[] { "pivot", "bob" };
            model.bones = new[]
            {
                new PmxAsset.Bone { parent = -1, inheritParent = -1, target = -1 },
                new PmxAsset.Bone { parent = 0, position = Vector3.down, inheritParent = -1, target = -1 }
            };
            model.morphNames = Array.Empty<string>();
            model.morphs = Array.Empty<PmxAsset.Morph>();
            model.rigidBodies = new[]
            {
                new PmxAsset.Rigid { bone = 0, mode = 0, shape = 0, size = Vector3.one * .2f, group = 0, mask = 0xffff },
                new PmxAsset.Rigid
                {
                    bone = 1, mode = 1, shape = 0, size = Vector3.one * .2f, position = Vector3.down,
                    mass = 1, linearDamping = .2f, angularDamping = .2f, group = 1, mask = 0xffff
                }
            };
            model.joints = new[]
            {
                new PmxAsset.Joint
                {
                    bodyA = 0, bodyB = 1, position = Vector3.zero,
                    linearLower = Vector3.zero, linearUpper = Vector3.zero,
                    angularLower = new Vector3(-1, -1, -1), angularUpper = new Vector3(1, 1, 1),
                    linearSpring = Vector3.zero, angularSpring = new Vector3(20, 0, 20)
                }
            };
            motion.lastFrame = 300;
            motion.bones = new[]
            {
                new VmdAsset.BoneKey { frame = 0, translation = Vector3.zero, rotation = new Vector4(0, 0, 0, 1) },
                new VmdAsset.BoneKey { frame = 120, translation = Vector3.right * 2, rotation = new Vector4(0, 0, 0, 1) },
                new VmdAsset.BoneKey { frame = 240, translation = Vector3.left * 2, rotation = new Vector4(0, 0, 0, 1) }
            };
            motion.boneTracks = new[] { new VmdAsset.Track { name = "pivot", indices = new[] { 0, 1, 2 } } };
            motion.morphTracks = motion.ikTracks = Array.Empty<VmdAsset.Track>();
            motion.morphs = Array.Empty<VmdAsset.MorphKey>();
            motion.visibility = Array.Empty<VmdAsset.VisibilityKey>();
            motion.visibilityOrder = Array.Empty<int>();
            actor = root.AddComponent<MmdCharacterAnimator>();
            actor.Initialize(model, bones);
            actor.physicsMode = MmdPhysicsMode.Cached;
            actor.physicsDiskCache = true;
            actor.physicsBackgroundPrecompute = actor.physicsSeekPreview = false;
            actor.physicsLookAhead = 0;
            actor.PhysicsCacheRoot = temp;
            director = root.AddComponent<PlayableDirector>();
            var track = timeline.CreateTrack<MmdCharacterTrack>();
            clip = track.CreateClip<MmdClip>();
            ((MmdClip)clip.asset).motion = motion;
            clip.duration = 6;
            director.playableAsset = timeline;
            director.timeUpdateMode = DirectorUpdateMode.Manual;
            director.SetGenericBinding(track, actor);
        }

        [TearDown]
        public void TearDown()
        {
            if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
            foreach (var item in new Object[] { timeline, model, motion }) if (item) Object.DestroyImmediate(item);
            MmdCharacterAnimator.PendingPhysicsCleanup().GetAwaiter().GetResult();
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }

        void Stop()
        {
            director.Stop();
            MmdCharacterAnimator.PendingPhysicsCleanup().GetAwaiter().GetResult();
        }

        Pose Seek(double time)
        {
            director.time = time;
            director.Evaluate();
            Assert.IsTrue(actor.CompletePhysics(), actor.PhysicsError);
            Assert.IsNotNull(Session);
            Assert.IsNull(actor.PhysicsDiskCacheError);
            return new Pose(bob.localPosition, bob.localRotation);
        }

        [TestCase("valid", 239)]
        [TestCase("frame", 119)]
        [TestCase("crc", 119)]
        [TestCase("all", -1)]
        public void ResumeUsesNearestValidBoundary(string damage, int expected)
        {
            actor.PhysicsCacheRoot = Path.Combine(temp, "reference");
            var reference = Seek(4);
            Stop();
            actor.ClearPhysicsCache();
            actor.PhysicsCacheRoot = Path.Combine(temp, "target");
            Seek(238.5 / 60);
            Stop();
            string dir = Directory.GetDirectories(actor.PhysicsCacheRoot).Single();
            string path = Path.Combine(dir, "ckpt_0001.bin");
            var original = File.ReadAllBytes(path);
            var bytes = (byte[])original.Clone();
            if (damage == "frame") bytes[12] ^= 1; // valid payload, wrong frame 238
            if (damage == "crc" || damage == "all") bytes[bytes.Length - 1] ^= 1;
            if (damage == "all") File.Delete(Path.Combine(dir, "ckpt_0000.bin"));
            File.WriteAllBytes(path, bytes);
            Assert.AreEqual(reference, Seek(4));
            Assert.AreEqual(expected, Session.LastRestoredFrame);
            Assert.AreEqual(240 - expected, Session.SimulatedFrames);
            Stop();
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            Assert.IsTrue(File.Exists(Path.Combine(dir, "ckpt_0000.bin")));
        }

        [Test]
        public void ExtendClipPreservesFullCheckpoints()
        {
            Seek(358.5 / 60);
            Stop();
            string old = Directory.GetDirectories(temp).Single();
            clip.duration = 8;
            director.RebuildGraph();
            Seek(6);
            Assert.AreEqual(359, Session.LastRestoredFrame);
            Assert.AreEqual(1, Session.SimulatedFrames);
            var next = Directory.GetDirectories(temp).Single(d => d != old);
            foreach (var file in Directory.GetFiles(old, "ckpt_*.bin"))
                CollectionAssert.AreEqual(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(next, Path.GetFileName(file))));
        }

        [Test]
        public void FollowerTakesOverAnInterruptedBake()
        {
            actor.PhysicsCacheRoot = Path.Combine(temp, "publisher");
            Seek(238.5 / 60);
            var publisher = Session;
            Stop();
            actor.ClearPhysicsCache();
            var source = Directory.GetDirectories(actor.PhysicsCacheRoot).Single();
            actor.PhysicsCacheRoot = Path.Combine(temp, "follower");
            Seek(1);
            Assert.IsTrue(SpinWait.SpinUntil(() => !actor.PhysicsDiskCacheBusy, 5000));
            var follower = Session;
            var dir = Directory.GetDirectories(actor.PhysicsCacheRoot).Single();
            Assert.IsNull(MmdPhysicsScheduler.Claim(dir, publisher));
            try
            {
                actor.BakePhysics();
                var wait = typeof(MmdPhysicsSession).GetField("wakeFollower", Private);
                Assert.IsTrue(SpinWait.SpinUntil(() => wait.GetValue(follower) != null, 5000));
                foreach (var file in Directory.GetFiles(source, "*.bin"))
                    File.Copy(file, Path.Combine(dir, Path.GetFileName(file)), true);
            }
            finally { MmdPhysicsScheduler.Notify(dir, publisher, true); }
            Assert.IsTrue(SpinWait.SpinUntil(() => !actor.PhysicsDiskCacheBusy, 5000));
            Assert.AreEqual(1f, actor.PhysicsDiskCacheProgress);
            Assert.AreEqual(239, follower.LastRestoredFrame);
            Assert.AreEqual(61 + 121, follower.SimulatedFrames);
        }

        [Test]
        public void IndependentWorldsAgreeUnderConcurrentLoad()
        {
            var worlds = Enumerable.Range(0, 4).Select(_ => new MmdBullet(model)).ToArray();
            try
            {
                var tasks = worlds.Select(world => System.Threading.Tasks.Task.Run(() =>
                {
                    var targets = new[] { Pose.identity, new Pose(Vector3.down, Quaternion.identity) };
                    world.LiveTargets(targets, Pose.identity, true);
                    var poses = new Pose[240];
                    for (int i = 0; i < poses.Length; i++)
                    {
                        targets[0] = new Pose(Vector3.right * Mathf.Sin(i * .1f), Quaternion.identity);
                        world.LiveTargets(targets, Pose.identity, false);
                        world.Step(null);
                        poses[i] = world.Result[1];
                    }
                    return poses;
                })).ToArray();
                System.Threading.Tasks.Task.WaitAll(tasks);
                foreach (var task in tasks.Skip(1))
                    CollectionAssert.AreEqual(tasks[0].Result, task.Result);
            }
            finally { foreach (var world in worlds) world.Dispose(); }
        }

        [Test]
        public void PersistentContactMatchesContinuousWorld()
        {
            model.joints = Array.Empty<PmxAsset.Joint>();
            model.rigidBodies[0].shape = 1;
            model.rigidBodies[0].size = new Vector3(5, .5f, 5);
            model.rigidBodies[1].position = Vector3.up;
            using var a = new MmdBullet(model);
            using var b = new MmdBullet(model);
            var targets = new[] { Pose.identity, new Pose(Vector3.down, Quaternion.identity) };
            a.LiveTargets(targets, Pose.identity, true);
            for (int i = 0; i < 120; i++) a.Step(null);
            byte[] data = null;
            int n = a.CaptureCheckpoint(ref data);
            Assert.Greater(n, 0);
            Assert.IsTrue(b.LoadCheckpoint(data, n));
            for (int i = 0; i < 300; i++)
            {
                targets[0] = new Pose(Vector3.up * (.02f * Mathf.Sin(i * .1f)), Quaternion.identity);
                a.LiveTargets(targets, Pose.identity, false);
                b.LiveTargets(targets, Pose.identity, false);
                a.Step(null);
                b.Step(null);
                Assert.AreEqual(a.Result[1], b.Result[1], $"Step {i}");
            }
        }
    }
}
