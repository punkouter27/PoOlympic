using NUnit.Framework;
using UnityEngine;

namespace PoOlympic.Tests
{
    /// <summary>
    /// Verification suite for the Plugins &amp; Features implementation:
    ///   - Rendering: StadiumLightingDirector, PhotoFinishRecorder
    ///   - Cloth: VerletClothRibbon (PhysX-free cloth + finish tape snap)
    ///   - Physics/Biomechanics: BioLimitsRunner (exact biomech.py parity)
    ///   - Audio: GranularContactSynth DSP, StadiumAcousticsController, CharacterVoiceSynth crowd chants
    /// </summary>
    public class PluginsAndFeaturesTests
    {
        [Test]
        public void StadiumLightingDirectorResolvesMoodsAndPalettes()
        {
            Assert.AreEqual(StadiumLightingDirector.LightingMood.CeremonyDim,
                StadiumLightingDirector.ResolveMood(BoardPhase.Result, ceremonyActive: true, tensionLevel: 0.9f));
            Assert.AreEqual(StadiumLightingDirector.LightingMood.NightFloodlight,
                StadiumLightingDirector.ResolveMood(BoardPhase.Live, ceremonyActive: false, tensionLevel: 0.9f));
            Assert.AreEqual(StadiumLightingDirector.LightingMood.DayClear,
                StadiumLightingDirector.ResolveMood(BoardPhase.Live, ceremonyActive: false, tensionLevel: 0.2f));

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

                // nobody within reach of the line in any column: no strip for the match card
                pf.ClearStrip();
                for (int i = 0; i < 12; i++) pf.RecordSlice(new[] { 2f, 2.2f, 1.9f }, markFinishLine: false);
                Assert.IsFalse(pf.HasCapture, "an empty strip is not a capture");
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void VerletClothRibbonSimulatesSnapsAndHasZeroPhysX()
        {
            var go = new GameObject("cloth_test");
            try
            {
                go.transform.position = new Vector3(0f, 1.05f, 0f);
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
        public void VerletClothRibbonSoftBodyHasSeparateNormalsAndCleanSnapGap()
        {
            var go = new GameObject("cloth_softbody_test");
            try
            {
                go.transform.position = new Vector3(0f, 1.05f, 0f);
                var cloth = go.AddComponent<VerletClothRibbon>();
                cloth.mode = VerletClothRibbon.RibbonMode.FinishTape;
                cloth.segmentsX = 20;
                cloth.segmentsY = 3;
                cloth.length = 8f;
                cloth.height = 0.22f;
                cloth.InitializeGrid();

                var mesh = cloth.RibbonMesh;
                Assert.IsNotNull(mesh);
                Assert.AreEqual(cloth.ParticleCount * 2, mesh.vertexCount, "Separate front/back vertices eliminate Z-fighting flicker");
                Assert.AreEqual(mesh.vertexCount, mesh.normals.Length);
                foreach (var n in mesh.normals)
                    Assert.Greater(n.magnitude, 0.99f, "Every vertex normal must be unit length (no degenerate normal flicker)");

                int trisBefore = mesh.triangles.Length;
                int midIdx = cloth.segmentsX / 2;
                var midPos = cloth.GetParticleWorldPosition(cloth.segmentsX + midIdx);
                cloth.PushAndMaybeSnap(midPos, 0.45f, 0.2025f);
                Assert.IsTrue(cloth.Snapped);
                cloth.StepSimulation(1f / 120f, Vector3.right * 1.5f);

                // Rebuild mesh via a clean re-step check: snapped column triangles removed & floor clamp respected
                Assert.IsNull(go.GetComponent<Collider>());
                Assert.IsNull(go.GetComponent<Rigidbody>());
                Assert.IsNull(go.GetComponent<Cloth>());
                // Force mesh update via private reflection is unnecessary if we check snapped triangles count after LateUpdate
                var updateMi = typeof(VerletClothRibbon).GetMethod("UpdateMesh",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                updateMi.Invoke(cloth, null);
                Assert.Less(mesh.triangles.Length, trisBefore, "Snapped column must drop triangles so halves separate cleanly");
                for (int i = 0; i < cloth.ParticleCount; i++)
                    Assert.GreaterOrEqual(cloth.GetParticleWorldPosition(i).y, cloth.floorY - 1e-4f);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void Biomech_BioLimitsMatchPython()
        {
            BioLimitsRunnerMatchesPythonBiomechFormulas();
        }

        void BioLimitsRunnerMatchesPythonBiomechFormulas()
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
        public void GranularSynthAcousticsAndCrowdChantsProduceValidAudio()
        {
            var go = new GameObject("audio_test");
            try
            {
                go.AddComponent<AudioSource>();
                var synth = go.AddComponent<GranularContactSynth>();
                synth.SetParameters(slideIntensity: 0.8f, Surface.Metal, gain: 0.5f);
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
    }
}
