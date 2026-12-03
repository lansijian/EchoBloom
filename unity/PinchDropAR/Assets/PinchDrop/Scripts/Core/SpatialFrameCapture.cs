#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace PinchDrop
{
    sealed class SpatialFrameCapture : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Attach()
        {
            var dir = Environment.GetEnvironmentVariable("ECHOBLOOM_SPATIAL_CAPTURE");
            if (!string.IsNullOrEmpty(dir)) new GameObject("M9.3 capture").AddComponent<SpatialFrameCapture>().StartCoroutine(Capture(dir));
        }

        static IEnumerator Capture(string dir)
        {
            var scene = FindObjectOfType<PinchSceneController>();
            var cam = Camera.main;
            if (!scene || !cam) { UnityEditor.EditorApplication.Exit(2); yield break; }
            yield return null;
            while (!scene.ConfigurationReady) yield return null;
            Directory.CreateDirectory(dir);
            scene.enabled = false;
            scene.experienceUI = false;
            scene.sfxEnabled = false;
            if (QuadHud.Instance) Destroy(QuadHud.Instance.gameObject);
            var rig = cam.GetComponent<Rokid.UXR.Module.RKCameraRig>();
            if (rig) rig.enabled = false;
            var head = new Pose(new Vector3(0, 1.35f, 0.5f), Quaternion.LookRotation(Vector3.back));
            Vector3 palm = head.position + head.rotation * new Vector3(0.13f, -0.10f, 0.48f);
            cam.fieldOfView = 25.8f;
            cam.aspect = 16f / 9f;
            cam.allowMSAA = false;
            QualitySettings.antiAliasing = 0;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.075f, 0.085f, 0.105f);
            var texture = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
            var pixels = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            var rows = new System.Collections.Generic.List<string> {
                $"DESKTOP VULKAN {SystemInfo.graphicsDeviceType} seed=19381 scene=waterfall fixedCamera={head.position}/{head.rotation} fov={cam.fieldOfView} palm=synthetic:{palm}"
            };
            UnityEngine.Random.InitState(19381);
            var photoProbe = new GameObject("single world particle").AddComponent<ParticleSystem>();
            var main = photoProbe.main;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.gravityModifier = 0f;
            var emission = photoProbe.emission;
            emission.enabled = false;
            Vector3 start = new Vector3(0.16f, 1.15f, -0.75f);
            const float flight = 0.22f, sampleTime = 0.21f;
            Vector3 speed = SpatialStage.ArrivalVelocity(start, palm, flight);
            photoProbe.Emit(new ParticleSystem.EmitParams { position = start, velocity = speed, startLifetime = flight }, 1);
            photoProbe.Simulate(sampleTime, false, false, false);
            var sample = new ParticleSystem.Particle[1];
            int sampleCount = photoProbe.GetParticles(sample);
            float error = sampleCount == 1 ? Vector3.Distance(sample[0].position, start + speed * sampleTime) : float.PositiveInfinity;
            rows.Add($"singleWorldParticle start={start:F5} palm={palm:F5} velocity={speed:F5} count={sampleCount} sampleError={error:F6}m");
            Destroy(photoProbe.gameObject);
            if (error > 0.005f) { UnityEditor.EditorApplication.Exit(3); yield break; }
            scene.ApplySceneIndex(1);
            foreach (var mode in new[] { SpatialRevealMode.RawAsset, SpatialRevealMode.CalibratedAsset,
                SpatialRevealMode.FrontStaging, SpatialRevealMode.PalmToStage, SpatialRevealMode.SpatialReveal })
            {
                cam.transform.SetPositionAndRotation(head.position, head.rotation);
                scene.PrepareSpatialCapture(mode, head, palm);
                yield return null;
                if (mode != SpatialRevealMode.RawAsset && !scene.HasStage)
                {
                    Debug.LogError("[M93Capture] stage failed: " + mode);
                    UnityEditor.EditorApplication.Exit(2);
                    yield break;
                }
                bool animated = mode == SpatialRevealMode.PalmToStage || mode == SpatialRevealMode.SpatialReveal;
                foreach (int phase in animated ? new[] { 0, 25, 50, 75, 100 } : new[] { 100 })
                {
                    if (animated) scene.StepSpatialReveal(phase / 100f);
                    Snap($"{mode}_{phase:D3}");
                }
                if (mode == SpatialRevealMode.SpatialReveal)
                {
                    scene.SetSpatialCapturePhase(PinchSceneController.PinchPhase.Shown);
                    Snap("Shown_100");
                    scene.SetSpatialCapturePhase(PinchSceneController.PinchPhase.GatherBack);
                    foreach (int phase in new[] { 0, 25, 50, 75, 100 })
                    {
                        scene.StepSpatialFold(phase / 100f);
                        Snap($"GatherBack_{phase:D3}");
                    }
                    scene.SetSpatialCapturePhase(PinchSceneController.PinchPhase.ShowPhoto);
                    scene.enabled = true;
                    yield return null;
                    scene.enabled = false;
                    Snap("ShowPhoto_after_fold");
                }
            }
            scene.ApplySceneIndex(2);
            scene.PrepareSpatialCapture(SpatialRevealMode.FrontStaging, head, palm);
            yield return null;
            Snap("Autumn_Front_100");
            scene.PrepareSpatialCapture(SpatialRevealMode.SpatialReveal, head, palm);
            yield return null;
            scene.StepSpatialReveal(0.5f);
            Snap("Autumn_Reveal_050");
            scene.StepSpatialReveal(1f);
            scene.SetSpatialCapturePhase(PinchSceneController.PinchPhase.Shown);
            Snap("Autumn_Shown_100");
            scene.ApplySceneIndex(1);
            scene.PrepareSpatialCapture(SpatialRevealMode.FrontStaging, head, palm, true);
            scene.gameObject.AddComponent<SpatialCalibrationOverlay>().SetScene(scene);
            yield return null;
            yield return null;
            Snap("AxisFixture_100");
            File.WriteAllLines(Path.Combine(dir, "capture-manifest.txt"), rows);
            Destroy(texture);
            Destroy(pixels);
            Debug.Log("[M93Capture] complete");
            UnityEditor.EditorApplication.Exit(0);

            void Snap(string filename)
            {
                cam.transform.SetPositionAndRotation(head.position, head.rotation);
                var previous = RenderTexture.active;
                cam.targetTexture = texture;
                cam.Render();
                RenderTexture.active = texture;
                pixels.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                pixels.Apply();
                cam.targetTexture = null;
                RenderTexture.active = previous;
                File.WriteAllBytes(Path.Combine(dir, filename + ".png"), pixels.EncodeToPNG());
                string geometry = scene.HasStage && scene.PlacementRenderer
                    ? $"worldCenter={scene.PlacementRenderer.TransformPoint(scene.Stage.LocalCenter):F5} scale={scene.PlacementRenderer.lossyScale:F5}" : "authored-or-photo";
                rows.Add($"{filename} phase={scene.Phase} points={scene.PlacementPointCount} {geometry}");
            }
        }
    }
}
#endif
