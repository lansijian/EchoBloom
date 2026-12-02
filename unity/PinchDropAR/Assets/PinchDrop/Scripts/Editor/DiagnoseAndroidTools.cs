using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    /// <summary>
    /// 一次性诊断：dump Android 外部工具链（SDK/NDK/JDK）的设置 API 与当前生效值。
    /// 用法：Unity -batchmode -quit -executeMethod PinchDrop.EditorTools.DiagnoseAndroidTools.Dump
    /// </summary>
    public static class DiagnoseAndroidTools
    {
        public static void Dump()
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException) { continue; }
                foreach (var t in types)
                {
                    if (t.FullName == null) continue;
                    if (t.FullName.IndexOf("Android", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (!(t.FullName.IndexOf("ExternalTool", StringComparison.OrdinalIgnoreCase) >= 0
                          || t.FullName.IndexOf("Sdk", StringComparison.OrdinalIgnoreCase) >= 0
                          || t.FullName.IndexOf("Ndk", StringComparison.OrdinalIgnoreCase) >= 0
                          || t.FullName.IndexOf("Jdk", StringComparison.OrdinalIgnoreCase) >= 0))
                        continue;

                    var staticProps = t.GetProperties(BindingFlags.Public | BindingFlags.Static)
                        .Where(p => p.PropertyType == typeof(string))
                        .ToList();
                    if (staticProps.Count == 0) continue;

                    Debug.Log("[DiagT] TYPE " + t.FullName + " (static string props: " + staticProps.Count + ")");
                    foreach (var p in staticProps)
                    {
                        string val;
                        try { val = (string)p.GetValue(null, null); } catch (Exception ex) { val = "<throw:" + ex.Message.Split('\n')[0] + ">"; }
                        Debug.Log("[DiagT]   " + p.Name + " (writable=" + p.CanWrite + ") = " + val);
                    }
                }
            }

            // 环境变量当前值
            foreach (var k in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT", "ANDROID_NDK_ROOT", "JAVA_HOME" })
                Debug.Log("[DiagT] env " + k + " = " + (Environment.GetEnvironmentVariable(k) ?? "<null>"));
        }
    }
}
