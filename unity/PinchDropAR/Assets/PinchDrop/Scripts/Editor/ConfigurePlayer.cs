using UnityEditor;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    /// <summary>
    /// Android PlayerSettings（batchmode）：包名 / SDK 级别 / IL2CPP / ARM64。
    /// 注：构建 APK 还需 Unity 的 Android Build Support 模块（Unity Hub 安装）。
    /// </summary>
    public static class ConfigurePlayer
    {
        public static void Setup()
        {
            PlayerSettings.companyName = "PinchDropLab";
            PlayerSettings.productName = "PinchDrop AR";
            PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, "com.pinchdrop.arstudio");
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.stripEngineCode = true;
            AssetDatabase.SaveAssets();
            Debug.Log("[ConfigurePlayer] Android player settings done: com.pinchdrop.arstudio, minSdk 29, IL2CPP, ARM64");
        }
    }
}
