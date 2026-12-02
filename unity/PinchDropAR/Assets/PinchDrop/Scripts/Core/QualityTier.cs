using System;
using UnityEngine;

namespace PinchDrop
{
    /// <summary>
    /// M7 (§13) quality tiers. Three levels, data-driven from one table, applied to the scene
    /// controller at Start:
    ///   High          desktop showcase - full particle budget, tightest sort cadence.
    ///   Balanced      the Rokid starting candidate - same core experience, ~half the particles,
    ///                 sort every 4th frame (the existing Adreno 650 budget).
    ///   Compatibility device-risk fallback - keeps the REAL gaussian space, the photo pick-up,
    ///                 the spatial reveal and the collapse (it must NOT degrade into a photo
    ///                 browser), but trims particle rate and displacement so weaker GPUs can
    ///                 hold the frame.
    /// Numbers are budgets, not measured performance: per §13 no frame-rate claim is made until
    /// a device session produces real profiling data.
    /// Selection: PINCH_QUALITY env ("high"/"balanced"/"compat") overrides; otherwise
    /// desktop=High, mobile=Balanced.
    /// </summary>
    public enum QualityTierLevel { High = 0, Balanced = 1, Compatibility = 2 }

    public struct QualityTierParams
    {
        public float gatherEmitRate;      // particles/second at full pinch
        public int emitBurst;             // initial burst on pinch
        public int sortNthFrame;          // splat sort cadence
        public bool spatialReveal;        // per-splat reveal (false NEVER in compat - see above)
        public float displacementGain;    // collapse amount during transitions
        public float nodeScale;           // memory node visual scale multiplier

        public float nodeScaleOrOne => nodeScale <= 0f ? 1f : nodeScale;
    }

    public static class QualityTier
    {
        public static readonly QualityTierParams[] Table =
        {
            // High
            new QualityTierParams { gatherEmitRate = 900f, emitBurst = 120, sortNthFrame = 2,
                                    spatialReveal = true, displacementGain = 0.45f, nodeScale = 1f },
            // Balanced
            new QualityTierParams { gatherEmitRate = 500f, emitBurst = 80, sortNthFrame = 4,
                                    spatialReveal = true, displacementGain = 0.45f, nodeScale = 1f },
            // Compatibility
            new QualityTierParams { gatherEmitRate = 250f, emitBurst = 40, sortNthFrame = 6,
                                    spatialReveal = true, displacementGain = 0.3f, nodeScale = 1.2f },
        };

        static QualityTierLevel? _override;

        /// <summary>Active tier. Env PINCH_QUALITY wins; otherwise desktop=High, mobile=Balanced.</summary>
        public static QualityTierLevel Current
        {
            get
            {
                if (_override.HasValue) return _override.Value;
                var env = Environment.GetEnvironmentVariable("PINCH_QUALITY");
                if (!string.IsNullOrEmpty(env))
                {
                    var e = env.Trim().ToLowerInvariant();
                    if (e == "high") return QualityTierLevel.High;
                    if (e == "balanced") return QualityTierLevel.Balanced;
                    if (e == "compat" || e == "compatibility") return QualityTierLevel.Compatibility;
                }
                return Application.isMobilePlatform ? QualityTierLevel.Balanced : QualityTierLevel.High;
            }
        }

        /// <summary>Test/ops hook to pin a tier explicitly.</summary>
        public static void SetOverride(QualityTierLevel? level) => _override = level;

        public static QualityTierParams ParamsFor(QualityTierLevel level) => Table[(int)level];

        public static string Name(QualityTierLevel level)
        {
            switch (level)
            {
                case QualityTierLevel.High: return "High";
                case QualityTierLevel.Balanced: return "Balanced";
                default: return "Compatibility";
            }
        }

        /// <summary>Apply the active tier to a controller (call from controller Start).</summary>
        public static void ApplyTo(PinchSceneController c)
        {
            var level = Current;
            var p = ParamsFor(level);
            if (c == null) return;
            c.gatherEmitRate = p.gatherEmitRate;
            c.gatherBurst = p.emitBurst;
            c.useSpatialReveal = p.spatialReveal; // stays true in every tier by design
            c.revealDisplacementGain = p.displacementGain;
            c.mobileSortNthFrame = p.sortNthFrame;
            if (c.splatSceneVariants != null)
                foreach (var v in c.splatSceneVariants)
                {
                    if (!v) continue;
                    foreach (var r in v.GetComponentsInChildren<GaussianSplatting.Runtime.GaussianSplatRenderer>(true))
                        r.m_SortNthFrame = p.sortNthFrame;
                }
            Debug.Log($"[QualityTier] {Name(level)}: emit={p.gatherEmitRate}/s burst={p.emitBurst} " +
                      $"sort={p.sortNthFrame} reveal={p.spatialReveal} gain={p.displacementGain}");
        }
    }
}
