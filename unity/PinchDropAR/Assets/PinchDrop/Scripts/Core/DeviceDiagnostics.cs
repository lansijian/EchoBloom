using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using GaussianSplatting.Runtime;
using Rokid.UXR.Interaction;
using UnityEngine;
using UnityEngine.Rendering;

namespace PinchDrop
{
    // Selected at process launch so a broken rendering stage can be bypassed on the next launch.
    sealed class DeviceDiagnostics : MonoBehaviour
    {
        static string mode;
        internal static string CurrentMode => string.IsNullOrEmpty(mode) ? "game" : mode;
        Camera cameraUnderTest;
        Material markerTemplate;
        readonly HashSet<Camera.MonoOrStereoscopicEye> seenEyes = new HashSet<Camera.MonoOrStereoscopicEye>();
        readonly List<Material> materials = new List<Material>();
        int orientationCandidate;
        static readonly string[] OrientationHints = { "diag_orient", "diag_x", "diag_y", "diag_z", "diag_depth", "diag_legacy" };

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Initialize()
        {
            mode = ReadMode();
            GaussianSplatRenderer.LogResourceLifecycle = !string.IsNullOrEmpty(mode) ||
                Environment.GetEnvironmentVariable("ECHOBLOOM_GPU_TRACE") == "1";
            if (!Application.isEditor || !string.IsNullOrEmpty(mode))
                Debug.Log($"[EchoBloom] version={Application.version} buildId={Application.buildGUID} mode={mode ?? "game"} " +
                          $"api={SystemInfo.graphicsDeviceType} gpu={SystemInfo.graphicsDeviceName} compute={SystemInfo.supportsComputeShaders}");
        }

        static string ReadMode()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var intent = activity.Call<AndroidJavaObject>("getIntent");
                return intent.Call<string>("getStringExtra", "echobloom_probe");
            }
            catch (Exception ex) { Debug.LogWarning($"[EchoBloom] probe intent unavailable: {ex.Message}"); }
#endif
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-echobloom-probe");
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        internal static void Attach()
        {
            if (string.IsNullOrEmpty(mode) || mode == "game") return;
            new GameObject("EchoBloom diagnostics").AddComponent<DeviceDiagnostics>();
        }

        internal static void SelectOfflineMode(string next)
        {
            mode = next;
            GaussianSplatRenderer.ForceLegacyEyeFlip = false;
            GaussianSplatRenderer.LogResourceLifecycle = !string.IsNullOrEmpty(mode);
        }

        internal void NextOrientationCandidate(PinchSceneController scene)
        {
            if (!scene || mode != "spatial-orient") return;
            orientationCandidate = (orientationCandidate + 1) % OrientationHints.Length;
            scene.ShowOrientationCandidate(orientationCandidate);
            if (QuadHud.Instance) QuadHud.Instance.SetTip(OrientationHints[orientationCandidate]);
        }

        IEnumerator Start()
        {
            var scene = FindObjectOfType<PinchSceneController>();
            if (!scene)
            {
                Debug.LogError($"[EchoBloom {mode}] main scene absent");
                yield break;
            }

            if (PinchSceneController.ParseSpatialMode(mode, out var spatialMode))
            {
                while (!scene.ConfigurationReady) yield return null;
                cameraUnderTest = Camera.main;
                if (!cameraUnderTest) yield break;
                Camera.onPreCull += InspectEye;
                if (!cameraUnderTest.GetComponent<NativeHandPanel>())
                    cameraUnderTest.gameObject.AddComponent<NativeHandPanel>();
                gameObject.AddComponent<SpatialCalibrationOverlay>().SetScene(scene);
                scene.SetPlacementMode(spatialMode, mode == "spatial-axes");
                if (mode == "spatial-orient") scene.ShowOrientationCandidate(0);
                ShowDiagnosticTitle(cameraUnderTest);
                Debug.Log($"[EchoBloom {mode}] spatial isolation active; wait for a real pinch and release in D/E");
                yield break;
            }

            // G follows the regular gameplay path so Plan A is driven by the existing FSM.
            if (mode == "G")
            {
                Debug.Log("[EchoBloom G] pinch, release and fold the waterfall. Inspect reveal and disintegration in both eyes.");
                yield break;
            }
            if (mode == "input")
            {
                ShowDiagnosticTitle(Camera.main);
                if (Application.platform != RuntimePlatform.Android) yield return Calibrate();
                yield break;
            }
            if (mode == "controller")
            {
                ShowDiagnosticTitle(Camera.main);
                if (PinchInputState.Instance) PinchInputState.Instance.ControllerDiagnosticActive = true;
                Debug.Log("[EchoBloom] INPUT SOURCE: CONTROLLER DIAGNOSTIC");
                yield break;
            }
            switch (mode)
            {
                case "A": case "B": case "C": case "D": case "E": case "F": case "H": case "HUD": break;
                default: Debug.LogError($"[EchoBloom] unknown diagnostic mode {mode}"); yield break;
            }

            if (scene.gatherParticles && scene.gatherParticles.TryGetComponent<ParticleSystemRenderer>(out var particles))
                markerTemplate = particles.sharedMaterial;

            scene.experienceUI = false;
            scene.enabled = false;
            if (QuadHud.Instance) Destroy(QuadHud.Instance.gameObject);
            if (scene.photoCard) scene.photoCard.SetActive(false);
            if (scene.splatScene) scene.splatScene.SetActive(false);
            if (!Camera.main)
            {
                Debug.LogError($"[EchoBloom {mode}] main camera missing");
                yield break;
            }

            cameraUnderTest = Camera.main;
            // Allow the SDK camera to publish a pose before placing world references.
            for (int frame = 0; frame < 12; frame++) yield return null;
            transform.SetPositionAndRotation(cameraUnderTest.transform.position, cameraUnderTest.transform.rotation);
            ShowDiagnosticTitle(cameraUnderTest);
            Camera.onPreCull += InspectEye;
            if (mode == "A" || mode == "HUD") MakeTarget(PrimitiveType.Quad, new Vector3(0f, -0.16f, 1.4f), 0.26f, Color.cyan);
            if (mode == "B") EmitParticles(scene);
            if (mode == "C") yield return CheckCompute();
            if (mode == "D" || mode == "E" || mode == "F" || mode == "H") yield return ShowSplats(scene);
            if (mode == "H")
            {
                MakeTarget(PrimitiveType.Cube, new Vector3(-0.17f, -0.17f, 0.85f), 0.08f, Color.yellow);
                MakeTarget(PrimitiveType.Cube, new Vector3(0f, -0.29f, 1.6f), 0.16f, Color.green);
                MakeTarget(PrimitiveType.Cube, new Vector3(0.48f, -0.55f, 3f), 0.3f, Color.cyan);
            }
            if (mode == "HUD")
            {
                QuadHud.AttachTo(cameraUnderTest);
                yield return null;
                if (QuadHud.Instance) QuadHud.Instance.SetTip("tip_pickup");
                yield return ConfirmHud();
            }
            Debug.Log($"[EchoBloom {mode}] setup complete. Record visual and stereo outcomes separately.");
        }

        static void ShowDiagnosticTitle(Camera camera)
        {
            QuadHud.AttachTo(camera);
            if (!QuadHud.Instance) return;
            QuadHud.Instance.SetTip(mode switch
            {
                "spatial-raw" => "diag_raw", "spatial-calibrated" => "diag_calibrated",
                "spatial-front" => "diag_front", "spatial-palm" => "diag_palm",
                "spatial-reveal" => "diag_reveal", "spatial-axes" => "diag_axes",
                "spatial-orient" => "diag_orient", "input" => "diag_input",
                "controller" => "diag_controller", _ => "diag_render"
            });
        }

        IEnumerator ShowSplats(PinchSceneController scene)
        {
            var template = Array.Find(scene.splatSceneVariants, v => v && v.name == "Splat_waterfall");
            var source = template ? template.GetComponentInChildren<GaussianSplatRenderer>(true) : null;
            if (!source)
            {
                Debug.LogError($"[EchoBloom {mode}] waterfall renderer missing");
                yield break;
            }
            Debug.Log($"[EchoBloom {mode}] {source.InspectKernelSupport()}");
            var go = new GameObject("Diagnostic splats");
            go.SetActive(false);
            go.transform.SetParent(transform, false);
            var splats = go.AddComponent<GaussianSplatRenderer>();
            bool tiny = mode == "D" || mode == "E" || mode == "H";
            splats.m_Asset = tiny ? Resources.Load<GaussianSplatAsset>("EchoBloomTiny") : source.m_Asset;
            if (!splats.m_Asset)
            {
                Debug.LogError($"[EchoBloom {mode}] diagnostic asset missing");
                yield break;
            }
            splats.m_CSSplatUtilities = source.m_CSSplatUtilities;
            splats.m_ShaderSplats = source.m_ShaderSplats;
            splats.m_ShaderComposite = source.m_ShaderComposite;
            splats.m_ShaderDebugPoints = source.m_ShaderDebugPoints;
            splats.m_ShaderDebugBoxes = source.m_ShaderDebugBoxes;
            splats.m_SortNthFrame = 1;
            if (tiny) go.transform.localPosition = new Vector3(0f, 0f, 1.6f);
            else
            {
                yield return SplatSceneLoader.LoadStagingAsync();
                var localCenter = Vector3.zero;
                if (SplatSceneLoader.TryGetStaging("waterfall", out var staging))
                    localCenter = new Vector3(staging.center[0], staging.center[1], staging.center[2]);
                go.transform.localRotation = source.transform.localRotation;
                go.transform.localScale = source.transform.localScale;
                go.transform.localPosition = Vector3.forward * 7f - go.transform.localRotation * Vector3.Scale(localCenter, go.transform.localScale);
                splats.m_SplatScale = source.m_SplatScale;
                splats.m_OpacityScale = source.m_OpacityScale;
            }
            go.SetActive(true);
            for (int frame = 0; frame < 12; frame++) yield return null;
            Debug.Log($"[EchoBloom {mode}] points={splats.m_Asset.splatCount} buffers={splats.HasValidRenderSetup}");
            if (mode == "D")
            {
                RenderKernelControl();
                splats.ReadDiagnosticBuffers();
            }
        }

        void RenderKernelControl()
        {
            // Isolate one mono dispatch from the device's presentation and XR compositor.
            // E/F/H still require a visible image and stereo outcomes on the actual device.
            var control = new GameObject("EchoBloom D offscreen camera").AddComponent<Camera>();
            var target = new RenderTexture(256, 256, 24, RenderTextureFormat.ARGB32);
            try
            {
                control.enabled = false;
                control.CopyFrom(cameraUnderTest);
                control.enabled = false;
                control.stereoTargetEye = StereoTargetEyeMask.None;
                control.transform.SetPositionAndRotation(transform.position, transform.rotation);
                control.targetTexture = target;
                control.Render();
                Debug.Log("[EchoBloom D] submitted mono control camera to 256x256 texture");
            }
            catch (Exception ex) { Debug.LogWarning($"[EchoBloom D] mono control render failed: {ex.Message}"); }
            finally
            {
                control.targetTexture = null;
                Destroy(control.gameObject);
                Destroy(target);
            }
        }

        IEnumerator CheckCompute()
        {
            var marker = MakeTarget(PrimitiveType.Quad, new Vector3(0f, -0.16f, 1.4f), 0.18f, Color.yellow);
            void SetResult(bool passed)
            {
                if (marker) marker.GetComponent<Renderer>().sharedMaterial.color = passed ? Color.green : Color.red;
            }
            var shader = Resources.Load<ComputeShader>("EchoBloomComputeProbe");
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback || !shader ||
                !shader.IsSupported(0))
            {
                Debug.LogWarning("[EchoBloom C] compute kernel or async GPU readback unavailable");
                SetResult(false);
                yield break;
            }
            using var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 16, 4);
            shader.SetBuffer(0, "Output", buffer);
            shader.Dispatch(0, 1, 1, 1);
            var request = AsyncGPUReadback.Request(buffer);
            while (!request.done) yield return null;
            if (request.hasError)
            {
                Debug.LogError("[EchoBloom C] GPU readback failed");
                SetResult(false);
                yield break;
            }
            var values = request.GetData<uint>();
            bool correct = values.Length == 16;
            for (uint i = 0; i < values.Length; i++) correct &= values[(int)i] == 7u + 3u * i;
            SetResult(correct);
            Debug.Log($"[EchoBloom C] GPU readback expected 7+3i correct={correct} values={values.Length}");
        }

        IEnumerator Calibrate()
        {
            var input = PinchInputState.Instance;
            if (!input)
            {
                Debug.LogError("[EchoBloom input] no input bridge");
                yield break;
            }
            int rightEnter = 0, rightExit = 0, leftEnter = 0, leftExit = 0;
            void RightEnter() => rightEnter++;
            void RightExit(Vector3 _) => rightExit++;
            void LeftEnter() => leftEnter++;
            void LeftExit(Vector3 _) => leftExit++;
            input.Right.Enter += RightEnter;
            input.Right.Exit += RightExit;
            input.Left.Enter += LeftEnter;
            input.Left.Exit += LeftExit;
            try
            {
                yield return new WaitForSecondsRealtime(2f);
                bool record = Application.platform == RuntimePlatform.Android && !input.replayActive;
                if (record) input.BeginRecording();
                for (int i = 0; i < 16; i++)
                {
                    yield return new WaitForSecondsRealtime(0.5f);
                    var module = InputModuleManager.Instance;
                    var status = module && module.GetInitialize() ? module.GetActiveModule().moduleType.ToString() : "initializing";
                    Debug.Log($"[EchoBloom input] module={status} t={Time.realtimeSinceStartup:F2} " +
                              $"R={Describe(input.Right, input.CurrentRightHint, rightEnter, rightExit)} " +
                              $"L={Describe(input.Left, input.CurrentLeftHint, leftEnter, leftExit)}");
                }
                if (record)
                {
                    var path = Path.Combine(Application.persistentDataPath, $"calibration-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json");
                    input.EndRecordingAndSave(path);
                }
            }
            finally
            {
                input.Right.Enter -= RightEnter;
                input.Right.Exit -= RightExit;
                input.Left.Enter -= LeftEnter;
                input.Left.Exit -= LeftExit;
            }
        }

        static string Describe(PinchInputModel hand, PinchInputModel.GestureHint hint, int enters, int exits) =>
            $"{hand.Source}/tracked={hand.TrackingValid}/distance={hand.DistanceRaw:F3}m/strength={hand.Strength:F2}/{hint}/events={enters},{exits}";

        IEnumerator ConfirmHud()
        {
            var confirm = MakeTarget(PrimitiveType.Quad, new Vector3(0f, -0.22f, 0.65f), 0.13f, Color.yellow);
            while (confirm)
            {
                var hand = PinchInputState.Instance?.Right;
                if ((hand != null && hand.TrackingValid && hand.Pinched &&
                    Vector3.Distance(hand.Position, confirm.transform.position) < 0.18f) ||
                    (Application.platform == RuntimePlatform.WindowsPlayer && Input.GetKeyDown(KeyCode.Return)))
                {
                    confirm.GetComponent<Renderer>().sharedMaterial.color = Color.green;
                    Debug.Log("[EchoBloom HUD] confirmation selected");
                    yield break;
                }
                yield return null;
            }
        }

        GameObject MakeTarget(PrimitiveType type, Vector3 position, float size, Color color)
        {
            if (!markerTemplate || !markerTemplate.HasProperty("_Color"))
            {
                Debug.LogError($"[EchoBloom {mode}] serialized marker material is unavailable.");
                return null;
            }
            var target = GameObject.CreatePrimitive(type);
            target.transform.SetParent(transform, false);
            target.transform.localPosition = position;
            target.transform.localScale = Vector3.one * size;
            var material = new Material(markerTemplate);
            materials.Add(material);
            material.mainTexture = Texture2D.whiteTexture;
            material.color = color;
            target.GetComponent<Renderer>().sharedMaterial = material;
            return target;
        }

        void EmitParticles(PinchSceneController scene)
        {
            var particles = scene.gatherParticles;
            if (!particles) { Debug.LogError("[EchoBloom B] particle system missing"); return; }
            particles.gameObject.SetActive(true);
            particles.transform.position = transform.TransformPoint(Vector3.forward * 1.5f);
            var main = particles.main;
            main.startLifetime = 60f;
            main.startSpeed = 0.02f;
            particles.Emit(100);
            Debug.Log($"[EchoBloom B] transparent particle count={particles.particleCount}");
        }

        void InspectEye(Camera cam)
        {
            if (cam != cameraUnderTest || !seenEyes.Add(cam.stereoActiveEye)) return;
            Debug.Log($"[EchoBloom {mode}] camera={cam.name} id={cam.GetInstanceID()} eye={cam.stereoActiveEye} " +
                      $"stereo={cam.stereoEnabled} mode={UnityEngine.XR.XRSettings.stereoRenderingMode} " +
                      $"target={cam.pixelWidth}x{cam.pixelHeight} xrEye={UnityEngine.XR.XRSettings.eyeTextureWidth}x{UnityEngine.XR.XRSettings.eyeTextureHeight} " +
                      $"projection={cam.projectionMatrix} view={cam.worldToCameraMatrix}");
            if (cam.stereoEnabled)
                foreach (var eye in new[] { Camera.StereoscopicEye.Left, Camera.StereoscopicEye.Right })
                    Debug.Log($"[EchoBloom {mode}] reportedEye={eye} projection={cam.GetStereoProjectionMatrix(eye)} view={cam.GetStereoViewMatrix(eye)}");
        }

        void OnDestroy()
        {
            Camera.onPreCull -= InspectEye;
            foreach (var material in materials) Destroy(material);
        }
    }
}
