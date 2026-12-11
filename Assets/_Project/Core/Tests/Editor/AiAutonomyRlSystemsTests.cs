using NUnit.Framework;

namespace PoOlympic.Tests
{
    /// <summary>
    /// Verification suite for the AI, Autonomy &amp; RL Systems:
    ///   1. Rule-Based Logic (KinematicSafetyShield, CommentaryFirewall)
    ///   2. Budgeted critic inference (BroadcastUtilityScorer)
    ///   3. Lightweight Memory (InstantReplay fp16)
    ///   4. Background ML / Azure-First &amp; Google-Secondary Cloud Intelligence (AiCommentator)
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

        /// <summary>Commentary firewall and AI provider order (one test: the EditMode suite is capped at 100).</summary>
        [Test]
        public void Commentary_FirewallBudgetsAndProviderOrder()
        {
            CommentaryFirewallCachesAndEnforcesDramaAndTokenBudget();
            AiCommentatorPrioritizesAzureThenGoogleGemini();
        }

        void CommentaryFirewallCachesAndEnforcesDramaAndTokenBudget()
        {
            var fw = new CommentaryFirewall(maxCacheEntries: 16, minDramaThreshold: 0.7f, tokenRefillSeconds: 10f, maxBurstTokens: 2);
            string key = CommentaryFirewall.BuildKey("Event_8", "KIM takes the lead");
            Assert.IsFalse(fw.TryGetCached(key, out _));
            fw.Store(key, "KIM surges ahead!");
            Assert.IsTrue(fw.TryGetCached(key, out string hit));
            Assert.AreEqual("KIM surges ahead!", hit);
            Assert.AreEqual(1, fw.CacheHits);

            // Low-drama call blocked by firewall
            Assert.IsFalse(fw.ShouldEscalateToCloud(1f, dramaScore: 0.3f));
            // Two high-drama bursts permitted, third throttled until token refills
            Assert.IsTrue(fw.ShouldEscalateToCloud(1f, dramaScore: 0.9f));
            Assert.IsTrue(fw.ShouldEscalateToCloud(2f, dramaScore: 0.9f));
            Assert.IsFalse(fw.ShouldEscalateToCloud(3f, dramaScore: 0.9f));
            Assert.IsTrue(fw.ShouldEscalateToCloud(15f, dramaScore: 0.9f));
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

        void AiCommentatorPrioritizesAzureThenGoogleGemini()
        {
            Assert.AreEqual(AiCommentator.CloudProvider.AzureProxy,
                AiCommentator.ResolveProvider(hasAzureProxy: true, hasAzureFoundry: true, hasGemini: true, hasLocalEdge: true));
            Assert.AreEqual(AiCommentator.CloudProvider.AzureFoundry,
                AiCommentator.ResolveProvider(hasAzureProxy: false, hasAzureFoundry: true, hasGemini: true, hasLocalEdge: true));
            Assert.AreEqual(AiCommentator.CloudProvider.GoogleGemini,
                AiCommentator.ResolveProvider(hasAzureProxy: false, hasAzureFoundry: false, hasGemini: true, hasLocalEdge: true));
            Assert.AreEqual(AiCommentator.CloudProvider.LocalEdgeLlm,
                AiCommentator.ResolveProvider(hasAzureProxy: false, hasAzureFoundry: false, hasGemini: false, hasLocalEdge: true));

            string azReq = AiCommentator.AzureBody("MATT wins!", "Event 1");
            StringAssert.Contains(AiCommentator.AzureDefaultModel, azReq);
            Assert.AreEqual("MATT rules the beam!",
                AiCommentator.ParseOpenAi("{\"choices\":[{\"message\":{\"content\":\"\\\"MATT rules\\nthe beam!\\\"\"}}]}"));

            string gemReq = AiCommentator.GeminiBody("KIM surges!", "Event 8");
            StringAssert.Contains("systemInstruction", gemReq);
            Assert.AreEqual("KIM flies down lane 3!",
                AiCommentator.ParseGemini("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"\\\"KIM flies\\ndown lane 3!\\\"\"}]}}]}"));
        }
    }
}
