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
    /// <summary>
    /// UI consolidation idea 9 — the zero-scroll guard. Lays out the main menu and the broadcast HUD (every phase,
    /// collapsed and expanded standings, the bottom sheet on both tabs) on off-screen panels at several screens and checks,
    /// with HudLayoutAudit: no ScrollView, nothing outside the safe area, no text under 28 units, the 5 anchors in
    /// their corners, and the camera gap of the HUD large enough to watch the event.
    /// </summary>
    public class PortraitLayoutTests
    {
        const string PanelPath = "Assets/_Project/UI/PoOlympicPanelSettings.asset";
        const string MenuUxml = "Assets/_Project/UI/MainMenu.uxml";
        const string HudUss = "Assets/_Project/UI/BroadcastHud.uss";
        const int TestEvent = 97;                     // records written by the result are cleared in TearDown
        /// <summary>104 less one device pixel: stacked buttons snap to the pixel grid (103.1 at 2048 px / 1920 units; a
        /// browser canvas 736 px tall has 2.6 units per pixel).</summary>
        static float MinButton => 104f - Mathf.Max(1f, _unitsPerPixel);
        /// <summary>The menu / primary buttons: 104 less half a unit, or one device pixel where a pixel is larger.</summary>
        static float MinTopButton => 104f - Mathf.Max(0.5f, _unitsPerPixel);
        static float _unitsPerPixel = 1f;

        /// <summary>name, pixels, safe area (normalised, y up): a 16:9 phone, the Pixel 9 Pro (status bar + camera
        /// cut-out on top, gesture bar below), a small 16:9 phone, tall 20:9 to 22:9 phones, and the wide ones: a
        /// foldable's inner screen and a 4:3 tablet held upright.</summary>
        public static readonly object[] Phones =
        {
            new object[] { "1080x1920", 1080, 1920, new Rect(0f, 0f, 1f, 1f) },
            new object[] { "Pixel9Pro", 1280, 2856, new Rect(0f, 66f / 2856f, 1f, (2856f - 66f - 140f) / 2856f) },
            new object[] { "720x1280", 720, 1280, new Rect(0f, 0f, 1f, 1f) },
            new object[] { "1080x2400", 1080, 2400, new Rect(0f, 48f / 2400f, 1f, (2400f - 48f - 110f) / 2400f) },
            // tall 21:9 with a dynamic-island style cut-out (deep top inset) and a gesture bar
            new object[] { "1080x2520", 1080, 2520, new Rect(0f, 60f / 2520f, 1f, (2520f - 60f - 150f) / 2520f) },
            new object[] { "1080x2640", 1080, 2640, new Rect(0f, 70f / 2640f, 1f, (2640f - 70f - 150f) / 2640f) },
            new object[] { "Fold1812x2176", 1812, 2176, new Rect(0f, 48f / 2176f, 1f, (2176f - 48f - 96f) / 2176f) },
            new object[] { "Tablet1536x2048", 1536, 2048, new Rect(0f, 0f, 1f, 1f) },
            // the WebGL page in a landscape browser window (canvas below the page's 44 px bar and 20 px strip)
            new object[] { "Landscape1600x836", 1600, 836, new Rect(0f, 0f, 1f, 1f) },
            new object[] { "Landscape1920x1016", 1920, 1016, new Rect(0f, 0f, 1f, 1f) },
            // portrait browser window (450 x 800 less the page chrome)
            new object[] { "Browser450x736", 450, 736, new Rect(0f, 0f, 1f, 1f) },
        };

        readonly List<UnityEngine.Object> _trash = new();
        Func<Rect> _safeBefore;

        [SetUp] public void SetUp() { _safeBefore = HudAnchors.SafeArea; Records.Clear(TestEvent); }

        [TearDown]
        public void TearDown() => CleanUp();

        /// <summary>TearDown, and between the phones of one <see cref="EveryPhone"/> test.</summary>
        void CleanUp()
        {
            HudAnchors.SafeArea = _safeBefore;
            foreach (var o in _trash) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            _trash.Clear();
            Records.Clear(TestEvent);
        }

        // ------------------------------------------------------------------------------------------ harness
        UIDocument MakeDocument(int w, int h, Rect safe, VisualTreeAsset uxml)
        {
            HudAnchors.SafeArea = () => safe;
            var ps = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelPath));
            var rt = new RenderTexture(w, h, 0);
            ps.targetTexture = rt;
            var go = new GameObject("PortraitLayoutTest") { hideFlags = HideFlags.HideAndDontSave };
            go.SetActive(false);
            var doc = go.AddComponent<UIDocument>();
            doc.panelSettings = ps;
            doc.visualTreeAsset = uxml;
            _trash.AddRange(new UnityEngine.Object[] { go, ps, rt });
            return doc;
        }

        static void Layout(UIDocument doc)
        {
            var panel = doc.rootVisualElement.panel;
            Assert.NotNull(panel, "document not attached to a panel");
            // edit mode: nothing ticks the runtime panel, so size it from its target texture by hand
            typeof(PanelSettings).GetMethod("ApplyPanelSettings", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.Invoke(doc.panelSettings, null);
            var validate = panel.GetType().GetMethod("ValidateLayout", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.NotNull(validate, "panel.ValidateLayout not found (UI Toolkit internals changed)");
            validate.Invoke(panel, null);
            var target = doc.panelSettings.targetTexture;
            if (target != null && target.height > 0) _unitsPerPixel = panel.visualTree.layout.height / target.height;
        }

        static Rect SafeInPanel(UIDocument doc) => HudAnchors.SafeRectIn(doc.rootVisualElement.panel.visualTree.layout.size);

        static void AssertClean(string what, List<string> bad) =>
            Assert.IsEmpty(bad, $"{what}:\n  " + string.Join("\n  ", bad.Take(20)));

        static void AssertAnchors(string what, HudAnchors a, Rect bounds)
        {
            float midX = bounds.center.x, midY = bounds.center.y, tol = bounds.width * 0.12f;
            Rect T(VisualElement e) => e.worldBound;
            Assert.Less(T(a.Title).center.x, midX, $"{what}: title not on the left");
            Assert.Less(T(a.Title).center.y, midY, $"{what}: title not at the top");
            // the FPS pill keeps its place (hidden, not removed) and shows only with the debug readout
            Assert.AreEqual(midX, T(a.Fps).center.x, tol, $"{what}: FPS not centred");
            Assert.Less(T(a.Fps).center.y, midY, $"{what}: FPS not at the top");
            Assert.AreEqual(HudAnchors.DebugOn, HudLayoutAudit.Shown(a.Fps), $"{what}: FPS pill shown without the debug readout (or hidden with it)");
            Assert.Greater(T(a.MenuButton).center.x, midX, $"{what}: menu not on the right");
            Assert.Less(T(a.MenuButton).center.y, midY, $"{what}: menu not at the top");
            // the debug button: development builds and the editor (where these tests run) only
            Assert.AreEqual(HudAnchors.DevTools, HudLayoutAudit.Shown(a.DebugButton), $"{what}: debug button outside a dev build");
            Assert.Less(T(a.DebugButton).center.x, midX, $"{what}: debug not on the left");
            Assert.Greater(T(a.DebugButton).center.y, midY, $"{what}: debug not at the bottom");
            var top = a.TopBar;
            while (top.parent != null) top = top.parent;
            Assert.IsNull(top.Q(className: "ha-version"), $"{what}: version shown to players (the debug readout has it)");
            StringAssert.Contains(HudAnchors.BuildStamp, a.VersionLine, $"{what}: no build stamp on the readout's version line");
            Assert.GreaterOrEqual(a.MenuButton.resolvedStyle.height, MinTopButton, $"{what}: menu button under 104");
        }

        // ------------------------------------------------------------------------------------------ main menu
        static readonly string LongRules = "8 runners start on narrow 1m x 1m pedestals. Gusts and falling cubes grow every round. " +
                                           "The last runner to keep base equilibrium without stepping off wins the heat.";

        static List<MainMenuController.MenuEvent> MenuEvents() => new[]
        {
            (1, "The Iron Pedestal"), (5, "The Gust Gauntlet"), (8, "30m All Fours"), (9, "The Inverted Sprint"),
            (10, "Crab Shuffle Relay"), (11, "Slalom Sprint"), (12, "The 360 Turntable"), (13, "Steeplechase Jog"),
            (19, "Terminal Velocity Sprint"), (22, "Emergency Brake"), (23, "The Trench Crawl"),
        }.Select(e => new MainMenuController.MenuEvent
        {
            number = e.Item1 + 70, name = e.Item2, rules = LongRules, brain = "rung2", scene = "Event_Test", lineup = Array.Empty<string>(),
        }).ToList();

        MainMenuController MakeMenu(int w, int h, Rect safe)
        {
            var doc = MakeDocument(w, h, safe, AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(MenuUxml));
            var menu = doc.gameObject.AddComponent<MainMenuController>();
            menu.events = MenuEvents();
            doc.gameObject.SetActive(true);
            Layout(doc);
            menu.Populate();
            Layout(doc);
            menu.FitSafeArea();
            Layout(doc);
            return menu;
        }

        static void Call(object o, string method) =>
            o.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Invoke(o, null);

        /// <summary>One test runs a check on every phone (the EditMode suite is capped at 100 runner cases); each phone
        /// is cleaned up like its own test and every failing phone is named.</summary>
        void EveryPhone(Action<string, int, int, Rect> check) =>
            Sweep.Each(Phones.Cast<object[]>(), p => (string)p[0], p => check((string)p[0], (int)p[1], (int)p[2], (Rect)p[3]), CleanUp);

        [Test]
        public void Menu_OneViewport() => EveryPhone(MenuOn);

        void MenuOn(string phone, int w, int h, Rect safe)
        {
            var menu = MakeMenu(w, h, safe);
            var doc = menu.GetComponent<UIDocument>();
            var root = doc.rootVisualElement.Q<VisualElement>("root");
            var bounds = SafeInPanel(doc);
            // the backdrop (menu-root) and the overlay layer fill the whole screen on purpose (the safe-area strips take
            // the menu colour); the content column and whatever the overlay shows must stay inside the safe area
            List<string> Audit() => HudLayoutAudit.Check(root.Q("panel"), bounds, 28f)
                .Concat(root.Q("overlay").Children().SelectMany(c => HudLayoutAudit.Check(c, bounds, 28f))).ToList();
            AssertClean($"{phone} menu", Audit());
            AssertAnchors($"{phone} menu", menu.Anchors, bounds);

            // every event tile fully visible and tappable (≥ 104 tall)
            var tiles = root.Query<Button>(className: "event-button").ToList();
            Assert.AreEqual(11, tiles.Count);
            foreach (var t in tiles) Assert.GreaterOrEqual(t.layout.height, 104f, $"{phone}: event tile under 104");

            // the field: one row of 8 entrant slots (one per lane), every one holding a roster character, nothing cut off
            var entrants = root.Query<Button>(className: "entrant").ToList();
            Assert.AreEqual(EventCompetition.EntrantCount, entrants.Count, $"{phone}: entrant slots");
            var rows = entrants.GroupBy(t => Mathf.RoundToInt(t.worldBound.yMin)).OrderBy(g => g.Key).ToList();
            Assert.AreEqual(1, rows.Count, $"{phone}: entrant rows");
            Assert.IsTrue(rows.All(g => g.Count() == EventCompetition.HeatSize), $"{phone}: 8 entrants in the row");
            // portrait shows the short code ("ZOM"); landscape has room for the whole name ("ZOMBIE")
            var codes = MeetLineup.Roster.Select(MainMenuController.ShortName).ToArray();
            foreach (var t in entrants)
            {
                Assert.GreaterOrEqual(t.layout.height, MinButton, $"{phone}: entrant slot under 104 tall");   // --po-btn, snapped to the pixel grid (one device pixel of slack, like every other 104 check)
                var labels = t.Query<Label>().ToList();
                Assert.Contains(labels[1].text, codes.Concat(MeetLineup.Roster).ToArray(), $"{phone}: entrant slot without a character");
                foreach (var l in labels)
                {
                    float need = l.MeasureTextSize(l.text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).x;
                    Assert.LessOrEqual(need, l.contentRect.width + 1f, $"{phone}: entrant label '{l.text}' cut");
                }
            }
            foreach (var g in rows)                                 // each heat row holds every character at least once
            {
                var shown = g.Select(t => t.Query<Label>().ToList()[1].text).ToList();
                Assert.IsTrue(MeetLineup.Roster.All(r => shown.Contains(r) || shown.Contains(MainMenuController.ShortName(r))),
                    $"{phone}: a row misses a character");
            }

            // no ★ button: GAUNTLET · RUN ALL · PLAY; the world-record line (always there) is the records toggle
            Assert.IsNull(root.Q<Button>("recordsButton"), $"{phone}: the ★ records button is back");
            Assert.AreEqual(3, root.Q(className: "action-row").Query<Button>().ToList().Count, $"{phone}: action row");
            var wrLine = root.Q<Label>("eventRecord");
            Assert.IsTrue(HudLayoutAudit.Shown(wrLine) && wrLine.text.StartsWith("★ WORLD RECORD"), $"{phone}: no world-record line");
            Call(menu, "ToggleRecords");                            // a tap on the record line: marks on the tiles + top 5 in the detail
            Call(menu, "ToggleGauntlet");
            Layout(doc);
            AssertClean($"{phone} menu (records + gauntlet)", Audit());
            Assert.IsTrue(HudLayoutAudit.Shown(wrLine), $"{phone}: the record line hides with the top 5 (it toggles them back)");

            Call(menu.Anchors, "ToggleSheet");                      // TR button: the bottom sheet, Actions tab
            Layout(doc);
            Assert.IsTrue(menu.Anchors.SheetOpen);
            AssertClean($"{phone} menu (sheet: actions)", Audit());
            AssertSheet($"{phone} menu", menu.Anchors, root, bounds);

            menu.Anchors.ShowTab(HudAnchors.SettingsTab);           // every option on one page
            Layout(doc);
            AssertClean($"{phone} menu (sheet: settings)", Audit());
            AssertSheet($"{phone} menu", menu.Anchors, root, bounds);
            // 11 player options; Vibrate only on a phone, AI talk only with an API key (Shapes, Debug, Log: the readout)
            var chips = root.Query<Button>(className: "ha-set").ToList();
            Assert.AreEqual(11 + (Application.isMobilePlatform ? 1 : 0) + (AiCommentator.HasKey ? 1 : 0), chips.Count, $"{phone}: settings chips");
            Assert.IsFalse(chips.Any(c => c.Q<Label>().text is "Shapes" or "Debug" or "Log"), $"{phone}: a developer switch in Settings");
            foreach (var c in chips)
            {
                Assert.GreaterOrEqual(c.resolvedStyle.height, MinButton, $"{phone}: settings chip under 104");
                foreach (var l in c.Query<Label>().ToList())      // caption and value fit their chip (no clipped text)
                    Assert.LessOrEqual(l.worldBound.width, c.worldBound.width + 1f, $"{phone}: '{l.text}' wider than its chip");
            }

            menu.Anchors.CloseSheet();
            Layout(doc);
            Assert.IsFalse(menu.Anchors.SheetOpen);
            Assert.IsFalse(HudLayoutAudit.Shown(root.Q(className: "ha-scrim")), $"{phone}: scrim left on after Close");

            // after a GAUNTLET / RUN ALL series: the Series results card, every entrant on one screen, OK dismisses it
            try
            {
                MeetLineup.LastSeries = SeriesResult.Build(SeriesResult.RunAllMode, 11,
                    new[] { "MATT", "ZOMBIE", "GRANDMA", "KIM", "TONG", "GRANDMA", "MATT", "ZOMBIE" },
                    new[] { 58, 61, 104, 33, 72, 90, 12, 47 }, new[] { 1, 2, 6, 0, 1, 1, 0, 0 },
                    _ => 1000f, a => a == "KIM" ? 984.4f : 1012.6f);
                menu.ShowSeriesCard();
                Layout(doc);
                menu.FitSafeArea();
                Layout(doc);
                var card = root.Q(className: "sr-card");
                Assert.IsTrue(menu.SeriesCardShown && HudLayoutAudit.Shown(card), $"{phone}: no series results card");
                AssertClean($"{phone} menu (series results)", Audit());
                var seriesRows = card.Query(className: "sr-row").ToList().Where(r => !r.ClassListContains("sr-head")).ToList();
                Assert.AreEqual(EventCompetition.EntrantCount, seriesRows.Count, $"{phone}: series results rows");
                Assert.IsTrue(seriesRows[0].ClassListContains("sr-row--gold") && seriesRows[2].ClassListContains("sr-row--bronze"), $"{phone}: no medal rows");
                foreach (var l in card.Query<Label>().ToList().Where(l => !l.ClassListContains("sr-c-name")))
                {
                    float need = l.MeasureTextSize(l.text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).x;
                    Assert.LessOrEqual(need, l.contentRect.width + 1f, $"{phone}: series results label '{l.text}' cut");
                }
                var ok = card.Q<Button>(className: "sr-ok");
                Assert.GreaterOrEqual(ok.resolvedStyle.height, MinTopButton, $"{phone}: series results OK under 104");
                Click(ok);
                Layout(doc);
                Assert.IsNull(MeetLineup.LastSeries, $"{phone}: the series result survived OK");
                Assert.IsFalse(menu.SeriesCardShown, $"{phone}: the card stayed after OK");
                Assert.IsNull(root.Q(className: "sr-card"), $"{phone}: the card stayed after OK");
            }
            finally { MeetLineup.LastSeries = null; }
        }

        /// <summary>The sheet is in thumb reach (the lower half of the screen), sits above the
        /// bottom bar, and its scrim is up behind it.</summary>
        static void AssertSheet(string what, HudAnchors a, VisualElement root, Rect bounds)
        {
            var sheet = root.Q(className: "ha-sheet");
            Assert.IsTrue(HudLayoutAudit.Shown(root.Q(className: "ha-scrim")), $"{what}: no scrim behind the sheet");
            Assert.LessOrEqual(sheet.worldBound.yMax, a.BottomBar.worldBound.yMin + 1f, $"{what}: sheet over the bottom bar");
            Assert.Greater(sheet.worldBound.center.y, bounds.center.y, $"{what}: sheet not in the lower half");
            foreach (var b in sheet.Query<Button>().ToList())
                Assert.GreaterOrEqual(b.resolvedStyle.height, MinButton, $"{what}: sheet button '{b.text}' under 104");
        }

        /// <summary>One event number everywhere: the HUD's "Event 5" (the canonical number the scene serialises) becomes
        /// the number on the menu tile once the menu has registered its catalogue.</summary>
        [Test]
        public void Hud_Subtitle_UsesTheMenusEventNumber()
        {
            try
            {
                Assert.AreEqual("Event 5", BroadcastHud.DisplaySubtitle("Event 5", 5), "no catalogue yet: unchanged");
                MeetLineup.SetDisplayNumbers(new[] { (5, 3), (19, 12) });
                Assert.AreEqual("Event 03", BroadcastHud.DisplaySubtitle("Event 5", 5));
                Assert.AreEqual("Event 12 · last one standing", BroadcastHud.DisplaySubtitle("Event 19 · last one standing", 19));
                Assert.AreEqual("Event 03", BroadcastHud.DisplaySubtitle(BroadcastHud.DisplaySubtitle("Event 5", 5), 5), "applied twice");
            }
            finally { MeetLineup.SetDisplayNumbers(Array.Empty<(int, int)>()); }
        }

        // ------------------------------------------------------------------------------------------ broadcast HUD
        sealed class FakeBoard : IBroadcastBoard
        {
            public BoardPhase BoardState { get; set; }
            public int Heat { get; set; }
            public bool HoldStart { get; set; }
            public string SubtitleExtra => "84.39 m · peak 1 s speed";
            public string ClockLine => "22.86 s";
            public string InfoLine => "leader 86.8 / 84.4 m";
            public string Banner => BoardState == BoardPhase.Ready ? "3" : BoardState == BoardPhase.Result ? "L5 WINS" : "";
            public IEnumerable<(int place, string name, string result, bool bad, PolicyRunner runner)> Rows =>
                Enumerable.Range(0, EventCompetition.HeatSize).Select(i => (BoardState == BoardPhase.Result ? i + 1 : 0, $"L{i + 1}",
                    i == 7 ? "FELL 12.3 s" : $"{86.8 - i * 0.4:0.0} m · {4.05 - i * 0.01:0.00} m/s", i == 7, (PolicyRunner)null));
            public bool TryWinningMark(out double value, out bool lowerIsBetter, out string text)
            { value = 4.05; lowerIsBetter = false; text = "4.05 m/s"; return BoardState == BoardPhase.Result; }
            public void Restart() { }
        }

        (BroadcastHud hud, UIDocument doc, FakeBoard board) MakeHud(int w, int h, Rect safe)
        {
            var doc = MakeDocument(w, h, safe, null);
            var hud = doc.gameObject.AddComponent<BroadcastHud>();       // not ExecuteAlways: built by hand below
            hud.style = AssetDatabase.LoadAssetAtPath<StyleSheet>(HudUss);
            hud.title = "TERMINAL VELOCITY";
            hud.subtitle = "Event 19";
            hud.eventNumber = TestEvent;
            hud.version = "v0 · test";
            var board = new FakeBoard();
            hud.BoardOverride = board;
            doc.gameObject.SetActive(true);
            hud.Build();
            Layout(doc);
            return (hud, doc, board);
        }

        static void Settle(BroadcastHud hud, UIDocument doc)
        {
            for (int i = 0; i < 3; i++) { hud.Refresh(); Layout(doc); hud.FitToScreen(); Layout(doc); }
        }

        [Test]
        public void Hud_OneViewport_EveryPhase() => EveryPhone(HudOn);

        void HudOn(string phone, int w, int h, Rect safe)
        {
            Gauntlet.Abandon();                                     // a single event (a Play session stopped mid-gauntlet leaves the static set)
            var (hud, doc, board) = MakeHud(w, h, safe);
            var bounds = SafeInPanel(doc);
            float Gap() => hud.Hole.worldBound.height / hud.Frame.worldBound.height;

            foreach (var (phase, expanded, minGap) in new[]
                     {
                         (BoardPhase.Ready, false, 0.6f), (BoardPhase.Live, false, 0.6f), (BoardPhase.Live, true, 0.5f),
                         (BoardPhase.Result, false, 0.55f), (BoardPhase.Result, true, 0.45f),
                     })
            {
                board.BoardState = phase;
                hud.Expanded = expanded;
                Settle(hud, doc);
                string what = $"{phone} HUD {phase}{(expanded ? " (all 8)" : "")}";
                AssertClean(what, HudLayoutAudit.Check(hud.Frame, bounds, 28f));
                AssertAnchors(what, hud.Anchors, bounds);
                Assert.GreaterOrEqual(Gap(), minGap, $"{what}: camera gap {Gap():P0} < {minGap:P0}");
                Assert.AreEqual(bounds.width, hud.Frame.worldBound.width, 1f, $"{what}: frame not fitted to the safe width");
                Assert.AreEqual(bounds.yMin, hud.Frame.worldBound.yMin, 1f, $"{what}: frame not at the safe top");
                Assert.AreEqual(bounds.yMax, hud.Frame.worldBound.yMax, 1f, $"{what}: frame not at the safe bottom");
            }
            // the result is shown in place: no overlay card, the primary action in the bottom bar
            Assert.IsNull(hud.Frame.Q(className: "bh-card"), "result card overlay is back");
            var primary = hud.Anchors.BottomCentre.Q<Button>(className: "bh-btn-primary");
            Assert.IsTrue(HudLayoutAudit.Shown(primary), "no primary action at the result");
            Assert.GreaterOrEqual(primary.resolvedStyle.height, MinTopButton);

            // single event: one heat only — the board's restart is held and the match card comes up (OK → main menu)
            var match = hud.Frame.Q(className: "bh-match");
            Assert.IsFalse(HudLayoutAudit.Shown(match), "match card before the result phase is over");
            board.Heat++;
            board.BoardState = BoardPhase.Ready;
            Settle(hud, doc);
            Assert.IsTrue(board.HoldStart, "the heat after a single event's heat is not held");
            Assert.IsTrue(HudLayoutAudit.Shown(match), "no match card after a single event's heat");
            int ShownRows() => match.Query(className: "bh-row").ToList().Count(HudLayoutAudit.Shown);
            Assert.AreEqual(EventCompetition.HeatSize, ShownRows(), "match card places");
            foreach (var b in match.Query<Button>().ToList())
                Assert.GreaterOrEqual(b.resolvedStyle.height, MinButton, $"match card button '{b.text}' under 104");
            AssertClean($"{phone} HUD match card", HudLayoutAudit.Check(hud.Frame, bounds, 28f));
            // result, telemetry and replay are one card: the Telemetry tab swaps the 8 rows in place
            Click(match.Query<Button>().ToList().First(b => b.text == "Telemetry"));
            Settle(hud, doc);
            Assert.AreEqual(EventCompetition.HeatSize, ShownRows(), "match card telemetry rows");
            Assert.IsTrue(match.Query<Label>().ToList().Any(l => HudLayoutAudit.Shown(l) && l.text.Contains("no telemetry")), "telemetry tab not shown");
            AssertClean($"{phone} HUD match card (telemetry)", HudLayoutAudit.Check(hud.Frame, bounds, 28f));
            Assert.IsNotNull(match.Query<Button>().ToList().FirstOrDefault(b => b.text == "Replay"), "no Replay on the match card");

            Call(hud.Anchors, "ToggleSheet");                       // the one sheet comes up over the card
            Settle(hud, doc);
            AssertClean($"{phone} HUD sheet: actions", HudLayoutAudit.Check(hud.Frame, bounds, 28f));
            AssertSheet($"{phone} HUD", hud.Anchors, hud.Frame, bounds);
            var scrim = hud.Frame.Q(className: "ha-scrim");
            Assert.Greater(hud.Frame.IndexOf(scrim), hud.Frame.IndexOf(match), $"{phone}: the scrim is under the match card");
            hud.Anchors.ShowTab(HudAnchors.SettingsTab);
            Settle(hud, doc);
            AssertClean($"{phone} HUD sheet: settings", HudLayoutAudit.Check(hud.Frame, bounds, 28f));
            AssertSheet($"{phone} HUD", hud.Anchors, hud.Frame, bounds);
        }

        // ------------------------------------------------------------------------------------------ debug readout
        /// <summary>The readout (open, then its placement and text settle over a few ticks) and its laid-out document.</summary>
        static void TickDebug(HudAnchors a, UIDocument doc)
        {
            for (int i = 0; i < 3; i++) { a.Tick(); Layout(doc); }
        }

        /// <summary>The readout's text fits its label: no line cut at the bottom of the box.</summary>
        static void AssertDebugTextFits(string what, HudAnchors a)
        {
            var t = a.DebugPanel;
            float need = t.MeasureTextSize(t.text, t.contentRect.width, VisualElement.MeasureMode.Exactly, 0, VisualElement.MeasureMode.Undefined).y;
            Assert.LessOrEqual(need, t.contentRect.height + 1f, $"{what}: the readout's text is cut ('{t.text}')");
        }

        /// <summary>Debug readout + match card: the readout docks in the free band beside the card (compact, the four
        /// readings first, the toggles in view), never over it; the full text comes back when the card closes.</summary>
        [TestCase("1080x1920", 1080, 1920)]
        [TestCase("1080x2400", 1080, 2400)]
        [TestCase("Landscape1600x836", 1600, 836)]
        public void Hud_DebugReadout_NeverCoversTheMatchCard(string phone, int w, int h)
        {
            Gauntlet.Abandon();
            bool wasOn = HudAnchors.DebugOn;
            try
            {
                var (hud, doc, board) = MakeHud(w, h, new Rect(0f, 0f, 1f, 1f));
                board.BoardState = BoardPhase.Result;
                Settle(hud, doc);
                board.Heat++;
                board.BoardState = BoardPhase.Ready;
                Settle(hud, doc);
                var match = hud.Frame.Q(className: "bh-match");
                Assert.IsTrue(HudLayoutAudit.Shown(match), $"{phone}: no match card");
                var a = hud.Anchors;
                HudAnchors.DebugOn = true;
                TickDebug(a, doc);

                var box = a.DebugBox;
                bool portrait = h > w;
                if (portrait) Assert.IsTrue(HudLayoutAudit.Shown(box), $"{phone}: no room for the readout beside the match card");
                if (HudLayoutAudit.Shown(box))
                {
                    Assert.IsFalse(box.worldBound.Overlaps(match.worldBound), $"{phone}: readout {box.worldBound} over the match card {match.worldBound}");
                    Assert.LessOrEqual(box.worldBound.yMax, a.BottomBar.worldBound.yMin + 1f, $"{phone}: readout over the bottom bar");
                    Assert.IsTrue(box.ClassListContains("ha-debug--compact"), $"{phone}: readout not compact beside the card");
                    var tools = box.Q(className: "ha-debug-tools");
                    Assert.LessOrEqual(tools.worldBound.yMax, box.worldBound.yMax + 1f, $"{phone}: the developer toggles are cut");
                    AssertDebugTextFits($"{phone} (card)", a);
                }
                if (portrait) StringAssert.StartsWith("FPS", a.DebugPanel.text, $"{phone}: the compact readout lost its first reading");

                match.style.display = DisplayStyle.None;            // the card closes: the full readout again
                TickDebug(a, doc);
                Assert.IsTrue(HudLayoutAudit.Shown(box), $"{phone}: readout hidden without a card");
                Assert.IsFalse(box.ClassListContains("ha-debug--compact"), $"{phone}: readout still compact");
                StringAssert.Contains(a.VersionLine, a.DebugPanel.text, $"{phone}: the full readout is not back");
                Assert.GreaterOrEqual(box.worldBound.yMin, hud.Hole.worldBound.yMin - 1f, $"{phone}: readout over the top dock");
            }
            finally { HudAnchors.DebugOn = wasOn; }
        }

        /// <summary>Menu: the readout sits in the 300-unit detail box; it is capped at the box, so its first line (and the
        /// toggles) stay in view and only the bottom of its text is cut.</summary>
        [Test]
        public void Menu_DebugReadout_KeepsItsFirstLineInTheDetailBox()
        {
            bool wasOn = HudAnchors.DebugOn;
            try
            {
                var menu = MakeMenu(1080, 1920, new Rect(0f, 0f, 1f, 1f));
                var doc = menu.GetComponent<UIDocument>();
                var a = menu.Anchors;
                HudAnchors.DebugOn = true;
                TickDebug(a, doc);
                var box = a.DebugBox;
                var detail = box.parent.worldBound;
                Assert.IsTrue(HudLayoutAudit.Shown(box), "no readout on the menu");
                Assert.GreaterOrEqual(box.worldBound.yMin, detail.yMin - 1f, $"readout {box.worldBound} taller than its box {detail}");
                Assert.GreaterOrEqual(a.DebugPanel.worldBound.yMin, detail.yMin - 1f, "the readout's first line is clipped");
                Assert.LessOrEqual(box.Q(className: "ha-debug-tools").worldBound.yMax, detail.yMax + 1f, "the developer toggles are clipped");
                StringAssert.StartsWith("FPS", a.DebugPanel.text);
            }
            finally { HudAnchors.DebugOn = wasOn; }
        }

        /// <summary>A tap, as the UI sees it (edit mode has no pointer): the button's own submit.</summary>
        static void Click(Button b)
        {
            using var e = NavigationSubmitEvent.GetPooled();
            e.target = b;
            b.SendEvent(e);
        }
    }
}
