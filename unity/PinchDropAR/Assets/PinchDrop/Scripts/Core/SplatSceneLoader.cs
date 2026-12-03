using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace PinchDrop
{
    /// <summary>scenes.json 单条目（与 Windows 原型 prototype/scenes.json 同构）。</summary>
    [Serializable]
    public class SceneEntry
    {
        public string id;
        public string title;
        public string title_en;
        public string model;
        public string photo;
        public float size_mul = 1f;
        public float alpha_mul = 1f;
    }

    [Serializable]
    public class SceneRegistry
    {
        public List<SceneEntry> scenes;
    }

    /// <summary>
    /// 运行时读取 StreamingAssets/scenes.json（与原型共用同一注册表），
    /// 把 size_mul/alpha_mul 应用到对应高斯变体（Splat_&lt;id&gt;）的渲染参数。
    ///
    /// ⚠️ 平台差异（R261 实测发现的真机 bug，此前只在 Windows 验证过）：
    /// Android 上 Application.streamingAssetsPath 形如
    /// <c>jar:file:///data/app/.../base.apk!/assets/</c>——StreamingAssets 是打在 APK 里的，
    /// <see cref="File.Exists(string)"/> 恒为 false、<see cref="File.ReadAllText(string)"/> 必然抛异常。
    /// 若沿用 File API，真机上 Load() 恒返回 null，size_mul/alpha_mul 一个都不会被应用
    /// （waterfall 的 2.6 倍缩放 / 1.8 倍不透明度全部丢失，场景会又小又暗）。
    /// 因此真机必须走 <see cref="UnityWebRequest"/>；桌面/编辑器用 File API 即可。
    /// </summary>
    public static class SplatSceneLoader
    {
        /// <summary>同步读取（仅桌面/编辑器有效；Android 上请用 <see cref="LoadAsync"/>）。</summary>
        public static SceneRegistry Load()
        {
            try
            {
                var path = Path.Combine(Application.streamingAssetsPath, "scenes.json");
                if (!File.Exists(path))
                {
                    Debug.LogWarning($"[SplatSceneLoader] 未找到 {path}");
                    return null;
                }
                return JsonUtility.FromJson<SceneRegistry>(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SplatSceneLoader] 解析失败: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// 平台无关的异步读取：Android 走 UnityWebRequest 读 APK 内的 StreamingAssets，
        /// 其余平台等价于 <see cref="Load"/>。用法：<c>yield return LoadAsync(r => { ... });</c>
        /// </summary>
        public static IEnumerator LoadAsync(Action<SceneRegistry> onDone)
        {
            var path = Path.Combine(Application.streamingAssetsPath, "scenes.json");

            if (Application.platform != RuntimePlatform.Android)
            {
                onDone(Load());
                yield break;
            }

            using (var www = UnityWebRequest.Get(path))
            {
                yield return www.SendWebRequest();
                if (www.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogWarning($"[SplatSceneLoader] UnityWebRequest 读取失败: {www.error} ({path})");
                    onDone(null);
                }
                else
                {
                    SceneRegistry reg = null;
                    try
                    {
                        reg = JsonUtility.FromJson<SceneRegistry>(www.downloadHandler.text);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[SplatSceneLoader] 解析失败: {ex.Message}");
                    }
                    onDone(reg);
                }
            }
        }

        /// <summary>按变体名 Splat_&lt;id&gt; 匹配注册表条目并应用渲染参数，返回应用数量（同步版）。</summary>
        public static int ApplyToVariants(GameObject[] variants)
        {
            return Apply(variants, Load());
        }

        /// <summary>
        /// <see cref="ApplyToVariants"/> 的协程版——真机（Android）请用这个。
        /// 用法：<c>StartCoroutine(SplatSceneLoader.ApplyToVariantsAsync(variants));</c>
        /// </summary>
        public static IEnumerator ApplyToVariantsAsync(GameObject[] variants)
        {
            SceneRegistry reg = null;
            yield return LoadAsync(r => reg = r);
            Apply(variants, reg);
        }

        static int Apply(GameObject[] variants, SceneRegistry reg)
        {
            if (reg?.scenes == null || variants == null) return 0;
            int applied = 0;
            foreach (var v in variants)
            {
                if (v == null) continue;
                var entry = reg.scenes.Find(s =>
                    !string.IsNullOrEmpty(s.id) &&
                    v.name.IndexOf(s.id, StringComparison.OrdinalIgnoreCase) >= 0);
                if (entry == null) continue;
                var r = v.GetComponentInChildren<GaussianSplatting.Runtime.GaussianSplatRenderer>(true);
                if (r == null) continue;
                r.m_SplatScale = entry.size_mul;
                r.m_OpacityScale = entry.alpha_mul;
                applied++;
                Debug.Log($"[SplatSceneLoader] {v.name} <- {entry.id} size={entry.size_mul} alpha={entry.alpha_mul}");
            }
            return applied;
        }

        // ---------------- M7 (D7): robust staging metadata ----------------

        /// <summary>
        /// Per-scene robust staging (median content center + p90 radius), computed offline by
        /// SceneBuilder.ComputeSceneStaging into StreamingAssets/scene_staging.json. The asset
        /// bounds are outlier-inflated, so the bounds center is NOT where the scene visually is;
        /// v6/v7 staged by bounds and put the camera inside the waterfall.
        /// </summary>
        [Serializable]
        public class SceneStaging
        {
            public string id;
            public float[] center;
            public float radius;
            public float p95, p985;
            public float[] extent;
            public int splatCount;
            public string assetHash, convention;
            public string importedDataHash;
            public float[] assetToUnityRotation;
            public bool flipDepth;
            public float uniformScale, targetDistance, verticalOffset;
            public float exploreScale, exploreFrontDistance, exploreSideOffset;
            public string orientationEvidence;
        }

        [Serializable]
        class StagingFile { public SceneStaging[] scenes; }

        static readonly Dictionary<string, SceneStaging> s_Staging =
            new Dictionary<string, SceneStaging>();

        public static bool TryGetStaging(string sceneId, out SceneStaging staging)
        {
            return s_Staging.TryGetValue(sceneId, out staging);
        }

        /// <summary>Load scene_staging.json once; platform split mirrors <see cref="LoadAsync"/>.</summary>
        public static IEnumerator LoadStagingAsync()
        {
            if (s_Staging.Count > 0) yield break;
            var path = Path.Combine(Application.streamingAssetsPath, "scene_staging.json");

            if (Application.platform != RuntimePlatform.Android)
            {
                ParseStaging(File.Exists(path) ? File.ReadAllText(path) : null);
                yield break;
            }

            using (var www = UnityWebRequest.Get(path))
            {
                yield return www.SendWebRequest();
                if (www.result == UnityWebRequest.Result.Success) ParseStaging(www.downloadHandler.text);
                else Debug.LogWarning($"[SplatSceneLoader] staging read failed: {www.error}");
            }
        }

        static void ParseStaging(string json)
        {
            if (string.IsNullOrEmpty(json)) return;
            try
            {
                var trimmed = json.Trim();
                // the file holds a bare JSON array; JsonUtility needs a wrapping object
                if (trimmed.StartsWith("["))
                    trimmed = "{\"scenes\":" + trimmed + "}";
                var file = JsonUtility.FromJson<StagingFile>(trimmed);
                if (file?.scenes == null) return;
                foreach (var s in file.scenes)
                    if (s != null && !string.IsNullOrEmpty(s.id) && s.center != null && s.center.Length == 3)
                        s_Staging[s.id] = s;
                Debug.Log($"[SplatSceneLoader] staging loaded for {s_Staging.Count} scenes");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SplatSceneLoader] staging parse failed: {ex.Message}");
            }
        }
    }
}
