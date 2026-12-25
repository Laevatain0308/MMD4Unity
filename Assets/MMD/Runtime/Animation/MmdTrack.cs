using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace MMD.Runtime.Animation
{
    [TrackColor(.15f, .64f, .61f), TrackBindingType(typeof(MmdAnimator)), TrackClipType(typeof(MmdClip))]
    public sealed class MmdTrack : TrackAsset
    {
        public override Playable CreateTrackMixer(PlayableGraph graph, GameObject go, int inputCount)
            => ScriptPlayable<MmdMixer>.Create(graph, inputCount);

#if UNITY_EDITOR
        public override void GatherProperties(PlayableDirector director,IPropertyCollector driver)
        {
            if(director.GetGenericBinding(this) is MmdAnimator target && target.Model)
            {
                foreach(var bone in target.Bones)
                    if(bone) driver.AddFromComponent(bone.gameObject,bone);
            }
            base.GatherProperties(director,driver);
        }
#endif
    }

    sealed class MmdMixer : PlayableBehaviour
    {
        MmdAnimator target;
        PlayableDirector director;
        public override void OnPlayableCreate(Playable playable)
        {
            director = playable.GetGraph().GetResolver() as PlayableDirector;
            if (director)
                director.stopped += Stopped;
        }
        void Stopped(PlayableDirector sender) => Release();
        public override void ProcessFrame(Playable playable, FrameData info, object playerData)
        {
            var next = playerData as MmdAnimator;
            if (target != next)
                Release();
            target = next;
            if (target)
                target.Evaluate(this, playable, info.effectiveWeight);
        }
        void Release()
        {
            if (target)
                target.Release(this);
            target = null;
        }
        public override void OnPlayableDestroy(Playable playable)
        {
            if (director)
                director.stopped -= Stopped;
            Release();
        }
    }
}
