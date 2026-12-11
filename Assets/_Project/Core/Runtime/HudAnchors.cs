using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoOlympic
{
    /// <summary>
    /// The fixed 5-slot frame shared by every portrait screen (UI consolidation idea 1, 2026-09-29):
    ///   TL title chip (title + one-line subtitle) · TC FPS pill (only while the debug readout is open) · TR menu
    ///   button (`Extra` is a slot left of it, e.g. the race clock) · BL debug button (development builds and the
    ///   editor only: the Tab overlay, growing up from the corner) · BR free (the game name and version are drawn by
    ///   the web page around the canvas; the build version is on the debug readout).
    ///   `BottomCentre` is free for the owner (ticker, primary action, last result).
    /// One modal (2026-10-11): a bottom sheet docked above the bottom bar (thumb reach) with two tabs — Actions (the
    /// owner's items) and Settings (about a dozen chips, one page) — opened by the TR button, a swipe up from the bottom
    /// bar (or, in an event, Escape / Android back), closed by Close, a tap outside (the scrim also covers the owner's
    /// own cards) or Escape.
    /// A veil blocks input while MeetLineup loads a scene.
    /// The debug readout shows PerfOverlay's line and shares its on/off state (Tab / F3, three-finger tap, the BL
    /// button); without a PerfOverlay it shows fps + screen / safe area. Under its text: the developer toggles
    /// (collision shapes, action log, readout off) and "Benchmark sim speed".
    /// Holding the BL button switches the collision-shape view (GameSettings.ColliderView).
    /// Styles: UI/HudAnchors.uss (imported by BroadcastHud.uss and MainMenu.uss).
    /// </summary>
    public sealed class HudAnchors
    {
        public readonly VisualElement TopBar, BottomBar, Extra, BottomCentre;
        public readonly Label Title, Sub, Fps, DebugPanel;
        public readonly Button MenuButton, DebugButton;
        /// <summary>The debug readout's box (DebugPanel's text + the developer toggles), grown up from the bottom of the
        /// debug host.</summary>
        public readonly VisualElement DebugBox;
        /// <summary>Tab overlay: "Benchmark sim speed" (SimBenchmark), in the readout's toggle row.</summary>
        public readonly Button BenchButton;
        /// <summary>"Version  v0 · rung2 + … · build 261118": developer detail, shown only on the debug readout.</summary>
        public readonly string VersionLine;
        readonly VisualElement _scrim, _sheet, _body, _veil;
        readonly Button _shapesToggle, _logToggle, _readoutToggle;
        readonly List<Button> _tabs = new();
        int _tab;
        bool _eraseArmed;
        /// <summary>Extra lines for the debug readout (BroadcastHud: the athlete on camera); null / "" = none.</summary>
        public Func<string> DebugExtra;
        /// <summary>Cards the debug readout never covers (BroadcastHud: the betting slip, the match card). While one is
        /// shown the readout docks in the larger free band above or below it, compact: one line per reading, as many
        /// lines as the band holds (the full text comes back when the card closes).</summary>
        public readonly List<VisualElement> DebugAvoid = new();
        int _debugFit;                                         // compact readout: lines that fit (0 = the full text)
        /// <summary>Tab overlay: the athlete whose episode reward and curriculum stage it shows (label + runner).</summary>
        public Func<(string label, PolicyRunner runner)> Focus;
        /// <summary>Tab overlay without an athlete (main menu): the curriculum stage to show, e.g. the selected event's brain.</summary>
        public Func<string> StageHint;
        Func<IEnumerable<(string label, Action act)>> _items = () => Array.Empty<(string, Action)>();
        float _acc, _frames, _debugNext, _debugDown = -1f;
        float _fps = float.NaN;

        const string DebugPref = "poolympic.perfOverlay";
        /// <summary>YYMMDD build stamp (BuildStampPreprocessor), on the debug readout's version line.</summary>
        public static string BuildStamp => (Resources.Load<TextAsset>("BuildStamp")?.text?.Trim() is { Length: 6 } s) ? s : "261118";
        /// <summary>Full-bleed layers (scrim, loading veil): HudLayoutAudit leaves them out of the safe-area check.</summary>
        public const string BleedClass = "ha-bleed";
        const float HoldSeconds = 0.5f, SwipeUnits = 60f;      // panel units: the panel is 1920 tall on every phone

        /// <summary>Normalised safe area (0..1, y up). Screen.safeArea by default; tests set their own.</summary>
        public static Func<Rect> SafeArea = () =>
            Screen.width <= 0 || Screen.height <= 0 ? new Rect(0, 0, 1, 1)
            : ClampSafe(new Rect(Screen.safeArea.x / Screen.width, Screen.safeArea.y / Screen.height,
                                 Screen.safeArea.width / Screen.width, Screen.safeArea.height / Screen.height));

        /// <summary>A safe area kept inside the screen. Screen.safeArea can lag a resolution change (an Android rotation,
        /// a Game view resize: 1440×2999 on a 1920×1080 screen), which pushed the HUD's docks off the screen and left a
        /// quarter of it black. A rect reaching outside the screen belongs to another resolution, so it is not trusted
        /// at all: the whole screen until Unity reports the new one. A real cut-out never takes half the screen.</summary>
        public static Rect ClampSafe(Rect n)
        {
            const float slack = 0.01f;
            var full = new Rect(0, 0, 1, 1);
            if (float.IsNaN(n.x) || float.IsNaN(n.y) || float.IsNaN(n.width) || float.IsNaN(n.height)) return full;
            if (n.xMin < -slack || n.yMin < -slack || n.xMax > 1f + slack || n.yMax > 1f + slack) return full;
            float x0 = Mathf.Clamp01(n.xMin), y0 = Mathf.Clamp01(n.yMin), x1 = Mathf.Clamp01(n.xMax), y1 = Mathf.Clamp01(n.yMax);
            return x1 - x0 < 0.5f || y1 - y0 < 0.5f ? full : Rect.MinMaxRect(x0, y0, x1, y1);
        }

        /// <summary>The BL debug button is shown in development builds and the editor only (Tab / F3 and the
        /// three-finger tap open the readout everywhere).</summary>
        public static bool DevTools => Debug.isDebugBuild || Application.isEditor;

        /// <summary>Debug readout on/off; the same switch as PerfOverlay (and its PlayerPrefs key).</summary>
        public static bool DebugOn
        {
            get => PerfOverlay.Instance != null ? PerfOverlay.Instance.Visible : PlayerPrefs.GetInt(DebugPref, 0) == 1;
            set { if (PerfOverlay.Instance != null) PerfOverlay.Instance.Visible = value; else PlayerPrefs.SetInt(DebugPref, value ? 1 : 0); }
        }

        /// <param name="top">the top bar is appended here</param>
        /// <param name="bottom">the bottom bar is appended here</param>
        /// <param name="overlay">full-screen parent for the sheet, its scrim and the loading veil</param>
        /// <param name="debugHost">parent of the debug readout (bottom-left of it)</param>
        public HudAnchors(VisualElement top, VisualElement bottom, VisualElement overlay, VisualElement debugHost,
                          string title, string sub, string version)
        {
            TopBar = Add(top, "ha-bar", "ha-bar-top");
            var left = Add(TopBar, "ha-side");
            var chip = Add(left, "ha-title-chip");
            Title = AddLabel(chip, "ha-title", title);
            Sub = AddLabel(chip, "ha-sub", sub);
            Fps = AddLabel(TopBar, "ha-fps", "— fps");
            Fps.pickingMode = PickingMode.Ignore;
            Fps.EnableInClassList("ha-fps--off", !DebugOn);     // hidden, not removed: the top bar keeps its layout
            var right = Add(TopBar, "ha-side", "ha-side-right");
            Extra = Add(right, "ha-extra");
            MenuButton = new Button(ToggleSheet) { tooltip = "Menu" };
            MenuButton.AddToClassList("ha-icon-btn");
            for (int i = 0; i < 3; i++) Add(MenuButton, "ha-burger-bar").pickingMode = PickingMode.Ignore;
            right.Add(MenuButton);

            BottomBar = Add(bottom, "ha-bar", "ha-bar-bottom");
            // tap = the readout, hold = the collision shapes (a key press has no pointer-down: it counts as a tap)
            DebugButton = new Button(() =>
            {
                bool held = _debugDown >= 0f && Time.unscaledTime - _debugDown >= HoldSeconds;
                _debugDown = -1f;
                if (held) GameSettings.ColliderView = !GameSettings.ColliderView;
                else { DebugOn = !DebugOn; _debugNext = 0f; }
            }) { tooltip = "Performance (hold: collision shapes)" };
            DebugButton.RegisterCallback<PointerDownEvent>(_ => _debugDown = Time.unscaledTime, TrickleDown.TrickleDown);
            DebugButton.AddToClassList("ha-icon-btn");
            DebugButton.AddToClassList("ha-debug-btn");
            foreach (var h in new[] { 16f, 28f, 40f })
                Add(DebugButton, "ha-dbg-bar").style.height = h;
            BottomBar.Add(DebugButton);
            if (!DevTools) DebugButton.style.visibility = Visibility.Hidden;   // kept in the bar: nothing beside it moves
            BottomCentre = Add(BottomBar, "ha-bottom-centre");
            VersionLine = $"Version  {(string.IsNullOrEmpty(version) ? "" : version + " · ")}build {BuildStamp}";
            SwipeUpOpens(BottomBar);

            _scrim = Add(overlay, "ha-scrim", BleedClass);
            _scrim.RegisterCallback<ClickEvent>(_ => CloseSheet());
            _sheet = Add(overlay, "ha-sheet");
            var head = Add(_sheet, "ha-sheet-head");
            for (int i = 0; i < Tabs.Length; i++)
            {
                int tab = i;
                _tabs.Add(Tab(head, Tabs[i], () => ShowTab(tab)));
            }
            Tab(head, "Close", CloseSheet).AddToClassList("ha-tab-done");
            _body = Add(_sheet, "ha-sheet-body");
            _veil = Add(overlay, "ha-veil", BleedClass);
            AddLabel(_veil, "ha-veil-text", "Loading…");
            DebugBox = Add(debugHost, "ha-debug");
            DebugBox.pickingMode = PickingMode.Ignore;
            DebugPanel = AddLabel(DebugBox, "ha-debug-text", "");
            DebugPanel.pickingMode = PickingMode.Ignore;
            var tools = Add(DebugBox, "ha-debug-tools");
            tools.pickingMode = PickingMode.Ignore;
            _shapesToggle = DebugToggle(tools, "Collision shapes (or hold the debug button)", () => GameSettings.ColliderView = !GameSettings.ColliderView);
            _logToggle = DebugToggle(tools, "Log every action to file", () => GameSettings.LogActions = !GameSettings.LogActions);
            _readoutToggle = DebugToggle(tools, "Close the debug readout (Tab)", () => DebugOn = !DebugOn);
            BenchButton = new Button(() => { SimBenchmark.Start(); _debugNext = 0f; }) { text = "Benchmark sim speed", tooltip = "Steps this event's MuJoCo world as fast as this device can for a few seconds" };
            BenchButton.AddToClassList("ha-bench");
            tools.Add(BenchButton);
            RefreshDebugTools();
        }

        Button DebugToggle(VisualElement row, string tip, Action act)
        {
            var b = new Button(() => { act(); _debugNext = 0f; RefreshDebugTools(); }) { tooltip = tip };
            b.AddToClassList("ha-dbg-toggle");
            row.Add(b);
            return b;
        }

        /// <summary>The readout's toggles show their state: "Shapes On", "Log Off", "Debug On".</summary>
        void RefreshDebugTools()
        {
            static void Show(Button b, string cap, bool on) { b.text = $"{cap} {OnOff(on)}"; b.EnableInClassList("ha-dbg-toggle--on", on); }
            Show(_shapesToggle, "Shapes", GameSettings.ColliderView);
            Show(_logToggle, "Log", GameSettings.LogActions);
            Show(_readoutToggle, "Debug", DebugOn);
        }

        static Button Tab(VisualElement head, string text, Action act)
        {
            var b = new Button(act) { text = text };
            b.AddToClassList("ha-tab");
            head.Add(b);
            return b;
        }

        /// <summary>A drag up that starts on the bar opens the sheet. The release lands wherever the finger is, so it
        /// is read at the top of the tree (hooked on the first press, when the bar is on its panel).</summary>
        void SwipeUpOpens(VisualElement bar)
        {
            float y0 = float.NaN;
            VisualElement root = null;
            bar.RegisterCallback<PointerDownEvent>(e =>
            {
                y0 = e.position.y;
                if (root != null) return;
                for (root = bar; root.parent != null;) root = root.parent;
                root.RegisterCallback<PointerUpEvent>(u =>
                {
                    if (y0 - u.position.y > SwipeUnits && !SheetOpen) ShowTab(ActionsTab);   // NaN (no press on the bar): false
                    y0 = float.NaN;
                }, TrickleDown.TrickleDown);
            }, TrickleDown.TrickleDown);
        }

        /// <summary>The Actions tab's items, evaluated each time it shows (labels can show state, e.g. "Show all 8").</summary>
        public void SetMenu(Func<IEnumerable<(string label, Action act)>> items) => _items = items ?? _items;

        // ---------------------------------------------------------------- the one sheet: Actions | Settings
        public bool SheetOpen => _sheet.ClassListContains("ha-sheet--open");

        static readonly string[] Tabs = { "Actions", "Settings" };
        public const int ActionsTab = 0, SettingsTab = 1;
        static readonly float[] Levels = { 1f, 0.75f, 0.5f, 0.25f, 0f };
        const int SettingsPerRow = 4;

        static string Pct(float v) => $"{v * 100f:0}%";
        static string OnOff(bool v) => v ? "On" : "Off";
        /// <summary>A level chip steps down 100 → 75 → 50 → 25 → 0 % and wraps (one tap target, no slider to drag).</summary>
        static float NextLevel(float v) => Levels[(Array.FindIndex(Levels, l => l <= v + 0.01f) + 1) % Levels.Length];

        /// <summary>Every option as a chip: short caption, what it is (tooltip), current value, what a tap does.
        /// Rows of four: audio · display · game. Vibrate only on phones, AI talk only with an API key; the developer
        /// switches (collision shapes, action log, the readout itself) are on the debug readout.</summary>
        (string cap, string tip, Func<string> value, Action tap)[] Settings() => new (string cap, string tip, Func<string> value, Action tap)[]
        {
            // captions fit a quarter row on the narrowest phone (≤ 9 letters); the tip is the help line under the chips
            // (phones have no hover tooltips), shown for the chip tapped last
            ("Volume", "Volume: everything, all sounds together", () => Pct(GameSettings.VolMaster), () => GameSettings.VolMaster = NextLevel(GameSettings.VolMaster)),
            ("Crowd", "Crowd: the stadium crowd's volume", () => Pct(GameSettings.VolCrowd), () => GameSettings.VolCrowd = NextLevel(GameSettings.VolCrowd)),
            ("Effects", "Effects: impacts, falls and cues", () => Pct(GameSettings.VolSfx), () => GameSettings.VolSfx = NextLevel(GameSettings.VolSfx)),
            ("Announcer", "Announcer: the commentary voice", () => Pct(GameSettings.VolAnnouncer), () => GameSettings.VolAnnouncer = NextLevel(GameSettings.VolAnnouncer)),

            ("Shake", "Shake: the camera shakes on hard impacts", () => Pct(GameSettings.CameraShake), () => GameSettings.CameraShake = NextLevel(GameSettings.CameraShake)),
            ("Zoom", "Zoom: the camera moves in on an athlete in trouble", () => OnOff(GameSettings.TensionZoom), () => GameSettings.TensionZoom = !GameSettings.TensionZoom),
            ("Blur", "Blur: soft background behind close-ups", () => OnOff(GameSettings.FocusBlur), () => GameSettings.FocusBlur = !GameSettings.FocusBlur),
            ("Marks", "Marks: scuffs on the ground where athletes land", () => OnOff(GameSettings.ImpactMarks), () => GameSettings.ImpactMarks = !GameSettings.ImpactMarks),

            (Application.isMobilePlatform ? "Vibrate" : null, "Vibrate: the phone buzzes on impacts", () => OnOff(GameSettings.Haptics), () => GameSettings.Haptics = !GameSettings.Haptics),
            ("Betting", "Betting: bet coins on an athlete before each heat", () => OnOff(GameSettings.OfferBets), () => GameSettings.OfferBets = !GameSettings.OfferBets),
            ("Weather", "Weather: today's real wind and rain in the host city", () => OnOff(GameSettings.RealWeather), () => GameSettings.RealWeather = !GameSettings.RealWeather),
            (AiCommentator.HasKey ? "AI talk" : null, "AI talk: live AI commentary", () => OnOff(GameSettings.AiCommentary), () => GameSettings.AiCommentary = !GameSettings.AiCommentary),
            ("Erase", "Erase: wipes coins, records and the demo season (tap twice)", () => _eraseArmed ? "Sure?" : "Data", () =>
            {
                if (_eraseArmed) GameSettings.ResetSave(Enumerable.Range(1, 40));
                _eraseArmed = !_eraseArmed;
            }),
        }.Where(s => s.cap != null).ToArray();                  // null caption: not on this device

        /// <summary>Open the sheet on a tab (ActionsTab / SettingsTab), over whatever else the overlay holds.</summary>
        public void ShowTab(int tab)
        {
            _tab = Mathf.Clamp(tab, 0, Tabs.Length - 1);
            _eraseArmed = false;
            _help = null;
            Fill();
            PlaceSheet();
            _scrim.BringToFront();
            _sheet.BringToFront();
            _scrim.AddToClassList("ha-scrim--on");
            _sheet.AddToClassList("ha-sheet--open");
            MenuButton.AddToClassList("ha-icon-btn--on");
        }

        public void CloseSheet()
        {
            _scrim.RemoveFromClassList("ha-scrim--on");
            _sheet.RemoveFromClassList("ha-sheet--open");
            MenuButton.RemoveFromClassList("ha-icon-btn--on");
        }

        void ToggleSheet() { if (SheetOpen) CloseSheet(); else ShowTab(ActionsTab); }

        void Fill()
        {
            for (int i = 0; i < _tabs.Count; i++) _tabs[i].EnableInClassList("ha-tab--on", i == _tab);
            _body.Clear();
            if (_tab == ActionsTab)
            {
                foreach (var (label, act) in _items())
                {
                    var a = act;
                    var b = new Button(() => { CloseSheet(); a?.Invoke(); }) { text = label };
                    b.AddToClassList("ha-sheet-item");
                    _body.Add(b);
                }
                return;
            }
            var all = Settings();
            VisualElement row = null;
            for (int i = 0; i < all.Length; i++)
            {
                if (i % SettingsPerRow == 0) row = Add(_body, "ha-set-row");
                var (cap, tip, value, tap) = all[i];
                string v = value();
                var chip = new Button(() => { tap(); _help = tip; Fill(); }) { tooltip = tip };
                chip.AddToClassList("ha-set");
                chip.EnableInClassList("ha-set--off", v is "Off" or "0%" or "Data");
                chip.EnableInClassList("ha-set--danger", v == "Sure?");          // Erase armed: the next tap wipes the save
                AddLabel(chip, "ha-set-cap", cap).pickingMode = PickingMode.Ignore;
                AddLabel(chip, "ha-set-value", v).pickingMode = PickingMode.Ignore;
                row.Add(chip);
            }
            // a short last row keeps the chip width: invisible fillers take the empty places
            for (int i = all.Length; row != null && i % SettingsPerRow != 0; i++) Add(row, "ha-set", "ha-set--pad");
            // what the chip tapped last does (the tooltip, for touch screens); before a tap, how the chips work
            AddLabel(_body, "ha-set-help", _help ?? "Tap a setting to change it; what it does shows here.");
        }

        /// <summary>The Settings help line: the tip of the chip tapped last (null = the general hint).</summary>
        string _help;

        /// <summary>Docked just above the bottom bar (so inside the safe area wherever the overlay reaches).</summary>
        void PlaceSheet()
        {
            var overlay = _sheet.parent;
            float h = overlay.layout.height;
            if (float.IsNaN(h) || float.IsNaN(BottomBar.layout.height)) return;
            _sheet.style.bottom = Mathf.Max(0f, h - BottomBar.ChangeCoordinatesTo(overlay, Vector2.zero).y) + 8f;
        }

        /// <summary>Per frame: FPS (1 s average, unscaled — hit-stop does not read as a stall) and the debug readout.</summary>
        public void Tick()
        {
            _acc += Time.unscaledDeltaTime;
            _frames++;
            if (_acc >= 0.5f)
            {
                _fps = _frames / _acc;
                _acc = _frames = 0f;
                Fps.text = $"{_fps:0} fps";
                float target = PerfOverlay.TargetFps;
                Fps.EnableInClassList("ha-fps-mid", _fps < target * 0.9f && _fps >= target * 0.5f);
                Fps.EnableInClassList("ha-fps-low", _fps < target * 0.5f);
            }
            if (SheetOpen) PlaceSheet();
            bool loading = MeetLineup.Loading;
            if (loading) _veil.BringToFront();
            _veil.EnableInClassList("ha-veil--on", loading);
            // the debug key on screens without a PerfOverlay (it reads the key itself where there is one)
            if (PerfOverlay.Instance == null && Application.isPlaying && PerfOverlay.DebugKeyPressed) { DebugOn = !DebugOn; _debugNext = 0f; }

            bool on = DebugOn;
            Fps.EnableInClassList("ha-fps--off", !on);
            DebugBox.EnableInClassList("ha-debug--on", on && PlaceDebug());
            BenchButton.EnableInClassList("ha-bench--on", on && SimBenchmark.Available);   // the menu has no world to step
            DebugButton.EnableInClassList("ha-icon-btn--on", on);
            SimBenchmark.Tick();
            DebugButton.EnableInClassList("ha-debug-btn--shapes", GameSettings.ColliderView);
            if (!on || Time.unscaledTime < _debugNext) return;
            _debugNext = Time.unscaledTime + 0.5f;
            RefreshDebugTools();
            var n = SafeArea();
            string screen = $"{Screen.width}×{Screen.height} · safe {n.width * 100f:0}×{n.height * 100f:0}%";
            string extra = DebugExtra?.Invoke();
            string text = OverlayLines() + "\n" + (PerfOverlay.Instance != null && !string.IsNullOrEmpty(PerfOverlay.Line)
                ? PerfOverlay.Line + " · " + screen
                : screen) + "\n" + VersionLine + (string.IsNullOrEmpty(extra) ? "" : "\n" + extra);
            DebugPanel.text = _debugFit > 0 ? string.Join("\n", text.Split('\n').Take(_debugFit)) : text;
        }

        /// <summary>Places the debug readout: it grows up from BL (above the bottom bar when the host reaches behind it,
        /// as on the menu) and is capped at the room above, so its first line and the toggles stay in view (the text is
        /// cut from the bottom). A shown DebugAvoid card moves it into the larger free band beside the card, compact.
        /// False when no band is left: the readout hides rather than cover a card.</summary>
        bool PlaceDebug()
        {
            var host = DebugBox.parent;
            if (host == null || float.IsNaN(host.layout.height)) return true;
            const float gap = 16f;
            float lo = gap, hi = Mathf.Min(host.layout.height, BottomBar.ChangeCoordinatesTo(host, Vector2.zero).y) - gap;
            bool docked = false;
            foreach (var card in DebugAvoid)
            {
                if (card == null || !HudLayoutAudit.Shown(card)) continue;
                var r = host.WorldToLocal(card.worldBound);
                if (r.height < 1f || r.yMax + gap <= lo || r.yMin - gap >= hi) continue;
                docked = true;
                if (hi - (r.yMax + gap) >= r.yMin - gap - lo) lo = r.yMax + gap;   // below the card, or above it
                else hi = r.yMin - gap;
            }
            var s = DebugBox.resolvedStyle;
            float room = hi - lo, chrome = s.paddingTop + s.paddingBottom + s.borderTopWidth + s.borderBottomWidth;
            int fit = 0;
            if (docked)
            {
                // the lines the text keeps: the band less the box's padding and the toggle row (last layout)
                float lineH = DebugPanel.MeasureTextSize("Ag", 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).y;
                if (!(lineH > 1f)) lineH = DebugPanel.resolvedStyle.fontSize * 1.3f;
                float other = DebugBox.layout.height - DebugPanel.layout.height;
                fit = Mathf.Max(1, Mathf.FloorToInt((room - (other > chrome ? other : chrome)) / lineH));
            }
            DebugBox.EnableInClassList("ha-debug--compact", docked);
            if (fit != _debugFit) { _debugFit = fit; _debugNext = 0f; }
            if (room <= chrome) return false;
            DebugBox.style.bottom = host.layout.height - hi;
            DebugBox.style.maxHeight = room;
            DebugBox.BringToFront();
            return true;
        }

        /// <summary>The Tab overlay's four readings (Po game standard C12): FPS, episode reward, inference latency
        /// (rolling mean of every running brain), curriculum stage.</summary>
        string OverlayLines()
        {
            float ms = 0f;
            int brains = 0;
            foreach (var r in PolicyRunner.Live)
                if (r != null && r.isActiveAndEnabled && r.Initialized && !r.holdDefaultPose) { ms += r.BrainMs; brains++; }
            var (label, runner) = Focus?.Invoke() ?? default;
            string fps = float.IsNaN(_fps) ? "—" : _fps.ToString("0");
            string reward = runner != null ? $"{(string.IsNullOrEmpty(label) ? runner.athletePrefix.TrimEnd('_') : label)}  {runner.EpisodeReward:+0.0;-0.0;0.0}" : "— (no athlete on camera)";
            string stage = runner != null ? runner.CurriculumStage : (StageHint?.Invoke() is { Length: > 0 } hint ? hint : "—");
            string latency = brains > 0 ? $"{ms / brains:0.00} ms avg ({brains} brain{(brains > 1 ? "s" : "")})" : "— (no brain running)";
            string penalties = runner != null
                ? "\nPenalties  " + string.Join("  ", PolicyRunner.PenaltyNames.Select((n, i) => $"{n} {runner.PenaltyTotals[i]:0.00}"))
                : "";
            string bench = string.IsNullOrEmpty(SimBenchmark.Result) ? "" : "\n" + SimBenchmark.Result;
            return $"FPS  {fps}\nEpisode reward  {reward}\nInference  {latency}\nCurriculum stage  {stage}" + penalties + bench;
        }

        /// <summary>GUI-space rectangle (pixels, y down) for the IMGUI dev HUDs (testbeds, the stadium hub): the camera's
        /// view, kept inside the screen's safe area (status bar, camera cut-out, gesture bar).</summary>
        public static Rect GuiArea(Camera cam)
        {
            var r = cam != null ? cam.pixelRect : new Rect(0, 0, Screen.width, Screen.height);
            var n = SafeArea();
            var s = new Rect(n.x * Screen.width, n.y * Screen.height, n.width * Screen.width, n.height * Screen.height);
            float x0 = Mathf.Max(r.xMin, s.xMin), x1 = Mathf.Min(r.xMax, s.xMax), y0 = Mathf.Max(r.yMin, s.yMin), y1 = Mathf.Min(r.yMax, s.yMax);
            return new Rect(x0, Screen.height - y1, Mathf.Max(0f, x1 - x0), Mathf.Max(0f, y1 - y0));
        }

        /// <summary>Panel-space rectangle of the safe area inside a panel of the given size (y down).</summary>
        public static Rect SafeRectIn(Vector2 panelSize)
        {
            var n = SafeArea();
            return new Rect(n.xMin * panelSize.x, (1f - n.yMax) * panelSize.y, n.width * panelSize.x, n.height * panelSize.y);
        }

        static VisualElement Add(VisualElement parent, params string[] classes)
        {
            var v = new VisualElement();
            foreach (var c in classes) v.AddToClassList(c);
            parent.Add(v);
            return v;
        }

        static Label AddLabel(VisualElement parent, string cls, string text)
        {
            var l = new Label(text);
            l.AddToClassList(cls);
            parent.Add(l);
            return l;
        }
    }

    /// <summary>
    /// Zero-scroll audit (UI consolidation idea 9): everything interactive or readable must sit inside one viewport.
    /// Used by the EditMode layout tests at several phone sizes; also callable at runtime (PoOlympic › UI menu).
    /// </summary>
    public static class HudLayoutAudit
    {
        /// <summary>Violations under `root` (laid out): ScrollViews, visible elements outside `bounds` (panel space;
        /// the full-bleed scrim and loading veil are left out), and text below `minText` in the element's own layout
        /// units (the HUD's 1080-wide design units, the menu's 1920-tall panel units).</summary>
        public static List<string> Check(VisualElement root, Rect bounds, float minText)
        {
            var bad = new List<string>();
            foreach (var sv in root.Query<ScrollView>().ToList())
                if (Shown(sv)) bad.Add($"ScrollView '{sv.name}'");
            foreach (var e in root.Query<VisualElement>().ToList())
            {
                if (!Shown(e)) continue;
                var w = e.worldBound;
                if (w.width < 1f || w.height < 1f) continue;
                const float slack = 1.5f;
                if (!e.ClassListContains(HudAnchors.BleedClass) && (w.xMin < bounds.xMin - slack || w.yMin < bounds.yMin - slack || w.xMax > bounds.xMax + slack || w.yMax > bounds.yMax + slack))
                    bad.Add($"outside: {Describe(e)} {w} (bounds {bounds})");
                if (e is TextElement t && !string.IsNullOrEmpty(t.text) && t.resolvedStyle.fontSize < minText - 0.01f)
                    bad.Add($"text {t.resolvedStyle.fontSize:0} < {minText:0}: {Describe(e)} '{Trim(t.text)}'");
            }
            return bad;
        }

        /// <summary>Visible: displayed, not hidden, and every ancestor too.</summary>
        public static bool Shown(VisualElement e)
        {
            for (var v = e; v != null; v = v.parent)
                if (v.resolvedStyle.display == DisplayStyle.None || v.resolvedStyle.visibility == Visibility.Hidden || v.resolvedStyle.opacity <= 0.01f)
                    return false;
            return true;
        }

        static string Describe(VisualElement e) =>
            (string.IsNullOrEmpty(e.name) ? e.GetType().Name : "#" + e.name) + (e.GetClasses().Any() ? "." + string.Join(".", e.GetClasses()) : "");

        static string Trim(string s) => s.Length > 24 ? s.Substring(0, 24) + "…" : s;
    }
}
