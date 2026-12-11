using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace PoOlympic.Tests
{
    /// <summary>Elo arithmetic boundaries, the versioned save (checksum, write-and-swap, backup rotation, recovery,
    /// migration), match history / streaks, and the match lifecycle hooks.</summary>
    public class CompetitionPersistenceTests
    {
        // ============================================================================================ EloMath
        /// <summary>EloMath: one test (the EditMode suite is capped at 100).</summary>
        [Test]
        public void Elo_MathIsZeroSumBoundedDeterministicAndNeedsTwoPlayers()
        {
            Elo_EqualRatingsMoveSixteenAndAreZeroSum();
            Elo_BoundariesNeverProduceNaNOrLeaveTheFloor();
            Elo_EventIsDeterministicRoundedAndNeedsTwoPlayers();
        }

        void Elo_EqualRatingsMoveSixteenAndAreZeroSum()
        {
            Assert.AreEqual(0.5, EloMath.Expected(1000, 1000), 1e-12);
            var (a, b, d) = EloMath.HeadToHead(1000, 1000, 1.0);
            Assert.AreEqual(16.0, d, 1e-9);
            Assert.AreEqual(1016.0, a, 1e-9);
            Assert.AreEqual(984.0, b, 1e-9);
            var (da, db, dd) = EloMath.HeadToHead(1000, 1000, 0.5);
            Assert.AreEqual((1000.0, 1000.0, 0.0), (da, db, dd), "a draw between equals changes nothing");
        }

        void Elo_BoundariesNeverProduceNaNOrLeaveTheFloor()
        {
            Assert.AreEqual(EloMath.DefaultRating, EloMath.Sanitize(double.NaN));
            Assert.AreEqual(EloMath.DefaultRating, EloMath.Sanitize(double.PositiveInfinity));
            Assert.AreEqual(EloMath.Floor, EloMath.Sanitize(-5));
            // extreme gaps: strictly inside (0, 1), finite
            double e = EloMath.Expected(100, 1e9);
            Assert.Greater(e, 0.0);
            Assert.Less(e, 1e-7);
            Assert.Less(EloMath.Expected(1e9, 100), 1.0);
            // the floor holds a loser up (the only non-zero-sum case)
            var (w, l, delta) = EloMath.HeadToHead(100, 100, 1.0);
            Assert.AreEqual(116.0, w, 1e-9);
            Assert.AreEqual(EloMath.Floor, l);
            Assert.AreEqual(16.0, delta, 1e-9);
            // score and K clamps
            Assert.AreEqual(EloMath.HeadToHead(1000, 1000, 1.0), EloMath.HeadToHead(1000, 1000, 7.0));
            Assert.AreEqual(EloMath.HeadToHead(1000, 1000, 0.5), EloMath.HeadToHead(1000, 1000, double.NaN));
            Assert.AreEqual(EloMath.HeadToHead(1000, 1200, 1.0), EloMath.HeadToHead(1000, 1200, 1.0, double.NaN));
            Assert.AreEqual(0.0, EloMath.HeadToHead(1000, 1200, 1.0, -3).deltaA);
            // an upset pays more than an expected win
            Assert.Greater(EloMath.HeadToHead(1000, 1400, 1.0).deltaA, EloMath.HeadToHead(1400, 1000, 1.0).deltaA);
        }

        void Elo_EventIsDeterministicRoundedAndNeedsTwoPlayers()
        {
            var ratings = new[] { 1012.3456789, 987.1, 1000.0, 1300.0 };
            var marks = new[] { 10, 8, 8, 1 };
            var a = EloMath.Event(ratings, marks);
            var b = EloMath.Event(ratings, marks);
            CollectionAssert.AreEqual(a.Ratings, b.Ratings, "same input, same output");
            foreach (var r in a.Ratings) Assert.AreEqual(Math.Round(r, EloMath.Decimals), r, "rounded to 4 decimals");
            Assert.AreEqual(ratings.Sum(), a.Ratings.Sum(), 1e-3, "zero-sum above the floor");
            CollectionAssert.AreEqual(new[] { 3, 1, 1, 0 }, a.Wins);
            CollectionAssert.AreEqual(new[] { 0, 1, 1, 0 }, a.Draws);
            CollectionAssert.AreEqual(new[] { 0, 1, 1, 3 }, a.Losses);
            CollectionAssert.AreEqual(new[] { 1, 2, 2, 4 }, EloMath.Ranks(marks));
            Assert.AreEqual(new[] { 1234.0 }, EloMath.Event(new[] { 1234.0 }, new[] { 5 }).Ratings);
            Assert.Throws<ArgumentException>(() => EloMath.Event(new[] { 1.0, 2.0 }, new[] { 1 }));
        }

        // ============================================================================================ StatsStore
        static StatsStore Store(MemoryStatsBackend backend, string legacy = null, Action onDeleteLegacy = null) =>
            new(backend, () => legacy, onDeleteLegacy, () => new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc));

        static StatsSave Sample(double elo = 1050)
        {
            var s = new StatsSave();
            s.agents.Add(new AgentStats { agent = "MATT", elo = elo, wins = 3 });
            return s;
        }

        /// <summary>StatsStore: one test (the EditMode suite is capped at 100); every part makes its own store.</summary>
        [Test]
        public void Store_SavesRotatesRecoversMigratesAndCapsHistory()
        {
            Store_SavesVersionedChecksummedJsonAndLoadsItBack();
            Store_RotatesThreeBackupsAndNeverBacksUpACorruptMain();
            Store_RecoversFromCorruptOrMissingMainAndKeepsTheBrokenCopy();
            Store_MigratesTheLegacyPlayerPrefsTableOnce();
            Store_ANewerBuildsSaveIsReadButNeverOverwritten();
            Store_FileBackendSwapsAtomicallyOnDisk();
            Store_MatchHistoryIsCapped();
        }

        void Store_SavesVersionedChecksummedJsonAndLoadsItBack()
        {
            var mem = new MemoryStatsBackend();
            var store = Store(mem);
            Assert.IsTrue(store.Save(Sample()));
            string text = mem.Read(StatsStore.MainSlot);
            StringAssert.IsMatch(@"""schema_version"":\s*1\b", text);
            Assert.IsTrue(StatsStore.ChecksumValid(text));
            Assert.IsNull(mem.Read(StatsStore.TempSlot), "the temp slot is promoted, not left behind");

            var reader = Store(mem);
            var loaded = reader.Load();
            Assert.AreEqual(StatsStore.Source.Main, reader.LastLoad.From);
            Assert.AreEqual(1050, loaded.agents.Single().elo);
            Assert.AreEqual(3, loaded.agents.Single().wins);
        }

        void Store_RotatesThreeBackupsAndNeverBacksUpACorruptMain()
        {
            var mem = new MemoryStatsBackend();
            var store = Store(mem);
            for (int i = 1; i <= 5; i++) store.Save(Sample(1000 + i));
            double EloIn(string slot) => JsonUtility.FromJson<StatsSave>(mem.Read(slot)).agents[0].elo;
            Assert.AreEqual(1005, EloIn(StatsStore.MainSlot));
            Assert.AreEqual(1004, EloIn("bak1"));
            Assert.AreEqual(1003, EloIn("bak2"));
            Assert.AreEqual(1002, EloIn("bak3"));

            mem.Write(StatsStore.MainSlot, "{ torn");                // corrupt main
            store.Save(Sample(1006));
            Assert.AreEqual(1004, EloIn("bak1"), "the corrupt main did not push out a good backup");
            Assert.AreEqual(1006, EloIn(StatsStore.MainSlot));
        }

        void Store_RecoversFromCorruptOrMissingMainAndKeepsTheBrokenCopy()
        {
            var mem = new MemoryStatsBackend();
            var store = Store(mem);
            store.Save(Sample(1001));
            store.Save(Sample(1002));
            string good = mem.Read(StatsStore.MainSlot);

            // a flipped digit: still JSON, checksum catches it
            mem.Write(StatsStore.MainSlot, good.Replace("1002", "1902"));
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("recovered from bak1"));
            var s = Store(mem);
            var loaded = s.Load();
            Assert.AreEqual(StatsStore.Source.Backup, s.LastLoad.From);
            Assert.AreEqual(1001, loaded.agents[0].elo);
            StringAssert.Contains("1902", mem.Read(StatsStore.CorruptSlot));
            Assert.IsTrue(StatsStore.ChecksumValid(mem.Read(StatsStore.MainSlot)), "main healed");

            // main and every backup unusable: fresh, nothing thrown
            foreach (var slot in StatsStore.BackupSlots.Append(StatsStore.MainSlot)) mem.Write(slot, "garbage");
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("started fresh"));
            var fresh = Store(mem);
            Assert.IsEmpty(fresh.Load().agents);
            Assert.AreEqual(StatsStore.Source.Fresh, fresh.LastLoad.From);

            // nothing at all: fresh
            var empty = Store(new MemoryStatsBackend());
            Assert.IsEmpty(empty.Load().agents);
            Assert.AreEqual(StatsStore.Source.Fresh, empty.LastLoad.From);
        }

        void Store_MigratesTheLegacyPlayerPrefsTableOnce()
        {
            const string legacy = "{\"entries\":[{\"agent\":\"kim\",\"elo\":1187.5,\"wins\":4,\"losses\":1,\"tournamentsWon\":2}," +
                                  "{\"agent\":\"BYE\",\"elo\":1000}, {\"agent\":\"KIM\",\"elo\":5}, {\"agent\":\"ZOMBIE\",\"elo\":-50}]}";
            Assert.AreEqual(0, StatsMigrations.DetectVersion(legacy));
            bool deleted = false;
            var mem = new MemoryStatsBackend();
            var s = Store(mem, legacy, () => deleted = true);
            var save = s.Load();
            Assert.AreEqual(StatsStore.Source.Legacy, s.LastLoad.From);
            Assert.IsTrue(deleted, "the legacy key is removed once the file is written");
            var kim = save.agents.Single(a => a.agent == "KIM");
            Assert.AreEqual((1187.5, 4, 1, 2), (kim.elo, kim.wins, kim.losses, kim.tournaments_won));
            Assert.IsFalse(save.agents.Any(a => a.agent == "BYE"), "BYE dropped");
            Assert.AreEqual(1, save.agents.Count(a => a.agent == "KIM"), "duplicates dropped (first wins)");
            Assert.AreEqual(EloMath.Floor, save.agents.Single(a => a.agent == "ZOMBIE").elo, "an impossible rating is sanitized");
            Assert.AreEqual(1, StatsMigrations.DetectVersion(mem.Read(StatsStore.MainSlot)));
            Assert.AreEqual(-1, StatsMigrations.DetectVersion("not json"));
            Assert.AreEqual(-1, StatsMigrations.DetectVersion(""));
        }

        void Store_ANewerBuildsSaveIsReadButNeverOverwritten()
        {
            var mem = new MemoryStatsBackend();
            Store(mem).Save(Sample());
            string future = System.Text.RegularExpressions.Regex.Replace(mem.Read(StatsStore.MainSlot), @"""schema_version"":\s*1", "\"schema_version\": 9");
            Assert.AreEqual(9, StatsMigrations.DetectVersion(future));
            mem.Write(StatsStore.MainSlot, future);
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("never overwritten"));
            var s = Store(mem);
            var save = s.Load();
            Assert.IsTrue(s.ReadOnly);
            Assert.AreEqual(1050, save.agents[0].elo);
            Assert.IsFalse(s.Save(save));
            Assert.AreEqual(future, mem.Read(StatsStore.MainSlot));
        }

        void Store_FileBackendSwapsAtomicallyOnDisk()
        {
            string dir = Path.Combine(Path.GetTempPath(), "poolympic_stats_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                var backend = new FileStatsBackend(dir);
                var s = new StatsStore(backend);
                Assert.IsTrue(s.Save(Sample(1001)));
                Assert.IsTrue(s.Save(Sample(1002)));
                Assert.IsTrue(File.Exists(Path.Combine(dir, "poolympic_stats.json")));
                Assert.IsTrue(File.Exists(Path.Combine(dir, "poolympic_stats.bak1.json")));
                Assert.IsFalse(File.Exists(Path.Combine(dir, "poolympic_stats.tmp.json")));
                Assert.AreEqual(1002, new StatsStore(new FileStatsBackend(dir)).Load().agents[0].elo);
                File.WriteAllText(Path.Combine(dir, "poolympic_stats.json"), "");          // truncated by a crash
                LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("recovered from bak1"));
                Assert.AreEqual(1001, new StatsStore(new FileStatsBackend(dir)).Load().agents[0].elo);
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        void Store_MatchHistoryIsCapped()
        {
            var save = new StatsSave();
            for (int i = 0; i < StatsSave.MaxMatches + 30; i++) save.matches.Add(new MatchRecord { id = i });
            var mem = new MemoryStatsBackend();
            Store(mem).Save(save);
            var back = Store(mem).Load();
            Assert.AreEqual(StatsSave.MaxMatches, back.matches.Count);
            Assert.AreEqual(30, back.matches[0].id, "oldest dropped first");
        }

        // ============================================================================================ AgentElo
        /// <summary>AgentElo: one test (the EditMode suite is capped at 100).</summary>
        [Test]
        public void AgentElo_RecordsHistoryStatsAndStreaksAndSharedFirstResetsThem()
        {
            AgentElo_RecordsHistoryStatsAndStreaks();
            AgentElo_SharedFirstPlaceResetsTheStreak();
        }

        void AgentElo_RecordsHistoryStatsAndStreaks()
        {
            using (AgentElo.UseMemoryStore())
            {
                var field = new[] { "KIM", "MATT", "ZOMBIE", "GRANDMA", "KIM", "MATT", "ZOMBIE", "GRANDMA" };
                AgentElo.RecordEvent(field, new[] { 10, 8, 6, 5, 4, 3, 2, 1 }, 11, "Event_SlalomSprint");
                AgentElo.RecordEvent(field, new[] { 10, 8, 6, 5, 4, 3, 2, 1 }, 11, "Event_SlalomSprint");
                AgentElo.RecordEvent(field, new[] { 1, 10, 6, 5, 4, 3, 2, 8 }, 12, "Event_360Turntable");

                var history = AgentElo.History();
                Assert.AreEqual(3, history.Count);
                Assert.AreEqual(12, history[0].event_number, "newest first");
                var last = history[0];
                Assert.AreEqual(4, last.entries.Count, "one entry per character (best lane)");
                var kimEntry = last.entries.Single(e => e.agent == "KIM");
                Assert.AreEqual((5, 4, 4), (kimEntry.lane, kimEntry.score, kimEntry.place));
                Assert.AreEqual(4 - (10 + 6 + 8) / 3.0, kimEntry.score_delta, 1e-3);

                var kim = AgentElo.GetStats("KIM");
                Assert.AreEqual(3, kim.matches);
                Assert.AreEqual(2, kim.match_wins);
                Assert.AreEqual(-1, kim.streak, "the third match broke the win streak");
                Assert.AreEqual(2, kim.best_win_streak);
                Assert.AreEqual(1, kim.worst_loss_streak);
                Assert.AreEqual(kim.elo - history[0].entries.Single(e => e.agent == "KIM").elo_before, kim.last_elo_delta, 1e-3);
                var matt = AgentElo.GetStats("MATT");
                Assert.AreEqual(1, matt.streak);
                Assert.AreEqual(8 + 8 + 10, matt.score_total);

                // persisted: a reload from the store gives the same numbers
                AgentElo.Reload();
                Assert.AreEqual(kim.elo, AgentElo.GetStats("KIM").elo, 1e-9);
                Assert.AreEqual(3, AgentElo.History().Count);

                AgentElo.Reset();
                Assert.IsEmpty(AgentElo.History());
                Assert.AreEqual(1000, AgentElo.GetRoundedElo("KIM"));
            }
        }

        void AgentElo_SharedFirstPlaceResetsTheStreak()
        {
            using (AgentElo.UseMemoryStore())
            {
                AgentElo.RecordEvent(new[] { "MATT", "KIM" }, new[] { 10, 8 });
                Assert.AreEqual(1, AgentElo.GetStats("MATT").streak);
                AgentElo.RecordEvent(new[] { "MATT", "KIM" }, new[] { 10, 10 });
                Assert.AreEqual(0, AgentElo.GetStats("MATT").streak);
                Assert.AreEqual(0, AgentElo.GetStats("KIM").streak);
                Assert.AreEqual(1, AgentElo.GetStats("MATT").draws);
            }
        }

        // ============================================================================================ lifecycle
        [Test]
        public void Lifecycle_RaisesInOrderIsolatesBadListenersAndQueuesReentrantHooks()
        {
            var hub = new MatchLifecycle();
            var seen = new List<string>();
            var errors = new List<Exception>();
            hub.OnListenerError = errors.Add;
            hub.OnMatchStart += i => seen.Add("start " + i.MatchId);
            hub.OnMatchStart += _ => throw new InvalidOperationException("bad listener");
            hub.OnMatchStart += i =>
            {
                seen.Add("start2 " + i.MatchId);
                hub.RaiseRoundEnd(new RoundEndInfo(i.MatchId, 1, false, null));   // raised from inside a listener
                seen.Add("after raise");
            };
            hub.OnRoundEnd += i => seen.Add($"round {i.Round}");
            hub.OnMatchComplete += i => seen.Add($"done {i.Rated}");

            hub.RaiseMatchStart(new MatchStartInfo("m1", 3, new[] { "MATT" }));
            hub.RaiseMatchComplete(new MatchCompleteInfo("m1", 3, true, null, null));

            CollectionAssert.AreEqual(new[] { "start m1", "start2 m1", "after raise", "round 1", "done True" }, seen,
                "listeners in order; the nested hook is delivered after the current one, not inside it");
            Assert.AreEqual(1, errors.Count, "the throwing listener is reported, the others still ran");
        }
    }
}
