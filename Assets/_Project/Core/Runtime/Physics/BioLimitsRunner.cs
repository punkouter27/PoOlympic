using System;
using Mujoco;

namespace PoOlympic
{
    /// <summary>
    /// Item #9 (Unity-Side Contract v5 Biomechanical Muscle &amp; Fatigue Engine):
    /// Exact C# lockstep port of <c>Training/poolympic/biomech.py</c>:
    ///   - Hill-type torque-velocity envelope: concentric available torque falls linearly from nominal cap at rest to
    ///     0 at <see cref="HillWMax"/>; eccentric braking retains full cap.
    ///   - Six-group leaky fatigue integral (<c>abdomen, shoulder, elbow, hip, knee, ankle</c>):
    ///       effort_g = mean(|tau| / cap) over actuators in group g
    ///       x_g = effort_g / FatigueEffortRef
    ///       level_g = clamp(level_g + dt * (x_g^2 / FatigueTauLoad - level_g / FatigueTauRest), 0, 1)
    ///       scale = 1 - (1 - FatigueFloor) * level_g
    /// Opt-in per PolicyRunner (or enabled for Contract v5 brains) so existing v3/v4 parity gates remain bit-exact.
    /// </summary>
    public sealed unsafe class BioLimitsRunner
    {
        public static readonly string[] JointGroups = { "abdomen", "shoulder", "elbow", "hip", "knee", "ankle" };
        public static readonly double[] HillWMax = { 8.0, 20.0, 20.0, 15.0, 22.0, 18.0 };

        public const double FatigueEffortRef = 0.25;
        public const double FatigueTauLoad = 10.0;
        public const double FatigueTauRest = 30.0;
        public const double FatigueFloor = 0.6;
        public const int GroupCount = 6;

        public bool HillEnabled { get; set; } = true;
        public bool FatigueEnabled { get; set; } = true;
        public double[] Levels => _levels;

        /// <summary>Highest fatigue across all 6 joint groups (0..1) for broadcast HUD &amp; FatigueLook.</summary>
        public float PeakFatigue
        {
            get
            {
                double max = 0.0;
                for (int i = 0; i < GroupCount; i++)
                    if (_levels[i] > max) max = _levels[i];
                return (float)max;
            }
        }

        /// <summary>Mean fatigue across all 6 joint groups (0..1).</summary>
        public float MeanFatigue
        {
            get
            {
                double sum = 0.0;
                for (int i = 0; i < GroupCount; i++) sum += _levels[i];
                return (float)(sum / GroupCount);
            }
        }

        readonly double[] _levels = new double[GroupCount];
        readonly double[] _effort = new double[GroupCount];
        readonly int[] _groupCounts = new int[GroupCount];
        readonly int[] _actGroup;
        readonly double[] _wMax;
        readonly double[] _cap;
        readonly double _dt;
        bool _fresh = true;

        public BioLimitsRunner(string[] actuatorNames, double[] baseForceRange, double controlDt, bool hill = true, bool fatigue = true)
        {
            if (actuatorNames == null) throw new ArgumentNullException(nameof(actuatorNames));
            int n = actuatorNames.Length;
            _actGroup = new int[n];
            _wMax = new double[n];
            _cap = new double[n];
            _dt = controlDt;
            HillEnabled = hill;
            FatigueEnabled = fatigue;

            for (int i = 0; i < n; i++)
            {
                int g = GroupOf(actuatorNames[i]);
                _actGroup[i] = g;
                _groupCounts[g]++;
                _wMax[i] = HillWMax[g];
                double lo = Math.Abs(baseForceRange[2 * i]);
                double hi = Math.Abs(baseForceRange[2 * i + 1]);
                _cap[i] = Math.Max(1e-6, Math.Max(lo, hi));
            }
        }

        public static int GroupOf(string actuatorName)
        {
            if (string.IsNullOrEmpty(actuatorName)) return 0;
            for (int g = 0; g < GroupCount; g++)
                if (actuatorName.StartsWith(JointGroups[g], StringComparison.OrdinalIgnoreCase))
                    return g;
            return 0;
        }

        /// <summary>Pure leaky-effort step matching <c>biomech.fatigue_step</c>.</summary>
        public static double FatigueStep(double level, double effort, double dt)
        {
            double x = effort / FatigueEffortRef;
            double next = level + dt * ((x * x) / FatigueTauLoad - level / FatigueTauRest);
            return next < 0.0 ? 0.0 : (next > 1.0 ? 1.0 : next);
        }

        /// <summary>Pure force-range scale matching <c>biomech.force_scale</c>.</summary>
        public static (double loScale, double hiScale) ForceScale(double level, double qd, double wMax, bool hill = true, bool fatigue = true)
        {
            double f = fatigue ? 1.0 - (1.0 - FatigueFloor) * level : 1.0;
            if (!hill) return (f, f);
            double h = 1.0 - Math.Abs(qd) / wMax;
            if (h < 0.0) h = 0.0;
            else if (h > 1.0) h = 1.0;
            double lo = qd < 0.0 ? f * h : f;
            double hi = qd > 0.0 ? f * h : f;
            return (lo, hi);
        }

        public void Reset(MujocoLib.mjModel_* m, int[] actuatorIds, double[] baseForceRange, double strengthScale = 1.0)
        {
            Array.Clear(_levels, 0, GroupCount);
            _fresh = true;
            if (m == null || actuatorIds == null) return;
            for (int i = 0; i < actuatorIds.Length; i++)
            {
                m->actuator_forcerange[2 * actuatorIds[i]] = baseForceRange[2 * i] * strengthScale;
                m->actuator_forcerange[2 * actuatorIds[i] + 1] = baseForceRange[2 * i + 1] * strengthScale;
            }
        }

        /// <summary>
        /// Advances fatigue from the previous tick's actuator forces and updates <c>m->actuator_forcerange</c>.
        /// Matches <c>BioLimits.tick</c> in <c>Training/poolympic/biomech.py</c>.
        /// </summary>
        public void Tick(MujocoLib.mjModel_* m, MujocoLib.mjData_* d, AthleteBinding binding, double[] baseForceRange, double strengthScale = 1.0)
        {
            if (_fresh)
            {
                _fresh = false;
                return;
            }

            Array.Clear(_effort, 0, GroupCount);
            int n = binding.ActuatorIds.Length;
            for (int i = 0; i < n; i++)
            {
                int aid = binding.ActuatorIds[i];
                double eff = Math.Abs(d->actuator_force[aid]) / (_cap[i] * Math.Max(1e-6, strengthScale));
                _effort[_actGroup[i]] += eff;
            }
            for (int g = 0; g < GroupCount; g++)
            {
                double meanEff = _groupCounts[g] > 0 ? _effort[g] / _groupCounts[g] : 0.0;
                _levels[g] = FatigueStep(_levels[g], meanEff, _dt);
            }

            for (int i = 0; i < n; i++)
            {
                int aid = binding.ActuatorIds[i];
                double qd = d->qvel[binding.JointDofAdr[i]];
                var (lo, hi) = ForceScale(_levels[_actGroup[i]], qd, _wMax[i], HillEnabled, FatigueEnabled);
                m->actuator_forcerange[2 * aid] = baseForceRange[2 * i] * strengthScale * lo;
                m->actuator_forcerange[2 * aid + 1] = baseForceRange[2 * i + 1] * strengthScale * hi;
            }
        }
    }
}
