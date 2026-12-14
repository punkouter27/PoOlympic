using System;
using System.Collections.Generic;

namespace PoOlympic
{
    /// <summary>
    /// One knob for athlete-athlete collisions in every event (owner, 2026-12-13: "more collisions between players in all
    /// events"). The scenes keep their own serialized tuning (= Aggression 1); every event scales the parts of its rules
    /// that bring athletes together by <see cref="Aggression"/>:
    ///   track races (all modes)   brawl lean toward the nearest rival ×A (capped at half a lane), search range ×A,
    ///                             Terminal pack spacing × brawlPackScale^A
    ///   Slalom                    brawl trigger range ×A
    ///   Iron Pedestal / Gauntlet  gusts aimed at the nearest neighbour (random spread ÷ A)
    ///   Turntable                 a shove toward the nearest spinner every second, (A − 1) × nudge speed
    ///   Crab Shuffle              lean toward the nearest neighbour's rail, (A − 1) × lean
    /// Collisions only come from steering and shoves: a fallen athlete gets up through its own get-up brain or stays down
    /// (no teleport, memory rule 2026-12-13).
    /// </summary>
    public static class CrowdContact
    {
        /// <summary>1 = each scene's own tuning (before 2026-12-13); higher = athletes seek and are pushed into each other more.</summary>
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

        /// <summary>A random direction `a` pulled toward `target` (rad): target + wrap(a − target) / Aggression. NaN target
        /// (nobody near) or Aggression ≤ 1 keeps `a`.</summary>
        public static double Aim(double a, double target)
        {
            if (double.IsNaN(target) || Aggression <= 1f) return a;
            double off = Math.IEEERemainder(a - target, 2 * Math.PI);
            return target + off / Aggression;
        }
    }
}
