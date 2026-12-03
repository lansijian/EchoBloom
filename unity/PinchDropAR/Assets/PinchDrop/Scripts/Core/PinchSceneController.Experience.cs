using System;
using UnityEngine;
using UnityEngine.XR;

namespace PinchDrop
{
    public partial class PinchSceneController
    {
        const string GuidePrefKey = "PinchDrop.UprightGuideCompleted.v2";
        const float ExploreSeconds = 1.35f;
        const float MenuSelectSeconds = 0.65f;
        int m_MenuIndex = -1;
        bool m_GuideActive, m_TutorialPinch, m_TutorialRelease, m_GatherArrived;
        bool m_Explore, m_ChangingExplore;
        float m_ExploreT, m_ZoomFrom, m_ZoomTo;
        Vector3 m_CenterFrom, m_CenterTo;
        bool m_CloseToAsset, m_OutsideExplore;
        float m_ExploreSideLimit, m_ExploreFrontExtent;
        int m_NextAfterFold = -1;
#if UNITY_EDITOR || UNITY_STANDALONE_WIN
        float m_KeyboardConfirmAt = -1f;

        void ReadDesktopConfirm()
        {
            if (!Application.isFocused)
            {
                m_KeyboardConfirmAt = -1f;
                return;
            }
            if (Input.GetKeyDown(KeyCode.Return)) m_KeyboardConfirmAt = Time.unscaledTime;
            if (Input.GetKeyUp(KeyCode.Return) && m_KeyboardConfirmAt >= 0f)
            {
                ConfirmReleased(Time.unscaledTime - m_KeyboardConfirmAt);
                m_KeyboardConfirmAt = -1f;
            }
        }
#endif

        static readonly string[] PhotoOptions = { "menu_next", "menu_guide", "menu_pause", "menu_close" };
        static readonly string[] ShownOptions = { "menu_explore", "menu_fold", "menu_next", "menu_guide", "menu_pause", "menu_close" };
        static readonly string[] ExploreOptions = { "menu_preview", "menu_fold", "menu_next", "menu_guide", "menu_pause", "menu_close" };
        static readonly string[] PauseOptions = { "menu_resume" };

        internal bool Immersive => m_Explore;
        internal bool ExploreChanging => m_ChangingExplore;
        internal bool RightTutorialMarkers => m_GuideActive && Phase == PinchPhase.Gather &&
            m_Input && m_Input.Right.Pinched && m_MenuIndex < 0 && !m_Paused;
        internal string FrameContext
        {
            get
            {
                var cam = Camera.main;
                var head = InputDevices.GetDeviceAtXRNode(XRNode.Head);
                bool flags = head.TryGetFeatureValue(CommonUsages.trackingState, out var state);
                return $"phase={Phase} experience={(m_ChangingExplore ? "zoom" : m_Explore ? "explore" : "preview")} " +
                       $"scene={PlacementSceneId} points={(HasStage ? PlacementPointCount : 0)} sortNth={(HasStage ? m_RevealRenderer.m_SortNthFrame : 0)} " +
                       $"nearObservation={m_CloseToAsset} head={(cam ? cam.transform.position.ToString("F3") : "unavailable")} " +
                       $"trackingFlags={(flags ? state.ToString() : "unreported")} " +
                       $"stage={(HasStage && PlacementRenderer ? PlacementRenderer.TransformPoint(Stage.LocalCenter).ToString("F3") : "inactive")}";
            }
        }

        bool GameMode => DeviceDiagnostics.CurrentMode == "game";
        bool GuideShouldShow => experienceUI && GameMode && m_GuideActive;
        bool TrackedRight => m_Input && m_Input.Right.TrackingValid && m_Input.Right.Source != PinchSource.ControllerDiagnostic;

        void BeginGuide()
        {
            m_GuideActive = true;
            m_TutorialPinch = m_TutorialRelease = false;
        }

        void MarkGuideShown()
        {
            if (!GuideShouldShow || !m_TutorialPinch || !m_TutorialRelease || !HasStage ||
                PlacementMode != SpatialRevealMode.SpatialReveal) return;
            m_GuideActive = false;
            if (m_Input.Right.Source == PinchSource.RokidSDK && Environment.GetEnvironmentVariable("PINCH_FORCE_GUIDE") != "1")
            {
                PlayerPrefs.SetInt(GuidePrefKey, 1);
                PlayerPrefs.Save();
            }
        }

        internal void ConfirmReleased(float seconds)
        {
            if (!GameMode || m_ChangingExplore || (Phase != PinchPhase.ShowPhoto && Phase != PinchPhase.Shown)) return;
            var options = m_Paused ? PauseOptions : Phase == PinchPhase.ShowPhoto ? PhotoOptions :
                m_Explore ? ExploreOptions : ShownOptions;
            if (m_MenuIndex < 0 || seconds < MenuSelectSeconds)
            {
                m_MenuIndex = (m_MenuIndex + 1) % options.Length;
                return;
            }
            string action = options[m_MenuIndex];
            m_MenuIndex = -1;
            PlayMenuSound();
            switch (action)
            {
                case "menu_explore":
                case "menu_preview":
                    TryToggleExplore();
                    break;
                case "menu_fold":
                    FoldFromMenu();
                    break;
                case "menu_next":
                    int count = splatSceneVariants?.Length ?? 0;
                    if (count == 0) break;
                    int next = (sceneIndex + 1) % count;
                    if (Phase == PinchPhase.Shown)
                    {
                        m_NextAfterFold = next;
                        FoldFromMenu();
                    }
                    else ApplySceneIndex(next);
                    Toast("toast_next");
                    break;
                case "menu_guide":
                    BeginGuide();
                    if (Phase == PinchPhase.Shown) FoldFromMenu();
                    break;
                case "menu_pause":
                    m_Paused = true;
                    break;
                case "menu_resume":
                    m_Paused = false;
                    Toast("toast_resume");
                    break;
            }
        }

        string CurrentMenuOption
        {
            get
            {
                var options = m_Paused ? PauseOptions : Phase == PinchPhase.ShowPhoto ? PhotoOptions :
                    m_Explore ? ExploreOptions : ShownOptions;
                return m_MenuIndex < 0 ? null : options[m_MenuIndex];
            }
        }

        void PlayMenuSound()
        {
            if (sfxEnabled && m_Sfx) m_Sfx.PlayOneShot(m_ClipTick);
        }

        void FoldFromMenu()
        {
            _anchor = HasStage ? PlacementRenderer.TransformPoint(Stage.LocalSeed) : m_ContentCenter;
            _anchorValid = true;
            SetPhase(PinchPhase.GatherBack);
        }

        internal bool TryToggleExplore()
        {
            var cam = Camera.main;
            if (Phase != PinchPhase.Shown || !HasStage || !cam || m_ChangingExplore ||
                !SplatSceneLoader.TryGetStaging(PlacementSceneId ?? "", out var profile)) return false;
            var asset = m_RevealRenderer.m_Asset;
            var bounds = new Bounds((asset.boundsMax + asset.boundsMin) * 0.5f, asset.boundsMax - asset.boundsMin);
            var head = cam.transform.position;
            if (m_Explore)
            {
                float previewFront = Vector3.Dot(Stage.Center - head, Stage.Forward) - Stage.FrontExtent(bounds) * Stage.Scale;
                float currentFront = Vector3.Dot(PlacementRenderer.TransformPoint(Stage.LocalCenter) - head, Stage.Forward) -
                    Stage.FrontExtent(bounds) * Mathf.Abs(PlacementRenderer.lossyScale.x);
                if (Mathf.Min(previewFront, currentFront) <= cam.nearClipPlane + 0.3f)
                {
                    Toast("warn_move_back");
                    return false;
                }
                m_CenterTo = Stage.Center;
                m_ZoomTo = Stage.Scale;
            }
            else
            {
                if (profile.exploreScale <= Stage.Scale)
                {
                    Toast("warn_no_explore");
                    return false;
                }
                if (!Stage.TryExplore(bounds, profile.exploreScale, profile.exploreFrontDistance, cam.nearClipPlane, head,
                        out m_CenterTo))
                {
                    Toast("warn_move_back");
                    return false;
                }
                m_ZoomTo = profile.exploreScale;
                m_ExploreSideLimit = profile.exploreSideOffset;
                m_ExploreFrontExtent = Stage.FrontExtent(bounds) * m_ZoomTo;
                Toast("tip_safety");
            }
            m_Explore = !m_Explore;
            m_CenterFrom = PlacementRenderer.TransformPoint(Stage.LocalCenter);
            m_ZoomFrom = Mathf.Abs(PlacementRenderer.lossyScale.x);
            m_ExploreT = 0f;
            m_ChangingExplore = true;
            Debug.Log($"[PinchFSM] explore entering={m_Explore} scene={PlacementSceneId} from={m_CenterFrom:F3}/{m_ZoomFrom:F3} " +
                      $"to={m_CenterTo:F3}/{m_ZoomTo:F3} head={head:F3}");
            return true;
        }

        internal void UpdateExplore(float dt)
        {
            if (!HasStage) return;
            if (m_ChangingExplore)
            {
                m_ExploreT += dt;
                float t = SpatialStage.Ease(m_ExploreT / ExploreSeconds);
                ApplyStage(Vector3.Lerp(m_CenterFrom, m_CenterTo, t), Mathf.Lerp(m_ZoomFrom, m_ZoomTo, t), Stage.Rotation);
                m_ChangingExplore = m_ExploreT < ExploreSeconds;
            }
            var cam = Camera.main;
            if (!cam || !m_Explore) return;
            var relative = cam.transform.position - m_CenterTo;
            float forwardDistance = -Vector3.Dot(relative, Stage.Forward);
            float frontDistance = forwardDistance - m_ExploreFrontExtent;
            m_CloseToAsset = frontDistance < 0.7f;
            Vector3 lateral = Vector3.Cross(Vector3.up, Stage.Forward);
            m_OutsideExplore = Mathf.Abs(Vector3.Dot(relative, lateral)) > m_ExploreSideLimit || frontDistance < 0.25f;
        }

        void ClearExplore()
        {
            m_Explore = m_ChangingExplore = m_CloseToAsset = m_OutsideExplore = false;
        }

        internal string ExperienceTip()
        {
            switch (Phase)
            {
                case PinchPhase.ShowPhoto:
                    if (!m_SceneConfigurationReady) return "tip_loading";
                    if (GuideShouldShow && !TrackedRight)
                    {
                        if (Application.isMobilePlatform && NativeHandReadiness.XrRunning && !NativeHandReadiness.CameraGranted)
                            return "warn_camera";
                        return m_Input && m_Input.Right.EverTracked && m_Input.Right.LostSeconds > trackingLostHintDelay
                            ? "warn_lost2" : "guide_extend";
                    }
                    return GuideShouldShow ? "guide_pinch" : "tip_pickup";
                case PinchPhase.Gather:
                    if (m_ReleaseQueued) return "tip_look";
                    return m_GatherArrived ? "tip_open" : "guide_hold";
                case PinchPhase.Reveal: return "tip_look";
                case PinchPhase.Shown:
                    if (m_ChangingExplore) return "tip_safety";
                    if (m_Explore) return m_OutsideExplore ? "warn_range" : "tip_explore";
                    return "tip_fold";
                case PinchPhase.GatherBack: return "tip_folding";
                default: return "tip_begin";
            }
        }
    }
}
