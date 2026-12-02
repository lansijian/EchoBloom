using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    /// <summary>
    /// batchmode 一键打 Android APK（前置：Unity Hub 已安装 Android Build Support 模块）。
    /// 用法：Unity -batchmode -projectPath ... -executeMethod PinchDrop.EditorTools.BuildApk.Run -quit
    /// 结果写入 Builds/build_result.txt（OK &lt;size&gt;MB / FAIL &lt;msg&gt;）。
    /// </summary>
    public static class BuildApk
    {
        public static void Run()
        {
            var proj = Directory.GetParent(Application.dataPath).FullName;
            var candidatePath = System.Environment.GetEnvironmentVariable("ECHOBLOOM_CANDIDATE_APK");
            var outputPath = string.IsNullOrEmpty(candidatePath) ? Path.Combine(proj, "Builds", "PinchDropAR.apk") : candidatePath;
            var resultPath = string.IsNullOrEmpty(candidatePath) ? Path.Combine(proj, "Builds", "build_result.txt") : candidatePath + ".result.txt";
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath));
            File.WriteAllText(resultPath, "RUNNING");
            try
            {
                // 先确保 XR 配置就绪（OpenXRLoader + Android Rokid Profile 启用，幂等）——
                // m6_build 一键流程只调本方法，不能依赖此前是否跑过 BuildAll（R150）
                PinchDrop.EditorTools.ConfigureXR.Setup();

                // R264：确保 Main Camera 上挂有 Rokid RKCameraRig（头动跟踪 + Recenter 原点）。
                // 整个 SDK 不会自动补这个组件；缺它的症状是"能启动、能显示、但转头完全没反应"，
                // 编辑器里毫无迹象。幂等：已存在则只打日志。
                PinchDrop.EditorTools.ConfigureXR.EnsureCameraRig();

                // 外部工具链路径（SDK/NDK/JDK）。本机未装 Unity 的 SDK/NDK/OpenJDK 子组件，
                // 改用 D:\Android\Sdk 与自备 JDK11；反射设置，找不到只告警不阻塞（R258）
                PinchDrop.EditorTools.ConfigureAndroidTools.Setup();

                // 真机发布配置：IL2CPP + ARM64（XR2+ Gen1），显式设置避免模板缺省 Mono/ARMv7
                PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.IL2CPP);
                PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;

                // R262：默认方向必须横屏。原值为 Portrait(0)，aapt 会把
                // android.hardware.screen.portrait 声明成 uses-feature——AR 眼镜是横屏/立体显示，
                // 竖屏锁定会导致画面比例错乱、2D 悬浮窗形态异常。
                // 依据：Rokid UXR SDK 自身全程用 ScreenOrientation.LandscapeLeft
                // （TouchPadEventInput.cs 显式调 SetUnityScreenOrientation(ScreenOrientation.LandscapeLeft)）。
                if (PlayerSettings.defaultInterfaceOrientation != UIOrientation.LandscapeLeft)
                {
                    Debug.Log($"[BuildApk] defaultInterfaceOrientation {PlayerSettings.defaultInterfaceOrientation} -> LandscapeLeft（Rokid AR Studio 横屏）");
                    PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
                }

                Debug.Log($"[BuildApk] backend={PlayerSettings.GetScriptingBackend(BuildTargetGroup.Android)} arch={PlayerSettings.Android.targetArchitectures}");

                // R263：显式固定托管代码剥离级别为 Minimal。
                // 背景：ProjectSettings 里 managedStrippingLevel 为空，吃的是 Unity 隐式默认
                // （实测 2022.3 的 IL2CPP 默认就是 Minimal），会随版本/构建设置漂移。
                // IL2CPP 下托管剥离是"编辑器一切正常、真机 TypeLoadException 直接崩"的经典来源，
                // 而 Rokid UXR / UGS 都是第三方 DLL 且**没有任何 [Preserve]/link.xml 防护**
                // （包内仅 Newtonsoft.Json 自带 link.xml）。
                // 注意 Unity 2022.3 的枚举顺序是 Disabled / Minimal / Low / Medium / High——
                // Minimal 才是最保守的非零级别，不是 Low（曾误改为 Low，已纠正）。
                // Minimal 只剥离可证明不可达的代码；实测 Minimal->Low 仅省 2.6 MB
                // （APK 92.82->90.22 MB，libil2cpp.so 45.19 MB），不值得为此多担风险。
                var stripBefore = PlayerSettings.GetManagedStrippingLevel(BuildTargetGroup.Android);
                PlayerSettings.SetManagedStrippingLevel(BuildTargetGroup.Android, ManagedStrippingLevel.Minimal);
                // R272：关闭 Optimized Frame Pacing —— Rokid 官方环境检查器的硬要求。
                //
                // 依据：com.rokid.openxr@3.0.3/Editor/UXREnvFix.cs 里注册了
                //   new CheckOptimizedFramePacing(MessageType.Warning)
                // 其 IsValid() 就是 PlayerSettings.Android.optimizedFramePacing == false，
                // 不满足时弹窗提示 The optimizedFramePacing need to unselect。
                //
                // 为什么必须关：该选项让 Unity 按"平均帧间隔"动态调节 vsync 来平滑掉帧，
                // 但 XR 的合成器（ATW/PTW 重投影）要求应用**每帧严格按时序**提交纹理；
                // 一旦 Unity 自己改动刷新节奏，合成器就无法正确预测姿态 →
                // 画面抖动/拖影，甚至触发掉帧惩罚。YodaOS-Master 自带 ATW/PTW 低延迟管线，
                // 更应把节奏交给系统，应用侧保持朴素逐帧提交。
                //
                // 注意 Unity Android 默认值是 true，而 ProjectSettings.asset 里
                // 不会序列化与默认相同的值 → 文件里搜不到这个键不代表它是 false。
                // 必须在出包时显式设置（此行即为保证）。
                if (PlayerSettings.Android.optimizedFramePacing)
                {
                    PlayerSettings.Android.optimizedFramePacing = false;
                    Debug.Log("[BuildApk] optimizedFramePacing true -> false（XR 合成器要求逐帧严格时序，Rokid 环境检查器硬要求）");
                }
                else
                {
                    Debug.Log("[BuildApk] optimizedFramePacing already false");
                }

                Debug.Log($"[BuildApk] managedStrippingLevel {stripBefore} -> {PlayerSettings.GetManagedStrippingLevel(BuildTargetGroup.Android)} (stripEngineCode={PlayerSettings.stripEngineCode})");

                // R266：确保 Android 组定义了 USE_ROKID_OPENXR（极关键，缺它整个 Rokid 原生层不可达）。
                //
                // 根因：com.rokid.openxr 的 DefineMacroOnImport（[InitializeOnLoad]）只把这个宏加到
                // **包首次导入时 EditorUserBuildSettings.selectedBuildTargetGroup 那一组**，加完就退订。
                // 本项目导入时选中的是 Standalone，于是宏只落在 Standalone 上；之后每次切到 Android 都不会补。
                // 实测证据：Library/Bee/artifacts 下有两套 rsp——USE_ROKID_OPENXR=False（player/Android）
                // 与 =True（editor/Standalone）。
                //
                // 缺它的后果（宏控制的全是关键路径）：
                //  · ApiConstants.ROKID_UXR_PLUGIN 从 "rokid_openxr_api" 变成 "GfxPluginRokidXRLoader"，
                //    而这个常量被 **119 个 [DllImport]** 使用（Device/Camera/IMU/SlamAndRender/
                //    Gesture/ImageTracking/PlaneTracking）→ 全部 DllNotFoundException；
                //  · UXRSDK.InitSetting() 写 rokid.sdk.version="rokidXR" 而非 "openXR"，
                //    原生侧会按错误的模式工作；
                //  · MouseEventInput 的非 OpenXR 分支被编入、ThreeDofEventInput 的 OpenXR 分支被编掉。
                //
                // 本工程用的是 OpenXR 加载器 + Rokid OpenXR Interaction Profile，所以 Android 必须有这个宏。
                string DefineSymbol = "USE_ROKID_OPENXR";
                var androidDefines = PlayerSettings.GetScriptingDefineSymbolsForGroup(BuildTargetGroup.Android);
                if (androidDefines == null || !androidDefines.Contains(DefineSymbol))
                {
                    var merged = string.IsNullOrEmpty(androidDefines) ? DefineSymbol : androidDefines + ";" + DefineSymbol;
                    PlayerSettings.SetScriptingDefineSymbolsForGroup(BuildTargetGroup.Android, merged);
                    Debug.Log($"[BuildApk] scriptingDefineSymbols(Android) added {DefineSymbol}: '{androidDefines}' -> '{merged}'");
                }
                else
                {
                    Debug.Log($"[BuildApk] scriptingDefineSymbols(Android) already has {DefineSymbol}");
                }
                // Standalone 组保留原样（编辑器试玩走 Standalone），仅记录以便核对
                Debug.Log($"[BuildApk] scriptingDefineSymbols(Standalone)='{PlayerSettings.GetScriptingDefineSymbolsForGroup(BuildTargetGroup.Standalone)}'");
                var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
                Debug.Log($"[BuildApk] scenes: {string.Join(", ", scenes)}");

                // OpenXR + OpenGLES 要求 Linear 色彩空间（R259 实测：
                // OpenXRProjectValidation.cs:48 "Gamma Color Space is not supported when using OpenGLES." error=true）。
                // 注意 Unity 枚举 ColorSpace.Gamma=0 / Linear=1，本项目原为 Gamma(0)。
                if (PlayerSettings.colorSpace != ColorSpace.Linear)
                {
                    PlayerSettings.colorSpace = ColorSpace.Linear;
                    Debug.Log($"[BuildApk] colorSpace {PlayerSettings.colorSpace} -> Linear（OpenXR+OpenGLES 校验要求）");
                }

                EnsureOpenXRValidationReadsAndroid();
                EnsureStereoMultiPass();
                // 诊断：OpenXR 校验规则读 selectedBuildTargetGroup（见 ConfigureXR 注释，R259）
                Debug.Log($"[BuildApk] activeBuildTarget={EditorUserBuildSettings.activeBuildTarget} selectedBuildTargetGroup={EditorUserBuildSettings.selectedBuildTargetGroup}");
                Debug.Log($"[BuildApk] Android autoGraphics={PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.Android)} " +
                          $"configuredGraphics={string.Join(",", PlayerSettings.GetGraphicsAPIs(BuildTarget.Android))}");
                var report = BuildPipeline.BuildPlayer(
                    scenes,
                    outputPath,
                    BuildTarget.Android,
                    BuildOptions.None);
                if (report.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded)
                {
                    var mb = report.summary.totalSize / (1024 * 1024);
                    Debug.Log($"[BuildApk] OK {mb}MB, warnings={report.summary.totalWarnings}, errors={report.summary.totalErrors}");
                    File.WriteAllText(resultPath, $"OK {mb}MB");
                }
                else
                {
                    Debug.LogError($"[BuildApk] {report.summary.result}: {report.summary.totalErrors} errors");
                    File.WriteAllText(resultPath, $"FAIL {report.summary.result} errors={report.summary.totalErrors}");
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogException(ex);
                File.WriteAllText(resultPath, $"FAIL {ex.Message}");
            }
        }

        /// <summary>
        /// OpenXR 项目校验的 "At least one interaction profile must be added" 规则
        /// （OpenXRProjectValidation.cs:90）读的是 EditorUserBuildSettings.selectedBuildTargetGroup，
        /// 而不是本次构建的 BuildTargetGroup.Android。batchmode 无 GUI 环境下该值默认停在
        /// Standalone，而 Rokid 的 interaction profile 只注册在 Android 组里
        /// （R259 实测：Standalone 组 14 个 interaction 特性全部 disabled，Android 组 2 个 Rokid enabled）
        /// → 校验判 error 并抛 BuildFailedException 中断构建。
        ///
        /// 因此出包前显式把选中构建目标切到 Android；切不动时退而在 Standalone 组启用一个
        /// 内置 interaction profile 兜底（不影响 Android 产物）。
        /// </summary>
        static void EnsureOpenXRValidationReadsAndroid()
        {
            var before = EditorUserBuildSettings.selectedBuildTargetGroup;
            if (before == BuildTargetGroup.Android)
            {
                Debug.Log("[BuildApk] selectedBuildTargetGroup 已是 Android");
                return;
            }

            bool switched = false;
            try
            {
                var prop = typeof(EditorUserBuildSettings).GetProperty(
                    "selectedBuildTargetGroup", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                if (prop != null && prop.CanWrite)
                {
                    prop.SetValue(null, BuildTargetGroup.Android, null);
                    switched = EditorUserBuildSettings.selectedBuildTargetGroup == BuildTargetGroup.Android;
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[BuildApk] 设置 selectedBuildTargetGroup 失败: {ex.Message}");
            }

            if (!switched)
            {
                try
                {
                    var mi = typeof(EditorUserBuildSettings).GetMethod(
                        "SwitchActiveBuildTarget",
                        new[] { typeof(BuildTargetGroup), typeof(BuildTarget) });
                    if (mi != null)
                    {
                        mi.Invoke(null, new object[] { BuildTargetGroup.Android, BuildTarget.Android });
                        switched = EditorUserBuildSettings.selectedBuildTargetGroup == BuildTargetGroup.Android;
                    }
                }
                catch (System.Exception ex)
                {
                    Debug.LogWarning($"[BuildApk] SwitchActiveBuildTarget 失败: {ex.InnerException?.Message ?? ex.Message}");
                }
            }

            Debug.Log($"[BuildApk] selectedBuildTargetGroup: {before} -> {EditorUserBuildSettings.selectedBuildTargetGroup} (switched={switched})");

            if (!switched) EnableAnyStandaloneInteractionProfile();
        }

        /// <summary>兜底：在 Standalone 组启用一个内置 interaction profile，让校验规则通过。</summary>
        static void EnableAnyStandaloneInteractionProfile()
        {
            try
            {
                var settings = UnityEngine.XR.OpenXR.OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Standalone);
                if (settings == null) { Debug.LogWarning("[BuildApk] Standalone OpenXRSettings 为 null，无法兜底"); return; }

                foreach (var f in settings.GetFeatures<UnityEngine.XR.OpenXR.Features.OpenXRInteractionFeature>())
                {
                    if (f == null || f.enabled) continue;
                    f.enabled = true;
                    EditorUtility.SetDirty(settings);
                    AssetDatabase.SaveAssets();
                    Debug.Log($"[BuildApk] 兜底：Standalone 组启用 {f.GetType().Name}");
                    return;
                }
                Debug.LogWarning("[BuildApk] 兜底失败：Standalone 组没有可启用的 interaction profile");
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[BuildApk] 兜底启用 Standalone interaction profile 失败: {ex.Message}");
            }
        }

        /// <summary>
        /// R274：把 OpenXR 立体渲染模式设为 MultiPass。
        ///
        /// 为什么必须（R273 已实证）：UGS 1.1.2 的 shader 完全没有立体支持——
        /// 顶点阶段直接 o.vertex = centerClipPos，而 centerClipPos 来自 C# 用单目
        /// cam.worldToCameraMatrix 算出的数据；全包没有 UNITY_VERTEX_OUTPUT_STEREO、
        /// 没有 unity_StereoEyeIndex。在 SinglePassInstanced 下（一次 draw call 服务双眼），
        /// 两只眼因此拿到逐字节相同的几何 → 零视差 → 戴上眼镜看是一张贴在镜片上的平面图。
        /// 它不报错、不崩溃、帧率还更高，Windows 单屏永远测不出来。
        ///
        /// 为什么 MultiPass 就能救（关键取证）：
        /// UGS 的渲染路径全部使用回调传入的 Camera 参数——
        ///   GaussianSplatRenderSystem.OnPreCullCamera(cam)   // Camera.onPreCull
        ///     -> SortAndRenderSplats(cam, m_CommandBuffer)    L108
        ///         -> gs.SortPoints(cmb, cam, matrix)          L121
        ///         -> gs.CalcViewData(cmb, cam)                L152
        /// 这两个方法内部取的都是 cam.worldToCameraMatrix（L586 / L617），
        /// 而 Camera.main 只出现在 ActivateCamera() 这个编辑器辅助工具里（L662），
        /// 不在渲染路径上。
        /// 所以 MultiPass 每眼各触发一次 onPreCull、各传一次该眼的 Camera 时，
        /// UGS 无需任何代码修改就能得到逐眼正确的视图矩阵 -> 立体成立。
        ///
        /// 代价与取舍：MultiPass 会让 draw call 翻倍。Station Pro 是 XR2+ Gen1，
        /// 本工程 splat 数已按移动端预算控制（mobile 变体 + 隔帧排序），
        /// 所以优先保证"有立体"；若真机掉帧再回头降载（降点/分层），
        /// 而不是忍受一张平面贴图。
        ///
        /// 实现说明：OpenXR 的 m_renderMode 是 OpenXRSettings 上的私有序列化字段。
        /// 编辑期直接改字段并 SetDirty，与 OpenXR Package Settings.asset 同源；
        /// 不改运行时属性 setter（它在 Loader 存在时会走 Internal_SetRenderMode）。
        /// 全程反射 + try/catch：失败只告警，绝不断构建。
        /// </summary>
        static void EnsureStereoMultiPass()
        {
            try
            {
                var oxType = System.AppDomain.CurrentDomain.GetAssemblies()
                    .SelectMany(a => { try { return a.GetTypes(); } catch { return System.Type.EmptyTypes; } })
                    .FirstOrDefault(t => t.FullName == "UnityEngine.XR.OpenXR.OpenXRSettings");

                if (oxType == null)
                {
                    Debug.LogWarning("[BuildApk] 未找到 OpenXRSettings 类型（OpenXR 包未安装？），跳过 MultiPass 设置");
                    return;
                }

                var activeProp = oxType.GetProperty("ActiveBuildTargetInstance",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                var settings = activeProp != null ? activeProp.GetValue(null) : null;
                if (settings == null)
                {
                    Debug.LogWarning("[BuildApk] OpenXRSettings.ActiveBuildTargetInstance 为 null，跳过 MultiPass 设置");
                    return;
                }

                // 关键：ActiveBuildTargetInstance 按 EditorUserBuildSettings.activeBuildTarget 解析，
                // 而 batchmode 出包时它是 StandaloneWindows64，所以拿到的是 **Standalone 组**的设置。
                // 直接改它会得到 "Standalone 已改、Android 没动" 的假修复——
                // 真机跑的是 Android 组，等于白改。必须按构建目标组精确取 Android 的那份。
                var getForGroup = oxType.GetMethod("GetSettingsForBuildTargetGroup",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                    null, new[] { typeof(BuildTargetGroup) }, null);
                if (getForGroup != null)
                {
                    var androidSettings = getForGroup.Invoke(null, new object[] { BuildTargetGroup.Android });
                    if (androidSettings != null) settings = androidSettings;
                    else Debug.LogWarning("[BuildApk] GetSettingsForBuildTargetGroup(Android) 返回 null，退回 ActiveBuildTargetInstance");
                }
                else
                {
                    Debug.LogWarning("[BuildApk] 没找到 GetSettingsForBuildTargetGroup(BuildTargetGroup)（签名变了？），" +
                                     "将修改 ActiveBuildTargetInstance——batchmode 下那可能是 Standalone 而非 Android，需人工核对");
                }

                var fMode = oxType.GetField("m_renderMode",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (fMode == null)
                {
                    Debug.LogWarning("[BuildApk] OpenXRSettings 上没有 m_renderMode 字段（版本变化？），跳过");
                    return;
                }

                object before = fMode.GetValue(settings);
                if (before != null && before.ToString() == "MultiPass")
                {
                    Debug.Log("[BuildApk] OpenXR renderMode 已是 MultiPass（UGS 立体渲染可用）");
                    return;
                }

                object multiPass = System.Enum.Parse(fMode.FieldType, "MultiPass");
                fMode.SetValue(settings, multiPass);
                EditorUtility.SetDirty(settings as UnityEngine.Object);

                Debug.Log($"[BuildApk] OpenXR renderMode {before} -> MultiPass（UGS 1.1.2 无立体支持，SinglePassInstanced 下双眼零视差；R273/R274）");
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[BuildApk] 设置 MultiPass 失败（立体可能仍不可用）: {ex.GetType().Name} {ex.Message}");
            }
        }
    }
}
