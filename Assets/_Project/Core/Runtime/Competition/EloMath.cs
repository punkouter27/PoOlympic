using System;
using System.Collections.Generic;

namespace PoOlympic
{
    /// <summary>
    /// Pure, deterministic Elo arithmetic (no Unity, no I/O, no state): what <see cref="AgentElo"/> stores is decided
    /// here, so every boundary can be unit-tested. Doubles throughout; every rating that leaves this class is rounded
    /// to 4 decimals (<see cref="Round"/>, banker's rounding), so the same history gives the same saved text on every
    /// platform.
    ///
    /// Rules (unchanged from the PlayerPrefs table, 2026-11-22): start <see cref="DefaultRating"/> = 1000, K = 32,
    /// logistic expectation on a 400-point scale, floor <see cref="Floor"/> = 100 (the floor is the only thing that
    /// breaks zero-sum). Boundaries:
    ///   - a rating that is NaN, infinite or below the floor is read as the floor (NaN / infinity: the default);
    ///   - a score outside [0, 1] is clamped; NaN reads as a draw (½);
    ///   - K is clamped to [0, 1000]; NaN reads as 32;
    ///   - the expectation is computed on the rating gap clamped to ±<see cref="MaxGap"/> (beyond it the result is
    ///     already 1 − 1e-8 in double), so it never returns exactly 0 or 1 and never NaN;
    ///   - an event with fewer than two players changes nothing.
    /// </summary>
    public static class EloMath
    {
        public const double DefaultRating = 1000.0;
        public const double KFactor = 32.0;
        public const double Floor = 100.0;
        public const double Scale = 400.0;
        public const double MaxGap = 3200.0;
        public const int Decimals = 4;

        /// <summary>A rating safe to compute with: NaN/±∞ → default, below the floor → the floor.</summary>
        public static double Sanitize(double rating)
        {
            if (double.IsNaN(rating) || double.IsInfinity(rating)) return DefaultRating;
            return rating < Floor ? Floor : rating;
        }

        public static double Round(double rating) => Math.Round(rating, Decimals, MidpointRounding.ToEven);

        static double SanitizeK(double k) => double.IsNaN(k) ? KFactor : Math.Max(0.0, Math.Min(1000.0, k));

        static double SanitizeScore(double s) => double.IsNaN(s) ? 0.5 : Math.Max(0.0, Math.Min(1.0, s));

        /// <summary>Expected score of A against B, strictly inside (0, 1).</summary>
        public static double Expected(double ratingA, double ratingB)
        {
            double gap = Sanitize(ratingB) - Sanitize(ratingA);
            gap = Math.Max(-MaxGap, Math.Min(MaxGap, gap));
            return 1.0 / (1.0 + Math.Pow(10.0, gap / Scale));
        }

        /// <summary>
        /// One game. <paramref name="scoreA"/>: 1 A won, ½ draw, 0 B won. Returns both new ratings (rounded, floored)
        /// and A's raw change (before the floor). Zero-sum unless the floor holds a rating up.
        /// </summary>
        public static (double a, double b, double deltaA) HeadToHead(double ratingA, double ratingB, double scoreA, double k = KFactor)
        {
            double ra = Sanitize(ratingA), rb = Sanitize(ratingB);
            double delta = SanitizeK(k) * (SanitizeScore(scoreA) - Expected(ra, rb));
            return (Round(Math.Max(Floor, ra + delta)), Round(Math.Max(Floor, rb - delta)), delta);
        }

        /// <summary>
        /// A multi-player event: player i scored <paramref name="marks"/>[i] (higher is better). Every pair is one game
        /// (ahead 1, level ½, behind 0) at K / (players − 1), so a whole event moves a rating about as much as one
        /// head-to-head game; all expectations use the ratings from before the event. Returns the new ratings (rounded,
        /// floored) in input order; a copy of the input when fewer than two players.
        /// Pairwise results are also returned for win/loss/draw bookkeeping: wins[i], losses[i], draws[i].
        /// </summary>
        public static EventResult Event(IReadOnlyList<double> ratings, IReadOnlyList<int> marks, double k = KFactor)
        {
            if (ratings == null) throw new ArgumentNullException(nameof(ratings));
            if (marks == null) throw new ArgumentNullException(nameof(marks));
            if (ratings.Count != marks.Count) throw new ArgumentException("ratings and marks differ in length");
            int n = ratings.Count;
            var r = new double[n];
            for (int i = 0; i < n; i++) r[i] = Sanitize(ratings[i]);
            var result = new EventResult(n);
            if (n < 2)
            {
                for (int i = 0; i < n; i++) result.Ratings[i] = Round(r[i]);
                return result;
            }
            double kk = SanitizeK(k) / (n - 1);
            var change = new double[n];
            for (int a = 0; a < n; a++)
                for (int b = a + 1; b < n; b++)
                {
                    double expectedA = Expected(r[a], r[b]);
                    double scoreA = marks[a] > marks[b] ? 1.0 : marks[a] == marks[b] ? 0.5 : 0.0;
                    change[a] += kk * (scoreA - expectedA);
                    change[b] -= kk * (scoreA - expectedA);
                    if (marks[a] > marks[b]) { result.Wins[a]++; result.Losses[b]++; }
                    else if (marks[b] > marks[a]) { result.Wins[b]++; result.Losses[a]++; }
                    else { result.Draws[a]++; result.Draws[b]++; }
                }
            for (int i = 0; i < n; i++) result.Ratings[i] = Round(Math.Max(Floor, r[i] + change[i]));
            return result;
        }

        public sealed class EventResult
        {
            public readonly double[] Ratings;
            public readonly int[] Wins, Losses, Draws;

            public EventResult(int n)
            {
                Ratings = new double[n];
                Wins = new int[n];
                Losses = new int[n];
                Draws = new int[n];
            }
        }

        /// <summary>Competition ranks for marks (higher is better): ties share the best rank ("1224" ranking).</summary>
        public static int[] Ranks(IReadOnlyList<int> marks)
        {
            var ranks = new int[marks.Count];
            for (int i = 0; i < marks.Count; i++)
            {
                int ahead = 0;
                for (int j = 0; j < marks.Count; j++) if (marks[j] > marks[i]) ahead++;
                ranks[i] = ahead + 1;
            }
            return ranks;
        }
    }
}
