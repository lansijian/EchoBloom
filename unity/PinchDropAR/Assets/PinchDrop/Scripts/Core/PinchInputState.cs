using System;
using UnityEngine;
using Rokid.UXR.Interaction;
using Rokid.UXR.Native;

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
        bool _paused;
        long _lastNativeFrame;
        float _nativeFrameAt = float.NegativeInfinity;
        float _nextNativeError;
        float _nextNativeSummary;
        public bool calibratedContinuousNativeEdges;
        public bool NativeFrameFresh { get; private set; }
        public string NativeLeft { get; private set; } = "NO_DATA";
        public string NativeRight { get; private set; } = "NO_DATA";
        public bool ControllerDiagnosticActive { get; set; }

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

        void OnApplicationPause(bool paused)
        {
            _paused = paused;
            NativeFrameFresh = false;
            _nativeFrameAt = float.NegativeInfinity;
            if (paused && Application.platform == RuntimePlatform.Android && !replayActive)
            {
                FeedNative(Right, HandType.RightHand, null, 0.016f);
                FeedNative(Left, HandType.LeftHand, null, 0.016f);
            }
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

            if (Application.platform == RuntimePlatform.Android)
            {
                if (ControllerDiagnosticActive && !_paused)
                {
                    var cam = Camera.main;
                    if (!cam) return;
                    Right.Source = PinchSource.ControllerDiagnostic;
                    var hint = Input.GetKey(KeyCode.JoystickButton0)
                        ? PinchInputModel.GestureHint.Pinch : PinchInputModel.GestureHint.OpenPinch;
                    CurrentRightHint = hint;
                    Right.Update(-1f, true, cam.transform.position + cam.transform.forward * 0.8f, dt, hint,
                        PinchInputModel.EdgeMode.Discrete);
                    return;
                }
                var manager = InputModuleManager.Instance;
                bool ready = !_paused && NativeHandReadiness.CameraGranted && NativeHandReadiness.XrRunning &&
                    manager.GetInitialize() && manager.GetGesActive();
                GesEventInput native = null;
                try
                {
                    if (ready)
                    {
                        long stamp = NativeInterface.NativeAPI.GetCurrentFrameTimeStamp();
                        if (stamp > 0 && stamp != _lastNativeFrame)
                        {
                            _lastNativeFrame = stamp;
                            _nativeFrameAt = now;
                        }
                        if (stamp > 0 && now - _nativeFrameAt <= 0.4f)
                            native = GesEventInput.Instance;
                    }
                }
                catch (Exception ex) { ReportNativeFailure("frame timestamp", ex); }
                NativeFrameFresh = native != null;
                FeedNative(Right, HandType.RightHand, native, dt);
                FeedNative(Left, HandType.LeftHand, native, dt);
                if (DeviceDiagnostics.CurrentMode == "input" && now >= _nextNativeSummary)
                {
                    _nextNativeSummary = now + 5f;
                    Debug.Log($"[PinchFSM] hand snapshot fresh={NativeFrameFresh} " +
                              $"L={NativeLeft}/{CurrentLeftHint}/{Left.DistanceRaw:F4}m/{Left.EnterCount},{Left.ExitCount} " +
                              $"R={NativeRight}/{CurrentRightHint}/{Right.DistanceRaw:F4}m/{Right.EnterCount},{Right.ExitCount}");
                }
                return;
            }

            var ges = GesEventInput.Instance;
            // SDK's initialize flag is private; pre-init data is already safe to feed: distance
            // 0 is "unusable" to the model and the tracking flags below start false.
            bool sdkUp = ges != null;
            // SDK up but never reported a tracking event yet: treat as untracked rather than
            // feeding positions from an unknown pose source.
            Feed(Right, HandType.RightHand, _rightTracked, sdkUp, ges, dt);
            Feed(Left, HandType.LeftHand, _leftTracked, sdkUp, ges, dt);
        }

        internal static bool ValidNativePose(Pose pose)
        {
            static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
            var p = pose.position;
            var q = pose.rotation;
            return Finite(p.x) && Finite(p.y) && Finite(p.z) && p != Vector3.zero &&
                Finite(q.x) && Finite(q.y) && Finite(q.z) && Finite(q.w) &&
                q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w > 0.01f;
        }

        void FeedNative(PinchInputModel model, HandType hand, GesEventInput sdk, float dt)
        {
            bool valid = false;
            float distance = -1f;
            var hint = PinchInputModel.GestureHint.None;
            var position = Vector3.zero;
            string result = sdk == null ? "NO_FRESH_DATA" : "UNTRACKED";
            try
            {
                if (sdk != null && sdk.GetGesture(hand)?.trackingSuccess == true)
                {
                    var pose = sdk.GetHandPose(hand);
                    valid = ValidNativePose(pose);
                    result = valid ? "TRACKED" : "POSE_REJECTED";
                    if (valid)
                    {
                        position = pose.position;
                        distance = sdk.GetPinchDistance(hand);
                        if (float.IsNaN(distance) || float.IsInfinity(distance) || distance <= 0f) distance = -1f;
                        hint = ConvertHint(sdk.GetGestureType(hand));
                    }
                }
            }
            catch (Exception ex)
            {
                valid = false;
                result = "SDK_EXCEPTION";
                ReportNativeFailure(hand.ToString(), ex);
            }
            model.Source = PinchSource.RokidSDK;
            bool right = hand == HandType.RightHand;
            var oldHint = right ? CurrentRightHint : CurrentLeftHint;
            string oldResult = right ? NativeRight : NativeLeft;
            if (right) { CurrentRightHint = hint; NativeRight = result; }
            else { CurrentLeftHint = hint; NativeLeft = result; }
            if (oldResult != result || oldHint != hint)
                Debug.Log($"[PinchFSM] bridge hand={hand} data={result} sdkGesture={hint} distance={distance:F4}m " +
                          $"eventTracked={(right ? _rightTracked : _leftTracked)}");
            if (_recording && right)
                _recSamples.Add(new GestureSample { t = _recT, d = distance, tr = valid ? 1 : 0,
                    x = position.x, y = position.y, z = position.z, hint = (int)hint });
            var edges = calibratedContinuousNativeEdges ? PinchInputModel.EdgeMode.Continuous : PinchInputModel.EdgeMode.Discrete;
            model.Update(distance, valid, position, dt, hint, edges);
        }

        void ReportNativeFailure(string operation, Exception ex)
        {
            if (Time.realtimeSinceStartup < _nextNativeError) return;
            _nextNativeError = Time.realtimeSinceStartup + 5f;
            Debug.LogWarning($"[PinchFSM] SDK read failed ({operation}): {ex}");
        }

        static PinchInputModel.GestureHint ConvertHint(GestureType type) => type switch
        {
            GestureType.Pinch => PinchInputModel.GestureHint.Pinch,
            GestureType.OpenPinch => PinchInputModel.GestureHint.OpenPinch,
            GestureType.Grip => PinchInputModel.GestureHint.Grip,
            GestureType.Palm => PinchInputModel.GestureHint.Palm,
            _ => PinchInputModel.GestureHint.None
        };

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
