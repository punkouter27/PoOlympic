using System;
using System.Collections.Generic;
using System.Linq;

namespace PoOlympic
{
    public enum BracketFormat { SingleElimination, DoubleElimination, FreeForAll }

    public enum BracketSeeding
    {
        /// <summary>Highest rating = seed 1; equal ratings by id (ordinal).</summary>
        ByRating,
        /// <summary>The input order is the seed order.</summary>
        AsGiven,
        /// <summary>A deterministic shuffle of the input from <see cref="BracketOptions.ShuffleSeed"/> (SplitMix64,
        /// identical on every platform and runtime, unlike System.Random).</summary>
        Shuffled,
    }

    public enum BracketSide { Winners, Losers, GrandFinal, Heats }

    public enum BracketMatchState
    {
        /// <summary>A participant is still to come from an earlier match.</summary>
        Waiting,
        Ready,
        InProgress,
        Complete,
        /// <summary>Settled without play: a BYE in it (the real participant, if any, advances).</summary>
        Walkover,
        /// <summary>Never needed (the grand-final reset when the winners' side won the first grand final).</summary>
        NotNeeded,
    }

    public sealed class BracketEntrant
    {
        public readonly string Id;
        public readonly double Rating;
        public BracketEntrant(string id, double rating = EloMath.DefaultRating)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("entrant id is empty", nameof(id));
            Id = id.Trim();
            Rating = rating;
        }
    }

    public sealed class BracketOptions
    {
        public BracketSeeding Seeding = BracketSeeding.ByRating;
        public ulong ShuffleSeed;
        /// <summary>Free-for-all: entrants per heat (the game's 8 lanes).</summary>
        public int FieldSize = EventCompetition.EntrantCount;
        /// <summary>Free-for-all: finishers per heat who reach the next round (capped so every round shrinks).</summary>
        public int AdvancePerHeat = EventCompetition.EntrantCount / 2;
        /// <summary>Double elimination: a second grand final when the losers'-side champion wins the first.</summary>
        public bool GrandFinalReset = true;
        /// <summary>Prefix of match ids in the lifecycle hooks (several brackets can share one hub).</summary>
        public string BracketId = "bracket";
    }

    /// <summary>
    /// One match of a bracket. Elimination matches have 2 slots; a free-for-all heat has up to FieldSize. A slot holds
    /// an entrant id, or null for a BYE once resolved.
    /// </summary>
    public sealed class BracketMatch
    {
        internal enum SlotKind { Seed, WinnerOf, LoserOf }

        internal sealed class Slot
        {
            public SlotKind Kind;
            public BracketMatch From;
            public bool Resolved;
            public string Entrant;                              // null = BYE
        }

        public string Id { get; internal set; }
        public BracketSide Side { get; internal set; }
        public int Round { get; internal set; }                 // 1-based within its side
        public int Index { get; internal set; }                 // 0-based within its round
        public BracketMatchState State { get; internal set; }
        internal readonly List<Slot> Slots = new();
        internal readonly List<string> FinishOrder = new();     // complete: best first (BYEs excluded)

        /// <summary>Known participants in slot order (BYEs and unresolved slots left out).</summary>
        public IReadOnlyList<string> Participants => Slots.Where(s => s.Resolved && s.Entrant != null).Select(s => s.Entrant).ToList();
        public bool AllSlotsResolved => Slots.All(s => s.Resolved);
        public string Winner => FinishOrder.Count > 0 ? FinishOrder[0] : null;
        /// <summary>Elimination: the loser (null after a walkover). Heats: unused.</summary>
        public string Loser => Side != BracketSide.Heats && FinishOrder.Count > 1 ? FinishOrder[1] : null;
        public IReadOnlyList<string> Results => FinishOrder;
        public bool IsSettled => State is BracketMatchState.Complete or BracketMatchState.Walkover or BracketMatchState.NotNeeded;
        public override string ToString() => $"{Id} [{State}] {string.Join(" v ", Slots.Select(s => !s.Resolved ? "?" : s.Entrant ?? "BYE"))}";
    }

    /// <summary>
    /// Deterministic tournament scheduler (pure C#: no Unity objects, no clocks, no randomness beyond its own seeded
    /// shuffle), for single elimination, double elimination and free-for-all heats.
    ///
    /// Seeding: <see cref="BracketSeeding"/>. Elimination brackets are sized to the next power of two; seeds take the
    /// standard lines (1 v N, 2 v N−1 …, seeds 1 and 2 only meet in the final) and the missing seeds are BYEs, so the top
    /// seeds get the byes. A match with a BYE is a walkover at once: the real entrant advances, its "loser" is a BYE,
    /// which in double elimination walks the next losers'-side opponent through too. Double elimination drops winners'-
    /// side losers into alternating halves of the losers' side (no immediate rematch), then a grand final with an
    /// optional reset. Free-for-all: balanced heats of up to FieldSize, serpentine by seed; the top AdvancePerHeat of each
    /// heat go through, reseeded by finish then seed, until one final heat ranks everyone left.
    ///
    /// Use: <see cref="ReadyMatches"/> → <see cref="StartMatch"/> (optional) → <see cref="ReportWinner"/> /
    /// <see cref="ReportResult"/>; repeat until <see cref="IsComplete"/>. Lifecycle hooks (optional) fire for every match
    /// start and completion and for every round whose matches are all settled.
    /// </summary>
    public sealed class BracketScheduler
    {
        public BracketFormat Format { get; }
        public BracketOptions Options { get; }
        public IReadOnlyList<string> Seeds => _seeds;                // seed 1 first
        public IReadOnlyList<BracketMatch> Matches => _matches;
        public string Champion { get; private set; }
        public bool IsComplete => Champion != null;

        readonly List<string> _seeds;
        readonly List<BracketMatch> _matches = new();
        readonly MatchLifecycle _hooks;
        readonly HashSet<string> _roundsAnnounced = new();
        // eliminations: entrant -> (stage, tiebreak) — later stage = better; lower tiebreak = better
        readonly Dictionary<string, (int stage, int tiebreak)> _out = new();
        BracketMatch _wbFinal, _lbChampionFrom, _gf1, _gf2;
        bool _lbChampionIsLoser;
        int _heatRound;

        BracketScheduler(BracketFormat format, List<string> seeds, BracketOptions options, MatchLifecycle hooks)
        {
            Format = format;
            Options = options;
            _seeds = seeds;
            _hooks = hooks;
        }

        // =========================================================================================== creation
        public static BracketScheduler Create(BracketFormat format, IEnumerable<BracketEntrant> entrants,
                                              BracketOptions options = null, MatchLifecycle hooks = null)
        {
            options ??= new BracketOptions();
            if (entrants == null) throw new ArgumentNullException(nameof(entrants));
            if (options.FieldSize < 2) throw new ArgumentException("FieldSize must be at least 2", nameof(options));
            var list = entrants.Where(e => e != null && !AgentElo.IsBye(e.Id)).ToList();   // a BYE entrant is just a bye
            var dupes = list.GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (dupes.Count > 0) throw new ArgumentException($"duplicate entrant ids: {string.Join(", ", dupes)}", nameof(entrants));
            if (list.Count == 0) throw new ArgumentException("a bracket needs at least one entrant", nameof(entrants));

            var b = new BracketScheduler(format, Seed(list, options), options, hooks);
            if (b._seeds.Count == 1) { b.Champion = b._seeds[0]; return b; }
            switch (format)
            {
                case BracketFormat.SingleElimination: b.BuildWinners(); break;
                case BracketFormat.DoubleElimination: b.BuildWinners(); b.BuildLosersAndFinal(); break;
                case BracketFormat.FreeForAll: b.BuildHeatRound(b._seeds); break;
                default: throw new ArgumentOutOfRangeException(nameof(format));
            }
            b.Propagate();
            return b;
        }

        static List<string> Seed(List<BracketEntrant> list, BracketOptions o)
        {
            switch (o.Seeding)
            {
                case BracketSeeding.AsGiven:
                    return list.Select(e => e.Id).ToList();
                case BracketSeeding.Shuffled:
                {
                    var ids = list.Select(e => e.Id).ToList();
                    ulong state = o.ShuffleSeed;
                    for (int i = ids.Count - 1; i > 0; i--)
                    {
                        int j = (int)(SplitMix64(ref state) % (ulong)(i + 1));
                        (ids[i], ids[j]) = (ids[j], ids[i]);
                    }
                    return ids;
                }
                default:
                    return list.OrderByDescending(e => EloMath.Sanitize(e.Rating)).ThenBy(e => e.Id, StringComparer.Ordinal)
                        .Select(e => e.Id).ToList();
            }
        }

        public static ulong SplitMix64(ref ulong state)
        {
            ulong z = state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        public static int NextPowerOfTwo(int n)
        {
            int p = 1;
            while (p < n) p <<= 1;
            return p;
        }

        /// <summary>Standard bracket line order for size p (a power of two): p=8 → 1 8 4 5 2 7 3 6.</summary>
        public static int[] SeedLines(int p)
        {
            var lines = new List<int> { 1 };
            while (lines.Count < p)
            {
                int size = lines.Count * 2;
                lines = lines.SelectMany(s => new[] { s, size + 1 - s }).ToList();
            }
            return lines.ToArray();
        }

        BracketMatch Add(BracketSide side, int round, int index, string id)
        {
            var m = new BracketMatch { Side = side, Round = round, Index = index, Id = id, State = BracketMatchState.Waiting };
            _matches.Add(m);
            return m;
        }

        static BracketMatch.Slot SeedSlot(string entrant) => new() { Kind = BracketMatch.SlotKind.Seed, Resolved = true, Entrant = entrant };
        static BracketMatch.Slot WinnerOf(BracketMatch m) => new() { Kind = BracketMatch.SlotKind.WinnerOf, From = m };
        static BracketMatch.Slot LoserOf(BracketMatch m) => new() { Kind = BracketMatch.SlotKind.LoserOf, From = m };

        List<BracketMatch> Round(BracketSide side, int round) => _matches.Where(m => m.Side == side && m.Round == round).OrderBy(m => m.Index).ToList();

        int WinnersRounds => (int)Math.Round(Math.Log(NextPowerOfTwo(_seeds.Count), 2));

        void BuildWinners()
        {
            int p = NextPowerOfTwo(_seeds.Count), k = WinnersRounds;
            var lines = SeedLines(p);
            for (int i = 0; i < p / 2; i++)
            {
                var m = Add(BracketSide.Winners, 1, i, $"W1-{i + 1}");
                foreach (int seed in new[] { lines[2 * i], lines[2 * i + 1] })
                    m.Slots.Add(SeedSlot(seed <= _seeds.Count ? _seeds[seed - 1] : null));
            }
            for (int r = 2; r <= k; r++)
            {
                var prev = Round(BracketSide.Winners, r - 1);
                for (int i = 0; i < prev.Count / 2; i++)
                {
                    var m = Add(BracketSide.Winners, r, i, $"W{r}-{i + 1}");
                    m.Slots.Add(WinnerOf(prev[2 * i]));
                    m.Slots.Add(WinnerOf(prev[2 * i + 1]));
                }
            }
            _wbFinal = Round(BracketSide.Winners, k)[0];
        }

        void BuildLosersAndFinal()
        {
            int p = NextPowerOfTwo(_seeds.Count), k = WinnersRounds;
            if (k == 1)
            {
                _lbChampionFrom = _wbFinal;
                _lbChampionIsLoser = true;
            }
            else
            {
                var w1 = Round(BracketSide.Winners, 1);
                int lr = 1;
                var prev = new List<BracketMatch>();
                for (int i = 0; i < p / 4; i++)
                {
                    var m = Add(BracketSide.Losers, lr, i, $"L{lr}-{i + 1}");
                    m.Slots.Add(LoserOf(w1[2 * i]));
                    m.Slots.Add(LoserOf(w1[2 * i + 1]));
                    prev.Add(m);
                }
                for (int j = 2; j <= k; j++)
                {
                    // drop-in round: losers' side survivors meet the losers of winners' round j (alternate halves)
                    var drops = Round(BracketSide.Winners, j);
                    lr++;
                    var dropRound = new List<BracketMatch>();
                    for (int i = 0; i < prev.Count; i++)
                    {
                        var m = Add(BracketSide.Losers, lr, i, $"L{lr}-{i + 1}");
                        m.Slots.Add(WinnerOf(prev[i]));
                        m.Slots.Add(LoserOf(drops[j % 2 == 0 ? drops.Count - 1 - i : i]));
                        dropRound.Add(m);
                    }
                    prev = dropRound;
                    if (j == k) break;
                    // consolidation round: the survivors pair off
                    lr++;
                    var next = new List<BracketMatch>();
                    for (int i = 0; i < prev.Count / 2; i++)
                    {
                        var m = Add(BracketSide.Losers, lr, i, $"L{lr}-{i + 1}");
                        m.Slots.Add(WinnerOf(prev[2 * i]));
                        m.Slots.Add(WinnerOf(prev[2 * i + 1]));
                        next.Add(m);
                    }
                    prev = next;
                }
                _lbChampionFrom = prev[0];
                _lbChampionIsLoser = false;
            }
            _gf1 = Add(BracketSide.GrandFinal, 1, 0, "GF1");
            _gf1.Slots.Add(WinnerOf(_wbFinal));
            _gf1.Slots.Add(_lbChampionIsLoser ? LoserOf(_lbChampionFrom) : WinnerOf(_lbChampionFrom));
            if (Options.GrandFinalReset)
            {
                _gf2 = Add(BracketSide.GrandFinal, 2, 0, "GF2");
                _gf2.Slots.Add(new BracketMatch.Slot { Kind = BracketMatch.SlotKind.WinnerOf, From = _gf1 });
                _gf2.Slots.Add(new BracketMatch.Slot { Kind = BracketMatch.SlotKind.LoserOf, From = _gf1 });
            }
        }

        void BuildHeatRound(IReadOnlyList<string> field)
        {
            _heatRound++;
            int heats = (field.Count + Options.FieldSize - 1) / Options.FieldSize;
            var groups = Enumerable.Range(0, heats).Select(_ => new List<string>()).ToList();
            for (int i = 0; i < field.Count; i++)
            {
                int pass = i / heats, pos = i % heats;
                groups[pass % 2 == 0 ? pos : heats - 1 - pos].Add(field[i]);     // serpentine
            }
            for (int h = 0; h < heats; h++)
            {
                var m = Add(BracketSide.Heats, _heatRound, h, heats == 1 ? $"F{_heatRound}" : $"H{_heatRound}-{h + 1}");
                foreach (var e in groups[h]) m.Slots.Add(SeedSlot(e));
            }
        }

        // =========================================================================================== queries
        /// <summary>Matches that can be played now, in a fixed order (side, round, index).</summary>
        public IReadOnlyList<BracketMatch> ReadyMatches() =>
            _matches.Where(m => m.State == BracketMatchState.Ready || m.State == BracketMatchState.InProgress)
                .OrderBy(m => m.Side).ThenBy(m => m.Round).ThenBy(m => m.Index).ToList();

        public BracketMatch Get(string matchId) =>
            _matches.FirstOrDefault(m => m.Id == matchId) ?? throw new ArgumentException($"no match {matchId}", nameof(matchId));

        /// <summary>
        /// Final (or current) placings, best first: (entrant, place). Ties share a place: in elimination brackets, everyone
        /// knocked out in the same round; in heats, everyone knocked out in the same round at the same heat position.
        /// Entrants still in contention share the best place not yet decided.
        /// </summary>
        public IReadOnlyList<(string entrant, int place)> Standings()
        {
            var key = new Dictionary<string, (int stage, int tiebreak)>();
            foreach (var s in _seeds) key[s] = _out.TryGetValue(s, out var k) ? k : (int.MaxValue - 1, 0);
            if (Champion != null) key[Champion] = (int.MaxValue, 0);
            var ordered = _seeds.OrderByDescending(s => key[s].stage).ThenBy(s => key[s].tiebreak).ThenBy(s => _seeds.IndexOf(s)).ToList();
            var result = new List<(string, int)>();
            for (int i = 0; i < ordered.Count; i++)
            {
                var k = key[ordered[i]];
                int place = i == 0 || key[ordered[i - 1]] != k ? i + 1 : result[i - 1].Item2;
                result.Add((ordered[i], place));
            }
            return result;
        }

        // =========================================================================================== play
        /// <summary>Mark a ready match as being played (raises onMatchStart once).</summary>
        public void StartMatch(string matchId)
        {
            var m = Get(matchId);
            if (m.State == BracketMatchState.InProgress) return;
            if (m.State != BracketMatchState.Ready) throw new InvalidOperationException($"{m.Id} is {m.State}, not Ready");
            m.State = BracketMatchState.InProgress;
            _hooks?.RaiseMatchStart(new MatchStartInfo($"{Options.BracketId}/{m.Id}", 0, m.Participants));
        }

        /// <summary>Elimination match result (the other participant loses).</summary>
        public void ReportWinner(string matchId, string winner)
        {
            var m = Get(matchId);
            if (m.Side == BracketSide.Heats) throw new InvalidOperationException("a heat needs its full finish order: ReportResult");
            if (m.State != BracketMatchState.Ready && m.State != BracketMatchState.InProgress)
                throw new InvalidOperationException($"{m.Id} is {m.State}: nothing to report");
            var p = m.Participants;
            if (p.Count != 2 || !p.Contains(winner)) throw new ArgumentException($"{winner} is not in {m}", nameof(winner));
            ReportResult(matchId, new[] { winner, p[0] == winner ? p[1] : p[0] });
        }

        /// <summary>Full finish order of a match, best first (every participant exactly once).</summary>
        public void ReportResult(string matchId, IReadOnlyList<string> finishOrder)
        {
            var m = Get(matchId);
            if (m.State == BracketMatchState.Ready) StartMatch(matchId);
            if (m.State != BracketMatchState.InProgress) throw new InvalidOperationException($"{m.Id} is {m.State}: nothing to report");
            var p = m.Participants;
            if (finishOrder == null || finishOrder.Count != p.Count || finishOrder.Distinct().Count() != p.Count || finishOrder.Any(e => !p.Contains(e)))
                throw new ArgumentException($"finish order must list each of {string.Join(", ", p)} once", nameof(finishOrder));

            m.FinishOrder.Clear();
            m.FinishOrder.AddRange(finishOrder);
            m.State = BracketMatchState.Complete;
            Settle(m, rated: true);
            Propagate();
        }

        /// <summary>A match is settled: record who is out, announce it.</summary>
        void Settle(BracketMatch m, bool rated)
        {
            switch (m.Side)
            {
                case BracketSide.Winners when Format == BracketFormat.SingleElimination:
                    Eliminate(m.Loser, m.Round, 0);
                    if (m == _wbFinal && m.Winner != null) Champion = m.Winner;
                    break;
                case BracketSide.Winners:
                    break;                                       // double elimination: a winners'-side loser drops, not out
                case BracketSide.Losers:
                    Eliminate(m.Loser, m.Round, 0);
                    break;
                case BracketSide.GrandFinal:
                    SettleGrandFinal(m);
                    break;
                case BracketSide.Heats:
                    SettleHeat(m);
                    break;
            }
            if (m.Participants.Count > 0)
                _hooks?.RaiseMatchComplete(new MatchCompleteInfo($"{Options.BracketId}/{m.Id}", 0, rated,
                    m.FinishOrder.Select((e, i) => (e, m.FinishOrder.Count - i)).ToList(), null));
        }

        void SettleGrandFinal(BracketMatch m)
        {
            int finalStage = 2 * WinnersRounds + 1;
            if (m == _gf1)
            {
                string wbChampion = m.Slots[0].Entrant;
                bool resetNeeded = _gf2 != null && m.Winner != wbChampion && m.Slots[0].Entrant != null && m.Slots[1].Entrant != null;
                if (resetNeeded) return;                         // one loss each: the reset decides
                if (_gf2 != null) _gf2.State = BracketMatchState.NotNeeded;
                Eliminate(m.Loser, finalStage, 0);
                Champion = m.Winner;
            }
            else
            {
                Eliminate(m.Loser, finalStage, 0);
                Champion = m.Winner;
            }
        }

        void SettleHeat(BracketMatch m)
        {
            var heats = Round(BracketSide.Heats, m.Round);
            bool final = heats.Count == 1;
            if (final)
            {
                for (int i = 1; i < m.FinishOrder.Count; i++) Eliminate(m.FinishOrder[i], m.Round, i);
                Champion = m.Winner;
                return;
            }
            int advance = Math.Max(1, Math.Min(Options.AdvancePerHeat, m.FinishOrder.Count - 1));
            for (int i = advance; i < m.FinishOrder.Count; i++) Eliminate(m.FinishOrder[i], m.Round, i);
            if (!heats.All(h => h.IsSettled)) return;
            // next round: the qualifiers by finish position, then by seed
            var qualifiers = heats.SelectMany(h => h.FinishOrder.Take(Math.Max(1, Math.Min(Options.AdvancePerHeat, h.FinishOrder.Count - 1)))
                    .Select((e, pos) => (e, pos)))
                .OrderBy(x => x.pos).ThenBy(x => _seeds.IndexOf(x.e)).Select(x => x.e).ToList();
            BuildHeatRound(qualifiers);
        }

        void Eliminate(string entrant, int stage, int tiebreak)
        {
            if (entrant != null) _out[entrant] = (stage, tiebreak);
        }

        /// <summary>Resolve slots from settled matches and settle walkovers, until nothing changes.</summary>
        void Propagate()
        {
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var m in _matches.ToList())
                {
                    if (m.State != BracketMatchState.Waiting) continue;
                    foreach (var s in m.Slots)
                    {
                        if (s.Resolved || s.From == null || !s.From.IsSettled) continue;
                        if (s.From.State == BracketMatchState.NotNeeded) continue;
                        s.Entrant = s.Kind == BracketMatch.SlotKind.WinnerOf ? s.From.Winner : s.From.Loser;
                        s.Resolved = true;
                        changed = true;
                    }
                    if (m == _gf2 && _gf1.State != BracketMatchState.Complete && _gf1.State != BracketMatchState.Walkover) continue;
                    if (!m.AllSlotsResolved) continue;
                    var real = m.Slots.Where(s => s.Entrant != null).Select(s => s.Entrant).ToList();
                    if (real.Count >= 2) { m.State = BracketMatchState.Ready; changed = true; continue; }
                    // walkover: the one real entrant (if any) goes through, nobody loses
                    m.State = BracketMatchState.Walkover;
                    m.FinishOrder.Clear();
                    m.FinishOrder.AddRange(real);
                    Settle(m, rated: false);
                    changed = true;
                }
            }
            AnnounceRounds();
        }

        void AnnounceRounds()
        {
            if (_hooks == null) return;
            foreach (var g in _matches.GroupBy(m => (m.Side, m.Round)).OrderBy(g => g.Key.Side).ThenBy(g => g.Key.Round))
            {
                string key = $"{g.Key.Side}:{g.Key.Round}";
                if (_roundsAnnounced.Contains(key) || !g.All(m => m.IsSettled)) continue;
                _roundsAnnounced.Add(key);
                var scores = g.Where(m => m.State == BracketMatchState.Complete)
                    .SelectMany(m => m.FinishOrder.Select((e, i) => (e, m.FinishOrder.Count - i))).ToList();
                _hooks.RaiseRoundEnd(new RoundEndInfo($"{Options.BracketId}/{g.Key.Side}", g.Key.Round,
                    g.All(m => m.State != BracketMatchState.Complete), scores));
            }
        }
    }
}
