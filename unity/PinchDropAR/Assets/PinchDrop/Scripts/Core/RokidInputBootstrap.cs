using System;
using System.IO;
using System.Reflection;
using Rokid.UXR.Interaction;
using UnityEngine;

namespace PinchDrop
{
    /// <summary>
    /// 引导并配置 Rokid UXR 输入模块（R265 实测必需；R267 补上"配置"这半边，否则等于没修）。
    ///
    /// 为什么需要显式引导：
    ///   <c>GesEventInput</c>（手势事件的派发者）是 <c>MonoSingleton</c>——
    ///   只有第一次被访问 <c>.Instance</c> 时才会出生，其 <c>Update()</c> 才可能派发
    ///   <c>OnHandPress</c>/<c>OnHandRelease</c>。而真正负责创建并激活它的是
    ///   <c>InputModuleManager.Start()</c> → <c>Initialize()</c>，
    ///   可 <c>InputModuleManager</c> 自己也是 MonoSingleton，同样只在被访问时才出生。
    ///   整个 SDK 没有任何自动引导（R265 已穷尽验证：唯一的
    ///   <c>[RuntimeInitializeOnLoadMethod]</c> 是 UXRSDK.Load，它不碰 InputModuleManager）。
    ///
    /// R267 关键修正——"把单例创建出来"远远不够，还必须配置它：
    ///   <c>InputModuleManager</c> 的两个 <c>[SerializeField]</c> 决定一切，
    ///   而自动创建（new GameObject + AddComponent）会让它们都取代码默认值 0：
    ///   · <c>defaultInitModule</c>（ActiveModuleType，[Flags]）默认 0 →
    ///     <c>HasInputModuleType(0, Gesture)</c> 即 <c>(0 &amp; 2) == 2</c> 为 false →
    ///     <c>Initialize()</c> 里四个模块一个都不会被初始化，
    ///     <c>GesEventInput.Initialize()</c> 不会被调用（它负责实例化 RKHand 交互器预制体、
    ///     调 <c>GesInput.Initialize()</c> 启动 GesImplementation、置 initialize=true）；
    ///   · <c>defaultActiveModule</c>（InputModuleType）默认 0 = <c>None</c> →
    ///     <c>Initialize()</c> 末尾的 switch 没有 None 分支 → 没有任何模块被激活，
    ///     于是 <c>GesEventInput.Update()</c> 里 <c>GetGesActive()</c> 恒 false、直接 return。
    ///
    ///   官方样例场景里并没有放置配置好的 InputModuleManager（已按 GUID 逐一核对，0 个场景），
    ///   所以无论它们靠什么方式工作，我们都必须显式配置。
    ///
    /// 配置方式：
    ///   · <c>defaultActiveModule</c>：公开 API <c>SetDefaultActiveModule(InputModuleType.Gesture)</c>，
    ///     **必须在 Start() 之前调用**（否则打 error "InputModuleManager is initialize can not to set"）。
    ///     本方法由 <c>[RuntimeInitializeOnLoadMethod]</c> 驱动，此时 Start() 尚未执行，时机正确。
    ///   · <c>defaultInitModule</c>：没有公开 setter，用反射设置私有字段；
    ///     **仅在当前值为 0（未配置）时才设置**，避免覆盖使用者在场景里的显式配置。
    ///
    /// 为什么只配 Gesture、不额外加 ThreeDof：本工程的捏合手势走 GesEventInput。
    /// <c>autoFallbackInput</c> 默认为 true，设备不支持手势时会自动回退 3DOF 射线，
    /// 且回退路径直接调 <c>ThreeDofEventInput.Instance.Initialize()</c>，不受 defaultInitModule 门禁，
    /// 所以只配 Gesture 是安全的。
    ///
    /// 注意：<c>RuntimeInitializeOnLoadMethod</c> 在播放模式与 Player 里运行，
    /// **不在 edit mode 运行**，因此不影响 SandboxPlayTest（后者靠反射手动驱动 Update）。
    /// 全程 try/catch：引导失败只告警，绝不让它把应用带崩。
    /// </summary>
    static class RokidInputBootstrap
    {
        /// <summary>
        /// R271：Android 上尽早申请相机权限。
        ///
        /// 背景：手势/SLAM 都要摄像头，而 Rokid 自己的申请点在
        /// <c>GesImplementation.InitGesture()</c>（GesImplementation.cs L279-282）：
        /// <code>
        /// if (!Permission.HasUserAuthorizedPermission(Permission.Camera))
        ///     Permission.RequestUserPermission(Permission.Camera);   // 异步弹窗，立即返回
        /// NativeInterface.NativeAPI.InitGesture();                    // 不等用户点"允许"
        /// </code>
        /// 也就是说 Rokid 请求后**立刻**调 InitGesture，不等用户响应。
        /// 首次安装时权限必然未授予 → 手势初始化跑在未授权状态下的风险。
        ///
        /// 这里把申请时机尽量提前：本方法由 <c>[RuntimeInitializeOnLoadMethod](AfterSceneLoad)</c>
        /// 驱动，早于任何 <c>Start()</c>（包括触发 InitGesture 的 InputModuleManager.Start()），
        /// 让系统弹窗尽早出现，缩短"未授权窗口"。
        ///
        /// 注意这只是缓解而非根治——<c>RequestUserPermission</c> 本质异步，
        /// 用户点"允许"要几秒，期间 InitGesture 仍会被调用。
        /// Rokid 官方样例并没有放 <c>RequestPermission</c> 组件（0/21 个场景），
        /// 说明他们依赖系统侧预授权或首次弹窗后的重启；真机首次启动需重点验证手势是否立即可用。
        /// </summary>
        static void RequestCameraPermissionEarly()
        {
            try
            {
                if (Application.platform != RuntimePlatform.Android) return;
                bool granted;
                try { granted = UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Camera); }
                catch (System.Exception ex) { Debug.LogWarning($"[PinchFSM] 查询相机权限失败: {ex.GetType().Name}"); return; }

                if (granted)
                {
                    Debug.Log("[PinchFSM] 相机权限已授予（手势/SLAM 可用）");
                }
                else
                {
                    UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Camera);
                    Debug.LogWarning("[PinchFSM] 相机权限未授予，已发起申请。注意 RequestUserPermission 是异步的，" +
                                     "Rokid 的 InitGesture() 会不等用户响应就执行——若首次启动手势无响应，请重启应用再试。");
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[PinchFSM] 提前申请相机权限失败（不影响继续引导）: {ex.GetType().Name}");
            }
        }

        [RuntimeInitializeOnLoadMethod]
        static void Bootstrap()
        {
            try
            {
                RequestCameraPermissionEarly();

                var imm = InputModuleManager.Instance;

                // 1) defaultInitModule：私有字段、无公开 setter，用反射设成 Gesture（仅当未配置时）
                var fInit = typeof(InputModuleManager).GetField("defaultInitModule",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (fInit != null)
                {
                    var before = fInit.GetValue(imm);
                    if (System.Convert.ToInt32(before) == 0)
                    {
                        fInit.SetValue(imm, ActiveModuleType.Gesture);
                        Debug.Log($"[PinchFSM] InputModuleManager.defaultInitModule {before} -> {fInit.GetValue(imm)}（反射设置：该字段无公开 setter）");
                    }
                    else
                    {
                        Debug.Log($"[PinchFSM] InputModuleManager.defaultInitModule 已配置为 {before}，不覆盖");
                    }
                }
                else
                {
                    Debug.LogWarning("[PinchFSM] 找不到 InputModuleManager.defaultInitModule 字段（Rokid SDK 变了？手势模块可能不被初始化）");
                }

                // 2) defaultActiveModule：公开 API，必须在 Start() 前调用
                imm.SetDefaultActiveModule(InputModuleType.Gesture);

                // 3) R268：补齐 activeModuleStatus.leftHandStatus / rightHandStatus。
                //
                //    Rokid SDK 3.0.3 的缺陷（与我们的配置无关，但会被 R267 的修复激活出来）：
                //      public class ActiveModuleStatus {
                //          public ActiveHandStatus leftHandStatus;    // 无初始化器，源码里从未被赋值
                //          public ActiveHandStatus rightHandStatus;   // 同上
                //      }
                //    全包 grep "leftHandStatus =" / "new ActiveHandStatus" 均无结果 → 这两个字段恒为 null。
                //    而 GetWatchModuleActive()（InputModuleManager L213/L217）和 OnTrackedSuccess()（L812/L820）
                //    都会直接解引用它们。
                //    关键：GetWatchModuleActive 的判空是 "if (moduleType == Gesture)" ——
                //    R267 之前 moduleType != Gesture，提前 return false，反而躲过 NRE；
                //    R267 把手势模块激活后，moduleType == Gesture，于是每个手势帧都 NRE。
                //    而 NRE 抛在 GesImplementation.ProcessGesData 的 L558（手表模式过滤），
                //    位于 OnHandPress(L674) / OnHandRelease(L686) **之前** → 异常一跳，
                //    捏合事件永远不派发 → 手势看起来"没反应"而且日志刷屏。
                //    实测证据：编辑器播放模式下 GestureMockInEditor.LateUpdate 每帧抛
                //    NullReferenceException at InputModuleManager.GetWatchModuleActive，20 秒刷出 3.7 GB 日志。
                //
                //    补 new ActiveHandStatus() 后：activeWatchType 默认 0（既非 DisableWatch=1 也非 EnableWatch=2），
                //    GetWatchModuleActive 返回 false = "手表模式关闭"，正是我们要的语义，NRE 消失。
                var fStatus = typeof(InputModuleManager).GetField("activeModuleStatus",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                var status = fStatus?.GetValue(imm);
                if (status == null)
                {
                    Debug.LogWarning("[PinchFSM] 取不到 InputModuleManager.activeModuleStatus（SDK 变了？）");
                }
                else
                {
                    var tStatus = status.GetType();
                    foreach (var fn in new[] { "leftHandStatus", "rightHandStatus" })
                    {
                        var f = tStatus.GetField(fn);
                        if (f == null) { Debug.LogWarning($"[PinchFSM] activeModuleStatus 上没有 {fn} 字段"); continue; }
                        if (f.GetValue(status) == null)
                        {
                            f.SetValue(status, Activator.CreateInstance(f.FieldType));
                            Debug.Log($"[PinchFSM] activeModuleStatus.{fn} 为 null，已补 {f.FieldType.Name} 实例（缺它则每个手势帧 NRE，捏合事件永不派发）");
                        }
                    }
                }

                Debug.Log($"[PinchFSM] Rokid input module configured: " +
                          $"defaultInitModule={imm.GetDefaultInitModule()} " +
                          $"defaultActiveModule=Gesture autoFallbackInput=true " +
                          $"initialize={imm.GetInitialize()}（Start() 尚未跑，故为 False 属正常）");

                // 4) R269：提前造好 EventSystem，否则 GesEventInput.ActiveModule() 必然 NRE。
                //
                //    Rokid SDK 3.0.3 的顺序 bug（鸡生蛋）：
                //      InputModuleManager.Initialize()  L301-338
                //        switch (defaultActiveModule) {
                //            case Gesture: GesEventInput.Instance.ActiveModule(); break;   // ← L322 先调用
                //        }
                //        if (EventSystem.current == null) {                                  // ← L333 才创建
                //            Instantiate(Resources.Load<GameObject>("Prefabs/Events/RKEventSystem"));
                //        }
                //      GesEventInput.ActiveModule()  L508-514
                //        EventSystem.current.pixelDragThreshold = PixelDragThreshold;        // ← L513 current 为 null → NRE
                //
                //    即：激活手势模块需要 EventSystem.current，而创建 EventSystem 的代码排在激活之后。
                //    我们的场景里没有 EventSystem，所以一旦 R267 把 defaultActiveModule 设成 Gesture，
                //    Start()->Initialize() 就在 L322 抛 NRE。实测栈：
                //      NullReferenceException at GesEventInput.ActiveModule() (GesEventInput.cs:513)
                //      at InputModuleManager.Initialize() (InputModuleManager.cs:322)
                //      at InputModuleManager.Start() (InputModuleManager.cs:445)
                //
                //    连带后果（异常一跳，后面全不执行）：
                //      · L446 initialize = true 不执行 → InputModuleManager.initialize 恒为 False；
                //      · L333-338 RKEventSystem 不被创建；
                //      · L340-341 InitModuleChangeAudio()/InitGlobalLog() 被跳过。
                //    （手势事件本身仍能派发——GesEventInput.Initialize() 在 L277 已先跑完，
                //      实测 OnHandRelease 打到 PinchSceneController 1200 万次；但每次启动都白抛一个异常，
                //      且 initialize=False 会让后续 SetDefaultActiveModule 被拒。）
                //
                //    修法：在 Start() 之前先把 Rokid 自己的 RKEventSystem 预制体实例化出来。
                //    这样 L333 的 if (EventSystem.current == null) 自然为假，不会重复创建。
                //
                //    实现说明：这里**不引用 UnityEngine.EventSystem**（它在 com.unity.ugui 里，
                //    而 ugui 只是本工程的间接依赖；给 PinchDrop.Runtime.asmdef 加引用实测不生效），
                //    改用 Rokid 自己创建时用的对象名 "RKEventSystem" 作为去重依据——
                // 只用 UnityEngine 核心 API， editor / IL2CPP player 都能编译。
                if (GameObject.Find("RKEventSystem") == null)
                {
                    var evPrefab = Resources.Load<GameObject>("Prefabs/Events/RKEventSystem");
                    if (evPrefab != null)
                    {
                        var ev = UnityEngine.Object.Instantiate(evPrefab);
                        ev.name = "RKEventSystem";
                        Debug.Log("[PinchFSM] 预创建 RKEventSystem（场景里原本没有，否则 ActiveModule() 必抛 NRE）");
                    }
                    else
                    {
                        Debug.LogWarning("[PinchFSM] Resources 里找不到 Prefabs/Events/RKEventSystem，ActiveModule() 将抛 NRE");
                    }
                }
                else
                {
                    Debug.Log("[PinchFSM] 场景里已有 RKEventSystem，无需预创建");
                }

                // 3) 首帧之后再探一次真实状态：那时 Start() 才跑完 Initialize()，
                //    这才是"手势到底有没有被激活"的答案（真机排错就看这行）。
                imm.gameObject.AddComponent<RokidInputProbe>();
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[PinchFSM] Rokid input module bootstrap failed (gesture input will NOT work): {ex}");
            }
        }
    }

    /// <summary>
    /// 输入模块状态探针（R267/R269）：等 Start() 跑完 Initialize() 之后，打印手势模块的真实激活状态。
    /// 真机首启看到 <c>gesActive=True initialize=True</c> 才代表输入链真的通了；
    /// 若 gesActive=False，说明激活没成功（查 defaultActiveModule / 设备是否支持手势）。
    ///
    /// 另外承担"播放模式冒烟测试"的判定（R269）：当环境变量 PINCH_SMOKE=1 时，
    /// 除打印外还把 PASS/FAIL 写到 PINCH_SMOKE_RESULT 指定的文件。
    /// 之所以让运行时组件而不是 Editor 脚本来判定：batchmode 下
    /// <c>EditorApplication.playModeStateChanged</c> 的 EnteredPlayMode 实测不触发、
    /// <c>EditorApplication.update</c> 在播放期间也不派发，Editor 侧根本没法驱动帧计数；
    /// 而 [RuntimeInitializeOnLoadMethod] 与 MonoBehaviour.Update 是确定会跑的。
    /// </summary>
    class RokidInputProbe : MonoBehaviour
    {
        private int _frames;
        private bool _done;

        void Update()
        {
            if (_done) return;
            if (++_frames < 3) return;   // 给 Start()/Initialize() 留几帧
            _done = true;
            try { Probe(); }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[PinchFSM] Rokid input probe failed: {ex}");
            }
            Destroy(this);
        }

        void Probe()
        {
            var imm = InputModuleManager.Instance;
            var ges = GesEventInput.Instance;
            var gesInit = false;
            var fGesInit = typeof(GesEventInput).GetField("initialize", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (ges != null && fGesInit != null) gesInit = (bool)fGesInit.GetValue(ges);

            Debug.Log($"[PinchFSM] Rokid input module ACTUAL state (frame {_frames}): " +
                      $"gesActive={(imm != null ? imm.GetGesActive().ToString() : "no-imm")} " +
                      $"initialize={(imm != null ? imm.GetInitialize().ToString() : "no-imm")} " +
                      $"defaultInitModule={(imm != null ? imm.GetDefaultInitModule().ToString() : "no-imm")} " +
                      $"gesInstance={(ges != null ? "alive" : "null")} gesInitialize={gesInit} " +
                      $"rkEventSystem={(GameObject.Find("RKEventSystem") != null ? "ok" : "null")}");

            if (Environment.GetEnvironmentVariable("PINCH_SMOKE") != "1") return;

            var problems = new System.Collections.Generic.List<string>();
            if (imm == null) problems.Add("InputModuleManager.Instance 为 null");
            else
            {
                if (!imm.GetGesActive()) problems.Add("gesActive=False（手势模块未被激活）");
                if (!imm.GetInitialize()) problems.Add("InputModuleManager.initialize=False（Start()->Initialize() 中途抛异常，见日志 NRE）");
            }
            if (ges == null) problems.Add("GesEventInput.Instance 为 null");
            else if (!gesInit) problems.Add("GesEventInput.initialize=False（RKHand 交互器/GesImplementation 未就绪）");
            if (GameObject.Find("RKEventSystem") == null) problems.Add("场景里没有 RKEventSystem（ActiveModule() 会抛 NRE）");

            var cam = Camera.main;
            var rig = cam != null ? cam.GetComponent<Rokid.UXR.Module.RKCameraRig>() : null;
            if (cam == null) problems.Add("Camera.main 为 null");
            else if (rig == null) problems.Add($"Main Camera({cam.name}) 上没有 RKCameraRig");
            else Debug.Log($"[PlayModeSmoke] RKCameraRig: headTrackingType={rig.headTrackingType} updateType={rig.updateType} autoRecenterSpace={rig.autoRecenterSpace}");

            // R270：设备能力门禁诊断——真机首启最关键的一行。
            //
            // Rokid 用一张 JSON 白名单决定设备支持哪些功能：
            //   Packages/com.rokid.xr.unity/Runtime/Resources/Configs/DeviceFuncMatchInfo.json
            //     { "FuncName": "HandTracking", "GlassDeviceModels": "Rokid Max Pro", "UseCamera": 1 }
            // 只有这一个型号开了手势追踪！FuncDeviceCheck.CheckHandTrackingFunc() 拿
            // NativeAPI.GetGlassName() 的返回值去匹配这个表，不匹配就返回 false。
            //
            // 而 InputModuleManager.Initialize() 在 Android 上：
            //   if (autoFallbackInput && FuncDeviceCheck.CheckHandTrackingFunc())
            //       GesEventInput.Instance.Initialize(transform);        // 手势
            //   else
            //       ThreeDofEventInput.Instance.Initialize(transform);   // 静默回退 3DOF 射线
            // 并且 GesEventInput.Initialize() 自己也有同一道门（Android 且不支持就直接 return）。
            // → 眼镜型号不在白名单里时，**手势被静默换成 3DOF 射线，没有任何报错**，
            //   而本工程的捏合交互走 GesEventInput.OnHandPress/OnHandRelease，会整体失效。
            //
            // 注意编辑器里 GetGlassName() 返回 "PC"、且 Initialize() 走非 Android 分支（无门禁），
            // 所以编辑器播放永远正常——这正是"编辑器跑通、真机未必"的典型陷阱。
            //
            // 另外：ThreeDofEventInput 只暴露射线旋转/模块生命周期事件，没有 click/confirm 事件，
            // 真正的点击确认要走 Rokid UI 交互栈（RKButton/PointableUI）。
            // 所以手势一旦被门禁掉，**没有便宜的降级路径**，必须提前知道。
            string glassName = "n/a";
            bool handOk = false, slamOk = false, camOk = false;
            try { glassName = Rokid.UXR.Native.NativeInterface.NativeAPI.GetGlassName(); } catch (System.Exception ex) { glassName = "err:" + ex.GetType().Name; }
            try
            {
                handOk = Rokid.UXR.Module.FuncDeviceCheck.CheckHandTrackingFunc();
                slamOk = Rokid.UXR.Module.FuncDeviceCheck.CheckSlamFunc();
                camOk = Rokid.UXR.Module.FuncDeviceCheck.CheckCameraFunc();
            }
            catch (System.Exception ex) { Debug.LogWarning($"[PinchFSM] FuncDeviceCheck 调用失败: {ex.GetType().Name}"); }

            var activeModule = imm != null ? imm.GetActiveModule().moduleType.ToString() : "no-imm";
            var camPerm = "n/a";
            if (Application.platform == RuntimePlatform.Android)
            {
                try { camPerm = UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Camera).ToString(); }
                catch (System.Exception ex) { camPerm = "err:" + ex.GetType().Name; }
            }
            Debug.Log($"[PinchFSM] DEVICE CAPABILITY: glass='{glassName}' handTracking={handOk} slam={slamOk} camera={camOk} cameraPermission={camPerm} activeInputModule={activeModule}");

            // R314 (T7): report the CONTINUOUS pinch distance, not just the discrete gesture type.
            // GesEventInput.GetPinchDistance(HandType) returns METRES (the native interface reports
            // millimetres and GesImplementation divides by 1000). The SDK itself treats >0.03 m as
            // a valid Pinch (Hand.cs L831) and scales UI pressure over 0..0.06 m (CursorVisual L34).
            // This is the input signal T4's burn intensity will read, so the first boot log must show
            // whether it is usable on the actual device. Note the ambiguity: 0 means EITHER "not
            // initialised" OR "fully pinched", so only read it after gesActive/initialize are true.
            if (gesInit)
            {
                string pinchInfo;
                try
                {
                    float leftM  = ges.GetPinchDistance(HandType.LeftHand);
                    float rightM = ges.GetPinchDistance(HandType.RightHand);
                    pinchInfo = $"L={leftM:F4}m R={rightM:F4}m validL={leftM > 0.03f} validR={rightM > 0.03f}";
                }
                catch (System.Exception ex) { pinchInfo = "err:" + ex.GetType().Name; }
                Debug.Log($"[PinchFSM] PINCH DISTANCE (metres, >0.03 is Pinch): {pinchInfo}");
            }
            else
            {
                Debug.Log("[PinchFSM] PINCH DISTANCE: unavailable (GesEventInput not initialised; 0 would be ambiguous)");
            }

            if (!handOk)
            {
                Debug.LogWarning("[PinchFSM] 手势追踪未被放行！InputModuleManager 已回退到 3DOF 射线，" +
                                 "GesEventInput 不会派发 OnHandPress/OnHandRelease，本工程的捏合交互将整体失效。" +
                                 "Rokid 3.0.3 的手势白名单只有 'Rokid Max Pro'（见 DeviceFuncMatchInfo.json）。" +
                                 "解决方向：换白名单内的眼镜，或改走 Rokid UI 交互栈（RKButton/触摸板确认）。");
            }

            var path = Environment.GetEnvironmentVariable("PINCH_SMOKE_RESULT");
            if (string.IsNullOrEmpty(path)) return;
            var text = problems.Count == 0 ? "PASS" : "FAIL: " + string.Join("; ", problems.ToArray());
            System.IO.File.WriteAllText(path, text);
            Debug.Log("[PlayModeSmoke] " + text);
        }
    }
}
