using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using MMD.Runtime.Assets;
using MMD.Editor.Importers;

namespace MMD.Editor.Inspectors
{
    // Avoid expanding hundreds of thousands of SerializedProperties in the Inspector.
    sealed class RecordBrowser
    {
        readonly Dictionary<string, int> indices = new Dictionary<string, int>();
        public void Draw(MmdAsset asset)
        {
            if (!asset)
                return;
            EditorGUILayout.LabelField("MMD", $"{asset.parsedBytes:N0} / {asset.sourceBytes:N0} bytes");
            foreach (string message in asset.warnings)
                EditorGUILayout.HelpBox(message, MessageType.Warning);
            Fields(asset);
        }

        void Fields(object item)
        {
            foreach (var field in item.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (field.IsNotSerialized || field.Name is "sourceBytes" or "deform" or "visibilityOrder" or "warnings" or "parsedBytes")
                    continue;
                string label = ObjectNames.NicifyVariableName(field.Name);
                object value = field.GetValue(item);
                if (value is Array rows)
                {
                    if (field.Name is "bones" or "morphs" or "materials" or "rigidBodies" or "joints" or "softBodies" or "visibility" or "sdef")
                    {
                        EditorGUILayout.LabelField(label, rows.Length.ToString("N0"));
                        continue;
                    }
                    if (!indices.TryGetValue(label, out int index))
                        index = -1;
                    if (rows.Length == 0)
                    {
                        EditorGUILayout.LabelField(label, "0");
                        continue;
                    }
                    if (!EditorGUILayout.Foldout(index >= 0, $"{label}  [{rows.Length:N0}]", true))
                    {
                        indices[label] = -1;
                        continue;
                    }
                    EditorGUI.indentLevel++;
                    index = EditorGUILayout.IntSlider("Index", Math.Max(0, index), 0, rows.Length - 1);
                    indices[label] = index;
                    Show("Value", rows.GetValue(index));
                    EditorGUI.indentLevel--;
                }
                else
                    Show(label, value);
            }
        }

        void Show(string label, object value)
        {
            if (value is UnityEngine.Object obj)
                EditorGUILayout.ObjectField(label, obj, obj.GetType(), false);
            else if (value != null && value.GetType().Namespace == typeof(MmdAsset).Namespace)
            {
                EditorGUILayout.LabelField(label, EditorStyles.boldLabel);
                EditorGUI.indentLevel++;
                Fields(value);
                EditorGUI.indentLevel--;
            }
            else
            {
                string text = value is IFormattable number ? number.ToString(value.GetType().IsPrimitive && !(value is float) ? null : "G9", null) : value?.ToString();
                EditorGUILayout.LabelField(label, text, EditorStyles.wordWrappedLabel);
            }
        }
    }

    [CustomEditor(typeof(MmdAsset), true)]
    sealed class MmdInspector : UnityEditor.Editor
    {
        readonly RecordBrowser browser = new RecordBrowser();
        public override void OnInspectorGUI() => browser.Draw((MmdAsset)target);
    }

    [CustomEditor(typeof(PmxImporter))]
    class PmxInspector : ScriptedImporterEditor
    {
        readonly RecordBrowser browser = new RecordBrowser();
        protected override bool needsApplyRevert => false;
        public override void OnInspectorGUI() =>
            browser.Draw(AssetDatabase.LoadAssetAtPath<MmdAsset>(((AssetImporter)target).assetPath));
    }

    [CustomEditor(typeof(VmdImporter))]
    sealed class VmdInspector : PmxInspector
    {
        protected override bool needsApplyRevert => true;
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("encoding"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("fullIkNames"));
            serializedObject.ApplyModifiedProperties();
            base.OnInspectorGUI();
            ApplyRevertGUI();
        }
    }
}
