// Optional integration test. Uses all git-ignored fixtures under Assets/MMDLocal.
using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEditor;
using MMD.Runtime.Assets;
using MMD.Editor.Readers;
using MMD.Runtime.Animation;
using Object=UnityEngine.Object;

namespace MMD.Tests
{
    public static class MmdLocalCheck
    {
        static void Require(bool ok,string message)
        {
            if(!ok) throw new InvalidDataException(message);
        }

        // Compare large flat arrays without constructing a giant JSON string.
        static void Same(object a,object b,string path)
        {
            if(a==null && b is Array empty && empty.Length==0) return;
            if(a is Array array && b is Array other)
            {
                Require(array.Length==other.Length,path);
                if(a is byte[] bytes) Require(bytes.SequenceEqual((byte[])b),path);
                else if(a is int[] ids) Require(ids.SequenceEqual((int[])b),path);
                else if(a is PmxAsset.Vertex[] vertices) Require(vertices.SequenceEqual((PmxAsset.Vertex[])b),path);
                else if(a is PmxAsset.Offset[] offsets) Require(offsets.SequenceEqual((PmxAsset.Offset[])b),path);
                else for(int i=0;i<array.Length;i++) Same(array.GetValue(i),other.GetValue(i),path+"["+i+"]");
            }
            else if(a!=null && a.GetType().Namespace==typeof(MmdAsset).Namespace)
            {
                foreach(var f in a.GetType().GetFields())
                {
                    if(f.Name=="resolvedTextures") continue;
                    Same(f.GetValue(a),f.GetValue(b),path+"."+f.Name);
                }
            }
            else Require(Equals(a,b),path+" expected "+a+" got "+b);
        }

        static T Reload<T>(string path) where T:MmdAsset
        {
            var id=GlobalObjectId.GetGlobalObjectIdSlow(AssetDatabase.LoadAssetAtPath<T>(path));
            AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceUpdate|ImportAssetOptions.ForceSynchronousImport);
            Resources.UnloadAsset(AssetDatabase.LoadAssetAtPath<T>(path));
            var data=AssetDatabase.LoadAssetAtPath<T>(path);
            Require(id.Equals(GlobalObjectId.GetGlobalObjectIdSlow(data)),path+" file ID");
            Require(data.source.Length==data.parsedBytes && data.warnings.Length==0,string.Join("/",data.warnings));
            string other=typeof(T)==typeof(PmxAsset)?".vmd":".pmx";
            Require(!AssetDatabase.GetDependencies(path).Any(f=>f.EndsWith(other,StringComparison.OrdinalIgnoreCase)),"cross dependency");
            var parsed=MmdReader.Parse<T>(File.ReadAllBytes(path));
            try { Same(parsed,data,path); }
            finally { Object.DestroyImmediate(parsed); }
            return data;
        }

        public static string All()
        {
            var models=Directory.GetFiles("Assets/MMDLocal","*.pmx",SearchOption.AllDirectories).Select(Reload<PmxAsset>).ToArray();
            var motions=Directory.GetFiles("Assets/MMDLocal","*.vmd",SearchOption.AllDirectories).Select(Reload<VmdAsset>).ToArray();
            Require(models.Length>0 && motions.Length>0,"Missing local PMX or VMD");
            return string.Join("\n",from p in models from v in motions select Pair(p,v));
        }

        static string Pair(PmxAsset p,VmdAsset v)
        {
            var root=AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GetAssetPath(p));
            var mesh=root.GetComponent<MeshFilter>().sharedMesh;
            Require(mesh.vertexCount==p.vertices.Length && mesh.subMeshCount==p.materials.Length &&
                mesh.triangles.SequenceEqual(p.indices),"mesh");
            Require(p.resolvedTextures.Length==p.textures.Length && p.resolvedTextures.All(t=>t),"textures");
            var materials=root.GetComponent<MeshRenderer>().sharedMaterials;
            for(int i=0;i<materials.Length;i++)
            {
                int t=p.materials[i].texture;
                if(t>=0) Require(materials[i].GetTexture("_BaseMap")==p.resolvedTextures[t],"base map "+i);
            }
            var lookup=new MmdTrackLookup(p);
            if(p.title.local.StartsWith("YYB"))
            {
                Require(p.boneNames[6]=="右つま先ＩＫ調" && p.boneNames[8]=="左つま先ＩＫ調","toe repair");
                Require(p.morphNames[69]=="Earphone switch" && p.morphNames[70]=="Earphone switc2" &&
                        p.morphNames[87]=="Headphone light" && p.morphNames[88]=="Headphone ligh2","suffix repair");
            }
            Require(lookup.Morph("ｳｨﾝｸ２右")>=0,"community spelling");
            Require(v.boneTracks.SelectMany(t=>t.indices).OrderBy(i=>i).SequenceEqual(Enumerable.Range(0,v.bones.Length)),"bone coverage");
            Require(v.morphTracks.SelectMany(t=>t.indices).OrderBy(i=>i).SequenceEqual(Enumerable.Range(0,v.morphs.Length)),"morph coverage");
            foreach(var track in v.ikTracks)
                for(int j=0;j<track.indices.Length;j++)
                    Require(v.visibility[track.indices[j]].ik[track.switchIndices[j]].bone==track.name,"IK address");
            string Stats(VmdAsset.Track[] tracks,Func<string,int> find,Func<int,bool> active)
            {
                var matches=tracks.Where(t=>find(t.name)>=0).ToArray();
                return $"{matches.Length}/{tracks.Length} active {matches.Count(t=>t.indices.Any(active))}/{tracks.Count(t=>t.indices.Any(active))}";
            }
            return $"{p.title.local} / {v.model}: bones "+Stats(v.boneTracks,lookup.Bone,i=>
                v.bones[i].translation.sqrMagnitude>1e-10f || ((Vector3)v.bones[i].rotation).sqrMagnitude>1e-10f)
                +" morphs "+Stats(v.morphTracks,lookup.Morph,i=>v.morphs[i].weight!=0)
                +" IK "+Stats(v.ikTracks,lookup.IK,i=>true);
        }
    }
}
