using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoOlympic.Tests
{
    /// <summary>Targeted EditMode tests covering PoOlympics Top 20 enhancements (#01-#20).</summary>
    public class Top20EnhancementsTests
    {
        [Test]
        public void CloudAiPolicy_DefaultsToAzureAndFallsBackToGoogleOnlyOnGap()
        {
            var policy = new AzureCloudAiPolicy();
            Assert.AreEqual("Azure", policy.SelectEndpoint(true, true));
            Assert.AreEqual("Google", policy.SelectEndpoint(false, true));
            Assert.AreEqual("Google", policy.SelectEndpoint(true, false));
        }

        [Test]
        public void UiAndFiveAiArchetypes_01To10_BehaveDeterministically()
        {
            var policy = new AzureCloudAiPolicy();

            // #01 Event deck GPU-composited motion
            var sel = EventDeckMotion.Evaluate(2, 2, 1f);
            Assert.Greater(sel.Scale, 1f);
            Assert.AreEqual(1f, sel.Opacity, 1e-4f);

            // #02 Pooled 8-lane micro-leaderboard ticker
            var slots = MicroLeaderboardTicker.ComputeSlots(new[] { 2f, 9f, 5f, 1f, 6f, 3f, 8f, 4f }, 30f);
            Assert.AreEqual(1, slots[1].Rank);
            Assert.AreEqual(0f, slots[1].TranslateYPx, 1e-4f);

            // #03 AI Rule-based logic alert pill
            Assert.IsFalse(TelemetryRuleEvaluator.Evaluate(0.85f, 0.85f, 0.4f, 0f, true).Expanded);
            var fault = TelemetryRuleEvaluator.Evaluate(0.3f, 0.85f, 0.96f, 2.5f, false);
            Assert.IsTrue(fault.Expanded);
            Assert.AreEqual(RuleAlertSeverity.Fault, fault.Severity);

            // #04 Safe-area drawer transform
            Assert.AreEqual(0f, SafeAreaDrawerMotion.ComputeTranslateX(true, 1f, 320f), 1e-4f);

            // #05 AI Priority-scored broadcast spotlight
            var spot = BroadcastPriorityScorer.Score(new[]
            {
                new LanePriorityInput(0, 3.8f, 0f, 0f, 0.2f),
                new LanePriorityInput(4, 0.1f, 34f, 0.85f, 0.92f),
            });
            Assert.AreEqual(4, spot.FocusLane);
            Assert.Greater(spot.Tension01, 0.5f);

            // #06 Biomechanical radar metrics
            var radar = BioRadarMetrics.Compute(0.92f, 0.28f, 4.2f, 1100f);
            Assert.AreEqual(0.72f, radar.TorqueHeadroom01, 1e-4f);

            // #07 AI Path/goal planning (slope <= 8 deg)
            var path = LookaheadTrajectoryPlanner.Plan("Event_AlpineRamp", Vector3.zero, 0f, 6);
            Assert.AreEqual(6, path.Length);
            Assert.LessOrEqual(path[0].SlopeDeg, LookaheadTrajectoryPlanner.MaxRampSlopeDeg);

            // #08 AI Lightweight memory (250-match ring buffer)
            var mem = new RivalryMemoryRing();
            for (int i = 0; i < 260; i++)
                mem.Record(new MatchMemoryEntry("Event_LowHurdleDash", "KIM", "MATT", 12f, i % 5 == 0));
            Assert.AreEqual(RivalryMemoryRing.Capacity, mem.Count);
            StringAssert.Contains("Azure", mem.BuildAzureRecapPrompt(policy));

            // #09 Sparkline ring buffer & scrubber clamp
            var spark = new DiagRingSparkline();
            spark.Push(1.2f);
            spark.Push(2.8f);
            Assert.AreEqual(2f, spark.Average(), 1e-4f);
            Assert.AreEqual(1f, DiagRingSparkline.ClampScrubber01(4.2f), 1e-4f);

            // #10 AI Background ML/RL shadow-eval (local ONNX brains only)
            var shadow = new ShadowBrainEvalCoordinator();
            Assert.IsTrue(shadow.StageCandidate("kim_v2", "Assets/_Project/RL_Models/Brains/kim_v2.onnx", true, 12.5f, 10));
            Assert.IsTrue(shadow.TryHotSwap());
            StringAssert.Contains("AzureAppInsights", shadow.BuildTelemetryJson(policy));
        }

        [Test]
        public void ShadersVfxAndAudio_11To20_StayWithinBudgetAndPhysXFree()
        {
            var policy = new AzureCloudAiPolicy();

            // #11 Glass refraction budget
            Assert.IsTrue(new GlassRefractionBudget().IsWithinBudget(0.5f));

            // #12 Fluid advection surface
            var fluid = new FluidAdvectionSurface();
            fluid.InjectFootImpulse(0.5f, 0.5f, 450f);
            fluid.Step(0.016f);
            Assert.Greater(fluid.MaxAbsHeight, 0f);

            // #13 Volumetric smoke particle sim
            var smoke = new SmokePlumeSim();
            smoke.EmitBurst(Vector3.zero, 40);
            smoke.Step(0.02f, Vector3.right);
            Assert.Greater(smoke.ActiveCount, 0);
            Assert.LessOrEqual(smoke.ActiveCount, SmokePlumeSim.MaxParticles);

            // #14 PhysX-free softbody sandpit indent
            Assert.IsFalse(SandpitSoftbodyIndent.UsesPhysX);
            var sand = new SandpitSoftbodyIndent();
            sand.StampFoot(0.5f, 0.5f, 600f);
            Assert.Greater(sand.GetDepth(8, 8), 0f);

            // #15 Torque-heat shader packer
            var t = new float[28];
            var rim = new float[28];
            t[5] = 0.95f;
            TorqueHeatRimPacker.Pack(t, rim, out float haze);
            Assert.Greater(rim[5], 0.8f);
            Assert.Greater(haze, 0.7f);

            // #16 Stadium weather LUT
            var rain = StadiumWeatherLut.Build("Event_LowHurdleDash", WeatherPreset.Rain);
            Assert.Less(rain.TrackRoughness, 0.35f);
            Assert.Greater(rain.HurdleInstances, 0);

            // #17-#20 Procedural & reactive audio
            Assert.Greater(GranularContactCue.Compute(500f, 1.5f, Surface.Metal).GrainRateHz, 20f);
            var mascot = MascotVocalRoute.Resolve("MATT", 0.85f, policy);
            Assert.AreEqual(AnimalVoiceSynth.Species.LionStag, mascot.Species);
            Assert.AreEqual("Azure", mascot.CloudTtsRoute);
            Assert.Greater(AeroDopplerCue.Compute(6f, 2f, 8f).DopplerRatio, 1f);
            Assert.Greater(CrowdAcousticsCue.Compute(0.9f, 25f, WeatherPreset.Rain).RoarGain, 0.5f);
        }

        [Test]
        public void LiveWiring_GameSettings_LiveHub_And_BroadcastHudElements()
        {
            // GameSettings Weather / Quality cycling + Changed event
            var origW = GameSettings.Weather;
            var origQ = GameSettings.Quality;
            int fired = 0;
            void OnChanged() => fired++;
            GameSettings.Changed += OnChanged;
            try
            {
                GameSettings.Weather = WeatherPreset.Clear;
                GameSettings.NextWeather();
                Assert.AreEqual(WeatherPreset.GoldenHour, GameSettings.Weather);
                GameSettings.Quality = QualityTier.Mobile;
                GameSettings.NextQuality();
                Assert.AreEqual(QualityTier.UrpBalanced, GameSettings.Quality);
                Assert.GreaterOrEqual(fired, 4);
            }
            finally
            {
                GameSettings.Changed -= OnChanged;
                GameSettings.Weather = origW;
                GameSettings.Quality = origQ;
            }

            // PoOlympicLiveHub reset & live simulation state
            PoOlympicLiveHub.Reset();
            PoOlympicLiveHub.SimSparkline.Push(2.5f);
            PoOlympicLiveHub.Rivalries.Record(new MatchMemoryEntry("E01", "MATT", "KIM", 5f, false));
            PoOlympicLiveHub.Fluid.InjectFootImpulse(0.5f, 0.5f, 400f);
            PoOlympicLiveHub.Fluid.Step(0.016f);
            Assert.AreEqual(1, PoOlympicLiveHub.SimSparkline.Count);
            Assert.AreEqual(1, PoOlympicLiveHub.Rivalries.Count);
            Assert.Greater(PoOlympicLiveHub.Fluid.MaxAbsHeight, 0f);

            // BroadcastHud.Build() attaches live .po-alert-pill and .po-tension-rail elements
            var go = new GameObject("TestHud", typeof(UnityEngine.UIElements.UIDocument), typeof(BroadcastHud));
            try
            {
                var doc = go.GetComponent<UnityEngine.UIElements.UIDocument>();
                var hud = go.GetComponent<BroadcastHud>();
                hud.Build();
                Assert.IsNotNull(doc.rootVisualElement.Q(className: "po-alert-pill"));
                Assert.IsNotNull(doc.rootVisualElement.Q(className: "po-tension-rail"));
                Assert.IsNotNull(doc.rootVisualElement.Q(className: "po-tension-fill"));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
