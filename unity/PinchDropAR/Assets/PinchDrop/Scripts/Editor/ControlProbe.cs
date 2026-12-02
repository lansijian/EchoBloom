using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    /// <summary>
    /// R277: positive control for the pixel probe.
    ///
    /// PixelProbe reported that every phase rendered one flat colour equal to the
    /// camera background. Before calling that a product defect, the harness itself has
    /// to be shown capable of detecting a known-visible object - otherwise a blind
    /// harness and a blank screen produce identical evidence.
    ///
    /// Procedure same scene, same camera, same RenderTexture, three captures:
    ///   A  scene untouched
    ///   B  a default-material cube placed 2 m in front of the camera
    ///   C  the same cube moved behind the camera (negative control)
    /// Reads back pixel counts that differ from the clear colour for each.
    /// If B does not differ from A while C behaves, the harness cannot see geometry at all
    /// and its earlier FAIL must be discarded rather than acted upon.
    /// </summary>
    public static class ControlProbe
    {
        const int W = 320;
        const int H = 180;

        public static void Run()
        {
            var proj = Directory.GetParent(Application.dataPath).FullName;
            var resultPath = Path.Combine(proj, "control_probe_result_cn.txt");
            var lines = new List<string>();

            EditorSceneManager.OpenScene("Assets/PinchDrop/Scenes/Main.unity", OpenSceneMode.Single);
            var cam = Camera.main;
            if (cam == null)
            {
                lines.Add("FAIL no Camera.main");
                File.WriteAllLines(resultPath, lines);
                EditorApplication.Exit(1);
                return;
            }

            var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            var tex = new Texture2D(W, H, TextureFormat.RGBA32, false, true);

            int before = CountNonBackground(cam, rt, tex);

            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "ControlCube";
            cube.transform.position = cam.transform.position + cam.transform.forward * 2f;
            cube.transform.localScale = Vector3.one;

            int withCube = CountNonBackground(cam, rt, tex);

            cube.transform.position = cam.transform.position - cam.transform.forward * 2f;
            int behind = CountNonBackground(cam, rt, tex);

            // R277b: PhotoCard diagnostics. It sits dead centre at 5 m yet contributes
            // zero pixels while our cube at 2 m contributes 10816, so inspect the quad
            // itself: world rotation vs camera forward (a quad facing away is backface
            // culled by Unlit/Texture), renderer.isVisible, and shader/enable state.
            var pc = GameObject.Find("PhotoCard");
            if (pc != null)
            {
                var r = pc.GetComponent<Renderer>();
                var toCam = (cam.transform.position - pc.transform.position).normalized;
                float facing = Vector3.Dot(pc.transform.forward, toCam);
                lines.Add("photoCard_pos=" + pc.transform.position.ToString("F3"));
                lines.Add("photoCard_rot=" + pc.transform.eulerAngles.ToString("F2"));
                lines.Add("photoCard_forward=" + pc.transform.forward.ToString("F3")
                          + " toCam=" + toCam.ToString("F3"));
                lines.Add("photoCard_dotForwardToCam=" + facing.ToString("F4"));
                lines.Add("photoCard_backfaceTowardCam=" + (facing < 0f));
                if (r != null)
                {
                    lines.Add("photoCard_renderer=" + r.GetType().Name
                              + " enabled=" + r.enabled
                              + " isVisible=" + r.isVisible
                              + " mat=" + (r.sharedMaterial != null ? r.sharedMaterial.name : "null")
                              + " shader=" + (r.sharedMaterial != null && r.sharedMaterial.shader != null
                                  ? r.sharedMaterial.shader.name + " supported=" + r.sharedMaterial.shader.isSupported
                                  : "null"));
                }
                var mf = pc.GetComponent<MeshFilter>();
                lines.Add("photoCard_mesh=" + (mf != null && mf.sharedMesh != null ? mf.sharedMesh.name : "null"));

                // Force the quad to face the camera and re-measure: if the count jumps,
                // the zero was backface culling, not a dead render path.
                var look = Quaternion.LookRotation(pc.transform.position - cam.transform.position);
                var saved = pc.transform.rotation;
                pc.transform.rotation = look;
                int flipped = CountNonBackground(cam, rt, tex);
                pc.transform.rotation = saved;
                lines.Add("photoCard_nonBg_original=" + CountNonBackground(cam, rt, tex));
                lines.Add("photoCard_nonBg_afterFacingCam=" + flipped);

                foreach (var mr in pc.GetComponentsInChildren<MeshRenderer>(true))
                {
                    var mats = mr.sharedMaterials;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        var m = mats[i];
                        if (m == null) { lines.Add("  slot" + i + "=null"); continue; }
                        var texProp = m.HasProperty("_MainTex") ? m.GetTexture("_MainTex") : null;
                        lines.Add("  slot" + i + " shader=" + (m.shader != null ? m.shader.name : "null")
                                  + " mainTex=" + (texProp != null ? texProp.name + "(" + texProp.width + "x" + texProp.height + ")" : "null"));
                    }
                }
            }
            else
            {
                lines.Add("photoCard: GameObject 'PhotoCard' not found by name");
            }

            Object.DestroyImmediate(cube);
            rt.Release();
            Object.DestroyImmediate(rt);
            Object.DestroyImmediate(tex);

            lines.Add("R277 pixel-probe positive control");
            lines.Add("nonBackgroundPixels_noObject=" + before);
            lines.Add("nonBackgroundPixels_cubeInFront=" + withCube);
            lines.Add("nonBackgroundPixels_cubeBehind=" + behind);
            lines.Add("");
            lines.Add("HARNESS_CAN_SEE_GEOMETRY=" + (withCube > before + 100));
            lines.Add(withCube > before + 100
                ? "CONTROL PASS - harness renders geometry, earlier pixel FAIL can be acted on"
                : "CONTROL FAIL - harness cannot see any geometry; the pixel probe is blind and its verdict is void");

            File.WriteAllLines(resultPath, lines);
            foreach (var l in lines) Debug.Log("[ControlProbe] " + l);
            EditorApplication.Exit(withCube > before + 100 ? 0 : 2);
        }

        static int CountNonBackground(Camera cam, RenderTexture rt, Texture2D tex)
        {
            cam.targetTexture = rt;
            cam.Render();
            cam.targetTexture = null;

            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
            tex.Apply();
            RenderTexture.active = null;

            var px = tex.GetPixels32();
            var hist = new Dictionary<int, int>();
            for (int i = 0; i < px.Length; i++)
            {
                var c = px[i];
                int key = ((c.r >> 4) << 8) | ((c.g >> 4) << 4) | (c.b >> 4);
                if (!hist.ContainsKey(key)) hist[key] = 0;
                hist[key]++;
            }
            int bgCount = 0;
            foreach (var kv in hist) if (kv.Value > bgCount) bgCount = kv.Value;
            return px.Length - bgCount;
        }
    }
}
