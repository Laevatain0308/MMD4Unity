using System.Linq;
using MMD.Editor;
using MMD.Editor.Naming;
using MMD.Runtime.Animation;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace MMD.Tests
{
    public sealed class PackageTests
    {
        [Test]
        public void PackageResourcesResolveInTheAssetDatabase()
        {
            string PathOf(string relative) => MmdPluginPaths.AssetPath("../../Runtime/" + relative);
            var camera = AssetDatabase.LoadAssetAtPath<GameObject>(PathOf("Prefabs/MMD Camera.prefab"));
            Assert.IsNotNull(camera);
            Assert.IsNotNull(camera.GetComponentInChildren<MmdCameraAnimator>(true));
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<ComputeShader>(PathOf("Animation/Skinning/MmdSkinning.compute")));
            foreach (string shader in new[] { "Classic", "StylizedToon", "Lit", "Unlit" })
                Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<Shader>(PathOf($"Rendering/Shaders/Mmd{shader}.shader")));
            for (int i = 0; i <= 10; i++)
                Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<Texture2D>(PathOf($"Rendering/Textures/Toons/toon{i:D2}.png")));
            Assert.AreEqual(3, NameConversion.Files.Count());
            Assert.IsNotEmpty(new NameConversion().Convert("骨骼"));
        }
    }
}
