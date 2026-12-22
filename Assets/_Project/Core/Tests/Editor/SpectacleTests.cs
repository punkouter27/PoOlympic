using NUnit.Framework;
using UnityEngine;

namespace PoOlympic.Tests
{
    /// <summary>Slalom tactician and pack-brawl steering checks.</summary>
    public class SpectacleTests
    {
        [Test]
        public void SlalomSteerKeepsTheYawLimitWhenTheTacticianEasesOff()
        {
            var go = new GameObject("slalom");
            try
            {
                var ev = go.AddComponent<SlalomEvent>();
                var full = ev.Steer(5.0, 0.3, 0.0, 0.5);
                var eased = ev.Steer(5.0, 0.3, 0.0, 0.5, ev.speed * ev.yieldPace);
                Assert.AreEqual(ev.speed, full.x, 1e-6f);
                Assert.AreEqual(ev.speed * ev.yieldPace, eased.x, 1e-6f);
                Assert.AreEqual(full.z, eased.z, 1e-6f, "= slalom.py: the yaw command and its limit do not depend on the eased speed");
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void AggressiveRacersSurgeAndSwingIntoRivals()
        {
            var go = new GameObject("aggressive");
            try
            {
                var slalom = go.AddComponent<SlalomEvent>();
                Assert.IsTrue(slalom.aggressive, "Feature 4: slalom racers default to aggressive collision mode");
                var (vx, a) = slalom.Brawl(-0.42, slalom.speed);
                Assert.Greater(vx, slalom.speed, "brawler surges speed into convergence pole");
                Assert.AreEqual(-slalom.brawlLine, a, 1e-6, "brawler swings wide into the neighbour's line");

                var track = go.AddComponent<TrackRaceEvent>();
                Assert.IsTrue(track.aggressivePack, "Feature 4: track racers default to aggressive pack brawl");
                var contract = new Contract { steering = new Contract.Steering { heading_gain = 2.0, lane_gain = 1.0, wz_limit = 1.0 } };
                var cmd = track.BrawlCommand(myY: 1.22, laneOriginY: 1.22, rivalY: 0.0, yaw: 0.0, baseVx: 3.5f, contract);
                Assert.Greater(cmd.x, 3.5f, "track brawler surges forward speed when alongside a rival");
                Assert.Less(cmd.z, 0f, "track brawler steers toward rival on the right (y = 0 < 1.22)");
                // The stamp is the build date, so check its YYMMDD shape rather than a date that goes stale.
                StringAssert.IsMatch(@"^\d{6}$", HudAnchors.BuildStamp, "BR build watermark matches YYMMDD");
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void CrowdContactAimsPushesAtTheNearestNeighbourAndCapsTheBrawlLean()
        {
            float keep = CrowdContact.Aggression;
            var go = new GameObject("crowd");
            try
            {
                var others = new[] { (0.0, 0.0), (0.0, 1.22), (3.0, 0.0) };   // self (skipped), lane neighbour, far
                Assert.AreEqual(System.Math.PI / 2, CrowdContact.TowardNearest(0.0, 0.0, others), 1e-9);
                Assert.IsNaN(CrowdContact.TowardNearest(0.0, 0.0, new[] { (0.0, 0.0) }), "nobody else = no direction");
                CrowdContact.Aggression = 2f;
                Assert.AreEqual(System.Math.PI / 4, CrowdContact.Aim(0.0, System.Math.PI / 2), 1e-9, "spread halved toward the target");
                Assert.AreEqual(1.0, CrowdContact.Aim(1.0, double.NaN), 1e-9, "no neighbour: the random direction stays");
                CrowdContact.Aggression = 1f;
                Assert.AreEqual(1.0, CrowdContact.Aim(1.0, 0.0), 1e-9, "Aggression 1 = the scene's own rules");
                var track = go.AddComponent<TrackRaceEvent>();
                CrowdContact.Aggression = 10f;
                Assert.AreEqual(0.6, track.BrawlPull, 1e-9, "the lean never crosses the lane line");
            }
            finally { CrowdContact.Aggression = keep; Object.DestroyImmediate(go); }
        }

        [Test]
        public void HourglassSteeringFunnelsAllLanesSymmetricallyIntoTheChokepoint()
        {
            var go = new GameObject("hourglass");
            try
            {
                var track = go.AddComponent<TrackRaceEvent>();
                track.mode = TrackRaceEvent.Mode.Hourglass;

                // At throat midpoint (x = 14.0), both outer lanes converge inside center +/- 0.30 symmetrically
                double yTop = track.HourglassTargetY(3.66, 14.0);
                double yBot = track.HourglassTargetY(-4.88, 14.0);
                Assert.LessOrEqual(System.Math.Abs(yTop - track.hourglassCenterY), 0.30);
                Assert.LessOrEqual(System.Math.Abs(yBot - track.hourglassCenterY), 0.30);
                Assert.AreEqual(track.hourglassCenterY, 0.5 * (yTop + yBot), 1e-6, "funnel target must be symmetric around hourglassCenterY");

                // After throat (x = 24.5), outer lanes fan back out
                Assert.Greater(track.HourglassTargetY(3.66, 24.5), 0.5);
                Assert.Less(track.HourglassTargetY(-4.88, 24.5), -1.7);

                var contract = new Contract { steering = new Contract.Steering { heading_gain = 2.0, lane_gain = 1.0, wz_limit = 1.5 } };
                var cmdTop = track.HourglassCommand(x: 6.0, myY: 3.66, laneOriginY: 3.66, yaw: 0.0, baseVx: 3.4f, contract: contract, leaderX: 6.0f);
                var cmdBot = track.HourglassCommand(x: 6.0, myY: -4.88, laneOriginY: -4.88, yaw: 0.0, baseVx: 3.4f, contract: contract, leaderX: 6.0f);
                Assert.Greater(cmdTop.x, 0f, "top lane sprints forward");
                Assert.Greater(cmdBot.x, 0f, "bottom lane sprints forward");
                Assert.Less(cmdTop.z, 0f, "lane 0 steers right (-y) toward chokepoint");
                Assert.Greater(cmdBot.z, 0f, "lane 7 steers left (+y) toward chokepoint");
            }
            finally { Object.DestroyImmediate(go); }
        }
    }
}
