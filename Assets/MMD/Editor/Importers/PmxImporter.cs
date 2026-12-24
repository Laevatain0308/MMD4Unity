using UnityEngine.Scripting.APIUpdating;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.Rendering;
using MMD.Runtime.Assets;
using MMD.Editor.Readers;
using MMD.Editor.Naming;

namespace MMD.Editor.Importers
{
    [MovedFrom("MMD.Editor")]
    [ScriptedImporter(5, "pmx")]
    public sealed class PmxImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
            foreach (var path in NameConversion.Files) ctx.DependsOnSourceAsset(path);
            var p = MmdReader.Parse<PmxAsset>(File.ReadAllBytes(ctx.assetPath));
            var warnings = new List<string>(p.warnings);
            ctx.AddObjectToAsset("data", p);
            Object main = p;
            if (p.textures != null)
            {
                p.resolvedTextures = new Texture2D[p.textures.Length];
                for (int i=0; i<p.textures.Length; i++)
                {
                    p.resolvedTextures[i] = Resolve(ctx, p.textures[i]);
                    if (!p.resolvedTextures[i]) warnings.Add($"Unresolved texture [{i}] {p.textures[i]}");
                }
            }
            if (p.materials != null && p.vertices.Length > 0)
            {
                try { main = Preview(ctx, p); }
                catch (System.Exception e) { warnings.Add($"Preview unavailable: {e.Message}"); }
            }
            p.warnings = warnings.ToArray();
            foreach (string warning in warnings) ctx.LogImportWarning(warning);
            ctx.SetMainObject(main);
        }

        static Texture2D Resolve(AssetImportContext ctx, string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            path = path.Replace('\\','/');
            if (Path.IsPathRooted(path) || path.Contains(':') || path.Contains('\0')) return null;
            string full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ctx.assetPath), path)).Replace('\\','/');
            if (!full.StartsWith(Application.dataPath + "/", System.StringComparison.Ordinal)) return null;
            string relative = "Assets" + full.Substring(Application.dataPath.Length);
            if (relative == ctx.assetPath) return null;
            ctx.DependsOnSourceAsset(relative);
            return AssetDatabase.LoadAssetAtPath<Texture2D>(relative);
        }

        static GameObject Preview(AssetImportContext ctx, PmxAsset p)
        {
            long total=0;
            foreach (var s in p.materials)
            {
                if (s.indexCount<0 || s.indexCount%3!=0) throw new InvalidDataException("Invalid triangle range");
                total+=s.indexCount;
            }
            if (total!=p.indices.Length) throw new InvalidDataException("Material ranges do not cover faces");
            foreach (int i in p.indices)
                if ((uint)i>=p.vertices.Length) throw new InvalidDataException($"Invalid vertex {i}");

            var shader=Shader.Find("Universal Render Pipeline/Unlit");
            if (!shader) throw new InvalidDataException("URP Unlit shader missing");
            var mesh = new Mesh { name="Rest pose", indexFormat=IndexFormat.UInt32 };
            ctx.AddObjectToAsset("mesh", mesh);
            var positions = new Vector3[p.vertices.Length];
            var normals = new Vector3[positions.Length];
            var uv = new Vector2[positions.Length];
            for (int i=0; i<positions.Length; i++)
            {
                var v=p.vertices[i];
                positions[i]=v.position;
                normals[i]=v.normal;
                uv[i]=new Vector2(v.uv.x, 1-v.uv.y);
            }
            mesh.vertices=positions;
            mesh.normals=normals;
            mesh.uv=uv;
            mesh.subMeshCount=p.materials.Length;
            var materials=new Material[p.materials.Length];
            int start=0;
            for (int i=0; i<materials.Length; i++)
            {
                var s=p.materials[i];
                mesh.SetTriangles(p.indices,start,s.indexCount,i,false);
                start+=s.indexCount;
                var mat=new Material(shader) { name=$"{i:D3} {s.names.local}" };
                ctx.AddObjectToAsset($"surface{i}",mat);
                mat.SetColor("_BaseColor",s.diffuse);
                if ((uint)s.texture<p.resolvedTextures.Length) mat.SetTexture("_BaseMap",p.resolvedTextures[s.texture]);
                mat.SetFloat("_Cull",(s.flags & 1)!=0 ? 0 : 2);
                mat.SetFloat("_AlphaClip",1);
                mat.SetFloat("_Cutoff",0.1f);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.renderQueue=(int)RenderQueue.AlphaTest;
                materials[i]=mat;
            }
            mesh.RecalculateBounds();
            var root=new GameObject(Path.GetFileNameWithoutExtension(ctx.assetPath));
            root.AddComponent<MeshFilter>().sharedMesh=mesh;
            root.AddComponent<MeshRenderer>().sharedMaterials=materials;
            ctx.AddObjectToAsset("preview",root);
            p.name="PMX Data";
            return root;
        }
    }
}
