#if UNITY_EDITOR || UNITY_STANDALONE_WIN
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using GaussianSplatting.Runtime;

namespace PinchDrop
{
    // Desktop-only scripted evidence. Capture the actual player camera, including the
    // same quad HUD, particle system, FSM and high-resolution UGS assets as gameplay.
    sealed class ImmersivePlayerCapture : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Attach()
        {
            string output = Environment.GetEnvironmentVariable("ECHOBLOOM_M94_CAPTURE");
            if (string.IsNullOrEmpty(output)) return;
            var probe = new GameObject("EchoBloom M9.4 desktop capture").AddComponent<ImmersivePlayerCapture>();
            probe.StartCoroutine(probe.Run(output));
        }

        float deadline;
        void Update()
        {
            if (deadline > 0 && Time.realtimeSinceStartup > deadline)
            {
                Debug.LogError("[M94Capture] timeout");
                Exit(3);
            }
        }

        IEnumerator Run(string output)
        {
            deadline = Time.realtimeSinceStartup + 90f;
            var scene = FindObjectOfType<PinchSceneController>();
            var input = FindObjectOfType<PinchInputState>();
            var camera = Camera.main;
            if (!scene || !input || !camera) { Exit(2); yield break; }
            input.enabled = false;
            input.Right.Source = PinchSource.ScriptedReplay;
            input.Right.Update(-1f, false, Vector3.zero, 0.016f);
            while (!scene.ConfigurationReady || !QuadHud.Instance) yield return null;
            if (camera.TryGetComponent<Rokid.UXR.Module.RKCameraRig>(out var rig)) rig.enabled = false;
            input.Right.lostTimeout = 0.4f;
            var baseEye = new Vector3(0f, 1.35f, 0.5f);
            Quaternion view = Quaternion.LookRotation(Vector3.back);
            camera.transform.SetPositionAndRotation(baseEye, view);
            camera.fieldOfView = 25.8f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.065f, 0.085f, 0.115f);
            camera.allowMSAA = false;
            QualitySettings.antiAliasing = 0;
            if (scene.sceneIndex != 1) scene.ApplySceneIndex(1);
            Vector3 palm = baseEye + view * new Vector3(0.12f, -0.07f, 0.48f);
            Directory.CreateDirectory(output);
            var trace = new List<string> { $"DESKTOP {SystemInfo.graphicsDeviceType} fov={camera.fieldOfView:F1} scripted input, true asset rendering" };
            using var scratch = new CaptureSurface();
            yield return null;
            Snap("01_start_extend");
            if (scene.ExperienceTip() != "guide_extend") { Exit(4); yield break; }
            float start = Time.unscaledTime;
            while (Time.unscaledTime - start < 3.2f) yield return null;
            if (scene.ExperienceTip() != "guide_extend") { Exit(4); yield break; }
            Feed(0.09f);
            yield return null;
            Snap("02_hand_detected");
            if (scene.ExperienceTip() != "guide_pinch") { Exit(4); yield break; }
            Feed(0.012f);
            yield return null;
            Snap("03_gather");
            input.Right.Update(-1f, false, palm, 0.5f);
            if (scene.Phase != PinchSceneController.PinchPhase.ShowPhoto) { Exit(4); yield break; }
            trace.Add("Tracking loss cancelled, first-run teaching retained.");
            Feed(0.09f);
            Feed(0.012f);
            yield return new WaitForSecondsRealtime(0.48f);
            Snap("04_release_cue");
            Feed(0.09f);
            while (scene.Phase != PinchSceneController.PinchPhase.Reveal) yield return null;
            yield return new WaitForSecondsRealtime(0.8f);
            Snap("05_reveal");
            while (scene.Phase != PinchSceneController.PinchPhase.Shown) yield return null;
            yield return null;
            Snap("06_waterfall_preview");
            GaussianSplatRenderer.ForceLegacyEyeFlip = true;
            Snap("06b_legacy_y_flip_control");
            GaussianSplatRenderer.ForceLegacyEyeFlip = false;
            scene.ConfirmReleased(0.15f);
            yield return null;
            Snap("07_menu_explore");
            scene.ConfirmReleased(0.8f);
            if (!scene.Immersive) { Exit(4); yield break; }
            while (scene.ExploreChanging) yield return null;
            var locked = scene.PlacementRenderer.localToWorldMatrix;
            var offsets = new[] { Vector3.zero, new Vector3(-0.22f, 0f, 0.3f), new Vector3(0.25f, 0f, 0.58f) };
            for (int i = 0; i < offsets.Length; i++)
            {
                camera.transform.position = baseEye + view * offsets[i];
                yield return null;
                if (scene.PlacementRenderer.localToWorldMatrix != locked) { Exit(4); yield break; }
                Snap($"08_explore_{i + 1}");
            }
            Feed(0.012f);
            if (scene.Phase != PinchSceneController.PinchPhase.Shown) { Exit(4); yield break; }
            Feed(0.09f);
            camera.transform.position = baseEye;
            scene.ConfirmReleased(0.15f);
            scene.ConfirmReleased(0.8f);
            while (scene.ExploreChanging) yield return null;
            if (scene.Immersive) { Exit(4); yield break; }
            scene.ConfirmReleased(0.15f);
            scene.ConfirmReleased(0.15f);
            scene.ConfirmReleased(0.15f);
            scene.ConfirmReleased(0.8f);
            yield return null;
            Snap("09_fold");
            while (scene.Phase != PinchSceneController.PinchPhase.ShowPhoto) yield return null;
            if (scene.sceneIndex != 2 || scene.splatScene.activeSelf) { Exit(4); yield break; }
            Snap("10_next_photo");
            Feed(0.012f);
            yield return new WaitForSecondsRealtime(0.35f);
            Feed(0.09f);
            while (scene.Phase != PinchSceneController.PinchPhase.Shown) yield return null;
            yield return null;
            Snap("11_autumn_preview");
            scene.ConfirmReleased(0.15f);
            scene.ConfirmReleased(0.15f);
            scene.ConfirmReleased(0.15f);
            scene.ConfirmReleased(0.15f);
            scene.ConfirmReleased(0.8f);
            while (scene.Phase != PinchSceneController.PinchPhase.ShowPhoto) yield return null;
            if (scene.ExperienceTip() != "guide_pinch") { Exit(4); yield break; }
            Snap("12_reopened_guide");
            trace.Add("PASS guide, loss cancellation, show, menu, fixed stage across three poses, fold, next photo, guide replay");
            File.WriteAllLines(Path.Combine(output, "capture-manifest.txt"), trace);
            Debug.Log("[M94Capture] PASS");
            Exit(0);

            void Feed(float distance) => input.Right.Update(distance, true, palm, 0.05f);
            void Snap(string name)
            {
                scratch.Save(camera, Path.Combine(output, name + ".png"));
                trace.Add($"{name} {scene.FrameContext} tip={scene.ExperienceTip()}");
            }
        }

        static void Exit(int code)
        {
            GaussianSplatRenderer.ForceLegacyEyeFlip = false;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.Exit(code);
#else
            Application.Quit(code);
#endif
        }

        sealed class CaptureSurface : IDisposable
        {
            readonly RenderTexture surface = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
            readonly Texture2D pixels = new Texture2D(1280, 720, TextureFormat.RGB24, false);

            public void Save(Camera camera, string path)
            {
                var previous = RenderTexture.active;
                var target = camera.targetTexture;
                try
                {
                    camera.targetTexture = surface;
                    camera.Render();
                    RenderTexture.active = surface;
                    pixels.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0, false);
                    pixels.Apply(false);
                    File.WriteAllBytes(path, pixels.EncodeToPNG());
                }
                finally
                {
                    camera.targetTexture = target;
                    RenderTexture.active = previous;
                }
            }

            public void Dispose() { Destroy(surface); Destroy(pixels); }
        }
    }
}
#endif
