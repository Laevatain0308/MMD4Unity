using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace MMD.Runtime.Animation
{
    [TrackColor(.38f, .55f, .86f), TrackBindingType(typeof(MmdCameraAnimator)), TrackClipType(typeof(MmdClip))]
    public sealed class MmdCameraTrack : TrackAsset
    {
        protected override void OnCreateClip(TimelineClip clip)
        {
            if (clip.asset is MmdClip asset)
                asset.cameraTrack = true;
        }

        public override Playable CreateTrackMixer(PlayableGraph graph, GameObject go, int inputCount)
            => ScriptPlayable<MmdCameraMixer>.Create(graph, inputCount);

#if UNITY_EDITOR
        public override void GatherProperties(PlayableDirector director, IPropertyCollector driver)
        {
            if (director.GetGenericBinding(this) is MmdCameraAnimator animator && animator.output)
            {
                var go = animator.output.gameObject;
                driver.AddFromComponent(go, go.transform);
                driver.AddFromName<Camera>(go, "field of view");
                driver.AddFromName<Camera>(go, "orthographic");
                driver.AddFromName<Camera>(go, "orthographic size");
            }
            base.GatherProperties(director, driver);
        }
#endif
    }

    sealed class MmdCameraMixer : MmdMixer<MmdCameraAnimator>
    {
        protected override void Evaluate(MmdCameraAnimator target, Playable playable, FrameData info)
            => target.Evaluate(this, playable, info);
        protected override void Release(MmdCameraAnimator target) => target.Release(this);
    }
}
