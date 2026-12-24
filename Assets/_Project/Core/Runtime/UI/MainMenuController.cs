using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace PoOlympic
{
    /// <summary>
    /// Main menu (UI Toolkit, Assets/_Project/UI/MainMenu.uxml) — one viewport, nothing scrolls (UI consolidation
    /// 2026-09-29):
    ///   HudAnchors frame  TL LINEUP + the lineup / gauntlet status · TC FPS (debug readout open) · TR menu → the
    ///                     bottom sheet (one page: Undo, Shuffle lineup, then the settings; Escape closes it) · BL debug
    ///                     (dev builds: Tab overlay); demo mode starts on its own after IdleDemoSeconds; bottom centre: the last gauntlet / RUN ALL champion (one line) and the
    ///                     demo season (the game name and version are drawn by the web page)
    ///   series results    after a gauntlet / RUN ALL series (not demo): a modal card over the menu (MeetLineup.LastSeries)
    ///                     — every entrant ranked with points, event wins and rating before → after; OK or Escape
    ///                     dismisses it for good
    ///   landscape         wider than tall: the column widens and the event grid gets twice the columns
    ///   roster            the roster grid (RosterGridView) from Data/Resources/RosterManifest.json, validated against
    ///                     MeetLineup.Roster: one fixed-size slot per manifest slot (name, lanes held, Elo badge,
    ///                     archetype, validation dot; empty slots read Unassigned / Locked / Loading…);
    ///                     tap an athlete = that athlete in all 8 entrant slots
    ///   entrants          one row of 8: the field every event is run with, one athlete per lane (the roster's
    ///                     characters, repeated as needed — a repeat keeps its lane label, e.g. L2 and L6 for two
    ///                     MATTs); tap a slot = the next athlete in it.
    ///                     An empty slot reads "BYE".
    ///   events            full catalogue numbered 01–16 (the one number the player sees: the HUD shows it too)
    ///   detail            the selected event: name, rules and its world record line; tapping the record line shows
    ///                     its all-time top 5 instead of the rules (and every event's world record on its tile: the
    ///                     old records board), tapping it again goes back
    ///   actions           GAUNTLET (tapping events builds an ordered series, Gauntlet; one heat per event with
    ///                     entrants 1-8) · RUN ALL (MeetSeries: every playable event with the 8 entrants, unattended,
    ///                     to one winner) · PLAY (the selected event / the gauntlet)
    /// Runs in edit mode too, so the full layout shows in the Game view / Device Simulator without entering Play mode.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(UIDocument))]
    public class MainMenuController : MonoBehaviour
    {
        [Serializable]
        public class MenuEvent
        {
            public int number;        // canonical event ID used for scene and record lookups
            public int displayNumber;
            public string name;
            public string rules;
            public string brain;
            public string scene;   // scene name in Build Settings
            public string[] lineup; // athlete per lane in the built scene (MATT / ZOMBIE); scenes are built per lineup
            [Tooltip("Eight random entrants (one per lane) from the current agent roster; duplicates are allowed.")]
            public string[] participants;
            [Tooltip("Roster athletes the event scene holds (empty = the whole roster). An athlete without a brain for " +
                     "the event sits out: LaneLineup runs the first of these in that lane.")]
            public string[] bodies;
        }

        public List<MenuEvent> events = new();
        [Tooltip("Event tiles per row of the grid.")]
        public int columns = 3;
        /// <summary>Seconds without a tap / key before demo mode starts on its own (0 = never): ShowcaseSettings asset.</summary>
        public static float IdleDemoSeconds => ShowcaseSettings.Current.idleDemoSeconds;
        /// <summary>Idle time on the menu; frames longer than 0.25 s are not counted (IdleClock).</summary>
        readonly IdleClock _idle = new();

        readonly string[] _entrants = new string[EventCompetition.EntrantCount];
        /// <summary>The field picked in the menu, kept across the event scenes (the menu scene is reloaded).</summary>
        static string[] _savedEntrants;

        /// <summary>The roster manifest once loaded (parsed + validated), kept across menu visits; the slot count of the
        /// last load sizes the Loading placeholders so the grid does not change shape when it arrives.</summary>
        static RosterManifest.Report _roster;
        static int _rosterSlots;
        RosterGridView _grid;
        ResourceRequest _rosterLoad;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _savedEntrants = null; _roster = null; _rosterSlots = 0; }

        readonly List<(Button tile, Label name)> _slots = new();
        readonly List<Button> _eventButtons = new();
        readonly List<Label> _orderBadges = new();
        readonly List<Label> _marks = new();
        readonly List<MenuEvent> _gauntlet = new();
        bool _gauntletMode, _recordsMode;
        string _catFilter = "ALL";
        Button _gauntletButton, _runAllButton, _play, _quickShuffle, _quickUndo;
        readonly List<(string key, Button btn)> _catChips = new();
        VisualElement _root, _panel, _slotsRoot, _detail, _recordTop, _overlay, _seriesLayer, _catBar;
        MenuEvent _selected;
        Label _rules, _eventRecord, _eventTitle, _last;
        HudAnchors _anchors;

        public HudAnchors Anchors => _anchors;

        void OnEnable()
        {
            _idle.Reset();
            GameSettings.Changed -= OnSettingsChanged;
            GameSettings.Changed += OnSettingsChanged;
            AgentElo.Changed -= OnEloChanged;
            AgentElo.Changed += OnEloChanged;
            Populate();
        }

        void OnDisable()
        {
            GameSettings.Changed -= OnSettingsChanged;
            AgentElo.Changed -= OnEloChanged;
        }

        void OnEloChanged()
        {
            if (_roster != null && _grid != null) ShowRoster();
            if (_detail != null) UpdateStatus();
        }

        /// <summary>Settings › Erase wipes the records and the demo season: the tiles, the record line and the
        /// bottom line follow.</summary>
        void OnSettingsChanged()
        {
            if (_anchors == null || _detail == null) return;
            RefreshRecords();
            UpdateStatus();
        }

        void Update()
        {
            if (Application.isPlaying) IdleDemo();
            // Escape (Android back arrives as Escape) dismisses the series results card, else closes the sheet
            if (Application.isPlaying && Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
            {
                if (SeriesCardShown) DismissSeriesCard();
                else if (_anchors != null && _anchors.SheetOpen) _anchors.CloseSheet();
            }
            // the UIDocument rebuilds its tree when its assets reload: repopulate when our elements are gone
            if (_slotsRoot == null || _slotsRoot.panel == null || _slotsRoot.childCount == 0) Populate();
            if (_anchors == null) return;
            if (Wide != _wide) { Populate(); return; }      // orientation changed: the grid is rebuilt for it
            _anchors.Tick();
            FitSafeArea();
        }

        bool _wide;
        /// <summary>Landscape panel (wider than tall by 20 %+).</summary>
        bool Wide
        {
            get
            {
                var full = _root?.panel?.visualTree.layout ?? Rect.zero;
                return !float.IsNaN(full.width) && full.height > 1f && full.width > full.height * 1.2f;
            }
        }

        /// <summary>Demo mode after IdleDemoSeconds without a tap, click, key, gamepad button, mouse move or scroll; never
        /// while the sheet is open (someone reading the settings is not idle).</summary>
        void IdleDemo()
        {
            if (DemoRunner.AnyInput(held: true) || DemoRunner.PointerActivity() || (_anchors != null && _anchors.SheetOpen)) _idle.Reset();
            else if (IdleDemoSeconds > 0f && !DemoMode.Active && !MeetSeries.Active && _idle.Advance(Time.unscaledDeltaTime) > IdleDemoSeconds) StartDemo();
        }

        /// <summary>Endless gauntlet of every playable event with random lineups (DemoMode); scenes with a fixed
        /// lineup are left out (their lineup would not match the random one).</summary>
        public void StartDemo()
        {
            if (!Application.isPlaying) return;
            _idle.Reset();
            MeetLineup.LastSeries = null;                // an unattended card gives way to the demo (no card after it)
            DemoMode.Begin(events.Where(e => IsPlayable(e) && !FixedLineup(e))
                .Select(e => (e.number, e.scene)));
        }

        /// <summary>Keep the column inside the safe area (status bar, camera cut-out, navigation bar).</summary>
        public void FitSafeArea()
        {
            var full = _root?.panel?.visualTree.layout ?? Rect.zero;
            if (float.IsNaN(full.width) || full.width <= 1f) return;
            var safe = HudAnchors.SafeRectIn(full.size);
            _root.style.paddingLeft = safe.xMin;
            _root.style.paddingTop = safe.yMin;
            _root.style.paddingRight = Mathf.Max(0f, full.width - safe.xMax);
            _root.style.paddingBottom = Mathf.Max(0f, full.height - safe.yMax);
            if (_seriesLayer == null) return;            // the card's full-bleed layer keeps the card in the safe area
            _seriesLayer.style.paddingLeft = safe.xMin;
            _seriesLayer.style.paddingTop = safe.yMin;
            _seriesLayer.style.paddingRight = Mathf.Max(0f, full.width - safe.xMax);
            _seriesLayer.style.paddingBottom = Mathf.Max(0f, full.height - safe.yMax);
        }

        public void Populate()
        {
            var doc = GetComponent<UIDocument>();
            var root = doc != null ? doc.rootVisualElement : null;
            var slots = root?.Q<VisualElement>("slots");
            if (slots == null) return;
            _root = root.Q<VisualElement>("root") ?? root;
            _panel = root.Q<VisualElement>("panel");
            var roster = root.Q<VisualElement>("roster");
            var grid = root.Q<VisualElement>("eventList");
            var top = root.Q<VisualElement>("anchorTop");
            var bottom = root.Q<VisualElement>("anchorBottom");
            var overlay = root.Q<VisualElement>("overlay");
            _overlay = overlay;
            _seriesLayer = null;                         // cleared with the overlay below
            _detail = root.Q<VisualElement>("detail");
            _rules = root.Q<Label>("eventRules");
            _eventTitle = root.Q<Label>("eventTitle");
            _eventRecord = root.Q<Label>("eventRecord");
            _recordTop = root.Q<VisualElement>("recordTop");
            _catBar = root.Q<VisualElement>("catBar");
            _play = root.Q<Button>("playButton");
            _gauntletButton = root.Q<Button>("gauntletButton");
            _runAllButton = root.Q<Button>("runAllButton");
            _slotsRoot = slots;
            root.style.flexGrow = 1;                     // the document root fills the panel: the column is one viewport tall
            foreach (var v in new[] { slots, roster, grid, top, bottom, overlay, _catBar }) v?.Clear();
            _slots.Clear();
            _eventButtons.Clear();
            _orderBadges.Clear();
            _marks.Clear();
            _catChips.Clear();

            _wide = Wide;
            _root.EnableInClassList("menu-root--wide", _wide);
            _anchors?.DebugBox.RemoveFromHierarchy();           // it lives in the detail box, which Populate keeps
            MeetLineup.SetDisplayNumbers(events.Select(e => (e.number, Shown(e))));
            _anchors = new HudAnchors(top, bottom, overlay, _detail ?? overlay, "LINEUP", "", "v" + Application.version);
            _anchors.SetMenu(MenuItems);
            _anchors.StageHint = () => _selected == null || string.IsNullOrEmpty(_selected.brain) ? "" : $"{_selected.brain} (selected event's brain)";
            // #4: desktop quick Shuffle & Undo pills right beside the menu button (sheet keeps them too)
            _quickShuffle = null;
            _quickUndo = null;
            if (_wide)
            {
                _quickUndo = new Button(UndoLineup) { text = "UNDO", tooltip = "Undo last lineup change" };
                _quickUndo.AddToClassList("menu-quick-btn");
                _anchors.Extra.Add(_quickUndo);
                _quickShuffle = new Button(() =>
                    ChangeLineup(() => Array.Copy(EventCompetition.DrawParticipants(MeetLineup.Roster, new System.Random()), _entrants, _entrants.Length)))
                { text = "SHUFFLE", tooltip = "Randomize all 8 lanes" };
                _quickShuffle.AddToClassList("menu-quick-btn");
                _anchors.Extra.Add(_quickShuffle);
            }
            // #5: desktop category highlight bar (dims non-matching event tiles, zero layout shift)
            if (_catBar != null)
            {
                foreach (var (key, label) in new[] { ("ALL", "ALL EVENTS"), ("BRAWL", "NEW & BRAWL"), ("RACE", "RACES"), ("BAL", "BALANCE") })
                {
                    var k = key;
                    var chip = new Button(() => SetCategory(k)) { text = label };
                    chip.AddToClassList("cat-chip");
                    chip.EnableInClassList("cat-chip--on", _catFilter == k);
                    _catBar.Add(chip);
                    _catChips.Add((k, chip));
                }
            }
            // one field of 8 for every event. Kept from the last visit to the menu; else a fresh draw: every
            // character at least once, the other slots are repeats.
            var field = _savedEntrants != null && _savedEntrants.Length == _entrants.Length &&
                        _savedEntrants.All(a => Array.IndexOf(MeetLineup.Roster, a) >= 0)
                ? _savedEntrants
                : EventCompetition.DrawParticipants(MeetLineup.Roster, new System.Random());
            Array.Copy(field, _entrants, _entrants.Length);
            foreach (var ev in events) ev.participants = _entrants;
            _last = new Label();
            _last.AddToClassList("menu-last");
            _anchors.BottomCentre.Add(_last);

            _grid = new RosterGridView(roster, FillAll);
            ShowRoster();

            for (int k = 0; k < _entrants.Length; k++)
            {
                int slot = k;
                var tile = new Button(() => NextAthlete(slot));
                tile.AddToClassList("entrant");
                tile.Add(MakeLabel($"{k + 1:00}", "entrant-no"));
                var name = MakeLabel("", "entrant-name");
                tile.Add(name);
                slots.Add(tile);
                _slots.Add((tile, name));
            }

            int cols = Mathf.Max(1, _wide ? columns * 2 : columns);
            VisualElement row = null;
            for (int i = 0; i < events.Count || i % cols != 0; i++)
            {
                if (i % cols == 0)
                {
                    row = new VisualElement();
                    row.AddToClassList("event-row");
                    row.EnableInClassList("event-row--gap", i + cols < events.Count);
                    grid.Add(row);
                }
                string gap = i % cols < cols - 1 ? "event-button--gap" : "event-button--end";
                if (i >= events.Count) { var pad = new VisualElement(); pad.AddToClassList("event-button"); pad.AddToClassList(gap); pad.AddToClassList("event-button--empty"); row.Add(pad); continue; }
                var ev = events[i];
                bool playable = IsPlayable(ev);
                var button = new Button(() => SelectEvent(ev))
                {
                    tooltip = playable
                        ? $"{EventCompetition.EntrantCount} athletes, one per lane"
                        : "Coming soon — playable event scene is not built yet."
                };
                button.SetEnabled(playable);
                button.AddToClassList("event-button");
                button.AddToClassList(gap);
                button.EnableInClassList("event-button--coming-soon", !playable);
                button.Add(MakeLabel($"{Shown(ev):00}", "event-number"));
                button.Add(MakeLabel(ev.name, "event-name"));
                var mark = MakeLabel("", "event-mark");
                mark.EnableInClassList("event-mark--unavailable", !playable);
                button.Add(mark);
                var order = MakeLabel("", "event-order");
                order.style.display = DisplayStyle.None;
                button.Add(order);
                row.Add(button);
                _eventButtons.Add(button);
                _orderBadges.Add(order);
                _marks.Add(mark);
            }

            _play.clicked -= Play;
            _play.clicked += Play;
            _gauntletButton.clicked -= ToggleGauntlet;
            _gauntletButton.clicked += ToggleGauntlet;
            _eventRecord.UnregisterCallback<ClickEvent>(OnRecordLine);   // the same label again after a repopulate
            _eventRecord.RegisterCallback<ClickEvent>(OnRecordLine);
            _eventRecord.tooltip = "Tap: the all-time top 5 (and every event's record on its tile)";
            if (_runAllButton != null)
            {
                _runAllButton.clicked -= RunAll;
                _runAllButton.clicked += RunAll;
            }
            RefreshSlots();
            RefreshRecords();
            SelectEvent(events.FirstOrDefault(e => e.number == MeetLineup.EventNumber && IsPlayable(e))
                ?? events.FirstOrDefault(IsPlayable));
            if (Application.isPlaying) ShowSeriesCard();
        }

        // ------------------------------------------------------------------------------------------ series results
        public bool SeriesCardShown => _seriesLayer != null && _seriesLayer.parent != null;

        /// <summary>The Series results card for MeetLineup.LastSeries (nothing if none): a full-bleed layer under the
        /// sheet and the loading veil, the card inside the safe area. Called by Populate in play mode.</summary>
        public void ShowSeriesCard()
        {
            _seriesLayer?.RemoveFromHierarchy();
            _seriesLayer = null;
            var result = MeetLineup.LastSeries;
            if (result == null || _overlay == null) return;
            _seriesLayer = new VisualElement();
            _seriesLayer.AddToClassList("sr-layer");
            _seriesLayer.AddToClassList(HudAnchors.BleedClass);
            _overlay.Insert(0, _seriesLayer);
            var frame = new VisualElement();
            frame.AddToClassList("sr-frame");
            _seriesLayer.Add(frame);
            var card = new VisualElement();
            card.AddToClassList("sr-card");
            frame.Add(card);
            card.Add(MakeLabel("SERIES RESULTS", "sr-title"));
            card.Add(MakeLabel(result.Subtitle, "sr-sub"));
            card.Add(MakeLabel($"Champion: {result.Champion}", "sr-champion"));
            var head = SeriesRow(card, "", "", "ATHLETE", "PTS", "WINS", "ELO", "±");
            head.AddToClassList("sr-head");
            string[] medal = { "gold", "silver", "bronze" };
            foreach (var r in result.Rows)
            {
                var row = SeriesRow(card, r.Place.ToString(), r.Name, $"{r.Name} ({LaneNames.Tag(r.Name, r.Lane)})", r.Points.ToString(),
                                    r.Wins.ToString(), r.EloText, r.DeltaText);
                if (r.Place <= medal.Length) row.AddToClassList("sr-row--" + medal[r.Place - 1]);
                var delta = row.Q<Label>(className: "sr-c-delta");
                delta.EnableInClassList("sr-up", r.Rated && r.EloDelta > 0);
                delta.EnableInClassList("sr-down", r.Rated && r.EloDelta < 0);
            }
            var bar = new VisualElement();
            bar.AddToClassList("sr-bar");
            card.Add(bar);
            var ok = new Button(DismissSeriesCard) { text = "OK", tooltip = "Back to the menu (Escape)" };
            ok.AddToClassList("sr-ok");
            bar.Add(ok);
            FitSafeArea();
        }

        /// <summary>Place · colour chip · name · points · wins · Elo · change (the header row passes captions).</summary>
        static VisualElement SeriesRow(VisualElement parent, string place, string athlete, string name, string points,
                                       string wins, string elo, string delta)
        {
            var row = new VisualElement();
            row.AddToClassList("sr-row");
            row.Add(MakeLabel(place, "sr-c-place"));
            var chip = MakeLabel(athlete == "GRANDPA" ? "P" : (athlete.Length > 0 ? athlete.Substring(0, 1) : ""), "sr-c-chip");
            chip.EnableInClassList("sr-c-chip--none", athlete.Length == 0);
            foreach (var a in MeetLineup.Roster) chip.EnableInClassList("sr-chip--" + a.ToLowerInvariant(), athlete == a);
            row.Add(chip);
            row.Add(MakeLabel(name, "sr-c-name"));
            row.Add(MakeLabel(points, "sr-c-pts"));
            row.Add(MakeLabel(wins, "sr-c-wins"));
            row.Add(MakeLabel(elo, "sr-c-elo"));
            row.Add(MakeLabel(delta, "sr-c-delta"));
            parent.Add(row);
            return row;
        }

        /// <summary>OK / Escape: the card goes, and so does the result (it shows once).</summary>
        public void DismissSeriesCard()
        {
            MeetLineup.LastSeries = null;
            _seriesLayer?.RemoveFromHierarchy();
            _seriesLayer = null;
            _idle.Reset();
        }

        /// <summary>Fill the roster grid: from the cached manifest, or (play mode) Loading… slots while it loads
        /// asynchronously; edit mode loads it at once (the layout shows in the Game view without Play).</summary>
        void ShowRoster()
        {
            if (_roster != null) { _grid.Show(_roster, _wide, AgentElo.GetRoundedElo, LanesHeld, Form); return; }
            if (!Application.isPlaying) { _roster = ValidateRoster(RosterManifest.LoadDefault()); ShowRoster(); return; }
            _grid.ShowLoading(_rosterSlots > 0 ? _rosterSlots : MeetLineup.Roster.Length, _wide);
            if (_rosterLoad != null) return;
            _rosterLoad = Resources.LoadAsync<TextAsset>(RosterManifest.ResourceName);
            _rosterLoad.completed += op =>
            {
                _rosterLoad = null;
                _roster = ValidateRoster(RosterManifest.Parse(((op as ResourceRequest)?.asset as TextAsset)?.text));
                if (this != null && _grid != null) ShowRoster();
            };
        }

        /// <summary>Validate a manifest; a missing one falls back to the build roster (every card says so).</summary>
        static RosterManifest.Report ValidateRoster(RosterManifest m)
        {
            bool missing = m == null;
            m ??= new RosterManifest
            {
                schema = RosterManifest.Schema, slots = MeetLineup.Roster.Length,
                agents = MeetLineup.Roster.Select(id => new RosterManifest.Agent { id = id, displayName = id, archetype = "Athlete", heightM = 1f, massKg = 50f }).ToArray(),
            };
            var report = RosterManifest.Validate(m);
            if (missing) report.Errors.Insert(0, "RosterManifest.json missing: built from the roster");
            foreach (var e in report.Errors) Debug.LogWarning($"[RosterManifest] {e}");
            foreach (var a in report.Agents.Where(a => a.Issues.Count > 0))
                Debug.LogWarning($"[RosterManifest] {a.Agent.id}: {a.State} — {string.Join("; ", a.Issues)}");
            _rosterSlots = report.Slots;
            return report;
        }

        int LanesHeld(string athlete) => _entrants.Count(a => a == athlete);

        /// <summary>"W3" (3 match wins in a row), "L2", or "" before any streak.</summary>
        static string Form(string athlete)
        {
            int k = AgentElo.GetStats(athlete)?.streak ?? 0;
            return k > 0 ? $"W{k}" : k < 0 ? $"L{-k}" : "";
        }

        /// <summary>The field before the last lineup change (menu sheet › Undo); null = nothing to undo.</summary>
        string[] _undo;

        /// <summary>Sheet actions: Undo (after a lineup change) and Shuffle (settings chips sit right underneath).</summary>
        IEnumerable<(string, Action)> MenuItems()
        {
            if (_undo != null) yield return ("Undo last lineup change", UndoLineup);
            yield return ("Shuffle lineup", () =>
                ChangeLineup(() => Array.Copy(EventCompetition.DrawParticipants(MeetLineup.Roster, new System.Random()), _entrants, _entrants.Length)));
        }

        /// <summary>Change the field, keeping the old one for Undo (nothing when the event's scene fixes the lineup).</summary>
        void ChangeLineup(Action change)
        {
            if (LineupFixed) return;
            var before = _entrants.ToArray();
            change();
            if (!before.SequenceEqual(_entrants)) _undo = before;
            RefreshSlots();
        }

        void UndoLineup()
        {
            if (_undo == null || LineupFixed) return;
            Array.Copy(_undo, _entrants, _entrants.Length);
            _undo = null;
            RefreshSlots();
        }

        /// <summary>The selected event's scene holds this athlete (roster scenes: every body with a brain for the event).</summary>
        bool InEvent(string athlete) =>
            _selected?.bodies == null || _selected.bodies.Length == 0 || Array.IndexOf(_selected.bodies, athlete) >= 0;

        /// <summary>Who runs in the event for a picked athlete without a brain for it (LaneLineup's stand-in).</summary>
        string StandIn => _selected?.bodies != null && _selected.bodies.Length > 0 ? _selected.bodies[0] : MeetLineup.Roster[0];

        /// <summary>The selected event's scene fixes the lineup (athlete taps are ignored). Unity serialises a null
        /// array as an empty one, so "any lineup" (roster scenes) arrives here as lineup = [] — only a full 8-lane
        /// lineup is fixed.</summary>
        bool LineupFixed => FixedLineup(_selected);

        static bool FixedLineup(MenuEvent e) => e?.lineup != null && e.lineup.Length > 0 && (e.lineup.Length == 8 || e.lineup.Length == EventCompetition.HeatSize);

        /// <summary>Direct one-tap lane cycling (instant feedback; Undo in the menu sheet).</summary>
        void NextAthlete(int slot)
        {
            if (LineupFixed) return;
            int i = Array.IndexOf(MeetLineup.Roster, _entrants[slot]);
            ChangeLineup(() => _entrants[slot] = MeetLineup.Roster[(i + 1) % MeetLineup.Roster.Length]);
        }

        /// <summary>Direct one-tap roster fill (fills all 8 lanes; Undo in the menu sheet).</summary>
        void FillAll(string athlete)
        {
            if (LineupFixed) return;
            ChangeLineup(() => { for (int k = 0; k < _entrants.Length; k++) _entrants[k] = athlete; });
        }

        void RefreshSlots()
        {
            _savedEntrants = _entrants.ToArray();
            _grid?.UpdateLive(null, LanesHeld);
            for (int k = 0; k < _slots.Count; k++)
            {
                var (tile, name) = _slots[k];
                string a = _entrants[k];
                name.text = _wide && !AgentElo.IsBye(a) ? a : ShortName(a);   // landscape has room for the whole name
                tile.EnableInClassList("entrant--bye", AgentElo.IsBye(a));
                tile.tooltip = $"Lane {k + 1:00}: {(AgentElo.IsBye(a) ? "BYE (empty slot)" : a)} · tap to change";
                foreach (var r in MeetLineup.Roster) tile.EnableInClassList("entrant--" + r.ToLowerInvariant(), a == r);
                tile.EnableInClassList("entrant--sub", a != null && !InEvent(a));   // sits this event out
                tile.EnableInClassList("entrant--fixed", LineupFixed);
            }
            UpdateStatus();
        }

        void ToggleGauntlet()
        {
            _gauntletMode = !_gauntletMode;
            _gauntlet.Clear();
            if (_gauntletMode && _selected != null) _gauntlet.Add(_selected);
            RefreshGauntlet();
        }

        void RefreshGauntlet()
        {
            _gauntletButton.text = _gauntletMode ? $"GAUNTLET {_gauntlet.Count}" : "GAUNTLET";
            _gauntletButton.EnableInClassList("gauntlet-toggle--on", _gauntletMode);
            for (int i = 0; i < _orderBadges.Count && i < events.Count; i++)
            {
                int at = _gauntlet.IndexOf(events[i]);
                _orderBadges[i].style.display = _gauntletMode && at >= 0 ? DisplayStyle.Flex : DisplayStyle.None;
                _orderBadges[i].text = (at + 1).ToString();
                _eventButtons[i].EnableInClassList("event-button--in-gauntlet", _gauntletMode && at >= 0);
            }
            _play.text = _gauntletMode ? $"START SERIES ({_gauntlet.Count})" : "PLAY";
            UpdateStatus();
        }

        void SetCategory(string key)
        {
            _catFilter = key;
            foreach (var (k, b) in _catChips) b.EnableInClassList("cat-chip--on", k == key);
            ApplyCategoryDim();
        }

        static string EventCategory(MenuEvent ev)
        {
            string n = (ev?.name ?? "").ToLowerInvariant();
            if (n.Contains("tug") || n.Contains("sumo") || n.Contains("hourglass") || n.Contains("seesaw")) return "BRAWL";
            if (n.Contains("pedestal") || n.Contains("bridge") || n.Contains("ramp") || n.Contains("rubble") || n.Contains("stair")) return "BAL";
            return "RACE";
        }

        void ApplyCategoryDim()
        {
            for (int i = 0; i < _eventButtons.Count && i < events.Count; i++)
            {
                bool match = _catFilter == "ALL" || EventCategory(events[i]) == _catFilter;
                _eventButtons[i].EnableInClassList("event-button--dim", !match);
            }
        }

        void OnRecordLine(ClickEvent e) => ToggleRecords();

        /// <summary>A tap on the world-record line: its top 5 in place of the rules (and the records on the tiles), or back.</summary>
        void ToggleRecords()
        {
            _recordsMode = !_recordsMode;
            RefreshRecords();
        }

        /// <summary>Records view: every tile shows its event's world record and the detail panel the selected event's
        /// top 5; the record line is always there (its arrow says what a tap does).</summary>
        void RefreshRecords()
        {
            _detail.EnableInClassList("detail--records", _recordsMode);
            var ev = _selected;
            string wr = ev != null && Records.TryGet(ev.number, out _, out var mark) ? mark : "—";
            _eventRecord.text = ev != null ? $"WR  {wr}  ·  {(_recordsMode ? "Hide Top 5 ▴" : "Top 5 ▾")}" : "";
            for (int i = 0; i < _marks.Count && i < events.Count; i++)
            {
                bool playable = IsPlayable(events[i]);
                var top = playable ? Records.Top(events[i].number) : null;
                bool hasMark = playable && top != null && top.Count > 0;
                _marks[i].text = !playable ? "SOON" : hasMark ? top[0].mark : "";
                _marks[i].EnableInClassList("event-mark--none", playable && !hasMark);
                _marks[i].EnableInClassList("event-mark--unavailable", !playable);
                _marks[i].style.display = (!playable || hasMark) ? DisplayStyle.Flex : DisplayStyle.None;
            }
            FillTop5();
        }

        void FillTop5()
        {
            _recordTop.Clear();
            if (_selected == null) return;
            var top = Records.Top(_selected.number);
            if (top.Count == 0) _recordTop.Add(MakeLabel("No mark yet: the first valid winning mark sets it.", "record-top-none"));
            for (int i = 0; i < top.Count; i++)
            {
                var row = new VisualElement();
                row.AddToClassList("record-top-row");
                row.Add(MakeLabel((i + 1).ToString(), "record-top-rank"));
                row.Add(MakeLabel(top[i].mark, "record-top-mark"));
                row.Add(MakeLabel(Records.Holder(top[i]) + (string.IsNullOrEmpty(top[i].body) ? "" : $" · {top[i].body}"), "record-top-who"));
                row.Add(MakeLabel(top[i].date ?? "", "record-top-date"));
                _recordTop.Add(row);
            }
        }

        void SelectEvent(MenuEvent ev)
        {
            if (!IsPlayable(ev)) return;
            if (_gauntletMode && ev != null)
            {
                if (!_gauntlet.Remove(ev)) _gauntlet.Add(ev);   // tap = add to the end / remove
                RefreshGauntlet();
            }
            _selected = ev;
            RefreshSlots();
            int selIdx = events.IndexOf(ev);
            for (int i = 0; i < _eventButtons.Count; i++)
            {
                bool isSel = events[i] == ev;
                _eventButtons[i].EnableInClassList("event-button--selected", isSel);
                var motion = EventDeckMotion.Evaluate(i, selIdx >= 0 ? selIdx : 0, 1f);
                _eventButtons[i].style.scale = new StyleScale(new Scale(new Vector3(motion.Scale, motion.Scale, 1f)));
                _eventButtons[i].style.opacity = motion.Opacity;
            }
            _eventTitle.text = ev != null ? $"{Shown(ev):00}  {ev.name}" : "";
            _rules.text = ev?.rules ?? "";
            ApplyCategoryDim();
            RefreshRecords();
            UpdateStatus();
        }

        /// <summary>RUN ALL: every playable event in turn with the 16 entrants, unattended, to one winner (MeetSeries).
        /// Scenes with a fixed lineup are left out.</summary>
        public void RunAll()
        {
            if (!Application.isPlaying) return;
            Gauntlet.Abandon();
            MeetSeries.Begin(events.Where(e => IsPlayable(e) && !FixedLineup(e))
                .Select(e => new MeetSeries.EventChoice(e.number, e.name, e.scene)), _entrants);
        }

        /// <summary>Entrant tile label: the athlete's first three letters ("GRA", "ZOM"); GRANDPA uses "GPA" to avoid colliding with GRANDMA.</summary>
        public static string ShortName(string athlete)
        {
            if (AgentElo.IsBye(athlete)) return "BYE";
            if (athlete == "GRANDPA") return "GPA";
            return athlete.Length <= 3 ? athlete : athlete.Substring(0, 3);
        }

        void UpdateStatus()
        {
            if (_play == null || _anchors == null) return;
            bool full = _entrants.All(a => a != null);
            bool loadable = _gauntletMode
                ? _gauntlet.Count > 0 && _gauntlet.All(e => IsPlayable(e) && (!Application.isPlaying || Application.CanStreamedLevelBeLoaded(e.scene)))
                : IsPlayable(_selected) && (!Application.isPlaying || Application.CanStreamedLevelBeLoaded(_selected.scene));
            _play.SetEnabled(full && loadable);
            // the status line lives in the title chip (TL): no separate status label under PLAY
            _anchors.Sub.text = _selected == null ? "No playable events"
                : !IsPlayable(_selected) ? $"{Shown(_selected):00} is coming soon"
                : !full ? $"Fill all {EventCompetition.EntrantCount} entrants"
                : !loadable ? $"{_selected.scene} is not in Build Settings"
                : _gauntletMode ? (_gauntlet.Count == 0 ? "Tap events to build gauntlet"
                    : $"Gauntlet {string.Join(" → ", _gauntlet.Select(e => Shown(e).ToString("00")))}")
                : SitOutNote() ?? "Tap a lane to cycle athlete";
            _runAllButton?.SetEnabled(full && events.Any(e => IsPlayable(e) && !FixedLineup(e)));
            _quickUndo?.SetEnabled(_undo != null && !LineupFixed);
            _quickShuffle?.SetEnabled(!LineupFixed);
            // #8: compact single-line summary on wide desktop; wraps cleanly on narrow portrait
            string final = MeetLineup.LastChampion.Length > 0 ? $"Last series: {MeetLineup.LastChampion} champion" : "";
            string leadBody = _entrants.FirstOrDefault(a => !string.IsNullOrEmpty(a)) ?? MeetLineup.Roster[0];
            var radar = BioRadarMetrics.Compute(0.9f, 0.35f, 3.8f, AgentElo.GetElo(leadBody));
            string bioLine = $"{leadBody} headroom {radar.TorqueHeadroom01 * 100f:0}% · weather {GameSettings.WeatherLabel}";
            if (PoOlympicLiveHub.Rivalries.Count > 0) bioLine += $" · memory {PoOlympicLiveHub.Rivalries.Count}";
            string demoLine = DemoSeason.SeriesPlayed > 0 ? DemoSeason.Summary() : "";
            if (_wide)
            {
                string shortDemo = DemoSeason.SeriesPlayed > 0 ? $"Demo: {DemoSeason.SeriesPlayed} series · " : "";
                _last.text = $"{shortDemo}{bioLine}" + (final.Length > 0 ? $" · {final}" : "");
            }
            else
            {
                _last.text = string.Join("\n", new[] { final, demoLine, bioLine }.Where(s => s.Length > 0));
            }
        }

        /// <summary>The event's number as the player sees it (01-16: the tile, the HUD, the gauntlet line).</summary>
        int Shown(MenuEvent e) => e == null ? 0 : e.displayNumber > 0 ? e.displayNumber : events.IndexOf(e) + 1;

        /// <summary>"GRANDMA → MATT here" when picked athletes have no brain for the selected event (their lane tiles are
        /// dimmed), "MATT-only event" when the scene holds one body; null when everyone picked takes part.</summary>
        string SitOutNote()
        {
            var sitting = _entrants.Where(a => a != null && !InEvent(a)).Distinct().ToArray();
            if (sitting.Length == 0) return null;
            return _selected.bodies.Length == 1 ? $"{StandIn}-only event" : $"{string.Join(", ", sitting)} → {StandIn} here";
        }

        static Label MakeLabel(string text, string cls)
        {
            var l = new Label(text);
            l.AddToClassList(cls);
            return l;
        }

        void Play()
        {
            if (!Application.isPlaying) return;
            if (!IsPlayable(_selected)) return;
            if (_gauntletMode && _gauntlet.Count > 0)
            {
                MeetLineup.Set(_entrants.Take(EventCompetition.HeatSize).ToArray(), _gauntlet[0].number);   // one heat per stage: entrants 1-8
                Gauntlet.Begin(_gauntlet.Select(e => e.number).ToArray(), _gauntlet.Select(e => e.scene).ToArray());
                return;
            }
            Gauntlet.Abandon();
            EventCompetition.Begin(_selected.number, _selected.scene, _entrants);
        }

        static bool IsPlayable(MenuEvent ev) => ev != null && !string.IsNullOrWhiteSpace(ev.scene);
    }
}
