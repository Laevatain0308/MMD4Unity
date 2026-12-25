// unity command script eval --file AgentScripts/Tests/MmdBulletPreview.cs --timeout 120
// Run in both Edit and Play Mode. No blocking CompletePhysics call.
using System;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using MMD.Runtime.Animation;
using MMD.Runtime.Assets;
using Object = UnityEngine.Object;

var edit = !Application.isPlaying;
var scene = edit ? EditorSceneManager.NewPreviewScene() : default;
var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
var actors = new System.Collections.Generic.List<MmdAnimator>();
try
{
    var log = "";
    var motion = AssetDatabase.LoadAssetAtPath<VmdAsset>(AssetDatabase.GUIDToAssetPath(
        AssetDatabase.FindAssets("t:VmdAsset",new[]{"Assets/MMDLocal"})[0]));
    var track = timeline.CreateTrack<MmdTrack>();
    var a = track.CreateClip<MmdClip>();
    ((MmdClip)a.asset).motion = motion;
    a.duration = 25;
    foreach (string id in AssetDatabase.FindAssets("t:PmxAsset",new[]{"Assets/MMDLocal"}))
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(id));
        var root = edit ? (GameObject)Object.Instantiate(prefab,scene) : Object.Instantiate(prefab);
        var actor = root.GetComponent<MmdAnimator>();
        actors.Add(actor);
        var director = root.AddComponent<PlayableDirector>();
        director.playableAsset = timeline;
        director.timeUpdateMode = DirectorUpdateMode.Manual;
        director.SetGenericBinding(track,actor);
        director.time = 12;
        director.Evaluate();
        director.time = .5;
        director.Evaluate();
    }
    double began = EditorApplication.timeSinceStartup;
    while (actors.Any(x=>x.PhysicsPending || x.PhysicsThrough < 1.5))
    {
        if (EditorApplication.timeSinceStartup-began>10 || actors.Any(x=>x.PhysicsError!=null))
            throw new Exception("Background completion failed: "+string.Join(",",actors.Select(x=>$"{x.PhysicsThrough}/{x.PhysicsPending}/{x.PhysicsError}")));
        if (edit) await System.Threading.Tasks.Task.Delay(10); else await Awaitable.NextFrameAsync();
    }
    foreach (var actor in actors)
    {
        var director = actor.GetComponent<PlayableDirector>();
        var saved = actor.Bones.Select(b=>b.localToWorldMatrix).ToArray();
        director.Evaluate();
        if (actor.PhysicsPending || !saved.SequenceEqual(actor.Bones.Select(b=>b.localToWorldMatrix)))
            throw new Exception("Deferred pose differs from cache");
        log += actor.name+" through "+actor.PhysicsThrough+" ";
        director.Play();
    }
    for (int i=0; i<45; i++)
    {
        foreach (var actor in actors)
        {
            var director = actor.GetComponent<PlayableDirector>();
            director.time = .5+i/60.0;
            director.Evaluate();
            if (actor.PhysicsPending || actor.PhysicsError!=null) throw new Exception("Missing prefetched frame");
        }
        if (edit) await System.Threading.Tasks.Task.Delay(10); else await Awaitable.NextFrameAsync();
    }
    foreach (var actor in actors)
    {
        var director = actor.GetComponent<PlayableDirector>();
        director.Pause();
        director.time = 20;
        director.Evaluate();
        actor.enabled = false;
        if (actor.PhysicsCacheBytes!=0 || actor.PhysicsPending) throw new Exception("Disable cleanup");
        director.Stop();
    }
    return (edit?"Edit":"Play")+" automatic refresh, concurrent prefetch, 45 playback frames and cancellation passed. "+log;
}
finally
{
    if (edit) EditorSceneManager.ClosePreviewScene(scene);
    else foreach (var actor in actors) if (actor) Object.Destroy(actor.gameObject);
    Object.DestroyImmediate(timeline);
}
