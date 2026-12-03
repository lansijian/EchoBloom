using NUnit.Framework;
using UnityEngine;

namespace PinchDrop.Tests
{
    public class SpatialPlacementMathTests
    {
        internal static SplatSceneLoader.SceneStaging Profile(bool flip = false, float extent = 2f) =>
            new SplatSceneLoader.SceneStaging {
                center = new[] { -0.24f, 0.72f, -5.5f }, extent = new[] { extent, 1.5f, 4f },
                uniformScale = 0.32f, targetDistance = 1.35f, verticalOffset = -0.06f,
                assetToUnityRotation = new[] { 0f, 0f, 0f, 1f }, flipDepth = flip
            };

        internal static SpatialStage Build(Pose head, Vector3 palm, SplatSceneLoader.SceneStaging profile)
        {
            Assert.IsTrue(SpatialStage.TryCreate(head, palm, profile, 0.03f, 0.36f, 0.20f, out var stage));
            return stage;
        }

        [Test] public void CenterMapsAndMatricesInvert()
        {
            var stage = Build(new Pose(Vector3.one, Quaternion.Euler(18, 75, 0)), Vector3.one * 2, Profile(true));
            var matrix = stage.WorldFromAsset;
            Assert.That(Vector3.Distance(stage.Center, matrix.MultiplyPoint3x4(stage.LocalCenter)), Is.LessThan(1e-5f));
            Vector3 test = new Vector3(1, 2, -4);
            Assert.That(Vector3.Distance(test, matrix.inverse.MultiplyPoint3x4(matrix.MultiplyPoint3x4(test))), Is.LessThan(1e-4f));
        }

        [Test] public void HorizontalYawAndFrontClearance()
        {
            var a = Build(new Pose(Vector3.one, Quaternion.Euler(-40, 65, 0)), Vector3.one, Profile());
            var b = Build(new Pose(Vector3.one, Quaternion.Euler(40, 65, 0)), Vector3.one, Profile());
            Assert.That(Vector3.Angle(a.Forward, b.Forward), Is.LessThan(0.01f));
            Assert.That(Vector3.Dot(a.Center - Vector3.one, a.Forward), Is.GreaterThan(4 * a.Scale + 0.35f));
            Assert.That(SpatialStage.HorizontalForward(Quaternion.Euler(90, 65, 0)).sqrMagnitude, Is.GreaterThan(0.9f));
        }

        [Test] public void DifferentProfilesChangeFitAndNonFiniteRejected()
        {
            Assert.That(Build(Pose.identity, Vector3.one, Profile( false, 5f)).Scale,
                Is.LessThan(Build(Pose.identity, Vector3.one, Profile()).Scale));
            Assert.IsFalse(SpatialStage.TryCreate(Pose.identity, new Vector3(float.NaN,0,0), Profile(), 0.03f, .36f, .2f, out _));
        }
    }

    public class SpatialRevealMathTests
    {
        [Test] public void StartsAtPalmAndEndsAtStableStageWithMonotonicUniformScale()
        {
            var palm = new Vector3(.1f, .1f, .4f);
            var stage = SpatialPlacementMathTests.Build(Pose.identity, palm, SpatialPlacementMathTests.Profile(true));
            stage.Sample(0, out var start, out var previous);
            Assert.That(start, Is.EqualTo(palm));
            for (int i = 1; i <= 100; i++)
            {
                stage.Sample(i / 100f, out var center, out var scale);
                Assert.That(scale, Is.GreaterThanOrEqualTo(previous - 1e-6f));
                Assert.That(scale, Is.GreaterThan(0f));
                Assert.IsTrue(SpatialStage.Finite(center));
                Assert.That(Mathf.Abs(stage.Matrix(center, scale).determinant), Is.GreaterThan(0f));
                previous = scale;
            }
            stage.Sample(1, out var end, out var finalScale);
            Assert.That(Vector3.Distance(stage.Center, end), Is.LessThan(1e-5f));
            Assert.That(finalScale, Is.EqualTo(stage.Scale).Within(1e-6f));
        }

        [Test] public void SingleParticleArrivalIsInWorldMetres()
        {
            var start = new Vector3(2, -1, 3); var target = new Vector3(-1, 0.2f, 0.4f);
            const float seconds = .2f;
            var result = start + SpatialStage.ArrivalVelocity(start, target, seconds) * seconds;
            Assert.That(Vector3.Distance(result, target), Is.LessThan(1e-5f));
        }
    }

    public class CoordinateFrameTests
    {
        [Test] public void RubParityPreservesRightAndUpAndConvertsDepthExactlyOnce()
        {
            var stage = SpatialPlacementMathTests.Build(Pose.identity, Vector3.one, SpatialPlacementMathTests.Profile(true));
            Matrix4x4 matrix = stage.WorldFromAsset;
            Assert.That(Vector3.Dot(matrix.MultiplyVector(Vector3.right).normalized, Vector3.right), Is.GreaterThan(.999f));
            Assert.That(Vector3.Dot(matrix.MultiplyVector(Vector3.up).normalized, Vector3.up), Is.GreaterThan(.999f));
            Assert.That(Vector3.Dot(matrix.MultiplyVector(Vector3.back).normalized, Vector3.forward), Is.GreaterThan(.999f));
            Assert.That(matrix.MultiplyVector(Vector3.right).magnitude,
                Is.EqualTo(matrix.MultiplyVector(Vector3.forward).magnitude).Within(1e-5f));
            Assert.That(matrix.determinant, Is.LessThan(0f));
        }

        [Test] public void ExploreBoundedZoomPreservesDepthAndRejectsAHeadInsideFrontPlane()
        {
            var stage = SpatialPlacementMathTests.Build(Pose.identity, Vector3.forward, SpatialPlacementMathTests.Profile(true));
            var bounds = new Bounds(stage.LocalCenter + new Vector3(0f, 0f, 0.35f), new Vector3(3f, 2f, 7f));
            const float zoom = 0.44f;
            Assert.IsTrue(stage.TryExplore(bounds, zoom, 1.1f, 0.05f, Vector3.zero, out var center));
            var world = stage.Matrix(center, zoom);
            Assert.That(Vector3.Dot(center, stage.Forward) - stage.FrontExtent(bounds) * zoom, Is.EqualTo(1.1f).Within(1e-5f));
            Assert.That(world.MultiplyVector(Vector3.up), Is.EqualTo(Vector3.up * zoom));
            Assert.That(world.MultiplyVector(Vector3.back), Is.EqualTo(Vector3.forward * zoom));
            var headTooNear = stage.Center - stage.Forward * stage.FrontExtent(bounds) * stage.Scale;
            Assert.IsFalse(stage.TryExplore(bounds, zoom, 1.1f, 0.05f, headTooNear, out _));
        }
    }
}
