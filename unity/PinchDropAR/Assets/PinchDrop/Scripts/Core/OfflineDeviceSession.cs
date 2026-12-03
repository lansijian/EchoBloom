using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PinchDrop
{
    // One button owns diagnostic navigation. Gameplay continues to use the existing hand input.
    sealed class OfflineDeviceSession : MonoBehaviour
    {
        const float HoldSeconds = 2f;
        const long LogLimitBytes = 512 * 1024;
        const int QueueLimit = 128;
        const int SpatialModeCount = 7;
        static readonly string[] Modes = {
            "spatial-raw", "spatial-calibrated", "spatial-front", "spatial-palm", "spatial-reveal", "spatial-axes", "spatial-orient",
            "A", "B", "C", "D", "E", "F", "H", "G", "input", "HUD", "controller"
        };
        static readonly string[] Glyphs =
        {
            "01110100011000111111100011000110001", "11110100011000111110100011000111110",
            "01111100001000010000100001000001111", "11110100011000110001100011000111110",
            "11111100001000011110100001000011111", "11111100001000011110100001000010000",
            "10001100011000111111100011000110001", "01111100001000010111100011000101111",
            "11111001000010000100001000010011111", "10001100011000111111100011000110001",
            "11111100010010000100001000010000100"
        };
        readonly Queue<string> pending = new Queue<string>();
        StreamWriter writer;
        string session;
        int index = -1;
        bool switching;
        bool viaKeyboard;
        float pressedAt = -1f;
        float nextFlush;
        float frameSeconds;
        int frames;
        PinchSceneController experience;
        long outputBytes;
        GameObject badge;
        Material badgeMaterial;
        Texture2D badgeTexture;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void StartSession()
        {
            bool desktopTest = Array.Exists(Environment.GetCommandLineArgs(), arg => arg == "-echobloom-offline");
            if (Application.platform != RuntimePlatform.Android && !desktopTest) return;
            var game = new GameObject("EchoBloom offline diagnostic session");
            DontDestroyOnLoad(game);
            game.AddComponent<OfflineDeviceSession>().viaKeyboard = desktopTest;
        }

        void Awake()
        {
            session = Guid.NewGuid().ToString("N");
            try
            {
                var path = Path.Combine(Application.persistentDataPath, "diagnostics.log");
                var previous = Path.Combine(Application.persistentDataPath, "diagnostics-previous.log");
                if (File.Exists(path)) File.Copy(path, previous, true);
                writer = new StreamWriter(path, false);
            }
            catch (IOException ex) { Debug.LogWarning($"[EchoBloom] diagnostic storage unavailable: {ex.Message}"); }
            catch (UnauthorizedAccessException ex) { Debug.LogWarning($"[EchoBloom] diagnostic storage unavailable: {ex.Message}"); }
            Application.logMessageReceived += Capture;
            SceneManager.sceneLoaded += OnSceneLoaded;
            Debug.Log($"[EchoBloom] session={session} started={DateTime.UtcNow:O} buildId={Application.buildGUID} " +
                      $"version={Application.version} api={SystemInfo.graphicsDeviceType} gpu={SystemInfo.graphicsDeviceName} " +
                      $"compute={SystemInfo.supportsComputeShaders} mode={DeviceDiagnostics.CurrentMode}");
            Flush();
        }

        void Capture(string message, string stack, LogType type)
        {
            if (writer == null || outputBytes >= LogLimitBytes || pending.Count >= QueueLimit) return;
            bool error = type == LogType.Error || type == LogType.Exception || type == LogType.Assert;
            if (!error && !message.StartsWith("[EchoBloom", StringComparison.Ordinal) &&
                !message.StartsWith("[PinchFSM]", StringComparison.Ordinal) &&
                !message.StartsWith("[UGS", StringComparison.Ordinal) &&
                !message.StartsWith("[QuadHud]", StringComparison.Ordinal)) return;
            string line = $"{DateTime.UtcNow:O} {session} {type} {message}";
            if (error && !string.IsNullOrEmpty(stack)) line += "\n" + stack;
            pending.Enqueue(line.Length > 2048 ? line.Substring(0, 2048) : line);
        }

        void Flush()
        {
            if (writer == null) return;
            try
            {
                while (pending.Count > 0 && outputBytes < LogLimitBytes)
                {
                    string line = pending.Dequeue();
                    long size = System.Text.Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;
                    if (outputBytes + size > LogLimitBytes) { outputBytes = LogLimitBytes; break; }
                    writer.WriteLine(line);
                    outputBytes += size;
                }
                writer.Flush();
            }
            catch (IOException)
            {
                // Stop trying to write when storage becomes unavailable.
                try { writer.Dispose(); } catch (IOException) { }
                writer = null;
            }
        }

        void Update()
        {
            float now = Time.unscaledTime;
            frames++;
            frameSeconds += Time.unscaledDeltaTime;
            if (now >= nextFlush)
            {
                nextFlush = now + 2f;
                if (frames > 1 && Application.isFocused)
                {
                    if (!experience) experience = FindObjectOfType<PinchSceneController>();
                    Debug.Log($"[EchoBloom] frame sample mode={DeviceDiagnostics.CurrentMode} count={frames} " +
                              $"meanFrameMs={1000f * frameSeconds / frames:F1} stereo={UnityEngine.XR.XRSettings.isDeviceActive} " +
                              $"{(experience ? experience.FrameContext : "")}");
                }
                frames = 0;
                frameSeconds = 0;
                Flush();
            }
            if (switching || !Application.isFocused) return;

            bool held = Input.GetKey(KeyCode.JoystickButton0) || (viaKeyboard && Input.GetKey(KeyCode.F9));
            if (held)
            {
                if (pressedAt < 0f) pressedAt = now;
                return;
            }
            if (pressedAt < 0f) return;
            float duration = now - pressedAt;
            pressedAt = -1f;
            if (duration >= HoldSeconds) ChangeMode(index < 0 ? 0 : -1);
            else if (index < 0)
            {
                if (!experience) experience = FindObjectOfType<PinchSceneController>();
                if (experience) experience.ConfirmReleased(duration);
            }
            else if (Modes[index] == "spatial-orient" && duration < 0.65f)
            {
                if (!experience) experience = FindObjectOfType<PinchSceneController>();
                var diagnostic = FindObjectOfType<DeviceDiagnostics>();
                if (diagnostic) diagnostic.NextOrientationCandidate(experience);
            }
            else if (Modes[index] != "controller") ChangeMode((index + 1) % Modes.Length);
        }

        void ChangeMode(int next)
        {
            if (SceneManager.GetActiveScene().name != "Main") return;
            switching = true;
            index = next;
            DeviceDiagnostics.SelectOfflineMode(next < 0 ? null : Modes[next]);
            Debug.Log($"[EchoBloom] offline probe selected={DeviceDiagnostics.CurrentMode}");
            Flush();
            SceneManager.LoadSceneAsync(SceneManager.GetActiveScene().buildIndex);
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode loadMode)
        {
            if (!switching) return;
            switching = false;
            ReleaseBadge();
            if (index < 0) return;
            DeviceDiagnostics.Attach();
            DrawBadge(Camera.main);
        }

        void DrawBadge(Camera camera)
        {
            int glyph = index - SpatialModeCount;
            if (glyph < 0) return;
            var template = Resources.Load<Material>("HUDText");
            if (!camera || !template) return;
            badge = GameObject.CreatePrimitive(PrimitiveType.Quad);
            badge.name = "EchoBloom offline probe label";
            Destroy(badge.GetComponent<Collider>());
            badge.transform.SetParent(camera.transform, false);
            badge.transform.localPosition = new Vector3(0.14f, 0.11f, 0.75f);
            badge.transform.localScale = new Vector3(0.07f, 0.07f, 1f);
            badgeTexture = new Texture2D(7, 9, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            var pixels = new Color32[63];
            for (int y = 0; y < 7; y++)
            for (int x = 0; x < 5; x++)
                if (Glyphs[glyph][y * 5 + x] == '1')
                    pixels[(7 - y) * 7 + x + 1] = glyph == 9 ? new Color32(255, 221, 69, 255) : new Color32(100, 240, 255, 255);
            badgeTexture.SetPixels32(pixels);
            badgeTexture.Apply();
            badgeMaterial = new Material(template) { mainTexture = badgeTexture, renderQueue = 3001 };
            badge.GetComponent<Renderer>().sharedMaterial = badgeMaterial;
        }

        void ReleaseBadge()
        {
            if (badge) Destroy(badge);
            if (badgeMaterial) Destroy(badgeMaterial);
            if (badgeTexture) Destroy(badgeTexture);
        }

        void OnApplicationPause(bool paused)
        {
            pressedAt = -1f;
            Debug.Log($"[EchoBloom] session pause={paused}");
            Flush();
        }

        void OnApplicationFocus(bool focused)
        {
            pressedAt = -1f;
            frames = 0;
            frameSeconds = 0f;
            if (!focused) Flush();
        }

        void OnDestroy()
        {
            Application.logMessageReceived -= Capture;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            ReleaseBadge();
            Flush();
            writer?.Dispose();
        }
    }
}
