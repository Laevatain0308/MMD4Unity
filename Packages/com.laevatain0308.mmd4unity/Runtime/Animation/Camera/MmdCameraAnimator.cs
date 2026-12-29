using UnityEngine;
using UnityEngine.Playables;

namespace MMD.Runtime.Animation
{
    [ExecuteAlways, DisallowMultipleComponent, Icon("UnityEngine/Camera Icon")]
    public sealed class MmdCameraAnimator : MonoBehaviour
    {
        [Tooltip("Animated in its parent's local space. Keep the root free for stage placement.")]
        public Camera output;
        public Vector3 targetOffset;
        [Min(0)] public float distanceScale = 1;
        [Min(.001f)] public float fovScale = 1;

        MmdCameraMixer owner;
        Camera captured;
        Shot original;

        // Blend solved shots, never the orbit parameters of two unrelated clips.
        struct Shot
        {
            public Pose pose;
            public float fov, size;
            public bool orthographic;

            public static Shot Read(Camera camera) => new Shot
            {
                pose = new Pose(camera.transform.localPosition, camera.transform.localRotation),
                fov = camera.fieldOfView, size = camera.orthographicSize, orthographic = camera.orthographic
            };

            public void Blend(Shot next, float weight)
            {
                pose.position = Vector3.Lerp(pose.position, next.pose.position, weight);
                pose.rotation = Quaternion.Slerp(pose.rotation, next.pose.rotation, weight);
                fov = Mathf.Lerp(fov, next.fov, weight);
                size = Mathf.Lerp(size, next.size, weight);
                if (weight >= .5f)
                    orthographic = next.orthographic;
            }

            public void Apply(Camera camera)
            {
                camera.transform.SetLocalPositionAndRotation(pose.position, pose.rotation);
                camera.fieldOfView = fov;
                camera.orthographic = orthographic;
                camera.orthographicSize = size;
            }
        }

        Shot Solve(MmdCameraPose sample)
        {
            float fov = Mathf.Clamp(sample.fieldOfView * fovScale, .01f, 179f);
            float depth = Mathf.Abs(sample.distance * distanceScale * output.transform.lossyScale.z);
            return new Shot
            {
                pose = sample.LocalPose(targetOffset, distanceScale),
                fov = fov,
                orthographic = sample.orthographic,
                // Match the perspective frustum at the orbit center for orthographic shots.
                size = sample.orthographic ? Mathf.Max(.001f, depth * Mathf.Tan(.5f * fov * Mathf.Deg2Rad)) : original.size
            };
        }

        internal void Evaluate(MmdCameraMixer mixer, Playable playable, FrameData info)
        {
            if (owner != null && owner != mixer)
                return;
            if (!isActiveAndEnabled || !output || !gameObject.scene.IsValid() || info.effectiveWeight <= 0)
            {
                Restore();
                return;
            }
            if (captured != output)
                Restore();

            float total = 0;
            Shot result = default;
            for (int i = 0; i < playable.GetInputCount(); i++)
            {
                float weight = playable.GetInputWeight(i);
                if (weight <= 0 ||
                    !MmdSampler.Camera(MmdInput.Motion(playable, i), playable.GetInput(i).GetTime() * 30.0, out var sample))
                    continue;
                if (owner == null)
                {
                    owner = mixer;
                    captured = output;
                    original = Shot.Read(output);
                }
                var shot = Solve(sample);
                total += weight;
                if (total == weight)
                    result = shot;
                else
                    result.Blend(shot, weight / total);
            }
            if (total <= 0)
            {
                Restore();
                return;
            }
            float influence = Mathf.Clamp01(total) * info.effectiveWeight;
            if (influence < 1)
                result.Blend(original, 1 - influence);
            result.Apply(output);
        }

        internal void Release(MmdCameraMixer mixer)
        {
            if (owner == mixer)
                Restore();
        }

        void OnDisable() => Restore();

        void Restore()
        {
            if (captured)
                original.Apply(captured);
            captured = null;
            owner = null;
        }
    }
}
