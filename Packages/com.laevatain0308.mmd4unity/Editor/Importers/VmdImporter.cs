using UnityEngine.Scripting.APIUpdating;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using MMD.Runtime.Assets;
using MMD.Editor.Readers;
using MMD.Editor.Naming;

namespace MMD.Editor.Importers
{
    [MovedFrom("MMD.Editor")]
    [ScriptedImporter(8, "vmd")]
    public sealed class VmdImporter : ScriptedImporter
    {
        [Tooltip("Use 20 bytes for IK comparison. Track keys use significant bytes from the full field.")]
        public bool fullIkNames;
        public VmdEncoding encoding = VmdEncoding.CP932;
        public override void OnImportAsset(AssetImportContext ctx)
        {
            var data = MmdReader.Parse<VmdAsset>(File.ReadAllBytes(ctx.assetPath), encoding, fullIkNames);
            foreach (string warning in data.warnings)
                ctx.LogImportWarning(warning);
            var icon = EditorGUIUtility.ObjectContent(null, typeof(AnimationClip)).image as Texture2D;
            ctx.AddObjectToAsset("motion", data, icon);
            ctx.SetMainObject(data);
        }
    }
}
