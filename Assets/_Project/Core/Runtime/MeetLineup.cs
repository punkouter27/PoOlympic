using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PoOlympic
{
    /// <summary>
    /// The meet chosen in the main menu: the athlete in each of the 8 lanes and the event. Survives scene loads (static).
    /// Event scenes are roster scenes (every roster body in every lane); LaneLineup keeps the picked body per lane.
    /// </summary>
    public static class MeetLineup
    {
        public const string MenuScene = "MainMenu";
        public static readonly string[] Roster = { "MATT", "ZOMBIE", "GRANDMA", "KIM", "TONG" };

        public static string[] Athletes { get; private set; } = Enumerable.Repeat(Roster[0], 8).ToArray();
        public static int EventNumber { get; private set; } = 1;

        public static void Set(string[] athletes, int eventNumber)
        {
            Athletes = athletes.ToArray();
            EventNumber = eventNumber;
        }

        public static bool MenuAvailable => Application.CanStreamedLevelBeLoaded(MenuScene);

        /// <summary>The number the player sees for each event (the menu tiles' 01-16), by canonical event number:
        /// registered by the main menu from its catalogue, read by the HUD so one event has one number everywhere.</summary>
        static readonly Dictionary<int, int> _displayNumbers = new();

        public static void SetDisplayNumbers(IEnumerable<(int number, int shown)> numbers)
        {
            _displayNumbers.Clear();
            foreach (var (number, shown) in numbers) if (number > 0 && shown > 0) _displayNumbers[number] = shown;
        }

        /// <summary>The menu's number for this canonical event number; false before the menu registered them.</summary>
        public static bool TryDisplayNumber(int number, out int shown) => _displayNumbers.TryGetValue(number, out shown);

        /// <summary>The final standings of the last gauntlet or RUN ALL series (several lines, "" if none), shown on
        /// the menu after it returns there.</summary>
        public static string LastFinal { get; internal set; } = "";

        /// <summary>The last gauntlet / RUN ALL series in rows: the menu shows it once as the Series results card and
        /// clears it on OK (null: no card). Demo series never set it.</summary>
        public static SeriesResult LastSeries { get; set; }
        /// <summary>Champion of the last gauntlet / RUN ALL series ("" if none): the menu's one-line reminder.</summary>
        public static string LastChampion { get; private set; } = "";

        /// <summary>A gauntlet or RUN ALL series ended (not in demo mode): the menu's card and bottom line.</summary>
        internal static void SeriesFinished(SeriesResult result)
        {
            if (DemoMode.Active || result == null) return;
            LastSeries = result;
            LastChampion = result.Champion;
        }

        public static void ReturnToMenu()
        {
            if (!MenuAvailable) return;
            EventCompetition.Abandon();
            GameSettings.SimSpeed = 1f;
            Load(MenuScene);
        }

        static bool _loading;
        static float _loadAt;
        /// <summary>A load that has not finished after this long no longer blocks the next request (no dead end).</summary>
        public const float LoadTimeoutSeconds = 20f;
        /// <summary>A scene is on its way (callers that change state before Load check this first; HudAnchors shows
        /// its veil and takes no input meanwhile).</summary>
        public static bool Loading => _loading && Time.unscaledTime - _loadAt < LoadTimeoutSeconds;

        /// <summary>The one place a scene is loaded. LoadScene switches at the next frame; until the new scene is in,
        /// a second request (a double tap, the demo watchdog and the HUD countdown together) is dropped: false.
        /// Not LoadSceneAsync: unloading an event scene in the background crashed Unity 6000.6 natively (GPU Resident
        /// Drawer job, twice out of twice in StateFlowTests, 2026-10-11).</summary>
        public static bool Load(string scene)
        {
            if (Loading) return false;
            if (!Application.CanStreamedLevelBeLoaded(scene)) { Debug.LogError($"[MeetLineup] scene '{scene}' is not in Build Settings"); return false; }
            // a paused (or frozen) scene never hands its timeScale 0 to the next one
            BroadcastHud.ClearPause();
            Time.timeScale = SimSpeedController.EffectiveScale;
            _loading = true;
            _loadAt = Time.unscaledTime;
            SceneManager.sceneLoaded -= OnLoaded;
            SceneManager.sceneLoaded += OnLoaded;
            SceneManager.LoadScene(scene);
            return true;
        }

        static void OnLoaded(Scene scene, LoadSceneMode mode) => _loading = false;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Athletes = Enumerable.Repeat(Roster[0], EventCompetition.EntrantCount).ToArray();
            EventNumber = 1;
            _loading = false;
            _displayNumbers.Clear();
            LastFinal = "";
            LastSeries = null;
            LastChampion = "";
        }
    }

    /// <summary>
    /// Gauntlet (game layer): a series of events played back to back with the menu's lineup; one heat per event,
    /// points per place (10-8-6-5-4-3-2-1) summed per lane. Survives scene loads (static); BroadcastHud awards the
    /// points on each result card and moves on with Next().
    /// </summary>
    public static class Gauntlet
    {
        public static readonly int[] PointsTable = { 10, 8, 6, 5, 4, 3, 2, 1 };
        public static int[] Events { get; private set; } = Array.Empty<int>();
        static string[] _scenes = Array.Empty<string>();
        public static int Index { get; private set; }
        public static bool Active => Index < Events.Length;
        public static bool IsLast => Index == Events.Length - 1;
        /// <summary>The current stage's heat has been scored (further heats of this scene wait for Next()).</summary>
        public static bool CurrentHeatPlayed { get; private set; }
        static readonly int[] _points = new int[EventCompetition.EntrantCount];
        static readonly int[] _wins = new int[EventCompetition.EntrantCount];   // first places per lane
        static Dictionary<string, float> _eloBefore = new();
        /// <summary>Final table of the last completed gauntlet (menu), empty if none.</summary>
        public static string LastResult { get; private set; } = "";

        public static void Begin(int[] events, string[] scenes)
        {
            Events = events.ToArray();
            _scenes = scenes.ToArray();
            Index = 0;
            CurrentHeatPlayed = false;
            Array.Clear(_points, 0, _points.Length);
            Array.Clear(_wins, 0, _wins.Length);
            _eloBefore = SeriesResult.Snapshot(MeetLineup.Athletes);
            Load();
        }

        static void Load()
        {
            MeetLineup.Set(MeetLineup.Athletes, Events[Index]);
            MeetLineup.Load(_scenes[Index]);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Abandon();
            _scenes = Array.Empty<string>();
            Array.Clear(_points, 0, _points.Length);
            Array.Clear(_wins, 0, _wins.Length);
            _eloBefore = new Dictionary<string, float>();
            LastResult = "";
        }

        /// <summary>Lane number (1-8) from a HUD name such as "L3", "Z3", "S8", "M1".</summary>
        public static int LaneOf(string name)
        {
            var digits = new string(name.Where(char.IsDigit).ToArray());
            return int.TryParse(digits, out var k) ? k : 0;
        }

        public static void Award(IEnumerable<(string name, int place)> results)
        {
            foreach (var (name, place) in results)
            {
                int lane = LaneOf(name);
                if (lane < 1 || lane > _points.Length || place < 1 || place > PointsTable.Length) continue;
                _points[lane - 1] += PointsTable[place - 1];
                if (place == 1) _wins[lane - 1]++;
            }
            CurrentHeatPlayed = true;
        }

        public static IEnumerable<(string lane, int points)> Table() =>
            Enumerable.Range(0, Math.Min(_points.Length, MeetLineup.Athletes.Length)).OrderByDescending(k => _points[k])
                .Select(k => ($"Lane {k + 1} {MeetLineup.Athletes[k]}", _points[k]));

        /// <summary>Points of lane index 0-7 in the running gauntlet.</summary>
        public static int PointsOf(int laneIndex) => _points[laneIndex];

        public static void Next()
        {
            if (MeetLineup.Loading) return;      // a scene is already on its way: Load would drop this one, with Index moved on
            if (IsLast)
            {
                LastResult = string.Join("\n", Table().Take(3).Select((x, i) => $"{i + 1}. {x.lane} — {x.points} pts"));
                if (DemoMode.Active) { DemoMode.SeriesFinished(); return; }   // demo: straight into the next series
                MeetLineup.LastFinal = "GAUNTLET FINAL STANDINGS\n" + LastResult;
                MeetLineup.SeriesFinished(SeriesResult.Build(SeriesResult.GauntletMode, Events.Length, MeetLineup.Athletes,
                    _points, _wins, SeriesResult.From(_eloBefore), AgentElo.GetElo));
                Abandon();
                MeetLineup.ReturnToMenu();
                return;
            }
            Index++;
            CurrentHeatPlayed = false;
            Load();
        }

        public static void Abandon()
        {
            Events = Array.Empty<int>();
            Index = 0;
            CurrentHeatPlayed = false;
        }
    }

    /// <summary>
    /// An event field of 8 entrants, run together in one heat on the scene's 8 lanes (every event has exactly 8
    /// athletes, 2026-11-22; it was 16 in two rows of 8 from 2026-11-12). With fewer than 8 distinct roster athletes the
    /// lanes repeat athletes — each keeps its own lane label (MATT L&lt;n&gt;, ZOMBIE Z&lt;n&gt;, GRANDMA G&lt;n&gt;, KIM K&lt;n&gt;), so two
    /// MATTs read e.g. L2 and L6. No BYE: a race is not a bracket.
    /// </summary>
    public static class EventCompetition
    {
        public const int EntrantCount = 8;
        public const int HeatSize = EntrantCount;
        public const int HeatCount = EntrantCount / HeatSize;

        static int _eventNumber, _heat;
        static string _scene = "";
        static string[] _entrants = Array.Empty<string>();
        static readonly int[] _points = new int[EntrantCount];
        static bool _skipped;
        static int _matchSerial;
        public static bool Active { get; private set; }
        /// <summary>Id of the running event in the lifecycle hooks (<see cref="MatchLifecycle.Global"/>).</summary>
        public static string MatchId { get; private set; } = "";
        public static bool CurrentHeatScored { get; private set; }
        /// <summary>"GRANDMA +8 · KIM +3 · MATT -5 …": the rating changes of the event just finished ("" if unrated).</summary>
        public static string LastEloSummary { get; private set; } = "";
        public static IReadOnlyList<string> Entrants => _entrants;
        /// <summary>Points of entrant 0-7 in the running event (its place in its own heat, 10-8-6-5-4-3-2-1).</summary>
        public static int PointsOf(int entrant) => _points[entrant];
        public static int HeatNumber => _heat + 1;
        public static bool HasNextHeat => Active && _heat + 1 < HeatCount;
        public static bool IsFinalHeat => Active && !HasNextHeat;

        public static string[] DrawParticipants(IReadOnlyList<string> roster, System.Random random)
        {
            if (roster == null || roster.Count == 0) throw new ArgumentException("At least one agent is required.", nameof(roster));
            if (random == null) throw new ArgumentNullException(nameof(random));
            const int rowSize = 8;
            int rows = EntrantCount / rowSize;
            var participants = new List<string>(EntrantCount);
            for (int row = 0; row < rows; row++)
            {
                var entrants = roster.OrderBy(_ => random.Next()).Take(Math.Min(roster.Count, rowSize)).ToList();
                while (entrants.Count < rowSize) entrants.Add(roster[random.Next(roster.Count)]);
                participants.AddRange(entrants.OrderBy(_ => random.Next()));
            }
            return participants.ToArray();
        }

        public static string[] ParticipantsForHeat(string[] participants, int heatIndex)
        {
            if (participants == null || participants.Length != EntrantCount)
                throw new ArgumentException($"An event needs exactly {EntrantCount} participants.", nameof(participants));
            if (heatIndex < 0 || heatIndex >= HeatCount) throw new ArgumentOutOfRangeException(nameof(heatIndex));
            return participants.Skip(heatIndex * HeatSize).Take(HeatSize).ToArray();
        }

        public static bool Begin(int eventNumber, string scene, string[] participants)
        {
            if (participants == null || participants.Length != EntrantCount)
                throw new ArgumentException($"An event needs exactly {EntrantCount} participants.", nameof(participants));
            if (participants.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("Participant names cannot be empty.", nameof(participants));

            _eventNumber = eventNumber;
            _scene = scene ?? "";
            _entrants = participants.ToArray();
            _heat = 0;
            _skipped = false;
            LastEloSummary = "";
            CurrentHeatScored = false;
            Array.Clear(_points, 0, _points.Length);
            Active = true;
            MatchId = $"event{eventNumber:00}#{++_matchSerial}";
            MatchLifecycle.Global.RaiseMatchStart(new MatchStartInfo(MatchId, eventNumber, _entrants.ToArray()));
            return LoadHeat();
        }

        static IReadOnlyList<(string agent, int score)> Scores(IEnumerable<int> entrants) =>
            entrants.Select(i => (_entrants[i], _points[i])).ToList();

        static void AnnounceHeat(bool skipped)
        {
            var heat = Enumerable.Range(_heat * HeatSize, HeatSize);
            MatchLifecycle.Global.RaiseRoundEnd(new RoundEndInfo(MatchId, _heat + 1, skipped, skipped ? null : Scores(heat)));
            if (!IsFinalHeat) return;
            var standings = Scores(Enumerable.Range(0, EntrantCount).OrderByDescending(i => _points[i]).ThenBy(i => i));
            MatchLifecycle.Global.RaiseMatchComplete(new MatchCompleteInfo(MatchId, _eventNumber, !_skipped, standings, _lastDeltas));
        }

        static Dictionary<string, float> _lastDeltas = new();

        public static bool ScoreHeat(IEnumerable<(string name, int place)> results)
        {
            if (!Active || CurrentHeatScored) return false;
            foreach (var (name, place) in results)
            {
                int lane = Gauntlet.LaneOf(name);
                if (lane < 1 || lane > HeatSize || place < 1 || place > Gauntlet.PointsTable.Length) continue;
                _points[_heat * HeatSize + lane - 1] = Gauntlet.PointsTable[place - 1];
            }
            CurrentHeatScored = true;
            // the event is complete: every character is rated against every other on its best placing. An event
            // with a heat that never produced a result (SkipHeat) is not rated.
            _lastDeltas = new Dictionary<string, float>();
            if (IsFinalHeat && !_skipped)
            {
                var deltas = AgentElo.RecordEvent(_entrants, _points, _eventNumber, _scene);
                _lastDeltas = deltas;
                LastEloSummary = string.Join(" · ", deltas.OrderByDescending(d => d.Value)
                    .Select(d => $"{d.Key} {(d.Value >= 0f ? "+" : "")}{Mathf.RoundToInt(d.Value)}"));
            }
            AnnounceHeat(skipped: false);
            return true;
        }

        /// <summary>The current heat stalled (the series watchdog): it scores no points and the event is not rated.</summary>
        public static void SkipHeat()
        {
            if (!Active || CurrentHeatScored) return;
            _skipped = true;
            CurrentHeatScored = true;
            _lastDeltas = new Dictionary<string, float>();
            AnnounceHeat(skipped: true);
        }

        public static bool NextHeat()
        {
            if (!HasNextHeat || !CurrentHeatScored) return false;
            _heat++;
            CurrentHeatScored = false;
            return LoadHeat();
        }

        public static string FinalSummary()
        {
            if (!Active || !IsFinalHeat || !CurrentHeatScored) return "";
            return string.Join(" · ", Enumerable.Range(0, EntrantCount)
                .OrderByDescending(i => _points[i])
                .ThenBy(i => i)
                .Take(3)
                .Select((i, rank) => $"{rank + 1}. {_entrants[i]} ({LaneNames.Tag(_entrants[i], i + 1)}) {_points[i]} pts"));
        }

        public static void Abandon()
        {
            Active = false;
            CurrentHeatScored = false;
            _skipped = false;
            _eventNumber = 0;
            _scene = "";
            _entrants = Array.Empty<string>();
            _heat = 0;
            MatchId = "";
            Array.Clear(_points, 0, _points.Length);
        }

        static bool LoadHeat()
        {
            var lineup = ParticipantsForHeat(_entrants, _heat);
            MeetLineup.Set(lineup, _eventNumber);
            if (MeetLineup.Load(_scene)) return true;
            Abandon();
            return false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Abandon(); LastEloSummary = ""; _matchSerial = 0; _lastDeltas = new Dictionary<string, float>(); }
    }
}
