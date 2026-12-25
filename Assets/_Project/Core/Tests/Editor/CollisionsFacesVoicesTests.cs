using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using PoOlympic.Editor;

namespace PoOlympic.Tests
{
    /// <summary>Targeted EditMode tests for the 20 collision boosters, live facial expressions, and 5-player procedural voices (incl. TONG + Sad).</summary>
    public class CollisionsFacesVoicesTests
    {
        static float Rms(float[] samples)
        {
            double sum = 0;
            for (int i = 0; i < samples.Length; i++) sum += samples[i] * samples[i];
            return (float)Math.Sqrt(sum / Math.Max(1, samples.Length));
        }

        [Test]
        public void AllFiveRosterAthletes_HaveDistinctAnimalSpeciesAndSadEmotion()
        {
            var expected = new[] { "MATT", "ZOMBIE", "GRANDMA", "KIM", "TONG", "GRANDPA", "MAYA" };
            var species = new HashSet<AnimalVoiceSynth.Species>();
            foreach (var id in expected)
            {
                var sp = AnimalVoiceSynth.SpeciesOf(id);
                Assert.IsTrue(species.Add(sp), $"Duplicate animal species for {id}: {sp}");

                var sadVoice = CharacterVoiceSynth.GenerateSamples(id, CharacterEmotion.Sad, 0, 3);
                Assert.Greater(Rms(sadVoice), 0.01f, $"{id} Sad voice silent");

                var sadAnimal = AnimalVoiceSynth.SynthesizeSamples(id, AnimalVoiceSynth.CallKind.SadWhimper,
                    new AnimalVoiceSynth.SimAudioState(0.5f, 0.3f, 2f, 0.4f));
                Assert.Greater(Rms(sadAnimal), 0.01f, $"{id} SadWhimper silent");
            }
            Assert.AreEqual(AnimalVoiceSynth.Species.OtterPup, AnimalVoiceSynth.SpeciesOf("TONG"));
            Assert.AreEqual(AnimalVoiceSynth.Species.BearWalrus, AnimalVoiceSynth.SpeciesOf("GRANDPA"));
            Assert.AreEqual(AnimalVoiceSynth.Species.CheetahFalcon, AnimalVoiceSynth.SpeciesOf("MAYA"));
            Assert.NotNull(CharacterVoiceBank.Default.GetClip("TONG", CharacterEmotion.Sad, 0, 3));

            var tongChant = CharacterVoiceSynth.SynthesizeCrowdChantSamples("TONG", 2);
            var grandpaChant = CharacterVoiceSynth.SynthesizeCrowdChantSamples("GRANDPA", 2);
            var mattChant = CharacterVoiceSynth.SynthesizeCrowdChantSamples("MATT", 2);
            Assert.IsFalse(tongChant.SequenceEqual(mattChant), "TONG chant must use toddler formants distinct from MATT");
            Assert.IsFalse(grandpaChant.SequenceEqual(mattChant), "GRANDPA chant must use elder formants distinct from MATT");
        }

        [Test]
        public void FaceExpressionController_HandlesAllMoodsWithoutPhysX()
        {
            Assert.IsFalse(FaceExpressionController.UsesPhysX);
            var go = new GameObject("TestFaceAthlete", typeof(FaceExpressionController));
            try
            {
                var face = go.GetComponent<FaceExpressionController>();
                face.SetMood(FaceMood.Happy);
                Assert.Greater(face.Smile, 0.5f);

                face.SetMood(FaceMood.Sad);
                Assert.Less(face.Smile, -0.5f);
                Assert.Greater(face.Brow, 0.5f);

                face.SetMood(FaceMood.Angry);
                Assert.Less(face.Brow, -0.5f);

                face.TriggerSpeechPulse(0.9f);
                Assert.GreaterOrEqual(face.MouthOpen, 0.85f);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
            FaceCloseupFraming_FramesFrontOfHeadForBothDirectionsAndAvoidsOcclusion();
            LiveSituationEvaluator_TriggersAllSixMoodsAppropriately();
        }

        void FaceCloseupFraming_FramesFrontOfHeadForBothDirectionsAndAvoidsOcclusion()
        {
            var head = new Vector3(0f, 1.55f, 0f);

            // +x facing (e.g., Red team / standard race start)
            var offPosX = BroadcastDirector.ComputeFaceCloseupOffset(head, Vector3.right, true, false, false, false, 0.92f, 1.18f, null, out var lookPosX);
            Assert.Greater(Vector3.Dot(offPosX.normalized, Vector3.right), 0.7f, "Camera must sit in front of +X facing head");
            Assert.AreEqual(head.y + 0.06f, lookPosX.y, 1e-4f);
            Assert.AreEqual(0.92f, new Vector2(offPosX.x, offPosX.z).magnitude, 0.02f);

            // -x facing (e.g., Tug-of-War Blue team)
            var offNegX = BroadcastDirector.ComputeFaceCloseupOffset(head, Vector3.left, true, false, false, false, 0.92f, 1.18f, null, out _);
            Assert.Greater(Vector3.Dot(offNegX.normalized, Vector3.left), 0.7f, "Camera must sit in front of -X facing head");

            // Small athlete (TONG) uses wider framing distance than adult
            var offTong = BroadcastDirector.ComputeFaceCloseupOffset(new Vector3(0f, 0.95f, 0f), Vector3.right, true, false, false, true, 0.92f, 1.18f, null, out _);
            Assert.Greater(offTong.magnitude, offPosX.magnitude, "TONG distance should exceed adult distance");

            // Ground-clearance clamp for low head
            var offLow = BroadcastDirector.ComputeFaceCloseupOffset(new Vector3(0f, 0.15f, 0f), Vector3.right, true, false, false, false, 0.92f, 1.18f, null, out var lookLow);
            Assert.GreaterOrEqual(lookLow.y + offLow.y, 0.38f - 1e-4f, "Camera height must stay above ground clearance floor");

            // Supine start looks down from above the head
            var offSupine = BroadcastDirector.ComputeFaceCloseupOffset(new Vector3(0f, 0.25f, 0f), Vector3.right, false, true, false, false, 0.92f, 1.18f, null, out _);
            Assert.Greater(offSupine.y, 0.6f, "Supine framing should hover above the athlete");

            // Prone start stays in front and above ground clearance
            var offProne = BroadcastDirector.ComputeFaceCloseupOffset(new Vector3(0f, 0.20f, 0f), Vector3.right, false, false, true, false, 0.92f, 1.18f, null, out var lookProne);
            Assert.GreaterOrEqual(lookProne.y + offProne.y, 0.38f - 1e-4f);
            Assert.Greater(Vector3.Dot(offProne.normalized, Vector3.right), 0.6f);

            // Occlusion avoidance: block default +10 deg ray and verify camera pivots to a clear angle
            var blockedPoint = lookPosX + Quaternion.AngleAxis(10f, Vector3.up) * Vector3.right * 0.55f;
            var offClear = BroadcastDirector.ComputeFaceCloseupOffset(head, Vector3.right, true, false, false, false, 0.92f, 1.18f, new[] { blockedPoint }, out _);
            Assert.Greater(Vector3.Angle(offPosX, offClear), 10f, "Camera should pivot away from occluding teammate");
        }

        void LiveSituationEvaluator_TriggersAllSixMoodsAppropriately()
        {
            // Celebrate: finished 1st or clutch save from extreme danger
            Assert.AreEqual(FaceMood.Celebrate, FaceExpressionController.EvaluateLiveMood(
                false, false, 5f, 0.1f, false, false, 0.4f, 3.0f, 2.5f, 1, 8, true, false));
            Assert.AreEqual(FaceMood.Celebrate, FaceExpressionController.EvaluateLiveMood(
                false, false, 8f, 0.18f, true, true, 0.4f, 1.5f, 2.5f, 3, 8, false, false));

            // Hurt: recovering, heavy tilt, or high danger (crawlers ignore tiltDeg >= 48)
            Assert.AreEqual(FaceMood.Hurt, FaceExpressionController.EvaluateLiveMood(
                false, true, 20f, 0.4f, false, false, 0.4f, 0.5f, 2.5f, 4, 8, false, false));
            Assert.AreEqual(FaceMood.Hurt, FaceExpressionController.EvaluateLiveMood(
                false, false, 52f, 0.4f, false, false, 0.4f, 1.0f, 2.5f, 4, 8, false, false));
            Assert.AreEqual(FaceMood.Hurt, FaceExpressionController.EvaluateLiveMood(
                false, false, 15f, 0.75f, false, false, 0.4f, 1.0f, 2.5f, 4, 8, false, false));

            // Sad: eliminated/bad or trailing near back of pack
            Assert.AreEqual(FaceMood.Sad, FaceExpressionController.EvaluateLiveMood(
                true, false, 10f, 0.2f, false, false, 0.1f, 0.0f, 3.0f, 8, 8, false, false));
            Assert.AreEqual(FaceMood.Sad, FaceExpressionController.EvaluateLiveMood(
                false, false, 10f, 0.2f, false, false, 0.3f, 1.0f, 3.0f, 7, 8, false, false));

            // Angry: close rival shove or high effort straining
            Assert.AreEqual(FaceMood.Angry, FaceExpressionController.EvaluateLiveMood(
                false, false, 10f, 0.2f, false, false, 0.4f, 2.0f, 0.75f, 4, 8, false, false));
            Assert.AreEqual(FaceMood.Angry, FaceExpressionController.EvaluateLiveMood(
                false, false, 10f, 0.2f, false, false, 0.72f, 2.0f, 3.0f, 4, 8, false, false));

            // Happy: wobble save, leading, or podium pace
            Assert.AreEqual(FaceMood.Happy, FaceExpressionController.EvaluateLiveMood(
                false, false, 5f, 0.22f, true, false, 0.4f, 1.5f, 3.0f, 5, 8, false, false));
            Assert.AreEqual(FaceMood.Happy, FaceExpressionController.EvaluateLiveMood(
                false, false, 5f, 0.15f, false, false, 0.4f, 1.8f, 3.0f, 1, 8, false, false));
            Assert.AreEqual(FaceMood.Happy, FaceExpressionController.EvaluateLiveMood(
                false, false, 5f, 0.15f, false, false, 0.4f, 2.5f, 3.0f, 2, 8, false, false));

            // Neutral: calm mid-pack
            Assert.IsNull(FaceExpressionController.EvaluateLiveMood(
                false, false, 5f, 0.15f, false, false, 0.35f, 1.5f, 2.5f, 4, 8, false, false));

            // Telemetry transition counting
            var go = new GameObject("TestMoodCounter", typeof(FaceExpressionController));
            try
            {
                var fc = go.GetComponent<FaceExpressionController>();
                fc.ResetMoodCounts();
                fc.SetMood(FaceMood.Happy);
                fc.SetMood(FaceMood.Happy); // same mood doesn't double-count
                fc.SetMood(FaceMood.Sad);
                fc.SetMood(FaceMood.Angry);
                fc.SetMood(FaceMood.Hurt);
                fc.SetMood(FaceMood.Celebrate);
                Assert.AreEqual(1, fc.GetMoodCount(FaceMood.Happy));
                Assert.AreEqual(6, fc.DistinctMoodsUsed);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void VictoryDanceController_LoadsClipAndAppliesBoundedPoseWithoutPhysX()
        {
            Assert.IsFalse(VictoryDanceController.UsesPhysX);
            VictoryDanceController.ReloadClips();
            var clip = VictoryDanceController.FindClip("victory_groove");
            Assert.IsNotNull(clip, "Expected Resources/VictoryDances/victory_groove.json to load");
            Assert.GreaterOrEqual(clip.frames.Length, 30);

            var rots = new Dictionary<string, Quaternion>();
            VictoryDanceController.SampleClip(clip, 0.45f, rots, out float hipY);
            Assert.GreaterOrEqual(rots.Count, 12);
            Assert.That(hipY, Is.InRange(-0.08f, 0.10f));

            var go = new GameObject("TestDancer", typeof(VictoryDanceController));
            try
            {
                var vd = go.GetComponent<VictoryDanceController>();
                vd.StartDance("victory_groove");
                Assert.IsTrue(vd.IsDancing);
                Assert.AreEqual("victory_groove", vd.ActiveClipName);
                vd.StopDance();
                Assert.IsFalse(vd.IsDancing);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
            CrowdContact_CollisionBoostersAndBrawlSetting_WorkDeterministically();
            AllFiveCharacterGlbs_CarrySixFacialBlendShapes();
            StadiumSkybox_UsesPanoramicHdriAndHeroSfxPassIngestion();
            AzureAiClient_IsOfflineSafeAndAzureFirst();
        }

        void CrowdContact_CollisionBoostersAndBrawlSetting_WorkDeterministically()
        {
            float keepAgg = CrowdContact.Aggression;
            var keepBrawl = GameSettings.Brawl;
            try
            {
                GameSettings.Brawl = GameSettings.BrawlLevel.Calm;
                Assert.AreEqual(1.0f, CrowdContact.Aggression, 1e-4f);
                GameSettings.NextBrawl();
                Assert.AreEqual(GameSettings.BrawlLevel.Normal, GameSettings.Brawl);
                Assert.AreEqual(2.0f, CrowdContact.Aggression, 1e-4f);
                GameSettings.NextBrawl();
                Assert.AreEqual(GameSettings.BrawlLevel.Chaos, GameSettings.Brawl);
                Assert.AreEqual(3.5f, CrowdContact.Aggression, 1e-4f);

                Assert.Less(Math.Abs(CrowdContact.FunnelTargetY(3.0, 13.0)), 3.0);
                Assert.Greater(CrowdContact.DraftAndCutOffOffset(10.0, 0.0, 11.5, 1.0, 3.0), 0.0);
                Assert.Greater(CrowdContact.RubberBandSpeed(3.0f, 8.0f, 12.0f, 3.0f), 3.0f);
                Assert.Less(CrowdContact.RubberBandSpeed(3.0f, 12.0f, 12.0f, 3.0f), 3.0f);
                Assert.AreNotEqual(0.0, CrowdContact.CenterBonusGatePull(12.0, 2.0));
                Assert.Greater(CrowdContact.ConvergingWindAngle(-1.0), 0.0);
                Assert.Less(CrowdContact.ConvergingWindAngle(1.0), 0.0);
                var (dvx, dvy) = CrowdContact.InwardBowlShove(2.0, 0.0, 0.0, 0.0, 6.0f);
                Assert.Less(dvx, 0.0);
                Assert.Greater(CrowdContact.OuterBumperNudge(-4.9, -5.0, 5.0), 0.0);
                Assert.Greater(CrowdContact.StaggeredStartSpeedFactor(1200f, 1000f), 1.0f);
            }
            finally
            {
                GameSettings.Brawl = keepBrawl;
                CrowdContact.Aggression = keepAgg;
            }
        }

        void AllFiveCharacterGlbs_CarrySixFacialBlendShapes()
        {
            var expected = new[] { "mouthSmile", "mouthFrown", "jawOpen", "browDown", "browUp", "eyeBlink" };
            var glbs = new[] { "Matt.glb", "Zombie.glb", "Grandma.glb", "Kim.glb", "Tong.glb", "Grandpa.glb", "Maya.glb" };
            foreach (var g in glbs)
            {
                string path = $"Assets/_Project/Agents/Characters/{g}";
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.IsNotNull(prefab, $"Missing character GLB: {path}");
                var smrs = prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                Assert.Greater(smrs.Length, 0, $"{g}: no SkinnedMeshRenderer");
                var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var smr in smrs)
                {
                    if (smr.sharedMesh == null) continue;
                    for (int i = 0; i < smr.sharedMesh.blendShapeCount; i++)
                        found.Add(smr.sharedMesh.GetBlendShapeName(i));
                }
                foreach (var shape in expected)
                    Assert.IsTrue(found.Any(f => f.EndsWith(shape, StringComparison.OrdinalIgnoreCase)),
                        $"{g}: missing blendshape '{shape}' (found: {string.Join(", ", found)})");
            }
        }

        void StadiumSkybox_UsesPanoramicHdriAndHeroSfxPassIngestion()
        {
            var sky = AssetDatabase.LoadAssetAtPath<Material>("Assets/_Project/Environments/Materials/Sky_Stadium.mat");
            Assert.IsNotNull(sky, "Missing Sky_Stadium.mat");
            Assert.AreEqual("Skybox/Panoramic", sky.shader.name);
            Assert.IsNotNull(sky.GetTexture("_MainTex"), "Sky_Stadium.mat missing HDRI _MainTex");

            foreach (var entity in new[] { "Matt", "Zombie", "Grandma", "Kim", "Tong" })
            {
                string wav = $"Assets/_Project/Environments/Audio/Characters/{entity}/SFX_{entity}_Celebrate_05.wav";
                var res = AudioIngestion.Check(wav);
                Assert.IsTrue(res.Ok, $"{wav} failed AudioIngestion: {res}");
            }
        }

        void AzureAiClient_IsOfflineSafeAndAzureFirst()
        {
            Assert.IsFalse(AzureAiClient.UsesPhysX);
            Assert.AreEqual("AzureAppInsights", AzureAiClient.TelemetryEndpointName(true, true));
            Assert.AreEqual("GoogleCloudMonitoring", AzureAiClient.TelemetryEndpointName(true, false));
            string recap = AzureAiClient.BuildOfflineRecap("MATT", "KIM", "30m Dash");
            StringAssert.Contains("MATT", recap);
            StringAssert.Contains("KIM", recap);
            Assert.AreEqual(recap, PoOlympicLiveHub.LatestRecapLine);
        }

        [Test]
        public void EventScenes_HaveCompleteNonNullBoneBinders()
        {
            string before = UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene().path;
            try
            {
                var checkScenes = PoOlympic.Editor.EventScenes.EventScenePaths.Values.Distinct().ToArray();
                Assert.AreEqual(16, checkScenes.Length, "Expected all 16 event scenes");
                foreach (var path in checkScenes)
                {
                    var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(path, UnityEditor.SceneManagement.OpenSceneMode.Single);
                    foreach (var root in scene.GetRootGameObjects())
                        foreach (var r in root.GetComponentsInChildren<PolicyRunner>(true))
                        {
                            var b = r.GetComponentInChildren<BoneBinder>(true);
                            Assert.IsNotNull(b, $"{path}: missing BoneBinder on {r.name}");
                            Assert.GreaterOrEqual(b.bindings.Count, 16, $"{path}: incomplete BoneBinder on {r.name} ({b.bindings.Count})");
                            Assert.IsTrue(b.bindings.All(x => x != null && x.bone != null && x.body != null),
                                $"{path}: null bone/body ref on {r.name}");
                            float maxOff = b.bindings.Max(x => x.offsetPos.magnitude);
                            Assert.LessOrEqual(maxOff, 0.02f, $"{path}: corrupted offsetPos ({maxOff:F3} m) on {r.name}");
                            var (pe, re) = b.BindError();
                            Assert.LessOrEqual(pe, 0.01f, $"{path}: bind posErr ({pe * 1000f:F2} mm) on {r.name}");
                            Assert.LessOrEqual(re, 1f, $"{path}: bind rotErr ({re:F2} deg) on {r.name}");
                        }
                }
            }
            finally
            {
                if (!string.IsNullOrEmpty(before) && System.IO.File.Exists(before))
                    UnityEditor.SceneManagement.EditorSceneManager.OpenScene(before, UnityEditor.SceneManagement.OpenSceneMode.Single);
            }
        }
    }
}
