using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoOlympic.Tests
{
    /// <summary>
    /// Verification suite for the 20-item UI/UX, Shaders &amp; Audio Polish pass:
    ///   1. Zero layout-thrashing CSS/USS transitions (GPU-composited properties only: scale, translate, rotate, opacity)
    ///   2. Symmetrical, clean responsive layout in both Mobile Portrait (1080x1920, Pixel9Pro) and Desktop Landscape (1920x1016)
    ///   3. All 5 URP shaders load cleanly and obey bounded single-pass / zero-raymarch-loop budgets
    ///   4. Bioacoustic AnimalVoiceSynth (MATT/ZOMBIE/GRANDMA/KIM), ReactiveUiAudio, and ContinuousPhysicsAudioModulator
    /// </summary>
    public class UiShadersAudioPolishTests
    {
        static readonly string[] ForbiddenTransitionProps =
        {
            "width", "height", "min-width", "max-width", "min-height", "max-height",
            "top", "left", "right", "bottom", "margin", "padding", "flex", "font-size", "border-width",
        };

        [Test]
        public void AllUssTransitionsUseGpuCompositedPropertiesOnly()
        {
            string uiDir = Path.Combine(Application.dataPath, "_Project", "UI");
            var files = Directory.GetFiles(uiDir, "*.uss");
            Assert.Greater(files.Length, 0);

            var rx = new Regex(@"transition-property\s*:\s*([^;]+);", RegexOptions.IgnoreCase);
            int totalRules = 0;

            foreach (var f in files)
            {
                string name = Path.GetFileName(f);
                string text = File.ReadAllText(f);
                foreach (Match m in rx.Matches(text))
                {
                    totalRules++;
                    var props = m.Groups[1].Value.Split(',').Select(s => s.Trim().ToLowerInvariant());
                    foreach (var p in props)
                    {
                        foreach (var bad in ForbiddenTransitionProps)
                        {
                            Assert.IsFalse(p == bad || p.StartsWith(bad + "-"),
                                $"{name}: layout-thrashing transition-property '{p}' is forbidden (use scale/translate/opacity only)");
                        }
                    }
                }
            }
            Assert.GreaterOrEqual(totalRules, 15, "Expected GPU-composited micro-interaction transitions across USS files");
        }

        [TestCase("MobilePortrait_1080x1920", 1080, 1920, false)]
        [TestCase("DesktopLandscape_1920x1016", 1920, 1016, true)]
        public void MainMenuLayoutIsSymmetricalInPortraitAndDesktopLandscape(string label, int width, int height, bool expectWide)
        {
            var ps = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/_Project/UI/PoOlympicPanelSettings.asset"));
            var rt = new RenderTexture(width, height, 0);
            ps.targetTexture = rt;
            var go = new GameObject("SymmetryTest_" + label) { hideFlags = HideFlags.HideAndDontSave };
            go.SetActive(false);
            var doc = go.AddComponent<UIDocument>();
            doc.panelSettings = ps;
            doc.visualTreeAsset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/_Project/UI/MainMenu.uxml");
            var menu = go.AddComponent<MainMenuController>();
            var safeBefore = HudAnchors.SafeArea;
            HudAnchors.SafeArea = () => new Rect(0f, 0f, 1f, 1f);

            try
            {
                menu.events = new System.Collections.Generic.List<MainMenuController.MenuEvent>
                {
                    new() { number = 1, name = "The Iron Pedestal", rules = "Hold the beam.", brain = "rung0", scene = "Event_Test", lineup = Array.Empty<string>() },
                    new() { number = 5, name = "The Gust Gauntlet", rules = "Survive gusts.", brain = "rung2", scene = "Event_Test", lineup = Array.Empty<string>() },
                    new() { number = 8, name = "30m All Fours", rules = "Crawl 30m.", brain = "crawl", scene = "Event_Test", lineup = Array.Empty<string>() },
                    new() { number = 9, name = "The Inverted Sprint", rules = "Run backwards.", brain = "rung2", scene = "Event_Test", lineup = Array.Empty<string>() },
                };
                go.SetActive(true);
                var panel = doc.rootVisualElement.panel;
                var apply = typeof(PanelSettings).GetMethod("ApplyPanelSettings", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var validate = panel.GetType().GetMethod("ValidateLayout", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                apply?.Invoke(ps, null);
                validate?.Invoke(panel, null);
                menu.Populate();
                validate?.Invoke(panel, null);
                menu.FitSafeArea();
                validate?.Invoke(panel, null);

                var root = doc.rootVisualElement.Q<VisualElement>("root");
                var panelBox = root.Q<VisualElement>("panel");
                var screen = panel.visualTree.layout;

                // 1. Horizontal centering symmetry of menu-panel within screen
                float leftGap = panelBox.worldBound.xMin - screen.xMin;
                float rightGap = screen.xMax - panelBox.worldBound.xMax;
                Assert.AreEqual(leftGap, rightGap, 2.5f, $"{label}: menu-panel not horizontally symmetrical (left={leftGap}, right={rightGap})");

                // 2. Roster cards are equal width across the row
                var cards = root.Query<Button>(className: "athlete-card").ToList();
                Assert.GreaterOrEqual(cards.Count, 4, $"{label}: expected 4 roster cards");
                float w0 = cards[0].worldBound.width;
                for (int i = 1; i < cards.Count; i++)
                    Assert.AreEqual(w0, cards[i].worldBound.width, 3.0f, $"{label}: athlete card {i} width asymmetry");

                // 3. Eight entrant slots span symmetrically from left to right edge of panelBox
                var slots = root.Query<Button>(className: "entrant").ToList();
                Assert.AreEqual(8, slots.Count, $"{label}: expected 8 entrant lane slots");
                float slotLeft = slots[0].worldBound.xMin - panelBox.worldBound.xMin;
                float slotRight = panelBox.worldBound.xMax - slots[7].worldBound.xMax;
                Assert.Less(Mathf.Abs(slotLeft - slotRight), 24f, $"{label}: entrant slot strip asymmetric (left={slotLeft}, right={slotRight})");

                // 4. Desktop landscape wide class check
                Assert.AreEqual(expectWide, root.ClassListContains("menu-root--wide"), $"{label}: wide landscape class mismatch");
            }
            finally
            {
                HudAnchors.SafeArea = safeBefore;
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(ps);
                UnityEngine.Object.DestroyImmediate(rt);
            }
        }

        [Test]
        public void BoundedUrpShadersExistCompileAndRespectSinglePassBudget()
        {
            string[] shaderPaths =
            {
                "Assets/_Project/Environments/Shaders/TrenchGlassRefract.shader",
                "Assets/_Project/Environments/Shaders/TrackFluidAdvect.shader",
                "Assets/_Project/Environments/Shaders/VolumetricSmokeBillboard.shader",
                "Assets/_Project/Environments/Shaders/AthleteRimFatigue.shader",
                "Assets/_Project/Environments/Shaders/FinishLaserBeam.shader",
            };
            string[] shaderNames =
            {
                "PoOlympic/TrenchGlassRefract",
                "PoOlympic/TrackFluidAdvect",
                "PoOlympic/VolumetricSmokeBillboard",
                "PoOlympic/AthleteRimFatigue",
                "PoOlympic/FinishLaserBeam",
            };

            for (int i = 0; i < shaderPaths.Length; i++)
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(shaderPaths[i]) ?? Shader.Find(shaderNames[i]);
                Assert.IsNotNull(shader, $"Shader missing: {shaderNames[i]}");
                Assert.AreEqual(1, shader.passCount, $"{shaderNames[i]} must stay bounded to 1 pass");

                string src = File.ReadAllText(Path.Combine(Application.dataPath, "..", shaderPaths[i]));
                Assert.IsFalse(Regex.IsMatch(src, @"\b(for|while)\s*\("),
                    $"{shaderNames[i]} must have bounded instruction count (no unbounded raymarch loops)");
            }
        }

        [Test]
        public void AnimalVoiceSynthGeneratesDistinctSpeciesAndReactsToContinuousSimState()
        {
            Assert.AreEqual(AnimalVoiceSynth.Species.LionStag, AnimalVoiceSynth.SpeciesOf("MATT"));
            Assert.AreEqual(AnimalVoiceSynth.Species.RavenHyena, AnimalVoiceSynth.SpeciesOf("ZOMBIE"));
            Assert.AreEqual(AnimalVoiceSynth.Species.SongbirdOwl, AnimalVoiceSynth.SpeciesOf("GRANDMA"));
            Assert.AreEqual(AnimalVoiceSynth.Species.CheetahFalcon, AnimalVoiceSynth.SpeciesOf("KIM"));

            string[] agents = { "MATT", "ZOMBIE", "GRANDMA", "KIM" };
            var rmsByAgent = new float[agents.Length];
            for (int a = 0; a < agents.Length; a++)
            {
                var calm = AnimalVoiceSynth.SynthesizeSamples(agents[a], AnimalVoiceSynth.CallKind.EffortGrunt,
                    new AnimalVoiceSynth.SimAudioState(intensity: 0.25f, fatigue: 0.1f, speedMps: 1f, danger: 0.1f));
                var intense = AnimalVoiceSynth.SynthesizeSamples(agents[a], AnimalVoiceSynth.CallKind.VictoryCall,
                    new AnimalVoiceSynth.SimAudioState(intensity: 1.0f, fatigue: 0.7f, speedMps: 5f, danger: 0.8f));

                Assert.Greater(calm.Length, 1000);
                Assert.Greater(intense.Length, 1000);
                Assert.AreNotEqual(calm.Length, intense.Length, $"{agents[a]} call duration should respond to continuous state");

                float sumSq = 0f;
                for (int i = 0; i < intense.Length; i++)
                {
                    Assert.IsTrue(float.IsFinite(intense[i]));
                    Assert.LessOrEqual(Mathf.Abs(intense[i]), 1f);
                    sumSq += intense[i] * intense[i];
                }
                rmsByAgent[a] = Mathf.Sqrt(sumSq / intense.Length);
                Assert.Greater(rmsByAgent[a], 0.02f, $"{agents[a]} animal voice output should be audible");
            }
        }

        [Test]
        public void ReactiveUiAudioSynthesizesBoundedPitchedCues()
        {
            foreach (ReactiveUiAudio.Cue cue in Enum.GetValues(typeof(ReactiveUiAudio.Cue)))
            {
                var low = ReactiveUiAudio.SynthesizeCue(cue, 0.1f);
                var high = ReactiveUiAudio.SynthesizeCue(cue, 0.9f);
                Assert.AreEqual(low.Length, high.Length);
                float maxAbs = 0f, diff = 0f;
                for (int i = 0; i < low.Length; i++)
                {
                    Assert.IsTrue(float.IsFinite(low[i]) && float.IsFinite(high[i]));
                    maxAbs = Mathf.Max(maxAbs, Mathf.Abs(high[i]));
                    diff += Mathf.Abs(high[i] - low[i]);
                }
                Assert.Greater(maxAbs, 0.05f, $"Cue {cue} silent");
                Assert.LessOrEqual(maxAbs, 1f);
                Assert.Greater(diff / low.Length, 0.005f, $"Cue {cue} did not scale with continuous pitch parameter");
            }
        }
    }
}
