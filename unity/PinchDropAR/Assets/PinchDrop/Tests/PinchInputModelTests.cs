using NUnit.Framework;
using UnityEngine;

namespace PinchDrop.Tests
{
    /// <summary>
    /// M7 tests for PinchInputModel, the continuous pinch layer (hysteresis, strength,
    /// tracking loss, velocity). Like HumanEaseTests these assert PROPERTIES of the behaviour,
    /// not restated constants, and they exist because every threshold here is an unvalidated
    /// initial guess until the first Rokid calibration session - the tests must survive any
    /// recalibration that keeps the *behaviour* legal.
    /// </summary>
    public class PinchInputModelTests
    {
        static PinchInputModel NewModel()
        {
            var m = new PinchInputModel();
            return m;
        }

        static PinchInputModel.GestureHint NoHint => PinchInputModel.GestureHint.None;

        [Test]
        public void DiscreteIgnoresThresholdAndDeduplicatesEdges()
        {
            var m = NewModel();
            var discrete = PinchInputModel.EdgeMode.Discrete;
            for (int i = 0; i < 5; i++)
                m.Update(0.08f, true, Vector3.one, 0.02f, PinchInputModel.GestureHint.Pinch, discrete);
            Assert.That(m.EnterCount, Is.EqualTo(1));
            Assert.That(m.ExitCount, Is.Zero);
            for (int i = 0; i < 5; i++)
                m.Update(0.02f, true, Vector3.one, 0.02f, PinchInputModel.GestureHint.OpenPinch, discrete);
            Assert.That(m.ExitCount, Is.EqualTo(1));
            Assert.That(m.Pinched, Is.False);
        }

        [Test]
        public void DiscreteLossAndRecoveryRequireNewOpenThenPinch()
        {
            var m = NewModel();
            var discrete = PinchInputModel.EdgeMode.Discrete;
            m.Update(-1f, true, Vector3.one, 0.02f, PinchInputModel.GestureHint.Pinch, discrete);
            m.Update(-1f, false, Vector3.zero, m.lostTimeout + 0.01f, NoHint, discrete);
            Assert.That(m.ReleaseWasInterrupted, Is.True);
            m.Update(-1f, true, Vector3.one, 0.02f, PinchInputModel.GestureHint.Pinch, discrete);
            Assert.That(m.EnterCount, Is.EqualTo(1));
            m.Update(-1f, true, Vector3.one, 0.02f, PinchInputModel.GestureHint.OpenPinch, discrete);
            m.Update(-1f, true, Vector3.one, 0.02f, PinchInputModel.GestureHint.Pinch, discrete);
            Assert.That(m.EnterCount, Is.EqualTo(2));
            Assert.That(m.ReleaseWasInterrupted, Is.False);
        }

        [Test]
        public void DiscreteUntrackedAndZeroDistanceDoNotCreatePinch()
        {
            var m = NewModel();
            var discrete = PinchInputModel.EdgeMode.Discrete;
            m.Update(0f, false, Vector3.one, 0.02f, PinchInputModel.GestureHint.Pinch, discrete);
            m.Update(0f, true, Vector3.one, 0.02f, NoHint, discrete);
            Assert.That(m.EnterCount, Is.Zero);
            Assert.That(m.DistanceRaw, Is.EqualTo(-1f));
        }

        [TestCase(false, true, true, false)]
        [TestCase(true, false, true, false)]
        [TestCase(true, true, false, false)]
        [TestCase(true, true, true, true)]
        public void NativeStartRequiresXrPermissionAndSupportedModel(bool xr, bool permission, bool supported, bool expected)
        {
            var type = typeof(PinchInputState).Assembly.GetType("PinchDrop.NativeHandReadiness", true);
            var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            Assert.That(type.GetMethod("CanStart", flags).Invoke(null, new object[] { xr, permission, supported }), Is.EqualTo(expected));
        }

        [Test]
        public void NativePoseRejectsMissingOrNonFiniteCoordinates()
        {
            var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            var method = typeof(PinchInputState).GetMethod("ValidNativePose", flags);
            Assert.That(method.Invoke(null, new object[] { new Pose() }), Is.False);
            Assert.That(method.Invoke(null, new object[] { new Pose(new Vector3(float.NaN, 1f, 1f), Quaternion.identity) }), Is.False);
            Assert.That(method.Invoke(null, new object[] { new Pose(Vector3.one, Quaternion.identity) }), Is.True);
        }

        // ------------------------------------------------ hysteresis

        [Test]
        public void Pinch_DoesNotEngage_BeforeEnterThreshold()
        {
            var m = NewModel();
            Feed(m, 0.08f, 1f / 60f, 20);
            Assert.IsFalse(m.Pinched);
        }

        [Test]
        public void Pinch_Engages_AtOrBelowEnterDistance()
        {
            var m = NewModel();
            int enters = 0;
            m.Enter += () => enters++;
            Feed(m, m.enterDistance, 1f / 60f, 5);
            Assert.AreEqual(1, enters);
            Assert.IsTrue(m.Pinched);
        }

        [Test]
        public void Pinch_DoesNotRelease_BetweenEnterAndExitThresholds()
        {
            var m = NewModel();
            Feed(m, 0.02f, 1f / 60f, 5);              // engage
            Assert.IsTrue(m.Pinched);
            Feed(m, (m.enterDistance + m.exitDistance) * 0.5f, 1f / 60f, 30); // hover in band
            Assert.IsTrue(m.Pinched, "the whole point of hysteresis: mid-band must not release");
        }

        [Test]
        public void Pinch_Releases_AtOrBeyondExitDistance_AndCarriesVelocity()
        {
            var m = NewModel();
            Vector3 releaseVel = Vector3.zero;
            Feed(m, 0.02f, 1f / 60f, 5);
            m.Exit += v => releaseVel = v;
            // move the hand away fast: 0.3 m over the next second -> ~0.3 m/s outward
            float dt = 1f / 60f;
            for (int i = 0; i < 60; i++)
                m.Update(0.02f + 0.005f * i, true, new Vector3(0.005f * i, 0, 0), dt, NoHint);
            Assert.IsFalse(m.Pinched);
            Assert.Greater(releaseVel.x, 0.1f, "release velocity should carry hand motion");
        }

        [Test]
        public void Pinch_DoesNotFlap_WhenDistanceOscillatesAcrossEnterOnly()
        {
            var m = NewModel();
            int enters = 0, exits = 0;
            m.Enter += () => enters++;
            m.Exit += _ => exits++;
            float dt = 1f / 60f;
            for (int i = 0; i < 120; i++)
            {
                // oscillate inside the hysteresis band: cross enterDistance but never exitDistance
                float d = m.exitDistance * 0.7f + Mathf.Sin(i * 0.7f) * (m.exitDistance - m.enterDistance) * 0.5f;
                m.Update(Mathf.Max(d, 0.01f), true, Vector3.zero, dt, NoHint);
            }
            Assert.AreEqual(1, enters, "band oscillation must not re-enter");
            Assert.AreEqual(0, exits, "band oscillation must not exit");
        }

        // ------------------------------------------------ invalid data

        [Test]
        public void InvalidDistance_IsIgnored_ButTrackingStaysValid()
        {
            var m = NewModel();
            m.Update(float.NaN, true, Vector3.zero, 1f / 60f, NoHint);
            Assert.IsTrue(m.TrackingValid);
            Assert.AreEqual(0f, m.Strength, "NaN distance cannot produce strength");
            m.Update(-0.5f, true, Vector3.zero, 1f / 60f, NoHint);
            Assert.IsTrue(m.TrackingValid);
            m.Update(float.PositiveInfinity, true, Vector3.zero, 1f / 60f, NoHint);
            Assert.IsTrue(m.TrackingValid);
        }

        [Test]
        public void UninitialisedZeroDistance_NeverEngagesPinch()
        {
            // T7: GetPinchDistance returns 0 when the SDK is not initialised - 0 must be treated
            // as "no data", not as "fully pinched", or every headset start would insta-pinch.
            var m = NewModel();
            Feed(m, 0f, 1f / 60f, 60);
            Assert.IsFalse(m.Pinched);
        }

        // ------------------------------------------------ tracking loss

        [Test]
        public void TrackingLost_ReleasesSafely_AfterTimeout()
        {
            var m = NewModel();
            m.lostTimeout = 0.5f;
            int exits = 0;
            Vector3 exitVel = Vector3.one;
            Feed(m, 0.02f, 1f / 60f, 5);
            Assert.IsTrue(m.Pinched);
            m.Exit += v => { exits++; exitVel = v; };
            float dt = 1f / 60f;
            for (int i = 0; i < 40; i++) m.Update(0.02f, false, Vector3.zero, dt, NoHint);
            Assert.AreEqual(1, exits, "lost hand must force a safe release");
            Assert.AreEqual(Vector3.zero, exitVel, "a lost hand carries no momentum");
            Assert.IsFalse(m.Pinched);
            Assert.IsFalse(m.TrackingValid);
        }

        [Test]
        public void BriefTrackingLoss_DoesNotDropAnActivePinch()
        {
            var m = NewModel();
            m.lostTimeout = 0.5f;
            int exits = 0;
            m.Exit += _ => exits++;
            Feed(m, 0.02f, 1f / 60f, 5);
            float dt = 1f / 60f;
            for (int i = 0; i < 12; i++) m.Update(0.02f, false, Vector3.zero, dt, NoHint); // 0.2 s blackout
            for (int i = 0; i < 10; i++) m.Update(0.02f, true, Vector3.zero, dt, NoHint);  // hand back
            Assert.AreEqual(0, exits, "a brief blackout must not cancel an active pinch");
            Assert.IsTrue(m.Pinched);
        }

        // ------------------------------------------------ strength mapping

        [Test]
        public void Strength_MapsToEndpoints_AndIsMonotonic()
        {
            var m = NewModel();
            Assert.AreEqual(1f, m.StrengthFromDistance(m.strengthNear), 1e-5f);
            Assert.AreEqual(1f, m.StrengthFromDistance(0.005f), 1e-5f);
            Assert.AreEqual(0f, m.StrengthFromDistance(m.strengthFar), 1e-5f);
            float prev = -1f;
            bool first = true;
            for (float d = m.strengthNear; d <= m.strengthFar + 1e-3f; d += 0.002f)
            {
                float s = m.StrengthFromDistance(d);
                if (!first)
                    Assert.LessOrEqual(s, prev + 1e-5f, $"strength must not increase with distance at d={d}");
                first = false;
                prev = s;
            }
        }

        [Test]
        public void Strength_Converges_AfterSmoothing()
        {
            var m = NewModel();
            Feed(m, m.strengthNear, 1f / 60f, 120);
            Assert.Greater(m.Strength, 0.9f, "held at near distance, strength converges toward 1");
        }

        // ------------------------------------------------ gesture hint path (editor mock)

        [Test]
        public void MockHint_EntersAndExits_WhenDistanceStreamIsDead()
        {
            // GestureMockInEditor never writes pinchDistance (always 0 = "no data"); the discrete
            // gesture hint is what lets the editor mock still drive enter/exit.
            var m = NewModel();
            float dt = 1f / 60f;
            for (int i = 0; i < 5; i++) m.Update(0f, true, Vector3.zero, dt, PinchInputModel.GestureHint.Pinch);
            Assert.IsTrue(m.Pinched);
            for (int i = 0; i < 5; i++) m.Update(0f, true, Vector3.zero, dt, PinchInputModel.GestureHint.OpenPinch);
            Assert.IsFalse(m.Pinched);
        }

        [Test]
        public void MockHint_HeldPinch_SynthesizesFirmStrength()
        {
            // strength-driven visuals need a signal even when no distance stream exists
            var m = NewModel();
            float dt = 1f / 60f;
            for (int i = 0; i < 90; i++) m.Update(0f, true, Vector3.zero, dt, PinchInputModel.GestureHint.Pinch);
            Assert.Greater(m.Strength, 0.9f, "a held mock pinch ramps strength to a firm hold");
            for (int i = 0; i < 30; i++) m.Update(0f, true, Vector3.zero, dt, PinchInputModel.GestureHint.OpenPinch);
            Assert.Less(m.Strength, 0.3f, "strength decays once the hint releases");
        }

        [Test]
        public void HintCannotEngage_WhenRealDistanceIsFlowing()
        {
            // If a usable distance stream says "far", a Pinch hint must not force an engage -
            // otherwise a stale mock could fight real device data.
            var m = NewModel();
            for (int i = 0; i < 10; i++)
                m.Update(0.12f, true, Vector3.zero, 1f / 60f, PinchInputModel.GestureHint.Pinch);
            Assert.IsFalse(m.Pinched);
        }

        // ------------------------------------------------ velocity

        [Test]
        public void Velocity_ClampsToMax()
        {
            var m = NewModel();
            float dt = 1f / 60f;
            for (int i = 0; i < 30; i++)
                m.Update(0.05f, true, new Vector3(10f * i * dt, 0, 0), dt, NoHint); // 10 m/s hand
            Assert.LessOrEqual(m.Velocity.magnitude, m.maxVelocity + 1e-3f);
        }

        // ------------------------------------------------ helpers

        static void Feed(PinchInputModel m, float distance, float dt, int frames)
        {
            for (int i = 0; i < frames; i++)
                m.Update(distance, true, Vector3.zero, dt, NoHint);
        }
    }
}
