using UnityEditor;
using UnityEditor.Timeline;
using UnityEngine;
using UnityEngine.Timeline;
using MMD.Runtime.Animation;
using MMD.Runtime.Assets;

namespace MMD.Editor.Inspectors
{
    [CustomEditor(typeof(MmdCharacterAnimator)), CanEditMultipleObjects]
    sealed class MmdCharacterAnimatorInspector : UnityEditor.Editor
    {
        bool show;
        static System.Threading.Tasks.Task<long> measurement;
        static double nextMeasurement;
        static long totalDisk;

        static void UpdateDiskUsage()
        {
            if (measurement != null)
            {
                if (!measurement.IsCompleted) return;
                if (measurement.IsCompletedSuccessfully) totalDisk = measurement.Result;
                measurement = null;
                nextMeasurement = EditorApplication.timeSinceStartup + 3;
            }
            if (EditorApplication.timeSinceStartup >= nextMeasurement)
                measurement = MmdCharacterAnimator.MeasurePhysicsDiskCacheAsync();
        }
        public override bool RequiresConstantRepaint() =>
            target is MmdCharacterAnimator a && (a.PhysicsPending || a.PhysicsPrecomputing || a.PhysicsBaking || a.PhysicsPreviewing ||
                a.PhysicsDiskCacheBusy ||
                (measurement != null && a.applyPhysics && a.physicsDiskCache && a.physicsMode == MmdPhysicsMode.Cached));
        public override void OnInspectorGUI()
        {
            var animator = (MmdCharacterAnimator)target;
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
            bool prevEnabled = enabled.boolValue;
            var mode = serializedObject.FindProperty("physicsMode");
            int prevMode = mode.enumValueIndex;
            EditorGUILayout.PropertyField(enabled, new GUIContent("Simulate Physics", "Bullet 2.75 at 60 Hz"));
            if (enabled.boolValue && animator.Model.rigidBodies?.Length > 0)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    EditorGUILayout.PropertyField(mode, new GUIContent("Mode",
                        "Realtime runs continuously with wall-clock time without caching. Cached follows Timeline time and freezes when paused."));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("physicsSleep"), new GUIContent("Auto Sleep",
                        "Pause settled realtime worlds until the root, a bone or animation input changes. Disable to preserve small continuous motions. Cached simulation is unaffected."));
                    bool cached = !mode.hasMultipleDifferentValues &&
                        (MmdPhysicsMode)mode.enumValueIndex == MmdPhysicsMode.Cached;
                    if (cached)
                    {
                        EditorGUILayout.PropertyField(serializedObject.FindProperty("physicsCacheMiB"), new GUIContent("Pose Cache (MiB)"));
                        EditorGUILayout.PropertyField(serializedObject.FindProperty("physicsLookAhead"), new GUIContent("Precompute (s)"));
                        EditorGUILayout.PropertyField(serializedObject.FindProperty("physicsSeekPreview"), new GUIContent("Seek Preview",
                            "Display a one-shot 0.5 s lookback preview during cold seeks while the exact cache computes."));
                        var disk = serializedObject.FindProperty("physicsDiskCache");
                        EditorGUILayout.PropertyField(disk, new GUIContent("Disk Cache",
                            "Persist computed pose chunks under Library/MMD/PhysicsCache to avoid re-simulating history."));
                        if (!disk.hasMultipleDifferentValues && disk.boolValue)
                            EditorGUILayout.PropertyField(serializedObject.FindProperty("physicsBackgroundPrecompute"),
                                new GUIContent("Background Precompute", "Continue computing remaining timeline frames at low priority."));
                    }
                    EditorGUILayout.LabelField("Bullet 2.75", $"{animator.Model.rigidBodies.Length} bodies, {animator.Model.joints.Length} joints");
                    if (!string.IsNullOrEmpty(animator.PhysicsError))
                        EditorGUILayout.HelpBox(animator.PhysicsError, MessageType.Error);
                    else if (cached && animator.BindingCount > 0)
                    {
                        string status = animator.PhysicsBaking ? "Baking"
                            : animator.PhysicsPreviewing ? "Previewing"
                            : animator.PhysicsPending ? "Simulating"
                            : animator.PhysicsPrecomputing ? "Precomputing" : "Simulated";
                        float progress = animator.PhysicsCacheProgress;
                        var barRect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
                        EditorGUI.ProgressBar(EditorGUI.IndentedRect(barRect), progress,
                            $"{status}  {animator.PhysicsIntervalStart:F2} – {animator.PhysicsThrough:F2} s / {animator.PhysicsIntervalEnd:F2} s ({progress * 100f:F0}%)");
                        string usage = animator.physicsDiskCache
                            ? $"L1 {animator.PhysicsCacheBytes / 1048576f:F2} MiB   Disk {animator.PhysicsDiskCacheBytes / 1048576f:F2} MiB"
                            : $"L1 {animator.PhysicsCacheBytes / 1048576f:F2} MiB";
                        EditorGUILayout.LabelField("Cache", usage);
                        if (animator.physicsDiskCache)
                        {
                            EditorGUILayout.LabelField("Chunk buffers", $"{animator.PhysicsChunkBufferBytes / 1048576f:F2} MiB");
                            EditorGUILayout.LabelField(new GUIContent("Persisted", "Contiguous verified frames from the interval start. A seek can finish before validation of earlier chunks."),
                                animator.PhysicsDiskCacheProgress.ToString("P1"));
                        }
                        if (animator.PhysicsDiskCacheError != null)
                            EditorGUILayout.HelpBox("Disk cache unavailable. Using memory only. " +
                                animator.PhysicsDiskCacheError, MessageType.Warning);

                        using (new EditorGUILayout.HorizontalScope())
                        {
                            GUILayout.Space(EditorGUI.indentLevel * 15f);
                            if (animator.PhysicsBaking)
                            {
                                if (GUILayout.Button("Cancel Bake"))
                                    foreach (var item in targets) ((MmdCharacterAnimator)item).CancelBakePhysics();
                            }
                            else
                            {
                                using (new EditorGUI.DisabledScope(!animator.physicsDiskCache || animator.PhysicsDiskCacheError != null || animator.PhysicsDiskCacheProgress >= 1f))
                                {
                                    if (GUILayout.Button(new GUIContent("Bake Physics",
                                        animator.physicsDiskCache ? "Precompute the entire active timeline interval to disk." : "Enable Disk Cache to bake full timeline physics.")))
                                        foreach (var item in targets) ((MmdCharacterAnimator)item).BakePhysics();
                                }
                            }
                            using (new EditorGUI.DisabledScope(animator.PhysicsCacheBytes == 0 && animator.PhysicsDiskCacheBytes == 0))
                            {
                                if (GUILayout.Button("Clear Cache"))
                                {
                                    foreach (var item in targets) ((MmdCharacterAnimator)item).ClearPhysicsCache();
                                    TimelineEditor.Refresh(RefreshReason.ContentsModified);
                                }
                            }
                        }
                    }
                    if (cached && animator.physicsDiskCache)
                    {
                        UpdateDiskUsage();
                        if (totalDisk > 0)
                        {
                            using (new EditorGUILayout.HorizontalScope())
                            {
                                GUILayout.Space(EditorGUI.indentLevel * 15f);
                                if (GUILayout.Button($"Clear All Disk Cache ({totalDisk / 1048576f:F2} MiB)"))
                                {
                                    foreach (var item in targets) ((MmdCharacterAnimator)item).InvalidatePhysics();
                                    MmdCharacterAnimator.ClearAllPhysicsDiskCache();
                                    measurement = null;
                                    nextMeasurement = totalDisk = 0;
                                    TimelineEditor.Refresh(RefreshReason.ContentsModified);
                                }
                            }
                        }
                    }
                }
            }
            if (serializedObject.ApplyModifiedProperties())
            {
                bool modeOrToggleChanged = enabled.boolValue != prevEnabled || mode.enumValueIndex != prevMode;
                if (modeOrToggleChanged)
                    foreach (var item in targets) ((MmdCharacterAnimator)item).InvalidatePhysics();
                TimelineEditor.Refresh(RefreshReason.ContentsModified);
            }
            EditorGUILayout.LabelField("Timeline", $"{animator.BindingCount} bound motions");
            show = EditorGUILayout.Foldout(show, $"Binding diagnostics ({animator.Diagnostics.Count})");
            if (show)
                foreach (var issue in animator.Diagnostics)
                    EditorGUILayout.LabelField(issue, EditorStyles.wordWrappedLabel);
        }
    }
}
