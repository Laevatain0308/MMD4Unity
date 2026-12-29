using UnityEditor;
using UnityEngine;

namespace MMD.Editor
{
    static class MmdCameraMenu
    {
        [MenuItem("GameObject/MMD/Camera", false, 10)]
        static void Create(MenuCommand command)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(MmdPluginPaths.AssetPath("../Runtime/Prefabs/MMD Camera.prefab"));
            if (!prefab)
            {
                Debug.LogError("MMD Camera.prefab is missing.");
                return;
            }
            var parent = command.context as GameObject;
            var root = (GameObject)(parent ? PrefabUtility.InstantiatePrefab(prefab, parent.transform)
                : PrefabUtility.InstantiatePrefab(prefab));
            GameObjectUtility.EnsureUniqueNameForSibling(root);
            Undo.RegisterCreatedObjectUndo(root, "Create MMD Camera");
            Selection.activeGameObject = root;
        }
    }
}
