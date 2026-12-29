using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    public sealed class MmdClip : PlayableAsset, ITimelineClipAsset
    {
        public VmdAsset motion;
        // Timeline re-reads duration after the drop callback. Mixed files have two lengths.
        [SerializeField, HideInInspector] internal bool cameraTrack;
        public override double duration => !motion ? 1 :
            ((cameraTrack ? motion.cameraLastFrame : motion.lastFrame) + 1.0) / 30;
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

        internal static VmdAsset Motion(Playable playable, int index)
        {
            var input = (ScriptPlayable<MmdInput>)playable.GetInput(index);
            var asset = input.GetBehaviour().clip;
            return asset ? asset.motion : null;
        }
    }
}
