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
    // R279: pixel probe for Gather / Reveal / Shown, the phases the edit-mode probe must SKIP.
    // Edit mode lacks all four preconditions: particles do not simulate, GaussianSplatRenderer
    // builds GPU buffers in Update(), LateUpdate drives billboard and reveal scale, and
    // _phaseT does not accumulate. A real player loop provides all four.
    // Inert unless PINCH_PIXEL_RESULT is set to an output path.
    public class PlayPixelProbe : MonoBehaviour
    {
        const int W = 320;
        const int H = 180;
        static readonly string[] Phases = { "ShowPhoto", "Gather", "Reveal", "Shown" };

        string outPath;
        Component ctrl;
        Camera cam;
        PropertyInfo phaseProp;
        MethodInfo setPhase;
        RenderTexture rt;
        Texture2D tex;
        int idx = -1;
        int frame;
        int hold;
        bool finished;
        string[] report;

        // R283: per-phase timing. R282 took ONE frame per phase and reported Shown 1.712 ms vs
        // Reveal 16.753 ms - the fuller frame "cheaper" by ten times - because
        // GaussianSplatRenderer only sorts when m_FrameCounter % m_SortNthFrame == 0, and a single
        // frame is a coin flip as to which side of that predicate it lands on. Sample thirty per
        // phase, keep the sort and no-sort populations apart, and take a median of each: the
        // pooled distribution is bimodal by construction, so a mean would land in the valley and
        // report a frame cost that no frame actually pays.
        const int TargetSamples = 30;
        readonly List<double> sortMs = new List<double>();
        readonly List<double> nosortMs = new List<double>();
        // R284: a few pre/post counter pairs, printed with the result. They are what proves the
        // bucket label is attached to the frame that drew rather than to the one that followed.
        // R284: phase names already represented in the audit block, and the block itself.
        readonly List<string> sanityPhases = new List<string>();
        readonly List<string> sanityList = new List<string>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            var target = Environment.GetEnvironmentVariable("PINCH_PIXEL_RESULT");
            if (string.IsNullOrEmpty(target)) return;
            var go = new GameObject("PlayPixelProbe");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<PlayPixelProbe>().outPath = target;
        }

        void Start()
        {
            try
            {
                rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32);
                rt.Create();
                tex = new Texture2D(W, H, TextureFormat.RGBA32, false, true);

                var ct = Resolve("PinchSceneController");
                if (ct != null)
                {
                    ctrl = UnityEngine.Object.FindObjectOfType(ct) as MonoBehaviour;
                    phaseProp = ct.GetProperty("Phase", BindingFlags.Public | BindingFlags.Instance);
                    setPhase = ct.GetMethod("SetPhase", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                }
                cam = Camera.main;

                // GaussianSplatRenderer inventory: tells "asset missing" apart from
                // "asset present but buffers absent" apart from "buffers present but nothing drawn".
                var gsWe = Resolve("GaussianSplatRenderer");
                string gsInfo = "gs=NOT_FOUND";
                if (gsWe != null)
                {
                    // includeInactive=true overload: splat roots start deactivated and only
                    // Reveal turns them on, so the plain call answers "0" for a scene that does
                    // contain them. Both counts are reported to keep that distinction visible.
                    var activeObjs = UnityEngine.Object.FindObjectsOfType(gsWe);
                    var allObjs = UnityEngine.Object.FindObjectsOfType(gsWe, true);
                    var parts = new System.Collections.Generic.List<string>();
                    foreach (var o in allObjs)
                    {
                        var mb = o as MonoBehaviour;
                        if (mb == null) continue;
                        var af = gsWe.GetField("m_Asset", BindingFlags.Public | BindingFlags.Instance);
                        var av = af != null ? af.GetValue(o) : null;
                        var vf = gsWe.GetField("m_GpuView", BindingFlags.NonPublic | BindingFlags.Instance);
                        var vv = vf != null ? vf.GetValue(o) : null;
                        parts.Add(mb.name + "[active=" + mb.gameObject.activeInHierarchy + ",asset=" + (av != null) + ",view=" + (vv != null) + "]");
                    }
                    gsInfo = "gsActive=" + activeObjs.Length + " gsTotal=" + allObjs.Length + " " + string.Join(" ", parts.ToArray());
                }

                report = new string[Phases.Length + 2];
                report[0] = "R279 play pixel";
                report[1] = gsInfo;
            }
            catch (Exception ex)
            {
                report = new[] { "BOOT_FAILED " + ex.GetType().Name + " " + ex.Message };
                idx = Phases.Length;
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
            if (idx < 0)
            {
                if (frame < 25) return;
                Next();
                return;
            }
            hold++;
            if (hold < 8) return;

            // R283: keep sampling until this phase has enough timed frames instead of capturing
            // one and moving on. Thirty per phase, because GaussianSplatRenderer only sorts on
            // frames where m_FrameCounter % m_SortNthFrame == 0. R282 took a single frame per
            // phase and published Shown 1.712 ms vs Reveal 16.753 ms - the fuller frame "cheaper"
            // by ten times - which is just the coin flip of a sort frame vs a plain frame landing
            // in different phases. The count difference is the evidence that the old numbers were
            // noise, so it is recorded rather than hidden behind a median.
            if (idx < Phases.Length && (sortMs.Count + nosortMs.Count) < TargetSamples)
            {
                Sample(Phases[idx], idx);
                return;
            }

            if (idx < Phases.Length) Commit(Phases[idx]);
            Next();
        }

        void Commit(string phase)
        {
            // capture the counts BEFORE clearing, and classify observability explicitly.
            // R284: "sortN == 0" has two completely different meanings and conflating them
            // is how a plausible-looking table gets published with meaningless columns:
            //   no splat object active this phase  -> there was nothing to sort, label is N/A
            //   splat active but counter unreadable -> the split FAILED, numbers are unusable
            int sortN = sortMs.Count;
            int nosortN = nosortMs.Count;
            var all = new System.Collections.Generic.List<double>();
            all.AddRange(sortMs);
            all.AddRange(nosortMs);

            if (all.Count == 0)
            {
                report[idx + 2] = phase + " nosamples";
                return;
            }

            bool splatLive = SplatActiveNow();
            string split;
            if (sortN > 0)
                split = " sort=" + MedianOf(sortMs).ToString("F3")
                      + " nosort=" + MedianOf(nosortMs).ToString("F3")
                      + " n=" + all.Count + "(s" + sortN + "/n" + nosortN + ")";
            else if (splatLive)
                split = " SPLIT_UNREADABLE(all=" + all.Count + " unlabelled)";
            else
                split = " SPLIT_NA(no_splat_object) n=" + all.Count;

            report[idx + 2] = phase + " median=" + MedianOf(all).ToString("F3") + "ms" + split;
            sortMs.Clear();
            nosortMs.Clear();
        }

        // true when at least one GaussianSplatRenderer component exists and its GameObject
        // is active in the hierarchy right now. Distinguishes "no splats to sort" from
        // "splats present but I could not read the counter".
        static bool SplatActiveNow()
        {
            try
            {
                if (gsCached == null) gsCached = Resolve("GaussianSplatRenderer");
                if (gsCached == null) return false;
                var act = UnityEngine.Object.FindObjectsOfType(gsCached);
                return act.Length > 0;
            }
            catch { return false; }
        }

        static double MedianOf(System.Collections.Generic.List<double> v)
        {
            if (v == null || v.Count == 0) return -1;
            var s = new System.Collections.Generic.List<double>(v);
            s.Sort();
            return s[s.Count / 2];
        }

        // R283: the renderer's sort cadence, read from the object itself rather than assumed.
        // m_SortNthFrame is public (L239) and defaults to 1; m_FrameCounter is internal (L282) and
        // advances every frame regardless, so the predicate that decides whether THIS frame paid
        // for a radix sort is m_FrameCounter % m_SortNthFrame == 0, evaluated before the increment.
        static int SortNthFrameOf(object gs)
        {
            try
            {
                var f = gs.GetType().GetField("m_SortNthFrame",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (f != null) return (int)f.GetValue(gs);
            }
            catch { }
            return 1;
        }

        static int FrameCounterOf(object gs)
        {
            try
            {
                var f = gs.GetType().GetField("m_FrameCounter",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (f != null) return (int)f.GetValue(gs);
            }
            catch { }
            return -1;
        }

        void Next()
        {
            hold = 0;
            idx++;
            if (idx >= Phases.Length) { Finish(); return; }
            if (ctrl != null && phaseProp != null && setPhase != null)
            {
                try
                {
                    // R279: walk the phases in order and never skip one. SetPhase is not an
                    // idempotent state setter - it only activates splatScene on the Reveal
                    // edge (PinchSceneController.SetPhase: "if (p == Reveal && splatScene)"),
                    // so jumping ShowPhoto -> Shown leaves EVERYTHING deactivated
                    // (photoCard off because p != ShowPhoto, particles off because p is
                    // neither Gather nor Reveal, splatScene off because Reveal never ran) and
                    // renders pure clear colour. That ordering dependency is a real
                    // robustness gap worth fixing in the controller, but a probe must not
                    // capture frames through an illegal path and then blame rendering.
                    // R280: supply the anchor a real pinch would have produced, before changing
                    // phase. _anchor is written ONLY in OnHandPress (PinchSceneController L121 on
                    // this tree), and _anchorValid gates the relocation added in R280, so calling
                    // SetPhase without a gesture leaves the splat root at its authored position
                    // (0, 1.2, -3) while the camera sits at (0, 1.5, -3) - 0.3 m below it and inside
                    // the near plane, i.e. culled. That is a harness artifact, not a rendering
                    // defect: a user always pinches first. Put the anchor 1.2 m in front of the
                    // camera and let the controller relocate the root there like the real path.
                    if (ctrl != null)
                    {
                        var anchorField = ctrl.GetType().GetField("_anchor",
                            BindingFlags.NonPublic | BindingFlags.Instance);
                        var anchorFlag = ctrl.GetType().GetField("_anchorValid",
                            BindingFlags.NonPublic | BindingFlags.Instance);
                        if (anchorField != null && cam != null)
                        {
                            anchorField.SetValue(ctrl, cam.transform.position + cam.transform.forward * 1.2f);
                            if (anchorFlag != null) anchorFlag.SetValue(ctrl, true);
                        }
                    }

                    var v = Enum.Parse(phaseProp.PropertyType, Phases[idx]);
                    setPhase.Invoke(ctrl, new object[] { v });

                    // Reveal registers the splat root over its animation, so advance a few
                    // extra frames through Update() before sampling anything downstream of it.
                    if (idx > 0) hold = -4;
                }
                catch (Exception ex) { report[1] = report[1] + " drive:" + Phases[idx] + ":" + ex.GetType().Name; }
            }
        }

        void Sample(string phase, int slot)
        {
            try
            {
                if (cam == null) { report[slot + 2] = phase + "=no_camera"; return; }
                // R282: time the render plus its readback. ReadPixels is a pipeline sync: the CPU
                // cannot return from it until the driver has retired the frame, so the interval
                // below is an upper bound on "this phase's frame was fully drawn" rather than
                // an enqueue-time. The readback cost is identical in every phase and therefore
                // cancels when the phases are subtracted; what survives the subtraction is the
                // difference in submitted work, which is what we want to attribute to the splats.
                var sw = System.Diagnostics.Stopwatch.StartNew();
                // R284: snapshot the sort state BEFORE rendering, not after.
                // GaussianSplatRenderer.Update() tests "m_FrameCounter % m_SortNthFrame == 0" at L120
                // and only THEN does "++m_FrameCounter" at L122, so the counter the predicate saw is
                // the value that existed when the frame started. R283 read the counter after cam.Render()
                // returned - i.e. after the increment - and therefore classified every frame by the NEXT
                // frame's parity. That is a one-frame phase shift, and with m_SortNthFrame == 2 it swaps
                // the two buckets wholesale rather than blurring them, which is exactly the shape R283
                // observed: nosort consistently SLOWER than sort in two independent runs. A sorted frame
                // cannot plausibly be cheaper than an unsorted one, so the label was the suspect, not the GPU.
                int preCounter = -1;
                int preNth = 1;
                bool snapshotOk = false;
                try
                {
                    var gsT = Resolve("GaussianSplatRenderer");
                    if (gsT != null)
                    {
                        var live = UnityEngine.Object.FindObjectsOfType(gsT, true);
                        foreach (var o in live)
                        {
                            if (o == null) continue;
                            var mb = o as MonoBehaviour;
                            if (mb == null || !mb.gameObject.activeInHierarchy) continue;
                            preNth = SortNthFrameOf(o);
                            preCounter = FrameCounterOf(o);
                            snapshotOk = preCounter >= 0;
                            break;
                        }
                    }
                }
                catch { snapshotOk = false; }

                cam.targetTexture = rt;
                cam.Render();
                cam.targetTexture = null;
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
                tex.Apply();
                RenderTexture.active = null;
                sw.Stop();
                double elapsed = sw.Elapsed.TotalMilliseconds;

                // R284: the frame that just drew was a sort frame iff the PRE-render counter satisfied
                // the predicate. Post-render counter is deliberately not consulted here any more.
                int postCounter = -1;
                try
                {
                    var gsT2 = Resolve("GaussianSplatRenderer");
                    if (gsT2 != null)
                    {
                        var live2 = UnityEngine.Object.FindObjectsOfType(gsT2, true);
                        foreach (var o in live2)
                        {
                            if (o == null) continue;
                            var mb = o as MonoBehaviour;
                            if (mb == null || !mb.gameObject.activeInHierarchy) continue;
                            postCounter = FrameCounterOf(o);
                            break;
                        }
                    }
                }
                catch { postCounter = -1; }

                bool isSortFrame;
                if (snapshotOk) isSortFrame = preNth > 1 && (preCounter % preNth) == 0;
                else isSortFrame = false;

                if (isSortFrame) sortMs.Add(elapsed);
                else nosortMs.Add(elapsed);

                // R284: one audit line per phase, not the first N frames overall.
                // Keeping a global first-N window only ever captured ShowPhoto, where no splat
                // object is active and pre/post are legitimately -1, so the evidence was empty
                // exactly for the phases that needed auditing.
                if (!sanityPhases.Contains(phase))
                {
                    sanityPhases.Add(phase);
                    sanityList.Add(phase + " pre=" + preCounter + " post=" + postCounter
                                   + " nth=" + preNth + " splatLive=" + snapshotOk + " sort=" + isSortFrame);
                }

                var px = tex.GetPixels32();
                var hist = new System.Collections.Generic.Dictionary<int, int>();
                double luma = 0;
                foreach (var c in px)
                {
                    int k = ((c.r >> 3) << 10) | ((c.g >> 3) << 5) | (c.b >> 3);
                    if (!hist.ContainsKey(k)) hist[k] = 0;
                    hist[k]++;
                    luma += (0.2126 * c.r + 0.7152 * c.g + 0.0722 * c.b) / 255.0;
                }
                int bg = 0;
                foreach (var kv in hist) if (kv.Value > bg) bg = kv.Value;
                double nonBg = 100.0 * (px.Length - bg) / px.Length;
                report[slot + 2] = phase + " uniq=" + hist.Count + " nonBg=" + nonBg.ToString("F2") + " luma=" + (luma / px.Length).ToString("F4") + SplatStateAt(phase);
            }
            catch (Exception ex)
            {
                report[slot + 2] = phase + " failed:" + ex.GetType().Name;
            }
        }

        static Type gsCached;

        // R279: the splat state AT THE MOMENT this phase was sampled. Measured once in Start()
        // it only ever showed the initial inactive set, which says nothing about whether Reveal
        // actually turns them on - and that is the whole question. active+view together separate
        // the three possible causes of a blank splat frame:
        //   active=False        -> Reveal never turned the root on (activation path broken)
        //   active=True view=non -> root is on, GPU buffers built, so the draw itself is the problem
        //   active=True view=null-> root on but Update() never built buffers (ordering/frame issue)
        string SplatStateAt(string phase)
        {
            try
            {
                if (gsCached == null) gsCached = Resolve("GaussianSplatRenderer");
                if (gsCached == null) return " gs=NOT_FOUND";
                var act = UnityEngine.Object.FindObjectsOfType(gsCached);
                var all = UnityEngine.Object.FindObjectsOfType(gsCached, true);
                int views = 0;
                foreach (var o in all)
                {
                    var vf = gsCached.GetField("m_GpuView", BindingFlags.NonPublic | BindingFlags.Instance);
                    if (vf != null && vf.GetValue(o) != null) views++;
                }
                return " [gsActive=" + act.Length + "/" + all.Length + " gpuViews=" + views + "]";
            }
            catch (Exception e) { return " [gsStateErr:" + e.GetType().Name + "]"; }
        }

        void Finish()
        {
            finished = true;
            var outLines = new System.Collections.Generic.List<string>();
            foreach (var r in report)
            {
                if (r != null) outLines.Add(r);
            }

            // R284: the counter pairs, so the bucket label can be audited rather than trusted.
            // A sort frame must show preCounter satisfying the predicate and postCounter = preCounter + 1
            // (GaussianSplatRenderer.Update runs between the two reads); if these do not line up
            // the split is not measuring what it claims and the timing columns must be ignored.
            if (sanityList.Count > 0)
            {
                outLines.Add("");
                outLines.Add("sanity (pre/post m_FrameCounter per phase):");
                foreach (var s in sanityList) outLines.Add("  " + s);
            }
            try { File.WriteAllLines(outPath, outLines.ToArray()); } catch { }
            foreach (var l in outLines) Debug.Log("[PlayPixel] " + l);

            // Terminate the editor so the runner process returns and can read the file.
            // EditorApplication only exists in editor assemblies; this probe lives in the
            // runtime asmdef (Core) and is compiled into the Android player too, (R294 fix).
#if UNITY_EDITOR
            UnityEditor.EditorApplication.Exit(0);
#else
            Application.Quit(0);
#endif
        }
    }
}
#endif
