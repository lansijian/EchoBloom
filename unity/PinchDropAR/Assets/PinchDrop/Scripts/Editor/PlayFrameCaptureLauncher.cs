using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    // M7: batchmode entry that enters play mode with PlayFrameCaptureProbe armed.
    // Same shape as PlayPixelProbeLauncher: set env var, open scene, EnterPlaymode, no -quit.
    public static class PlayFrameCaptureLauncher
    {
        public static void RunSpatial()
        {
            EditorSceneManager.OpenScene("Assets/PinchDrop/Scenes/Main.unity", OpenSceneMode.Single);
            EditorApplication.EnterPlaymode();
        }

        public static void Run()
        {
            var proj = Directory.GetParent(Application.dataPath).FullName;
            var dir = Environment.GetEnvironmentVariable("PINCH_FRAME_CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir))
                dir = Path.Combine(proj, "m7_capture_out");

            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            Environment.SetEnvironmentVariable("PINCH_FRAME_CAPTURE", dir);

            var scene = "Assets/PinchDrop/Scenes/Main.unity";
            if (!File.Exists(Path.Combine(proj, scene)))
            {
                Debug.LogError("[FrameCaptureLauncher] scene missing: " + scene);
                EditorApplication.Exit(2);
                return;
            }

            EditorSceneManager.OpenScene(scene, OpenSceneMode.Single);
            Debug.Log("[FrameCaptureLauncher] entering play mode, captures -> " + dir);
            EditorApplication.EnterPlaymode();
        }
    }
}
