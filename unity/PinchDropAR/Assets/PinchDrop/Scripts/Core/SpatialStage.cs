using System;
using UnityEngine;

namespace PinchDrop
{
    public enum SpatialRevealMode { SpatialReveal, RawAsset, CalibratedAsset, FrontStaging, PalmToStage }

    // The input contract is Unity world metres. All asset-space vectors refer to the original UGS data.
    public readonly struct SpatialStage
    {
        public readonly Vector3 Palm, Center, LocalCenter, LocalSeed, Forward;
        public readonly Quaternion Rotation;
        public readonly float Scale, SeedScale, Distance, DepthSign;

        SpatialStage(Vector3 palm, Vector3 center, Vector3 local, Vector3 seed, Vector3 forward,
            Quaternion rotation, float scale, float distance, float depthSign)
        {
            Palm = palm; Center = center; LocalCenter = local; LocalSeed = seed; Forward = forward;
            Rotation = rotation; Scale = scale; Distance = distance; DepthSign = depthSign;
            // Start small, even for a large or deep asset. Units are world metres per asset unit.
            SeedScale = scale * 0.035f;
        }

        public Matrix4x4 Matrix(Vector3 center, float scale)
        {
            Vector3 basis = new Vector3(scale, scale, DepthSign * scale);
            return Matrix4x4.TRS(center, Rotation, basis) * Matrix4x4.Translate(-LocalCenter);
        }

        public Matrix4x4 WorldFromAsset => Matrix(Center, Scale);

        public void Sample(float fraction, out Vector3 center, out float scale)
        {
            float t = Ease(fraction);
            center = Vector3.LerpUnclamped(Palm, Center, t);
            scale = Mathf.LerpUnclamped(SeedScale, Scale, t);
        }

        public static float Ease(float fraction)
        {
            if (!Finite(fraction)) return 0f;
            float t = Mathf.Clamp01(fraction);
            return t * t * t * (10f - 15f * t + 6f * t * t);
        }

        public static Vector3 HorizontalForward(Quaternion head)
        {
            var flat = Vector3.ProjectOnPlane(head * Vector3.forward, Vector3.up);
            if (flat.sqrMagnitude < 1e-6f)
                flat = Vector3.Cross(head * Vector3.right, Vector3.up);
            return flat.normalized;
        }

        public static bool TryCreate(Pose head, Vector3 palm, SplatSceneLoader.SceneStaging profile,
            float near, float horizontalHalfTangent, float verticalHalfTangent, out SpatialStage stage)
        {
            stage = default;
            if (profile == null || !Finite(head.position) || !Finite(palm) || !Finite(head.rotation) ||
                !Finite(near) || near <= 0f || !Finite(horizontalHalfTangent) || !Finite(verticalHalfTangent) ||
                horizontalHalfTangent <= 0f || verticalHalfTangent <= 0f ||
                !TryVector(profile.center, out var local) || !TryVector(profile.extent, out var extent) ||
                extent.x <= 0f || extent.y <= 0f || extent.z <= 0f || !Finite(profile.uniformScale) ||
                profile.uniformScale <= 0f || !Finite(profile.targetDistance) || profile.targetDistance <= 0f ||
                !Finite(profile.verticalOffset)) return false;
            var assetRotation = profile.assetToUnityRotation;
            if (assetRotation == null || assetRotation.Length != 4) return false;
            var basis = new Quaternion(assetRotation[0], assetRotation[1], assetRotation[2], assetRotation[3]);
            if (!Finite(basis)) return false;
            float sign = profile.flipDepth ? -1f : 1f;
            var forward = HorizontalForward(head.rotation.normalized);
            if (forward.sqrMagnitude < 0.5f) return false;
            var rotation = Quaternion.LookRotation(forward, Vector3.up) * basis.normalized;
            var ax = basis.normalized * new Vector3(extent.x, 0, 0);
            var ay = basis.normalized * new Vector3(0, extent.y, 0);
            var az = basis.normalized * new Vector3(0, 0, extent.z * sign);
            extent = Abs(ax) + Abs(ay) + Abs(az);
            float scale = Mathf.Min(profile.uniformScale, 0.56f / extent.x, 0.31f / extent.y, 0.66f / extent.z);
            float fit = Mathf.Max(extent.x * scale / horizontalHalfTangent,
                (extent.y * scale + Mathf.Abs(profile.verticalOffset)) / verticalHalfTangent);
            float distance = Mathf.Max(profile.targetDistance, extent.z * scale + Mathf.Max(near + 0.35f, fit));
            var center = head.position + forward * distance + Vector3.up * profile.verticalOffset;
            var inverse = Matrix4x4.TRS(center, rotation, new Vector3(scale, scale, scale * sign)).inverse;
            Vector3 originalExtents = new Vector3(profile.extent[0], profile.extent[1], profile.extent[2]);
            Vector3 offset = inverse.MultiplyPoint3x4(palm);
            // Pick a seed on the robust extent toward the palm. The same asset point drives the entire sweep.
            float reach = Mathf.Max(1f, Mathf.Abs(offset.x / originalExtents.x),
                Mathf.Abs(offset.y / originalExtents.y), Mathf.Abs(offset.z / originalExtents.z));
            stage = new SpatialStage(palm, center, local, local + offset / reach, forward, rotation, scale, distance, sign);
            return Finite(center) && Finite(stage.LocalSeed) && Finite(distance);
        }

        public static Vector3 ArrivalVelocity(Vector3 start, Vector3 target, float seconds) =>
            (target - start) / Mathf.Max(seconds, 0.001f);

        public float FrontExtent(Bounds bounds)
        {
            // Project the entire authored AABB onto the horizontal stage forward,
            // including the reflected depth axis. This is a support plane, not a wall.
            Vector3 axis = Quaternion.Inverse(Rotation) * Forward;
            axis.z *= DepthSign;
            return Mathf.Max(0f, Vector3.Dot(Abs(axis), bounds.extents) -
                Vector3.Dot(axis, bounds.center - LocalCenter));
        }

        public bool TryExplore(Bounds bounds, float scale, float frontDistance, float near,
            Vector3 head, out Vector3 center)
        {
            center = Center;
            if (!Finite(scale) || !Finite(frontDistance) || !Finite(near) || !Finite(head) ||
                scale <= Scale || frontDistance < 0.55f || near <= 0f) return false;
            float depth = FrontExtent(bounds);
            float previewFront = Vector3.Dot(Center - head, Forward) - depth * Scale;
            if (previewFront <= near + 0.3f) return false;
            // Lock the destination on the preview's axis. Approach at most to the
            // configured front distance, then grow behind that front support plane.
            center += Forward * (Mathf.Min(previewFront, Mathf.Max(frontDistance, near + 0.4f)) -
                previewFront + depth * (scale - Scale));
            return Finite(center);
        }

        public static bool Finite(Vector3 p) => Finite(p.x) && Finite(p.y) && Finite(p.z);
        static bool Finite(Quaternion q) => Finite(q.x) && Finite(q.y) && Finite(q.z) && Finite(q.w) &&
            Quaternion.Dot(q, q) > 1e-6f && Finite(Quaternion.Dot(q, q));
        static bool Finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);
        static Vector3 Abs(Vector3 p) => new Vector3(Mathf.Abs(p.x), Mathf.Abs(p.y), Mathf.Abs(p.z));
        static bool TryVector(float[] xs, out Vector3 p)
        {
            p = xs == null || xs.Length != 3 ? new Vector3(float.NaN, 0, 0) : new Vector3(xs[0], xs[1], xs[2]);
            return Finite(p);
        }
    }
}
