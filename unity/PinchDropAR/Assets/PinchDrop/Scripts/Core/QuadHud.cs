using System;
using System.Collections.Generic;
using UnityEngine;

namespace PinchDrop
{
    /// <summary>
    /// M7 (§11) experience HUD - QUADS with pre-rendered text textures, parented to the camera.
    /// This build has no textrendering module (TextMesh/uGUI Text are null in players - v17 NRE,
    /// DiagTextMesh native crash) and IMGUI never reaches camera renders, so the UI is rendered
    /// as mesh-backed alpha-textured quads.
    /// Chinese text and the original gesture diagrams come from tools/make_ui_textures.py.
    /// API mirrors the old ExperienceHud: SetTip/SetGuide/SetProgress/SetWarning/SetToast/SetPaused.
    /// </summary>
    public class QuadHud : MonoBehaviour
    {
        static QuadHud _instance;
        public static QuadHud Instance => _instance;

        readonly Dictionary<string, Texture2D> _tex = new Dictionary<string, Texture2D>();
        GameObject _tip, _guide, _progress, _warning, _toast, _pause, _demo;
        Material _mat;
        bool _warningVisible;
        Mesh _quad;
        readonly List<Material> _materials = new List<Material>();
        MeshRenderer _progressMr, _warningMr, _toastMr, _guideMr;

        void Awake()
        {
            _instance = this;
        }

        void OnDestroy()
        {
            if (_instance == this) _instance = null;
            foreach (var material in _materials) Destroy(material);
            if (_quad) Destroy(_quad);
        }

        public static void AttachTo(Camera cam)
        {
            if (cam == null || Instance != null) return;
            Debug.Log($"[QuadHud] attaching to camera {cam.name} id={cam.GetInstanceID()}");
            var root = new GameObject("QuadHud");
            root.transform.SetParent(cam.transform, false);
            root.AddComponent<QuadHud>().Build();
        }

        Texture2D LoadTex(string name)
        {
            if (_tex.TryGetValue(name, out var t)) return t;
            // Resources.Load paths are relative to the Resources FOLDER itself:
            // Assets/PinchDrop/UI/Resources/Text/<name>.png -> "Text/<name>"
            // ("UI/Text/..." was the v26-v31 invisibility bug - every load returned null)
            t = Resources.Load<Texture2D>("Text/" + name);
            Debug.Log($"[QuadHud] LoadTex({name}) = {(t != null ? "OK " + t.width + "x" + t.height : "NULL")}");
            _tex[name] = t;
            return t;
        }

        const float LineH = 0.044f; // world metres per text line height at ~1.1 m

        static Vector3 LineScale(Texture2D texture)
        {
            float aspect = (float)texture.width / texture.height;
            float height = Mathf.Min(LineH * Mathf.Clamp(texture.height / 78f, 1f, 1.55f), 0.68f / aspect);
            return new Vector3(height * aspect, height, 1f);
        }

        GameObject MakeQuad(string name, Vector3 localPos, string texName, float alpha)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = localPos;
            go.AddComponent<MeshFilter>().sharedMesh = _quad;
            var mr = go.AddComponent<MeshRenderer>();
            var tex = LoadTex(texName);
            var mat = new Material(_mat) { renderQueue = 3000 };
            _materials.Add(mat);
            if (tex != null)
            {
                mat.mainTexture = tex;
                go.transform.localScale = LineScale(tex);
            }
            if (mat.HasProperty(ColorProp)) mat.SetColor(ColorProp, new Color(1f, 1f, 1f, alpha));
            mr.sharedMaterial = mat;
            return go;
        }

        void Build()
        {
            _mat = Resources.Load<Material>("HUDText");
            if (!_mat)
            {
                Debug.LogError("[QuadHud] HUDText material missing from Resources");
                return;
            }

            _quad = new Mesh { name = "EchoBloom HUD Quad" };
            _quad.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f), new Vector3(0.5f, -0.5f, 0f)
            };
            _quad.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
            _quad.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            _quad.RecalculateBounds();

            try
            {
                _tip = MakeQuad("Tip", new Vector3(0f, 0.197f, 1.1f), "tip_pickup", 0.9f);
                _guide = MakeQuad("Guide", new Vector3(0f, 0.118f, 1.1f), "guide", 0.95f);
                _guideMr = _guide.GetComponent<MeshRenderer>();
                _progress = MakeQuad("Progress", new Vector3(0f, -0.197f, 1.1f), "prog_waterfall_0", 0.75f);
                _progressMr = _progress.GetComponent<MeshRenderer>();
                _warning = MakeQuad("Warning", new Vector3(0f, 0.197f, 1.1f), "warn_lost", 0.95f);
                _warningMr = _warning.GetComponent<MeshRenderer>();
                _toast = MakeQuad("Toast", new Vector3(0f, -0.197f, 1.1f), "toast_next", 0.9f);
                _toastMr = _toast.GetComponent<MeshRenderer>();
                _pause = MakeQuad("Pause", new Vector3(0f, 0.0f, 1.1f), "pause", 0.95f);
                _demo = MakeQuad("Gesture demonstration", new Vector3(0.26f, -0.135f, 1.1f), "hand_open", 1f);
                _demo.SetActive(false);
                _guide.SetActive(false);
                _progress.SetActive(false);
                _warning.SetActive(false);
                _toast.SetActive(false);
                _pause.SetActive(false);
            }
            catch (Exception ex)
            {
                Debug.LogError("[QuadHud] build failed: " + ex.Message);
            }
            Debug.Log($"[QuadHud] built {transform.childCount} quads under {transform.parent?.name}");
        }

        static readonly int ColorProp = Shader.PropertyToID("_Color");

        /// <summary>Show a named texture on a line quad.</summary>
        void ShowLine(GameObject line, MeshRenderer mr, string texName)
        {
            if (line == null || mr == null) return;
            var tex = LoadTex(texName);
            if (tex == null) { line.SetActive(false); return; }
            mr.sharedMaterial.mainTexture = tex;
            line.transform.localScale = LineScale(tex);
            line.SetActive(true);
        }

        public void SetTip(string texName)
        {
            if (!_warningVisible && _tip) ShowLine(_tip, _tip.GetComponent<MeshRenderer>(), texName);
        }

        public void SetGuide(string texName, bool show)
        {
            if (_guide == null) return;
            if (show) ShowLine(_guide, _guideMr, texName);
            else _guide.SetActive(false);
        }

        public void SetDemo(bool show, bool pinching, float seconds)
        {
            if (!_demo) return;
            _demo.SetActive(show);
            if (!show) return;
            string frame = pinching && Mathf.Repeat(seconds, 1.6f) > 0.8f ? "hand_pinch" : "hand_open";
            _demo.GetComponent<MeshRenderer>().sharedMaterial.mainTexture = LoadTex(frame);
            _demo.transform.localScale = Vector3.one * 0.13f;
        }

        public void SetProgress(string texName, bool show)
        {
            if (_progress == null) return;
            if (show) ShowLine(_progress, _progressMr, texName);
            else _progress.SetActive(false);
        }

        public void SetWarning(string texName, bool show)
        {
            if (_warning == null) return;
            _warningVisible = show;
            if (show && _tip) _tip.SetActive(false);
            if (show) ShowLine(_warning, _warningMr, texName);
            else _warning.SetActive(false);
        }

        public void SetToast(string texName, bool show)
        {
            if (_toast == null) return;
            if (show && (_progress == null || !_progress.activeSelf)) ShowLine(_toast, _toastMr, texName);
            else _toast.SetActive(false);
        }

        public void SetPaused(string texName, bool show)
        {
            if (_pause == null) return;
            _pause.SetActive(show);
        }
    }
}
