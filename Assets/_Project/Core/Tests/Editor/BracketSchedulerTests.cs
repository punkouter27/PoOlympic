using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace PoOlympic.Tests
{
    /// <summary>The bracket scheduler: seeding, byes, single / double elimination, free-for-all heats, standings,
    /// determinism and its lifecycle hooks. Pure C#: no scene, no frame, no clock.</summary>
    public class BracketSchedulerTests
    {
        static List<BracketEntrant> Field(int n) =>
            Enumerable.Range(1, n).Select(i => new BracketEntrant($"A{i:00}", 2000 - i)).ToList();   // A01 is seed 1

        static int SeedOf(string id) => int.Parse(id.Substring(1));

        /// <summary>Play the bracket out: <paramref name="winner"/> picks each elimination winner; heats finish by
        /// <paramref name="order"/>. Returns the number of matches played.</summary>
        static int Run(BracketScheduler b, Func<BracketMatch, string> winner = null, Func<BracketMatch, IEnumerable<string>> order = null)
        {
            winner ??= m => m.Participants.OrderBy(SeedOf).First();
            order ??= m => m.Participants.OrderBy(SeedOf);
            int played = 0;
            for (int guard = 0; !b.IsComplete; guard++)
            {
                Assert.Less(guard, 1000, "bracket never finished");
                var ready = b.ReadyMatches();
                Assert.IsNotEmpty(ready, "stuck: no match ready and no champion");
                var m = ready[0];
                b.StartMatch(m.Id);
                if (m.Side == BracketSide.Heats) b.ReportResult(m.Id, order(m).ToList());
                else b.ReportWinner(m.Id, winner(m));
                played++;
            }
            return played;
        }

        [Test]
        public void SeedLines_KeepTheTopSeedsApartUntilTheFinal()
        {
            CollectionAssert.AreEqual(new[] { 1, 2 }, BracketScheduler.SeedLines(2));
            CollectionAssert.AreEqual(new[] { 1, 4, 2, 3 }, BracketScheduler.SeedLines(4));
            CollectionAssert.AreEqual(new[] { 1, 8, 4, 5, 2, 7, 3, 6 }, BracketScheduler.SeedLines(8));
            Assert.AreEqual(16, BracketScheduler.NextPowerOfTwo(9));
            Assert.AreEqual(1, BracketScheduler.NextPowerOfTwo(1));
        }

        [Test]
        public void Seeding_IsDeterministicForEveryMode()
        {
            var tied = new[] { new BracketEntrant("ZED", 1100), new BracketEntrant("AMY", 1100), new BracketEntrant("BOB", 1300) };
            var byRating = BracketScheduler.Create(BracketFormat.SingleElimination, tied);
            CollectionAssert.AreEqual(new[] { "BOB", "AMY", "ZED" }, byRating.Seeds, "rating, then id on a tie");

            var asGiven = BracketScheduler.Create(BracketFormat.SingleElimination, tied, new BracketOptions { Seeding = BracketSeeding.AsGiven });
            CollectionAssert.AreEqual(new[] { "ZED", "AMY", "BOB" }, asGiven.Seeds);

            var field = Field(16);
            BracketScheduler Shuffled(ulong seed) => BracketScheduler.Create(BracketFormat.SingleElimination, field,
                new BracketOptions { Seeding = BracketSeeding.Shuffled, ShuffleSeed = seed });
            CollectionAssert.AreEqual(Shuffled(42).Seeds, Shuffled(42).Seeds, "same seed, same draw");
            CollectionAssert.AreNotEqual(Shuffled(42).Seeds, Shuffled(43).Seeds);
            CollectionAssert.AreEquivalent(field.Select(e => e.Id), Shuffled(42).Seeds);
            // SplitMix64 is fixed: this is the value on every platform
            ulong state = 0;
            Assert.AreEqual(0xE220A8397B1DCDAFUL, BracketScheduler.SplitMix64(ref state));
        }

        [Test]
        public void SingleElimination_EightSeedsPlayTheStandardLinesAndRankByRound()
        {
            var b = BracketScheduler.Create(BracketFormat.SingleElimination, Field(8));
            var first = b.ReadyMatches().Select(m => string.Join(" v ", m.Participants)).ToList();
            CollectionAssert.AreEqual(new[] { "A01 v A08", "A04 v A05", "A02 v A07", "A03 v A06" }, first);
            Assert.AreEqual(7, Run(b));
            Assert.AreEqual("A01", b.Champion);
            var places = b.Standings().ToDictionary(x => x.entrant, x => x.place);
            Assert.AreEqual(1, places["A01"]);
            Assert.AreEqual(2, places["A02"]);
            Assert.AreEqual(3, places["A03"]);
            Assert.AreEqual(3, places["A04"], "both semi-final losers share 3rd");
            Assert.IsTrue(new[] { "A05", "A06", "A07", "A08" }.All(a => places[a] == 5));
        }

        [Test]
        public void SingleElimination_ByesGoToTheTopSeedsAsWalkovers()
        {
            var b = BracketScheduler.Create(BracketFormat.SingleElimination, Field(5));
            var w1 = b.Matches.Where(m => m.Side == BracketSide.Winners && m.Round == 1).ToList();
            Assert.AreEqual(4, w1.Count);
            Assert.AreEqual(3, w1.Count(m => m.State == BracketMatchState.Walkover), "seeds 1-3 have byes");
            CollectionAssert.AreEqual(new[] { "W1-2", "W2-2" }, b.ReadyMatches().Select(m => m.Id),
                "4 v 5, and seeds 2 and 3, who both had byes, already meet in round 2");
            Assert.AreEqual(4, Run(b), "n - 1 real matches");
            Assert.AreEqual("A01", b.Champion);
            Assert.AreEqual(5, b.Standings().Count, "a BYE is never ranked");
        }

        [Test]
        public void DoubleElimination_EveryFieldSizeFinishesWithTwoLossesForEveryoneButTheChampion()
        {
            for (int n = 2; n <= 17; n++)
                foreach (bool upsets in new[] { false, true })
                {
                    var b = BracketScheduler.Create(BracketFormat.DoubleElimination, Field(n));
                    ulong rng = (ulong)n * 7919UL;
                    Run(b, m => upsets && BracketScheduler.SplitMix64(ref rng) % 3 == 0
                        ? m.Participants.OrderByDescending(SeedOf).First()
                        : m.Participants.OrderBy(SeedOf).First());
                    string what = $"n={n} upsets={upsets}";
                    var losses = new Dictionary<string, int>();
                    foreach (var m in b.Matches.Where(m => m.State == BracketMatchState.Complete))
                        losses[m.Loser] = losses.TryGetValue(m.Loser, out var k) ? k + 1 : 1;
                    foreach (var e in b.Seeds)
                    {
                        int l = losses.TryGetValue(e, out var k) ? k : 0;
                        if (e == b.Champion) Assert.LessOrEqual(l, 1, $"{what}: champion lost twice");
                        else Assert.AreEqual(2, l, $"{what}: {e} out after {l} losses");
                    }
                    var places = b.Standings();
                    Assert.AreEqual(n, places.Count, what);
                    Assert.AreEqual(1, places.Count(p => p.place == 1), $"{what}: one champion");
                    Assert.IsTrue(b.Matches.All(m => m.IsSettled), $"{what}: unsettled match left");
                }
        }

        [Test]
        public void DoubleElimination_GrandFinalResetOnlyWhenTheLosersSideWins()
        {
            // seed 1 wins everything: no reset
            var b = BracketScheduler.Create(BracketFormat.DoubleElimination, Field(4));
            Run(b);
            Assert.AreEqual(BracketMatchState.NotNeeded, b.Get("GF2").State);
            Assert.AreEqual("A01", b.Champion);

            // seed 2 beats seed 1 in the winners' final, then seed 1 comes back through the losers' side and wins GF1
            b = BracketScheduler.Create(BracketFormat.DoubleElimination, Field(4));
            Run(b, m => m.Id == "W2-1" ? "A02" : m.Id == "GF2" ? "A02" : m.Participants.OrderBy(SeedOf).First());
            Assert.AreEqual(BracketMatchState.Complete, b.Get("GF1").State);
            Assert.AreEqual("A01", b.Get("GF1").Winner, "losers'-side champion took the first grand final");
            Assert.AreEqual(BracketMatchState.Complete, b.Get("GF2").State, "so a reset was played");
            Assert.AreEqual("A02", b.Champion);
            Assert.AreEqual(2, b.Standings().Single(x => x.entrant == "A01").place);

            // without resets the first grand final decides
            b = BracketScheduler.Create(BracketFormat.DoubleElimination, Field(4), new BracketOptions { GrandFinalReset = false });
            Run(b, m => m.Id == "W2-1" ? "A02" : m.Participants.OrderBy(SeedOf).First());
            Assert.AreEqual("A01", b.Champion);
            Assert.IsFalse(b.Matches.Any(m => m.Id == "GF2"));
        }

        [Test]
        public void FreeForAll_SerpentineHeatsShrinkToOneFinal()
        {
            var b = BracketScheduler.Create(BracketFormat.FreeForAll, Field(20));
            var r1 = b.Matches.Where(m => m.Round == 1).ToList();
            CollectionAssert.AreEqual(new[] { 7, 7, 6 }, r1.Select(m => m.Participants.Count), "balanced heats of up to 8");
            Assert.AreEqual(3, r1.Select(m => m.Participants.Min(SeedOf)).Distinct().Count(), "seeds 1-3 in different heats");
            CollectionAssert.AreEqual(new[] { "A01", "A06", "A07", "A12", "A13", "A18", "A19" }, r1[0].Participants, "serpentine");

            Run(b);
            Assert.AreEqual("A01", b.Champion);
            var rounds = b.Matches.GroupBy(m => m.Round).Select(g => g.Sum(m => m.Participants.Count)).ToList();
            CollectionAssert.AreEqual(new[] { 20, 12, 8 }, rounds, "top 4 per heat go through; the last round is one final");
            var places = b.Standings();
            Assert.AreEqual(Enumerable.Range(1, 8), places.Take(8).Select(p => p.place), "the final ranks its field outright");
            Assert.AreEqual(20, places.Count);

            var small = BracketScheduler.Create(BracketFormat.FreeForAll, Field(6));
            Assert.AreEqual("F1", small.ReadyMatches().Single().Id, "a field that fits is a single final");
        }

        [Test]
        public void Bracket_RejectsBadInputAndBadReports()
        {
            Assert.Throws<ArgumentException>(() => BracketScheduler.Create(BracketFormat.SingleElimination, new[] { new BracketEntrant("A"), new BracketEntrant("a") }));
            Assert.Throws<ArgumentException>(() => BracketScheduler.Create(BracketFormat.SingleElimination, Array.Empty<BracketEntrant>()));
            Assert.Throws<ArgumentException>(() => new BracketEntrant(" "));

            var solo = BracketScheduler.Create(BracketFormat.DoubleElimination, new[] { new BracketEntrant("ONLY"), new BracketEntrant("BYE") });
            Assert.AreEqual("ONLY", solo.Champion, "a lone entrant wins; a BYE entrant is only a bye");

            var b = BracketScheduler.Create(BracketFormat.SingleElimination, Field(4));
            Assert.Throws<ArgumentException>(() => b.ReportWinner("W1-1", "A02"), "not in that match");
            Assert.Throws<InvalidOperationException>(() => b.ReportWinner("W2-1", "A01"), "final not ready yet");
            Assert.Throws<ArgumentException>(() => b.Get("nope"));
            b.ReportWinner("W1-1", "A04");                                   // an upset is fine
            Assert.Throws<InvalidOperationException>(() => b.ReportWinner("W1-1", "A01"), "already reported");

            var h = BracketScheduler.Create(BracketFormat.FreeForAll, Field(4));
            Assert.Throws<InvalidOperationException>(() => h.ReportWinner("F1", "A01"));
            Assert.Throws<ArgumentException>(() => h.ReportResult("F1", new[] { "A01", "A02", "A03" }));
            Assert.Throws<ArgumentException>(() => h.ReportResult("F1", new[] { "A01", "A01", "A02", "A03" }));
        }

        [Test]
        public void Bracket_HooksFireForEveryMatchAndRoundOnce()
        {
            var hub = new MatchLifecycle();
            var starts = new List<string>();
            var completes = new List<MatchCompleteInfo>();
            var rounds = new List<string>();
            hub.OnMatchStart += i => starts.Add(i.MatchId);
            hub.OnMatchComplete += completes.Add;
            hub.OnRoundEnd += i => rounds.Add($"{i.MatchId}:{i.Round}");

            var b = BracketScheduler.Create(BracketFormat.SingleElimination, Field(6), new BracketOptions { BracketId = "cup" }, hub);
            int played = Run(b);
            Assert.AreEqual(played, starts.Count);
            Assert.AreEqual(played, completes.Count(c => c.Rated));
            Assert.AreEqual(2, completes.Count(c => !c.Rated), "the two byes are walkovers: complete, unrated");
            CollectionAssert.AreEqual(new[] { "cup/Winners:1", "cup/Winners:2", "cup/Winners:3" }, rounds);
            Assert.IsTrue(starts.All(s => s.StartsWith("cup/W")));
            Assert.AreEqual("A01", completes.Last().Standings[0].agent);
        }
    }
}
