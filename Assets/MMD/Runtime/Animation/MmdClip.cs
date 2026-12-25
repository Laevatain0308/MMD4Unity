using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    public sealed class MmdClip : PlayableAsset, ITimelineClipAsset
    {
        public VmdAsset motion;
        public override double duration => motion ? ((double)motion.lastFrame + 1) / 30 : 1;
        public ClipCaps clipCaps => ClipCaps.Blending | ClipCaps.ClipIn | ClipCaps.SpeedMultiplier;
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
        {
            var input = ScriptPlayable<MmdInput>.Create(graph);
            input.GetBehaviour().clip = this;
            return input;
        }
    }

    sealed class MmdInput : PlayableBehaviour
    {
        public MmdClip clip;
    }
}
