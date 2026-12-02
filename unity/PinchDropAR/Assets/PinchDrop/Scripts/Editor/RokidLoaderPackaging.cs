using System;
using System.IO;
using UnityEditor.Android;
using UnityEditor.PackageManager;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    // The locked Rokid and Unity OpenXR packages supply an AAR with the same
    // filename. Unity stages only one by that name; the stock one lacks Rokid JNI.
    public sealed class RokidLoaderPackaging : IPostGenerateGradleAndroidProject
    {
        const string RokidPackage = "com.rokid.openxr";
        const string RelativeAar = "Runtime/Android/openxr_loader.aar";
        public int callbackOrder => 1000;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            var package = PackageInfo.FindForAssetPath($"Packages/{RokidPackage}/{RelativeAar}");
            if (package == null || package.name != RokidPackage || package.version != "3.0.3")
                throw new InvalidOperationException("Expected the locked Rokid OpenXR 3.0.3 package.");

            string source = Path.Combine(package.resolvedPath, RelativeAar);
            string target = Path.Combine(path, "libs", "openxr_loader.aar");
            if (!File.Exists(source) || !File.Exists(target))
                throw new FileNotFoundException("Rokid or staged OpenXR loader AAR is missing.");

            File.Copy(source, target, true);
            Debug.Log("[EchoBloom Android] Staged openxr_loader.aar from com.rokid.openxr 3.0.3");
        }
    }
}
