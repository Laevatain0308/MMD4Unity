using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using UnityEditor;
using UnityEditor.SceneManagement;
using MMD.Runtime.Animation;
using MMD.Runtime.Assets;
using Object=UnityEngine.Object;

namespace MMD.Tests
{
    // Test fixture only: an immutable 20-second Timeline, sampled before post-physics grants.
    public sealed class MmdPhysicsTrial : IMmdPhysicsStage
    {
        const int Last=1200;
        const string Folder="Temp/MmdPhysics";
        PmxAsset model;
        Pose[] offsets;
        BinaryWriter writer;
        Pose[] cache;
        // Only load the plugin compiled locally for this test run. Inputs are the
        // fixed-step targets exported by the same Timeline, not recorded outputs.
        sealed class Native : IDisposable
        {
            [DllImport("/usr/lib/libSystem.B.dylib")] static extern IntPtr dlopen(string path,int flags);
            [DllImport("/usr/lib/libSystem.B.dylib")] static extern IntPtr dlsym(IntPtr h,string key);
            [DllImport("/usr/lib/libSystem.B.dylib")] static extern int dlclose(IntPtr h);
            [DllImport("kernel32",CharSet=CharSet.Unicode)] static extern IntPtr LoadLibraryW(string path);
            [DllImport("kernel32",ExactSpelling=true)] static extern IntPtr GetProcAddress(IntPtr h,string key);
            [DllImport("kernel32")] static extern bool FreeLibrary(IntPtr h);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr Create(int kind,int n,IntPtr r,int m,IntPtr j,IntPtr initial);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Step(IntPtr world,IntPtr target,IntPtr output);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Delete(IntPtr world);
            readonly bool mac=Application.platform==RuntimePlatform.OSXEditor;
            IntPtr lib,world;
            GCHandle data,output;
            Step step;
            Delete destroy;
            IntPtr input;
            int stride;
            public int tick=-60;
            T Resolve<T>(string symbol) where T:Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(mac?dlsym(lib,symbol):GetProcAddress(lib,symbol));
            public void Open(string path,int kind,Pose[] cache,PmxAsset model)
            {
                var bytes=File.ReadAllBytes(path+".input");
                int n=BitConverter.ToInt32(bytes,0),m=BitConverter.ToInt32(bytes,4);
                stride=28*n;
                int start=12+n*76+m*108;
                if(n!=model.rigidBodies.Length || m<0 || m>model.joints.Length || Marshal.SizeOf<Pose>()!=28 ||
                    bytes.Length!=start+stride*(Last+1)) throw new InvalidDataException("Incompatible input");
                for(int i=0;i<m;i++)
                {
                    int p=12+n*76+i*108+28;
                    if((uint)BitConverter.ToInt32(bytes,p)>=n || (uint)BitConverter.ToInt32(bytes,p+4)>=n)
                        throw new InvalidDataException("Invalid link");
                }
                string file=Path.GetFullPath(Folder+(mac?"/libMmdTrial.dylib":"/libMmdTrial.dll"));
                lib=mac?dlopen(file,2):LoadLibraryW(file);
                if(lib==IntPtr.Zero) throw new Exception("Cannot load "+file);
                step=Resolve<Step>("trial_step");
                destroy=Resolve<Delete>("trial_delete");
                data=GCHandle.Alloc(bytes,GCHandleType.Pinned);
                output=GCHandle.Alloc(cache,GCHandleType.Pinned);
                var ptr=data.AddrOfPinnedObject();
                input=ptr+start;
                world=Resolve<Create>("trial_create")(kind,n,ptr+12,m,ptr+12+n*76,input);
                if(world==IntPtr.Zero) throw new Exception("Create failed");
            }
            public void Advance(int frame)
            {
                while(tick<frame)
                {
                    int offset=Math.Max(++tick,0)*stride;
                    if(step(world,input+offset,output.AddrOfPinnedObject()+offset)==0) throw new Exception("Physics step failed");
                }
            }
            public void Dispose()
            {
                if(world!=IntPtr.Zero) { destroy(world); world=IntPtr.Zero; }
                if(data.IsAllocated) data.Free();
                if(output.IsAllocated) output.Free();
                if(lib!=IntPtr.Zero)
                {
                    if(mac) dlclose(lib); else FreeLibrary(lib);
                    lib=IntPtr.Zero;
                }
            }
        }
        Native live;
        int recorded;
        bool stopped;
        static Pose Relative(Pose basis,Pose p)
        {
            var inv=Quaternion.Inverse(basis.rotation);
            return new Pose(inv*(p.position-basis.position),inv*p.rotation);
        }
        static void Write(BinaryWriter w,Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        static void Write(BinaryWriter w,Pose p)
        {
            Write(w,p.position);
            var q=p.rotation;
            w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w);
        }
        public void Reset() { stopped=true; live?.Dispose(); live=null; }
        public void Evaluate(double time,Pose[] animated,Pose[] solved,byte[] modes)
        {
            int n=offsets.Length;
            double tick=time*60;
            if(tick<0 || tick>Last+.0001) throw new InvalidDataException("Outside trial");
            int a=Math.Min((int)tick,Last),b=Math.Min(a+1,Last);
            float t=(float)(tick-a);
            live?.Advance(t==0?a:b);
            if(writer!=null && Math.Abs(tick-recorded++)>.00001) throw new InvalidDataException("Non-sequential export");
            for(int i=0;i<n;i++)
            {
                var r=model.rigidBodies[i];
                if(writer!=null)
                {
                    Write(writer,r.bone<0?offsets[i]:offsets[i].GetTransformedBy(animated[r.bone]));
                    continue;
                }
                if(r.mode==0 || r.bone<0) continue;
                var p=cache[a*n+i];
                var q=cache[b*n+i];
                var rotation=Quaternion.Slerp(p.rotation,q.rotation,t)*Quaternion.Inverse(offsets[i].rotation);
                var position=Vector3.Lerp(p.position,q.position,t)-rotation*offsets[i].position;
                solved[r.bone]=new Pose(position,rotation);
                modes[r.bone]=r.mode;
            }
        }
        void Header(BinaryWriter w)
        {
            var bodies=model.rigidBodies;
            var links=model.joints.Where(j=>bodies[j.bodyA].mode!=0 || bodies[j.bodyB].mode!=0).ToArray();
            w.Write(bodies.Length); w.Write(links.Length); w.Write(Last+1);
            foreach(var r in bodies)
            {
                if(r.mode>2 || r.group>15 || r.shape>2 || (r.mode>0 && r.mass<=0)) throw new InvalidDataException();
                Write(w,new Pose(r.position,Quaternion.Euler(r.rotation*Mathf.Rad2Deg)));
                w.Write((int)r.mode); w.Write((int)r.shape); w.Write((int)r.group); w.Write((int)r.mask);
                Write(w,r.size); w.Write(r.mass); w.Write(Mathf.Clamp01(r.linearDamping)); w.Write(Mathf.Clamp01(r.angularDamping));
                w.Write(r.restitution); w.Write(r.friction);
            }
            foreach(var j in links)
            {
                if(j.type!=0 || j.bodyA==j.bodyB) throw new InvalidDataException("Unexpected constraint");
                Write(w,new Pose(j.position,Quaternion.Euler(j.rotation*Mathf.Rad2Deg)));
                w.Write(j.bodyA); w.Write(j.bodyB);
                Write(w,j.linearLower); Write(w,j.angularLower);
                Write(w,j.linearUpper); Write(w,j.angularUpper);
                Write(w,j.linearSpring); Write(w,j.angularSpring);
            }
        }
        static void Capture(MmdAnimator actor,Camera cam,string path)
        {
            var old=RenderTexture.active;
            var rt=RenderTexture.GetTemporary(480,600,24);
            var tex=new Texture2D(480,600,TextureFormat.RGB24,false);
            try
            {
                var index=new MmdTrackLookup(actor.Model).Bone("センター");
                var center=index>=0?actor.Bones[index].position:actor.GetComponent<MmdSkinnedMeshRenderer>().bounds.center;
                cam.scene=actor.gameObject.scene;
                cam.enabled=false;
                cam.orthographic=true;
                cam.orthographicSize=12.5f;
                cam.clearFlags=CameraClearFlags.SolidColor;
                cam.backgroundColor=new Color(.17f,.19f,.23f);
                cam.transform.SetPositionAndRotation(center-Vector3.forward*40,Quaternion.identity);
                cam.targetTexture=rt;
                cam.Render();
                RenderTexture.active=rt;
                tex.ReadPixels(new Rect(0,0,480,600),0,0);
                File.WriteAllBytes(path,tex.EncodeToPNG());
            }
            finally
            {
                cam.targetTexture=null;
                RenderTexture.active=old;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(tex);
            }
        }
        static string Run(bool export,bool native=false)
        {
            Directory.CreateDirectory(Folder);
            var results=new List<string>();
            foreach(var pmx in AssetDatabase.FindAssets("t:PmxAsset",new[]{"Assets/MMDLocal"}))
            foreach(var vmd in AssetDatabase.FindAssets("t:VmdAsset",new[]{"Assets/MMDLocal"}))
            {
                var scene=EditorSceneManager.NewPreviewScene();
                var timeline=ScriptableObject.CreateInstance<TimelineAsset>();
                try
                {
                    var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(pmx));
                    var motion=AssetDatabase.LoadAssetAtPath<VmdAsset>(AssetDatabase.GUIDToAssetPath(vmd));
                    var go=(GameObject)Object.Instantiate(prefab,scene);
                    var actor=go.GetComponent<MmdAnimator>();
                    var director=go.AddComponent<PlayableDirector>();
                    var track=timeline.CreateTrack<MmdTrack>();
                    var clip=track.CreateClip<MmdClip>();
                    ((MmdClip)clip.asset).motion=motion;
                    clip.duration=21;
                    director.playableAsset=timeline;
                    director.timeUpdateMode=DirectorUpdateMode.Manual;
                    director.SetGenericBinding(track,actor);
                    var p=actor.Model;
                    var stage=new MmdPhysicsTrial{model=p};
                    stage.offsets=p.rigidBodies.Select(r=>Relative(new Pose(r.bone<0?Vector3.zero:p.bones[r.bone].position,Quaternion.identity),
                        new Pose(r.position,Quaternion.Euler(r.rotation*Mathf.Rad2Deg)))).ToArray();
                    actor.PhysicsStage=stage;
                    var path=$"{Folder}/{pmx}-{vmd}";
                    void Seek(double seconds) { director.time=seconds; director.Evaluate(); }
                    if(export)
                    {
                        using var w=new BinaryWriter(File.Create(path+".input"));
                        stage.writer=w;
                        stage.Header(w);
                        for(int i=0;i<=Last;i++) Seek(i/60.0);
                        if(stage.recorded!=Last+1) throw new InvalidDataException("Missing frames");
                        director.Stop();
                        results.Add($"{prefab.name} / {motion.name}: {stage.recorded} ticks");
                    }
                    else
                    {
                        File.WriteAllText(path+".label",prefab.name+" / "+motion.name);
                        var rest=actor.Bones.Select(x=>x.localPosition).ToArray();
                        var rotations=actor.Bones.Select(x=>x.localRotation).ToArray();
                        var camera=EditorUtility.CreateGameObjectWithHideFlags("Physics comparison",HideFlags.HideAndDontSave).AddComponent<Camera>();
                        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(camera.gameObject,scene);
                        camera.enabled=false;
                        foreach(string backend in new[]{"bullet","jolt"})
                        {
                            using var nativeWorld=native?new Native():null;
                            var cache=stage.cache=new Pose[(Last+1)*stage.offsets.Length];
                            if(native)
                            {
                                stage.live=nativeWorld;
                                stage.live.Open(path,backend=="bullet"?0:1,cache,p);
                            }
                            else
                            {
                                using var reader=new BinaryReader(File.OpenRead(path+"."+backend));
                                for(int k=0;k<cache.Length;k++)
                                    cache[k]=new Pose(new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()),
                                    new Quaternion(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()));
                            }
                            stage.stopped=false;
                            Seek(0);
                            var sw=System.Diagnostics.Stopwatch.StartNew();
                            Seek(10);
                            double cold=sw.Elapsed.TotalMilliseconds;
                            var before=actor.Bones.Select(x=>x.localToWorldMatrix).ToArray();
                            sw.Restart();
                            Seek(3); Seek(8.007); Seek(10);
                            double hot=sw.Elapsed.TotalMilliseconds;
                            for(int i=0;i<before.Length;i++)
                                if(before[i]!=actor.Bones[i].localToWorldMatrix) throw new Exception("Nonrepeatable seek");
                            Seek(20);
                            if(native)
                            {
                                var dest=new byte[cache.Length*28];
                                var pin=GCHandle.Alloc(cache,GCHandleType.Pinned);
                                try { Marshal.Copy(pin.AddrOfPinnedObject(),dest,0,dest.Length); }
                                finally { pin.Free(); }
                                if(!dest.SequenceEqual(File.ReadAllBytes(path+"."+backend))) throw new Exception("Native replay divergence");
                            }
                            if(!native)
                            {
                                foreach(int k in new[]{300,571,1164,1192})
                                {
                                    Seek(k/60.0);
                                    Capture(actor,camera,$"{path}.{k}.{backend}.png");
                                }
                            }
                            director.Stop();
                            if(!stage.stopped || !actor.Bones.Select(x=>x.localPosition).SequenceEqual(rest) ||
                                !actor.Bones.Select(x=>x.localRotation).SequenceEqual(rotations)) throw new Exception("Restore");
                            results.Add($"{prefab.name}/{motion.name} {backend} seek+stop OK cold={cold:F1}ms hot3={hot:F2}ms");
                        }
                    }
                }
                finally { EditorSceneManager.ClosePreviewScene(scene); Object.DestroyImmediate(timeline); }
            }
            if(results.Count==0) throw new InvalidDataException("No samples");
            return string.Join("\n",results);
        }
        public static string Live()=>Run(false,true);
        public static string Export()=>Run(true);
        public static string Replay()=>Run(false);
    }
}
