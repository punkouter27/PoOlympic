using System;
using System.Collections.Generic;
using Mujoco;

namespace PoOlympic
{
    /// <summary>
    /// Dev probe (2026-12-13, CrowdContact): how much do the athletes touch each other? Hooked on MjScene.postUpdateEvent,
    /// every physics step counts the distinct athlete pairs in contact (an athlete = a free pelvis body at the world root,
    /// = CrowdContactTests.Athletes; its parts = every body under it). PairSeconds = Σ pairs × timestep (= the Python
    /// crowd study's "pair-s"). Drive it from the Editor eval: Begin() at the start of a heat, then read the counters.
    /// </summary>
    public static unsafe class CrowdContactMeter
    {
        public static int Steps { get; private set; }
        public static int StepsWithContact { get; private set; }
        public static long PairSteps { get; private set; }
        public static double PairSeconds => PairSteps * _dt;
        /// <summary>Athletes found at Begin (free pelvis bodies at the world root).</summary>
        public static int Athletes => _roots?.Count ?? 0;

        static HashSet<int> _roots;
        static double _dt;
        static readonly HashSet<(int, int)> _pairs = new();

        public static void Begin()
        {
            var scene = MjScene.Instance;
            var m = scene.Model;
            _roots = new HashSet<int>();
            foreach (var kv in AthleteBinding.NameIndex(m, (int)MujocoLib.mjtObj.mjOBJ_BODY, (int)m->nbody))
                if (kv.Key.EndsWith("pelvis") && m->body_parentid[kv.Value] == 0) _roots.Add(kv.Value);
            _dt = m->opt.timestep;
            Steps = StepsWithContact = 0;
            PairSteps = 0;
            scene.postUpdateEvent -= OnStep;
            scene.postUpdateEvent += OnStep;
        }

        public static void End()
        {
            if (MjScene.InstanceExists) MjScene.Instance.postUpdateEvent -= OnStep;
        }

        static void OnStep(object sender, MjStepArgs args)
        {
            var m = args.model;
            var d = args.data;
            Steps++;
            _pairs.Clear();
            for (int c = 0; c < (int)d->ncon; c++)
            {
                var con = d->contact[c];
                if (con.geom1 < 0 || con.geom2 < 0) continue;
                int ra = m->body_rootid[m->geom_bodyid[con.geom1]], rb = m->body_rootid[m->geom_bodyid[con.geom2]];
                if (ra == rb || !_roots.Contains(ra) || !_roots.Contains(rb)) continue;
                _pairs.Add((Math.Min(ra, rb), Math.Max(ra, rb)));
            }
            if (_pairs.Count > 0) StepsWithContact++;
            PairSteps += _pairs.Count;
        }
    }
}
