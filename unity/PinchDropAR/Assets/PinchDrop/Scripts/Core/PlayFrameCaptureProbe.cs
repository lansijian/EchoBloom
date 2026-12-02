// M7: frame-capture probe. Same harness family as PlayPixelProbe, but instead of pixel
// statistics it saves REAL framebuffer PNGs at deterministic points of the experience flow,
// so the old and new versions can be compared by actually looking at the images.
// Inert unless PINCH_FRAME_CAPTURE is set to an output directory.
// All captures are DESKTOP PREVIEW (editor batchmode, 1280x720 RT) - never device evidence.
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace PinchDrop
{
    public class PlayFrameCaptureProbe : MonoBehaviour
    {
        const int W = 1280;
        const int H = 720;
        // settle frames before the first capture so SplatSceneLoader / particles / billboard settle
        const int SettleFrames = 30;

        string outDir;
        Component ctrl;
        Camera cam;
        PropertyInfo phaseProp;
        MethodInfo setPhase;
        FieldInfo anchorField, anchorFlag, phaseTField, revealDurField;
        RenderTexture rt;
        Texture2D tex;
        int frame;
        bool finished;
        readonly List<string> manifest = new List<string>();

        class Shot
        {
            public string name;
            public float waitSeconds = -1f;   // real seconds to wait after entering the phase
            public float revealTarget = -1f;  // capture when phaseT/revealDuration crosses this
            public string targetPhase = "Reveal"; // which phase the threshold applies to
            public bool waitForShown;         // capture when the phase becomes Shown (or after cap)
            public string waitForPhase;       // capture when the phase becomes this (or after cap)
            public bool taken;
            public bool captureNodeActivation;
        }

        readonly List<Shot> queue = new List<Shot>();
        Shot current;
        float waitStart;
        int sceneSwitchState;
        string videoDir;
        int videoFrame;
        bool gestureMode;
        float gatherEntryRealtime = -1f;
        // M7 (§14): ScreenCapture-based captures include the IMGUI experience UI (cam.Render
        // RT captures do not - IMGUI draws after cameras into the game view backbuffer).
        // Captures are serialized through a coroutine that waits for EndOfFrame.
        readonly System.Collections.Generic.Queue<string> _videoQueue = new System.Collections.Generic.Queue<string>();
        bool _captureBusy;
        string _pendingShot;
        int _captureW = -1, _captureH = -1;

        System.Collections.IEnumerator CaptureFrameRoutine(string path)
        {
            _captureBusy = true;
            Texture2D tex;
            if (Application.isBatchMode)
            {
                tex = RenderCam();
            }
            else
            {
                var full = path.Replace("v_", "_fullv_");
                UnityEngine.ScreenCapture.CaptureScreenshot(full, 1);
                var t0 = Time.realtimeSinceStartup;
                while (!File.Exists(full) && Time.realtimeSinceStartup - t0 < 5f)
                    yield return null;
                if (!File.Exists(full))
                { tex = RenderCam(); }
                else
                { tex = LoadTexture(full); }
            }
            try
            {
                if (_captureW < 0) { _captureW = tex.width; _captureH = tex.height; }
                var rt = RenderTexture.GetTemporary(_captureW, _captureH, 0);
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                var small = new Texture2D(_captureW, _captureH, TextureFormat.RGBA32, false);
                small.ReadPixels(new Rect(0, 0, _captureW, _captureH), 0, 0);
                small.Apply();
                RenderTexture.active = null;
                File.WriteAllBytes(path, small.EncodeToPNG());
                Destroy(small);
                RenderTexture.ReleaseTemporary(rt);
            }
            finally
            {
                Destroy(tex);
                _captureBusy = false;
            }
        }

        Texture2D LoadTexture(string path)
        {
            var data = File.ReadAllBytes(path);
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            t.LoadImage(data);
            return t;
        }

        Texture2D RenderCam()
        {
            var previousTarget = cam.targetTexture;
            var previousActive = RenderTexture.active;
            bool previousMsaa = cam.allowMSAA;
            try
            {
                cam.targetTexture = rt;
                cam.allowMSAA = false;
                cam.Render();
                RenderTexture.active = rt;
                var texture = new Texture2D(W, H, TextureFormat.RGBA32, false);
                texture.ReadPixels(new Rect(0, 0, W, H), 0, 0);
                texture.Apply();
                return texture;
            }
            finally
            {
                cam.targetTexture = previousTarget;
                cam.allowMSAA = previousMsaa;
                RenderTexture.active = previousActive;
            }
        }

        System.Collections.IEnumerator VideoPump()
        {
            while (true)
            {
                if (_videoQueue.Count > 0 && !_captureBusy)
                {
                    var path = _videoQueue.Dequeue();
                    yield return StartCoroutine(CaptureFrameRoutine(path));
                    continue;
                }
                yield return null;
            }
        }

        // capture into an arbitrary path (used by video mode; Capture() writes the named stills)
        void CaptureToFile(string path)
        {
            try
            {
                if (cam == null) return;
                cam.targetTexture = rt;
                cam.Render();
                cam.targetTexture = null;
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
                tex.Apply();
                RenderTexture.active = null;
                File.WriteAllBytes(path, tex.EncodeToPNG());
            }
            catch { }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            var target = Environment.GetEnvironmentVariable("PINCH_FRAME_CAPTURE");
            if (string.IsNullOrEmpty(target)) return;
            var go = new GameObject("PlayFrameCaptureProbe");
            DontDestroyOnLoad(go);
            var p = go.AddComponent<PlayFrameCaptureProbe>();
            p.outDir = target;
        }

        void Start()
        {
            try
            {
                Directory.CreateDirectory(outDir);
                // M7 (§14): deterministic runs - seed everything via env (default fixed), and
                // record it in the manifest so two captures are comparable frame-for-frame.
                int seed = 20261127;
                var seedEnv = Environment.GetEnvironmentVariable("PINCH_SEED");
                if (!string.IsNullOrEmpty(seedEnv)) int.TryParse(seedEnv, out seed);
                UnityEngine.Random.InitState(seed);
                manifest.Add($"random_seed={seed}");

                // M7 video mode: env PINCH_VIDEO_DIR captures a frame every VideoEveryN frames
                // into that directory (real framebuffer pngs -> assembled into mp4 offline).
                videoDir = Environment.GetEnvironmentVariable("PINCH_VIDEO_DIR");
                if (!string.IsNullOrEmpty(videoDir)) Directory.CreateDirectory(videoDir);

                // M7 (§6/§14): gesture-script mode - the flow is driven by a fixed replay
                // sequence through PinchInputState instead of reflection SetPhase calls.
                var script = Environment.GetEnvironmentVariable("PINCH_GESTURE_SCRIPT");
                if (!string.IsNullOrEmpty(script))
                {
                    var state = FindObjectOfType<PinchDrop.PinchInputState>();
                    if (state != null && state.StartReplay(script))
                    {
                        gestureMode = true;
                        manifest.Add("gesture_script=" + script + " (source=ScriptedReplay, SIMULATED INPUT)");
                    }
                    else
                    {
                        manifest.Add("gesture_script FAILED to load: " + script);
                    }
                }

                StartCoroutine(VideoPump());
                rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32);
                rt.Create();
                tex = new Texture2D(W, H, TextureFormat.RGBA32, false, true);

                var ct = Resolve("PinchSceneController");
                if (ct != null)
                {
                    ctrl = FindObjectOfType(ct) as MonoBehaviour;
                    phaseProp = ct.GetProperty("Phase", BindingFlags.Public | BindingFlags.Instance);
                    setPhase = ct.GetMethod("SetPhase", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                    anchorField = ct.GetField("_anchor", BindingFlags.NonPublic | BindingFlags.Instance);
                    anchorFlag = ct.GetField("_anchorValid", BindingFlags.NonPublic | BindingFlags.Instance);
                    phaseTField = ct.GetField("_phaseT", BindingFlags.NonPublic | BindingFlags.Instance);
                    revealDurField = ct.GetField("revealDuration", BindingFlags.Public | BindingFlags.Instance);
                }
                cam = Camera.main;
                if (cam != null)
                    Debug.Log($"[ProbeCapture] rendering camera {cam.name} id={cam.GetInstanceID()}");

                // Parity mode: PINCH_SPATIAL_OFF=1 drives the legacy path (useSpatialReveal=false)
                // so the off-state can be captured and compared against stock UGS behaviour.
                if (Environment.GetEnvironmentVariable("PINCH_SPATIAL_OFF") == "1" && ctrl != null)
                {
                    var flagField = ct.GetField("useSpatialReveal", BindingFlags.Public | BindingFlags.Instance);
                    flagField?.SetValue(ctrl, false);
                    manifest.Add("spatial_reveal=FORCED_OFF");
                }
                else
                {
                    manifest.Add("spatial_reveal=ON(default)");
                }

                float rd = revealDurField != null && ctrl != null ? Convert.ToSingle(revealDurField.GetValue(ctrl)) : 1.6f;
                // full flow, ordered. Reveal shots ride ONE continuous reveal and sample by the
                // controller's own _phaseT (wall-clock waits drift in batchmode: v2's "50%" shot
                // landed at k=0.83 because frames cost 0.2s+).
                queue.Add(new Shot { name = "01_showphoto", waitSeconds = 0.4f });
                queue.Add(new Shot { name = "02_gather_a", waitSeconds = 0.15f });
                queue.Add(new Shot { name = "03_gather_b", waitSeconds = 0.45f });
                queue.Add(new Shot { name = "04_gather_c", waitSeconds = 0.6f });
                queue.Add(new Shot { name = "05_reveal_25", revealTarget = 0.25f });
                queue.Add(new Shot { name = "06_reveal_50", revealTarget = 0.50f });
                queue.Add(new Shot { name = "07_reveal_75", revealTarget = 0.75f });
                queue.Add(new Shot { name = "08_shown_settled", waitForShown = true, waitSeconds = 2.0f });
                queue.Add(new Shot { name = "08b_memory_nodes", waitForShown = true, captureNodeActivation = true });
                // M7.4: fold the space back (disintegrate), then prove the photo page returns
                queue.Add(new Shot { name = "09_gatherback_mid", revealTarget = 0.5f, targetPhase = "GatherBack" });
                queue.Add(new Shot { name = "10_photo_returned", waitForPhase = "ShowPhoto", waitSeconds = 3.0f });
                // 09 = back to photo page + scene switch (tests the re-experience path)
                manifest.Add("M7 baseline capture (DESKTOP PREVIEW)");
                manifest.Add("gfx=" + SystemInfo.graphicsDeviceType + " res=" + W + "x" + H +
                             " unity=" + Application.unityVersion + " t=" + DateTime.UtcNow.ToString("o"));
                manifest.Add("ctrl=" + (ctrl != null ? "found" : "MISSING") + " cam=" + (cam != null ? "found" : "MISSING"));
            }
            catch (Exception ex)
            {
                manifest.Add("BOOT_FAILED " + ex.GetType().Name + " " + ex.Message);
                WriteManifest();
                Finish(3);
            }
        }

        static Type Resolve(string name)
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] ts;
                try { ts = a.GetTypes(); } catch { continue; }
                foreach (var t in ts) if (t.Name == name) return t;
            }
            return null;
        }

        void Update()
        {
            if (finished) return;
            frame++;
            // video mode: every Nth frame goes into the mp4 source directory
            if (!string.IsNullOrEmpty(videoDir) && frame % 2 == 0 && !_captureBusy)
                _videoQueue.Enqueue(Path.Combine(videoDir, "v_" + videoFrame++.ToString("0000") + ".png"));
            if (frame < SettleFrames) return;

            // gesture mode: remember when Gather begins so the early shots hold relative to it
            string phNow = CurrentPhase();
            if (phNow == "Gather" && gatherEntryRealtime < 0f) gatherEntryRealtime = Time.realtimeSinceStartup;

            if (sceneSwitchState > 0) { SceneSwitchStep(); return; }

            if (current == null)
            {
                if (queue.Count == 0) { EnterSceneSwitch(); return; }
                // ArmNextShot returns false when the shot must wait (gesture mode: gather not
                // begun yet) - the shot stays queued and we retry next frame.
                if (!ArmNextShot()) return;
            }

            // capture in progress: freeze shot progression until the coroutine is done
            if (_captureBusy) return;

            // hold the real-time wait / phase threshold, then capture
            if (current.revealTarget >= 0f)
            {
                float phaseT = GetPhaseT();
                float rd = revealDurField != null && ctrl != null ? Convert.ToSingle(revealDurField.GetValue(ctrl)) : 1.6f;
                string ph = CurrentPhase();
                string tp = current.targetPhase ?? "Reveal";
                bool crossed = ph == tp && phaseT >= rd * current.revealTarget;
                // missed the window entirely (phase already advanced past the target)
                bool overshot = tp == "Reveal"
                    ? (ph == "Shown" || ph == "GatherBack" || ph == "ShowPhoto")
                    : ph == "ShowPhoto";
                if (!crossed && !overshot) return;
                _pendingShot = current.name;
                StartCoroutine(CaptureShotRoutine(current.name));
                current = null;
                return;
            }
            if (!string.IsNullOrEmpty(current.waitForPhase))
            {
                bool reached = CurrentPhase() == current.waitForPhase;
                bool timedOut = Time.realtimeSinceStartup - waitStart > (current.waitSeconds > 0 ? current.waitSeconds : 3f);
                if (!reached && !timedOut) return;
                _pendingShot = current.name;
                StartCoroutine(CaptureShotRoutine(current.name));
                current = null;
                return;
            }
            if (current.waitForShown)
            {
                bool shown = CurrentPhase() == "Shown";
                bool timedOut = Time.realtimeSinceStartup - waitStart > 3.5f;
                if (shown)
                {
                    if (shownSince < 0f) shownSince = Time.realtimeSinceStartup;
                    // drive the anchor onto the first unactivated node: captures the activation
                    // flash + settle feedback (proximity IS the node's activation rule)
                    var node = FindFirstInactiveNode();
                    if (node.HasValue && anchorField != null)
                        anchorField.SetValue(ctrl, node.Value);
                    if (current.captureNodeActivation)
                    {
                        if (!(ctrl is PinchSceneController controller) || controller.NodesActivated == 0) return;
                    }
                    else if (Time.realtimeSinceStartup - shownSince < 0.3f) return;
                }
                if (!shown && !timedOut) return;
                _pendingShot = current.name;
                StartCoroutine(CaptureShotRoutine(current.name));
                current = null;
                return;
            }
            if (Time.realtimeSinceStartup - waitStart < current.waitSeconds) return;
            _pendingShot = current.name;
            StartCoroutine(CaptureShotRoutine(current.name));
            current = null;
        }

        // Enters the phase that shot `i` belongs to. Shots are grouped:
        // 01 -> ShowPhoto; 02-04 -> Gather; 05-07 -> Reveal; 08 -> (Shown arrives by itself).
        bool ArmNextShot()
        {
            var next = queue[0];
            // gesture-script mode: the replay drives every transition - no SetPhase, no anchor
            // injection. The early Gather shots hold until Gather actually begins, then offset
            // from its entry (v12 lesson: arming them on wall-clock caught ShowPhoto instead).
            if (gestureMode && (next.name.StartsWith("02") || next.name.StartsWith("03") || next.name.StartsWith("04"))
                && gatherEntryRealtime < 0f)
            {
                return false; // scripted pinch has not engaged yet; keep the shot queued
            }
            current = next;
            queue.RemoveAt(0);
            if (gestureMode)
            {
                waitStart = (current.name.StartsWith("02") || current.name.StartsWith("03") || current.name.StartsWith("04"))
                    ? gatherEntryRealtime
                    : Time.realtimeSinceStartup;
                return true;
            }
            var phaseName = PhaseForShot(current.name);
            try
            {
                if (phaseName != null)
                {
                    // a real pinch would have produced this anchor 1.2 m ahead of the camera
                    if (anchorField != null && cam != null)
                    {
                        anchorField.SetValue(ctrl, cam.transform.position + cam.transform.forward * 1.2f);
                        if (anchorFlag != null) anchorFlag.SetValue(ctrl, true);
                    }
                    var v = Enum.Parse(phaseProp.PropertyType, phaseName);
                    setPhase.Invoke(ctrl, new object[] { v });
                }
                waitStart = Time.realtimeSinceStartup;
                return true;
            }
            catch (Exception ex)
            {
                manifest.Add("DRIVE_FAILED " + current.name + " " + ex.GetType().Name + " " + ex.Message);
                return false;
            }
        }

        static string PhaseForShot(string shot)
        {
            if (shot.StartsWith("01")) return "ShowPhoto";
            if (shot.StartsWith("02") || shot.StartsWith("03") || shot.StartsWith("04")) return "Gather";
            // Only shot 05 enters Reveal; 06/07/08 ride the SAME continuous reveal and sample
            // by _phaseT thresholds. Re-entering per shot (v1) reset _phaseT every time and
            // produced three near-identical 25% frames instead of propagation evidence.
            if (shot.StartsWith("05")) return "Reveal";
            if (shot.StartsWith("09")) return "GatherBack";
            return null;
        }

        float shownSince = -1f;

        // world position of the first memory node that has not activated yet (null if none)
        Vector3? FindFirstInactiveNode()
        {
            try
            {
                var f = ctrl.GetType().GetField("memoryNodes", BindingFlags.Public | BindingFlags.Instance);
                var arr = f?.GetValue(ctrl) as Array;
                if (arr == null) return null;
                foreach (var item in arr)
                {
                    var mb = item as MonoBehaviour;
                    if (mb == null) continue;
                    var act = mb.GetType().GetProperty("Activated");
                    if (act != null && (bool)act.GetValue(mb, null)) continue;
                    return mb.transform.position;
                }
            }
            catch { }
            return null;
        }

        float GetPhaseT()
        {
            try { return Convert.ToSingle(phaseTField.GetValue(ctrl)); } catch { return -1f; }
        }

        string CurrentPhase()
        {
            try { return phaseProp?.GetValue(ctrl)?.ToString() ?? "?"; } catch { return "?"; }
        }

        void EnterSceneSwitch()
        {
            sceneSwitchState = 1;
            try
            {
                setPhase.Invoke(ctrl, new object[] { Enum.Parse(phaseProp.PropertyType, "ShowPhoto") });
            }
            catch (Exception ex) { manifest.Add("SWITCH_BACK_FAILED " + ex.GetType().Name); }
        }

        // 09: proves the flow can be re-entered - back to photo page, switch scene index, capture.
        void SceneSwitchStep()
        {
            switch (sceneSwitchState)
            {
                case 1:
                    sceneSwitchState = 2;
                    waitStart = Time.realtimeSinceStartup;
                    break;
                case 2:
                    if (Time.realtimeSinceStartup - waitStart < 0.5f) return;
                    try
                    {
                        var apply = ctrl.GetType().GetMethod("ApplySceneIndex",
                            BindingFlags.Public | BindingFlags.Instance);
                        // relative switch: next scene after the current index (waterfall -> autumn)
                        var idxField = ctrl.GetType().GetField("sceneIndex", BindingFlags.Public | BindingFlags.Instance);
                        int cur = idxField != null ? Convert.ToInt32(idxField.GetValue(ctrl)) : 0;
                        int len = 5;
                        var arr = ctrl.GetType().GetField("splatSceneVariants", BindingFlags.Public | BindingFlags.Instance)?.GetValue(ctrl) as Array;
                        if (arr != null && arr.Length > 0) len = arr.Length;
                        apply?.Invoke(ctrl, new object[] { (cur + 1) % len });
                        waitStart = Time.realtimeSinceStartup;
                        sceneSwitchState = 3;
                    }
                    catch (Exception ex) { manifest.Add("SWITCH_SCENE_FAILED " + ex.GetType().Name); Finish(5); }
                    break;
                case 3:
                    if (Time.realtimeSinceStartup - waitStart < 0.4f) return;
                    if (_pendingShot != "11_scene2_photo")
                    {
                        _pendingShot = "11_scene2_photo";
                        StartCoroutine(CaptureShotRoutine("11_scene2_photo"));
                        return;
                    }
                    if (_captureBusy) return; // the last capture must finish before exiting
                    WriteManifest();
                    Finish(0);
                    break;
            }
        }

        void CaptureAudit(string shot)
        {
            if (Environment.GetEnvironmentVariable("ECHOBLOOM_VISUAL_AUDIT") != "1") return;
            if (shot != "01_showphoto" && shot != "08_shown_settled") return;

            float fov = cam.fieldOfView;
            float aspect = cam.aspect;
            try
            {
                // Reference-device estimate only. 1280:720 at 25.8 degrees gives about 44.3 degrees horizontally.
                cam.aspect = (float)W / H;
                cam.fieldOfView = 25.8f;
                SaveAuditFrame("audit-narrow-" + shot);
            }
            finally
            {
                cam.fieldOfView = fov;
                cam.aspect = aspect;
            }

            if (shot != "08_shown_settled" || CurrentPhase() != "Shown") return;
            var renderer = FindObjectOfType<GaussianSplatting.Runtime.GaussianSplatRenderer>();
            if (!renderer) return;
            float size = renderer.m_SplatScale;
            float opacity = renderer.m_OpacityScale;
            var hud = QuadHud.Instance;
            bool hudActive = hud && hud.gameObject.activeSelf;
            try
            {
                if (hud) hud.gameObject.SetActive(false);
                renderer.ClearRevealEffect();
                manifest.Add($"audit camera pos={cam.transform.position} rot={cam.transform.rotation} fov={fov} " +
                             $"content pos={renderer.transform.position} rot={renderer.transform.rotation} scale={renderer.transform.lossyScale}");
                renderer.m_SplatScale = 2.6f;
                renderer.m_OpacityScale = 1.8f;
                SaveAuditFrame("audit-ugs-m8-2p6-opacity-1p8");
                renderer.m_SplatScale = 1.0f;
                SaveAuditFrame("audit-ugs-size-1p0-opacity-1p8");
                renderer.m_OpacityScale = 1.0f;
                SaveAuditFrame("audit-ugs-size-1p0-opacity-1p0");
                renderer.m_SplatScale = 1.5f;
                renderer.m_OpacityScale = 1.2f;
                SaveAuditFrame("audit-ugs-size-1p5-opacity-1p2");
            }
            finally
            {
                renderer.m_SplatScale = size;
                renderer.m_OpacityScale = opacity;
                if (hud) hud.gameObject.SetActive(hudActive);
            }
        }

        void SaveAuditFrame(string name)
        {
            var texture = RenderCam();
            try { File.WriteAllBytes(Path.Combine(outDir, name + ".png"), texture.EncodeToPNG()); }
            finally { Destroy(texture); }
        }

        System.Collections.IEnumerator CaptureShotRoutine(string name)
        {
            _captureBusy = true;
            Texture2D tex;
            if (Application.isBatchMode)
            {
                tex = RenderCam();
            }
            else
            {
                // CaptureScreenshot(path) captures the FULL PRESENTED frame (IMGUI included);
                // CaptureScreenshotAsTexture at WaitForEndOfFrame runs before IMGUI draws and
                // missed the UI entirely (v24).
                var full = Path.Combine(outDir, "_full_" + name + ".png");
                UnityEngine.ScreenCapture.CaptureScreenshot(full, 1);
                var t0 = Time.realtimeSinceStartup;
                while (!File.Exists(full) && Time.realtimeSinceStartup - t0 < 5f)
                    yield return null;
                if (!File.Exists(full))
                { tex = RenderCam(); }
                else
                { tex = LoadTexture(full); }
            }
            try
            {
                if (_captureW < 0) { _captureW = tex.width; _captureH = tex.height; }
                var rt = RenderTexture.GetTemporary(_captureW, _captureH, 0);
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                var small = new Texture2D(_captureW, _captureH, TextureFormat.RGBA32, false);
                small.ReadPixels(new Rect(0, 0, _captureW, _captureH), 0, 0);
                small.Apply();
                RenderTexture.active = null;
                File.WriteAllBytes(Path.Combine(outDir, name + ".png"), small.EncodeToPNG());
                Destroy(small);
                RenderTexture.ReleaseTemporary(rt);
                CaptureAudit(name);
                string phase = "?";
                float phaseT = -1f;
                try { phase = phaseProp?.GetValue(ctrl)?.ToString() ?? "?"; } catch { }
                try { phaseT = Convert.ToSingle(phaseTField.GetValue(ctrl)); } catch { }
                var nodes = ctrl is PinchSceneController controller ? controller.NodesActivated : 0;
                manifest.Add(name + ".png phase=" + phase + " phaseT=" + phaseT.ToString("F2") +
                             " nodes=" + nodes + (name == "08b_memory_nodes" ? " source=probe-anchor-injection" : ""));
            }
            catch (Exception ex)
            {
                manifest.Add(name + " capture_failed:" + ex.GetType().Name + " " + ex.Message);
            }
            finally
            {
                Destroy(tex);
                _captureBusy = false;
            }
        }

        void WriteManifest()
        {
            try { File.WriteAllLines(Path.Combine(outDir, "capture_manifest.txt"), manifest.ToArray()); } catch { }
        }

        void Finish(int code)
        {
            finished = true;
            WriteManifest();
            foreach (var l in manifest) Debug.Log("[FrameCapture] " + l);
#if UNITY_EDITOR
            UnityEditor.EditorApplication.Exit(code);
#else
            Application.Quit(code);
#endif
        }
    }
}
#endif
