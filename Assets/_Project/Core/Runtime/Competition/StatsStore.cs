using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace PoOlympic
{
    // ============================================================================================ save model (schema 1)

    /// <summary>
    /// The persisted competition save: per-agent statistics and ratings plus a capped match history. JSON
    /// (JsonUtility), field names as written. <see cref="schema_version"/> is explicit and checked on every load;
    /// <see cref="checksum"/> (FNV-1a 64 of the text with this field blanked) catches torn or edited files.
    /// Version history: 0 = the PlayerPrefs table "PoOlympic.AgentElo" ({"entries":[…]}, before 2026-12-06),
    /// 1 = this file. Upgrades live in <see cref="StatsMigrations"/>.
    /// </summary>
    [Serializable]
    public class StatsSave
    {
        public const int CurrentVersion = 1;
        /// <summary>Matches kept in <see cref="matches"/> (oldest dropped first; agent totals keep counting).</summary>
        public const int MaxMatches = 250;

        public int schema_version = CurrentVersion;
        public string saved_utc = "";
        public string checksum = "";
        public long next_match_id = 1;
        public List<AgentStats> agents = new();
        public List<MatchRecord> matches = new();
    }

    [Serializable]
    public class AgentStats
    {
        public string agent = "";
        public double elo = EloMath.DefaultRating;
        public double elo_peak = EloMath.DefaultRating;
        /// <summary>Pairwise games inside rated matches (an 8-lane event with 4 characters is 3 games each).</summary>
        public int wins, losses, draws;
        /// <summary>Rated matches played, and the ones this agent won outright (sole first place).</summary>
        public int matches, match_wins;
        public int tournaments_won;
        /// <summary>Signed: +n = n match wins in a row, −n = n matches without a win; 0 after a shared first place.</summary>
        public int streak;
        public int best_win_streak, worst_loss_streak;
        /// <summary>Sum of the points scored, and of score_delta (points minus the field's mean) over all matches.</summary>
        public long score_total;
        public double score_delta_total;
        public double last_elo_delta;
    }

    [Serializable]
    public class MatchRecord
    {
        public long id;
        public string utc = "";
        /// <summary>"event" (8-lane heat, characters rated on their best lane) or "head_to_head".</summary>
        public string kind = "event";
        public int event_number;
        public string event_name = "";
        public List<MatchEntry> entries = new();
    }

    [Serializable]
    public class MatchEntry
    {
        public string agent = "";
        /// <summary>1-based lane of this character's best entrant (0 for head-to-head).</summary>
        public int lane;
        /// <summary>Rank among the characters (ties share the best rank).</summary>
        public int place;
        public int score;
        /// <summary>score − the mean score of the other characters in the match.</summary>
        public double score_delta;
        public double elo_before, elo_after;
    }

    // ============================================================================================ migrations

    /// <summary>Upgrades older saves to <see cref="StatsSave.CurrentVersion"/>. Pure: text in, model out.</summary>
    public static class StatsMigrations
    {
        [Serializable] class VersionProbe { public int schema_version = -1; public List<LegacyEntry> entries; }

        [Serializable]
        public class LegacyEntry
        {
            public string agent = "";
            public float elo = (float)EloMath.DefaultRating;
            public int wins, losses, tournamentsWon;
        }

        [Serializable] class LegacyTable { public List<LegacyEntry> entries = new(); }

        /// <summary>Version of a save text: its schema_version, 0 for the legacy table, −1 when unparsable.</summary>
        public static int DetectVersion(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return -1;
            VersionProbe p;
            try { p = JsonUtility.FromJson<VersionProbe>(json); }
            catch (ArgumentException) { return -1; }
            if (p == null) return -1;
            if (p.schema_version >= 0) return p.schema_version;
            return p.entries != null ? 0 : -1;
        }

        /// <summary>Version 0 (PlayerPrefs table) → 1. Unknown agents, blank names and duplicates are dropped
        /// (first wins); ratings are sanitized and rounded.</summary>
        public static StatsSave FromLegacy(string legacyJson)
        {
            var save = new StatsSave();
            LegacyTable t;
            try { t = JsonUtility.FromJson<LegacyTable>(legacyJson ?? ""); }
            catch (ArgumentException) { return save; }
            if (t?.entries == null) return save;
            foreach (var e in t.entries)
            {
                if (e == null || AgentElo.IsBye(e.agent)) continue;
                string id = e.agent.Trim().ToUpperInvariant();
                if (save.agents.Exists(a => a.agent == id)) continue;
                double elo = EloMath.Round(EloMath.Sanitize(e.elo));
                save.agents.Add(new AgentStats
                {
                    agent = id, elo = elo, elo_peak = elo,
                    wins = Math.Max(0, e.wins), losses = Math.Max(0, e.losses), tournaments_won = Math.Max(0, e.tournamentsWon),
                });
            }
            return save;
        }

        /// <summary>Any known version → current. Null when the text is not a save, or is from a newer build
        /// (<paramref name="newer"/> true: the caller must not overwrite it).</summary>
        public static StatsSave Migrate(string json, out int fromVersion, out bool newer)
        {
            fromVersion = DetectVersion(json);
            newer = fromVersion > StatsSave.CurrentVersion;
            switch (fromVersion)
            {
                case 0: return FromLegacy(json);
                case StatsSave.CurrentVersion: return Parse(json);
                default:
                    if (newer) return Parse(json);        // best effort: unknown fields are ignored by JsonUtility
                    return null;
            }
        }

        static StatsSave Parse(string json)
        {
            try
            {
                var s = JsonUtility.FromJson<StatsSave>(json);
                if (s == null) return null;
                s.agents ??= new List<AgentStats>();
                s.matches ??= new List<MatchRecord>();
                s.agents.RemoveAll(a => a == null || AgentElo.IsBye(a.agent));
                foreach (var a in s.agents)
                {
                    a.agent = a.agent.Trim().ToUpperInvariant();
                    a.elo = EloMath.Round(EloMath.Sanitize(a.elo));
                }
                return s;
            }
            catch (ArgumentException) { return null; }
        }
    }

    // ============================================================================================ backends

    /// <summary>Named text slots ("main", "tmp", "bak1"…) plus an atomic promote of one slot over another.</summary>
    public interface IStatsBackend
    {
        string Read(string slot);                    // null when missing or unreadable
        void Write(string slot, string text);
        void Delete(string slot);
        /// <summary>Replace <paramref name="target"/> with <paramref name="source"/> in one step; source is gone after.</summary>
        void Promote(string source, string target);
        void Flush();
        string Describe();
    }

    public sealed class MemoryStatsBackend : IStatsBackend
    {
        public readonly Dictionary<string, string> Slots = new();
        public string Read(string slot) => Slots.TryGetValue(slot, out var s) ? s : null;
        public void Write(string slot, string text) => Slots[slot] = text;
        public void Delete(string slot) => Slots.Remove(slot);
        public void Promote(string source, string target)
        {
            if (!Slots.TryGetValue(source, out var s)) throw new IOException($"no slot {source}");
            Slots[target] = s;
            Slots.Remove(source);
        }
        public void Flush() { }
        public string Describe() => "memory";
    }

    /// <summary>One file per slot: &lt;dir&gt;/&lt;name&gt;.json, &lt;name&gt;.tmp.json, &lt;name&gt;.bak1.json… Promote is
    /// File.Replace (an atomic rename on NTFS and POSIX), falling back to delete + move where unsupported.</summary>
    public sealed class FileStatsBackend : IStatsBackend
    {
        readonly string _dir, _name;

        public FileStatsBackend(string directory, string name = "poolympic_stats")
        {
            _dir = directory;
            _name = name;
        }

        public string PathOf(string slot) => Path.Combine(_dir, slot == StatsStore.MainSlot ? $"{_name}.json" : $"{_name}.{slot}.json");

        public string Read(string slot)
        {
            try { return File.Exists(PathOf(slot)) ? File.ReadAllText(PathOf(slot), Encoding.UTF8) : null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        public void Write(string slot, string text)
        {
            Directory.CreateDirectory(_dir);
            using var fs = new FileStream(PathOf(slot), FileMode.Create, FileAccess.Write, FileShare.None);
            var bytes = new UTF8Encoding(false).GetBytes(text);
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(true);                                         // on disk before it can be promoted
        }

        public void Delete(string slot)
        {
            if (File.Exists(PathOf(slot))) File.Delete(PathOf(slot));
        }

        public void Promote(string source, string target)
        {
            string src = PathOf(source), dst = PathOf(target);
            if (!File.Exists(dst)) { File.Move(src, dst); return; }
            try { File.Replace(src, dst, null); }
            catch (PlatformNotSupportedException) { File.Delete(dst); File.Move(src, dst); }
        }

        public void Flush() { }
        public string Describe() => PathOf(StatsStore.MainSlot);
    }

    /// <summary>WebGL: PlayerPrefs (IndexedDB; Save() is the commit). One key per slot.</summary>
    public sealed class PlayerPrefsStatsBackend : IStatsBackend
    {
        readonly string _prefix;
        public PlayerPrefsStatsBackend(string prefix = "PoOlympic.Stats") => _prefix = prefix;
        string Key(string slot) => $"{_prefix}.{slot}";
        public string Read(string slot) => PlayerPrefs.HasKey(Key(slot)) ? PlayerPrefs.GetString(Key(slot)) : null;
        public void Write(string slot, string text) => PlayerPrefs.SetString(Key(slot), text);
        public void Delete(string slot) => PlayerPrefs.DeleteKey(Key(slot));
        public void Promote(string source, string target)
        {
            var s = Read(source) ?? throw new IOException($"no slot {source}");
            PlayerPrefs.SetString(Key(target), s);
            PlayerPrefs.DeleteKey(Key(source));
            PlayerPrefs.Save();
        }
        public void Flush() => PlayerPrefs.Save();
        public string Describe() => $"PlayerPrefs {_prefix}.*";
    }

    // ============================================================================================ store

    /// <summary>
    /// Load / save of <see cref="StatsSave"/> through an <see cref="IStatsBackend"/>.
    ///
    /// Save (write-and-swap): the text (checksummed) goes to "tmp", is read back and verified, the current main (only
    /// if it is itself valid) is rotated into bak1 → bak2 → bak3 (bak3 dropped), then tmp is promoted over main in one
    /// step. A crash before the promote leaves the old main; after it, the new one. A corrupt main never displaces a
    /// good backup.
    ///
    /// Load: main → bak1 → bak2 → bak3, the first that parses, matches its checksum and has a known schema. A bad main
    /// is kept as "corrupt" for inspection and the recovered data is saved straight back. Nothing valid and no main at
    /// all: the legacy PlayerPrefs table (version 0) when there is one, else a fresh save. A main from a newer build
    /// is read (best effort) but never overwritten: <see cref="ReadOnly"/>.
    /// </summary>
    public sealed class StatsStore
    {
        public const string MainSlot = "main", TempSlot = "tmp", CorruptSlot = "corrupt";
        public static readonly string[] BackupSlots = { "bak1", "bak2", "bak3" };
        const string ChecksumPlaceholder = "@@checksum@@";

        public enum Source { Main, Backup, Legacy, Fresh }

        public readonly struct LoadReport
        {
            public readonly Source From;
            public readonly int FromVersion;
            public readonly string Detail;
            public LoadReport(Source from, int fromVersion, string detail) { From = from; FromVersion = fromVersion; Detail = detail ?? ""; }
            public override string ToString() => $"{From} (schema {FromVersion}){(Detail.Length > 0 ? ": " + Detail : "")}";
        }

        readonly IStatsBackend _backend;
        readonly Func<string> _readLegacy;
        readonly Action _deleteLegacy;
        readonly Func<DateTime> _clock;

        public IStatsBackend Backend => _backend;
        public LoadReport LastLoad { get; private set; }
        /// <summary>The main save is from a newer build: changes stay in memory and are never written.</summary>
        public bool ReadOnly { get; private set; }

        public StatsStore(IStatsBackend backend, Func<string> readLegacy = null, Action deleteLegacy = null, Func<DateTime> clock = null)
        {
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _readLegacy = readLegacy;
            _deleteLegacy = deleteLegacy;
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        // ---------------------------------------------------------------------------------- checksum
        /// <summary>FNV-1a 64 of the UTF-8 text, 16 lower-case hex digits.</summary>
        public static string Hash(string text)
        {
            ulong h = 14695981039346656037UL;
            foreach (byte b in Encoding.UTF8.GetBytes(text ?? ""))
            {
                h ^= b;
                h *= 1099511628211UL;
            }
            return h.ToString("x16");
        }

        /// <summary>JSON with a valid checksum (does not touch the backend).</summary>
        public string Serialize(StatsSave save)
        {
            save.schema_version = StatsSave.CurrentVersion;
            save.saved_utc = _clock().ToString("yyyy-MM-ddTHH:mm:ssZ");
            save.checksum = ChecksumPlaceholder;
            string text = JsonUtility.ToJson(save, true);
            string hash = Hash(text);
            save.checksum = hash;
            return text.Replace("\"" + ChecksumPlaceholder + "\"", "\"" + hash + "\"");
        }

        /// <summary>The text carries a checksum and it matches.</summary>
        public static bool ChecksumValid(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            StatsSave s;
            try { s = JsonUtility.FromJson<StatsSave>(text); }
            catch (ArgumentException) { return false; }
            if (s == null || string.IsNullOrEmpty(s.checksum) || s.checksum == ChecksumPlaceholder) return false;
            string blank = text.Replace("\"" + s.checksum + "\"", "\"" + ChecksumPlaceholder + "\"");
            return Hash(blank) == s.checksum;
        }

        /// <summary>Validate one slot's text: (model, version, newer, problem). Model null = unusable.</summary>
        static (StatsSave save, int version, bool newer, string problem) Check(string text)
        {
            if (text == null) return (null, -1, false, "missing");
            int v = StatsMigrations.DetectVersion(text);
            if (v < 0) return (null, v, false, "unparsable");
            if (v == 0) return (null, v, false, "legacy table in a save slot");
            if (v <= StatsSave.CurrentVersion && !ChecksumValid(text)) return (null, v, false, "checksum mismatch");
            var s = StatsMigrations.Migrate(text, out _, out bool newer);
            return s == null ? (null, v, newer, "unreadable") : (s, v, newer, "");
        }

        // ---------------------------------------------------------------------------------- load
        public StatsSave Load()
        {
            ReadOnly = false;
            string mainText = _backend.Read(MainSlot);
            var (main, mainVersion, newer, problem) = Check(mainText);
            if (main != null)
            {
                ReadOnly = newer;
                LastLoad = new LoadReport(Source.Main, mainVersion, newer ? "newer build's save: read-only" : "");
                if (newer) Debug.LogWarning($"[StatsStore] {_backend.Describe()} is schema {mainVersion} (this build: {StatsSave.CurrentVersion}); it is read but never overwritten.");
                return main;
            }

            var issues = new List<string> { $"main {problem}" };
            for (int i = 0; i < BackupSlots.Length; i++)
            {
                var (bak, v, bakNewer, p) = Check(_backend.Read(BackupSlots[i]));
                if (bak == null || bakNewer) { issues.Add($"{BackupSlots[i]} {(bakNewer ? "newer" : p)}"); continue; }
                if (mainText != null) TryKeepCorrupt(mainText);
                LastLoad = new LoadReport(Source.Backup, v, $"recovered from {BackupSlots[i]} ({string.Join(", ", issues)})");
                Debug.LogWarning($"[StatsStore] {_backend.Describe()}: {LastLoad}");
                Save(bak, rotate: false);                               // heal main; the backups stay as they are
                return bak;
            }

            if (mainText != null)
            {
                // a main that exists but is broken, and no usable backup: keep it aside, start fresh
                TryKeepCorrupt(mainText);
                LastLoad = new LoadReport(Source.Fresh, -1, $"no valid save ({string.Join(", ", issues)}); started fresh");
                Debug.LogWarning($"[StatsStore] {_backend.Describe()}: {LastLoad}");
                var fresh = new StatsSave();
                Save(fresh, rotate: false);
                return fresh;
            }

            string legacy = _readLegacy?.Invoke();
            if (!string.IsNullOrEmpty(legacy) && StatsMigrations.DetectVersion(legacy) == 0)
            {
                var migrated = StatsMigrations.FromLegacy(legacy);
                LastLoad = new LoadReport(Source.Legacy, 0, $"migrated {migrated.agents.Count} ratings from PlayerPrefs");
                if (Save(migrated, rotate: false)) _deleteLegacy?.Invoke();
                return migrated;
            }

            LastLoad = new LoadReport(Source.Fresh, StatsSave.CurrentVersion, "");
            return new StatsSave();
        }

        void TryKeepCorrupt(string text)
        {
            try { _backend.Write(CorruptSlot, text); }
            catch (Exception e) { Debug.LogWarning($"[StatsStore] could not keep the corrupt save: {e.Message}"); }
        }

        // ---------------------------------------------------------------------------------- save
        /// <summary>Write-and-swap (see the class summary). False when read-only or the write failed (the previous
        /// main is then untouched).</summary>
        public bool Save(StatsSave save, bool rotate = true)
        {
            if (save == null) throw new ArgumentNullException(nameof(save));
            if (ReadOnly) return false;
            if (save.matches.Count > StatsSave.MaxMatches) save.matches.RemoveRange(0, save.matches.Count - StatsSave.MaxMatches);
            try
            {
                string text = Serialize(save);
                _backend.Write(TempSlot, text);
                if (_backend.Read(TempSlot) != text || !ChecksumValid(text))
                    throw new IOException("read-back of the new save does not match");

                if (rotate)
                {
                    string current = _backend.Read(MainSlot);
                    if (current != null && Check(current).save != null)
                    {
                        for (int i = BackupSlots.Length - 1; i > 0; i--)
                        {
                            string older = _backend.Read(BackupSlots[i - 1]);
                            if (older != null) _backend.Write(BackupSlots[i], older);
                        }
                        _backend.Write(BackupSlots[0], current);
                    }
                }
                _backend.Promote(TempSlot, MainSlot);
                _backend.Flush();
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[StatsStore] save to {_backend.Describe()} failed: {e.Message}");
                try { _backend.Delete(TempSlot); } catch (Exception) { /* nothing more to do */ }
                return false;
            }
        }

        /// <summary>Delete the save, its backups, the corrupt copy and the legacy table.</summary>
        public void Wipe()
        {
            foreach (var slot in new[] { MainSlot, TempSlot, CorruptSlot }) _backend.Delete(slot);
            foreach (var slot in BackupSlots) _backend.Delete(slot);
            _deleteLegacy?.Invoke();
            _backend.Flush();
            ReadOnly = false;
        }
    }
}
