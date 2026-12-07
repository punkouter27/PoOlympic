using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #16 (Zero-Key Offline AI Broadcast Director &amp; Persistent Rivalry Memory):
    /// Works out of the box with zero API keys and zero internet connectivity, complementing <see cref="AiCommentator"/>:
    ///   - Tracks head-to-head wins and win streaks across heats (persisted in PlayerPrefs under <see cref="PrefKey"/>).
    ///   - Rewrites plain broadcast calls into vivid, physics- and rivalry-aware one-liners incorporating live
    ///     <see cref="AgentElo"/> ratings, upsets, and <see cref="BioLimitsRunner"/> fatigue states.
    /// </summary>
    public static class LocalRivalryCommentator
    {
        public const string PrefKey = "PoOlympic.Rivalries";
        public const int MaxLineChars = 90;

        [Serializable]
        public sealed class PairRecord
        {
            public string a = "";
            public string b = "";
            public int aWins;
            public int bWins;
        }

        [Serializable]
        sealed class RivalryLedger
        {
            public List<PairRecord> pairs = new();
            public string streakAgent = "";
            public int streakCount;
        }

        static RivalryLedger _cache;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => _cache = null;

        static RivalryLedger Load()
        {
            if (_cache != null) return _cache;
            string raw = PlayerPrefs.GetString(PrefKey, "");
            if (string.IsNullOrEmpty(raw)) return _cache = new RivalryLedger();
            try { _cache = JsonUtility.FromJson<RivalryLedger>(raw) ?? new RivalryLedger(); }
            catch (ArgumentException) { _cache = new RivalryLedger(); }
            return _cache;
        }

        static void Save()
        {
            if (_cache == null) return;
            PlayerPrefs.SetString(PrefKey, JsonUtility.ToJson(_cache));
            PlayerPrefs.Save();
        }

        public static void ClearAll()
        {
            _cache = new RivalryLedger();
            PlayerPrefs.DeleteKey(PrefKey);
            PlayerPrefs.Save();
        }

        /// <summary>Records a completed head-to-head result (winner over runnerUp) and updates streak memory.</summary>
        public static void RecordResult(string winner, string runnerUp)
        {
            if (string.IsNullOrWhiteSpace(winner)) return;
            string w = winner.Trim().ToUpperInvariant();
            var led = Load();
            if (string.Equals(led.streakAgent, w, StringComparison.OrdinalIgnoreCase))
                led.streakCount++;
            else
            {
                led.streakAgent = w;
                led.streakCount = 1;
            }

            if (!string.IsNullOrWhiteSpace(runnerUp))
            {
                string r = runnerUp.Trim().ToUpperInvariant();
                if (!string.Equals(w, r, StringComparison.OrdinalIgnoreCase))
                {
                    string lo = string.CompareOrdinal(w, r) < 0 ? w : r;
                    string hi = lo == w ? r : w;
                    var rec = led.pairs.Find(p => p.a == lo && p.b == hi);
                    if (rec == null)
                    {
                        rec = new PairRecord { a = lo, b = hi };
                        led.pairs.Add(rec);
                    }
                    if (w == lo) rec.aWins++;
                    else rec.bWins++;
                }
            }
            Save();
        }

        public static (int aWins, int bWins) GetHeadToHead(string agentA, string agentB)
        {
            if (string.IsNullOrWhiteSpace(agentA) || string.IsNullOrWhiteSpace(agentB)) return (0, 0);
            string a = agentA.Trim().ToUpperInvariant();
            string b = agentB.Trim().ToUpperInvariant();
            string lo = string.CompareOrdinal(a, b) < 0 ? a : b;
            string hi = lo == a ? b : a;
            var rec = Load().pairs.Find(p => p.a == lo && p.b == hi);
            if (rec == null) return (0, 0);
            return a == lo ? (rec.aWins, rec.bWins) : (rec.bWins, rec.aWins);
        }

        public static (string agent, int count) CurrentStreak()
        {
            var led = Load();
            return (led.streakAgent, led.streakCount);
        }

        /// <summary>
        /// Synthesizes a vivid, deterministic broadcast line (≤ 90 chars) without any external API key, enriching
        /// plain calls with ELO upsets, rivalry scorelines, weather, or biomechanical fatigue.
        /// </summary>
        public static string Rewrite(string plainCall, string leader = "", string challenger = "", float leaderFatigue = 0f, bool isWin = false)
        {
            if (string.IsNullOrWhiteSpace(plainCall)) return "";
            string baseText = plainCall.Trim();
            string l = string.IsNullOrWhiteSpace(leader) ? "" : leader.Trim().ToUpperInvariant();
            string c = string.IsNullOrWhiteSpace(challenger) ? "" : challenger.Trim().ToUpperInvariant();

            var sb = new StringBuilder(110);
            if (isWin && l.Length > 0)
            {
                var (stAgent, stCount) = CurrentStreak();
                var (lw, cw) = GetHeadToHead(l, c);
                float lElo = AgentElo.GetElo(l), cElo = c.Length > 0 ? AgentElo.GetElo(c) : lElo;
                if (c.Length > 0 && lElo + 40f < cElo)
                    sb.Append($"UPSET! {l} topples favorite {c} — {baseText}");
                else if (stAgent == l && stCount >= 3)
                    sb.Append($"{l} makes it {stCount} straight! {baseText}");
                else if (c.Length > 0 && lw + cw >= 2)
                    sb.Append($"{l} leads {c} {lw}-{cw} lifetime — {baseText}");
                else if (leaderFatigue > 0.65f)
                    sb.Append($"Running on fumes! {l} hangs on: {baseText}");
                else
                    sb.Append($"Photo-crisp finish: {baseText}");
            }
            else if (leaderFatigue > 0.60f && l.Length > 0)
            {
                sb.Append($"{l} legs heavy ({Mathf.RoundToInt(leaderFatigue * 100f)}% fatigue) — {baseText}");
            }
            else if (Weather.Active && Weather.Wet)
            {
                sb.Append($"Slick {Weather.City} track: {baseText}");
            }
            else if (Weather.Active && Weather.WindMps >= 6f)
            {
                sb.Append($"Fighting {Weather.WindMps:0} m/s gusts: {baseText}");
            }
            else
            {
                sb.Append(baseText);
            }

            string res = sb.ToString().Replace('\n', ' ').Replace('\r', ' ').Trim();
            return res.Length > MaxLineChars ? res.Substring(0, MaxLineChars - 1) + "…" : res;
        }
    }
}
