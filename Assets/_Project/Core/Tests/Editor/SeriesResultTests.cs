using System.Linq;
using NUnit.Framework;

namespace PoOlympic.Tests
{
    /// <summary>The Series results card's data (SeriesResult): ranking, champion, wins and the rating change per row.</summary>
    public class SeriesResultTests
    {
        [Test]
        public void Build_RanksByPoints_TiesKeepLaneOrder_ChampionFirst()
        {
            var athletes = new[] { "MATT", "ZOMBIE", "GRANDMA", "KIM", "BYE", "GRANDMA", "TONG", "MATT" };
            var points = new[] { 30, 44, 52, 30, 0, 18, 44, 5 };
            var wins = new[] { 1, 2, 3, 0, 0, 0, 1, 0 };
            var r = SeriesResult.Build(SeriesResult.RunAllMode, 5, athletes, points, wins,
                a => 1000f, a => a == "GRANDMA" ? 1016.4f : a == "KIM" ? 991.6f : 1000f);

            Assert.AreEqual("RUN ALL · 5 events", r.Subtitle);
            Assert.AreEqual("GRANDMA", r.Champion);
            Assert.AreEqual(7, r.Rows.Count, "every entrant but the BYE");
            CollectionAssert.AreEqual(new[] { 3, 2, 7, 1, 4, 6, 8 }, r.Rows.Select(x => x.Lane), "points, then lane");
            CollectionAssert.AreEqual(Enumerable.Range(1, 7), r.Rows.Select(x => x.Place));
            Assert.AreEqual(3, r.Rows[0].Wins);
            Assert.AreEqual(52, r.Rows[0].Points);

            var grandma = r.Rows[0];
            Assert.IsTrue(grandma.Rated);
            Assert.AreEqual(16, grandma.EloDelta);
            Assert.AreEqual("+16", grandma.DeltaText);
            Assert.AreEqual("1000→1016", grandma.EloText);
            var kim = r.Rows.Single(x => x.Name == "KIM");
            Assert.AreEqual("-8", kim.DeltaText);
            var matt = r.Rows.First(x => x.Name == "MATT");
            Assert.IsFalse(matt.Rated, "no rating change: not rated");
            Assert.AreEqual("—", matt.DeltaText);
            Assert.AreEqual("1000", matt.EloText);
        }

        [Test]
        public void Build_UnratedGauntlet_ShowsNoDelta()
        {
            var r = SeriesResult.Build(SeriesResult.GauntletMode, 1, new[] { "KIM", "TONG" }, new[] { 8, 10 }, new[] { 0, 1 },
                a => 1040.2f, a => 1040.2f);
            Assert.AreEqual("GAUNTLET · 1 event", r.Subtitle);
            Assert.AreEqual("TONG", r.Champion);
            Assert.IsTrue(r.Rows.All(x => !x.Rated && x.DeltaText == "—" && x.EloText == "1040"));
        }
    }
}
