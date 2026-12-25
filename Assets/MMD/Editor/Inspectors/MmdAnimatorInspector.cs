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
            serializedObject.ApplyModifiedProperties();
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
