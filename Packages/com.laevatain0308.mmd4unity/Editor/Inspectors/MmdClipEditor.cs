using UnityEditor.Timeline;
using UnityEngine.Timeline;
using MMD.Runtime.Animation;

namespace MMD.Editor.Inspectors
{
    [CustomTimelineEditor(typeof(MmdClip))]
    public sealed class MmdClipEditor : ClipEditor
    {
        public override void OnCreate(TimelineClip clip, TrackAsset track, TimelineClip clonedFrom)
        {
            if (clonedFrom != null || clip.asset is not MmdClip asset || !asset.motion)
                return;
            clip.displayName = asset.motion.name;
            clip.duration = asset.duration;
        }

        public override ClipDrawOptions GetClipOptions(TimelineClip clip)
        {
            var options = base.GetClipOptions(clip);
            if (clip.asset is MmdClip asset && asset.motion)
            {
                if (clip.GetParentTrack() is MmdCameraTrack && !asset.motion.HasCameraMotion)
                    options.errorText = "No camera keys in this VMD.";
                if (clip.GetParentTrack() is MmdCharacterTrack && !asset.motion.HasCharacterMotion)
                    options.errorText = "No character keys in this VMD.";
            }
            return options;
        }
    }
}
