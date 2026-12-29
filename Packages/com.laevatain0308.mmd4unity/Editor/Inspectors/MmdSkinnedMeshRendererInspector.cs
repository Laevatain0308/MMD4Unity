using UnityEditor;
using UnityEngine;
using MMD.Runtime.Animation;

namespace MMD.Editor.Inspectors
{
    [CustomEditor(typeof(MmdSkinnedMeshRenderer))]
    sealed class MmdSkinnedMeshRendererInspector : UnityEditor.Editor
    {
        readonly int[] counts = new int[5];
        readonly string[] labels = { "BDEF1", "BDEF2", "BDEF4", "SDEF", "QDEF" };
        byte[] modes;
        bool expanded, blendShapes, lighting;
        public bool HasFrameBounds() => ((MmdSkinnedMeshRenderer)target).sharedMesh;
        public Bounds OnGetFrameBounds() => ((MmdSkinnedMeshRenderer)target).bounds;

        void Field(string name) => EditorGUILayout.PropertyField(serializedObject.FindProperty(name), true);

        public override void OnInspectorGUI()
        {
            var skin = (MmdSkinnedMeshRenderer)target;
            if (!skin.Model)
            {
                EditorGUILayout.HelpBox("Requires an imported PMX character.", MessageType.Info);
                return;
            }
            serializedObject.Update();
            var proposed = (Mesh)EditorGUILayout.ObjectField("Mesh", skin.sharedMesh, typeof(Mesh), false);
            if (proposed != skin.sharedMesh)
            {
                Undo.RecordObject(skin, "Change PMX mesh");
                try
                {
                    skin.sharedMesh = proposed;
                }
                catch (System.ArgumentException e) { Debug.LogWarning(e.Message, skin); }
                PrefabUtility.RecordPrefabInstancePropertyModifications(skin);
                serializedObject.Update();
            }
            EditorGUILayout.PropertyField(serializedObject.FindProperty("root"), new GUIContent("Root Bone", "Defaults to the character root. Controls the culling bounds."));
            Field("quality");
            Field("updateWhenOffscreen");
            Field("skinnedMotionVectors");
            var custom = serializedObject.FindProperty("customBounds");
            bool wasCustom = custom.boolValue;
            EditorGUILayout.PropertyField(custom);
            if (custom.boolValue)
            {
                if (!wasCustom)
                    serializedObject.FindProperty("box").boundsValue = skin.localBounds;
                Field("box");
            }
            else
                using (new EditorGUI.DisabledScope(true))
                    EditorGUILayout.BoundsField("Local Bounds", skin.localBounds);
            Field("materials");
            blendShapes = EditorGUILayout.Foldout(blendShapes, "BlendShapes", true);
            if (blendShapes)
            {
                var weights = serializedObject.FindProperty("blendWeights");
                using (new EditorGUI.IndentLevelScope())
                    for (int i = 0; i < skin.Model.morphs.Length && i < weights.arraySize; i++)
                        if (skin.Model.morphs[i].type == 1)
                            EditorGUILayout.Slider(weights.GetArrayElementAtIndex(i), 0, 100, new GUIContent(skin.Model.morphNames[i]));
            }
            lighting = EditorGUILayout.Foldout(lighting, "Lighting, Probes and Sorting", true);
            if (lighting)
            {
                Field("shadowCastingMode");
                Field("receiveShadows");
                Field("lightProbeUsage");
                Field("reflectionProbeUsage");
                Field("renderingLayerMask");
                Field("motionVectorGenerationMode");
                Field("rendererPriority");
                Field("sortingLayerID");
                Field("sortingOrder");
            }
            Field("forceRenderingOff");
            Field("lodGroup");
            if (skin.lodGroup)
                Field("lodIndex");
            expanded = EditorGUILayout.Foldout(expanded, skin.gpuSkinning ? "MMD Skinning · GPU" : "MMD Skinning · Burst CPU", true);
            if (expanded)
            {
                Field("forceCPU");
                EditorGUILayout.LabelField("Bones", skin.bones.Count.ToString());
                var list = serializedObject.FindProperty("overrides");
                if (list.arraySize == 0)
                {
                    if (GUILayout.Button("Override bone bindings"))
                    {
                        list.arraySize = skin.animator.Bones.Count;
                        for (int i = 0; i < list.arraySize; i++)
                            list.GetArrayElementAtIndex(i).objectReferenceValue = skin.animator.Bones[i];
                    }
                }
                else
                {
                    if (GUILayout.Button("Use animator bindings"))
                        list.arraySize = 0;
                    if (list.arraySize != 0)
                    {
                        list.arraySize = skin.Model.bones.Length;
                        list.isExpanded = EditorGUILayout.Foldout(list.isExpanded, "Bone bindings", true);
                        if (list.isExpanded)
                            for (int i = 0; i < list.arraySize; i++)
                                EditorGUILayout.PropertyField(list.GetArrayElementAtIndex(i), new GUIContent(skin.Model.boneNames[i]));
                    }
                }
                if (modes != skin.Model.deform)
                {
                    modes = skin.Model.deform;
                    System.Array.Clear(counts, 0, counts.Length);
                    foreach (byte mode in modes)
                        counts[mode]++;
                }
                for (int i = 0; i < counts.Length; i++)
                    EditorGUILayout.LabelField(labels[i], counts[i].ToString("N0"));
            }
            if (serializedObject.ApplyModifiedProperties())
                SceneView.RepaintAll();
        }
    }
}
