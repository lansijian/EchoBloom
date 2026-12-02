// R297: this whole file is editor-only. It is a PROBE, not runtime behaviour.
// Kept under Scripts/Core (not Scripts/Editor) because Unity refuses to AddComponent a
// MonoBehaviour that lives in an Editor folder - and the launcher attaches these at play time.
// Compiled out of every player build by the file-scoped #if below, so no UnityEditor symbol can
// ever reach a player assembly regardless of which folder the file sits in.
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace PinchDrop
{
    // R287: Gaussian splat cost, measured by the GPU's own clock instead of a CPU stopwatch.
    //
    // WHY THE PREVIOUS APPROACH COULD NOT WORK
    // R282 timed one frame around Camera.Render() and got 16.7 vs 1.7 ms. R283 took thirty and got
    // 2.3 vs 2.6 ms but with the sort/no-sort label off by one frame (fixed in R284). R284's fixed
    // version then measured the same code at 2.3, 41 and 22 ms across three runs. Those three
    // numbers are not three estimates of one quantity: Stopwatch around Render() measures how long
    // the CPU takes to ENQUEUE work plus however long it blocks in the readback, on a machine whose
    // state the harness does not control. A number that moves 20x between runs is not noisy, it is
    // measuring something other than what it was labelled with.
    //
    // THE RIGHT CLOCK
    // FrameTimingManager asks the driver how long the GPU actually spent on a frame. Completely
    // different quantity, and not influenced by background programs fighting the CPU. Its catches:
    //   1. CaptureFrameTimings() must be called, off by default (battery).
    //   2. It is ASYNCHRONOUS - the frame you capture this way becomes readable a few frames later.
    //      So there is no "time this call", only "tag a window, read the window afterwards".
    //   3. Desktop editor support is patchy, reported times can be negative/zero/garbage.
    // Hence each phase is a WINDOW of at least WindowFrames frames, GPU times collected after they
    // mature, and a median. A CPU stopwatch runs over exactly the same frames purely as a control:
    // when the two agree, the window is honest; when the GPU figure is unstable and the CPU one
    // matches, the GPU figure is unusable rather than the scene being slow.
    public class PlayGpuTimingProbe : MonoBehaviour
    {
        const int W = 320;
        const int H = 180;

        // enough frames inside one phase that the sort cadence (m_SortNthFrame) averages out,
        // and enough history that the asynchronous timings have arrived.
        const int WindowFrames = 60;
        const int Settle = 10;
        const int TimingQueue = 16;

        static readonly string[] Phases = { "ShowPhoto", "Gather", "Reveal", "Shown" };

        readonly List<string> lines = new List<string>();
        readonly List<double> gpuMs = new List<double>();
        readonly List<double> cpuMs = new List<double>();
        readonly Dictionary<string, string> summary = new Dictionary<string, string>();

        string outPath;
        Component ctrl;
        Camera cam;
        PropertyInfo prop;
        MethodInfo setPhase;
        RenderTexture rt;
        Texture2D tex;

        int phaseIndex = -1;
        int phaseFrame;
        int paintedThisPhase;
        int totalGpuSamples;
        bool finished;
        string warmupNote = "";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            var target = Environment.GetEnvironmentVariable("PINCH_GPU_RESULT");
            if (string.IsNullOrEmpty(target)) return;
            var go = new GameObject("PlayGpuTimingProbe");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<PlayGpuTimingProbe>().outPath = target;
        }

        void Start()
        {
            // The GPU clock has to be asked for explicitly; without this GetLatestTimings only
            // ever returns empty. Called before anything else so early frames can mature.
            FrameTimingManager.CaptureFrameTimings();

            rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            tex = new Texture2D(W, H, TextureFormat.RGBA32, false, true);
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;

            var ct = Resolve("PinchSceneController");
            if (ct != null)
            {
                ctrl = UnityEngine.Object.FindObjectOfType(ct) as MonoBehaviour;
                prop = ct.GetProperty("Phase", BindingFlags.Public | BindingFlags.Instance);
                setPhase = ct.GetMethod("SetPhase",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            }
            cam = Camera.main;

            lines.Add("R287 GPU timing probe");
            lines.Add("gfx=" + SystemInfo.graphicsDeviceType + " gpu=" + SystemInfo.graphicsDeviceName);
            lines.Add("ctrl=" + (ctrl != null) + " prop=" + (prop != null) + " method=" + (setPhase != null) + " cam=" + (cam != null));
            lines.Add("windowFrames=" + WindowFrames + " queue=" + TimingQueue);

            if (ctrl == null || prop == null || setPhase == null || cam == null)
            {
                lines.Add("VERDICT SETUP_FAILED");
                Flush();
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
            FrameTimingManager.CaptureFrameTimings();

            if (phaseIndex < 0)
            {
                if (++phaseFrame < Settle) return;
                NextPhase();
                return;
            }

            // paint the scene, then drain whatever timings have matured. Order matters: the
            // frame being timed is the one we just submitted, so the drain must follow the draw.
            Paint();
            Drain();

            if (++phaseFrame > WindowFrames)
            {
                Commit(Phases[phaseIndex]);
                NextPhase();
            }
        }

        void Paint()
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                cam.targetTexture = rt;
                cam.Render();
                cam.targetTexture = null;
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
                tex.Apply();
                RenderTexture.active = null;
                sw.Stop();
                cpuMs.Add(sw.Elapsed.TotalMilliseconds);
                paintedThisPhase++;
            }
            catch (Exception ex)
            {
                lines.Add("paint failed " + ex.GetType().Name);
            }
        }

        void Drain()
        {
            var timings = new FrameTiming[TimingQueue];
            uint got = FrameTimingManager.GetLatestTimings(TimingQueue, timings);
            if (got == 0) return;
            // GetLatestTimings fills from index 0; entries past 'got' are untouched.
            for (int i = 0; i < got && i < timings.Length; i++)
            {
                double g = timings[i].gpuFrameTime;
                if (g > 0.0) { gpuMs.Add(g); totalGpuSamples++; }
            }
        }

        void Commit(string phase)
        {
            var c = new List<double>(cpuMs);
            var g = new List<double>(gpuMs);
            c.Sort();
            g.Sort();

            string cm = c.Count > 0 ? MedianOf(c).ToString("F3") : "n/a";
            string gm = g.Count > 0 ? MedianOf(g).ToString("F3") : "n/a";
            summary[phase] = "cpuMs=" + cm + " gpuMs=" + gm
                           + " n=" + paintedThisPhase + " gpuN=" + g.Count;

            cpuMs.Clear();
            gpuMs.Clear();
            phaseFrame = 0;
            paintedThisPhase = 0;
        }

        static double MedianOf(List<double> v)
        {
            if (v == null || v.Count == 0) return -1;
            return v[v.Count / 2];
        }

        void NextPhase()
        {
            phaseIndex++;
            phaseFrame = 0;
            paintedThisPhase = 0;
            cpuMs.Clear();
            gpuMs.Clear();

            if (phaseIndex >= Phases.Length)
            {
                Finish();
                return;
            }

            try
            {
                var af = ctrl.GetType().GetField("_anchor", BindingFlags.NonPublic | BindingFlags.Instance);
                var vf = ctrl.GetType().GetField("_anchorValid", BindingFlags.NonPublic | BindingFlags.Instance);
                if (af != null && cam != null)
                    af.SetValue(ctrl, cam.transform.position + cam.transform.forward * 1.2f);
                if (vf != null) vf.SetValue(ctrl, true);

                var val = Enum.Parse(prop.PropertyType, Phases[phaseIndex]);
                setPhase.Invoke(ctrl, new object[] { val });
            }
            catch (Exception ex)
            {
                lines.Add("drive " + Phases[phaseIndex] + " failed " + ex.GetType().Name);
            }
        }

        void Finish()
        {
            finished = true;
            lines.Add("");
            foreach (var k in Phases)
            {
                if (summary.ContainsKey(k)) lines.Add(k + " : " + summary[k]);
            }
            lines.Add("");
            lines.Add("totalGpuSamples=" + totalGpuSamples);
            Flush();
        }

        void Flush()
        {
            try { File.WriteAllLines(outPath, lines.ToArray()); } catch { }
            foreach (var l in lines) Debug.Log("[GpuTiming] " + l);
#if UNITY_EDITOR
            UnityEditor.EditorApplication.Exit(0);
#else
            Application.Quit(0);
#endif
        }
    }
}
#endif
