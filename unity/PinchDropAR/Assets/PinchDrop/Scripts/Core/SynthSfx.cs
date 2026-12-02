using UnityEngine;

namespace PinchDrop
{
    /// <summary>
    /// M7: tiny procedural SFX bank. All clips are synthesized at startup from plain maths -
    /// no external audio assets, so the whole sound layer is license-clean by construction and
    /// editable as code. One-shot clips are built once and reused (no per-play allocation).
    /// Spatial audio: on device the AudioListener rides the camera; the SDK's spatializer is
    /// NOT assumed here (capability unverified) - clips play on plain AudioSource channels,
    /// panned by Unity's default stereo logic. Device spatial-audio validation is deferred to
    /// the first headset session.
    /// </summary>
    public static class SynthSfx
    {
        const int SampleRate = 22050;

        /// <summary>Short pitched blip with an exponential decay envelope.</summary>
        public static AudioClip Blip(float f0, float f1, float dur, float vol)
        {
            int n = Mathf.CeilToInt(dur * SampleRate);
            var data = new float[n];
            float phase = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)n;
                float f = Mathf.Lerp(f0, f1, t);
                phase += 2f * Mathf.PI * f / SampleRate;
                float env = Mathf.Exp(-6f * t) * vol;
                // a touch of the second harmonic keeps it from sounding like a phone beep
                data[i] = (Mathf.Sin(phase) + 0.35f * Mathf.Sin(2f * phase)) * env;
            }
            return ToClip(data);
        }

        /// <summary>Filtered-noise swell: rising amplitude, lowpass opens across the clip.</summary>
        public static AudioClip Whoosh(float dur, float vol, bool rising = true)
        {
            int n = Mathf.CeilToInt(dur * SampleRate);
            var data = new float[n];
            var rng = new System.Random(1234); // deterministic, replay-safe
            float lp = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)n;
                float shape = rising ? t : 1f - t;
                float cutoff = 0.04f + 0.35f * shape; // simple one-pole coefficient
                lp += ((float)(rng.NextDouble() * 2.0 - 1.0) - lp) * cutoff;
                float env = Mathf.SmoothStep(0f, 1f, shape) * vol;
                data[i] = lp * env;
            }
            return ToClip(data);
        }

        /// <summary>Soft tick for phase acks (click-like, very quiet).</summary>
        public static AudioClip Tick(float vol)
        {
            return Blip(1600f, 1400f, 0.05f, vol);
        }

        static AudioClip ToClip(float[] data)
        {
            var clip = AudioClip.Create("synth", data.Length, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
