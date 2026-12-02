using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEngine;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;

namespace PinchDrop.EditorTools
{
    /// <summary>
    /// XR Plugin Management 配置（batchmode）：
    /// 创建 XRGeneralSettings（若无）→ 为 Android 创建 Manager → 挂 OpenXRLoader → InitManagerOnStart。
    /// Rokid UXR 基于 OpenXR 架构，openxr_loader.aar 作为 runtime layer 由 com.unity.xr.openxr 集成。
    /// </summary>
    public static class ConfigureXR
    {
        public static void Setup()
        {
            // XRGeneralSettingsPerBuildTarget.GetOrCreate() 是 internal，反射调用
            var getOrCreate = typeof(XRGeneralSettingsPerBuildTarget).GetMethod(
                "GetOrCreate", BindingFlags.Static | BindingFlags.NonPublic);
            var perTarget = (XRGeneralSettingsPerBuildTarget)getOrCreate.Invoke(null, null);
            if (perTarget == null)
            {
                Debug.LogError("[ConfigureXR] 无法创建 XRGeneralSettingsPerBuildTarget");
                return;
            }

            const BuildTargetGroup target = BuildTargetGroup.Android;
            if (!perTarget.HasSettingsForBuildTarget(target))
                perTarget.CreateDefaultSettingsForBuildTarget(target);
            if (!perTarget.HasManagerSettingsForBuildTarget(target))
                perTarget.CreateDefaultManagerSettingsForBuildTarget(target);

            var android = perTarget.SettingsForBuildTarget(target);
            var mgr = android.Manager;
            if (mgr == null)
            {
                Debug.LogError("[ConfigureXR] Android Manager 仍为 null");
                return;
            }

            // 关键修复（R179）：loader 必须落盘为资产才能被序列化引用——
            // 旧实现 CreateInstance 后直接入列表，SaveAssets 后引用退化为 {fileID: 0}
            mgr.loaders.RemoveAll(l => l == null);
            bool hasOpenXR = false;
            foreach (var l in mgr.loaders)
                if (l is OpenXRLoader) hasOpenXR = true;
            if (!hasOpenXR)
            {
                // 优先复用既有 loader 资产（Assets/XR/Loaders/OpenXRLoader.asset，Standalone 配置期已建）；
                // 不存在才落盘新资产——避免同一 loader 出现重复资产
                const string loaderPath = "Assets/XR/Loaders/OpenXRLoader.asset";
                var loader = AssetDatabase.LoadAssetAtPath<OpenXRLoader>(loaderPath);
                if (loader == null)
                {
                    loader = ScriptableObject.CreateInstance<OpenXRLoader>();
                    loader.name = "OpenXRLoader";
                    AssetDatabase.CreateAsset(loader, loaderPath);
                    Debug.Log("[ConfigureXR] OpenXRLoader asset created at " + loaderPath);
                }
                mgr.loaders.Add(loader);
                Debug.Log("[ConfigureXR] OpenXRLoader added to Android loaders");
            }
            android.InitManagerOnStart = true;
            EditorUtility.SetDirty(android);
            EditorUtility.SetDirty(perTarget);
            AssetDatabase.SaveAssets();
            Debug.Log($"[ConfigureXR] XR setup done: InitManagerOnStart=true, loaders={mgr.loaders.Count}");

            TryEnableRokidProfiles();
        }

        /// <summary>
        /// 确保每个构建场景的 Main Camera 上挂有 Rokid 的 <c>RKCameraRig</c>（R264 实测必需）。
        ///
        /// 为什么必需：<c>RKCameraRig.Start()</c> 负责四件事——
        ///   1) 给相机补 <c>RokidTrackedPoseDriver</c>（Unity TrackedPoseDriver 的子类），
        ///      没有它相机永远拿不到头部位姿；
        ///   2) <c>NativeAPI.SetTrackingType(...)</c> 通知原生侧跟踪模式；
        ///   3) <c>autoRecenterSpace=true</c> 时调 <c>NativeAPI.Recenter()</c> 建立跟踪原点；
        ///   4) 订阅 <c>SceneManager.sceneLoaded</c>，场景切换后重新居中。
        ///
        /// 关键事实：整个 SDK **没有任何地方会自动补这个组件**——唯一的
        /// <c>AddComponent&lt;RokidTrackedPoseDriver&gt;</c> 就在 RKCameraRig.Start() 自己里面，
        /// <c>UXRSDK.Load()</c>（RuntimeInitializeOnLoadMethod）也不碰相机。
        ///
        /// 缺失症状：应用能启动、画面能显示，但**转头完全没反应**——因为没有 pose driver
        /// 驱动相机，也没有 Recenter 建立原点。这类问题在编辑器里毫无迹象，极难自查。
        ///
        /// 默认值即正确，无需额外配置：headTrackingType=RotationAndPosition(6DoF)、
        /// updateType=UpdateAndBeforeRender（官方推荐的最低延迟值）、autoRecenterSpace=true。
        /// 幂等：已存在则只打日志、不改不动不保存。
        /// </summary>
        public static void EnsureCameraRig()
        {
            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            foreach (var path in scenes)
            {
                try { EnsureCameraRigFor(path); }
                catch (System.Exception ex)
                {
                    Debug.LogWarning($"[ConfigureXR] EnsureCameraRig 失败（{path}，不阻塞构建）: {ex.Message}");
                }
            }
        }

        static void EnsureCameraRigFor(string scenePath)
        {
            var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            // 优先 MainCamera 标签；退化到场景里第一个相机（GestureProbe 等诊断场景可能没打标签）
            var cam = Camera.main;
            if (cam == null)
            {
                var any = UnityEngine.Object.FindObjectOfType<Camera>();
                if (any != null)
                    Debug.Log($"[ConfigureXR] {scenePath} 无 MainCamera 标签，退化使用 {any.name}");
                cam = any;
            }
            if (cam == null)
            {
                Debug.LogWarning($"[ConfigureXR] {scenePath} 中找不到任何 Camera——跳过 RKCameraRig");
                return;
            }

            var existing = cam.GetComponent<Rokid.UXR.Module.RKCameraRig>();
            if (existing != null)
            {
                Debug.Log($"[ConfigureXR] {scenePath}: RKCameraRig 已存在于 {cam.name}（headTrackingType={existing.headTrackingType} updateType={existing.updateType} autoRecenterSpace={existing.autoRecenterSpace}）");
                return;
            }

            cam.gameObject.AddComponent<Rokid.UXR.Module.RKCameraRig>();
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log($"[ConfigureXR] {scenePath}: 已给 {cam.name} 添加 RKCameraRig 并保存场景（头动跟踪 + Recenter 原点）");
        }

        /// <summary>
        /// 尽力启用 Rokid 手势/手柄 OpenXR Interaction Profile。
        ///
        /// R259 实测关键点：OpenXR 的 "At least one interaction profile must be added"
        /// 校验规则读的是 <c>EditorUserBuildSettings.selectedBuildTargetGroup</c>
        /// （OpenXRProjectValidation.cs:90），而不是 BuildTargetGroup.Android。
        /// batchmode 无头环境下该值默认停在 Standalone，而 Standalone 设置里没有任何
        /// 启用的 interaction profile → 校验判 error 并抛 BuildFailedException 中断构建，
        /// 尽管 Android 设置里 Rokid 两个 profile 都已正确启用。
        /// 因此这里对 Android 与 Standalone 两组设置都启用，确保校验无论读到哪一组都能通过。
        /// 失败仅告警不阻塞（docs/09 有手动步骤兜底）。
        /// </summary>
        static void TryEnableRokidProfiles()
        {
            // Standalone 放在前面：它正是校验规则实际读取的那一组
            var groups = new[] { BuildTargetGroup.Standalone, BuildTargetGroup.Android };
            foreach (var group in groups)
            {
                try { TryEnableRokidProfilesFor(group); }
                catch (System.Exception ex)
                {
                    if (group == BuildTargetGroup.Android) throw;
                    Debug.LogWarning($"[ConfigureXR] Rokid Profile 自动启用失败（{group}，不阻塞构建，走 docs/09 手动步骤）: {ex.Message}");
                }
            }
        }

        static void TryEnableRokidProfilesFor(BuildTargetGroup group)
        {
            var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(group);
            if (settings == null)
            {
                if (group == BuildTargetGroup.Android)
                    throw new System.InvalidOperationException("Android OpenXR settings are missing");
                Debug.LogWarning($"[ConfigureXR] {group} OpenXRSettings 为 null——跳过该组的 Rokid Profile 启用");
                return;
            }

            // 关键（R183）：新建的组 features 数组为空，必须先刷新特性集，
            // 让 openxr 包把所有 [OpenXRFeatureAttribute] 特性（含 Rokid 两个）实例化为子资产
            UnityEditor.XR.OpenXR.Features.FeatureHelpers.RefreshFeatures(group);

            var features = settings.GetFeatures();
            int enabledCount = 0;
            foreach (var f in features)
            {
                if (f == null) continue;
                var tn = f.GetType().Name;
                if (tn == "RokidHandTrackingProfile" || tn == "RokidControllerProfile" ||
                    (group == BuildTargetGroup.Android && tn == "RokidFeature"))
                {
                    if (!f.enabled)
                    {
                        f.enabled = true;
                        Debug.Log($"[ConfigureXR] {group} 启用 {tn}");
                    }
                    enabledCount++;
                }
            }
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            Debug.Log($"[ConfigureXR] Rokid OpenXR profiles found={enabledCount} ({group})");
            if (group == BuildTargetGroup.Android && enabledCount != 3)
                throw new System.InvalidOperationException("Android requires Rokid support plus the hand and controller profiles");
            if (enabledCount == 0)
                Debug.LogWarning($"[ConfigureXR] 未在 {group} 设置中找到 Rokid Profile 实例——真机手势若无反应，请在编辑器 Project Settings > XR Plug-in Management > OpenXR > {group} 勾选 Rokid Hand Tracking Profile（见 docs/09）");
        }
    }
}
