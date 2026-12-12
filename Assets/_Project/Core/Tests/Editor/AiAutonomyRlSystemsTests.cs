using NUnit.Framework;

namespace PoOlympic.Tests
{
    /// <summary>
    /// Verification suite for the AI, Autonomy &amp; RL Systems:
    ///   1. Rule-Based Logic (KinematicSafetyShield)
    ///   2. Budgeted critic inference (BroadcastUtilityScorer)
    ///   3. Lightweight Memory (InstantReplay fp16)
    /// </summary>
    public class AiAutonomyRlSystemsTests
    {
        [Test]
        public void KinematicSafetyShieldSanitizesClampsAndRateLimits()
        {
            var shield = new KinematicSafetyShield(maxDeltaPerTick: 0.25);
            double[] prev = { 0.0, 0.0, 0.0 };
            double[] def = { 0.1, 0.1, 0.1 };
            double[] lo = { -0.5, -0.5, -0.5 };
            double[] hi = { 0.5, 0.5, 0.5 };
            double[] ctrl = { double.NaN, 2.0, -0.9 };

            shield.Filter(ctrl, prev, def, lo, hi);

            Assert.AreEqual(0.0, ctrl[0], 1e-9, "NaN falls back to safe prevCtrl");
            Assert.AreEqual(0.25, ctrl[1], 1e-9, "Positive spike slew-limited to +0.25");
            Assert.AreEqual(-0.25, ctrl[2], 1e-9, "Negative spike slew-limited to -0.25");
            Assert.AreEqual(1, shield.NanSanitizedCount);
            Assert.AreEqual(2, shield.SlewLimitedCount);

            // Without slew limit, joint-range clamping still bounds outputs strictly
            shield.MaxDeltaPerTick = 0.0;
            ctrl[1] = 2.0;
            shield.Filter(ctrl, prev, def, lo, hi);
            Assert.AreEqual(0.5, ctrl[1], 1e-9);
            Assert.AreEqual(1, shield.ClampedCount);
        }

        [Test]
        public void BroadcastUtilityScorerBudgetsCriticInference()
        {
            Assert.AreEqual(1, BroadcastUtilityScorer.ComputeCriticStride(false, false, lastConfidence: 0.25f));
            Assert.AreEqual(2, BroadcastUtilityScorer.ComputeCriticStride(true, false, lastConfidence: 0.90f));
            Assert.AreEqual(10, BroadcastUtilityScorer.ComputeCriticStride(false, false, lastConfidence: 0.92f));
        }

        [Test]
        public void HalfPrecisionReplayStaysCompact()
        {
            double[] vals = { -12.5, -0.7071, 0.0, 0.9549, 28.75 };
            foreach (double v in vals)
            {
                ushort h = InstantReplay.EncodeHalf(v);
                float dec = InstantReplay.DecodeHalf(h);
                Assert.AreEqual((float)v, dec, 0.02f);
            }
        }
    }
}
