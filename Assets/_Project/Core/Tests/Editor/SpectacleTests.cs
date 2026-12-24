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
            AggressiveRacersSurgeAndSwingIntoRivals();
            CrowdContactAimsPushesAtTheNearestNeighbourAndCapsTheBrawlLean();
        }

        void AggressiveRacersSurgeAndSwingIntoRivals()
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

        void CrowdContactAimsPushesAtTheNearestNeighbourAndCapsTheBrawlLean()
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
            SeesawBridgeSteeringGuidesBothDirectionsTowardCenterAndThrottlesSideways();
            SumoRingOutSteeringChargesOpponentsAndTurnsInwardNearEdge();
            TugOfWarSteeringAndRandomTeamShuffle();
        }

        void SeesawBridgeSteeringGuidesBothDirectionsTowardCenterAndThrottlesSideways()
        {
            var go = new GameObject("seesaw");
            try
            {
                var ev = go.AddComponent<SeesawBridgeEvent>();

                // West -> East (dir = +1): facing +x at y = +0.50 aiming at targetY = 0 turns right (wz < 0)
                var wCmd = ev.SteerAt(worldX: 3.0, worldY: 0.50, yaw: 0.0, dir: 1, targetY: 0.0);
                Assert.Greater(wCmd.x, 1.5f);
                Assert.Less(wCmd.z, 0f, "West racer north of center steers south (wz < 0)");

                // East -> West (dir = -1): facing -x (yaw = PI) at y = -0.50 aiming at targetY = 0 turns right (wz < 0)
                var eCmd = ev.SteerAt(worldX: 9.0, worldY: -0.50, yaw: System.Math.PI, dir: -1, targetY: 0.0);
                Assert.Greater(eCmd.x, 1.5f);
                Assert.Less(eCmd.z, 0f, "East racer south of center facing -x steers north (wz < 0)");

                // Bumped sideways (90 deg off heading): forward speed throttles down to pivot back onto the bridge
                var sideCmd = ev.SteerAt(worldX: 6.0, worldY: 0.60, yaw: System.Math.PI * 0.5, dir: 1, targetY: 0.0);
                Assert.Less(sideCmd.x, ev.commandSpeed * 0.5f, "sideways racer must throttle vx while pivoting");
                Assert.AreEqual(ev.commandSpeed * 0.30f, sideCmd.x, 1e-4f);
            }
            finally { Object.DestroyImmediate(go); }
        }

        void SumoRingOutSteeringChargesOpponentsAndTurnsInwardNearEdge()
        {
            var go = new GameObject("sumo");
            try
            {
                var ev = go.AddComponent<SumoRingOutEvent>();

                // Inside safe area: facing +x at (-1.5, 0) charging opponent at (0.5, 0.4) moves forward and turns left
                var charge = ev.SteerAt(worldX: -1.5, worldY: 0.0, yaw: 0.0, targetX: 0.5, targetY: 0.4, activeRadius: 3.15);
                Assert.Greater(charge.x, 0.8f, "must drive forward toward opponent");
                Assert.Greater(charge.z, 0f, "must steer toward opponent");

                // Near edge facing outward: backpedals (vx < -0.2) instead of running forward off the cliff
                var back = ev.SteerAt(worldX: 2.9, worldY: 0.0, yaw: 0.0, targetX: 4.0, targetY: 0.0, activeRadius: 3.15);
                Assert.Less(back.x, -0.2f, "near edge facing outward must backpedal inward");

                // Near edge facing tangentially (+y): side-steps inward (vy > 0.2 = athlete's left = -x world)
                var strafe = ev.SteerAt(worldX: 2.9, worldY: 0.0, yaw: System.Math.PI * 0.5, targetX: 2.9, targetY: 1.0, activeRadius: 3.15);
                Assert.Greater(strafe.y, 0.2f, "near edge facing tangentially must strafe inward");
            }
            finally { Object.DestroyImmediate(go); }
        }

        void TugOfWarSteeringAndRandomTeamShuffle()
        {
            var go = new GameObject("tug");
            try
            {
                var ev = go.AddComponent<TugOfWarEvent>();

                // Blue (team 0) drives West (-x, yaw = PI); Red (team 1) drives East (+x, yaw = 0)
                var blueCmd = ev.SteerAt(worldX: -3.2, worldY: 0.55, yaw: System.Math.PI, team: 0, targetY: 0.55, surgeFactor: 1.0f);
                var redCmd = ev.SteerAt(worldX: 3.2, worldY: -0.55, yaw: 0.0, team: 1, targetY: -0.55, surgeFactor: 1.0f);
                Assert.Greater(blueCmd.x, 1.5f);
                Assert.Greater(redCmd.x, 1.5f);
                Assert.AreEqual(0f, blueCmd.z, 1e-3f);
                Assert.AreEqual(0f, redCmd.z, 1e-3f);

                // Sideways puller throttles forward speed to pivot back onto the rope line
                var side = ev.SteerAt(worldX: 3.2, worldY: 0.55, yaw: System.Math.PI * 0.5, team: 1, targetY: 0.55, surgeFactor: 1.0f);
                Assert.Less(side.x, ev.basePullSpeed * 0.6f);

                // Fisher-Yates shuffle produces valid permutations and varies by seed
                var a = TugOfWarEvent.ShuffleIndices(8, 101);
                var b = TugOfWarEvent.ShuffleIndices(8, 202);
                CollectionAssert.AreEquivalent(new[] { 0, 1, 2, 3, 4, 5, 6, 7 }, a);
                CollectionAssert.AreEquivalent(new[] { 0, 1, 2, 3, 4, 5, 6, 7 }, b);
                CollectionAssert.AreNotEqual(a, b);
            }
            finally { Object.DestroyImmediate(go); }
        }
    }
}
