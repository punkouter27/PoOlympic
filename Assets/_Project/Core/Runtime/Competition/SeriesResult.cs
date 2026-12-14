using System;
using System.Collections.Generic;
using System.Linq;

namespace PoOlympic
{
    /// <summary>
    /// The end of a GAUNTLET or RUN ALL series, in rows (immutable): every entrant ranked by series points (equal points
    /// keep lane order, as MeetSeries.Order and Gauntlet.Table do), with its event wins and its character's rating before
    /// and after the series. The main menu shows it once as the Series results card (MeetLineup.LastSeries).
    /// </summary>
    public sealed class SeriesResult
    {
        public sealed class Row
        {
            public int Place { get; }
            public string Name { get; }
            /// <summary>Lane / entrant number 1-8 (two lanes can hold the same character).</summary>
            public int Lane { get; }
            public int Points { get; }
            public int Wins { get; }
            public float EloBefore { get; }
            public float EloAfter { get; }

            public Row(int place, string name, int lane, int points, int wins, float eloBefore, float eloAfter)
            {
                Place = place; Name = name ?? ""; Lane = lane; Points = points; Wins = wins;
                EloBefore = eloBefore; EloAfter = eloAfter;
            }

            /// <summary>The rating moved during the series (a user GAUNTLET records no ratings: false).</summary>
            public bool Rated => Math.Abs(EloAfter - EloBefore) > 0.001f;
            public int EloDelta => (int)Math.Round(EloAfter - EloBefore, MidpointRounding.AwayFromZero);
            /// <summary>"+8", "-5", "±0" (moved less than half a point), or "—" when not rated.</summary>
            public string DeltaText => !Rated ? "—" : EloDelta > 0 ? $"+{EloDelta}" : EloDelta < 0 ? EloDelta.ToString() : "±0";
            /// <summary>"1000→1008", or just "1000" when not rated.</summary>
            public string EloText => Rated ? $"{Round(EloBefore)}→{Round(EloAfter)}" : Round(EloAfter).ToString();

            static int Round(float elo) => (int)Math.Round(elo, MidpointRounding.AwayFromZero);
        }

        public const string GauntletMode = "GAUNTLET", RunAllMode = "RUN ALL";

        public string Mode { get; }
        public int EventCount { get; }
        public IReadOnlyList<Row> Rows { get; }
        public string Champion => Rows.Count > 0 ? Rows[0].Name : "";
        /// <summary>"GAUNTLET · 3 events".</summary>
        public string Subtitle => $"{Mode} · {EventCount} event{(EventCount == 1 ? "" : "s")}";

        SeriesResult(string mode, int eventCount, Row[] rows)
        {
            Mode = mode ?? "";
            EventCount = eventCount;
            Rows = Array.AsReadOnly(rows);
        }

        /// <summary>Rank the entrants (athletes[i] scored points[i] and won wins[i] events); BYE slots are left out.
        /// eloBefore / eloAfter give a character's rating at the start / end of the series.</summary>
        public static SeriesResult Build(string mode, int eventCount, IReadOnlyList<string> athletes, IReadOnlyList<int> points,
                                         IReadOnlyList<int> wins, Func<string, float> eloBefore, Func<string, float> eloAfter)
        {
            int n = Math.Min(athletes.Count, points.Count);
            var rows = Enumerable.Range(0, n)
                .Where(i => !AgentElo.IsBye(athletes[i]))
                .OrderByDescending(i => points[i]).ThenBy(i => i)
                .Select((i, rank) => new Row(rank + 1, athletes[i], i + 1, points[i], i < wins.Count ? wins[i] : 0,
                                             eloBefore(athletes[i]), eloAfter(athletes[i])))
                .ToArray();
            return new SeriesResult(mode, eventCount, rows);
        }

        /// <summary>The current rating of each character in the field (taken when a series starts).</summary>
        public static Dictionary<string, float> Snapshot(IEnumerable<string> athletes)
        {
            var elo = new Dictionary<string, float>();
            foreach (var a in athletes.Where(a => !AgentElo.IsBye(a)).Distinct()) elo[a] = AgentElo.GetElo(a);
            return elo;
        }

        /// <summary>A rating from a snapshot (the current one for a character the snapshot missed).</summary>
        public static Func<string, float> From(IReadOnlyDictionary<string, float> snapshot) =>
            a => snapshot != null && snapshot.TryGetValue(a, out var e) ? e : AgentElo.GetElo(a);
    }
}
