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
            var expected = new[] { "MATT", "ZOMBIE", "GRANDMA", "KIM", "TONG" };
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
            Assert.NotNull(CharacterVoiceBank.Default.GetClip("TONG", CharacterEmotion.Sad, 0, 3));

            var tongChant = CharacterVoiceSynth.SynthesizeCrowdChantSamples("TONG", 2);
            var mattChant = CharacterVoiceSynth.SynthesizeCrowdChantSamples("MATT", 2);
            Assert.IsFalse(tongChant.SequenceEqual(mattChant), "TONG chant must use toddler formants distinct from MATT");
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
        }

        [Test]
        public void CrowdContact_CollisionBoostersAndBrawlSetting_WorkDeterministically()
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

        [Test]
        public void AllFiveCharacterGlbs_CarrySixFacialBlendShapes()
        {
            var expected = new[] { "mouthSmile", "mouthFrown", "jawOpen", "browDown", "browUp", "eyeBlink" };
            var glbs = new[] { "Matt.glb", "Zombie.glb", "Grandma.glb", "Kim.glb", "Tong.glb" };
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

        [Test]
        public void StadiumSkybox_UsesPanoramicHdriAndHeroSfxPassIngestion()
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

        [Test]
        public void AzureAiClient_IsOfflineSafeAndAzureFirst()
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
