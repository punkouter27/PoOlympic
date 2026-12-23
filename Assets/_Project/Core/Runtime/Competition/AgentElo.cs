using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Persistent Elo ratings, per-agent statistics and match history. Initial rating 1000, K = 32 (owner rule
    /// 2026-11-22, kept when the save moved to a file on 2026-12-06; ratings saved before keep their values).
    /// The arithmetic is <see cref="EloMath"/>; the save is <see cref="StatsStore"/> (versioned JSON with
    /// schema_version, checksum, write-and-swap, 3 rotating backups, recovery): a file in persistentDataPath, or
    /// PlayerPrefs on WebGL. The old PlayerPrefs table under <see cref="Key"/> is migrated once on first load.
    /// Ratings move after every completed 8-athlete event (<see cref="RecordEvent"/>): each character against each
    /// other character, on their best placing.
    /// </summary>
    public static class AgentElo
    {
        /// <summary>The legacy PlayerPrefs table (schema 0), read once for migration and then deleted.</summary>
        public const string Key = "PoOlympic.AgentElo";
        public const float DefaultElo = (float)EloMath.DefaultRating;
        public const float KFactor = (float)EloMath.KFactor;

        /// <summary>Read-only view of one agent (the rows callers have always used).</summary>
        [Serializable]
        public class Entry
        {
            public string agent = "";
            public float elo = DefaultElo;
            public int wins;
            public int losses;
            public int tournamentsWon;
        }

        public static event Action Changed;

        static StatsStore _store;
        static StatsSave _save;
        static bool _customStore;

        public static bool IsCustomStore => _customStore;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _store = null; _save = null; _customStore = false; Changed = null; }

        static StatsStore CreateDefaultStore()
        {
            IStatsBackend backend = Application.platform == RuntimePlatform.WebGLPlayer
                ? new PlayerPrefsStatsBackend()
                : new FileStatsBackend(Application.persistentDataPath);
            return new StatsStore(backend,
                () => PlayerPrefs.HasKey(Key) ? PlayerPrefs.GetString(Key) : null,
                () => { PlayerPrefs.DeleteKey(Key); PlayerPrefs.Save(); });
        }

        /// <summary>The store in use (created on first access).</summary>
        public static StatsStore Store => _store ??= CreateDefaultStore();

        static StatsSave Data => _save ??= Store.Load();

        /// <summary>Use another store until the returned scope is disposed (tests: never touch the real save).</summary>
        public static IDisposable UseStore(StatsStore store)
        {
            var (prevStore, prevSave, prevCustom) = (_store, _save, _customStore);
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _save = null;
            _customStore = true;
            return new Scope(() => { _store = prevStore; _save = prevSave; _customStore = prevCustom; });
        }

        /// <summary>A throwaway in-memory store (tests).</summary>
        public static IDisposable UseMemoryStore() => UseStore(new StatsStore(new MemoryStatsBackend()));

        sealed class Scope : IDisposable
        {
            Action _undo;
            public Scope(Action undo) => _undo = undo;
            public void Dispose() { _undo?.Invoke(); _undo = null; }
        }

        /// <summary>Drop the in-memory copy (the next read loads the save again).</summary>
        public static void Reload() => _save = null;

        static void Commit(bool notifyCloud = true)
        {
            Store.Save(Data);
            Changed?.Invoke();
            if (notifyCloud && !_customStore)
                AzureEloSync.NotifyLocalSave(ExportSnapshotCopy());
        }

        /// <summary>Returns a deep copy of the current save for safe background cloud sync.</summary>
        public static StatsSave ExportSnapshotCopy() =>
            JsonUtility.FromJson<StatsSave>(JsonUtility.ToJson(Data)) ?? new StatsSave();

        /// <summary>
        /// Reconciles an incoming cloud <see cref="StatsSave"/> against local state:
        ///   - Cloud strictly ahead (higher next_match_id, or equal with more agents/matches) -> adopts cloud, saves locally.
        ///   - Local strictly ahead (offline matches not yet in cloud) -> keeps local and returns true so caller pushes up.
        ///   - Both have data at the same/overlapping version -> merges unseen match records and adopts newer agent rows.
        /// </summary>
        public static bool ApplyCloudSnapshot(StatsSave cloud)
        {
            if (cloud == null) return false;
            var local = Data;
            int localAgents = local.agents?.Count ?? 0;
            int cloudAgents = cloud.agents?.Count ?? 0;
            int localMatches = local.matches?.Count ?? 0;
            int cloudMatches = cloud.matches?.Count ?? 0;

            if (cloudAgents == 0 && cloudMatches == 0)
                return localAgents > 0 || localMatches > 0;

            bool cloudAhead = cloud.next_match_id > local.next_match_id
                || (cloud.next_match_id == local.next_match_id && (cloudAgents > localAgents || cloudMatches > localMatches));

            if (cloudAhead)
            {
                _save = JsonUtility.FromJson<StatsSave>(JsonUtility.ToJson(cloud)) ?? new StatsSave();
                _save.agents ??= new List<AgentStats>();
                _save.matches ??= new List<MatchRecord>();
                Commit(notifyCloud: false);
                return false;
            }

            // Local is ahead (e.g. offline races played before sync): signal caller to push local snapshot to cloud.
            bool localAhead = local.next_match_id > cloud.next_match_id
                || localAgents > cloudAgents
                || localMatches > cloudMatches;
            return localAhead;
        }

        public static bool IsBye(string agent) =>
            string.IsNullOrWhiteSpace(agent) || string.Equals(agent.Trim(), "BYE", StringComparison.OrdinalIgnoreCase);

        static string Id(string agent) => agent.Trim().ToUpperInvariant();

        static AgentStats Find(string agent) => Data.agents.Find(x => x.agent == Id(agent));

        static AgentStats Ensure(string agent)
        {
            var e = Find(agent);
            if (e != null) return e;
            e = new AgentStats { agent = Id(agent) };
            Data.agents.Add(e);
            return e;
        }

        static Entry View(AgentStats s) => s == null ? null : new Entry
        {
            agent = s.agent, elo = (float)s.elo, wins = s.wins, losses = s.losses, tournamentsWon = s.tournaments_won,
        };

        /// <summary>Current Elo rating for an agent (1000 before any rated match; 0 for a BYE).</summary>
        public static float GetElo(string agent)
        {
            if (IsBye(agent)) return 0f;
            var e = Find(agent);
            return e != null ? (float)e.elo : DefaultElo;
        }

        public static int GetRoundedElo(string agent) => IsBye(agent) ? 0 : Mathf.RoundToInt(GetElo(agent));

        public static Entry GetEntry(string agent) => IsBye(agent) ? null : View(Find(agent) ?? new AgentStats { agent = Id(agent) });

        /// <summary>Full statistics of an agent (a fresh default row when it never played; null for a BYE). A copy.</summary>
        public static AgentStats GetStats(string agent)
        {
            if (IsBye(agent)) return null;
            var s = Find(agent);
            return s == null ? new AgentStats { agent = Id(agent) } : JsonUtility.FromJson<AgentStats>(JsonUtility.ToJson(s));
        }

        /// <summary>The newest matches first (at most <paramref name="max"/>; the save keeps the last 250).</summary>
        public static IReadOnlyList<MatchRecord> History(int max = int.MaxValue) =>
            Data.matches.AsEnumerable().Reverse().Take(Math.Max(0, max)).ToList();

        /// <summary>
        /// Rate one finished event. entrants[i] scored points[i] (repeats of a character allowed); a character's mark
        /// is its best entrant. Every pair of characters is one game (win 1, tie ½, loss 0) at K / (characters − 1),
        /// so a whole event moves a rating about as much as one head-to-head match. Expectations use the ratings
        /// from before the event. The match goes into the history. Returns the rating change per character (empty
        /// with fewer than two characters: nothing is recorded).
        /// </summary>
        public static Dictionary<string, float> RecordEvent(IReadOnlyList<string> entrants, IReadOnlyList<int> points,
                                                            int eventNumber = 0, string eventName = "")
        {
            var best = new Dictionary<string, (int points, int lane)>();
            var order = new List<string>();
            for (int i = 0; i < entrants.Count && i < points.Count; i++)
            {
                if (IsBye(entrants[i])) continue;
                string id = Id(entrants[i]);
                if (!best.TryGetValue(id, out var b)) { best[id] = (points[i], i + 1); order.Add(id); }
                else if (points[i] > b.points) best[id] = (points[i], i + 1);
            }
            var deltas = new Dictionary<string, float>();
            if (order.Count < 2) return deltas;

            var rows = order.Select(Ensure).ToList();
            var marks = order.Select(id => best[id].points).ToList();
            var before = rows.Select(r => r.elo).ToList();
            var result = EloMath.Event(before, marks);
            var ranks = EloMath.Ranks(marks);
            double total = marks.Sum();

            var record = NewRecord("event", eventNumber, eventName ?? "");
            for (int i = 0; i < rows.Count; i++)
            {
                rows[i].elo = result.Ratings[i];
                rows[i].wins += result.Wins[i];
                rows[i].losses += result.Losses[i];
                rows[i].draws += result.Draws[i];
                deltas[order[i]] = (float)(rows[i].elo - before[i]);
                double othersMean = (total - marks[i]) / (rows.Count - 1);
                record.entries.Add(new MatchEntry
                {
                    agent = order[i], lane = best[order[i]].lane, place = ranks[i], score = marks[i],
                    score_delta = Math.Round(marks[i] - othersMean, 4), elo_before = before[i], elo_after = rows[i].elo,
                });
            }
            ApplyMatchStats(record);
            Commit();
            return deltas;
        }

        static MatchRecord NewRecord(string kind, int eventNumber, string eventName) => new()
        {
            id = Data.next_match_id++,
            utc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            kind = kind, event_number = eventNumber, event_name = eventName,
        };

        /// <summary>Match-level totals and streaks: a sole first place is a match win, anything else ends a win
        /// streak (a shared first place resets the streak to 0).</summary>
        static void ApplyMatchStats(MatchRecord record)
        {
            int firsts = record.entries.Count(e => e.place == 1);
            foreach (var e in record.entries)
            {
                var s = Ensure(e.agent);
                s.matches++;
                s.score_total += e.score;
                s.score_delta_total = Math.Round(s.score_delta_total + e.score_delta, 4);
                s.last_elo_delta = Math.Round(e.elo_after - e.elo_before, 4);
                s.elo_peak = Math.Max(s.elo_peak, s.elo);
                if (e.place == 1 && firsts == 1)
                {
                    s.match_wins++;
                    s.streak = s.streak > 0 ? s.streak + 1 : 1;
                }
                else if (e.place == 1) s.streak = 0;
                else s.streak = s.streak < 0 ? s.streak - 1 : -1;
                s.best_win_streak = Math.Max(s.best_win_streak, s.streak);
                s.worst_loss_streak = Math.Max(s.worst_loss_streak, -s.streak);
            }
            Data.matches.Add(record);
        }

        /// <summary>The character won a whole series (MeetSeries): counted in <see cref="Entry.tournamentsWon"/>.</summary>
        public static void RecordTournamentWin(string champion)
        {
            if (IsBye(champion)) return;
            Ensure(champion).tournaments_won++;
            Commit();
        }

        /// <summary>Wipe ratings, statistics and history (the save, its backups and the legacy table).</summary>
        public static void Reset()
        {
            Store.Wipe();
            _save = new StatsSave();
            Changed?.Invoke();
            if (!_customStore)
                AzureEloSync.NotifyLocalReset();
        }
    }
}
