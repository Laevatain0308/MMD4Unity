using UnityEditor;
using UnityEditor.Timeline;
using UnityEngine;
using UnityEngine.Timeline;
using MMD.Runtime.Animation;
using MMD.Runtime.Assets;

namespace MMD.Editor.Inspectors
{
    [CustomEditor(typeof(MmdAnimator)), CanEditMultipleObjects]
    sealed class MmdAnimatorInspector : UnityEditor.Editor
    {
        bool show;
        public override bool RequiresConstantRepaint() => target is MmdAnimator a && a.PhysicsPending;
        public override void OnInspectorGUI()
        {
            var animator = (MmdAnimator)target;
            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.ObjectField("Model", animator.Model, typeof(PmxAsset), false);
            if (!animator.Model)
            {
                EditorGUILayout.HelpBox("Use the character imported from a PMX file.", MessageType.Warning);
                return;
            }
            EditorGUILayout.LabelField("Rig", $"{animator.Bones.Count} bones, {animator.Model.morphs.Length} morphs");
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("applyIK"), new GUIContent("Solve IK"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("applyGrants"), new GUIContent("Inherit Rotation / Position"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("applyMorphs"));
            var enabled = serializedObject.FindProperty("applyPhysics");
            EditorGUILayout.PropertyField(enabled, new GUIContent("Simulate Physics", "Bullet 2.75 at 60 Hz"));
            if (enabled.boolValue && animator.Model.rigidBodies?.Length > 0)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("physicsCacheMiB"), new GUIContent("Pose Cache (MiB)"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("physicsLookAhead"), new GUIContent("Precompute (s)"));
                    EditorGUILayout.LabelField("Bullet 2.75", $"{animator.Model.rigidBodies.Length} bodies, {animator.Model.joints.Length} joints");
                    if (!string.IsNullOrEmpty(animator.PhysicsError)) EditorGUILayout.HelpBox(animator.PhysicsError, MessageType.Error);
                    else if (animator.BindingCount > 0)
                        EditorGUILayout.LabelField(animator.PhysicsPending ? "Simulating" : "Cached through",
                            $"{animator.PhysicsThrough:F2} s   {animator.PhysicsCacheBytes / 1048576f:F2} MiB");
                }
            }
            if (serializedObject.ApplyModifiedProperties())
            {
                foreach (var item in targets) ((MmdAnimator)item).InvalidatePhysics();
                TimelineEditor.Refresh(RefreshReason.ContentsModified);
            }
            EditorGUILayout.LabelField("Timeline", $"{animator.BindingCount} bound motions");
            show = EditorGUILayout.Foldout(show, $"Binding diagnostics ({animator.Diagnostics.Count})");
            if (show)
                foreach (var issue in animator.Diagnostics)
                    EditorGUILayout.LabelField(issue, EditorStyles.wordWrappedLabel);
        }
    }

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
    }
}
