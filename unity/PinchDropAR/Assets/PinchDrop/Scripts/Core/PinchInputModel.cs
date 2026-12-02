using System;
using UnityEngine;

namespace PinchDrop
{
    /// <summary>
    /// M7 continuous pinch input model. Pure, allocation-free, engine-independent - the same
    /// philosophy as HumanEase, so every threshold/hysteresis/loss behaviour here is unit-testable
    /// without a device, a scene or play mode.
    ///
    /// WHY IT EXISTS
    /// T7 (docs/13) established that GesEventInput.GetPinchDistance(hand) returns a continuous
    /// distance in METRES, 0 when the SDK is not initialised, and that the SDK's own discrete
    /// Pinch sits at &gt;=0.03 m. Until M7 the FSM only consumed the discrete press/release
    /// events; the continuous value was logged and discarded. This model turns that value into
    /// the experience-driving signal:
    ///   - hysteresis (enter &lt;= enterDistance, exit &gt;= exitDistance) so a hand hovering at the
    ///     threshold cannot flap the state,
    ///   - a normalised strength (1 at strengthNear, 0 at strengthFar) for gathering visuals,
    ///   - tracking-loss handling (lost for &gt; lostTimeout while pinched forces a safe exit),
    ///   - a velocity estimate so release speed can drive the reveal momentum.
    ///
    /// THRESHOLDS ARE TO-CALIBRATE: no Rokid device has produced a distance histogram yet, so
    /// these are informed initial values (SDK discrete threshold 0.03 m, CursorVisual smooth
    /// pinch start 0.06 m), parameterised for the first device session - NOT validated values.
    ///
    /// SOURCE HONESTY: the source flag must be set by whoever feeds the model. A scripted replay
    /// must never be able to present itself as RokidSDK data (see PinchInputState).
    /// </summary>
    public class PinchInputModel
    {
        public enum GestureHint { None = 0, Pinch = 1, OpenPinch = 2, Grip = 3, Palm = 4 }
        public enum EdgeMode { Continuous, Discrete }

        // thresholds (metres) - initial, device calibration pending
        public float enterDistance = 0.05f;
        public float exitDistance = 0.07f;
        public float strengthNear = 0.01f;
        public float strengthFar = 0.09f;
        public float lostTimeout = 1.5f;
        public float strengthResponse = 10f;   // EMA rate for strength smoothing (1/s)
        public float velocityResponse = 12f;   // EMA rate for velocity smoothing (1/s)
        public float maxVelocity = 4f;         // m/s clamp; a hand does not teleport

        /// <summary>Where the current samples come from. Feeder must set this truthfully.</summary>
        public PinchSource Source { get; set; }

        public bool Pinched { get; private set; }
        public bool TrackingValid { get; private set; }
        /// <summary>True once ANY tracked sample has arrived - lets UI distinguish "no hand
        /// yet" from "the hand we were following just vanished" (§11 tracking-loss hint).</summary>
        public bool EverTracked { get; private set; }
        public float DistanceRaw { get; private set; }      // metres; last finite sample
        public float Strength { get; private set; }          // 0..1 smoothed, 1 = fully pinched
        public Vector3 Position { get; private set; }
        public Vector3 Velocity { get; private set; }        // m/s smoothed
        public float LostSeconds { get; private set; }       // how long tracking has been invalid

        /// <summary>Raised once when the pinch engages (after hysteresis).</summary>
        public event Action Enter;
        /// <summary>Raised once when the pinch releases; argument is the estimated release velocity.</summary>
        public event Action<Vector3> Exit;

        // Latched across tracking recovery until a newly initiated pinch.
        public bool ReleaseWasInterrupted { get; private set; }
        public int EnterCount { get; private set; }
        public int ExitCount { get; private set; }

        float _lostTimer;
        bool _hadPosition;
        bool _requireNewOpen;

        /// <summary>
        /// Advance the model by one sample. gestureHint lets a feeder whose distance stream is
        /// dead (the editor key-mock keeps GetPinchDistance at 0) still drive enter/exit through
        /// the SDK's discrete gesture classification; a real distance stream needs no hint.
        /// </summary>
        public void Update(float distance, bool tracked, Vector3 position, float dt, GestureHint hint = GestureHint.None,
            EdgeMode edges = EdgeMode.Continuous)
        {
            if (dt <= 0f) return;

            if (!tracked)
            {
                if (edges == EdgeMode.Discrete && TrackingValid) _requireNewOpen = true;
                TrackingValid = false;
                _hadPosition = false;
                if (Pinched) ReleaseWasInterrupted = true;
                _lostTimer += dt;
                LostSeconds = _lostTimer;
                Strength = MoveToward01(Strength, 0f, strengthResponse * dt);
                Velocity = Vector3.zero;
                if (Pinched && _lostTimer >= lostTimeout)
                {
                    Pinched = false;
                    ExitCount++;
                    Exit?.Invoke(Vector3.zero); // safe release: no momentum from a lost hand
                }
                return;
            }

            TrackingValid = true;
            EverTracked = true;
            _lostTimer = 0f;
            LostSeconds = 0f;

            bool distanceUsable = IsUsableDistance(distance);
            if (distanceUsable) DistanceRaw = distance;
            else if (edges == EdgeMode.Discrete) DistanceRaw = -1f;

            // velocity from position deltas (EMA-smoothed); needs two valid positions
            if (_hadPosition)
            {
                var inst = (position - Position) / dt;
                if (inst.sqrMagnitude > maxVelocity * maxVelocity)
                    inst = inst.normalized * maxVelocity;
                Velocity = Vector3.Lerp(Velocity, inst, Mathf.Clamp01(velocityResponse * dt));
            }
            else
            {
                _hadPosition = true;
                Velocity = Vector3.zero;
            }
            Position = position;

            if (distanceUsable)
            {
                float target = StrengthFromDistance(distance);
                Strength = Mathf.Lerp(Strength, target, Mathf.Clamp01(strengthResponse * dt));
            }
            else
            {
                // hint-driven session (editor key-mock / replay without distance data): a held
                // pinch is treated as a firm hold so strength-driven visuals still have a signal.
                // A real device always provides a usable distance stream and never hits this.
                float target = Pinched ? 1f : 0f;
                Strength = Mathf.Lerp(Strength, target, Mathf.Clamp01(strengthResponse * dt));
            }

            // hysteresis. The hint only matters when the distance stream cannot decide
            // (a real device distance always can).
            if (!Pinched)
            {
                if (_requireNewOpen && hint == GestureHint.OpenPinch) _requireNewOpen = false;
                bool enterByDistance = edges == EdgeMode.Continuous && distanceUsable && distance <= enterDistance;
                bool enterByHint = (edges == EdgeMode.Discrete || !distanceUsable) &&
                                   !_requireNewOpen && hint == GestureHint.Pinch;
                if (enterByDistance || enterByHint)
                {
                    ReleaseWasInterrupted = false;
                    Pinched = true;
                    EnterCount++;
                    Enter?.Invoke();
                }
            }
            else
            {
                bool exitByDistance = edges == EdgeMode.Continuous && distanceUsable && distance >= exitDistance;
                bool exitByHint = (edges == EdgeMode.Discrete || !distanceUsable) && hint == GestureHint.OpenPinch;
                if (exitByDistance || exitByHint)
                {
                    _requireNewOpen = false;
                    Pinched = false;
                    ExitCount++;
                    Exit?.Invoke(Velocity);
                }
            }
        }

        /// <summary>Distance to 0..1 strength: 1 at strengthNear and closer, 0 at strengthFar and beyond.</summary>
        public float StrengthFromDistance(float distance)
        {
            if (!IsUsableDistance(distance)) return 0f;
            float span = strengthFar - strengthNear;
            if (span <= 1e-5f) return distance <= strengthNear ? 1f : 0f;
            return Mathf.Clamp01(1f - (distance - strengthNear) / span);
        }

        static bool IsUsableDistance(float d) => !float.IsNaN(d) && !float.IsInfinity(d) && d > 0f;

        static float MoveToward01(float v, float target, float rate)
        {
            if (v < target) return Mathf.Min(v + rate, target);
            if (v > target) return Mathf.Max(v - rate, target);
            return v;
        }
    }

    /// <summary>Who is feeding a pinch input pipeline. Evidence labels depend on this being true.</summary>
    public enum PinchSource
    {
        None = 0,
        /// <summary>Live Rokid UXR SDK data on device.</summary>
        RokidSDK,
        /// <summary>Editor key/gesture mock (no real distance stream).</summary>
        EditorMock,
        /// <summary>Deterministic scripted replay (Windows runs).</summary>
        ScriptedReplay,
        DesktopMouse,
        ControllerDiagnostic,
    }
}
