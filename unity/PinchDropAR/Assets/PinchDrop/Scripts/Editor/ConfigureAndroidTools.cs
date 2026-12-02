using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    /// <summary>
    /// 配置 Unity Android 外部工具链路径（batchmode 友好）。
    ///
    /// 背景（R257 实测）：本机 Unity 2022.3.62f3c1 只安装了 Android Build Support 基础模块，
    /// SDK/NDK/OpenJDK 子组件未装（它们是独立安装器）。改用机器上已有的：
    ///   SDK  = D:\Android\Sdk            （platforms android-34 + build-tools 34.0.0）
    ///   NDK  = D:\Android\Sdk\ndk\23.2.8568313  （Google NDK r23c）
    ///   JDK  = D:\Unity\tools\jdk-11     （Temurin OpenJDK 11）
    ///
    /// Unity 2022.3 对 NDK 只做结构校验（Bee.Toolchain.Android.dll 中仅有
    /// "Android NDK missing" / "NDK LLVM bin utils not found" / "NDK C++ STL folder not found"
    /// 等结构检查，无版本号比对），故官方 NDK r23c 可用。
    ///
    /// 用反射定位设置类型，避免硬编码 API 名（中国版/不同小版本 API 名有差异）。
    /// </summary>
    public static class ConfigureAndroidTools
    {
        // 候选路径按优先级排列；第一个存在的目录胜出。
        // NDK 必须是 r23b (23.1.7779620)：Unity 2022.3 硬校验版本号，
        // r23c (23.2.8568313) 会被拒（R259 实测报错原文：
        // "NDK 23.2.8568313 detected. Unity requires NDK r23b (64-bit) (23.1.7779620)"）。
        static readonly string[] SdkCandidates = {
            @"D:\Android\Sdk",
            @"D:\Unity\Editor\Data\PlaybackEngines\AndroidPlayer\SDK",
        };
        static readonly string[] NdkCandidates = {
            @"D:\Android\Sdk\ndk\23.1.7779620",
            @"D:\Android\Sdk\ndk\23.2.8568313",
            @"D:\Unity\Editor\Data\PlaybackEngines\AndroidPlayer\NDK",
        };
        static readonly string[] JdkCandidates = {
            @"D:\Unity\tools\jdk-11",
            @"D:\Android\Android Studio\jbr",
            @"D:\Unity\Editor\Data\PlaybackEngines\AndroidPlayer\OpenJDK",
        };

        public static void Setup()
        {
            var sdk = FirstExisting(SdkCandidates);
            var ndk = FirstExisting(NdkCandidates);
            var jdk = FirstExisting(JdkCandidates);

            if (sdk == null) Debug.LogError("[ConfigureAndroidTools] 未找到 Android SDK");
            if (ndk == null) Debug.LogError("[ConfigureAndroidTools] 未找到 Android NDK");
            if (jdk == null) Debug.LogError("[ConfigureAndroidTools] 未找到 JDK");

            // 环境变量兜底：Unity 的 Android 工具链也读 ANDROID_HOME / ANDROID_NDK_ROOT / JAVA_HOME
            if (sdk != null) Environment.SetEnvironmentVariable("ANDROID_HOME", sdk);
            if (sdk != null) Environment.SetEnvironmentVariable("ANDROID_SDK_ROOT", sdk);
            if (ndk != null) Environment.SetEnvironmentVariable("ANDROID_NDK_ROOT", ndk);
            if (ndk != null) Environment.SetEnvironmentVariable("ANDROID_NDK_HOME", ndk);
            if (jdk != null) Environment.SetEnvironmentVariable("JAVA_HOME", jdk);

            int applied = 0;
            if (sdk != null) applied += TrySet("sdkRootPath", sdk) + TrySet("sdkRoot", sdk) + TrySet("AndroidSDKPath", sdk);
            if (ndk != null) applied += TrySet("ndkRootPath", ndk) + TrySet("ndkRoot", ndk) + TrySet("NDKPath", ndk);
            if (jdk != null) applied += TrySet("jdkRootPath", jdk) + TrySet("jdkRoot", jdk) + TrySet("JdkPath", jdk);

            Debug.Log($"[ConfigureAndroidTools] sdk={sdk ?? "<none>"} ndk={ndk ?? "<none>"} jdk={jdk ?? "<none>"} (setters applied={applied})");
        }

        static string FirstExisting(IEnumerable<string> paths)
        {
            foreach (var p in paths)
                if (!string.IsNullOrEmpty(p) && System.IO.Directory.Exists(p))
                    return p;
            return null;
        }

        /// <summary>在所有已加载程序集中查找含指定静态属性的类型并赋值。返回成功次数。</summary>
        static int TrySet(string propName, string value)
        {
            int n = 0;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException) { continue; }
                foreach (var t in types)
                {
                    PropertyInfo pi;
                    try { pi = t.GetProperty(propName, BindingFlags.Public | BindingFlags.Static); }
                    catch { continue; }
                    if (pi == null || !pi.CanWrite || pi.SetMethod == null) continue;
                    // 不要求 static class：AndroidExternalToolsSettings 是普通类（R259 实测漏掉的原因）
                    try
                    {
                        object v = value;
                        if (pi.PropertyType == typeof(Uri)) v = new Uri(value);
                        else if (pi.PropertyType != typeof(string))
                        {
                            var conv = System.ComponentModel.TypeDescriptor.GetConverter(pi.PropertyType);
                            if (conv != null && conv.CanConvertFrom(typeof(string))) v = conv.ConvertFromString(value);
                            else continue;
                        }
                        pi.SetValue(null, v, null);
                        Debug.Log($"[ConfigureAndroidTools] {t.FullName}.{propName} = {value}");
                        n++;
                    }
                    catch (Exception ex)
                    {
                        var inner = ex.InnerException != null ? " | inner: " + ex.InnerException.GetType().Name + ": " + ex.InnerException.Message : "";
                        Debug.LogWarning($"[ConfigureAndroidTools] set {t.FullName}.{propName} failed: {ex.Message}{inner}");
                    }
                }
            }
            return n;
        }
    }
}
