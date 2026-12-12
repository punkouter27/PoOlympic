using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace PoOlympic
{
    /// <summary>
    /// Broadcast HUD (UI Toolkit, 9:16): docked top/bottom layout so the gameplay viewport is never covered.
    ///   top dock     HudAnchors frame (title, subtitle, clock, menu sheet) + collapsible standings (top 4 / all 8)
    ///   bottom dock  story strip (on-camera athlete speed, balance, fatigue) + ticker / primary action
    ///   match card   single event: clean single-view final standings, world record, photo-finish, heat bests, Replay & OK
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class BroadcastHud : MonoBehaviour
    {
        public MonoBehaviour board;             // an IBroadcastBoard
        public string title = "EVENT";
        public string subtitle = "Event";
        public int eventNumber;
        public string version = "";
        public StyleSheet style;
        [Tooltip("Story strip + confidence column source (optional).")]
        public TensionMeter tension;
        public ArenaAudio arenaAudio;
        [Tooltip("Stadium screens (optional): world records and winners flash on them.")]
        public ScreenFeed screens;
        [Tooltip("Standings rows while collapsed (tap the standings for all 8).")]
        public int collapsedRows = 4;
        [Tooltip("Seconds the winner banner stays over the game at the result.")]
        public float winnerBannerSeconds = 2.5f;

        /// <summary>Tests / previews: a board that is not a scene component.</summary>
        public IBroadcastBoard BoardOverride { get; set; }
        IBroadcastBoard B => BoardOverride ?? board as IBroadcastBoard;
        public IBroadcastBoard Board => B;
        public float ResultSince => _resultSince;

        public VisualElement Frame => _frame;
        public VisualElement Hole => _hole;
        public HudAnchors Anchors => _anchors;
        public bool Expanded { get => _expanded; set => _expanded = value; }

        readonly Commentary _pbp = new();
        HudAnchors _anchors;
        VisualElement _root, _frame, _rowsBox, _dockTop, _hole, _dockBottom, _safeTop, _safeBottom, _resultBox;
        Button _primary;
        bool _expanded;
        BroadcastCamera _viewCam;
        Label _clock, _info, _banner, _ticker;
        List<(int place, string name, string result, bool bad, PolicyRunner runner)> _frozen;
        readonly List<(VisualElement row, Label place, Label chip, Label name, Label badge, Label result, Label conf, Label expand)> _rows = new();
        readonly List<StatusBars> _gauges = new();
        readonly List<PolicyRunner> _rowRunner = new();
        VisualElement _story;
        Label _storyChip, _storyName, _storyTag, _sSpeed, _sConf, _sTired;
        float _storyNext;
        BoardPhase _storyPhase;
        Sparkline _storySpark;
        PolicyRunner _storyFor;
        BroadcastDirector _director;
        float _lastCall = -99f;
        float _heatTopSpeed, _liveSince, _resultSince = -99f;
        PolicyRunner _recordHolder;
        int _heatSeen = -1, _settledHeat = -1;
        VisualElement _match;
        bool _matchOver;
        PodiumCeremony _podium;
        const float DesignWidth = 1080f;
        const float MinDesignHeight = 1440f;

        bool HeatPlayed => _matchOver || (Gauntlet.Active && Gauntlet.CurrentHeatPlayed) || (MeetSeries.Active && EventCompetition.CurrentHeatScored);

        readonly InstantReplay _replay = new();
        bool _demoAdvance, _seriesAdvance, _directorSearched;
        Button _replayButton;

        void OnEnable() => Build();

        /// <summary>Build the element tree (OnEnable; tests call it directly in edit mode).</summary>
        public void Build()
        {
            var doc = GetComponent<UIDocument>();
            _root = doc.rootVisualElement;
            _root.Clear();
            _rows.Clear();
            _gauges.Clear();
            _rowRunner.Clear();
            _heatSeen = _settledHeat = -1;
            if (style != null) _root.styleSheets.Add(style);
            subtitle = DisplaySubtitle(subtitle, eventNumber);
            _root.AddToClassList("po-tokens");
            _root.pickingMode = PickingMode.Ignore;
            _safeTop = Add(_root, "bh-safe");
            _safeBottom = Add(_root, "bh-safe");
            _frame = Add(_root, "bh-frame");
            _frame.pickingMode = PickingMode.Ignore;

            _dockTop = Add(_frame, "bh-dock-top");
            _hole = Add(_frame, "bh-hole");
            _hole.RegisterCallback<PointerDownEvent>(e => { if (_replay.Playing) StopReplay(); else _hole.CapturePointer(e.pointerId); });
            _hole.RegisterCallback<PointerMoveEvent>(e => { if (_hole.HasPointerCapture(e.pointerId) && Director != null && Director.FocusLock != null) Director.UserOrbitDeg += e.deltaPosition.x * 0.35f; });
            _hole.RegisterCallback<PointerUpEvent>(e => { if (_hole.HasPointerCapture(e.pointerId)) _hole.ReleasePointer(e.pointerId); });
            _dockBottom = Add(_frame, "bh-dock-bottom");

            _banner = AddLabel(_hole, "bh-banner", "");
            _banner.pickingMode = PickingMode.Ignore;

            _anchors = new HudAnchors(_dockTop, _dockBottom, _frame, _hole, title, subtitle, version);
            _anchors.Focus = () =>
            {
                var who = _storyFor != null ? _storyFor : Director != null ? Director.Subject : null;
                return (_storyName != null ? _storyName.text : "", who);
            };
            var clockBox = Add(_anchors.Extra, "bh-clockbox");
            _clock = AddLabel(clockBox, "bh-clock", "0.00 s");
            _info = AddLabel(clockBox, "bh-info", "");
            _anchors.SetMenu(MenuItems);

            var standings = Add(_dockTop, "bh-standings");
            _rowsBox = Add(standings, "bh-rows");
            standings.RegisterCallback<ClickEvent>(_ => ToggleStandings());
            _resultBox = Add(standings, "bh-result");
            _resultBox.style.display = DisplayStyle.None;

            BuildStory();
#if DEVELOPMENT_BUILD || UNITY_EDITOR
            _anchors.DebugExtra = DebugLines;
#endif
            _ticker = AddLabel(_anchors.BottomCentre, "bh-ticker", "");
            _primary = new Button(PrimaryAction) { text = "New heat" };
            _primary.AddToClassList("bh-btn-small");
            _primary.AddToClassList("bh-btn-primary");
            _primary.style.display = DisplayStyle.None;
            _anchors.BottomCentre.Add(_primary);

            _match = Add(_frame, "bh-overlay", "bh-match");
            _match.style.display = DisplayStyle.None;
            _matchOver = false;
            _anchors.DebugAvoid.Add(_match);

            if (tension != null) { tension.NearFall -= OnNearFall; tension.NearFall += OnNearFall; tension.Save -= OnSave; tension.Save += OnSave; }
        }

        IEnumerable<(string, Action)> MenuItems()
        {
            var confirm = _confirm;
            _confirm = null;
            if (confirm != null)
            {
                yield return (confirm.Value.question, confirm.Value.act);
                yield return ("No, keep watching", () => { });
                yield break;
            }
            if (!DemoMode.Active && !_replay.Playing) yield return (Paused ? "Resume" : "Pause", () => TogglePause());
            if (CanReplay) yield return ("Replay the finish", StartReplay);
            yield return ("New heat", () => AskFirst("Yes, restart the heat", Restart));
            if (MeetLineup.MenuAvailable)
                yield return (MeetSeries.Active ? "Main menu (stops series)" : Gauntlet.Active ? "Main menu (ends gauntlet)" : "Main menu",
                    () => AskFirst("Yes, leave for the main menu", LeaveToMenu));
            if (!DemoMode.Active) yield return ($"Speed: {GameSettings.SpeedLabel}", GameSettings.NextSpeed);
        }

        (string question, Action act)? _confirm;

        void AskFirst(string question, Action act)
        {
            if (B != null && B.BoardState == BoardPhase.Live && !DemoMode.Active)
            {
                _confirm = (question, act);
                _anchors.ShowTab(HudAnchors.ActionsTab);
            }
            else act();
        }

        static void LeaveToMenu()
        {
            if (MeetSeries.Active) MeetSeries.Stop();
            else { Gauntlet.Abandon(); MeetLineup.ReturnToMenu(); }
        }

        public static string DisplaySubtitle(string subtitle, int eventNumber)
        {
            if (string.IsNullOrEmpty(subtitle) || eventNumber <= 0 || !MeetLineup.TryDisplayNumber(eventNumber, out int shown)) return subtitle;
            return System.Text.RegularExpressions.Regex.Replace(subtitle, @"^Event \d+", $"Event {shown:00}");
        }

        // ---------------------------------------------------------------- spectator: focus lock, replay
        BroadcastDirector Director
        {
            get
            {
                if (!_directorSearched) { _directorSearched = true; _director = FindAnyObjectByType<BroadcastDirector>(); }
                return _director;
            }
        }

        void ToggleLock(PolicyRunner r)
        {
            if (Director == null || r == null) return;
            Director.UserOrbitDeg = 0f;
            Director.FocusLock = Director.FocusLock == r ? null : r;
        }

        bool CanReplay => _replay.HasFootage && !DemoMode.Active && B != null && B.BoardState != BoardPhase.Live &&
                          (_podium == null || !_podium.Busy);

        void StartReplay()
        {
            if (!CanReplay) return;
            _match.style.display = DisplayStyle.None;
            if (Director != null) Director.Replaying = true;
            _replay.Play();
        }

        void StopReplay()
        {
            _replay.Stop();
            if (Director != null) Director.Replaying = false;
        }

        public static bool Paused { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetHudStatics() => Paused = false;

        public static bool TogglePause()
        {
            Paused = !Paused;
            Time.timeScale = Paused ? 0f : SimSpeedController.EffectiveScale;
            return Paused;
        }

        public static void ClearPause() => Paused = false;

#if DEVELOPMENT_BUILD || UNITY_EDITOR
        string DebugLines()
        {
            var who = _storyFor != null ? _storyFor : Director != null ? Director.Subject : null;
            var t = Telemetry(who);
            if (t == null || !t.Ready) return "";
            float brains = 0f;
            int n = 0;
            int nanInf = 0;
            foreach (var a in AthleteTelemetry.All) if (a != null && a.Runner != null && a.Runner.isActiveAndEnabled) { brains += a.Runner.BrainMs; nanInf += a.Runner.NanInfCount; n++; }
            string balance = float.IsNaN(t.BalanceMargin) ? $"air ({t.AirborneMs:0} ms)" : t.BalanceMargin >= 0f ? $"+{t.BalanceMargin * 100f:0} cm" : $"{t.BalanceMargin * 100f:0} cm";
            string gait = $"{(t.FootLeftOn ? "L" : "·")}{(t.FootRightOn ? "R" : "·")}";
            string recStage = string.IsNullOrEmpty(t.RecoveryStage) ? "" : $" · {t.RecoveryStage}";
            return $"{NameOf(who)} {Body(who)} · cam {BroadcastDirector.Mode} · brain {(who.brain != null ? who.brain.name : "none")} · " +
                   $"{who.BrainMs:0.00} ms ({n} brains {brains:0.0} ms) · NaN {nanInf}{recStage}\n" +
                   $"balance {balance} · tilt {t.TiltDeg:0}° · effort {t.Effort * 100f:0}% · steps {t.CadenceSpm:0}/m [{gait}] · contacts {t.Contacts}" +
                   (ActionLog.Active ? " · logging" : "");
        }
#endif

        void Restart()
        {
            _matchOver = false;
            _match.style.display = DisplayStyle.None;
            B?.Restart();
        }

        void PrimaryAction()
        {
            if (_matchOver) _match.style.display = DisplayStyle.Flex;
            else if (Gauntlet.Active && Gauntlet.CurrentHeatPlayed) Gauntlet.Next();
            else Restart();
        }

        void LeaveMatch()
        {
            if (MeetLineup.Loading) return;
            if (EventCompetition.Active)
            {
                if (EventCompetition.NextHeat()) return;
                EventCompetition.Abandon();
            }
            if (MeetLineup.MenuAvailable) MeetLineup.ReturnToMenu();
            else Restart();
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

        static Button Button(VisualElement parent, string text, Action onClick, string cls)
        {
            var b = new Button(onClick) { text = text };
            b.AddToClassList(cls);
            parent.Add(b);
            return b;
        }

        static void Chip(Label chip, PolicyRunner r)
        {
            string body = r != null ? Odds.BodyOf(r) : "MATT";
            chip.text = body.Substring(0, 1);
            for (int i = 0; i < ChipClass.Length; i++) chip.EnableInClassList(ChipClass[i], body == MeetLineup.Roster[i]);
        }
        static readonly string[] ChipClass = Array.ConvertAll(MeetLineup.Roster, a => "bh-chip-" + a.ToLowerInvariant());

        void LateUpdate()
        {
            if (_frame == null) return;
            HandleHotkeys();
            if (Paused && _resultSince > 0f) _resultSince += Time.unscaledDeltaTime;
            _frame.EnableInClassList("bh-demo", DemoMode.Active);
            _anchors.Tick();
            FitToScreen();
            if (_replay.Playing && !_replay.Step()) StopReplay();
            Refresh();
            if (_demoAdvance) { _demoAdvance = false; DemoMode.Advance(null); }
            if (_seriesAdvance) { _seriesAdvance = false; MeetSeries.Advance(null); }
        }

        void HandleHotkeys()
        {
            var kb = Keyboard.current;
            if (kb == null) return;
            if (kb.escapeKey.wasPressedThisFrame)
            {
                if (_anchors.SheetOpen) _anchors.CloseSheet();
                else _anchors.ShowTab(HudAnchors.ActionsTab);
                return;
            }
            if (kb.f2Key.wasPressedThisFrame) { BroadcastDirector.CycleCameraMode(); return; }
#if DEVELOPMENT_BUILD || UNITY_EDITOR
            if (kb.f4Key.wasPressedThisFrame)
            {
                var who = _storyFor != null ? _storyFor : Director != null ? Director.Subject : null;
                who?.HotSwapBrain();
                return;
            }
#endif
            if (kb.spaceKey.wasPressedThisFrame)
            {
                if (_replay.Playing) StopReplay();
                else TogglePause();
                return;
            }
            if (kb.rKey.wasPressedThisFrame) { Restart(); return; }
            if (BroadcastDirector.Mode == BroadcastDirector.CameraMode.Free)
            {
                Vector3 pan = Vector3.zero;
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) pan.z += 1f;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) pan.z -= 1f;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) pan.x -= 1f;
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) pan.x += 1f;
                if (pan.sqrMagnitude > 0f) BroadcastDirector.AddFreeOffset(pan.normalized * (6f * Time.unscaledDeltaTime));
            }
        }

        public void Refresh()
        {
            var b = B;
            if (b == null || _frame == null) return;
            if (b.Heat != _heatSeen) NewHeat(b);
            var rows = b.Rows.ToList();
            bool stageDone = HeatPlayed && _frozen != null;
            if (stageDone) rows = _frozen;
            bool held = stageDone && b.BoardState != BoardPhase.Result;
            if (!held) _pbp.Update(b, Time.unscaledTime);

            bool result = stageDone || b.BoardState == BoardPhase.Result;
            if (!held)
            {
                string seriesPrefix = MeetSeries.Active ? MeetSeries.Caption + "\n" : "";
                _anchors.Sub.text = (DemoMode.Active ? $"DEMO · tap to exit · {DemoMode.Theme}\n" : seriesPrefix) +
                                    (GameSettings.SimSpeed != 1f ? $"{GameSettings.SpeedLabel} · " : "") +
                                    $"{subtitle.Replace("Event ", "E")} · {b.SubtitleExtra}";
                _clock.text = b.ClockLine;
                _info.text = b.InfoLine;
            }
            _banner.text = Paused ? "PAUSED" : _replay.Playing ? "" : (result && Time.unscaledTime - _resultSince > winnerBannerSeconds) ? "" : b.Banner;
            _banner.EnableInClassList("bh-banner--on", !string.IsNullOrEmpty(_banner.text));
            if (_replay.Playing) _anchors.Sub.text = $"REPLAY {InstantReplay.Speed:0.#}× · tap to skip";
            var lead = rows.Count > 0 ? rows[0].runner : null;
            if (lead != null && lead.Initialized) _replay.Hook(lead.Contract.decimation, (float)(lead.Contract.timestep * lead.Contract.decimation));
            _replay.Recording = !held && (b.BoardState == BoardPhase.Live || (b.BoardState == BoardPhase.Result && Time.unscaledTime - _resultSince < 1.5f));
            _ticker.text = string.Join("\n", _pbp.Lines.AsEnumerable().Reverse().Take(2));

            if (b.BoardState == BoardPhase.Result && _settledHeat != b.Heat) Settle(b, rows);
            _resultBox.style.display = result && _settledHeat == b.Heat ? DisplayStyle.Flex : DisplayStyle.None;
            DrawRows(rows, result);
            if (!held) UpdateStory(b, rows);

            if (_matchOver && held && (_podium == null || !_podium.Busy)) _match.style.display = DisplayStyle.Flex;
            if (_matchOver && _replay.Playing) _match.style.display = DisplayStyle.None;
            bool card = _match.resolvedStyle.display == DisplayStyle.Flex;
            _frame.EnableInClassList("bh-card-open", card);

            _replayButton?.SetEnabled(CanReplay);
            _primary.style.display = result && !card ? DisplayStyle.Flex : DisplayStyle.None;
            _primary.text = _matchOver ? "Results" : stageDone ? (Gauntlet.IsLast ? "Final standings" : "Next event") : "New heat";
            _primary.SetEnabled(!DemoMode.Active && !MeetSeries.Active);
            if (DemoMode.Active && stageDone)
            {
                float left = DemoMode.ResultSeconds - (Time.unscaledTime - _resultSince);
                _primary.text = Gauntlet.IsLast ? $"New series in {Mathf.CeilToInt(Mathf.Max(0f, left))}"
                                                : $"Next event in {Mathf.CeilToInt(Mathf.Max(0f, left))}";
                if (left <= 0f) _demoAdvance = true;
            }
            else if (MeetSeries.Active && stageDone)
            {
                float left = MeetSeries.ResultSeconds - (Time.unscaledTime - _resultSince);
                _primary.text = $"{MeetSeries.NextLabel} in {Mathf.CeilToInt(Mathf.Max(0f, left))}";
                if (left <= 0f) _seriesAdvance = true;
            }
        }

        void NewHeat(IBroadcastBoard b)
        {
            _heatSeen = b.Heat;
            _recordHolder = null;
            _heatTopSpeed = 0f;
            _resultBox.Clear();
            if (HeatPlayed) { b.HoldStart = true; return; }
            _replay.Clear();
            if (Director != null) { Director.FocusLock = null; Director.UserOrbitDeg = 0f; }
            ActionLog.BeginHeat(eventNumber, b.Heat);
        }

        void ToggleStandings() => _expanded = !_expanded;

        /// <summary>Collapsed standings: top 3 + 4th row (hot athlete in trouble, else 4th). Expanded: all 8.</summary>
        List<(int place, string name, string result, bool bad, PolicyRunner runner)> Shown(
            List<(int place, string name, string result, bool bad, PolicyRunner runner)> rows, out List<int> ranks)
        {
            ranks = Enumerable.Range(0, rows.Count).ToList();
            int n = Mathf.Max(1, collapsedRows);
            if (_expanded || rows.Count <= n) return rows;
            var pick = Enumerable.Range(0, n - 1).ToList();
            var hot = tension != null && tension.HotDanger >= TensionMeter.HotThreshold ? tension.Hot : null;
            int extra = hot == null ? -1 : rows.FindIndex(r => r.runner != null && r.runner == hot && !r.bad);
            if (extra < n - 1) extra = n - 1;
            pick.Add(extra);
            ranks = pick;
            return pick.Select(i => rows[i]).ToList();
        }

        void DrawRows(List<(int place, string name, string result, bool bad, PolicyRunner runner)> all, bool result)
        {
            var rows = Shown(all, out var ranks);
            while (_rows.Count < rows.Count)
            {
                var row = Add(_rowsBox, "bh-row");
                var place = AddLabel(row, "bh-c-place", "");
                var chip = AddLabel(row, "bh-c-chip", "");
                var name = AddLabel(row, "bh-c-name", "");
                var res = AddLabel(row, "bh-c-result", "");
                var gauge = new StatusBars { tooltip = "Stability (top) · effort & fatigue (bottom)" };
                row.Add(gauge);
                _gauges.Add(gauge);
                int index = _rows.Count;
                _rowRunner.Add(null);
                row.RegisterCallback<ClickEvent>(e => { ToggleLock(_rowRunner[index]); e.StopPropagation(); });
                var badge = AddLabel(row, "bh-c-badge", "");
                var conf = AddLabel(row, "bh-conf-pct", "");
                var expand = AddLabel(row, "bh-c-odds", "");
                expand.AddToClassList("bh-expand");
                expand.RegisterCallback<ClickEvent>(e => { ToggleStandings(); e.StopPropagation(); });
                _rows.Add((row, place, chip, name, badge, res, conf, expand));
            }
            string hint = all.Count <= Mathf.Max(1, collapsedRows) ? "" : (_expanded ? "▲" : $"{all.Count} ▼");
            string[] medal = { "gold", "silver", "bronze" };
            for (int i = 0; i < _rows.Count; i++)
            {
                var ui = _rows[i];
                bool on = i < rows.Count;
                ui.row.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
                if (!on) continue;
                var r = rows[i];
                ui.place.text = (r.place > 0 ? r.place : ranks[i] + 1).ToString();
                Chip(ui.chip, r.runner);
                ui.name.text = r.name;
                ui.result.text = r.result;
                bool wr = result && r.runner != null && r.runner == _recordHolder;
                ui.badge.text = wr ? "WR" : "";
                ui.badge.EnableInClassList("bh-badge-wr", wr);
                ui.badge.style.display = wr ? DisplayStyle.Flex : DisplayStyle.None;
                ui.expand.text = i == rows.Count - 1 ? hint : "";
                var tel = Telemetry(r.runner);
                _rowRunner[i] = r.runner;
                bool live = tel != null && tel.Ready && !r.bad && !result;
                _gauges[i].style.visibility = live ? Visibility.Visible : Visibility.Hidden;
                if (live) _gauges[i].Set(tension != null && tension.Danger.TryGetValue(r.runner, out var dz) ? 1f - dz
                                         : Mathf.InverseLerp(-0.05f, 0.10f, float.IsNaN(tel.BalanceMarginSmooth) ? 0.10f : tel.BalanceMarginSmooth), tel.Effort, tel.Fatigue);
                ui.row.EnableInClassList("bh-row-lock", Director != null && r.runner != null && Director.FocusLock == r.runner);
                bool hasConf = tel != null && !float.IsNaN(tel.Confidence) && !r.bad && tel.Confidence < 0.9f;
                ui.conf.text = hasConf ? $"{tel.Confidence * 100f:0}%" : r.bad ? "—" : "";
                ui.conf.style.color = hasConf ? Sparkline.ColorOf(tel.Confidence) : Sparkline.Muted;
                ui.row.EnableInClassList("bh-row-hot", tension != null && tension.Hot == r.runner && tension.HotDanger >= TensionMeter.HotThreshold && !r.bad);
                ui.row.EnableInClassList("bh-row-bad", r.bad);
                ui.row.EnableInClassList("bh-row-first", r.place == 1 && !result);
                for (int m = 0; m < 3; m++) ui.row.EnableInClassList("bh-row-" + medal[m], result && r.place == m + 1);
            }
        }

        void Settle(IBroadcastBoard b, List<(int place, string name, string result, bool bad, PolicyRunner runner)> rows)
        {
            _settledHeat = b.Heat;
            _resultSince = Time.unscaledTime;
            _resultBox.Clear();
            var winner = rows.FirstOrDefault(r => r.place == 1);
            ActionLog.EndHeat(eventNumber, b.Heat, rows);
            if (eventNumber > 0) WorldRecords(b, winner);
            HeatBests(rows, _resultBox);
            bool hasWinner = b.TryWinningMark(out _, out _, out _);
            if (winner.name != null) _pbp.Add(hasWinner ? $"{winner.name} wins — {winner.result}" : $"No finisher — {winner.name} places first ({winner.result})");
            if (winner.name != null && screens != null) screens.Banner(hasWinner ? $"{winner.name} WINS" : "NO FINISHER", 4f);
            if (MeetSeries.Active && !EventCompetition.CurrentHeatScored)
            {
                EventCompetition.ScoreHeat(rows.Select(r => (r.name, r.place)));
                _frozen = rows;
                AddLabel(_resultBox, "bh-card-good", MeetSeries.HeatSummary()).style.whiteSpace = WhiteSpace.Normal;
            }
            else if (Gauntlet.Active && !Gauntlet.CurrentHeatPlayed)
            {
                Gauntlet.Award(rows.Select(r => (r.name, r.place)));
                _frozen = rows;
                AddLabel(_resultBox, "bh-card-line", $"GAUNTLET {Gauntlet.Index + 1}/{Gauntlet.Events.Length} · " +
                    string.Join(" · ", Gauntlet.Table().Take(4).Select(t => $"{t.lane} {t.points}")));
                if (DemoMode.Active && DemoElo.RecordHeat(DemoElo.CurrentKey, rows.Select(r => (Odds.BodyOf(r.runner), r.place)).ToList()).Count > 0)
                    AddLabel(_resultBox, "bh-card-line", "ELO " + DemoElo.LastSummary).style.whiteSpace = WhiteSpace.Normal;
                if (DemoMode.Active && DemoSeason.Summary().Length > 0) AddLabel(_resultBox, "bh-card-line", DemoSeason.Summary());
            }
            else if (EventCompetition.Active && !EventCompetition.CurrentHeatScored)
            {
                EventCompetition.ScoreHeat(rows.Select(r => (r.name, r.place)));
            }
            if (!Gauntlet.Active && !MeetSeries.Active)
            {
                _matchOver = true;
                _frozen = rows;
                BuildMatch(b, rows);
            }
            if (HeatPlayed) b.HoldStart = true;
            _podium = FindAnyObjectByType<PodiumCeremony>();
        }

        /// <summary>Single-view post-race card: all 8 places, world record, photo-finish strip, heat bests, Replay + OK.</summary>
        void BuildMatch(IBroadcastBoard b, List<(int place, string name, string result, bool bad, PolicyRunner runner)> rows)
        {
            _match.Clear();
            AddLabel(_match, "bh-overlay-title", title);
            AddLabel(_match, "bh-overlay-sub", $"{subtitle} · final result");
            var body = Add(_match, "bh-match-body");

            string[] medal = { "gold", "silver", "bronze" };
            foreach (var r in rows)
            {
                var row = Add(body, "bh-row");
                AddLabel(row, "bh-c-place", r.place > 0 ? r.place.ToString() : "–");
                Chip(AddLabel(row, "bh-c-chip", ""), r.runner);
                AddLabel(row, "bh-c-name", r.name);
                AddLabel(row, "bh-c-result", r.result);
                if (r.place >= 1 && r.place <= 3) row.AddToClassList("bh-row-" + medal[r.place - 1]);
                row.EnableInClassList("bh-row-bad", r.bad);
            }
            if (eventNumber > 0 && Records.TryGet(eventNumber, out _, out var record))
                AddLabel(body, _recordHolder != null ? "bh-card-good" : "bh-card-line",
                         (_recordHolder != null ? "NEW WORLD RECORD · " : "World record · ") + record);
            var pfRec = FindAnyObjectByType<PhotoFinishRecorder>();
            if (pfRec != null && pfRec.HasCapture && pfRec.StripTexture != null)
            {
                var pfCard = Add(body, "bh-photofinish");
                string marginTxt = !float.IsNaN(pfRec.ClosestMarginSeconds)
                    ? $"PHOTO FINISH · MARGIN {pfRec.ClosestMarginSeconds:0.000} s"
                    : "PHOTO FINISH";
                AddLabel(pfCard, "bh-photofinish-cap", marginTxt);
                var pfImg = Add(pfCard, "bh-photofinish-img");
                pfImg.style.backgroundImage = new StyleBackground(pfRec.StripTexture);
            }
            HeatBests(rows, body);
            var bar = Add(_match, "bh-match-bar");
            _replayButton = Button(bar, "Replay", StartReplay, "bh-btn-small");
            _replayButton.SetEnabled(CanReplay);
            Button(bar, "OK", LeaveMatch, "bh-btn-small").AddToClassList("bh-btn-primary");
        }

        AthleteTelemetry Telemetry(PolicyRunner r) =>
            r == null ? null : tension != null ? tension.TelemetryOf(r) : r.GetComponent<AthleteTelemetry>();

        static string Body(PolicyRunner r) => Odds.BodyOf(r);

        void WorldRecords(IBroadcastBoard b, (int place, string name, string result, bool bad, PolicyRunner runner) winner)
        {
            var line = Add(_resultBox, "bh-wr");
            AddLabel(line, "bh-wr-title", "WR");
            int rank = 0;
            bool has = b.TryWinningMark(out var v, out var lower, out var text);
            if (has) rank = Records.Submit(eventNumber, v, lower, text, winner.name ?? "", Body(winner.runner), b.Heat + 1);
            var top = Records.Top(eventNumber);
            string holder = top.Count == 0 ? "" : Records.Holder(top[0]) + (string.IsNullOrEmpty(top[0].body) ? "" : $" · {top[0].body}");
            AddLabel(line, "bh-wr-mark", top.Count == 0 ? "no mark yet" : top[0].mark);
            AddLabel(line, "bh-wr-who", holder);
            var tag = AddLabel(line, "bh-wr-tag", rank == 1 ? "NEW RECORD!" : rank > 1 ? $"#{rank} ALL-TIME" : "");
            if (rank == 1)
            {
                _recordHolder = winner.runner;
                _pbp.Add($"WORLD RECORD! {winner.name} — {text}");
                if (arenaAudio != null) arenaAudio.NewRecord();
                if (screens != null) screens.Banner("WORLD RECORD", 7f);
                if (Director != null) Director.Pulse();
                if (isActiveAndEnabled && Application.isPlaying) StartCoroutine(PulseScale(tag, 1.08f, 0.35f, 6));
            }
            else if (rank > 1) _pbp.Add($"{winner.name} goes #{rank} on the all-time list");
            if (isActiveAndEnabled && Application.isPlaying) StartCoroutine(FadeOpacity(line, 0f, 1f, 0.45f, 0.25f));
        }

        void HeatBests(List<(int place, string name, string result, bool bad, PolicyRunner runner)> rows, VisualElement into)
        {
            var tel = rows.Select(r => (r.name, r.bad, t: Telemetry(r.runner))).Where(x => x.t != null && x.t.Ready).ToList();
            if (tel.Count == 0) return;
            var box = Add(into, "bh-bests");
            void Best(string caption, string value) { var c = Add(box, "bh-best"); AddLabel(c, "bh-best-cap", caption); AddLabel(c, "bh-best-val", value); }
            var fast = tel.OrderByDescending(x => x.t.PeakSpeedMps).First();
            bool race = tension == null || tension.kind == BroadcastDirector.Kind.Race;
            if (race) Best("TOP", $"{fast.t.PeakSpeedMps:0.0} m/s {fast.name}");
            var close = tel.Where(x => !x.bad && !float.IsNaN(x.t.Confidence)).OrderBy(x => x.t.MinConfidence).FirstOrDefault();
            if (close.t != null && close.t.MinConfidence < 0.5f) Best("CLOSE", $"{close.name} {close.t.MinConfidence * 100f:0}%");
        }

        void BuildStory()
        {
            _story = new VisualElement();
            _story.AddToClassList("bh-story");
            _dockBottom.Insert(0, _story);
            _story.pickingMode = PickingMode.Ignore;
            _storyChip = AddLabel(_story, "bh-c-chip", "");
            _storyName = AddLabel(_story, "bh-story-name", "");
            _storyTag = AddLabel(_story, "bh-story-tag", "");
            Add(_story, "bh-story-gap");
            _sSpeed = AddLabel(_story, "bh-story-val", "—");
            _sTired = AddLabel(_story, "bh-story-val", "");
            var conf = Add(_story, "bh-story-conf");
            _sConf = AddLabel(conf, "bh-story-val", "—");
            _storySpark = new Sparkline { capacity = 60 };
            _storySpark.AddToClassList("bh-story-spark");
            conf.Add(_storySpark);
            _story.style.visibility = Visibility.Hidden;
        }

        void UpdateStory(IBroadcastBoard b, List<(int place, string name, string result, bool bad, PolicyRunner runner)> rows)
        {
            if (_story == null) return;
            _ = Director;
            if (Time.unscaledTime >= _storyNext || b.BoardState != _storyPhase)
            {
                _storyNext = Time.unscaledTime + 1f;
                _storyPhase = b.BoardState;
                PolicyRunner who;
                string tag;
                if (b.BoardState == BoardPhase.Result) { who = rows.FirstOrDefault(r => r.place == 1).runner; tag = b.TryWinningMark(out _, out _, out _) ? "WINNER" : "1ST"; }
                else
                {
                    who = _director != null && _director.Subject != null ? _director.Subject
                        : tension != null && tension.Leader != null ? tension.Leader : rows.FirstOrDefault(r => !r.bad).runner;
                    tag = _director != null && _director.Current == BroadcastDirector.Shot.Hot ? "WOBBLING"
                        : b.BoardState == BoardPhase.Live ? "LEADER" : "READY";
                }
                var t = Telemetry(who);
                bool show = t != null && t.Ready && rows.Any(r => r.runner == who);
                _story.style.visibility = show ? Visibility.Visible : Visibility.Hidden;
                if (!show) _storyFor = null;
                else
                {
                    if (who != _storyFor)
                    {
                        _storyFor = who;
                        if (isActiveAndEnabled && Application.isPlaying) StartCoroutine(FadeOpacity(_story, 0.4f, 1f, 0.3f, 0f));
                    }
                    var row = rows.First(r => r.runner == who);
                    Chip(_storyChip, who);
                    _storyName.text = row.name;
                    _storyName.tooltip = Body(who);
                    string rec = t.RecoveryStage;
                    _storyTag.text = !string.IsNullOrEmpty(rec) ? rec : tag;
                    _storyTag.EnableInClassList("bh-story-tag-hot", tag == "WOBBLING" || !string.IsNullOrEmpty(rec));
                    _sSpeed.text = $"{t.SpeedMps:0.0} m/s";
                    _sTired.text = t.Fatigue >= 0.2f ? $"tired {t.Fatigue * 100f:0}%" : "";
                    _sTired.style.color = Sparkline.ColorOf(1f - t.Fatigue);
                    bool hasConf = !float.IsNaN(t.Confidence);
                    _sConf.text = hasConf ? $"balance {t.Confidence * 100f:0}%" : "—";
                    _sConf.style.color = hasConf ? Sparkline.ColorOf(t.Confidence) : Sparkline.Muted;
                    _storySpark.SetValues(t.ConfidenceHistory);
                }
            }

            if (b.BoardState != BoardPhase.Live) _liveSince = Time.unscaledTime;
            if (b.BoardState == BoardPhase.Live && Time.unscaledTime - _liveSince > 4f && Time.unscaledTime - _lastCall > 6f)
            {
                var fastest = rows.Where(r => !r.bad).Select(r => (r.name, t: Telemetry(r.runner))).Where(x => x.t != null && x.t.Ready)
                                  .OrderByDescending(x => x.t.PeakSpeedMps).FirstOrDefault();
                if (fastest.t != null && fastest.t.PeakSpeedMps > 2.5f && fastest.t.PeakSpeedMps > _heatTopSpeed + 0.15f)
                {
                    if (_heatTopSpeed > 0f) { _pbp.Add($"{fastest.name} hits {fastest.t.PeakSpeedMps:0.0} m/s, fastest of the heat"); _lastCall = Time.unscaledTime; }
                    _heatTopSpeed = fastest.t.PeakSpeedMps;
                }
            }
        }

        static IEnumerator FadeOpacity(VisualElement el, float from, float to, float duration, float delay)
        {
            if (el == null) yield break;
            el.style.opacity = from;
            if (delay > 0f) yield return new WaitForSecondsRealtime(delay);
            for (float t = 0f; t < duration; t += Time.unscaledDeltaTime)
            {
                if (el.panel == null) yield break;
                float u = Mathf.Clamp01(t / duration);
                el.style.opacity = Mathf.Lerp(from, to, 1f - (1f - u) * (1f - u));
                yield return null;
            }
            el.style.opacity = to;
        }

        static IEnumerator PulseScale(VisualElement el, float peak, float halfPeriod, int cycles)
        {
            if (el == null) yield break;
            for (int c = 0; c < cycles; c++)
            {
                float a = (c % 2 == 0) ? 1f : peak;
                float b = (c % 2 == 0) ? peak : 1f;
                for (float t = 0f; t < halfPeriod; t += Time.unscaledDeltaTime)
                {
                    if (el.panel == null) yield break;
                    float s = Mathf.Lerp(a, b, 0.5f - 0.5f * Mathf.Cos(Mathf.PI * Mathf.Clamp01(t / halfPeriod)));
                    el.style.scale = new Scale(new Vector3(s, s, 1f));
                    yield return null;
                }
            }
            el.style.scale = new Scale(Vector3.one);
        }

        void OnNearFall(PolicyRunner r)
        {
            string name = NameOf(r);
            if (name == null) return;
            _pbp.Add($"{name} is wobbling!");
        }

        void OnSave(PolicyRunner r) { var n = NameOf(r); if (n != null) _pbp.Add($"What a save by {n}!"); }

        string NameOf(PolicyRunner r) => B?.Rows.FirstOrDefault(x => x.runner == r).name;

        void OnDisable()
        {
            if (tension != null) { tension.NearFall -= OnNearFall; tension.Save -= OnSave; }
            _replay.Unhook();
            ActionLog.End();
        }

        public void FitToScreen()
        {
            var panel = _root.panel;
            if (panel == null) return;
            var full = panel.visualTree.layout;
            if (float.IsNaN(full.width) || full.width <= 1 || full.height <= 1) return;
            var safe = HudAnchors.SafeRectIn(full.size);
            float design = Mathf.Max(DesignWidth, MinDesignHeight * safe.width / safe.height);
            float s = safe.width / design;
            _safeTop.style.left = 0; _safeTop.style.right = 0; _safeTop.style.top = 0; _safeTop.style.height = Mathf.Max(0f, safe.yMin);
            _safeBottom.style.left = 0; _safeBottom.style.right = 0; _safeBottom.style.top = safe.yMax;
            _safeBottom.style.height = Mathf.Max(0f, full.height - safe.yMax);
            _frame.style.left = safe.xMin;
            _frame.style.top = safe.yMin;
            _frame.style.width = design;
            _frame.style.height = safe.height / s;
            _frame.style.transformOrigin = new TransformOrigin(0, 0);
            _frame.style.scale = new Scale(new Vector3(s, s, 1));

            float topH = _dockTop.layout.height, botH = _dockBottom.layout.height;
            if (float.IsNaN(topH) || float.IsNaN(botH) || topH <= 0f) return;
            var n = HudAnchors.SafeArea();
            float y0 = n.yMin + botH * s / full.height, y1 = n.yMax - topH * s / full.height;
            if (y1 - y0 < 0.05f) return;
            if (_viewCam == null && Camera.main != null) _viewCam = Camera.main.GetComponent<BroadcastCamera>();
            if (_viewCam != null) _viewCam.SetViewport(new Rect(n.xMin, y0, n.width, y1 - y0));
        }

        void OnDestroy() { if (_viewCam != null) _viewCam.ClearViewport(); }
    }
}
