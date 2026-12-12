using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>What an 8-athlete event shows on the broadcast HUD.</summary>
    public interface IStandingsBoard
    {
        string SubtitleExtra { get; }
        string ClockLine { get; }
        string InfoLine { get; }
        /// <summary>In display order: place (0 while live), name, result text, highlight (out / DQ), the athlete.</summary>
        IEnumerable<(int place, string name, string result, bool bad, PolicyRunner runner)> Rows { get; }
        /// <summary>Countdown / GO / winner text, empty for none.</summary>
        string Banner { get; }
        void Restart();
    }

    public enum BoardPhase { Ready, Live, Result }

    /// <summary>Game-layer view of an event (D3 broadcast + betting): phase, heat counter, a start hold for the betting
    /// window, and the winner's mark for the records table.</summary>
    public interface IBroadcastBoard : IStandingsBoard
    {
        BoardPhase BoardState { get; }
        int Heat { get; }
        /// <summary>While true the event stays in Ready with its countdown reset (betting window).</summary>
        bool HoldStart { get; set; }
        /// <summary>Result phase only: the winner's mark (false when the heat has no valid mark, e.g. everyone DQ).</summary>
        bool TryWinningMark(out double value, out bool lowerIsBetter, out string text);
    }

    /// <summary>Athlete body lookup helpers (roster prefix or contract asset name).</summary>
    public static class Odds
    {
        public static string BodyOf(PolicyRunner r)
        {
            if (r == null) return "";
            string contract = r.contractJson != null ? r.contractJson.name : "";
            if (r.athletePrefix.StartsWith("Z") || contract.Contains("zombie")) return "ZOMBIE";
            if (r.athletePrefix.StartsWith("G") || contract.Contains("grandma")) return "GRANDMA";
            if (r.athletePrefix.StartsWith("K") || contract.Contains("kim")) return "KIM";
            if (r.athletePrefix.StartsWith("T") || contract.Contains("tong")) return "TONG";
            return "MATT";
        }

        public static bool IsZombie(PolicyRunner r) => BodyOf(r) == "ZOMBIE";
    }

    /// <summary>
    /// World records: the best winning marks per event (top <see cref="Keep"/>, PlayerPrefs JSON), each with the mark
    /// text, holder (lane label), body, heat and date. Rank 1 = the world record. The pre-list single record
    /// (poolympic.record.NN = "value|text · who") is migrated on first read.
    /// </summary>
    public static class Records
    {
        public const int Keep = 5;

        [Serializable] public class Entry { public double value; public string mark; public string holder; public string body; public string date; public int heat; }
        [Serializable] class Table { public bool lowerIsBetter; public List<Entry> entries = new(); }

        static string Key(int ev) => $"poolympic.records.{ev:00}";
        static string OldKey(int ev) => $"poolympic.record.{ev:00}";

        static Table Load(int ev)
        {
            var json = PlayerPrefs.GetString(Key(ev), "");
            if (json.Length > 0)
            {
                try { return JsonUtility.FromJson<Table>(json) ?? new Table(); } catch (ArgumentException) { return new Table(); }
            }
            var t = new Table();
            var s = PlayerPrefs.GetString(OldKey(ev), "");
            int bar = s.IndexOf('|');
            if (bar > 0 && double.TryParse(s.Substring(0, bar), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
            {
                var rest = s.Substring(bar + 1);
                int dot = rest.LastIndexOf(" · ", StringComparison.Ordinal);
                t.entries.Add(new Entry { value = v, mark = dot > 0 ? rest.Substring(0, dot) : rest, holder = dot > 0 ? rest.Substring(dot + 3) : "", body = "", date = "" });
            }
            return t;
        }

        static void Save(int ev, Table t)
        {
            PlayerPrefs.SetString(Key(ev), JsonUtility.ToJson(t));
            PlayerPrefs.Save();
        }

        /// <summary>Best first; empty when the event has no record yet.</summary>
        public static IReadOnlyList<Entry> Top(int ev) => Load(ev).entries;

        /// <summary>The world record: "mark · holder" text.</summary>
        public static bool TryGet(int ev, out double value, out string text)
        {
            var top = Load(ev).entries;
            value = 0; text = "";
            if (top.Count == 0) return false;
            value = top[0].value;
            text = Describe(top[0]);
            return true;
        }

        public static string Describe(Entry e) =>
            e.mark + (string.IsNullOrEmpty(e.holder) ? "" : $" · {Holder(e)}") + (string.IsNullOrEmpty(e.body) ? "" : $" ({e.body})");

        /// <summary>The holder's lane label with the body's initial (records saved before the fix read "L4" for MATT).</summary>
        public static string Holder(Entry e) => LaneNames.Relabel(e.holder, e.body);

        /// <summary>Stores the mark if it makes the top <see cref="Keep"/>. Returns its rank (1 = new world record) or 0.</summary>
        public static int Submit(int ev, double value, bool lowerIsBetter, string mark, string holder, string body = "", int heat = 0)
        {
            var t = Load(ev);
            t.lowerIsBetter = lowerIsBetter;
            int rank = t.entries.Count(e => lowerIsBetter ? e.value <= value : e.value >= value) + 1;   // ties: the older mark stays ahead
            if (rank > Keep) return 0;
            t.entries.Insert(rank - 1, new Entry { value = value, mark = mark, holder = holder, body = body, heat = heat,
                                                    date = DateTime.Now.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture) });
            while (t.entries.Count > Keep) t.entries.RemoveAt(t.entries.Count - 1);
            Save(ev, t);
            return rank;
        }

        /// <summary>Signed gap of a mark to the world record in the mark's own unit, "better" = negative for lower-is-better
        /// events. NaN without a record.</summary>
        public static double GapToRecord(int ev, double value)
        {
            var top = Load(ev).entries;
            return top.Count == 0 ? double.NaN : value - top[0].value;
        }

        public static void Clear(int ev) { PlayerPrefs.DeleteKey(Key(ev)); PlayerPrefs.DeleteKey(OldKey(ev)); PlayerPrefs.Save(); }
    }

    /// <summary>
    /// Play-by-play ticker lines from a board, by diffing its rows frame to frame (works for every event without
    /// per-event hooks): start, lead changes (debounced), athletes going out, the result.
    /// </summary>
    public sealed class Commentary
    {
        public readonly List<string> Lines = new();
        public int MaxLines = 4;
        readonly Dictionary<string, bool> _bad = new();
        BoardPhase _phase = BoardPhase.Ready;
        int _heat = -1;
        string _leader = "", _pending = "";
        float _pendingSince, _lastLeadCall = -99f;
        public float LeadCooldown = 4f;                  // s between lead-change calls (neck-and-neck races flip often)
        /// <summary>What the AI commentator is told about the heat (event, standings); asked only when a line is sent.</summary>
        public Func<string> Context;

        public void Add(string line)
        {
            Lines.Add(line);
            while (Lines.Count > MaxLines) Lines.RemoveAt(0);
        }

        public void Update(IBroadcastBoard b, float time)
        {
            if (b.Heat != _heat) { _heat = b.Heat; _bad.Clear(); _leader = _pending = ""; Add($"Heat {b.Heat + 1} — athletes to their marks"); }
            var rows = b.Rows.ToList();
            if (b.BoardState != _phase)
            {
                if (b.BoardState == BoardPhase.Live) Add("And they're off!");
                _phase = b.BoardState;
            }
            if (b.BoardState == BoardPhase.Live && rows.Count > 0)
            {
                var top = rows.FirstOrDefault(r => !r.bad).name ?? "";
                if (top != _leader)
                {
                    if (top != _pending) { _pending = top; _pendingSince = time; }
                    else if (time - _pendingSince > 1.2f && top.Length > 0 && time - _lastLeadCall > LeadCooldown)
                    {
                        if (_leader.Length > 0) { Add($"{top} takes the lead from {_leader}"); _lastLeadCall = time; }
                        _leader = top;
                    }
                }
            }
            foreach (var r in rows)
            {
                _bad.TryGetValue(r.name, out var was);
                if (r.bad && !was && b.BoardState != BoardPhase.Ready) Add($"{r.name} is out — {r.result}");
                _bad[r.name] = r.bad;
            }
        }
    }
}
