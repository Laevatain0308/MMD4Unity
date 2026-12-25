// unity command script run --file AgentScripts/Tests/MmdGpuTests.cs --entry MMD.Tests.MmdGpuTests.All
using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using MMD.Runtime.Animation;
using MMD.Runtime.Assets;
using Object = UnityEngine.Object;

namespace MMD.Tests
{
    public static class MmdGpuTests
    {
        static void Check(bool ok, string name)
        {
            if (!ok)
                throw new Exception(name);
        }

        static T[] Read<T>(GraphicsBuffer buffer) where T : struct
        {
            using (buffer)
            {
                var req = AsyncGPUReadback.Request(buffer);
                req.WaitForCompletion();
                Check(!req.hasError, "readback");
                return req.GetData<T>().ToArray();
            }
        }

        public static string All()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var root = EditorUtility.CreateGameObjectWithHideFlags("GPU skin test", HideFlags.HideAndDontSave);
            SceneManager.MoveGameObjectToScene(root, scene);
            var p = ScriptableObject.CreateInstance<PmxAsset>();
            var m = new Mesh();
            var snapshot = new Mesh();
            var rt = RenderTexture.GetTemporary(32, 32, 24);
            var old = RenderTexture.active;
            try
            {
                p.vertexCount = 5;
                p.deform = new byte[] { 0, 1, 2, 3, 4 };
                p.sdef = new[] { new PmxAsset.Sdef { vertex = 3, a = 0, b = 1, weight = .5f, c = Vector3.right, r0 = Vector3.right, r1 = Vector3.left } };
                p.bones = new PmxAsset.Bone[4];
                p.materials = new PmxAsset.Surface[1];
                p.morphs = new[] { new PmxAsset.Morph { type = 1, deltas = new[] { new PmxAsset.Delta { index = 4, translation = Vector3.up } } } };
                p.extraUVCount = 1;
                var bones = new Transform[4];
                for (int i = 0; i < bones.Length; i++)
                {
                    bones[i] = new GameObject().transform;
                    bones[i].SetParent(root.transform, false);
                    if (i % 2 == 1)
                        bones[i].SetLocalPositionAndRotation(Vector3.right * 2, Quaternion.AngleAxis(90, Vector3.forward));
                }
                m.vertices = Enumerable.Repeat(Vector3.right * 2, 5).ToArray();
                m.normals = Enumerable.Repeat(Vector3.right, 5).ToArray();
                m.uv = new Vector2[5];
                m.SetUVs(1, Enumerable.Repeat(Vector4.one, 5).ToArray());
                m.triangles = new[] { 0, 1, 2, 2, 3, 4 };
                m.bindposes = Enumerable.Repeat(Matrix4x4.identity, 4).ToArray();
                var two = new BoneWeight { weight0 = .5f, weight1 = .5f, boneIndex1 = 1 };
                var four = new BoneWeight { weight0 = .25f, weight1 = .25f, weight2 = .25f, weight3 = .25f, boneIndex1 = 1, boneIndex2 = 2, boneIndex3 = 3 };
                m.boneWeights = new[] { new BoneWeight { weight0 = 1, boneIndex0 = 1 }, two, four, two, four };
                root.AddComponent<MmdAnimator>().Initialize(p, bones);
                var r = root.AddComponent<MmdSkinnedMeshRenderer>();
                r.Initialize(m, Array.Empty<Material>(), AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/MMD/Runtime/Animation/MmdSkinning.compute"));
                r.localBounds = new Bounds(Vector3.zero, Vector3.one * 20);
                var cam = root.AddComponent<Camera>();
                cam.scene = scene;
                cam.enabled = false;
                cam.targetTexture = rt;
                r.updateWhenOffscreen = true;
                r.quality = SkinQuality.Bone4;
                cam.Render();
                var pn = Read<Vector3>(r.GetVertexBuffer());
                var diagonal = new Vector3(1, 1, 0).normalized;
                var expected = new[]{new Vector3(2,2,0),new Vector3(2,1,0),new Vector3(2,1,0),
                    new Vector3(1.75f,.25f,0)+diagonal,new Vector3(1+Mathf.Sqrt(2),1,0)};
                for (int i = 0; i < 5; i++)
                    Check(Vector3.Distance(pn[2 * i], expected[i]) < .0001f, "GPU mode " + i + " " + pn[2 * i]);
                r.quality = SkinQuality.Bone1;
                cam.Render();
                var one = Read<Vector3>(r.GetVertexBuffer());
                Check(Vector3.Distance(one[8], expected[4]) < .0001f && Vector3.Distance(one[6], expected[3]) < .0001f, "quality must preserve special modes");
                Check(Vector3.Distance(one[2], pn[2]) > .1f, "BDEF quality");
                r.SetBlendShapeWeight(0, 50);
                cam.Render();
                r.BakeMesh(snapshot);
                var morph = Read<Vector3>(r.GetVertexBuffer());
                Check(Vector3.Distance(morph[8], snapshot.vertices[4]) < .0001f && Vector3.Distance(morph[8], pn[8]) > .4f, "morph before QDEF");
                var uv = Read<float>(r.GetUVBuffer());
                Check(uv[2] == 1 && uv[5] == 1, "extra UV");
                r.bones = Enumerable.Repeat(bones[0], 4).ToArray();
                cam.Render();
                Check(Vector3.Distance(Read<Vector3>(r.GetVertexBuffer())[0], Vector3.right * 2) < .0001f, "rebind");
                r.bones = null;
                var alternate = Object.Instantiate(m);
                try
                {
                    r.sharedMesh = alternate;
                    cam.Render();
                    Check(r.sharedMesh == alternate && r.GetBlendShapeWeight(0) == 50, "compatible mesh replacement");
                    r.sharedMesh = m;
                }
                finally { Object.DestroyImmediate(alternate); }
                var group = root.AddComponent<LODGroup>();
                group.SetLODs(new[] { new LOD(.1f, Array.Empty<Renderer>()) });
                group.size = 10;
                cam.orthographic = true;
                cam.orthographicSize = 5;
                r.lodGroup = group;
                r.lodIndex = 1;
                r.updateWhenOffscreen = false;
                int prior = r.skinningDispatches;
                cam.Render();
                Check(r.skinningDispatches == prior, "LOD rejection");
                r.lodIndex = 0;
                cam.Render();
                Check(r.skinningDispatches == prior + 1, "LOD selection");
                r.forceCPU = true;
                cam.Render();
                Check(!r.gpuSkinning && r.currentMesh.vertexCount == 5, "CPU fallback");
                r.forceCPU = false;
                root.transform.localScale = Vector3.one * 2;
                r.BakeMesh(snapshot, true);
                Check(Vector3.Distance(snapshot.vertices[0], expected[0] * 2) < .0001f, "BakeMesh scale");
                cam.targetTexture = null;
                return "GPU BDEF1/2/4, SDEF, QDEF, quality, UV, morph order, rebinding, scaled snapshot passed";
            }
            finally
            {
                RenderTexture.active = old;
                Object.DestroyImmediate(root);
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(m);
                Object.DestroyImmediate(snapshot);
                Object.DestroyImmediate(p);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }
    }
}
