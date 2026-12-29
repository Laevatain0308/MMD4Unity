using System;
using System.IO;
using System.Runtime.CompilerServices;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace MMD.Editor
{
    internal static class MmdPluginPaths
    {
        internal static string FullPath(string relativePath, [CallerFilePath] string sourceFile = "")
        {
            if (string.IsNullOrEmpty(relativePath) || string.IsNullOrEmpty(sourceFile))
                return null;
            string dir = Path.GetDirectoryName(sourceFile);
            if (string.IsNullOrEmpty(dir))
                return null;
            return Path.GetFullPath(Path.Combine(dir, relativePath)).Replace('\\', '/');
        }

        internal static string AssetPath(string relativePath, [CallerFilePath] string sourceFile = "")
        {
            string full = FullPath(relativePath, sourceFile);
            if (string.IsNullOrEmpty(full))
                return null;
            string dataPath = Path.GetFullPath(Application.dataPath).Replace('\\', '/').TrimEnd('/');
            var cmp = Application.platform == RuntimePlatform.LinuxEditor
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;
            if (full.StartsWith(dataPath + "/", cmp))
                return "Assets" + full.Substring(dataPath.Length);
            var pkg = PackageInfo.FindForAssembly(typeof(MmdPluginPaths).Assembly);
            if (pkg != null && TryMapPackagePath(full, pkg, cmp, out string mapped))
                return mapped;
            foreach (var p in PackageInfo.GetAllRegisteredPackages())
                if (TryMapPackagePath(full, p, cmp, out mapped))
                    return mapped;
            string packagesRoot = Path.GetFullPath(Path.Combine(dataPath, "..", "Packages")).Replace('\\', '/').TrimEnd('/');
            if (full.StartsWith(packagesRoot + "/", cmp))
                return "Packages" + full.Substring(packagesRoot.Length);
            return null;
        }

        static bool TryMapPackagePath(string full, PackageInfo pkg, StringComparison cmp, out string assetPath)
        {
            assetPath = null;
            if (string.IsNullOrEmpty(pkg.resolvedPath) || string.IsNullOrEmpty(pkg.assetPath))
                return false;
            string root = Path.GetFullPath(pkg.resolvedPath).Replace('\\', '/').TrimEnd('/');
            if (!full.StartsWith(root + "/", cmp))
                return false;
            assetPath = pkg.assetPath.TrimEnd('/') + full.Substring(root.Length);
            return true;
        }
    }
}
