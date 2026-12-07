using System;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEngine;

namespace PoOlympic.Tests
{
    /// <summary>
    /// Verification suite for the 20-item AI, Autonomy &amp; RL Systems implementation across all 5 categories:
    ///   1. Rule-Based Logic (KinematicSafetyShield, EventJudgeRules, CommentaryFirewall)
    ///   2. Priority Scoring / Utility AI (BroadcastUtilityScorer)
    ///   3. Path &amp; Goal Planning (TrajectoryPlannerLite)
    ///   4. Lightweight Memory (InstantReplay fp16, AthleteMemoryPod 64-byte POD)
    ///   5. Background ML / Azure-First &amp; Google-Secondary Cloud Intelligence (AiCommentator)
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
        public void EventJudgeRulesEmitsTransitionOnlyBitmaskEvents()
        {
            var judge = new EventJudgeRules(8);
            int fired = 0;
            judge.OnLaneTransition += (_, _, _) => fired++;

            // No-op evaluation does not fire
            Assert.IsFalse(judge.EvaluateLane(0, fallen: false, driftDq: false, standDq: false, finished: false, photoCrossed: false));
            Assert.AreEqual(0, fired);

            // Fall fires once; repeating same state does not re-fire
            Assert.IsTrue(judge.EvaluateLane(0, fallen: true, driftDq: false, standDq: false, finished: false, photoCrossed: false));
            Assert.IsFalse(judge.EvaluateLane(0, fallen: true, driftDq: false, standDq: false, finished: false, photoCrossed: false));
            Assert.AreEqual(1, fired);

            // Elimination clears Active bit
            Assert.IsTrue(judge.EvaluateLane(1, fallen: false, driftDq: true, standDq: false, finished: false, photoCrossed: false));
            Assert.AreEqual(7, judge.ActiveCount());
        }

        [Test]
        public void CommentaryFirewallCachesAndEnforcesDramaAndTokenBudget()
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
        public void BroadcastUtilityScorerRanksCameraTacticsCriticBudgetAndTopK()
        {
            Span<BroadcastUtilityScorer.CameraCandidate> cams = stackalloc BroadcastUtilityScorer.CameraCandidate[]
            {
                new(0, rankScore01: 1.0f, danger01: 0.1f, criticDrop: 0.0f, isCurrentTarget: false, eliminated: false),
                new(1, rankScore01: 0.7f, danger01: 0.95f, criticDrop: 0.4f, isCurrentTarget: false, eliminated: false),
                new(2, rankScore01: 1.0f, danger01: 1.0f, criticDrop: 0.9f, isCurrentTarget: false, eliminated: true),
            };
            Assert.AreEqual(1, BroadcastUtilityScorer.SelectCameraTarget(cams), "High-danger active lane beats calm leader and eliminated lanes");

            var agg = BroadcastUtilityScorer.ScoreTactics(remainingFrac01: 0.1f, fatigue01: 0.1f, neighbourOverlap01: 0.8f, aggressive: true);
            var cons = BroadcastUtilityScorer.ScoreTactics(remainingFrac01: 0.8f, fatigue01: 0.9f, neighbourOverlap01: 0.8f, aggressive: false);
            Assert.Greater(agg.SpeedScale, cons.SpeedScale);
            Assert.IsTrue(agg.Surging);

            Assert.AreEqual(1, BroadcastUtilityScorer.ComputeCriticStride(false, false, lastConfidence: 0.25f));
            Assert.AreEqual(2, BroadcastUtilityScorer.ComputeCriticStride(true, false, lastConfidence: 0.90f));
            Assert.AreEqual(10, BroadcastUtilityScorer.ComputeCriticStride(false, false, lastConfidence: 0.92f));

            Span<BroadcastUtilityScorer.SalienceCue> cues = stackalloc BroadcastUtilityScorer.SalienceCue[]
            {
                new(10, 0.2f), new(20, 0.95f), new(30, 0.6f), new(40, 0.85f),
            };
            Span<int> top2 = stackalloc int[2];
            int count = BroadcastUtilityScorer.SelectTopK(cues, top2);
            Assert.AreEqual(2, count);
            Assert.IsTrue((top2[0] == 20 && top2[1] == 40) || (top2[0] == 40 && top2[1] == 20));
        }

        [Test]
        public void TrajectoryPlannerLiteAvoidsObstaclesSeparatesPacksSequencesAndSamplesTerrain()
        {
            // #9 MPC-Lite: pole directly ahead at (1.5, 0) pushes yaw away from 0
            Span<TrajectoryPlannerLite.Obstacle2D> poles = stackalloc TrajectoryPlannerLite.Obstacle2D[]
            {
                new(1.5f, 0.0f, 0.25f),
            };
            var cmd = TrajectoryPlannerLite.PlanSlalomArc(0f, 0.05f, 0f, nominalSpeed: 2.0f, targetY: 0f, poles);
            Assert.Greater(Mathf.Abs(cmd.z), 0.1f, "MPC-Lite should steer around pole directly ahead");

            // #10 ORCA-Lite: two runners overlapping laterally get pushed apart
            Span<float> px = stackalloc float[] { 10f, 10.2f };
            Span<float> py = stackalloc float[] { 0.0f, 0.1f };
            Span<float> outY = stackalloc float[2];
            TrajectoryPlannerLite.ComputePackLateralOffsets(px, py, targetPackY: 0f, minSpacingY: 0.65f, axialWindowX: 1.5f, outY);
            Assert.Greater(outY[1] - outY[0], 0.35f);

            // #11 HTN-Lite: Resurrection Dash transitions cleanly
            var (stProne, _, _) = TrajectoryPlannerLite.SequenceLongJumpOrResurrection(false, 0.2f, 0.95f, 0f, 15f, true);
            var (stSprint, vxSprint, _) = TrajectoryPlannerLite.SequenceLongJumpOrResurrection(false, 0.92f, 0.95f, 2f, 15f, true);
            Assert.AreEqual(TrajectoryPlannerLite.EventStage.ProneStart, stProne);
            Assert.AreEqual(TrajectoryPlannerLite.EventStage.Sprinting, stSprint);
            Assert.Greater(vxSprint, 3f);

            // #12 O(1) Heightfield lookahead
            var hf = ProceduralCourseKernel.GenerateRubbleHeightfield(16, 32, seed: 42, roughness: 1f);
            Span<float> look = stackalloc float[6];
            TrajectoryPlannerLite.SampleHeightfieldLookahead(hf, 16, 32, 15f, 6f, 0.3f, 15f, 0f, 8f, 0f, 0f, look);
            for (int i = 0; i < 6; i++)
            {
                Assert.GreaterOrEqual(look[i], 0f);
                Assert.LessOrEqual(look[i], 0.301f);
            }
        }

        [Test]
        public void HalfPrecisionReplayAndAthleteMemoryPodStayCompact()
        {
            double[] vals = { -12.5, -0.7071, 0.0, 0.9549, 28.75 };
            foreach (double v in vals)
            {
                ushort h = InstantReplay.EncodeHalf(v);
                float dec = InstantReplay.DecodeHalf(h);
                Assert.AreEqual((float)v, dec, 0.02f);
            }

            Assert.AreEqual(64, Marshal.SizeOf<AthleteMemoryPod>(), "AthleteMemoryPod must remain cache-line packed (64 B)");
            var pod = new AthleteMemoryPod();
            pod.UpdateFrom(3.5f, 0.9f, 0.05f, 0.1f, new[] { 0.1, 0.2, 0.1, 0.7, 0.5, 0.4 }, 12f, -1f, 1u);
            Assert.AreEqual(0.7f, pod.PeakFatigue, 1e-5f);
            Assert.Greater(pod.SpeedEma, 0f);
        }

        [Test]
        public void AiCommentatorPrioritizesAzureThenGoogleGemini()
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
