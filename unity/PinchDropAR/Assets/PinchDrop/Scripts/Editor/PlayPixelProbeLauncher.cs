using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    // R279: enter play mode so PlayPixelProbe can measure Gather / Reveal / Shown.
    // Sets the env var the runtime probe looks for, then enters play mode.
    // No -quit on the command line: EnterPlaymode is asynchronous.
    public static class PlayPixelProbeLauncher
    {
        public static void Run()
        {
            var proj = Directory.GetParent(Application.dataPath).FullName;
            var res = Path.Combine(proj, "pixel_probe_play_result.txt");

            try { if (File.Exists(res)) File.Delete(res); } catch { }
            Environment.SetEnvironmentVariable("PINCH_PIXEL_RESULT", res);

            var scene = "Assets/PinchDrop/Scenes/Main.unity";
            if (!File.Exists(Path.Combine(proj, scene)))
            {
                Debug.LogError("[PlayPixelLauncher] scene missing: " + scene);
                EditorApplication.Exit(2);
                return;
            }

            EditorSceneManager.OpenScene(scene, OpenSceneMode.Single);
            Debug.Log("[PlayPixelLauncher] entering play mode, result -> " + res);
            EditorApplication.EnterPlaymode();
        }
    }
}
