using System;
using System.Collections.Generic;
using System.IO;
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

    /// <summary>
    /// Unity FBX (ModelImporterEditor) styled tabbed inspector for PMX assets.
    /// Tabs: Model | Rig | Materials, with native Extract Materials and Apply/Revert Remap workflow.
    /// </summary>
    [CustomEditor(typeof(PmxImporter))]
    sealed class PmxInspector : ScriptedImporterEditor
    {
        const string ActiveTabPrefKey = "MMD.PmxInspector.ActiveTab";

        static class Styles
        {
            public static readonly GUIContent[] Tabs =
            {
                EditorGUIUtility.TrTextContent("Model"),
                EditorGUIUtility.TrTextContent("Rig"),
                EditorGUIUtility.TrTextContent("Materials")
            };

            public static readonly GUIContent SceneHeader = EditorGUIUtility.TrTextContent("Scene");
            public static readonly GUIContent GeometryHeader = EditorGUIUtility.TrTextContent("Geometry");
            public static readonly GUIContent MetadataHeader = EditorGUIUtility.TrTextContent("Metadata");
            public static readonly GUIContent RigHeader = EditorGUIUtility.TrTextContent("Skeleton & Morphs");
            public static readonly GUIContent PhysicsHeader = EditorGUIUtility.TrTextContent("Physics");

            public static readonly GUIContent ShaderPreset = EditorGUIUtility.TrTextContent("Shader Preset", "Built-in MMD shader preset used when Custom Shader is empty.");
            public static readonly GUIContent Shader = EditorGUIUtility.TrTextContent("Custom Shader", "Optional override shader. Takes priority over Shader Preset when assigned.");
            public static readonly GUIContent MaterialsLabel = EditorGUIUtility.TrTextContent("Materials", "");
            public static readonly GUIContent ExtractMaterials = EditorGUIUtility.TrTextContent("Extract Materials...", "Click on this button to extract the embedded materials.");
            public static readonly GUIContent OnDemandRemap = EditorGUIUtility.TrTextContent("On Demand Remap", "");
            public static readonly GUIContent RemappedMaterials = EditorGUIUtility.TrTextContent("Remapped Materials", "Materials currently assigned to each PMX material slot.");
            public static readonly string EmbeddedHelp = "Materials are embedded inside the imported asset.\nMaterial assignments can be remapped below.";
            public static readonly string AllExternalHelp = "All material slots are assigned to external assets.\nClear any slot and click Apply to restore its embedded material.";

            static GUIStyle tabStyle;
            public static GUIStyle TabStyle => tabStyle ??= new GUIStyle("LargeButton")
            {
                fixedHeight = 22f,
                padding = new RectOffset(14, 14, 2, 2)
            };
        }

        readonly RecordBrowser browser = new RecordBrowser();
        readonly Dictionary<AssetImporter.SourceAssetIdentifier, Material> pendingRemaps = new();
        readonly Dictionary<string, Material> embeddedMaterials = new();
        int activeTab;
        bool remapsDirty;
        bool showRawData;
        bool showDiagnostics;
        bool showMaterialList = true;
        int[] deformCounts;

        protected override bool needsApplyRevert => true;

        public override void OnEnable()
        {
            base.OnEnable();
            activeTab = Mathf.Clamp(EditorPrefs.GetInt(ActiveTabPrefKey, 0), 0, Styles.Tabs.Length - 1);
            SyncPendingRemaps();
        }

        public override bool HasModified() => base.HasModified() || remapsDirty;

        public override void DiscardChanges()
        {
            base.DiscardChanges();
            SyncPendingRemaps();
        }

        protected override void Apply()
        {
            if (remapsDirty && target is PmxImporter importer)
            {
                var current = importer.GetExternalObjectMap();
                foreach (var kv in current)
                    if (kv.Key.type == typeof(Material) && !pendingRemaps.ContainsKey(kv.Key))
                        importer.RemoveRemap(kv.Key);
                foreach (var kv in pendingRemaps)
                {
                    if (kv.Value)
                        importer.AddRemap(kv.Key, kv.Value);
                    else
                        importer.RemoveRemap(kv.Key);
                }
                remapsDirty = false;
            }
            base.Apply();
            SyncPendingRemaps();
        }

        void SyncPendingRemaps()
        {
            pendingRemaps.Clear();
            embeddedMaterials.Clear();
            remapsDirty = false;
            if (target is not PmxImporter importer)
                return;
            foreach (var kv in importer.GetExternalObjectMap())
                if (kv.Key.type == typeof(Material) && kv.Value is Material mat && mat)
                    pendingRemaps[kv.Key] = mat;
            foreach (var obj in AssetDatabase.LoadAllAssetsAtPath(importer.assetPath))
                if (obj is Material mat && AssetDatabase.IsSubAsset(mat))
                    embeddedMaterials[mat.name] = mat;
        }

        bool HasEmbeddedMaterialSlot(PmxImporter importer, PmxAsset pmx)
        {
            if (!pmx || pmx.materials == null || pmx.materials.Length == 0)
                return false;
            for (int i = 0; i < pmx.materials.Length; i++)
            {
                string matName = PmxImporter.MaterialAssetName(i, pmx.materials[i]);
                var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), matName);
                if (!pendingRemaps.TryGetValue(id, out var external) || !external)
                {
                    if (embeddedMaterials.TryGetValue(matName, out var emb) && emb)
                        return true;
                }
            }
            return false;
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            DrawTabBar();
            EditorGUILayout.Space(6f);

            var importer = (PmxImporter)target;
            var pmx = LoadPmxAsset(importer.assetPath);

            switch (activeTab)
            {
                case 0:
                    DrawModelTab(pmx);
                    break;
                case 1:
                    DrawRigTab(pmx);
                    break;
                case 2:
                    DrawMaterialsTab(importer, pmx);
                    break;
            }

            EditorGUILayout.Space(6f);
            serializedObject.ApplyModifiedProperties();
            ApplyRevertGUI();
        }

        void DrawTabBar()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                EditorGUI.BeginChangeCheck();
                int next = GUILayout.Toolbar(activeTab, Styles.Tabs, Styles.TabStyle, GUI.ToolbarButtonSize.FitToContents);
                if (EditorGUI.EndChangeCheck())
                {
                    activeTab = next;
                    EditorPrefs.SetInt(ActiveTabPrefKey, activeTab);
                }
                GUILayout.FlexibleSpace();
            }
        }

        void DrawModelTab(PmxAsset pmx)
        {
            if (!pmx)
            {
                EditorGUILayout.HelpBox("PMX asset data is not available.", MessageType.Warning);
                return;
            }

            EditorGUILayout.LabelField(Styles.SceneHeader, EditorStyles.boldLabel);
            EditorGUILayout.LabelField("PMX Version", pmx.version.ToString("0.0"));
            EditorGUILayout.LabelField("Source Bytes", $"{pmx.parsedBytes:N0} / {pmx.sourceBytes:N0}");

            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField(Styles.GeometryHeader, EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(PmxImporter.tangents)));
            EditorGUILayout.LabelField("Vertices", pmx.vertexCount.ToString("N0"));
            EditorGUILayout.LabelField("Triangles", (pmx.indexCount / 3).ToString("N0"));
            EditorGUILayout.LabelField("SubMeshes", (pmx.materials?.Length ?? 0).ToString("N0"));
            EditorGUILayout.LabelField("Extra UV Channels", pmx.extraUVCount.ToString());
            EditorGUILayout.LabelField("Textures", pmx.textureCount.ToString("N0"));

            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField(Styles.MetadataHeader, EditorStyles.boldLabel);
            if (!string.IsNullOrEmpty(pmx.title.local))
                EditorGUILayout.LabelField("Name", pmx.title.local, EditorStyles.wordWrappedLabel);
            if (!string.IsNullOrEmpty(pmx.title.english))
                EditorGUILayout.LabelField("English Name", pmx.title.english, EditorStyles.wordWrappedLabel);

            if (pmx.warnings != null && pmx.warnings.Length > 0)
            {
                EditorGUILayout.Space(4f);
                foreach (string w in pmx.warnings)
                    EditorGUILayout.HelpBox(w, MessageType.Warning);
            }

            EditorGUILayout.Space(4f);
            showRawData = EditorGUILayout.Foldout(showRawData, "Raw PMX Data", true);
            if (showRawData)
            {
                EditorGUI.indentLevel++;
                browser.Draw(pmx);
                EditorGUI.indentLevel--;
            }
        }

        void DrawRigTab(PmxAsset pmx)
        {
            if (!pmx)
            {
                EditorGUILayout.HelpBox("PMX rig data is not available.", MessageType.Warning);
                return;
            }

            EditorGUILayout.LabelField(Styles.RigHeader, EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Bones", (pmx.bones?.Length ?? 0).ToString("N0"));
            EditorGUILayout.LabelField("Morphs", (pmx.morphs?.Length ?? 0).ToString("N0"));

            if (pmx.deform != null && pmx.deform.Length > 0)
            {
                if (deformCounts == null)
                {
                    deformCounts = new int[5];
                    foreach (byte mode in pmx.deform)
                        if (mode < deformCounts.Length)
                            deformCounts[mode]++;
                }
                EditorGUILayout.LabelField("Skinning",
                    $"BDEF1 {deformCounts[0]:N0} · BDEF2 {deformCounts[1]:N0} · BDEF4 {deformCounts[2]:N0} · SDEF {deformCounts[3]:N0} · QDEF {deformCounts[4]:N0}",
                    EditorStyles.wordWrappedLabel);
            }

            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField(Styles.PhysicsHeader, EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Rigid Bodies", (pmx.rigidBodies?.Length ?? 0).ToString("N0"));
            EditorGUILayout.LabelField("Joints", (pmx.joints?.Length ?? 0).ToString("N0"));
            if (pmx.hasSoftBodySection)
                EditorGUILayout.LabelField("Soft Bodies", (pmx.softBodies?.Length ?? 0).ToString("N0"));

            int diagCount = pmx.nameDiagnostics?.Length ?? 0;
            if (diagCount > 0)
            {
                EditorGUILayout.Space(4f);
                showDiagnostics = EditorGUILayout.Foldout(showDiagnostics, $"Name Diagnostics ({diagCount})", true);
                if (showDiagnostics)
                {
                    EditorGUI.indentLevel++;
                    for (int i = 0; i < diagCount; i++)
                        EditorGUILayout.LabelField(pmx.nameDiagnostics[i], EditorStyles.wordWrappedLabel);
                    EditorGUI.indentLevel--;
                }
            }
        }

        void DrawMaterialsTab(PmxImporter importer, PmxAsset pmx)
        {
            var customShaderProp = serializedObject.FindProperty("customShader");
            using (new EditorGUI.DisabledScope(customShaderProp != null && customShaderProp.objectReferenceValue != null))
                EditorGUILayout.PropertyField(serializedObject.FindProperty("shaderPreset"), Styles.ShaderPreset);
            EditorGUILayout.PropertyField(customShaderProp, Styles.Shader);

            bool hasMaterials = pmx && pmx.materials != null && pmx.materials.Length > 0;
            bool canExtract = hasMaterials && !HasModified() && HasEmbeddedMaterialSlot(importer, pmx);

            using (new EditorGUI.DisabledScope(!canExtract))
            {
                Rect row = EditorGUILayout.GetControlRect();
                Rect fieldRect = EditorGUI.PrefixLabel(row, Styles.MaterialsLabel);
                if (GUI.Button(fieldRect, Styles.ExtractMaterials, EditorStyles.miniButton))
                    ExtractMaterials(importer);
            }

            if (hasMaterials)
            {
                bool anyEmbedded = HasEmbeddedMaterialSlot(importer, pmx);
                EditorGUILayout.HelpBox(anyEmbedded ? Styles.EmbeddedHelp : Styles.AllExternalHelp, MessageType.Info);
            }

            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField(Styles.OnDemandRemap, EditorStyles.boldLabel);

            if (!hasMaterials)
                return;

            showMaterialList = EditorGUILayout.Foldout(showMaterialList, Styles.RemappedMaterials, true);
            if (showMaterialList)
            {
                EditorGUI.indentLevel++;
                for (int i = 0; i < pmx.materials.Length; i++)
                {
                    string matName = PmxImporter.MaterialAssetName(i, pmx.materials[i]);
                    var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), matName);
                    pendingRemaps.TryGetValue(id, out var external);
                    embeddedMaterials.TryGetValue(matName, out var embedded);
                    Material displayed = external ? external : embedded;

                    EditorGUI.BeginChangeCheck();
                    var next = (Material)EditorGUILayout.ObjectField(matName, displayed, typeof(Material), false);
                    if (EditorGUI.EndChangeCheck())
                    {
                        bool isSameEmbedded = next && next == embedded;
                        bool isSubAssetOfThisPmx = next && AssetDatabase.GetAssetPath(next) == importer.assetPath;
                        if (!next || isSameEmbedded || isSubAssetOfThisPmx)
                        {
                            if (pendingRemaps.Remove(id))
                                remapsDirty = true;
                        }
                        else if (next != external)
                        {
                            pendingRemaps[id] = next;
                            remapsDirty = true;
                        }
                    }
                }
                EditorGUI.indentLevel--;
            }
        }

        static PmxAsset LoadPmxAsset(string assetPath)
        {
            foreach (var obj in AssetDatabase.LoadAllAssetsAtPath(assetPath))
                if (obj is PmxAsset pmx)
                    return pmx;
            return null;
        }

        void ExtractMaterials(PmxImporter importer)
        {
            string defaultDir = Path.GetDirectoryName(importer.assetPath);
            string selected = EditorUtility.OpenFolderPanel("Select Material Destination Folder", defaultDir, "");
            if (string.IsNullOrEmpty(selected))
                return;
            selected = selected.Replace('\\', '/');
            string dataPath = Application.dataPath.Replace('\\', '/');
            if (!selected.StartsWith(dataPath, StringComparison.OrdinalIgnoreCase))
            {
                EditorUtility.DisplayDialog("Invalid Folder", "Please select a folder inside the project's Assets directory.", "OK");
                return;
            }
            string destFolder = "Assets" + selected.Substring(dataPath.Length);

            var existingRemaps = importer.GetExternalObjectMap();
            var subAssets = AssetDatabase.LoadAllAssetsAtPath(importer.assetPath);
            int extracted = 0;
            foreach (var obj in subAssets)
            {
                if (obj is not Material mat || !AssetDatabase.IsSubAsset(mat))
                    continue;
                var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), mat.name);
                if (existingRemaps.TryGetValue(id, out var existing) && existing is Material ext && ext)
                    continue;
                string safeName = SanitizeFileName(mat.name);
                string targetPath = AssetDatabase.GenerateUniqueAssetPath($"{destFolder}/{safeName}.mat");
                var copy = new Material(mat) { name = mat.name };
                AssetDatabase.CreateAsset(copy, targetPath);
                var external = AssetDatabase.LoadAssetAtPath<Material>(targetPath);
                if (external)
                {
                    importer.AddRemap(id, external);
                    extracted++;
                }
            }
            if (extracted > 0)
            {
                AssetDatabase.SaveAssets();
                AssetDatabase.WriteImportSettingsIfDirty(importer.assetPath);
                AssetDatabase.ImportAsset(importer.assetPath, ImportAssetOptions.ForceUpdate);
                SyncPendingRemaps();
            }
        }

        static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return string.IsNullOrWhiteSpace(name) ? "Material" : name.Trim();
        }
    }

    [CustomEditor(typeof(VmdImporter))]
    sealed class VmdInspector : ScriptedImporterEditor
    {
        readonly RecordBrowser browser = new RecordBrowser();
        protected override bool needsApplyRevert => true;
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("encoding"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("fullIkNames"));
            serializedObject.ApplyModifiedProperties();
            browser.Draw(AssetDatabase.LoadAssetAtPath<MmdAsset>(((AssetImporter)target).assetPath));
            ApplyRevertGUI();
        }
    }
}
