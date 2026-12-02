using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    // R277b: settle the Quad winding question by direct experiment instead of reasoning.
    // Unity's built-in Quad is single sided. Which way its visible face points relative to
    // transform.forward is the only thing that matters here, and it is trivially measurable:
    // put a quad at a fixed spot, aim forward along +Z, put the camera on the +Z side looking
    // back, count pixels; then aim forward along -Z and count again. The orientation that
    // produces pixels is the one whose visible normal points at the camera.
    public static class QuadWinding
    {
        const int W = 200;
        const int H = 120;

        public static void Run()
        {
            var proj = Directory.GetParent(Application.dataPath).FullName;
            var rp = Path.Combine(proj, "quad_winding_result.txt");
            var L = new List<string>();

            // clean slate scene
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var camGo = new GameObject("Cam");
            var cam = camGo.AddComponent<Camera>();
            camGo.transform.position = new Vector3(0f, 0f, 3f);
            camGo.transform.rotation = Quaternion.identity;   // looks towards +Z? see below
            // Unity cameras look along their local +Z, which with identity rotation is world +Z.
            // The quad will sit at the origin, so the camera at z=+3 looking +Z would face away.
            // Point it at the origin explicitly to remove any doubt.
            camGo.transform.LookAt(Vector3.zero);
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0f, 0f, 0f, 1f);

            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "ProbeQuad";
            quad.transform.position = Vector3.zero;
            var mat = new Material(Shader.Find("Unlit/Texture"));
            var tt = new Texture2D(64, 64);
            for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++) tt.SetPixel(x, y, Color.white);
            tt.Apply();
            mat.mainTexture = tt;
            quad.GetComponent<Renderer>().sharedMaterial = mat;

            var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            var tex = new Texture2D(W, H, TextureFormat.RGBA32, false, true);

            // forward = -Z  (aim away from the camera, since camera sits at +Z looking to origin)
            quad.transform.rotation = Quaternion.LookRotation(new Vector3(0f, 0f, -1f), Vector3.up);
            int awayPixels = Count(cam, rt, tex);
            L.Add("forwardPointing_awayFromCamera(-Z)  pixels=" + awayPixels);

            // forward = +Z
            quad.transform.rotation = Quaternion.LookRotation(new Vector3(0f, 0f, 1f), Vector3.up);
            int towardPixels = Count(cam, rt, tex);
            L.Add("forwardPointing_towardCamera(+Z)     pixels=" + towardPixels);

            // identity (default as created by CreatePrimitive)
            quad.transform.rotation = Quaternion.identity;
            int identityPixels = Count(cam, rt, tex);
            L.Add("forward_identity(+Z)                  pixels=" + identityPixels);

            L.Add("");
            L.Add("visibleFaceIsOnForwardSide=" + (towardPixels > awayPixels));
            L.Add("visibleFaceIsOnBackwardSide=" + (awayPixels > towardPixels));

            File.WriteAllLines(rp, L);
            foreach (var l in L) Debug.Log("[QuadWinding] " + l);

            rt.Release();
            Object.DestroyImmediate(rt);
            Object.DestroyImmediate(tex);
            Object.DestroyImmediate(quad);
            Object.DestroyImmediate(camGo);
        }

        static int Count(Camera cam, RenderTexture rt, Texture2D tex)
        {
            cam.targetTexture = rt;
            cam.Render();
            cam.targetTexture = null;
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            var px = tex.GetPixels32();
            int n = 0;
            for (int i = 0; i < px.Length; i++) if (px[i].r > 8 || px[i].g > 8 || px[i].b > 8) n++;
            return n;
        }
    }
}
