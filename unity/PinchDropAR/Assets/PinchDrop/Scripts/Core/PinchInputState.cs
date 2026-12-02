using System;
using UnityEngine;
using Rokid.UXR.Interaction;

namespace PinchDrop
{
    /// <summary>
    /// M7: per-frame bridge between the Rokid SDK (or the editor mock, or a scripted replay)
    /// and a <see cref="PinchInputModel"/> per hand. The FSM and the experience read the
    /// models from here; nothing else should touch GesEventInput's continuous data directly.
    ///
    /// SOURCE HONESTY: Source is set from where samples actually come from. A scripted replay
    /// detaches the SDK feed entirely and forces Source=ScriptedReplay, so recorded runs can
    /// never be presented as device data.
    /// </summary>
    public class PinchInputState : MonoBehaviour
    {
        public PinchInputModel Right { get; } = new PinchInputModel();
        public PinchInputModel Left { get; } = new PinchInputModel();

        /// <summary>When true the SDK feed is suspended (a replay is driving the models).</summary>
        public bool replayActive;

        /// <summary>M7: the scripted replay feeding the models while replayActive. Source is forced.</summary>
        public GestureReplayPlayer replayPlayer;

        bool _rightTracked, _leftTracked;

        // M7 recording (§6): captures the right-hand feed as a gesture script JSON.
        bool _recording;
        float _recT;
        System.Collections.Generic.List<GestureSample> _recSamples;
        string _recPath;
        float _lastRealtime;

        static PinchInputState _instance;
        public static PinchInputState Instance => _instance;

        void Awake()
        {
            _instance = this;
            var src = Application.isEditor ? PinchSource.EditorMock : PinchSource.RokidSDK;
            Right.Source = src;
            Left.Source = src;
        }

        void OnDestroy()
        {
            if (_instance == this) _instance = null;
        }

        void OnEnable()
        {
            GesEventInput.OnTrackedSuccess += OnTrackedSuccess;
            GesEventInput.OnTrackedFailed += OnTrackedFailed;
        }

        void OnDisable()
        {
            GesEventInput.OnTrackedSuccess -= OnTrackedSuccess;
            GesEventInput.OnTrackedFailed -= OnTrackedFailed;
        }

        void OnTrackedSuccess(HandType h)
        {
            if (h == HandType.RightHand) _rightTracked = true;
            else if (h == HandType.LeftHand) _leftTracked = true;
        }

        void OnTrackedFailed(HandType h)
        {
            if (h == HandType.RightHand) _rightTracked = false;
            else if (h == HandType.LeftHand) _leftTracked = false;
        }

        void Update()
        {
            // M7: real-time delta, NOT Time.deltaTime. In batchmode harnesses Time.deltaTime
            // under-reports badly (measured 0.000-0.005s while real seconds passed - the v14/v15
            // pause deadlock), and on device this is also immune to timeScale changes.
            float now = Time.realtimeSinceStartup;
            float dt = _lastRealtime > 0f ? Mathf.Min(now - _lastRealtime, 0.25f) : 0.016f;
            _lastRealtime = now;
            if (dt <= 0f) return;

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (Application.platform == RuntimePlatform.WindowsPlayer)
            {
                Right.Source = PinchSource.DesktopMouse;
                var camera = Camera.main;
                if (!camera) return;
                var ray = camera.ScreenPointToRay(Input.mousePosition);
                var hint = Input.GetMouseButton(0) ? PinchInputModel.GestureHint.Pinch : PinchInputModel.GestureHint.OpenPinch;
                Right.Update(Input.GetMouseButton(0) ? 0.025f : 0.09f, true, ray.GetPoint(1.4f), dt, hint);
                CurrentRightHint = hint;
                return;
            }
#endif
            if (_recording) _recT += dt;
            if (replayActive && replayPlayer != null)
            {
                // scripted replay owns the models; source is forced so a replay can never
                // present itself as device data
                Right.Source = PinchSource.ScriptedReplay;
                Left.Source = PinchSource.ScriptedReplay;
                var s = replayPlayer.Advance(dt);
                if (s != null)
                {
                    var newHint = (PinchInputModel.GestureHint)s.hint;
                    if (newHint != CurrentRightHint)
                        Debug.Log($"[PinchInputState] replay t={s.t:F1}s hint {CurrentRightHint} -> {newHint}");
                    Right.Update(s.d, s.tr != 0, new Vector3(s.x, s.y, s.z), dt, (PinchInputModel.GestureHint)newHint);
                    CurrentRightHint = newHint;
                }
                else
                {
                    Right.Update(-1f, false, Vector3.zero, dt);
                }
                Left.Update(-1f, false, Vector3.zero, dt);
                return;
            }

            var ges = GesEventInput.Instance;
            // SDK's initialize flag is private; pre-init data is already safe to feed: distance
            // 0 is "unusable" to the model and the tracking flags below start false.
            bool sdkUp = ges != null;
            if (Application.platform == RuntimePlatform.Android)
                sdkUp &= InputModuleManager.Instance.GetInitialize();
            // SDK up but never reported a tracking event yet: treat as untracked rather than
            // feeding positions from an unknown pose source.
            Feed(Right, HandType.RightHand, _rightTracked, sdkUp, ges, dt);
            Feed(Left, HandType.LeftHand, _leftTracked, sdkUp, ges, dt);
        }

        void Feed(PinchInputModel model, HandType hand, bool tracked, bool sdkUp, GesEventInput ges, float dt)
        {
            if (!sdkUp || !tracked)
            {
                if (_recording && hand == HandType.RightHand) _recSamples.Add(new GestureSample { t = _recT, d = -1f });
                model.Update(-1f, false, Vector3.zero, dt);
                if (hand == HandType.RightHand) CurrentRightHint = PinchInputModel.GestureHint.None;
                else CurrentLeftHint = PinchInputModel.GestureHint.None;
                return;
            }
            float d = -1f;
            try { d = ges.GetPinchDistance(hand); } catch { }
            var hint = PinchInputModel.GestureHint.None;
            try
            {
                var g = ges.GetGestureType(hand);
                if (g == GestureType.Pinch) hint = PinchInputModel.GestureHint.Pinch;
                else if (g == GestureType.OpenPinch) hint = PinchInputModel.GestureHint.OpenPinch;
                else if (g == GestureType.Grip) hint = PinchInputModel.GestureHint.Grip;
                else if (g == GestureType.Palm) hint = PinchInputModel.GestureHint.Palm;
            }
            catch { }
            Vector3 pos = Vector3.zero;
            try { pos = ges.GetHandPose(hand).position; } catch { }
            if (_recording && hand == HandType.RightHand)
                _recSamples.Add(new GestureSample { t = _recT, d = d, tr = tracked ? 1 : 0, x = pos.x, y = pos.y, z = pos.z, hint = (int)hint });
            model.Update(d, tracked, pos, dt, hint);
            if (hand == HandType.RightHand)
            {
                if (hint != CurrentRightHint)
                    Debug.Log($"[PinchInputState] hint {CurrentRightHint} -> {hint} (d={d:F3} tracked={tracked})");
                CurrentRightHint = hint;
            }
            else CurrentLeftHint = hint;
        }

        /// <summary>Hand the FSM uses today (matches the original SDK-event wiring).</summary>
        public PinchInputModel FsmHand => Right;

        /// <summary>
        /// M7 (§11): latest right-hand gesture classification, for UI entries that are
        /// gesture-hold based (palm-hold pause, grip-hold memory switch). Updated every Feed.
        /// </summary>
        public PinchInputModel.GestureHint CurrentRightHint { get; private set; }
        public PinchInputModel.GestureHint CurrentLeftHint { get; private set; }

        // ---------------- M7 recording (§6) ----------------

        /// <summary>Begin capturing the right-hand feed. Only one recording at a time.</summary>
        public void BeginRecording()
        {
            _recSamples = new System.Collections.Generic.List<GestureSample>(2048);
            _recT = 0f;
            _recording = true;
        }

        /// <summary>Stop and write the captured stream. Returns the sample count written.</summary>
        public int EndRecordingAndSave(string path)
        {
            _recording = false;
            if (_recSamples == null) return 0;
            var file = new GestureScriptFile { samples = _recSamples.ToArray() };
            try
            {
                System.IO.File.WriteAllText(path, JsonUtility.ToJson(file));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PinchInputState] recording save failed: {ex.Message}");
                return 0;
            }
            Debug.Log($"[PinchInputState] recorded {_recSamples.Count} samples -> {path}");
            return _recSamples.Count;
        }

        public bool IsRecording => _recording;

        /// <summary>Load a script and switch the FSM hand to scripted replay (suspends the SDK feed).</summary>
        public bool StartReplay(string path)
        {
            string json = null;
            try { json = System.IO.File.ReadAllText(path); } catch { return false; }
            replayPlayer = GestureReplayPlayer.FromJson(json);
            if (replayPlayer == null) return false;
            replayActive = true;
            Right.Source = PinchSource.ScriptedReplay;
            Debug.Log($"[PinchInputState] replay armed: {replayPlayer.SampleCount} samples, {replayPlayer.Duration:F1}s (source=ScriptedReplay)");
            return true;
        }
    }
}
