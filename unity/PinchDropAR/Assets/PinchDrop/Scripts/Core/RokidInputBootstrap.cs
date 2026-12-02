using System;
using System.Reflection;
using Rokid.UXR.Interaction;
using Rokid.UXR.Module;
using Rokid.UXR.Native;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace PinchDrop
{
    static class RokidInputBootstrap
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            ConfigureScene();
            SceneManager.sceneLoaded += (_, __) => ConfigureScene();
        }

        static void ConfigureScene()
        {
            try
            {
                var manager = UnityEngine.Object.FindObjectOfType<InputModuleManager>();
                if (!manager)
                {
                    var prefab = Resources.Load<GameObject>("Prefabs/RKInput/[RKInput]");
                    if (!prefab) throw new InvalidOperationException("Rokid RKInput prefab missing");
                    manager = UnityEngine.Object.Instantiate(prefab).GetComponentInChildren<InputModuleManager>();
                }
                var status = manager.GetActiveModule();
                status.leftHandStatus ??= new ActiveHandStatus();
                status.rightHandStatus ??= new ActiveHandStatus();
                if ((manager.GetDefaultInitModule() & ActiveModuleType.Gesture) == 0)
                {
                    // Only needed for scenes with a preconfigured manager whose mask omits Gesture.
                    var field = typeof(InputModuleManager).GetField("defaultInitModule", BindingFlags.NonPublic | BindingFlags.Instance);
                    if (field == null) throw new MissingFieldException(nameof(InputModuleManager), "defaultInitModule");
                    field.SetValue(manager, manager.GetDefaultInitModule() | ActiveModuleType.Gesture);
                }
                manager.SetDefaultActiveModule(InputModuleType.Gesture);
                var eventPrefab = Resources.Load<GameObject>("Prefabs/Events/RKEventSystem");
                if (!eventPrefab) throw new InvalidOperationException("Rokid RKEventSystem prefab missing");
                var eventType = Type.GetType("UnityEngine.EventSystems.EventSystem, UnityEngine.UI");
                var existing = eventType == null ? GameObject.Find("RKEventSystem")?.GetComponent("EventSystem")
                    : UnityEngine.Object.FindObjectOfType(eventType) as Behaviour;
                if (!(existing is Behaviour behaviour) || !behaviour.isActiveAndEnabled)
                    UnityEngine.Object.Instantiate(eventPrefab).name = "RKEventSystem";

                Debug.Log($"[PinchFSM] Rokid input configured init={manager.GetDefaultInitModule()} default=Gesture");
                if (Application.platform == RuntimePlatform.Android && !manager.GetComponent<NativeHandReadiness>())
                    manager.gameObject.AddComponent<NativeHandReadiness>().Bind(manager);
                else if (Environment.GetEnvironmentVariable("PINCH_SMOKE") == "1")
                    manager.gameObject.AddComponent<RokidInputSmoke>();
            }
            catch (Exception ex) { Debug.LogError($"[PinchFSM] Rokid bootstrap failed: {ex}"); }
        }
    }

    sealed class NativeHandReadiness : MonoBehaviour
    {
        InputModuleManager manager;
        bool startReleased;
        bool requestedCamera;
        bool paused;
        float nextPoll;
        float nextError;
        string lastStatus;
        public static bool CameraGranted { get; private set; }
        public static bool XrRunning { get; private set; }
        public static string Glass { get; private set; } = "UNKNOWN";
        public static string Module { get; private set; } = "NONE";
        public static string Status { get; private set; } = "WAITING_FOR_XR";
        public static bool SdkInitialized { get; private set; }
        public static bool GestureInitialized { get; private set; }
        public static bool GestureActive { get; private set; }
        static readonly FieldInfo GestureInitializeField =
            typeof(GesEventInput).GetField("initialize", BindingFlags.NonPublic | BindingFlags.Instance);

        internal static bool CanStart(bool xr, bool permission, bool supported) => xr && permission && supported;

        public void Bind(InputModuleManager input)
        {
            manager = input;
            startReleased = manager.GetInitialize();
            if (!startReleased) manager.enabled = false;
            XrRunning = false;
            Status = "WAITING_FOR_XR";
            var camera = Camera.main;
            if (camera && !camera.GetComponent<NativeHandPanel>()) camera.gameObject.AddComponent<NativeHandPanel>();
        }

        void OnApplicationPause(bool value)
        {
            paused = value;
            if (value) XrRunning = false;
            nextPoll = 0f;
            Debug.Log($"[PinchFSM] native hand pause={value}");
        }

        void Update()
        {
            if (!manager || paused || Time.realtimeSinceStartup < nextPoll) return;
            nextPoll = Time.realtimeSinceStartup + 0.25f;
            XrRunning = XRSettings.isDeviceActive;
#if UNITY_ANDROID && !UNITY_EDITOR
            CameraGranted = Permission.HasUserAuthorizedPermission(Permission.Camera);
            if (XrRunning && !CameraGranted && !requestedCamera)
            {
                requestedCamera = true;
                Permission.RequestUserPermission(Permission.Camera);
                Debug.Log("[PinchFSM] requested CAMERA; waiting before Gesture Start");
            }
#endif
            bool handCapable = false;
            try
            {
                Glass = XrRunning ? NativeInterface.NativeAPI.GetGlassName() : "UNKNOWN";
                handCapable = XrRunning && !string.IsNullOrWhiteSpace(Glass) &&
                    FuncDeviceCheck.CheckHandTrackingFunc();
            }
            catch (Exception ex)
            {
                if (Time.realtimeSinceStartup >= nextError)
                {
                    nextError = Time.realtimeSinceStartup + 5f;
                    Debug.LogWarning($"[PinchFSM] device capability read failed: {ex}");
                }
            }
            if (!startReleased && CanStart(XrRunning, CameraGranted, handCapable))
            {
                startReleased = true;
                manager.enabled = true;
                Debug.Log("[PinchFSM] allowed SDK Gesture Start after XR, CAMERA and SDK model support");
            }
            SdkInitialized = manager.GetInitialize();
            GestureActive = SdkInitialized && manager.GetGesActive();
            GestureInitialized = GestureActive &&
                GestureInitializeField?.GetValue(GesEventInput.Instance) is bool initialized && initialized;
            Module = manager.GetActiveModule().moduleType.ToString();
            Status = !XrRunning ? "WAITING_FOR_XR" : !CameraGranted ? "WAITING_FOR_PERMISSION" :
                !handCapable || !GestureActive ? "HAND_MODULE_INACTIVE" : "WAITING_FOR_HAND";
            string current = $"{Status} glass='{Glass}' handCapability={handCapable} cameraPermission={CameraGranted} " +
                $"xrRunning={XrRunning} module={Module} sdkInitialized={SdkInitialized} gestureInitialized={GestureInitialized} gestureActive={GestureActive}";
            if (current != lastStatus)
            {
                lastStatus = current;
                Debug.Log("[PinchFSM] DEVICE CAPABILITY " + current);
            }
        }
    }

    sealed class RokidInputSmoke : MonoBehaviour
    {
        int frames;

        void Update()
        {
            if (++frames < 3) return;
            var manager = InputModuleManager.Instance;
            var rig = Camera.main ? Camera.main.GetComponent<RKCameraRig>() : null;
            var gesture = GesEventInput.Instance;
            var f = typeof(GesEventInput).GetField("initialize", BindingFlags.NonPublic | BindingFlags.Instance);
            bool gestureInitialized = gesture && f?.GetValue(gesture) is bool initialized && initialized;
            bool pass = rig && manager.GetInitialize() && manager.GetGesActive() && gestureInitialized;
            string result = pass ? "PASS" : $"FAIL: rig={rig != null} manager={manager.GetInitialize()} active={manager.GetGesActive()} sdk={gestureInitialized}";
            string path = Environment.GetEnvironmentVariable("PINCH_SMOKE_RESULT");
            if (!string.IsNullOrEmpty(path)) System.IO.File.WriteAllText(path, result);
            Debug.Log("[PlayModeSmoke] " + result);
            Destroy(this);
        }
    }
}
