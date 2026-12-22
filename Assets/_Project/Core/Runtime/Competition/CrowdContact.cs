using System;
using System.Collections.Generic;

namespace PoOlympic
{
    /// <summary>
    /// Central knob and pure physics-safe collision-booster helpers for all events (zero teleporting,
    /// MuJoCo-only steering &amp; disturbances). Keeps Aggression = 2f default so existing SpectacleTests stay green.
    /// </summary>
    public static class CrowdContact
    {
        /// <summary>1 = each scene's own tuning; higher = athletes seek and are pushed into each other more.</summary>
        public static float Aggression = 2f;

        /// <summary>World-xy direction (rad) from (x, y) to the nearest of `others`; NaN when there is none.</summary>
        public static double TowardNearest(double x, double y, IEnumerable<(double x, double y)> others)
        {
            double best = double.MaxValue, dir = double.NaN;
            foreach (var (ox, oy) in others)
            {
                double dx = ox - x, dy = oy - y, d2 = dx * dx + dy * dy;
                if (d2 < 1e-8 || d2 >= best) continue;
                best = d2;
                dir = Math.Atan2(dy, dx);
            }
            return dir;
        }

        /// <summary>A random direction `a` pulled toward `target` (rad): target + wrap(a − target) / Aggression.</summary>
        public static double Aim(double a, double target)
        {
            if (double.IsNaN(target) || Aggression <= 1f) return a;
            double off = Math.IEEERemainder(a - target, 2 * Math.PI);
            return target + off / Aggression;
        }

        // #2 Corridor funnel: gently narrows all 8 lanes toward center around [funnelStartX, funnelEndX].
        public static double FunnelTargetY(double laneOriginY, double x, double funnelStartX = 6.0, double funnelEndX = 20.0, double squeeze = 0.55)
        {
            if (x <= funnelStartX || funnelEndX <= funnelStartX) return laneOriginY;
            double u = Math.Clamp((x - funnelStartX) / (funnelEndX - funnelStartX), 0.0, 1.0);
            double s = Math.Sin(u * Math.PI);
            double factor = 1.0 - Math.Clamp(squeeze, 0.0, 0.85) * s;
            return laneOriginY * factor;
        }

        // #5 Slipstream drafting + #6 overtake cut-off lateral offset.
        public static double DraftAndCutOffOffset(double myX, double myY, double rivalX, double rivalY, double agg)
        {
            double dx = rivalX - myX;
            double dy = rivalY - myY;
            double gain = Math.Clamp(agg * 0.22, 0.0, 0.85);
            // Behind rival (draft): pull directly behind rival's y line
            if (dx > 0.4 && dx < 3.8 && Math.Abs(dy) < 2.4) return Math.Sign(dy) * Math.Min(Math.Abs(dy), gain * 0.55);
            // Just overtaking rival (cut-off): bias sharply across rival's line
            if (dx >= -0.8 && dx <= 0.4 && Math.Abs(dy) < 1.4) return Math.Sign(dy) * gain * 0.7;
            return 0.0;
        }

        // #9 Rubber-band pack bunching speed multiplier.
        public static float RubberBandSpeed(float baseSpeed, float myX, float leaderX, float agg)
        {
            if (baseSpeed <= 0f || agg <= 1f) return baseSpeed;
            float gap = leaderX - myX;
            if (gap <= 0.05f) return baseSpeed * 0.94f; // slight leader trim keeps pack tight
            float boost = Math.Clamp(gap * 0.035f * (agg - 0.5f), 0f, 0.18f);
            return baseSpeed * (1f + boost);
        }

        // #10 Rivalry-targeted aggression bonus using PoOlympicLiveHub.Rivalries.
        public static double RivalryPullBonus(string myBody, string rivalBody)
        {
            if (string.IsNullOrEmpty(myBody) || string.IsNullOrEmpty(rivalBody)) return 0.0;
            int losses = PoOlympicLiveHub.Rivalries.HeadToHeadWins(rivalBody, myBody);
            return losses > 0 ? Math.Min(0.28, losses * 0.07) : 0.0;
        }

        // #18 Mid-race "King of the Center" bonus gate pull around gateX.
        public static double CenterBonusGatePull(double x, double myY, double gateX = 12.0)
        {
            double dist = Math.Abs(x - gateX);
            if (dist > 3.5) return 0.0;
            double strength = (1.0 - dist / 3.5) * 0.35;
            return -Math.Sign(myY) * Math.Min(Math.Abs(myY), strength);
        }

        // #11 Converging crosswind angle: lower-Y athletes pushed +pi/2, upper-Y athletes pushed -pi/2.
        public static double ConvergingWindAngle(double y, double centerY = 0.0) =>
            y <= centerY ? Math.PI * 0.5 : -Math.PI * 0.5;

        // #12/#13/#20 Inward bowl / shrinking arena ring shove vector (dx, dy).
        public static (double dvx, double dvy) InwardBowlShove(double x, double y, double centerX, double centerY, float elapsedSec, float strength = 0.18f)
        {
            double dx = centerX - x;
            double dy = centerY - y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < 1e-4) return (0.0, 0.0);
            double shrinkScale = 1.0 + Math.Clamp(elapsedSec / 12.0, 0.0, 1.5);
            double dv = strength * shrinkScale * Math.Max(0.25, Aggression - 0.5);
            return (dx / dist * dv, dy / dist * dv);
        }

        // #16 Slick oil/ice/rain patch lateral skid impulse.
        public static double SlickPatchSkid(double x, double y, double vx, bool rain)
        {
            bool inPatch = rain || (x > 9.0 && x < 14.5 && Math.Abs(y) < 3.0);
            if (!inPatch || Math.Abs(vx) < 0.8) return 0.0;
            return Math.Sin(x * 1.9 + y * 2.3) * (rain ? 0.24 : 0.16);
        }

        // #19 Springy outer bumper reflection nudge back into the pack.
        public static double OuterBumperNudge(double y, double minY, double maxY, double strength = 0.45)
        {
            if (y < minY + 0.35) return strength;
            if (y > maxY - 0.35) return -strength;
            return 0.0;
        }

        // #7 Staggered start back-row surge for higher-Elo athletes.
        public static float StaggeredStartSpeedFactor(float myElo, float avgElo) =>
            Math.Clamp(1.0f + (myElo - avgElo) / 600f, 0.92f, 1.12f);
    }
}
