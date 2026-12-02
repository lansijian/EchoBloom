using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Rokid.UXR.Interaction;

namespace PinchDrop.EditorTools
{
    /// <summary>
    /// 不依赖 NUnit 的沙盒端到端验收（batchmode executeMethod 直接驱动）：
    /// 打开 Main.unity → 关闭鼠标 mock → 经 GesImplementation.ProcessData 喂
    /// Pinch/OpenPinch → 断言 FSM 走到 Shown 且高斯场景激活，结果写入 sandbox_test_result.txt。
    /// 用法：Unity -batchmode -projectPath ... -executeMethod PinchDrop.EditorTools.SandboxPlayTest.Run
    /// </summary>
    public static class SandboxPlayTest
    {
        static int _stage;
        static float _stageTime;
        static PinchSceneController _ctrl;
        static Component _impl;
        static string _fail;
        static string _resultPath;
        static int _pressProbe;
        static int _releaseProbe;
        static bool _timeoutArmed;

        /// <summary>
        /// 预热：把活动构建目标切回 StandaloneWindows64（R264 新增）。
        ///
        /// 为什么必须单独一个方法、并且必须由外层脚本在**另一个进程**里先跑一次：
        /// Run() 里的平台切换会触发一次 "Switching to platform Windows..." 重编译，
        /// 而 Unity 的这次重编译是**延迟落地**的——EditorApplication.update 继续派发，
        /// 测试可能已跑到 stage3，此时才 Reloading assemblies + 域重载，
        /// SandboxPlayTest 的静态状态被清空、update 订阅失效 → 测试静默死亡
        /// （结果文件停在 RUNNING 且无任何 FAIL 日志）。
        /// 关键：这次重编译是 Run() 自己触发的，所以在同一个进程里**无法提前排掉**；
        /// 只能让外层脚本先用 -quit 跑一次本方法，把切换+重编译+域重载全部耗尽并落盘，
        /// 之后 Run() 看到已是 Standalone 就不再切换，也就不会再触发重编译。
        /// tools\run_sandbox.ps1 的 P0 阶段就是干这个的。
        /// </summary>
        public static void Warmup()
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
            {
                Debug.Log($"[SandboxTest] Warmup: activeBuildTarget={EditorUserBuildSettings.activeBuildTarget} -> StandaloneWindows64");
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64);
            }
            else
            {
                Debug.Log("[SandboxTest] Warmup: already StandaloneWindows64, nothing to do");
            }
        }

        public static void Run()
        {
            _resultPath = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "sandbox_test_result.txt");
            File.WriteAllText(_resultPath, "RUNNING");

            // R261/R264：若活动构建目标不是 Standalone（典型场景：刚跑完 BuildApk.Run，
            // 它会把 selectedBuildTargetGroup 切到 Android 并持久化），本批处理会话的
            // define symbols 与 Library 里缓存的编译产物不一致，Unity 会在后台补一次
            // "Define symbols changed"/"Switching to platform" 重编译。那次编译是**延迟落地**的——
            // 它可能在测试跑到一半时才 Reloading assemblies，域重载会把 SandboxPlayTest 的静态状态
            // （_stage/_ctrl/_stageTime/_pressProbe...）全部清空，Tick 订阅随之失效，
            // 测试就此静默死亡（结果文件永远停在 RUNNING，且没有任何 FAIL 日志）。
            // 对策：开测前先切回 Standalone。但注意这次切换自己也会触发重编译，
            // 所以正确做法是让外层脚本先跑一次 Warmup()（见 tools\run_sandbox.ps1 P0），
            // 本方法里的切换只是兜底。
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
            {
                Debug.Log($"[SandboxTest] activeBuildTarget={EditorUserBuildSettings.activeBuildTarget} -> StandaloneWindows64（避免测试中途域重载）");
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64);
            }

            EditorSceneManager.OpenScene("Assets/PinchDrop/Scenes/Main.unity", OpenSceneMode.Single);
            EditorApplication.update += Tick;
        }

        static void DumpChain(string eventName)
        {
            var fi = typeof(GesEventInput).GetField(eventName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (fi == null) { Debug.Log($"[SandboxTest] {eventName}: field not found"); return; }
            var d = fi.GetValue(null) as System.Delegate;
            if (d == null) { Debug.Log($"[SandboxTest] {eventName}: null"); return; }
            foreach (var m in d.GetInvocationList())
                Debug.Log($"[SandboxTest] {eventName}: {m.Method.DeclaringType.Name}.{m.Method.Name} target={m.Target}");
        }

        static void Fail(string msg)
        {
            _fail = msg;
            Debug.LogError($"[SandboxTest] FAIL: {msg}");
            File.WriteAllText(_resultPath, $"FAIL: {msg}");
            EditorApplication.update -= Tick;
            EditorApplication.Exit(1);
        }

        static void Feed(GestureType t)
        {
            var mi = _impl.GetType().GetMethod("ProcessData", BindingFlags.Instance | BindingFlags.NonPublic);
            var bean = new GestureBean
            {
                hand_type = (int)HandType.RightHand,
                gesture_type = (int)t,
                hand_orientation = 1,
                position = new Vector3(0f, 1.2f, 0f),
                rotation = Quaternion.identity,
                pinchDistance = t == GestureType.Pinch ? 0.02f : 0.12f,
                skeletons = new Vector3[26],
                skeletonsRot = new Quaternion[26],
            };
            mi.Invoke(_impl, new object[] { new GestureBean[] { bean }, 1 });
        }

        static void Tick()
        {
            _stageTime += Time.deltaTime;
            switch (_stage)
            {
                case 0: // 初始化与准备
                    if (_stageTime < 1f) return;
                    _ctrl = Object.FindObjectOfType<PinchSceneController>();
                    if (_ctrl == null) { Fail("PinchSceneController 未找到"); return; }
                    var ges = GesEventInput.Instance;
                    if (ges == null) { Fail("GesEventInput.Instance 为 null"); return; }
                    ges.Initialize(null);
                    var mock = ges.GetComponent<GestureMockInEditor>();
                    if (mock != null) mock.enabled = false;
                    foreach (var c in ges.GetComponents<Component>())
                        if (c != null && c.GetType().Name == "GesImplementation") { _impl = c; break; }
                    if (_impl == null) { Fail("GesImplementation 未找到"); return; }
                    // batchmode edit-mode 下 OnEnable 生命周期不可靠，直接反射订阅（与 OnEnable 等价）
                    var mp = typeof(PinchSceneController).GetMethod("OnHandPress", BindingFlags.Instance | BindingFlags.NonPublic);
                    var mr = typeof(PinchSceneController).GetMethod("OnHandRelease", BindingFlags.Instance | BindingFlags.NonPublic);
                    GesEventInput.OnHandPress += (System.Action<HandType>)System.Delegate.CreateDelegate(typeof(System.Action<HandType>), _ctrl, mp);
                    GesEventInput.OnHandRelease += (System.Action<HandType>)System.Delegate.CreateDelegate(typeof(System.Action<HandType>), _ctrl, mr);
                    // 事件探针：确认 SDK 是否真的发出 Press/Release
                    GesEventInput.OnHandPress += h => { if (h == HandType.RightHand) _pressProbe++; };
                    GesEventInput.OnHandRelease += h => { if (h == HandType.RightHand) _releaseProbe++; };
                    if (_ctrl.Phase != PinchSceneController.PinchPhase.ShowPhoto) { Fail($"初始态 {_ctrl.Phase} != ShowPhoto"); return; }
                    DumpChain("OnHandPress");
                    DumpChain("OnHandRelease");
                    Debug.Log("[SandboxTest] stage0 ok -> feed Pinch");
                    Next();
                    break;

                case 1: // 捏合 → Gather
                    Feed(GestureType.Pinch);
                    Next();
                    break;

                case 2:
                {
                    DumpChain("OnHandPress");
                    var gt = GesEventInput.Instance.GetGestureType(HandType.RightHand);
                    Debug.Log($"[SandboxTest] after Pinch feed: GetGestureType={gt} phase={_ctrl.Phase} pressProbe={_pressProbe} releaseProbe={_releaseProbe}");
                    if (_ctrl.Phase != PinchSceneController.PinchPhase.Gather)
                    {
                        // 诊断：绕过事件直接调 handler，区分"事件链断"还是"handler 内部问题"
                        var mh = typeof(PinchSceneController).GetMethod("OnHandPress", BindingFlags.Instance | BindingFlags.NonPublic);
                        try
                        {
                            mh.Invoke(_ctrl, new object[] { HandType.RightHand });
                            Debug.Log($"[SandboxTest] direct OnHandPress ok, phase now={_ctrl.Phase}");
                        }
                        catch (System.Exception ex)
                        {
                            Debug.Log($"[SandboxTest] direct OnHandPress EX: {ex.InnerException}");
                        }
                    }
                    if (_ctrl.Phase != PinchSceneController.PinchPhase.Gather) { Fail($"Pinch 后 {_ctrl.Phase} != Gather (gesType={gt} press={_pressProbe})"); return; }
                    Debug.Log("[SandboxTest] stage2 Gather ok -> feed OpenPinch");
                    Feed(GestureType.OpenPinch);
                    Next();
                    break;
                }

                case 3:
                {
                    var gt2 = GesEventInput.Instance.GetGestureType(HandType.RightHand);
                    Debug.Log($"[SandboxTest] after OpenPinch feed: GetGestureType={gt2} phase={_ctrl.Phase} releaseProbe={_releaseProbe}");
                    DumpChain("OnHandPress");
                    DumpChain("OnHandRelease");
                    if (_ctrl.Phase != PinchSceneController.PinchPhase.Reveal) { Fail($"OpenPinch 后 {_ctrl.Phase} != Reveal (gesType={gt2} release={_releaseProbe})"); return; }
                    if (!_ctrl.splatScene.activeSelf) { Fail("Reveal 时 splatScene 未激活"); return; }
                    Debug.Log("[SandboxTest] stage3 Reveal ok, waiting bloom");
                    Next();
                    break;
                }

                case 4: // 等待绽放（edit mode 无 play 循环，手动驱动 FSM 帧逻辑）
                    typeof(PinchSceneController).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.Invoke(_ctrl, null);
                    if (_stageTime < _ctrl.revealDuration + 1.5f) return;
                    if (_ctrl.Phase != PinchSceneController.PinchPhase.Shown) { Fail($"等待后 {_ctrl.Phase} != Shown"); return; }
                    if (Mathf.Abs(_ctrl.splatScene.transform.localScale.x - 1f) > 0.02f) { Fail("绽放完成但尺度!=1"); return; }
                    Debug.Log("[SandboxTest] stage4 Shown ok");
                    Next();
                    break;

                case 5: // 多场景变体检查 + scenes.json 参数应用检查 + 通过
                    if (_ctrl.splatSceneVariants == null || _ctrl.splatSceneVariants.Length < 4) { Fail($"场景变体 <4: {_ctrl.splatSceneVariants?.Length}"); return; }
                {
                    GameObject wf = null;
                    foreach (var v in _ctrl.splatSceneVariants) if (v != null && v.name.Contains("waterfall")) { wf = v; break; }
                    if (wf == null) { Fail("无 Splat_waterfall 变体"); return; }
                    var r0 = wf.GetComponentInChildren<GaussianSplatting.Runtime.GaussianSplatRenderer>();
                    if (r0 == null) { Fail("waterfall 变体无 GaussianSplatRenderer"); return; }
                    r0.m_SplatScale = 1f; // 清掉场景预置值，验证 loader 真正从 scenes.json 应用
                    r0.m_OpacityScale = 1f;
                    int n = SplatSceneLoader.ApplyToVariants(_ctrl.splatSceneVariants);
                    if (n < 4) { Fail($"SplatSceneLoader 应用变体数 <4: {n}"); return; }
                    if (Mathf.Abs(r0.m_SplatScale - 2.6f) > 0.01f) { Fail($"scenes.json size_mul 未应用: {r0.m_SplatScale}"); return; }
                    if (Mathf.Abs(r0.m_OpacityScale - 1.8f) > 0.01f) { Fail($"scenes.json alpha_mul 未应用: {r0.m_OpacityScale}"); return; }
                    Debug.Log($"[SandboxTest] scenes.json params applied: {r0.name} size={r0.m_SplatScale} alpha={r0.m_OpacityScale} (variants={n})");
                    // 全量覆盖：每个注册表变体必须有真实资产与照片（防"注册表有、PLY/资产缺"的静默缺口）
                    for (int i = 0; i < _ctrl.splatSceneVariants.Length; i++)
                    {
                        var v = _ctrl.splatSceneVariants[i];
                        if (v == null) { Fail($"变体[{i}] 为 null"); return; }
                        var rr = v.GetComponentInChildren<GaussianSplatting.Runtime.GaussianSplatRenderer>();
                        if (rr == null) { Fail($"变体[{i}] {v.name} 无 GaussianSplatRenderer"); return; }
                        if (rr.m_Asset == null) { Fail($"变体[{i}] {v.name} 的 GaussianSplatAsset 为空（SplatData 缺 PLY？）"); return; }
                        if (_ctrl.photoTextures == null || i >= _ctrl.photoTextures.Length || _ctrl.photoTextures[i] == null) { Fail($"照片纹理[{i}] 为空"); return; }
                    }
                    Debug.Log($"[SandboxTest] all {_ctrl.splatSceneVariants.Length} variants have real assets + photos");
                    // 照片卡随场景切换（选片体验；顺序 = scenes.json: garden, waterfall, autumn, testshot, livetest）
                    _ctrl.ApplySceneIndex(2);
                    var rnd = _ctrl.photoCard.GetComponent<Renderer>();
                    if (rnd == null || rnd.material.mainTexture == null) { Fail("照片卡无纹理"); return; }
                    if (!rnd.material.mainTexture.name.ToLower().Contains("autumn"))
                    {
                        var names = _ctrl.photoTextures == null ? "NULL-ARRAY" : string.Join(",", System.Linq.Enumerable.Select(_ctrl.photoTextures, t => t ? t.name : "NULL"));
                        Fail($"照片未切到 autumn: {rnd.material.mainTexture.name} (photos=[{names}])");
                        return;
                    }
                    _ctrl.ApplySceneIndex(1);
                    if (!rnd.material.mainTexture.name.ToLower().Contains("waterfall")) { Fail($"照片未切到 waterfall: {rnd.material.mainTexture.name}"); return; }
                    _ctrl.ApplySceneIndex(3);
                    if (!rnd.material.mainTexture.name.ToLower().Contains("testshot")) { Fail($"照片未切到 testshot: {rnd.material.mainTexture.name}"); return; }
                    _ctrl.ApplySceneIndex(4);
                    if (!rnd.material.mainTexture.name.ToLower().Contains("livetest")) { Fail($"照片未切到 livetest: {rnd.material.mainTexture.name}"); return; }
                    _ctrl.ApplySceneIndex(1);
                    Debug.Log($"[SandboxTest] photo switching OK (incl. index4 livetest): {rnd.material.mainTexture.name}");
                }
                    Debug.Log("[SandboxTest] stage5 OK -> gather-timeout test");
                    Next();
                    break;

                case 6: // GatherTimeout：复位到 ShowPhoto 后再次捏合，长时间不张开应自动复位
                {
                    var ms = typeof(PinchSceneController).GetMethod("SetPhase", BindingFlags.Instance | BindingFlags.NonPublic);
                    ms.Invoke(_ctrl, new object[] { PinchSceneController.PinchPhase.ShowPhoto });
                    Feed(GestureType.Pinch);
                    Next();
                    break;
                }

                case 7:
                {
                    if (!_timeoutArmed)
                    {
                        if (_ctrl.Phase != PinchSceneController.PinchPhase.Gather)
                        {
                            var gt3 = GesEventInput.Instance.GetGestureType(HandType.RightHand);
                            DumpChain("OnHandPress");
                            Fail($"超时测试前置: {_ctrl.Phase} != Gather (ges={gt3} press={_pressProbe})");
                            return;
                        }
                        _timeoutArmed = true;
                    }
                    typeof(PinchSceneController).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.Invoke(_ctrl, null);
                    if (_stageTime < _ctrl.gatherTimeout + 1.5f) return;
                    if (_ctrl.Phase != PinchSceneController.PinchPhase.ShowPhoto) { Fail($"Gather 超时未复位: {_ctrl.Phase}"); return; }
                    Debug.Log("[SandboxTest] stage7 gather-timeout reset OK");
                    Next();
                    break;
                }

                case 8: // 照片卡相机跟随（AR 头动适配）：挪动相机后驱动 LateUpdate，照片卡应出现在相机前方 photoFollowDistance 处
                {
                    var cam = Camera.main != null ? Camera.main : Object.FindObjectOfType<Camera>();
                    if (cam == null) { Fail("场景中无相机"); return; }
                    typeof(PinchSceneController).GetMethod("SetPhase", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(_ctrl, new object[] { PinchSceneController.PinchPhase.ShowPhoto });
                    _ctrl.photoBillboard = true;
                    _ctrl.photoFollowDistance = 2.0f;
                    cam.transform.position = new Vector3(2.5f, 1.6f, 1.5f);
                    cam.transform.rotation = Quaternion.LookRotation(new Vector3(-1f, 0f, -0.6f).normalized, Vector3.up);
                    typeof(PinchSceneController).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(_ctrl, null);
                    var fwd = cam.transform.forward; fwd.y = 0f; fwd.Normalize();
                    var expected = cam.transform.position + fwd * _ctrl.photoFollowDistance;
                    var actual = _ctrl.photoCard.transform.position;
                    if (Vector3.Distance(expected, actual) > 0.05f) { Fail($"照片卡未跟随相机: expected={expected:F2} actual={actual:F2}"); return; }
                    Debug.Log($"[SandboxTest] stage8 photo camera-follow OK at {actual:F2}");
                    Debug.Log("[SandboxTest] PASS: ShowPhoto→Gather→Reveal→Shown 全链路 + 全变体资产/照片核验 + scenes.json 参数 + 5 场景选片(含 livetest) + 超时复位 + 照片相机跟随 OK");
                    File.WriteAllText(_resultPath, "PASS");
                    EditorApplication.update -= Tick;
                    EditorApplication.Exit(0);
                    break;
                }
            }
        }

        static void Next()
        {
            _stage++;
            _stageTime = 0f;
        }
    }
}
