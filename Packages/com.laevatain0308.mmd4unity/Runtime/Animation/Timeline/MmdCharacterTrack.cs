using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace MMD.Runtime.Animation
{
    [TrackColor(.15f, .64f, .61f), TrackBindingType(typeof(MmdCharacterAnimator)), TrackClipType(typeof(MmdClip))]
    [UnityEngine.Scripting.APIUpdating.MovedFrom(true, "MMD.Runtime.Animation", null, "MmdTrack")]
    public sealed class MmdCharacterTrack : TrackAsset
    {
        public override Playable CreateTrackMixer(PlayableGraph graph, GameObject go, int inputCount)
        {
            var playable = ScriptPlayable<MmdCharacterMixer>.Create(graph, inputCount);
            playable.GetBehaviour().Clips = GetClips().ToArray();
            return playable;
        }

#if UNITY_EDITOR
        public override void GatherProperties(PlayableDirector director, IPropertyCollector driver)
        {
            if (director.GetGenericBinding(this) is MmdCharacterAnimator target && target.Model)
            {
                foreach (var bone in target.Bones)
                    if (bone) driver.AddFromComponent(bone.gameObject, bone);
            }
            base.GatherProperties(director, driver);
        }
#endif
    }

    sealed class MmdCharacterMixer : MmdMixer<MmdCharacterAnimator>
    {
        internal TimelineClip[] Clips;
        protected override void Evaluate(MmdCharacterAnimator target, Playable playable, FrameData info)
            => target.Evaluate(this, playable, info);
        protected override void Release(MmdCharacterAnimator target) => target.Release(this);
    }
}
