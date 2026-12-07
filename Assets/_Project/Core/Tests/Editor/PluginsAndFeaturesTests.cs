using System;
using System.Collections.Generic;
using NUnit.Framework;
using PoOlympic.Editor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PoOlympic.Tests
{
    /// <summary>
    /// Verification suite for the 6-domain Plugins &amp; Features implementation:
    ///   - Rendering: StadiumLightingDirector, PhotoFinishRecorder, instanced Xray shader
    ///   - GPU/Compute: VerletClothRibbon (PhysX-free cloth + finish tape snap), WindFieldVisuals
    ///   - Physics/Biomechanics: BioLimitsRunner (exact biomech.py parity), LiveOddsEngine, ProceduralCourseKernel
    ///   - Audio: GranularContactSynth DSP, StadiumAcousticsController, CharacterVoiceSynth crowd chants
    ///   - AI/ML: LocalRivalryCommentator &amp; AiCommentator OpenAI/local-LLM parser
    ///   - Data/Asset Pipelines: CoursePcgAsset MJCF export, CoursePcgBuilder (PhysX-free), TelemetryExporter
    /// </summary>
    public class PluginsAndFeaturesTests
    {
        [Test]
        public void StadiumLightingDirectorResolvesMoodsAndPalettes()
        {
            Assert.AreEqual(StadiumLightingDirector.LightingMood.CeremonyDim,
                StadiumLightingDirector.ResolveMood(BoardPhase.Result, ceremonyActive: true, wetWeather: true, tensionLevel: 0.9f));
            Assert.AreEqual(StadiumLightingDirector.LightingMood.OvercastRain,
                StadiumLightingDirector.ResolveMood(BoardPhase.Live, ceremonyActive: false, wetWeather: true, tensionLevel: 0.4f));
            Assert.AreEqual(StadiumLightingDirector.LightingMood.NightFloodlight,
                StadiumLightingDirector.ResolveMood(BoardPhase.Live, ceremonyActive: false, wetWeather: false, tensionLevel: 0.9f));
            Assert.AreEqual(StadiumLightingDirector.LightingMood.DayClear,
                StadiumLightingDirector.ResolveMood(BoardPhase.Live, ceremonyActive: false, wetWeather: false, tensionLevel: 0.2f));

            var (_, _, _, ambDay) = StadiumLightingDirector.MoodPalette(StadiumLightingDirector.LightingMood.DayClear);
            var (_, _, _, ambCer) = StadiumLightingDirector.MoodPalette(StadiumLightingDirector.LightingMood.CeremonyDim);
            Assert.Greater(ambDay, ambCer);
        }

        [Test]
        public void PhotoFinishRecorderWritesSlicesWithoutError()
        {
            var go = new GameObject("pf_test");
            try
            {
                var pf = go.AddComponent<PhotoFinishRecorder>();
                pf.stripWidth = 64;
                pf.stripHeight = 32;
                pf.AllocateStrip();
                Assert.IsNotNull(pf.StripTexture);
                for (int i = 0; i < 12; i++)
                    pf.RecordSlice(new[] { 0.5f - i * 0.08f, 0.7f - i * 0.08f, 1.2f }, markFinishLine: i == 6);
                Assert.IsTrue(pf.HasCapture);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void VerletClothRibbonSimulatesSnapsAndHasZeroPhysX()
        {
            var go = new GameObject("cloth_test");
            try
            {
                var cloth = go.AddComponent<VerletClothRibbon>();
                cloth.mode = VerletClothRibbon.RibbonMode.FinishTape;
                cloth.segmentsX = 12;
                cloth.segmentsY = 2;
                cloth.length = 8f;
                cloth.InitializeGrid();

                Assert.Greater(cloth.ParticleCount, 0);
                Assert.IsFalse(cloth.Snapped);

                // Step with wind and verify finite positions
                cloth.StepSimulation(0.016f, new Vector3(4f, 0f, 1f));
                var midBefore = cloth.GetParticleWorldPosition(6);
                Assert.IsTrue(float.IsFinite(midBefore.x) && float.IsFinite(midBefore.y) && float.IsFinite(midBefore.z));

                // Intersect center particle with an athlete torso sphere -> should snap cleanly
                cloth.PushAndMaybeSnap(midBefore, 0.4f, 0.16f);
                Assert.IsTrue(cloth.Snapped);
                Assert.Greater(cloth.SnapColumn, 0);

                // Verify PhysXGuard forbids zero components on this object
                Assert.IsNull(go.GetComponent<Collider>());
                Assert.IsNull(go.GetComponent<Rigidbody>());
                Assert.IsNull(go.GetComponent<Cloth>());
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void BioLimitsRunnerMatchesPythonBiomechFormulas()
        {
            // Python biomech.py: fatigue_step(0.0, 0.25, 1.0) -> (0.25/0.25)^2 / 10.0 = 0.1
            Assert.AreEqual(0.1, BioLimitsRunner.FatigueStep(0.0, 0.25, 1.0), 1e-9);
            // Recovery at rest: level = 0.6, effort = 0, dt = 3.0 -> 0.6 - 3 * (0.6 / 30) = 0.54
            Assert.AreEqual(0.54, BioLimitsRunner.FatigueStep(0.6, 0.0, 3.0), 1e-9);

            // Hill torque-speed curve: concentric drops to 0 at w_max; eccentric retains full fatigue scale
            var (lo, hi) = BioLimitsRunner.ForceScale(level: 0.5, qd: 11.0, wMax: 22.0, hill: true, fatigue: true);
            // fatigue scale = 1 - 0.4 * 0.5 = 0.8; qd > 0 -> hi *= (1 - 11/22) = 0.4, lo stays 0.8
            Assert.AreEqual(0.8, lo, 1e-9);
            Assert.AreEqual(0.4, hi, 1e-9);

            // Group mapping
            Assert.AreEqual(0, BioLimitsRunner.GroupOf("abdomen_y"));
            Assert.AreEqual(3, BioLimitsRunner.GroupOf("hip_y_l"));
            Assert.AreEqual(4, BioLimitsRunner.GroupOf("knee_r"));
            Assert.AreEqual(5, BioLimitsRunner.GroupOf("ankle_y_l"));
        }

        [Test]
        public void LiveOddsEngineProbabilitiesNormalizeAndFavorLeader()
        {
            var signals = new List<LiveOddsEngine.LaneSignal>
            {
                new("MATT", progress: 0.90f, confidence: 0.95f, fatigue: 0.15f, elo: 1050f, eliminated: false),
                new("KIM",  progress: 0.45f, confidence: 0.80f, fatigue: 0.40f, elo: 1000f, eliminated: false),
                new("ZOMBIE", progress: 0.10f, confidence: 0.0f, fatigue: 0.90f, elo: 950f, eliminated: true),
            };
            var probs = new float[3];
            LiveOddsEngine.ComputeProbabilities(signals, probs);

            Assert.AreEqual(1f, probs[0] + probs[1] + probs[2], 1e-5f);
            Assert.Greater(probs[0], probs[1]);
            Assert.AreEqual(0f, probs[2], 1e-6f);
        }

        [Test]
        public void ProceduralCourseKernelAndPcgAssetAreDeterministicAndPhysXFree()
        {
            var h1 = ProceduralCourseKernel.GenerateRubbleHeightfield(16, 32, seed: 77, roughness: 0.9f);
            var h2 = ProceduralCourseKernel.GenerateRubbleHeightfield(16, 32, seed: 77, roughness: 0.9f);
            Assert.AreEqual(h1.Length, h2.Length);
            for (int i = 0; i < h1.Length; i++)
            {
                Assert.AreEqual(h1[i], h2[i], 1e-6f);
                Assert.GreaterOrEqual(h1[i], 0f);
                Assert.LessOrEqual(h1[i], 1f);
            }
            // Start apron is flat (column 0 == 0)
            Assert.AreEqual(0f, h1[0], 1e-6f);

            var asset = ScriptableObject.CreateInstance<CoursePcgAsset>();
            GameObject preview = null;
            try
            {
                asset.courseKind = ProceduralCourseKernel.CourseKind.LowHurdles;
                asset.obstacleCount = 5;
                string xml = asset.EmitMjcfObstaclesXml();
                StringAssert.Contains("hurdle_00", xml);
                StringAssert.Contains("hurdle_04", xml);

                preview = CoursePcgBuilder.BuildPreviewInActiveScene(asset);
                Assert.IsNotNull(preview);
                Assert.AreEqual(0, preview.GetComponentsInChildren<Collider>(true).Length, "PCG preview must remain 100% PhysX-free");
            }
            finally
            {
                if (preview != null) UnityEngine.Object.DestroyImmediate(preview);
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void GranularSynthAcousticsAndCrowdChantsProduceValidAudio()
        {
            var go = new GameObject("audio_test");
            try
            {
                go.AddComponent<AudioSource>();
                var synth = go.AddComponent<GranularContactSynth>();
                synth.SetParameters(slideIntensity: 0.8f, Surface.Metal, windIntensity: 0.6f, fatigueIntensity: 0.3f, gain: 0.5f);
                var buf = new float[1024];
                synth.SynthesizeBlock(buf, channels: 2, sampleRate: 44100);
                float maxAbs = 0f;
                for (int i = 0; i < buf.Length; i++)
                {
                    Assert.IsTrue(float.IsFinite(buf[i]));
                    maxAbs = Mathf.Max(maxAbs, Mathf.Abs(buf[i]));
                }
                Assert.Greater(maxAbs, 0.001f);
                Assert.LessOrEqual(maxAbs, 1f);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }

            // Camera-adaptive stadium acoustics
            var (nearDecay, _, nearCut) = StadiumAcousticsController.ResolveAcoustics(4f, indoor: true, lowCeiling: false);
            var (farDecay, _, farCut) = StadiumAcousticsController.ResolveAcoustics(32f, indoor: true, lowCeiling: false);
            Assert.Greater(farDecay, nearDecay);
            Assert.Less(farCut, nearCut);

            // Procedural crowd chant
            var chant = CharacterVoiceSynth.SynthesizeCrowdChantSamples("GRANDMA", repeats: 2);
            Assert.Greater(chant.Length, 1000);
            float peak = 0f;
            for (int i = 0; i < chant.Length; i++) peak = Mathf.Max(peak, Mathf.Abs(chant[i]));
            Assert.Greater(peak, 0.05f);
            Assert.LessOrEqual(peak, 1f);
        }

        [Test]
        public void LocalRivalryCommentatorTracksRivalriesAndRewritesOffline()
        {
            LocalRivalryCommentator.ClearAll();
            try
            {
                LocalRivalryCommentator.RecordResult("TEST_A", "TEST_B");
                LocalRivalryCommentator.RecordResult("TEST_A", "TEST_B");
                LocalRivalryCommentator.RecordResult("TEST_A", "TEST_C");
                var (gw, mw) = LocalRivalryCommentator.GetHeadToHead("TEST_A", "TEST_B");
                Assert.AreEqual(2, gw);
                Assert.AreEqual(0, mw);
                var (stAgent, stCount) = LocalRivalryCommentator.CurrentStreak();
                Assert.AreEqual("TEST_A", stAgent);
                Assert.AreEqual(3, stCount);

                string line = LocalRivalryCommentator.Rewrite("TEST_A takes Event 1!", leader: "TEST_A", challenger: "TEST_B", leaderFatigue: 0.2f, isWin: true);
                StringAssert.Contains("3 straight", line);
                Assert.LessOrEqual(line.Length, LocalRivalryCommentator.MaxLineChars);

                Assert.AreEqual("KIM rockets away!",
                    AiCommentator.ParseOpenAi("{\"choices\":[{\"message\":{\"content\":\"\\\"KIM rockets\\naway!\\\"\"}}]}"));
            }
            finally { LocalRivalryCommentator.ClearAll(); }
        }

        [Test]
        public void TelemetryExporterBookmarksPeakTensionAndEmitsJsonl()
        {
            var go = new GameObject("telemetry_test");
            try
            {
                var exp = go.AddComponent<TelemetryExporter>();
                exp.BeginHeat("Event_Test");
                exp.RecordSample(1.0f, 0.35f, 3.2f, 0.1f, 0, 0.45f, "MATT");
                exp.RecordSample(2.5f, 0.92f, 4.1f, 0.4f, 2, 0.68f, "KIM");
                exp.RecordSample(4.0f, 0.40f, 3.5f, 0.5f, 2, 0.80f, "KIM");

                Assert.AreEqual(3, exp.SampleCount);
                Assert.AreEqual(2.5f, exp.BestHighlight.peakTimeSeconds, 1e-4f);
                Assert.AreEqual("KIM", exp.BestHighlight.featuredAthlete);

                string jsonl = exp.BuildJsonl();
                var lines = jsonl.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                Assert.AreEqual(4, lines.Length, "1 highlight header + 3 samples");
                StringAssert.Contains("\"featuredAthlete\":\"KIM\"", lines[0]);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void HighlightClipExporterWritesPhotoFinishCardTelemetryAndReplayMeta()
        {
            var go = new GameObject("highlight_export_test");
            string tmpDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PoOlympicHighlightTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                var pf = go.AddComponent<PhotoFinishRecorder>();
                pf.stripWidth = 64;
                pf.stripHeight = 32;
                pf.AllocateStrip();
                for (int i = 0; i < 12; i++)
                    pf.RecordSlice(new[] { 0.4f - i * 0.06f, 0.5f - i * 0.06f }, markFinishLine: i == 6);

                var exp = go.AddComponent<TelemetryExporter>();
                exp.BeginHeat("Event_LowHurdleDash");
                exp.RecordSample(1.2f, 0.88f, 4.4f, 0.3f, 0, 0.72f, "KIM");

                var replay = new InstantReplay();
                var res = HighlightClipExporter.ExportHighlight(
                    "LOW HURDLE DASH", "Event 20", 1, "K1", "7.42 s", pf, exp, replay, tmpDir);

                Assert.IsTrue(res.SavedToDisk);
                Assert.IsTrue(System.IO.File.Exists(System.IO.Path.Combine(res.OutputFolder, "highlight_card.json")));
                Assert.IsTrue(System.IO.File.Exists(System.IO.Path.Combine(res.OutputFolder, "photo_finish.png")));
                Assert.IsTrue(System.IO.File.Exists(System.IO.Path.Combine(res.OutputFolder, "telemetry.jsonl")));
                Assert.IsTrue(System.IO.File.Exists(System.IO.Path.Combine(res.OutputFolder, "replay_meta.json")));
                StringAssert.Contains("\"hasPhotoFinishPng\": true", res.CardJson);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                if (System.IO.Directory.Exists(tmpDir)) System.IO.Directory.Delete(tmpDir, true);
            }
        }
    }
}
