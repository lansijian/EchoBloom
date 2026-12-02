using System;
using UnityEngine;

namespace PinchDrop
{
    /// <summary>
    /// M7 gesture script: a deterministic, time-keyed pinch stream (per §6 record/replay).
    /// The PLAYER is pure and fixed-step capable so EditMode tests can replay a script and get
    /// bit-identical transitions regardless of frame pacing. A replay can only ever present
    /// itself as PinchSource.ScriptedReplay - the player has no way to forge the SDK source.
    /// JSON shape (JsonUtility): {"samples":[{"t","d","tr","x","y","z","hint"}]}
    /// </summary>
    [Serializable]
    public class GestureSample
    {
        public float t;      // seconds from script start
        public float d;      // pinch distance (metres; -1 = "no data")
        public int tr;       // 1 = tracked
        public float x, y, z;
        public int hint;     // PinchInputModel.GestureHint
    }

    [Serializable]
    public class GestureScriptFile { public GestureSample[] samples; }

    public class GestureReplayPlayer
    {
        GestureSample[] _samples;
        float _clock;
        int _cursor;
        bool _finished;

        public PinchSource Source => PinchSource.ScriptedReplay;
        public bool Finished => _finished;
        public int SampleCount => _samples?.Length ?? 0;

        public static GestureReplayPlayer FromJson(string json)
        {
            var trimmed = json?.Trim();
            if (string.IsNullOrEmpty(trimmed)) return null;
            // accept a bare array too
            if (trimmed.StartsWith("["))
                trimmed = "{\"samples\":" + trimmed + "}";
            GestureScriptFile file;
            try
            {
                // JsonUtility THROWS on unparseable input ("not json") - a replay must treat
                // that as "no script", not as a crash (tested: JsonRoundtrip_PreservesSamples).
                file = JsonUtility.FromJson<GestureScriptFile>(trimmed);
            }
            catch (ArgumentException)
            {
                return null;
            }
            if (file?.samples == null || file.samples.Length == 0) return null;
            return new GestureReplayPlayer { _samples = file.samples };
        }

        public void Reset()
        {
            _clock = 0f;
            _cursor = 0;
            _finished = false;
        }

        /// <summary>
        /// Advance the replay clock and return the sample that governs this moment, plus the
        /// exact dt the caller should feed the model. Fixed-step: the clock moves exactly by dt,
        /// so a fixed-timestep caller gets deterministic transitions.
        /// </summary>
        public GestureSample Advance(float dt)
        {
            if (_samples == null || _samples.Length == 0) { _finished = true; return null; }
            _clock += Mathf.Max(dt, 0f);
            while (_cursor + 1 < _samples.Length && _samples[_cursor + 1].t <= _clock)
                _cursor++;
            if (_cursor >= _samples.Length - 1 && _clock >= _samples[_samples.Length - 1].t)
                _finished = true;
            return _samples[_cursor];
        }

        /// <summary>
        /// Total script duration (last sample time); 0 when empty.
        /// </summary>
        public float Duration => (_samples != null && _samples.Length > 0) ? _samples[_samples.Length - 1].t : 0f;
    }
}
