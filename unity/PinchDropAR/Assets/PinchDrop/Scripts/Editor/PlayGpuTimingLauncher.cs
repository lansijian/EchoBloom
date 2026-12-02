using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    // R287: enter play mode so PlayGpuTimingProbe can ask FrameTimingManager for GPU frame times.
    // No -quit on the command line: EnterPlaymode is asynchronous and -quit would kill the editor
    // before play mode begins.
    public static class PlayGpuTimingLauncher
    {
        public static void Run()
        {
            var proj = Directory.GetParent(Application.dataPath).FullName;
            var res = Path.Combine(proj, "gpu_timing_result.txt");

            try { if (File.Exists(res)) File.Delete(res); } catch { }
            Environment.SetEnvironmentVariable("PINCH_GPU_RESULT", res);

            var scene = "Assets/PinchDrop/Scenes/Main.unity";
            if (!File.Exists(Path.Combine(proj, scene)))
            {
                Debug.LogError("[GpuTimingLauncher] scene missing: " + scene);
                EditorApplication.Exit(2);
                return;
            }

            EditorSceneManager.OpenScene(scene, OpenSceneMode.Single);
            Debug.Log("[GpuTimingLauncher] entering play mode, result -> " + res);
            EditorApplication.EnterPlaymode();
        }
    }
}
