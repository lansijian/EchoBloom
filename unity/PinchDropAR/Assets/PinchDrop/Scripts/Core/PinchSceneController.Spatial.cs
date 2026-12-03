using UnityEngine;
using UnityEngine.Rendering;

namespace PinchDrop
{
    public partial class PinchSceneController
    {
        public bool usePalmToStage = true;
        public SpatialRevealMode PlacementMode { get; private set; } = SpatialRevealMode.SpatialReveal;
        public string PlacementSceneId => m_StageSceneId ?? ActiveVariantId();
        public float PlacementProgress { get; private set; }
        public bool HasStage { get; private set; }
        public SpatialStage Stage => m_Stage;
        public Transform PlacementRenderer => m_RevealRenderer ? m_RevealRenderer.transform : null;
        internal bool ConfigurationReady => m_SceneConfigurationReady;
        internal int PlacementPointCount => m_RevealRenderer && m_RevealRenderer.m_Asset ? m_RevealRenderer.m_Asset.splatCount : 0;
        internal bool UsesAxisFixture => m_UseAxisFixture;

        const float ParticleFlightLimit = 0.22f;
        ParticleSystem.Particle[] m_GatherWorldParticles;
        bool m_ReleaseQueued, m_HasReleasePose;
        float m_ReleaseWait;
        Pose m_ReleaseHead;
        SpatialStage m_Stage;
        Vector3 m_RootPosition, m_RootScale, m_RendererScale;
        Quaternion m_RootRotation, m_RendererRotation;
        float m_StageRadius, m_FoldRadius;
        Vector3 m_FoldLocal;
        Vector3 m_FoldPalm;
        bool m_HasAuthoredPose;
        bool m_UseAxisFixture;
        string m_StageSceneId;

        void InitSpatialParticles()
        {
            if (!gatherParticles) return;
            var main = gatherParticles.main;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.gravityModifier = 0f;
            var force = gatherParticles.forceOverLifetime; force.enabled = false;
            var velocity = gatherParticles.velocityOverLifetime; velocity.enabled = false;
            var velocityLimit = gatherParticles.limitVelocityOverLifetime; velocityLimit.enabled = false;
            var noise = gatherParticles.noise; noise.enabled = false;
            m_GatherWorldParticles = new ParticleSystem.Particle[main.maxParticles];
        }

        bool QueueSpatialRelease(Vector3 palm)
        {
            if (!usePalmToStage || !splatScene || !Application.isPlaying) return false;
            if (m_ReleaseQueued) return true;
            var view = Camera.main;
            if (!view || !SpatialStage.Finite(palm) ||
                view.transform.InverseTransformPoint(palm).z <= view.nearClipPlane + 0.045f)
            {
                Debug.LogWarning("[PinchFSM] spatial release cancelled: palm is outside the near-side staging range");
                Toast("warn_hand_position");
                SetPhase(PinchPhase.ShowPhoto);
                return true;
            }
            var camera = view.transform;
            _anchor = palm;
            m_ReleaseHead = new Pose(camera.position, camera.rotation);
            m_HasReleasePose = true;
            m_ReleaseQueued = true;
            m_ReleaseWait = ParticleFlightLimit + 0.03f;
            string orientation = "unavailable";
            if (m_Input && m_Input.NativeFrameFresh && m_Input.Right.Source == PinchSource.RokidSDK)
            {
                try
                {
                    var pose = Rokid.UXR.Interaction.GesEventInput.Instance.GetHandPose(Rokid.UXR.Interaction.HandType.RightHand);
                    if (PinchInputState.ValidNativePose(pose)) orientation = pose.rotation.ToString("F4");
                }
                catch (System.Exception ex) { Debug.LogWarning($"[PinchFSM] release orientation unavailable: {ex.GetType().Name}"); }
            }
            Debug.Log($"[PinchFSM] spatial release head={camera.position:F4}/{camera.rotation:F4} palm={palm:F4}/{orientation} t={Time.realtimeSinceStartup:F3}");
            return true;
        }

        void SteerPhotoParticles()
        {
            if (m_GatherWorldParticles == null || !gatherParticles) return;
            int count = gatherParticles.GetParticles(m_GatherWorldParticles);
            for (int i = 0; i < count; ++i)
            {
                var particle = m_GatherWorldParticles[i];
                if (!m_GatherArrived && (particle.position - _anchor).sqrMagnitude < 0.0025f)
                    m_GatherArrived = true;
                particle.velocity = SpatialStage.ArrivalVelocity(particle.position, _anchor, particle.remainingLifetime);
                m_GatherWorldParticles[i] = particle;
            }
            gatherParticles.SetParticles(m_GatherWorldParticles, count);
        }

        void RestoreStage()
        {
            ClearExplore();
            if (m_HasAuthoredPose && splatScene)
            {
                var root = splatScene.transform;
                root.SetPositionAndRotation(m_RootPosition, m_RootRotation);
                root.localScale = m_RootScale;
                if (PlacementRenderer) PlacementRenderer.localScale = m_RendererScale;
            }
            m_HasAuthoredPose = m_HasReleasePose = m_ReleaseQueued = HasStage = false;
            m_StageSceneId = null;
            PlacementProgress = 0f;
        }

        internal void SetPlacementMode(SpatialRevealMode mode, bool axisFixture = false)
        {
            PlacementMode = mode;
            m_UseAxisFixture = axisFixture;
            var cam = Camera.main;
            if (mode == SpatialRevealMode.RawAsset || mode == SpatialRevealMode.CalibratedAsset ||
                mode == SpatialRevealMode.FrontStaging)
            {
                if (!cam) return;
                m_ReleaseHead = new Pose(cam.transform.position, cam.transform.rotation);
                m_HasReleasePose = true;
                _anchor = cam.transform.position;
                SetPhase(PinchPhase.Reveal);
            }
        }

        internal static bool ParseSpatialMode(string name, out SpatialRevealMode mode)
        {
            mode = name switch
            {
                "spatial-raw" => SpatialRevealMode.RawAsset,
                "spatial-calibrated" => SpatialRevealMode.CalibratedAsset,
                "spatial-front" => SpatialRevealMode.FrontStaging,
                "spatial-axes" or "spatial-orient" => SpatialRevealMode.FrontStaging,
                "spatial-palm" => SpatialRevealMode.PalmToStage,
                _ => SpatialRevealMode.SpatialReveal
            };
            return name == "spatial-raw" || name == "spatial-calibrated" || name == "spatial-front" ||
                   name == "spatial-axes" || name == "spatial-orient" || name == "spatial-palm" || name == "spatial-reveal";
        }

        internal void ShowOrientationCandidate(int candidate)
        {
            if (!HasStage || DeviceDiagnostics.CurrentMode != "spatial-orient") return;
            Vector3 axis = candidate == 1 ? Vector3.right : candidate == 2 ? Vector3.up : Vector3.forward;
            Quaternion correction = candidate >= 1 && candidate <= 3 ? Quaternion.AngleAxis(180f, axis) : Quaternion.identity;
            Vector3 scale = m_RendererScale;
            scale.z *= m_Stage.DepthSign * (candidate == 4 ? -1f : 1f);
            PlacementRenderer.localScale = scale;
            ApplyStage(m_Stage.Center, m_Stage.Scale, m_Stage.Rotation * correction);
            GaussianSplatting.Runtime.GaussianSplatRenderer.ForceLegacyEyeFlip = candidate == 5;
            SplatSceneLoader.TryGetStaging(PlacementSceneId ?? "", out var profile);
            Debug.Log($"[PinchFSM] orientation candidate={candidate} scene={PlacementSceneId} hash={profile?.assetHash} " +
                      $"rotation={PlacementRenderer.rotation:F4} det={PlacementRenderer.localToWorldMatrix.determinant:F7} " +
                      $"authoredConfig={profile?.orientationEvidence}");
        }

#if UNITY_EDITOR
        internal void PrepareSpatialCapture(SpatialRevealMode mode, Pose head, Vector3 palm, bool fixture = false)
        {
            SetPhase(PinchPhase.ShowPhoto);
            PlacementMode = mode;
            m_UseAxisFixture = fixture;
            m_HasReleasePose = true;
            m_ReleaseHead = head;
            _anchor = palm;
            SetPhase(PinchPhase.Reveal);
        }

        internal void SetSpatialCapturePhase(PinchPhase phase) => SetPhase(phase);
#endif

        bool PrepareStage()
        {
            if (!usePalmToStage || !m_HasReleasePose || !PlacementRenderer || !Camera.main ||
                !m_RevealRenderer.m_Asset || !splatScene) return false;
            var renderer = PlacementRenderer;
            var root = splatScene.transform;
            m_RootPosition = root.position;
            m_RootRotation = root.rotation;
            m_RootScale = root.localScale;
            m_RendererScale = renderer.localScale;
            m_RendererRotation = Quaternion.Inverse(root.rotation) * renderer.rotation;
            m_HasAuthoredPose = true;
            m_StageSceneId = ActiveVariantId();
            if (PlacementMode == SpatialRevealMode.RawAsset)
            {
                m_RevealRenderer.ClearRevealEffect();
                PlacementProgress = 1f;
                SetPhase(PinchPhase.Shown);
                return true;
            }
            SplatSceneLoader.TryGetStaging(PlacementSceneId ?? "", out var profile);
            if (m_UseAxisFixture)
            {
                var sample = Resources.Load<GaussianSplatting.Runtime.GaussianSplatAsset>("EchoBloomTiny");
                if (!sample) return false;
                m_RevealRenderer.m_Asset = sample;
                profile = new SplatSceneLoader.SceneStaging {
                    id = "axis-fixture", assetHash = "EchoBloomTiny", center = new float[3],
                    extent = new[] { 0.25f, 0.25f, 0.12f }, uniformScale = 1f, targetDistance = 1.4f,
                    assetToUnityRotation = new[] { 0f, 0f, 0f, 1f }, flipDepth = true,
                    splatCount = sample.splatCount, radius = 0.3f, p95 = 0.32f
                };
            }
            if (profile == null || (profile.splatCount > 0 && profile.splatCount != PlacementPointCount) ||
                (!string.IsNullOrEmpty(profile.importedDataHash) &&
                 profile.importedDataHash != m_RevealRenderer.m_Asset.dataHash.ToString()) ||
                renderer.parent != root || root.parent ||
                Mathf.Abs(m_RendererScale.x - m_RendererScale.y) > 0.001f ||
                Mathf.Abs(m_RendererScale.x - m_RendererScale.z) > 0.001f || m_RendererScale.x <= 0f)
            {
                Debug.LogWarning("[PinchFSM] spatial placement unavailable: profile/count or authored root/renderer chain");
                m_HasAuthoredPose = false;
                return false;
            }
            var cam = Camera.main;
            float tangX = Mathf.Tan(20f * Mathf.Deg2Rad), tangY = Mathf.Tan(11.5f * Mathf.Deg2Rad);
            if (cam.stereoEnabled)
            {
                FitProjection(cam.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left), ref tangX, ref tangY);
                FitProjection(cam.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right), ref tangX, ref tangY);
            }
            if (!SpatialStage.TryCreate(m_ReleaseHead, _anchor, profile, cam.nearClipPlane, tangX, tangY, out m_Stage))
            {
                m_HasAuthoredPose = false;
                Debug.LogWarning("[PinchFSM] spatial placement profile or head pose rejected");
                return false;
            }
            HasStage = true;
            var max = m_RevealRenderer.m_Asset.boundsMax;
            var min = m_RevealRenderer.m_Asset.boundsMin;
            m_StageRadius = FarthestBound(m_Stage.LocalSeed, min, max);
            m_RevealDurationThisTime = Mathf.Max(revealDuration, 0.4f);
            Vector3 authoredCenter = renderer.TransformPoint(m_Stage.LocalCenter);
            renderer.localScale = new Vector3(m_RendererScale.x, m_RendererScale.y, m_RendererScale.z * m_Stage.DepthSign);
            if (PlacementMode == SpatialRevealMode.CalibratedAsset)
            {
                // Isolate asset basis and scale at the authored content location.
                var rotation = new Quaternion(profile.assetToUnityRotation[0], profile.assetToUnityRotation[1],
                    profile.assetToUnityRotation[2], profile.assetToUnityRotation[3]).normalized;
                ApplyStage(authoredCenter, m_Stage.Scale, rotation);
                m_RevealRenderer.ClearRevealEffect();
                PlacementProgress = 1f;
                SetPhase(PinchPhase.Shown);
            }
            else if (PlacementMode == SpatialRevealMode.FrontStaging)
            {
                ApplyStage(m_Stage.Center, m_Stage.Scale, m_Stage.Rotation);
                m_RevealRenderer.ClearRevealEffect();
                PlacementProgress = 1f;
                SetPhase(PinchPhase.Shown);
            }
            else
            {
                StepSpatialReveal(0f);
            }
            Debug.Log($"[PinchFSM] spatial mode={PlacementMode} scene={PlacementSceneId} hash={profile.assetHash} " +
                      $"palm={m_Stage.Palm:F4} local={m_Stage.LocalCenter:F4} seed={m_Stage.LocalSeed:F4} center={m_Stage.Center:F4} " +
                      $"forward={m_Stage.Forward:F4} scale={m_Stage.Scale:F4} distance={m_Stage.Distance:F3} " +
                      $"p90={profile.radius:F3} p95={profile.p95:F3} parity={m_Stage.DepthSign} points={PlacementPointCount} " +
                      $"assetRotation={m_Stage.Rotation:F4} worldFromAsset={m_Stage.WorldFromAsset.ToString("F4").Replace('\n', ' ')} " +
                      $"renderedCenter={renderer.TransformPoint(m_Stage.LocalCenter):F4}");
            return true;
        }

        static void FitProjection(Matrix4x4 p, ref float x, ref float y)
        {
            float px = (1f - Mathf.Abs(p.m02)) / Mathf.Abs(p.m00);
            float py = (1f - Mathf.Abs(p.m12)) / Mathf.Abs(p.m11);
            if (px > 0.03f) x = Mathf.Min(x, px * 0.93f);
            if (py > 0.03f) y = Mathf.Min(y, py * 0.93f);
        }

        void ApplyStage(Vector3 center, float scale, Quaternion rotation)
        {
            var root = splatScene.transform;
            root.rotation = rotation * Quaternion.Inverse(m_RendererRotation);
            root.localScale = Vector3.one * (scale / m_RendererScale.x);
            root.position += center - PlacementRenderer.TransformPoint(m_Stage.LocalCenter);
        }

        internal void StepSpatialReveal(float fraction)
        {
            PlacementProgress = Mathf.Clamp01(fraction);
            m_Stage.Sample(PlacementProgress, out var center, out var scale);
            ApplyStage(center, scale, m_Stage.Rotation);
            if (useSpatialReveal && PlacementMode == SpatialRevealMode.SpatialReveal && fraction < 1f)
            {
                float t = Mathf.Lerp(0.28f, 1f, Mathf.SmoothStep(0f, 1f, PlacementProgress));
                float edge = Mathf.Max(0.035f, m_StageRadius * scale * 0.08f);
                // The shader lerps from effect center to source using gain. One preserves centers
                // and sorting; the existing shader still feathers alpha and covariance uniformly.
                m_RevealRenderer.SetRevealEffect(PlacementRenderer.TransformPoint(m_Stage.LocalSeed),
                    Mathf.Lerp(-edge, m_StageRadius * scale + 1.5f * edge, t), 1, edge, 1f, revealNoiseScale);
            }
            else m_RevealRenderer.ClearRevealEffect();
        }

        void BeginSpatialFold()
        {
            if (!HasStage) return;
            Debug.Log($"[PinchFSM] spatial fold scene={PlacementSceneId} nextPhoto={ActiveVariantId()}");
            m_FoldPalm = _anchor;
            m_FoldLocal = PlacementRenderer.InverseTransformPoint(_anchor);
            if (SplatSceneLoader.TryGetStaging(PlacementSceneId ?? "", out var profile) && profile.extent?.Length == 3)
            {
                Vector3 delta = m_FoldLocal - m_Stage.LocalCenter;
                float ratio = Mathf.Max(1f, Mathf.Abs(delta.x) / profile.extent[0],
                    Mathf.Abs(delta.y) / profile.extent[1], Mathf.Abs(delta.z) / profile.extent[2]);
                m_FoldLocal = m_Stage.LocalCenter + delta / ratio;
            }
            m_FoldRadius = FarthestBound(m_FoldLocal, m_RevealRenderer.m_Asset.boundsMin, m_RevealRenderer.m_Asset.boundsMax)
                * Mathf.Abs(PlacementRenderer.lossyScale.x);
        }

        internal void StepSpatialFold(float fraction)
        {
            PlacementProgress = Mathf.Clamp01(fraction);
            if (!useSpatialReveal || PlacementMode != SpatialRevealMode.SpatialReveal)
            {
                m_Stage.Sample(1f - PlacementProgress, out _, out var scale);
                var center = Vector3.LerpUnclamped(m_Stage.Center, m_FoldPalm, SpatialStage.Ease(PlacementProgress));
                ApplyStage(center, scale, m_Stage.Rotation);
                return;
            }
            float edge = Mathf.Max(0.045f, m_FoldRadius * 0.13f);
            m_RevealRenderer.SetRevealEffect(PlacementRenderer.TransformPoint(m_FoldLocal),
                (m_FoldRadius + edge * 1.5f) * SpatialStage.Ease(PlacementProgress), 2, edge, 1f, revealNoiseScale);
        }

        static float FarthestBound(Vector3 seed, Vector3 min, Vector3 max)
        {
            var a = min - seed;
            var b = max - seed;
            return new Vector3(Mathf.Max(Mathf.Abs(a.x), Mathf.Abs(b.x)),
                Mathf.Max(Mathf.Abs(a.y), Mathf.Abs(b.y)), Mathf.Max(Mathf.Abs(a.z), Mathf.Abs(b.z))).magnitude;
        }
    }
}
