using UnityEngine;
using MMD.Runtime.Assets;
using static MMD.Runtime.Assets.VmdAsset;

namespace MMD.Runtime.Animation
{
    public static partial class MmdSampler
    {
        // Capture immutable imported arrays on the main thread. Workers never
        // dereference a ScriptableObject or observe a partially reimported asset.
        internal readonly struct Keys
        {
            public readonly CameraKey[] cameras;
            public readonly BoneKey[] bones;
            public readonly MorphKey[] morphs;
            public readonly VisibilityKey[] visibility;
            public readonly int[] visibilityOrder;
            public Keys(VmdAsset v)
            {
                cameras = v.cameras;
                bones = v.bones;
                morphs = v.morphs;
                visibility = v.visibility;
                visibilityOrder = v.visibilityOrder;
            }
            public bool Current(VmdAsset v) => bones == v.bones && morphs == v.morphs &&
                visibility == v.visibility && visibilityOrder == v.visibilityOrder;
        }

        static float Cubic(float t, float a, float b)
        {
            float u = 1 - t;
            return t * (3 * u * (u * a + t * b) + t * t);
        }

        public static float Ease(Curve c, float t)
        {
            if (t <= 0 || t >= 1 || (c.x1 == c.y1 && c.x2 == c.y2))
                return Mathf.Clamp01(t);
            float lo = 0, hi = 1;
            for (int i = 0; i < 20; i++)
            {
                float mid = (lo + hi) * .5f;
                if (Cubic(mid, c.x1 / 127f, c.x2 / 127f) < t)
                    lo = mid;
                else
                    hi = mid;
            }
            return Cubic((lo + hi) * .5f, c.y1 / 127f, c.y2 / 127f);
        }

        // Track indices are stable. Choose the final file record at BOTH endpoints.
        enum Channel
        {
            Bone, Morph, Visibility, Camera
        }
        static uint Frame(in Keys v, int index, Channel kind) => kind switch
        {
            Channel.Camera => v.cameras[index].frame,
            Channel.Bone => v.bones[index].frame,
            Channel.Morph => v.morphs[index].frame,
            _ => v.visibility[index].frame
        };
        static int Last(in Keys v, int[] ids, double frame, Channel kind)
        {
            int lo = 0, hi = ids.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (Frame(v, ids[mid], kind) <= frame)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return lo - 1;
        }

        static float Segment(in Keys v, int[] ids, double frame, Channel kind, out int a, out int b)
        {
            int i = Last(v, ids, frame, kind);
            if (i == ids.Length - 1)
            {
                a = b = ids[i];
                return 0;
            }
            uint next = Frame(v, ids[i + 1], kind);
            b = ids[Last(v, ids, next, kind)];
            if (i < 0)
            {
                a = b;
                return 0;
            }
            a = ids[i];
            uint start = Frame(v, a, kind);
            return (float)((frame - start) / (next - start));
        }

        public static Quaternion Rotation(Vector4 q) => new Quaternion(q.x, q.y, q.z, q.w).normalized;

        public static void Bone(VmdAsset v, Track track, double frame, out Vector3 position, out Quaternion rotation)
            => Bone(new Keys(v), track, frame, out position, out rotation);

        internal static void Bone(in Keys v, Track track, double frame, out Vector3 position, out Quaternion rotation)
        {
            float t = Segment(v, track.indices, frame, Channel.Bone, out int i, out int j);
            ref var a = ref v.bones[i];
            ref var b = ref v.bones[j];
            var d = b.translation - a.translation;
            position = a.translation + new Vector3(d.x * Ease(b.x, t), d.y * Ease(b.y, t), d.z * Ease(b.z, t));
            rotation = Quaternion.Slerp(Rotation(a.rotation), Rotation(b.rotation), Ease(b.r, t));
        }

        public static float Morph(VmdAsset v, Track track, double frame)
            => Morph(new Keys(v), track, frame);

        internal static float Morph(in Keys v, Track track, double frame)
        {
            float t = Segment(v, track.indices, frame, Channel.Morph, out int i, out int j);
            return Mathf.Lerp(v.morphs[i].weight, v.morphs[j].weight, t);
        }

        public static bool IK(VmdAsset v, Track track, double frame)
            => IK(new Keys(v), track, frame);

        internal static bool IK(in Keys v, Track track, double frame)
        {
            int i = Last(v, track.indices, frame, Channel.Visibility);
            return i < 0 || v.visibility[track.indices[i]].ik[track.switchIndices[i]].enabled != 0;
        }

        public static bool Visible(VmdAsset v, double frame)
            => Visible(new Keys(v), frame);

        internal static bool Visible(in Keys v, double frame)
        {
            int i = Last(v, v.visibilityOrder, frame, Channel.Visibility);
            return i < 0 || v.visibility[v.visibilityOrder[i]].visible != 0;
        }
    }
}
