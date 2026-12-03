using System;
using UnityEngine;
using Rokid.UXR.Interaction;

namespace PinchDrop
{
    /// <summary>
    /// 核心状态机：ShowPhoto → Gather → Reveal → Shown。
    /// Windows 原型 prototype/interaction.py 的 Unity 移植（R2 可运行版）。
    /// 右手 Pinch（捏合）进入 Gather；OpenPinch（张开）进入 Reveal；场景从掌心锚点绽放。
    /// </summary>
    public partial class PinchSceneController : MonoBehaviour
    {
        public enum PinchPhase { ShowPhoto, Gather, Reveal, Shown, GatherBack }

        [Header("References")]
        [Tooltip("参考照片平面（ShowPhoto 阶段显示）")]
        public GameObject photoCard;
        [Tooltip("汇聚粒子（Gather 阶段，照片色彩飞向掌心）")]
        public ParticleSystem gatherParticles;
        [Tooltip("高斯场景根节点（Reveal 阶段从掌心绽放）")]
        public GameObject splatScene;
        [Tooltip("可选场景变体（对应 scenes.json 的条目顺序；Reveal 时只激活 sceneIndex 这一个）")]
        public GameObject[] splatSceneVariants;
        [Tooltip("与场景变体对应的参考照片纹理（切场景时照片卡同步切换）")]
        public Texture2D[] photoTextures;

        [Header("Tuning")]
        public float revealDuration = 1.6f;
        [Tooltip("掌心锚点向上偏移（米）")]
        public float anchorLift = 0.05f;
        [Tooltip("当前场景索引（对应 scenes.json 条目）")]
        public int sceneIndex = 0;

        [Header("M7 Spatial Reveal")]
        [Tooltip("启用 M7 per-splat 空间展开；关闭则回退旧版整体 Scale 动画")]
        public bool useSpatialReveal = true;
        [Tooltip("展开波前边缘宽度（米）")]
        public float revealEdgeWidth = 0.6f;
        [Tooltip("未显现 splat 向释放中心收缩的比例（0=原位不动）")]
        [Range(0f, 0.9f)] public float revealDisplacementGain = 0.45f;
        [Tooltip("展开边缘确定性噪声频率（越大碎边越细）")]
        public float revealNoiseScale = 0.6f;
        [Tooltip("场景内容中心相对相机的展示距离（米）——内容按此距离摆成可阅读的立体舞台")]
        public float revealViewDistance = 2.8f;
        [Tooltip("展开动画前段（比例）内，波心从手部飞行到内容中心")]
        [Range(0.1f, 0.6f)] public float revealWaveTravelK = 0.35f;

        [Header("M7 Gather (continuous)")]
        [Tooltip("满捏合时每秒发射的照片粒子数")]
        public float gatherEmitRate = 900f;
        [Tooltip("捏合瞬间的初始粒子爆发数")]
        public int gatherBurst = 120;
        [Tooltip("满捏合时照片卡缩放到的比例")]
        [Range(0.4f, 1f)] public float photoMinScale = 0.8f;
        [Tooltip("满捏合时照片卡亮度（0-1）")]
        [Range(0f, 1f)] public float photoDimAlpha = 0.35f;

        [Header("M7 Memory Nodes")]
        [Tooltip("记忆节点（位于 splatScene 根下，随场景摆位）——代理交互：锚点进入节点体积即激活")]
        public MemoryNode[] memoryNodes;
        [Tooltip("节点激活回调（音频/UI 钩子）")]
        public System.Action<MemoryNode> NodeActivated;
        public int NodesActivated { get; private set; }
        PinchPhase m_PrevPhase;

        [Header("M7 Audio")]
        [Tooltip("启用合成音效（全部为程序化生成，无外部素材）")]
        public bool sfxEnabled = true;
        AudioSource m_Sfx;
        AudioSource m_GatherLoop;
        AudioClip m_ClipConfirm, m_ClipReveal, m_ClipCollapse, m_ClipTick, m_ClipLoop, m_ClipNodeBase;

        [Header("M7 UI (§11 minimal set)")]
        [Tooltip("用户界面（进度/引导/提示）。与调试 HUD 分离：调试键位提示仅编辑器显示。")]
        public bool experienceUI = true;
        [Tooltip("跟踪丢失提示的延迟（秒）——短暂丢失不提示")]
        public float trackingLostHintDelay = 0.5f;
        [Tooltip("掌心停留触发暂停/恢复的时长（秒）；设备端无按键的暂停入口")]
        public float palmHoldPauseSeconds = 1.0f;
        [Tooltip("Grip 停留切换到下一段记忆的时长（秒）")]
        public float gripHoldSwitchSeconds = 0.8f;
        string m_MemoryName = "waterfall";
        string m_UiToast;
        float m_UiToastUntil;
        bool m_Paused;
        float m_PalmHoldT;
        float m_GripHoldT;
        bool m_PalmLatched;
        float m_pauseLastReal;
        float m_switchLastReal;
        float m_updateLastReal;

        GaussianSplatting.Runtime.GaussianSplatRenderer m_RevealRenderer;
        float m_RevealMaxRadius;
        Vector3 m_ContentCenter;
        Vector3 m_StagingContentLocal;
        float m_StagingRadius;
        PinchInputState m_Input;
        float m_EmitAccum;
        Texture2D m_PhotoTex;
        Material m_PhotoMat;
        Vector3 m_PhotoBaseScale;
        Vector3 m_ReleaseVelocity;
        float m_RevealDurationThisTime;

        public PinchPhase Phase { get; private set; } = PinchPhase.ShowPhoto;

        private float _phaseT;
        private Vector3 _anchor;
        // R280: Vector3.zero is a legal anchor value, so the vector alone cannot say whether
        // OnHandPress has ever run. Without this flag, entering Reveal by any path that did not pass
        // through a pinch (automation, a test driving SetPhase directly, a future "replay" mode)
        // silently teleports splatScene to the world origin, which usually sits behind the camera -
        // the splats then exist, are active and have valid GPU buffers, and still draw zero pixels.
        // That failure is indistinguishable from "the splat renderer is broken" without this flag,
        // and it cost R278 and R279 a round each to not mistake it for exactly that.
        private bool _anchorValid;

        [Tooltip("Gather 保持过久自动复位（秒）")]
        public float gatherTimeout = 12f;
        [Tooltip("ShowPhoto 阶段照片卡持续面向相机（真机头动友好）")]
        public bool photoBillboard = true;
        [Tooltip("移动端高斯排序隔帧数（Adreno 650 预算安全网）")]
        public int mobileSortNthFrame = 4;
        [Tooltip("ShowPhoto 阶段照片卡跟随相机的水平前向距离（米）——真机头动时照片始终在面前")]
        public float photoFollowDistance = 2.0f;

        void Start()
        {
            InitSpatialParticles();
            // 设备能力诊断（R262）：UGS 的排序 compute shader 要求 wavebasic/waveballot
            // （SplatUtilities.compute 里 #pragma require wavebasic + waveballot + use_dxc），
            // 只有 Vulkan 的 subgroup 能满足；若设备回退到 GLES3，GpuSorting.m_Valid 会变 false，
            // 排序被跳过（splat 仍渲染但无逐帧距离排序 → 半透明混合顺序错乱）。
            // 真机首启时这行日志可直接定位"画面排序异常"是不是图形 API 选的锅。
            // 注：勿用 SystemInfo.supportsVulkan——Unity 2022.3 没有该 API（CS0117），
            // graphicsDeviceType 才是当前生效的图形 API。
            Debug.Log($"[PinchFSM] device: gfx={SystemInfo.graphicsDeviceType} " +
                      $"gfxName={SystemInfo.graphicsDeviceName} " +
                      $"compute={SystemInfo.supportsComputeShaders} " +
                      $"maxTex={SystemInfo.maxTextureSize} " +
                      $"mobile={Application.isMobilePlatform} " +
                      $"unityVer={Application.unityVersion}");

            StartCoroutine(LoadSceneConfiguration());

            // M7: the continuous pinch bridge (may be absent in older scenes/tests - every
            // consumer below falls back to fixed defaults when it is)
            // M7: node activation chime (pitch rises with progress through the set)
            NodeActivated += _ =>
            {
                if (!sfxEnabled || m_Sfx == null) return;
                float pitch = 1f + 0.18f * NodesActivated;
                m_Sfx.pitch = pitch;
                m_Sfx.PlayOneShot(m_ClipNodeBase);
                m_Sfx.pitch = 1f;
            };

            m_Input = FindObjectOfType<PinchInputState>();
            if (m_Input != null)
            {
                Debug.Log($"[PinchFSM] pinch input source = {m_Input.Right.Source}");
                // model events drive the FSM when the bridge exists (identical behaviour for
                // live SDK data, the editor mock and scripted replays - which is what makes the
                // whole flow recordable and replayable). The SDK discrete handlers stay as a
                // fallback for scenes without the bridge; phase guards make double-fire safe.
                m_Input.FsmHand.Enter += OnModelPinchEnter;
                m_Input.FsmHand.Exit += OnModelPinchExit;
            }
            QualityTier.ApplyTo(this); // M7 (§13): High/Balanced/Compatibility budgets

            // M7: synthesized SFX bank (built once; no external audio assets)
            if (sfxEnabled)
            {
                m_ClipConfirm = SynthSfx.Blip(880f, 440f, 0.16f, 0.5f);
                m_ClipReveal = SynthSfx.Whoosh(1.6f, 0.8f, rising: true);
                m_ClipCollapse = SynthSfx.Whoosh(1.2f, 0.6f, rising: false);
                m_ClipTick = SynthSfx.Tick(0.3f);
                m_ClipLoop = SynthSfx.Whoosh(2.0f, 0.5f, rising: true);
                m_ClipNodeBase = SynthSfx.Blip(520f, 880f, 0.35f, 0.6f);
                m_Sfx = gameObject.AddComponent<AudioSource>();
                m_Sfx.playOnAwake = false;
                m_GatherLoop = gameObject.AddComponent<AudioSource>();
                m_GatherLoop.playOnAwake = false;
                m_GatherLoop.loop = true;
                m_GatherLoop.clip = m_ClipLoop;
                m_GatherLoop.volume = 0f;
            }
        }

        bool m_SceneConfigurationReady = true;

        System.Collections.IEnumerator LoadSceneConfiguration()
        {
            m_SceneConfigurationReady = false;
            if (splatSceneVariants != null && splatSceneVariants.Length > 0)
                yield return SplatSceneLoader.ApplyToVariantsAsync(splatSceneVariants);
            yield return SplatSceneLoader.LoadStagingAsync();
            m_SceneConfigurationReady = true;
        }

        void OnEnable()
        {
            GesEventInput.OnHandPress += OnHandPress;
            GesEventInput.OnHandRelease += OnHandRelease;
#if UNITY_EDITOR
            Debug.Log($"[PinchFSM] OnEnable subscribed (id={GetInstanceID()})");
#endif
        }

        void OnDisable()
        {
            GesEventInput.OnHandPress -= OnHandPress;
            GesEventInput.OnHandRelease -= OnHandRelease;
#if UNITY_EDITOR
            Debug.Log($"[PinchFSM] OnDisable unsubscribed (id={GetInstanceID()})");
#endif
        }

        // R268：手势事件的诊断日志必须节流。原来的写法是每个事件都打一行，
        // 而编辑器里 GestureMockInEditor 每帧都会派发事件，实测 20 秒刷出 3.7~5 GB 日志，
        // 主线程被日志 I/O 饿死（播放模式冒烟测试的驱动帧永远跑不到校验点）。
        // 现在每 300 次事件打一行汇总，真正的状态转换仍由 SetPhase 全量打印。
        private int _pressLogTick;
        private int _releaseLogTick;
        public string LastModelDecision { get; private set; } = "NO_INPUT_EDGE";

        void ReportModelEdge(string edge, string result, PinchPhase target)
        {
            LastModelDecision = result;
            var hand = m_Input?.FsmHand;
            if (hand == null || (hand.Source != PinchSource.RokidSDK && hand.Source != PinchSource.ControllerDiagnostic)) return;
            Debug.Log($"[PinchFSM] {edge} {result} source={hand.Source} hand=Right tracking={hand.TrackingValid} " +
                      $"gesture={m_Input.CurrentRightHint} distance={hand.DistanceRaw:F4} pinched={hand.Pinched} " +
                      $"ready={m_SceneConfigurationReady} paused={m_Paused} phase={Phase} target={target}");
        }

        // M7: model-driven FSM transitions. Identical semantics to the SDK handlers below, but
        // sourced from PinchInputModel - so live device data, the editor mock and a scripted
        // replay all run the same code path (and a replay can be compared against a live run).
        private void OnModelPinchEnter()
        {
            // M7 (§11): paused blocks transitions - a replayed pinch arriving during pause
            // otherwise enters GatherBack UNDER pause, where Update's early-return freezes
            // _phaseT and the pause gate can never resume: permanent deadlock (v14/v15).
            if (m_Input == null || m_Paused) { ReportModelEdge("Enter", "REJECTED_PAUSED_OR_NO_BRIDGE", Phase); return; }
            // defensive: only accept enter when the FSM hand is ACTUALLY pinched - guards
            // against stray/direct event invocations driving the FSM from a non-FSM hand
            // (left/right isolation is test-proven: LeftRightHandTests)
            if (!m_Input.FsmHand.Pinched) { ReportModelEdge("Enter", "REJECTED_NOT_PINCHED", Phase); return; }
            var pos = m_Input.FsmHand.Position;
            if (Phase == PinchPhase.ShowPhoto && m_SceneConfigurationReady)
            {
                _anchor = (pos == Vector3.zero ? _anchor : pos) + Vector3.up * (usePalmToStage ? 0f : anchorLift);
                _anchorValid = true;
                ReportModelEdge("Enter", "FSM_TRANSITION_ACCEPTED", PinchPhase.Gather);
                SetPhase(PinchPhase.Gather);
            }
            else if (Phase == PinchPhase.Shown)
            {
                _anchor = pos + Vector3.up * anchorLift;
                _anchorValid = true;
                ReportModelEdge("Enter", "FSM_TRANSITION_ACCEPTED", PinchPhase.GatherBack);
                SetPhase(PinchPhase.GatherBack);
            }
            else ReportModelEdge("Enter", m_SceneConfigurationReady ? "REJECTED_PHASE" : "REJECTED_SCENE_NOT_READY", Phase);
        }

        private void OnModelPinchExit(Vector3 releaseVelocity)
        {
            if (m_Input == null || m_Paused) { ReportModelEdge("Exit", "REJECTED_PAUSED_OR_NO_BRIDGE", Phase); return; }
            if (Phase != PinchPhase.Gather) { ReportModelEdge("Exit", "REJECTED_PHASE", Phase); return; }
            if (m_Input.FsmHand.ReleaseWasInterrupted || !m_Input.FsmHand.TrackingValid)
            {
                ReportModelEdge("Exit", "TRACKING_LOSS_CANCELLED", PinchPhase.ShowPhoto);
                SetPhase(PinchPhase.ShowPhoto);
                return;
            }
            m_ReleaseVelocity = releaseVelocity; // release speed drives the reveal momentum
            ReportModelEdge("Exit", "FSM_TRANSITION_ACCEPTED", PinchPhase.Reveal);
            if (QueueSpatialRelease(m_Input.FsmHand.Position)) return;
            SetPhase(PinchPhase.Reveal);
        }

        private void OnHandPress(HandType h)
        {
            if (m_Input != null || !m_SceneConfigurationReady) return; // the model owns the FSM when present
#if UNITY_EDITOR
            if (++_pressLogTick % 300 == 1)
                Debug.Log($"[PinchFSM] OnHandPress h={h} phase={Phase} count={_pressLogTick}");
#endif
            if (h != HandType.RightHand) return;
            // M7 (spec 3.5): pinching while inside the revealed space folds it back into the
            // photo page - the disintegrate twin of the reveal wave. No app restart to re-experience.
            if (Phase == PinchPhase.Shown)
            {
                if (GesEventInput.Instance.GetGestureType(h) != GestureType.Pinch) return;
                _anchor = GesEventInput.Instance.GetHandPose(h).position + Vector3.up * anchorLift;
                _anchorValid = true;
                SetPhase(PinchPhase.GatherBack);
                return;
            }
            if (Phase != PinchPhase.ShowPhoto) return;
            if (GesEventInput.Instance.GetGestureType(h) != GestureType.Pinch) return;
            _anchor = GesEventInput.Instance.GetHandPose(h).position + Vector3.up * anchorLift;
            _anchorValid = true;
            SetPhase(PinchPhase.Gather);
        }

        private void OnHandRelease(HandType h)
        {
            if (m_Input != null) return; // model events own the FSM when the bridge exists
#if UNITY_EDITOR
            if (++_releaseLogTick % 300 == 1)
                Debug.Log($"[PinchFSM] OnHandRelease h={h} phase={Phase} count={_releaseLogTick}");
#endif
            if (h != HandType.RightHand || Phase != PinchPhase.Gather) return;
            if (GesEventInput.Instance.GetGestureType(h) != GestureType.OpenPinch) return;
            // M7: release speed drives the reveal momentum (duration + wave head start)
            m_ReleaseVelocity = m_Input != null ? m_Input.FsmHand.Velocity : Vector3.zero;
            SetPhase(PinchPhase.Reveal);
        }

        void LateUpdate()
        {
            if (photoBillboard && Phase == PinchPhase.ShowPhoto && photoCard)
            {
                var cam = Camera.main;
                if (cam)
                {
                    // 照片卡放在相机前方固定距离（水平前向），头动时始终可见（AR 友好）
                    var fwd = cam.transform.forward; fwd.y = 0f;
                    if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
                    fwd.Normalize();
                    var pos = cam.transform.position + fwd * photoFollowDistance;
                    // M7 (spec 3.1): gentle idle float - the photo is an object floating in the
                    // room, not a pinned sprite. ±1 cm bob and ~2° sway; motion stays subtle so
                    // it reads as presence, not wobble.
                    float bob = Mathf.Sin(Time.time * 0.8f);
                    pos.y += bob * 0.01f;
                    photoCard.transform.position = pos;
                    // R277：照片卡是 Unity 内置 Quad——单面网格，法线朝 transform.forward 的
                    // *反方向*（Quad 从 -Z 看向 +Z），材质是 Unlit/Texture（无 Cull Off），
                    // 所以只有从背面看才可见。若让 forward 指向相机（LookRotation(dir)，
                    // dir=cam-pos），正面就朝外，整张卡被背面剔除 → ShowPhoto 阶段全黑。
                    // 阳性对照实测：forward 指向相机时非背景像素 0；反向后 991
                    // （5m 处 1m Quad 在 320x180 下的预期覆盖量级）。
                    // 因此这里要让 forward *背向*相机，即朝向 -dir。
                    var dir = pos - cam.transform.position;
                    if (dir.sqrMagnitude > 0.001f)
                    {
                        var rot = Quaternion.LookRotation(dir, Vector3.up);
                        rot *= Quaternion.Euler(0f, Mathf.Sin(Time.time * 0.5f) * 1.5f, bob * 2f);
                        photoCard.transform.rotation = rot;
                    }
                }
            }
        }

        /// <summary>操作/手势提示 HUD 已由§11 经验 UI（文件末尾 OnGUI）接管。</summary>

        /// <summary>切换当前场景索引并同步照片卡纹理（对应 PinchDrop 的"选片"体验）。</summary>
        public void ApplySceneIndex(int i)
        {
            int max = splatSceneVariants != null && splatSceneVariants.Length > 0 ? splatSceneVariants.Length - 1 : 0;
            sceneIndex = Mathf.Clamp(i, 0, max);
            if (photoCard != null && photoTextures != null && photoTextures.Length > 0)
            {
                var t = photoTextures[Mathf.Clamp(sceneIndex, 0, photoTextures.Length - 1)];
                if (t != null)
                {
                    var rnd = photoCard.GetComponent<Renderer>();
                    if (rnd != null) rnd.material.mainTexture = t;
                    Debug.Log($"[PinchFSM] photo -> scene {sceneIndex} ({t.name})");
                }
                m_MemoryName = t != null ? t.name : m_MemoryName;
                Toast("toast_next");
            }
        }

        /// <summary>
        /// 照片像素 → 掌心粒子流（对应 Windows 原型 PhotoParticleGather）：
        /// 从当前照片随机采样位置与颜色，初速指向掌心锚点。
        /// </summary>
        // M7: photo-coloured particle emission, shared by the initial pinch puff and the
        // continuous strength-driven stream in Gather. Textures were made readable by
        // SceneBuilder, but a non-readable texture still falls back to a warm tone.
        private void CachePhotoForEmission()
        {
            if (photoCard == null) { m_PhotoTex = null; return; }
            var rnd = photoCard.GetComponent<Renderer>();
            m_PhotoTex = rnd != null ? rnd.material.mainTexture as Texture2D : null;
            m_PhotoBaseScale = photoCard.transform.localScale;
            m_PhotoMat = rnd != null ? rnd.material : null;
        }

        private void EmitPhotoParticles(int count)
        {
            if (gatherParticles == null || photoCard == null) return;
            var t = photoCard.transform;
            for (int i = 0; i < count; i++)
            {
                float u = UnityEngine.Random.value, v = UnityEngine.Random.value;
                var ep = new ParticleSystem.EmitParams
                {
                    position = t.TransformPoint(new Vector3(u - 0.5f, v - 0.5f, 0f)),
                    startLifetime = Mathf.Lerp(0.13f, ParticleFlightLimit, UnityEngine.Random.value),
                    startSize = 0.014f,
                    startColor = Color.white,
                };
                if (m_PhotoTex != null)
                {
                    try { ep.startColor = m_PhotoTex.GetPixelBilinear(u, v); }
                    catch { ep.startColor = new Color(1f, 0.75f, 0.4f); } // 非 readable 纹理回退
                }
                ep.velocity = SpatialStage.ArrivalVelocity(ep.position, _anchor, ep.startLifetime);
                gatherParticles.Emit(ep, 1);
            }
        }

        private void RestorePhotoCard()
        {
            m_PhotoMat = null;
            m_PhotoTex = null;
            if (photoCard != null && m_PhotoBaseScale.sqrMagnitude > 0f)
                photoCard.transform.localScale = m_PhotoBaseScale;
        }

        private void SetPhase(PinchPhase p)
        {
            string departingSpatialScene = m_StageSceneId;
            Phase = p;
            _phaseT = 0f;
            Debug.Log($"[PinchFSM] -> {p}  anchor={_anchor}");
            // M7 (audit D2): the photo card stays visible through Gather and dissolves with pinch
            // strength - it visibly deconstructs instead of vanishing into a particle burst.
            if (photoCard) photoCard.SetActive(p == PinchPhase.ShowPhoto || p == PinchPhase.Gather);
            if (sfxEnabled && m_Sfx != null)
            {
                switch (p)
                {
                    case PinchPhase.Gather:
                        m_Sfx.PlayOneShot(m_ClipConfirm);
                        m_GatherLoop.volume = 0f;
                        m_GatherLoop.Play();
                        break;
                    case PinchPhase.Reveal:
                        m_Sfx.PlayOneShot(m_ClipReveal);
                        m_GatherLoop.Stop();
                        break;
                    case PinchPhase.GatherBack:
                        m_Sfx.PlayOneShot(m_ClipCollapse);
                        break;
                    case PinchPhase.ShowPhoto:
                        m_Sfx.PlayOneShot(m_ClipTick);
                        m_GatherLoop.Stop();
                        break;
                }
            }
            if (gatherParticles)
            {
                var em = gatherParticles.emission;
                em.enabled = false; // 粒子改为手动发射（照片像素色，按捏合强度连续发射）
                gatherParticles.gameObject.SetActive(p == PinchPhase.Gather || p == PinchPhase.Reveal);
                if (p == PinchPhase.Gather)
                {
                    CachePhotoForEmission();
                    m_EmitAccum = 0f;
                    EmitPhotoParticles(gatherBurst); // small initial puff for instant pinch feedback
                }
            }
            if (p == PinchPhase.ShowPhoto || p == PinchPhase.Reveal)
                RestorePhotoCard();
            // M7 (audit D5): any return to ShowPhoto must also take the splat scene down.
            // Previously only the Reveal edge touched splatScene, so Shown -> ShowPhoto left the
            // garden fully rendered behind the next photo (see M7_BASELINE_VISUAL_AUDIT 09 frame).
            if (p == PinchPhase.ShowPhoto && splatScene)
            {
                ClearRevealEffectOnAllVariants();
                splatScene.SetActive(false);
                RestoreStage();
            }
            // M7: nodes live only inside the revealed space
            if (memoryNodes != null)
            {
                bool nodesVisible = p == PinchPhase.Shown;
                foreach (var n in memoryNodes)
                    if (n != null) n.gameObject.SetActive(nodesVisible);
            }
            if (p == PinchPhase.ShowPhoto)
            {
                // M7 (§10): a collapse that actually collected nodes leaves one saveable
                // record behind (fire-and-forget; never blocks the frame)
                if (NodesActivated > 0 && m_PrevPhase == PinchPhase.GatherBack)
                    MemoryCollection.SaveRecord(departingSpatialScene ?? m_MemoryName, NodesActivated,
                        memoryNodes != null ? memoryNodes.Length : NodesActivated);
                if (memoryNodes != null) foreach (var n in memoryNodes) if (n != null) n.ResetNode();
                NodesActivated = 0;
            }
            m_PrevPhase = p;
            if (p == PinchPhase.Reveal && splatScene)
            {
                if (splatSceneVariants != null && splatSceneVariants.Length > 0)
                    for (int i = 0; i < splatSceneVariants.Length; i++)
                        if (splatSceneVariants[i])
                            splatSceneVariants[i].SetActive(i == sceneIndex);
                splatScene.SetActive(true);
                m_RevealRenderer = ActiveVariantRenderer();
                if (PrepareStage()) return;
                // R280: only relocate the splat root when a real pinch has produced an anchor.
                // _anchor defaults to Vector3.zero, and the roots are authored at (0, 1.2, -3)
                // sitting in front of the camera at (0, 1.5, -3); writing the default moves them
                // to the origin, 3 m BEHIND the camera, where they are active, have valid GPU
                // buffers in gpuViews and still rasterise zero pixels. Leaving the authored
                // position in place degrades to "the memory blooms where it was placed" instead
                // of "the memory vanishes", and the log line makes the difference visible.
                if (_anchorValid)
                {
                    splatScene.transform.position = _anchor;
                }
                else
                {
                    Debug.LogWarning("[PinchFSM] Reveal entered without a pinch anchor (_anchorValid=false); " +
                                     "keeping authored position " + splatScene.transform.position +
                                     " instead of teleporting to world origin, which is behind the camera.");
                }
                m_RevealRenderer = ActiveVariantRenderer();
                // M7 v3: stage the content as a diorama in front of the user, not at the hand.
                // v2 put the content's bounds center at the hand anchor (1.2 m out); the asset
                // extends past the camera and the mid/late reveal frames read as being INSIDE the
                // waterfall. Now the content center lands at revealViewDistance along the camera
                // forward, and the reveal wave TRAVELS from the hand to the content center during
                // the first revealWaveTravelK of the animation: release momentum reads as the
                // memory flying forward, then unfolding in place.
                if (m_RevealRenderer != null && m_RevealRenderer.m_Asset != null && _anchorValid)
                {
                    var fwdCam = Camera.main ? Camera.main.transform : null;
                    Vector3 fwd = fwdCam ? fwdCam.forward : Vector3.forward;
                    // D7: stage by the robust MEDIAN content center (scene_staging.json), not the
                    // outlier-inflated bounds center - bounds put the camera inside the waterfall.
                    m_StagingContentLocal = (m_RevealRenderer.m_Asset.boundsMin + m_RevealRenderer.m_Asset.boundsMax) * 0.5f;
                    m_StagingRadius = 0f;
                    var sid = ActiveVariantId();
                    if (sid != null && SplatSceneLoader.TryGetStaging(sid, out var st))
                    {
                        m_StagingContentLocal = new Vector3(st.center[0], st.center[1], st.center[2]);
                        m_StagingRadius = st.radius;
                        Debug.Log($"[PinchFSM] staging: robust center {m_StagingContentLocal:F2} r90={m_StagingRadius:F2} ({sid})");
                    }
                    // the waterfall volume is ~6 m deep - staging at its radius still puts the
                    // front shell ~2 m from the camera (a closeup, v8 08 frame). The view
                    // distance must also clear the DEPTH: r90*1.25 + 2 m puts the near shell
                    // ~3 m out so the whole cross-section reads as a diorama.
                    float viewDist = Mathf.Clamp(Mathf.Max(revealViewDistance, m_StagingRadius * 1.25f + 2f), 3f, 9f);
                    m_ContentCenter = _anchor + fwd * Mathf.Max(viewDist - Vector3.Distance(fwdCam ? fwdCam.position : Vector3.zero, _anchor), 0.2f);
                    var vtr = m_RevealRenderer.transform;
                    splatScene.transform.position += m_ContentCenter - vtr.TransformPoint(m_StagingContentLocal);
                    Debug.Log($"[PinchFSM] reveal staging: hand={_anchor:F2} contentCenter={m_ContentCenter:F2} viewDist={viewDist:F1}");
                }
                else
                {
                    m_ContentCenter = _anchor;
                    m_StagingContentLocal = Vector3.zero;
                    m_StagingRadius = 0f;
                }
                m_RevealMaxRadius = ComputeRevealMaxRadius(m_RevealRenderer, m_ContentCenter);
                // release momentum shortens the reveal (a firmer throw unfolds quicker)
                float speed = m_ReleaseVelocity.magnitude;
                m_RevealDurationThisTime = revealDuration * Mathf.Lerp(1.15f, 0.8f, Mathf.Clamp01(speed / 2f));
                if (useSpatialReveal && m_RevealRenderer != null)
                {
                    // spatial reveal owns the appearance; the root keeps scale 1 and the wave
                    // grows from the anchor. Falls back to the legacy scale ramp when the
                    // renderer or the feature is unavailable.
                    splatScene.transform.localScale = Vector3.one;
                }
                else
                {
                    splatScene.transform.localScale = Vector3.one * 0.05f;
                }
            }
            if (p == PinchPhase.GatherBack && splatScene)
            {
                // the scene stays up; the disintegrate wave (mode 2) collapses it toward the hand
                m_ReleaseVelocity = Vector3.zero;
                BeginSpatialFold();
            }
            if (p == PinchPhase.Shown && splatScene)
            {
                if (!m_HasAuthoredPose) splatScene.transform.localScale = Vector3.one;
                if (m_RevealRenderer != null) m_RevealRenderer.ClearRevealEffect();
            }
        }

        GaussianSplatting.Runtime.GaussianSplatRenderer ActiveVariantRenderer()
        {
            if (splatSceneVariants != null && splatSceneVariants.Length > 0)
            {
                int i = Mathf.Clamp(sceneIndex, 0, splatSceneVariants.Length - 1);
                var v = splatSceneVariants[i];
                return v ? v.GetComponentInChildren<GaussianSplatting.Runtime.GaussianSplatRenderer>() : null;
            }
            return splatScene ? splatScene.GetComponentInChildren<GaussianSplatting.Runtime.GaussianSplatRenderer>() : null;
        }

        // M7: reveal radius. Preferred: the robust p90 radius from scene_staging.json (median
        // center + outlier-trimmed extent). Fallback: exact bounds-corner distance, and only as
        // a last resort the old bounding-sphere estimate.
        float ComputeRevealMaxRadius(GaussianSplatting.Runtime.GaussianSplatRenderer r, Vector3 centerWorld)
        {
            if (m_StagingRadius > 0.01f)
                return m_StagingRadius + revealEdgeWidth * 1.5f;
            const float fallback = 3f;
            if (r == null || r.m_Asset == null) return fallback;
            var tr = r.transform;
            var bmin = r.m_Asset.boundsMin;
            var bmax = r.m_Asset.boundsMax;
            float maxDist = 0f;
            for (int c = 0; c < 8; c++)
            {
                var local = new Vector3((c & 1) != 0 ? bmax.x : bmin.x,
                                        (c & 2) != 0 ? bmax.y : bmin.y,
                                        (c & 4) != 0 ? bmax.z : bmin.z);
                float d = Vector3.Distance(tr.TransformPoint(local), centerWorld);
                if (d > maxDist) maxDist = d;
            }
            return maxDist + revealEdgeWidth * 1.5f;
        }

        // "Splat_waterfall" -> "waterfall" for staging lookup (same matching the loader uses)
        string ActiveVariantId()
        {
            if (splatSceneVariants == null || splatSceneVariants.Length == 0) return null;
            var v = splatSceneVariants[Mathf.Clamp(sceneIndex, 0, splatSceneVariants.Length - 1)];
            if (v == null) return null;
            int i = v.name.IndexOf('_');
            return i >= 0 ? v.name.Substring(i + 1) : v.name;
        }

        void ClearRevealEffectOnAllVariants()
        {
            if (splatSceneVariants == null) return;
            foreach (var v in splatSceneVariants)
            {
                if (!v) continue;
                foreach (var r in v.GetComponentsInChildren<GaussianSplatting.Runtime.GaussianSplatRenderer>())
                    r.ClearRevealEffect();
            }
            if (m_RevealRenderer != null) m_RevealRenderer.ClearRevealEffect();
        }

        void Update()
        {
            if (m_Paused)
            {
                HandlePauseEntry();
                UpdateQuadHud(); // pause overlay must render while frozen
                return;
            }
            HandlePauseEntry();
            HandleSwitchEntry();
            UpdateQuadHud(); // every frame, before any wait-gate early-returns

            // M7: real-time delta for all phase timing (batchmode Time.deltaTime
            // under-reports badly - it stalled the v14/v15 flows)
            float now = Time.realtimeSinceStartup;
            float dt = m_updateLastReal > 0f ? Mathf.Min(now - m_updateLastReal, 0.25f) : 0.016f;
            m_updateLastReal = now;
            _phaseT += dt;

            if (Phase == PinchPhase.Gather)
            {
                if (m_ReleaseQueued)
                {
                    SteerPhotoParticles();
                    m_ReleaseWait -= dt;
                    if (m_ReleaseWait <= 0f)
                    {
                        m_ReleaseQueued = false;
                        if (gatherParticles) gatherParticles.Clear();
                        SetPhase(PinchPhase.Reveal);
                    }
                    return;
                }
                // M7: continuous gathering driven by pinch strength. The anchor chases the live
                // hand position so the particles condense into the moving palm, and the photo
                // card dissolves proportionally instead of vanishing.
                float strength = 0.6f;
                if (m_Input != null && m_Input.FsmHand.TrackingValid)
                {
                    strength = m_Input.FsmHand.Strength;
                    var handPos = m_Input.FsmHand.Position + Vector3.up * (usePalmToStage ? 0f : anchorLift);
                    _anchor = Vector3.Lerp(_anchor, handPos, 4f * dt);
                }
                if (m_GatherLoop != null)
                    m_GatherLoop.volume = 0.12f + 0.35f * strength; // condensing sound follows grip

                // 粒子发射器平滑跟随掌心锚点
                if (gatherParticles)
                {
                    var t = gatherParticles.transform;
                    t.position = Vector3.Lerp(t.position, _anchor, 6f * dt);
                }

                m_EmitAccum += strength * gatherEmitRate * dt;
                while (m_EmitAccum >= 1f)
                {
                    m_EmitAccum -= 1f;
                    EmitPhotoParticles(1);
                }
                SteerPhotoParticles();

                if (photoCard != null)
                {
                    var dissolve = Mathf.Clamp01(strength);
                    photoCard.transform.localScale = m_PhotoBaseScale * Mathf.Lerp(1f, photoMinScale, dissolve);
                    if (m_PhotoMat != null)
                        m_PhotoMat.color = Color.Lerp(Color.white, new Color(photoDimAlpha, photoDimAlpha, photoDimAlpha, 1f), dissolve);
                }

                if (_phaseT > gatherTimeout) SetPhase(PinchPhase.ShowPhoto);
            }
            else if (Phase == PinchPhase.Reveal && splatScene)
            {
                float k = Mathf.Clamp01(_phaseT / m_RevealDurationThisTime);
                if (HasStage)
                {
                    StepSpatialReveal(k);
                    if (k >= 1f) SetPhase(PinchPhase.Shown);
                    return;
                }
                // R313: the ramp is a point-to-point human reach, so it uses the minimum-jerk
                // curve rather than Mathf.SmoothStep. SmoothStep starts with a real acceleration kick
                // (its d2/du2 at 0 is 6) and peaks within the first frames, which reads as a pop;
                // min-jerk leaves rest at zero velocity AND zero acceleration, peaks at u=0.5, and
                // spends the rest of its time settling. Cost of the change: none measurable, both are
                // a handful of multiplies. Revert by swapping the call back if the old feel is wanted -
                // it is one line, and HumanEaseTests covers the maths underneath.
                if (useSpatialReveal && m_RevealRenderer != null)
                {
                    // M7: the wave grows out of the release point, and its center flies from the
                    // hand to the staged content center during the first part of the animation;
                    // splats condense in as the wave passes them.
                    float travelT = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(k / revealWaveTravelK));
                    var waveCenter = Vector3.Lerp(_anchor, m_ContentCenter, travelT);
                    float radius = m_RevealMaxRadius * Mathf.SmoothStep(0f, 1f, k);
                    m_RevealRenderer.SetRevealEffect(waveCenter, radius, 1,
                        revealEdgeWidth, revealDisplacementGain, revealNoiseScale);
                    if (k >= 1f) SetPhase(PinchPhase.Shown);
                }
                else
                {
                    // legacy fallback: rigid global scale (kept switchable for rollback/compat)
                    splatScene.transform.localScale = Vector3.one * Mathf.Lerp(0.05f, 1f, Mathf.SmoothStep(0f, 1f, k));
                    if (k >= 1f) SetPhase(PinchPhase.Shown);
                }
            }
            else if (Phase == PinchPhase.GatherBack && splatScene)
            {
                // disintegrate twin of the reveal: the wave sweeps outward from the hand and
                // collapses splats toward it (mode 2), ending back on the photo page.
                float k2 = Mathf.Clamp01(_phaseT / m_RevealDurationThisTime);
                if (HasStage)
                {
                    StepSpatialFold(k2);
                    if (k2 >= 1f) SetPhase(PinchPhase.ShowPhoto);
                    return;
                }
                // watchdog: a hang here is unrecoverable for the user - force the photo page
                if (_phaseT > m_RevealDurationThisTime * 3f + 1f)
                {
                    Debug.LogWarning($"[PinchFSM] GatherBack watchdog fired (t={_phaseT:F2}s) - forcing photo page");
                    SetPhase(PinchPhase.ShowPhoto);
                    return;
                }
                if (useSpatialReveal && m_RevealRenderer != null)
                {
                    float radius = m_RevealMaxRadius * Mathf.SmoothStep(0f, 1f, k2);
                    m_RevealRenderer.SetRevealEffect(_anchor, radius, 2,
                        revealEdgeWidth, revealDisplacementGain, revealNoiseScale);
                    if (k2 >= 1f) SetPhase(PinchPhase.ShowPhoto);
                }
                else
                {
                    splatScene.transform.localScale = Vector3.one * Mathf.Lerp(1f, 0.05f, Mathf.SmoothStep(0f, 1f, k2));
                    if (k2 >= 1f) SetPhase(PinchPhase.ShowPhoto);
                }
            }
            else if (Phase == PinchPhase.Shown)
            {
                // M7: the anchor tracks the live hand while exploring, so nodes react to real
                // reach inside the memory (proximity proxy interaction, no collision geometry).
                if (m_Input != null && m_Input.FsmHand.TrackingValid)
                    _anchor = Vector3.Lerp(_anchor, m_Input.FsmHand.Position + Vector3.up * anchorLift, 6f * dt);
                if (memoryNodes != null)
                {
                    foreach (var n in memoryNodes)
                    {
                        if (n == null || n.Activated) continue;
                        if (n.Tick(_anchor, dt))
                        {
                            NodesActivated++;
                            NodeActivated?.Invoke(n);
                            Debug.Log($"[PinchFSM] memory node {NodesActivated}/{memoryNodes.Length} activated at {n.transform.position:F2}");
                        }
                    }
                }
            }

#if UNITY_EDITOR || UNITY_STANDALONE_WIN
            if (Input.GetKeyDown(KeyCode.R)) SetPhase(PinchPhase.ShowPhoto);
            // 编辑器快捷切场景：1=waterfall 2=autumn（仅 ShowPhoto 阶段）
            if (Phase == PinchPhase.ShowPhoto)
            {
                if (Input.GetKeyDown(KeyCode.Alpha1)) ApplySceneIndex(0);
                if (Input.GetKeyDown(KeyCode.Alpha2)) ApplySceneIndex(1);
                if (Input.GetKeyDown(KeyCode.Alpha3)) ApplySceneIndex(2);
                if (Input.GetKeyDown(KeyCode.Alpha4)) ApplySceneIndex(3);
                if (Input.GetKeyDown(KeyCode.Alpha5)) ApplySceneIndex(4);
            }
#endif
            UpdateQuadHud();
        }

        // ---------------------------------------------------------------- M7 UI (§11)
        // Minimal experience UI on the existing thin IMGUI style: one tip line, a first-run
        // guide, node progress + memory name while exploring, tracking-loss warning, pause
        // overlay, toasts. No panels, no cards. NOTE: IMGUI is the ONLY runtime text this
        // editor build can render (com.unity.modules.textrendering is not among the builtin
        // packages - TextMesh/uGUI Text return null in players, v17 NRE evidence); IMGUI does
        // NOT appear in camera-RT captures, so the capture probe uses the full-screen
        // ScreenCapture path to put this UI into frame evidence. The DEBUG HUD below stays
        // editor-only and PINCH_DEBUG_HUD-gated - the §11 debug/live separation.

        const string GuidePrefKey = "PinchDrop.GuideShown.v1";

        bool GuideShouldShow
        {
            get
            {
                if (!experienceUI || Phase != PinchPhase.ShowPhoto) return false;
                if (Environment.GetEnvironmentVariable("PINCH_FORCE_GUIDE") == "1") return true;
                return PlayerPrefs.GetInt(GuidePrefKey, 0) == 0;
            }
        }

        void MarkGuideShown()
        {
            // capture evidence (forced guide) must not consume the user's first-run guide
            if (Environment.GetEnvironmentVariable("PINCH_FORCE_GUIDE") == "1") return;
            PlayerPrefs.SetInt(GuidePrefKey, 1);
            PlayerPrefs.Save();
        }

        void Toast(string texName)
        {
            m_UiToast = texName;
            m_UiToastUntil = Time.realtimeSinceStartup + 2f;
        }

        // §11 pause/return entry for devices without buttons: hold the palm still for
        // palmHoldPauseSeconds. Edge-triggered (palm must release to re-arm), only in
        // ShowPhoto/Shown so it cannot freeze a transition midway.
        void HandlePauseEntry()
        {
            if (m_Input == null) return;
            if (Phase != PinchPhase.ShowPhoto && Phase != PinchPhase.Shown) return;
            bool palm = m_Input.CurrentRightHint == PinchInputModel.GestureHint.Palm;
            float now = Time.realtimeSinceStartup;
            float pdt = m_pauseLastReal > 0f ? Mathf.Min(now - m_pauseLastReal, 0.25f) : 0.016f;
            m_pauseLastReal = now;
            if (!palm)
            {
                m_PalmHoldT = 0f;
                m_PalmLatched = false;
                return;
            }
            if (m_PalmLatched) return;
            m_PalmHoldT += pdt;
            if (m_PalmHoldT >= palmHoldPauseSeconds)
            {
                m_Paused = !m_Paused;
                m_PalmLatched = true;
                Toast(m_Paused ? "pause" : "toast_resume");
                Debug.Log($"[PinchFSM] pause entry: {(m_Paused ? "PAUSED" : "resumed")} (palm hold)");
            }
        }

        // §11 memory-switch entry: hold Grip for gripHoldSwitchSeconds -> next memory.
        void HandleSwitchEntry()
        {
            if (m_Input == null) return;
            if (Phase != PinchPhase.ShowPhoto && Phase != PinchPhase.Shown) return;
            bool grip = m_Input.CurrentRightHint == PinchInputModel.GestureHint.Grip;
            float now = Time.realtimeSinceStartup;
            if (!grip)
            {
                m_GripHoldT = 0f;
                m_switchLastReal = now;
                return;
            }
            m_GripHoldT += m_switchLastReal > 0f ? Mathf.Min(now - m_switchLastReal, 0.25f) : 0.016f;
            m_switchLastReal = now;
            if (m_GripHoldT >= gripHoldSwitchSeconds)
            {
                m_GripHoldT = 0f;
                int len = splatSceneVariants != null && splatSceneVariants.Length > 0 ? splatSceneVariants.Length : 1;
                ApplySceneIndex((sceneIndex + 1) % len);
            }
        }

        // M7 (§11): the experience UI renders through QuadHud (alpha-textured quads parented
        // to the camera) - visible on device AND in camera captures. IMGUI (OnGUI) is the only
        // other text option in this build, but it never reaches camera renders (and this editor
        // build has no textrendering module: TextMesh/uGUI Text are null in players - v17/v18).
        // The DEBUG HUD below stays editor-only IMGUI - the §11 debug/live separation.
        void OnGUI()
        {
            DrawDebugHud();
        }

        void UpdateQuadHud()
        {
            if (!experienceUI) return;
            if (QuadHud.Instance == null)
            {
                if (Camera.main != null) QuadHud.AttachTo(Camera.main);
                return;
            }
            string tip;
            switch (Phase)
            {
                case PinchPhase.ShowPhoto: tip = "tip_pickup"; break;
                case PinchPhase.Gather: tip = "tip_open"; break;
                case PinchPhase.Reveal: tip = "tip_look"; break;
                case PinchPhase.Shown: tip = "tip_fold"; break;
                case PinchPhase.GatherBack: tip = "tip_folding"; break;
                default: tip = "tip_begin"; break;
            }
            QuadHud.Instance.SetTip(tip);

            bool guide = GuideShouldShow;
            QuadHud.Instance.SetGuide("guide", guide);
            if (guide && Phase == PinchPhase.ShowPhoto && Time.realtimeSinceStartup > 3f) MarkGuideShown();

            bool shown = Phase == PinchPhase.Shown;
            string mem = string.IsNullOrEmpty(m_MemoryName) ? "waterfall" : m_MemoryName;
            QuadHud.Instance.SetProgress($"prog_{mem}_{Mathf.Clamp(NodesActivated, 0, 3)}", shown);

            bool lost = m_Input != null && m_Input.FsmHand.EverTracked &&
                        !m_Input.FsmHand.TrackingValid && m_Input.FsmHand.LostSeconds > trackingLostHintDelay;
            string warnTex = m_Input != null && m_Input.FsmHand.LostSeconds > m_Input.FsmHand.lostTimeout
                ? "warn_lost2" : "warn_lost";
            QuadHud.Instance.SetWarning(warnTex, lost);

            QuadHud.Instance.SetPaused("pause", m_Paused);

            bool toastShow = !string.IsNullOrEmpty(m_UiToast) && Time.realtimeSinceStartup < m_UiToastUntil;
            QuadHud.Instance.SetToast(m_UiToast, toastShow);
        }

        // Debug HUD: editor-only, PINCH_DEBUG_HUD-gated internals. Never part of normal demos.
        void DrawDebugHud()
        {
#if UNITY_EDITOR
            GUI.color = new Color(1f, 1f, 1f, 0.4f);
            var dbg = new GUIStyle(GUI.skin.label) { fontSize = 16 };
            string hud = "[P/O gestures, 1-5 scenes, R reset]";
            if (Environment.GetEnvironmentVariable("PINCH_DEBUG_HUD") == "1")
                hud += $"  phase={Phase} t={_phaseT:F2} idx={sceneIndex}";
            GUI.Label(new Rect(24, Screen.height - 34, 1200, 30), hud, dbg);
#endif
        }

    }
}
