using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoOlympic.Tests
{
    /// <summary>The roster grid: manifest validation, the slot states, live metadata, and no layout shift between states.</summary>
    public class RosterGridTests
    {
        static RosterManifest.Agent Agent(string id, bool locked = false) => new()
        {
            id = id, displayName = id, archetype = "Agile", heightM = 1.6f, massKg = 60f, brains = new[] { "Rung 0/2" }, locked = locked,
        };

        [Test]
        public void ShippedManifest_IsValidAndCoversTheRoster()
        {
            var m = RosterManifest.LoadDefault();
            Assert.NotNull(m, "Data/Resources/RosterManifest.json missing or unparsable");
            var r = RosterManifest.Validate(m);
            Assert.IsTrue(r.Ok, string.Join("\n", r.Errors.Concat(r.Agents.SelectMany(a => a.Issues))));
            CollectionAssert.AreEqual(MeetLineup.Roster, m.agents.Select(a => a.id), "same athletes, same order as the roster");
            Assert.IsTrue(r.Agents.All(a => a.State == RosterManifest.LoadState.Valid));
            foreach (var a in m.agents)
                StringAssert.Contains(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.00} m · {1:0} kg", a.heightM, a.massKg),
                    MeetLineup.Stats(a.id), $"{a.id}: manifest and card stats agree");
        }

        [Test]
        public void Validation_FlagsEveryBrokenField()
        {
            var bad = new RosterManifest
            {
                schema = "po-roster/0", slots = 1,
                agents = new[]
                {
                    Agent("MATT"),
                    new RosterManifest.Agent { id = "matt", displayName = "", archetype = "A very long archetype", heightM = 9, massKg = 1 },
                    Agent("MATT"),
                    Agent("ROBOT"),                         // not in the build, not locked
                    Agent("ROBOT2", locked: true),          // announced: fine
                    new RosterManifest.Agent { id = "KIM", displayName = "KIM", archetype = "Agile", heightM = 1.5f, massKg = 54f },
                },
            };
            var r = RosterManifest.Validate(bad);
            Assert.IsFalse(r.Ok);
            Assert.IsTrue(r.Errors.Any(e => e.Contains("schema")));
            Assert.IsTrue(r.Errors.Any(e => e.Contains("slots 1 <")));
            Assert.IsTrue(r.Errors.Any(e => e.Contains("ZOMBIE has no manifest entry")));
            var s = r.Agents.Select(a => a.State).ToArray();
            Assert.AreEqual(RosterManifest.LoadState.Valid, s[0]);
            Assert.AreEqual(RosterManifest.LoadState.Invalid, s[1]);
            Assert.AreEqual(6, r.Agents[1].Issues.Count, "id, name, archetype, height, mass and build roster: each named");
            Assert.AreEqual(RosterManifest.LoadState.Invalid, s[2], "duplicate");
            Assert.AreEqual(RosterManifest.LoadState.Invalid, s[3], "not in this build");
            Assert.AreEqual(RosterManifest.LoadState.Valid, s[4], "a locked entry may be missing from the build");
            Assert.AreEqual(RosterManifest.LoadState.Warning, s[5], "no brains listed");
            Assert.IsNull(RosterManifest.Parse("{ nope"));
            Assert.IsFalse(RosterManifest.Validate(null).Ok);
        }

        [Test]
        public void Grid_ShowsEveryStateWithTextAndLiveMetadata()
        {
            var host = new VisualElement();
            string picked = null;
            var grid = new RosterGridView(host, id => picked = id);
            var m = new RosterManifest
            {
                schema = RosterManifest.Schema, slots = 6,
                agents = new[] { Agent("MATT"), Agent("KIM"), Agent("CYBORG", locked: true), new RosterManifest.Agent { id = "ZOMBIE" } },
            };
            var report = RosterManifest.Validate(m);
            grid.Show(report, wide: false, elo: id => id == "MATT" ? 1016 : 984, lanes: id => id == "MATT" ? 3 : 0, streak: _ => "W2");

            Assert.AreEqual(6, grid.Slots.Count);
            Assert.AreEqual(4, grid.Columns, "portrait: 4 per row");
            Assert.AreEqual(2, host.childCount, "two rows");
            var s = grid.Slots;
            Assert.AreEqual(RosterGridView.SlotState.Occupied, s[0].State);
            Assert.AreEqual(("MATT", "×3", "1016", "Agile"), (s[0].Name.text, s[0].Status.text, s[0].Elo.text, s[0].Archetype.text));
            StringAssert.Contains("form W2", s[0].Root.tooltip);
            Assert.AreEqual("—", s[1].Status.text, "KIM holds no lane");
            Assert.IsTrue(s[1].Root.ClassListContains("roster-slot--benched"));
            Assert.AreEqual(RosterGridView.SlotState.Locked, s[2].State);
            Assert.AreEqual("Locked", s[2].Archetype.text);
            Assert.AreEqual(RosterManifest.LoadState.Invalid, s[3].Validation);
            Assert.AreEqual("INVALID", s[3].Archetype.text, "invalid is said in words, not colour alone");
            Assert.IsTrue(s[3].Root.ClassListContains("roster-slot--invalid"));
            Assert.AreEqual(RosterGridView.SlotState.Unassigned, s[4].State);
            Assert.AreEqual(("Open slot", "Unassigned"), (s[4].Name.text, s[4].Archetype.text));

            // only valid occupied slots pick
            Assert.IsFalse(grid.Pick(2) || grid.Pick(3) || grid.Pick(4) || grid.Pick(99));
            Assert.IsNull(picked);
            Assert.IsTrue(grid.Pick(0));
            Assert.AreEqual("MATT", picked);

            // live update: lanes and Elo change, nothing is rebuilt
            var before = s[0].Root;
            grid.UpdateLive(id => 1100, id => id == "KIM" ? 8 : 0);
            Assert.AreSame(before, grid.Slots[0].Root);
            Assert.AreEqual(("—", "1100"), (s[0].Status.text, s[0].Elo.text));
            Assert.AreEqual("×8", s[1].Status.text);

            grid.ShowLoading(6, wide: false);
            Assert.AreSame(before, grid.Slots[0].Root, "same slot elements while loading");
            Assert.IsTrue(grid.Slots.All(x => x.State == RosterGridView.SlotState.Loading && x.Name.text == "Loading…"));

            Assert.AreEqual(4, RosterGridView.ColumnsFor(4, wide: true), "never more columns than slots");
            Assert.AreEqual(8, RosterGridView.ColumnsFor(12, wide: true));
            Assert.AreEqual(4, RosterGridView.ColumnsFor(12, wide: false));
        }

        [TestCase(1080, 1920, false)]
        [TestCase(1920, 1016, true)]
        public void Grid_HasZeroLayoutShiftBetweenStates(int width, int height, bool wide)
        {
            var ps = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/_Project/UI/PoOlympicPanelSettings.asset"));
            var rt = new RenderTexture(width, height, 0);
            ps.targetTexture = rt;
            var go = new GameObject("RosterShift") { hideFlags = HideFlags.HideAndDontSave };
            go.SetActive(false);
            var doc = go.AddComponent<UIDocument>();
            doc.panelSettings = ps;
            doc.visualTreeAsset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/_Project/UI/MainMenu.uxml");
            try
            {
                go.SetActive(true);
                var panel = doc.rootVisualElement.panel;
                typeof(PanelSettings).GetMethod("ApplyPanelSettings", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(ps, null);
                var validate = panel.GetType().GetMethod("ValidateLayout", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var roster = doc.rootVisualElement.Q<VisualElement>("roster");
                var grid = new RosterGridView(roster, null);

                List<Rect> Rects()
                {
                    validate?.Invoke(panel, null);
                    return grid.Slots.Select(x => x.Root.worldBound).ToList();
                }

                var m = new RosterManifest
                {
                    schema = RosterManifest.Schema, slots = MeetLineup.Roster.Length,
                    agents = new[] { Agent("GRANDMA"), Agent("CYBORG", locked: true), new RosterManifest.Agent { id = "?" } },
                };
                grid.ShowLoading(MeetLineup.Roster.Length, wide);   // = the shipped manifest's slots: same columns
                var loading = Rects();
                grid.Show(RosterManifest.Validate(m), wide, _ => 1234, _ => 8, _ => "W12");
                var mixed = Rects();
                grid.Show(RosterManifest.Validate(RosterManifest.LoadDefault()), wide, _ => 999, _ => 2);
                var full = Rects();

                Assert.AreEqual(MeetLineup.Roster.Length, loading.Count);
                for (int i = 0; i < loading.Count; i++)
                {
                    Assert.AreEqual(loading[i], mixed[i], $"slot {i}: moved between Loading and Occupied/Locked/Invalid/Unassigned");
                    Assert.AreEqual(loading[i], full[i], $"slot {i}: moved when the roster filled in");
                    Assert.GreaterOrEqual(loading[i].height, 103f, $"slot {i}: under the 104 tap target");
                }
                Assert.AreEqual(loading[0].width, loading[loading.Count - 1].width, 1f, "equal columns");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(ps);
                UnityEngine.Object.DestroyImmediate(rt);
            }
        }
    }
}
