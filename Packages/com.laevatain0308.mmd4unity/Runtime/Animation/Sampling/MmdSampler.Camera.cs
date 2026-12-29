using UnityEngine;
using MMD.Runtime.Assets;

namespace MMD.Runtime.Animation
{
    public struct MmdCameraPose
    {
        public Vector3 target, rotation;
        public float distance, fieldOfView;
        public bool orthographic;

        public Pose LocalPose(Vector3 offset, float distanceScale)
        {
            // Unity's Z-X-Y application order yields Ry(-y) Rx(-x) Rz(-z).
            Quaternion q = Quaternion.Euler(-Mathf.Rad2Deg * rotation);
            return new Pose(target + offset + q * (Vector3.forward * (distance * distanceScale)), q);
        }
    }

    public static partial class MmdSampler
    {
        public static bool Camera(VmdAsset motion, double frame, out MmdCameraPose pose)
        {
            pose = default;
            if (!motion || !motion.HasCameraMotion || !double.IsFinite(frame))
                return false;

            // Frame / 30 * 30 can land just before a cut (e.g. 995 -> 994.9999999999999).
            double nearest = System.Math.Round(frame);
            if (System.Math.Abs(frame - nearest) < 1e-6)
                frame = nearest;
            float t = Segment(new Keys(motion), motion.cameraOrder, frame, Channel.Camera, out int i, out int j);
            ref readonly var a = ref motion.cameras[i];
            ref readonly var b = ref motion.cameras[j];
            // A one-frame gap is an edit even when the output has subframes.
            pose.orthographic = a.perspectiveOff != 0;
            if (t == 0 || b.frame - a.frame == 1)
            {
                pose.target = a.target;
                pose.rotation = a.rotation;
                pose.distance = a.distance;
                pose.fieldOfView = a.viewAngle;
                return Valid(pose);
            }
            var delta = b.target - a.target;
            pose.target = a.target + new Vector3(delta.x * Ease(b.x, t), delta.y * Ease(b.y, t), delta.z * Ease(b.z, t));
            // Preserve turns beyond pi. Convert to a quaternion only after interpolation.
            pose.rotation = Vector3.LerpUnclamped(a.rotation, b.rotation, Ease(b.r, t));
            pose.distance = Mathf.LerpUnclamped(a.distance, b.distance, Ease(b.d, t));
            pose.fieldOfView = Mathf.LerpUnclamped(a.viewAngle, b.viewAngle, Ease(b.fov, t));
            return Valid(pose);
        }

        static bool Valid(MmdCameraPose pose) => float.IsFinite(pose.distance)
            && float.IsFinite(pose.target.sqrMagnitude) && float.IsFinite(pose.rotation.sqrMagnitude);
    }
}
