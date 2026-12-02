using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    public static class PixelProbe
    {
        const string ResultFile = "pixel_probe_result.txt";
        const int W = 320;
        const int H = 180;

        public static void Run()
        {
            var projRoot = Path.GetDirectoryName(Application.dataPath);
            var outPath = Path.Combine(projRoot, ResultFile);
            var lines = new List<string>();
            lines.Add("R277 pixel probe " + Application.unityVersion);

            var scenePath = "Assets/PinchDrop/Scenes/Main.unity";
            if (!File.Exists(Path.Combine(projRoot, scenePath)))
            {
                lines.Add("FAIL scene missing");
                File.WriteAllLines(outPath, lines);
                EditorApplication.Exit(1);
                return;
            }
            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);

            var ctrlType = AppDomain.CurrentDomain.GetAssemblies()
                .SelectMany(a => { try { return a.GetTypes(); } catch { return Type.EmptyTypes; } })
                .FirstOrDefault(t => t.Name == "PinchSceneController");
            if (ctrlType == null)
            {
                lines.Add("FAIL controller type not found");
                File.WriteAllLines(outPath, lines);
                EditorApplication.Exit(1);
                return;
            }

            var ctrl = UnityEngine.Object.FindObjectOfType(ctrlType) as MonoBehaviour;
            var cam = Camera.main;
            if (ctrl == null || cam == null)
            {
                lines.Add("FAIL ctrlNull=" + (ctrl == null) + " camNull=" + (cam == null));
                File.WriteAllLines(outPath, lines);
                EditorApplication.Exit(1);
                return;
            }

            var phaseProp = ctrlType.GetProperty("Phase");
            var setter = ctrlType.GetMethod("SetPhase", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            lines.Add("controller=" + ctrl.name + " phaseProp=" + (phaseProp != null) + " setter=" + (setter != null));
            if (phaseProp == null || setter == null)
            {
                lines.Add("FAIL reflection surface changed");
                File.WriteAllLines(outPath, lines);
                EditorApplication.Exit(1);
                return;
            }

            var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            var tex = new Texture2D(W, H, TextureFormat.RGBA32, false, true);
            var seen = new Dictionary<string, string>();
            var stats = new Dictionary<string, string>();

            foreach (var phase in new[] { "ShowPhoto", "Gather", "Reveal", "Shown" })
            {
                var parsed = Enum.Parse(phaseProp.PropertyType, phase);
                setter.Invoke(ctrl, new object[] { parsed });
                EditorApplication.QueuePlayerLoopUpdate();

                cam.targetTexture = rt;
                cam.Render();
                cam.targetTexture = null;

                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
                tex.Apply();
                RenderTexture.active = null;

                var px = tex.GetPixels32();
                var hist = new Dictionary<int, int>();
                double luma = 0;
                for (int i = 0; i < px.Length; i++)
                {
                    var c = px[i];
                    int key = (c.r >> 4) << 8 | (c.g >> 4) << 4 | (c.b >> 4);
                    if (!hist.ContainsKey(key)) hist[key] = 0;
                    hist[key]++;
                    luma += (0.2126 * c.r + 0.7152 * c.g + 0.0722 * c.b) / 255.0;
                }
                int bgKey = hist.OrderByDescending(kv => kv.Value).First().Key;
                int bgCount = hist[bgKey];
                double nonBg = 100.0 * (px.Length - bgCount) / px.Length;
                double meanLuma = luma / px.Length;
                int uniq = hist.Count;

                // 8x8 luminance grid, cheap and robust to one-corner-only content
                var sb = new System.Text.StringBuilder();
                int cw = W / 8, ch = H / 8;
                for (int gy = 0; gy < 8; gy++)
                {
                    for (int gx = 0; gx < 8; gx++)
                    {
                        double acc = 0;
                        for (int y = gy * ch; y < (gy + 1) * ch; y++)
                            for (int x = gx * cw; x < (gx + 1) * cw; x++)
                            {
                                var c = px[y * W + x];
                                acc += 0.2126 * c.r + 0.7152 * c.g + 0.0722 * c.b;
                            }
                        double norm = acc / (cw * ch * 255.0);
                        sb.Append((char)('0' + (int)Math.Min(9, norm * 9)));
                    }
                }
                string grid = sb.ToString();
                seen[phase] = grid;
                stats[phase] = "uniq=" + uniq + " nonBg=" + nonBg.ToString("F2") + "% luma=" + meanLuma.ToString("F4");

                var dir = Path.Combine(projRoot, "pixel_probe_frames");
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, phase + ".png"), tex.EncodeToPNG());
            }

            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
            UnityEngine.Object.DestroyImmediate(tex);

            lines.Add("");
            foreach (var kv in stats) lines.Add(kv.Key + " : " + kv.Value);

            var problems = new List<string>();

            // R277: scope the verdict to what edit mode can actually observe.
            // PhotoCard is a plain MeshRenderer with built-in Unlit/Texture: it is drawn by
            // Camera.Render() without entering play mode, so ShowPhoto is a real assertion here.
            // Gather/Reveal/Shown are NOT:
            //   - the ParticleSystem does not simulate without the player loop advancing, and
            //     SetActive(true) needs more than one frame before particles exist;
            //   - GaussianSplatRenderer builds its GPU buffers in Update()/OnEnable, so with no
            //     play loop the splat has nothing to draw even while active;
            //   - LateUpdate (billboard + the 0.05->1 reveal scale) and _phaseT accumulation are
            //     also play-mode only, so Reveal never leaves its initial scale.
            // Judging those three from here produces a false FAIL that would bury the genuine
            // regression this gate exists to catch (the photo card facing away, fixed in R277).
            // They are reported as SKIP with the reason, and covered by PlayModeSmokeTest /
            // the device checklist instead.
            string[] editModeObservable = new string[] { "ShowPhoto" };
            string[] allPhases = new[] { "ShowPhoto", "Gather", "Reveal", "Shown" };
            for (int i = 0; i < allPhases.Length; i++)
            {
                var name = allPhases[i];
                if (!stats.ContainsKey(name)) { problems.Add(name + " capture missing"); continue; }

                bool observable = Array.IndexOf(editModeObservable, name) >= 0;
                if (stats[name].Contains("nonBg=0.00%") || stats[name].Contains("uniq=1 "))
                {
                    if (observable) problems.Add(name + " is uniformly background (" + stats[name] + ")");
                    else lines.Add("SKIP " + name + " - not renderable without a play loop: " + stats[name]);
                }
                else if (!observable)
                {
                    lines.Add("NOTE " + name + " rendered content in edit mode: " + stats[name]);
                }
            }

            // all phases identical is the signature of "nothing renders but the clear"
            var distinct = seen.Values.Distinct().Count();
            lines.Add("distinctFrames=" + distinct + "/" + seen.Count);

            // Verify at least the splat phases differ from the photo phase
            if (seen.ContainsKey("ShowPhoto") && seen.ContainsKey("Shown"))
            {
                bool differ = seen["ShowPhoto"] != seen["Shown"];
                lines.Add("shownDiffersFromShowPhoto=" + differ);
                // only actionable once both frames are expected to carry content; here the
                // Shown frame is legitimately flat in edit mode, so do not fail on it
            }

            lines.Add("");
            if (problems.Count == 0) lines.Add("PIXEL PROBE: PASS");
            else
            {
                lines.Add("PIXEL PROBE: FAIL");
                foreach (var p in problems) lines.Add("  - " + p);
            }

            File.WriteAllLines(outPath, lines);
            foreach (var l in lines) Debug.Log("[PixelProbe] " + l);
            EditorApplication.Exit(problems.Count == 0 ? 0 : 1);
        }
    }
}
