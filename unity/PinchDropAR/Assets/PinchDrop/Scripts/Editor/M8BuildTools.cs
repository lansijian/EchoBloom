using System;
using System.IO;
using System.Reflection;
using GaussianSplatting.Editor;
using GaussianSplatting.Runtime;
using UnityEditor;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    public static class M8BuildTools
    {
        public static void ImportTinyAsset()
        {
            const string folder = "Assets/PinchDrop/UI/Resources";
            const string input = "Temp/EchoBloomTiny.ply";
            const int side = 8;
            using (var stream = File.Create(input))
            {
                var header = "ply\nformat binary_little_endian 1.0\nelement vertex " + side * side + "\n";
                foreach (var field in "x y z rot_0 rot_1 rot_2 rot_3 scale_0 scale_1 scale_2 opacity f_dc_0 f_dc_1 f_dc_2".Split(' '))
                    header += "property float " + field + "\n";
                var bytes = System.Text.Encoding.ASCII.GetBytes(header + "end_header\n");
                stream.Write(bytes, 0, bytes.Length);
                using var writer = new BinaryWriter(stream);
                for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++)
                {
                    float z = 0.08f * Mathf.Sin(x) * Mathf.Cos(y);
                    foreach (float value in new[] { (x - 3.5f) * 0.06f, (y - 3.5f) * 0.06f, z,
                                 1f, 0f, 0f, 0f, -3.55f, -3.55f, -3.55f, 2.2f,
                                 (x + 1) * 0.45f - 1.8f, 1.4f, (y + 1) * 0.45f - 1.8f })
                        writer.Write(value);
                }
            }
            var creator = ScriptableObject.CreateInstance<GaussianSplatAssetCreator>();
            try
            {
                var type = creator.GetType();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                type.GetField("m_InputFile", flags).SetValue(creator, input);
                type.GetField("m_OutputFolder", flags).SetValue(creator, folder);
                var quality = type.GetField("m_Quality", flags);
                quality.SetValue(creator, Enum.Parse(quality.FieldType, "VeryHigh"));
                type.GetMethod("CreateAsset", flags).Invoke(creator, null);
                var asset = AssetDatabase.LoadAssetAtPath<GaussianSplatAsset>(folder + "/EchoBloomTiny.asset");
                if (!asset || asset.splatCount != side * side) throw new InvalidOperationException("Tiny asset import failed.");
            }
            finally { UnityEngine.Object.DestroyImmediate(creator); }
        }

        public static void BuildWindows()
        {
            var path = Environment.GetEnvironmentVariable("ECHOBLOOM_WINDOWS_EXE");
            if (string.IsNullOrEmpty(path)) throw new InvalidOperationException("Set ECHOBLOOM_WINDOWS_EXE.");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var target = BuildTarget.StandaloneWindows64;
            var originalApi = PlayerSettings.GetGraphicsAPIs(target);
            bool originalAuto = PlayerSettings.GetUseDefaultGraphicsAPIs(target);
            try
            {
                PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
                PlayerSettings.SetGraphicsAPIs(target, new[] { UnityEngine.Rendering.GraphicsDeviceType.Vulkan });
                var report = BuildPipeline.BuildPlayer(new[] { "Assets/PinchDrop/Scenes/Main.unity" },
                    path, target, BuildOptions.None);
                if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
                    throw new InvalidOperationException("Windows build failed: " + report.summary.result);
            }
            finally
            {
                PlayerSettings.SetGraphicsAPIs(target, originalApi);
                PlayerSettings.SetUseDefaultGraphicsAPIs(target, originalAuto);
                AssetDatabase.SaveAssets();
            }
        }
    }
}
