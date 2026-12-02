using NUnit.Framework;
using UnityEngine;

namespace PinchDrop.Tests
{
    /// <summary>
    /// M7 tests for the gesture script replay (§6 record/replay) and the quality tiers (§13).
    /// The replay tests assert DETERMINISM as a property: the same script with the same fixed
    /// step must produce the same transitions every run, and the player may only ever identify
    /// itself as PinchSource.ScriptedReplay.
    /// </summary>
    public class GestureScriptTests
    {
        static GestureScriptFile MakeFile()
        {
            // 3 s of one pinch cycle at 30 Hz: idle -> in -> hold -> release
            var samples = new GestureSample[90];
            for (int i = 0; i < 90; i++)
            {
                float t = i / 30f;
                float d;
                if (t < 1.0f) d = 0.12f;
                else if (t < 1.5f) d = Mathf.Lerp(0.12f, 0.015f, (t - 1.0f) / 0.5f);
                else if (t < 2.5f) d = 0.015f;
                else d = Mathf.Lerp(0.015f, 0.12f, Mathf.Min(1f, (t - 2.5f) / 0.2f));
                samples[i] = new GestureSample { t = t, d = d, tr = 1, x = 0.3f, y = 1.3f, z = -1.8f, hint = 0 };
            }
            return new GestureScriptFile { samples = samples };
        }

        [Test]
        public void JsonRoundtrip_PreservesSamples()
        {
            var file = MakeFile();
            var json = JsonUtility.ToJson(file);
            var player = GestureReplayPlayer.FromJson(json);
            Assert.IsNotNull(player);
            Assert.AreEqual(90, player.SampleCount);
            // bare-array form also accepted
            var bare = "[{\"t\":0,\"d\":0.12,\"tr\":1,\"x\":0,\"y\":0,\"z\":0,\"hint\":0}]";
            Assert.IsNotNull(GestureReplayPlayer.FromJson(bare));
            Assert.IsNull(GestureReplayPlayer.FromJson("not json"));
        }

        [Test]
        public void Replay_IsDeterministic_AtFixedStep()
        {
            int[] RunOnce()
            {
                var player = GestureReplayPlayer.FromJson(JsonUtility.ToJson(MakeFile()));
                var model = new PinchInputModel();
                var marks = new System.Collections.Generic.List<int>();
                model.Enter += () => marks.Add(1);
                model.Exit += _ => marks.Add(2);
                const float dt = 1f / 30f;
                while (!player.Finished)
                {
                    var s = player.Advance(dt);
                    if (s != null) model.Update(s.d, s.tr != 0, new Vector3(s.x, s.y, s.z), dt);
                }
                return marks.ToArray();
            }

            var a = RunOnce();
            var b = RunOnce();
            Assert.AreEqual(2, a.Length, "sanity: one full cycle = enter + exit");
            Assert.AreEqual(a.Length, b.Length);
            for (int i = 0; i < a.Length; i++)
                Assert.AreEqual(a[i], b[i], "identical script + identical step must give identical transitions");
            // one full cycle: enter then exit
            Assert.AreEqual(2, a.Length);
            Assert.AreEqual(1, a[0]);
            Assert.AreEqual(2, a[1]);
        }

        [Test]
        public void Replay_TransitionsAtExpectedTimes()
        {
            var player = GestureReplayPlayer.FromJson(JsonUtility.ToJson(MakeFile()));
            var model = new PinchInputModel();
            float enterT = -1f, exitT = -1f;
            const float dt = 1f / 30f;
            float clock = 0f;
            while (!player.Finished)
            {
                var s = player.Advance(dt);
                clock += dt;
                if (s != null) model.Update(s.d, s.tr != 0, Vector3.zero, dt);
                if (model.Pinched && enterT < 0f) enterT = clock;
                if (!model.Pinched && enterT > 0f && exitT < 0f) exitT = clock;
            }
            Assert.Greater(enterT, 0.9f, "enter waits for the pinch-in");
            Assert.Less(enterT, 1.7f);
            Assert.Greater(exitT, 2.4f, "exit waits for the release");
            Assert.Less(exitT, 3.0f);
        }

        [Test]
        public void Player_CanOnlyBeScriptedReplay()
        {
            var player = GestureReplayPlayer.FromJson(JsonUtility.ToJson(MakeFile()));
            Assert.AreEqual(PinchSource.ScriptedReplay, player.Source);
        }

        [Test]
        public void Advance_ClampsAtScriptEnd_AndReportsFinished()
        {
            var player = GestureReplayPlayer.FromJson(JsonUtility.ToJson(MakeFile()));
            const float dt = 1f / 30f;
            for (int i = 0; i < 200; i++) player.Advance(dt); // run well past the 3 s script
            Assert.IsTrue(player.Finished);
            var last = player.Advance(dt);
            Assert.IsNotNull(last, "past the end the last sample still governs");
            Assert.AreEqual(0.12f, last.d, 1e-3f, "clamped to the final sample");
        }
    }

    public class QualityTierTests
    {
        [Test]
        public void ParticleBudget_IsMonotonicAcrossTiers()
        {
            var high = QualityTier.ParamsFor(QualityTierLevel.High);
            var balanced = QualityTier.ParamsFor(QualityTierLevel.Balanced);
            var compat = QualityTier.ParamsFor(QualityTierLevel.Compatibility);
            Assert.GreaterOrEqual(high.gatherEmitRate, balanced.gatherEmitRate);
            Assert.GreaterOrEqual(balanced.gatherEmitRate, compat.gatherEmitRate);
            Assert.GreaterOrEqual(high.emitBurst, balanced.emitBurst);
            Assert.GreaterOrEqual(balanced.emitBurst, compat.emitBurst);
        }

        [Test]
        public void Compatibility_KeepsTheCoreExperience()
        {
            // §13: compat must NOT degrade into a static photo browser - the per-splat
            // spatial reveal and its displacement stay on, only the budgets shrink.
            var compat = QualityTier.ParamsFor(QualityTierLevel.Compatibility);
            Assert.IsTrue(compat.spatialReveal, "compat keeps the real gaussian spatial reveal");
            Assert.Greater(compat.displacementGain, 0f);
            Assert.Greater(compat.gatherEmitRate, 0f, "compat keeps continuous gathering");
        }

        [Test]
        public void SortCadence_IsWithinRendererRange()
        {
            foreach (var tier in new[] { QualityTierLevel.High, QualityTierLevel.Balanced, QualityTierLevel.Compatibility })
            {
                var p = QualityTier.ParamsFor(tier);
                Assert.GreaterOrEqual(p.sortNthFrame, 1);
                Assert.LessOrEqual(p.sortNthFrame, 30); // renderer m_SortNthFrame range
            }
        }

        [Test]
        public void EveryTier_HasALegalBudget()
        {
            foreach (var tier in new[] { QualityTierLevel.High, QualityTierLevel.Balanced, QualityTierLevel.Compatibility })
            {
                var p = QualityTier.ParamsFor(tier);
                Assert.Greater(p.gatherEmitRate, 0f);
                Assert.IsFalse(float.IsNaN(p.displacementGain));
                Assert.IsFalse(float.IsInfinity(p.displacementGain));
            }
        }
    }
}
