using System;
using System.Collections.Generic;
using System.Linq;
using Mujoco;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// 10 The Seesaw Bridge — 4 athletes start on each end of a narrow 12 m hinged seesaw plank (scene_seesaw8_roster.xml)
    /// and race across to the opposite end zone. Head-on collisions at the fulcrum tip the plank and send rivals tumbling
    /// off; fastest crossing wins.
    ///   Ready (countdown) → Live → Result → auto restart (new seed)
    /// </summary>
    public class SeesawBridgeEvent : MonoBehaviour, IBroadcastBoard, ILaneRoster
    {
        public enum Phase { Ready, Live, Result }

        [Serializable]
        public class Racer
        {
            public PolicyRunner runner;
            public string name;
            public int dir = 1;                 // +1 West -> East, -1 East -> West
            public float laneYBias;
            [NonSerialized] public string status = "";
            [NonSerialized] public float finishS = -1f, progress, outAt = -1f, upT;
            [NonSerialized] public bool down;
            [NonSerialized] public int place;
            [NonSerialized] public int pelvis, torso;
            [NonSerialized] public int[] feet = Array.Empty<int>();
            public bool Racing => status.Length == 0;
        }

        public List<Racer> racers = new();

        /// <summary>Roster scenes: drop the athletes LaneLineup switched off (list order stays lane order).</summary>
        public void DropInactiveLanes()
        {
            racers.RemoveAll(x => x.runner == null || !x.runner.gameObject.activeInHierarchy);
            foreach (var x in racers) x.name = LaneNames.Relabel(x.runner, x.name);
        }

        [Header("Geometry & Physics")]
        public string plankBodyName = "seesaw_plank";
        public string hingeJointName = "seesaw_hinge";
        public float plankHalfLen = 6.0f;
        public float plankHalfWidth = 1.05f;
        public float plankHalfThick = 0.09f;
        public float groundZ = -1.30f;
        public float westFinishX = 10.2f;
        public float eastFinishX = 1.8f;

        [Header("Steering & Rules")]
        public float commandSpeed = 1.9f;
        public float lookAhead = 2.4f;
        public float headingGain = 2.4f;
        public float wzLimit = 1.2f;
        public float crowdLean = 0.25f;
        public float maxTargetY = 0.55f;
        public const float HardMaxLiveSeconds = 27.5f;
        public float finishGraceSeconds = 7.0f;
        public float EffectiveMaxSeconds => Mathf.Min(maxSeconds, HardMaxLiveSeconds);
        public float maxSeconds = 27.5f;
        public float countdownSeconds = 3f;
        public float resultHoldSeconds = 6f;
        public bool autoRestart = true, randomTraits = true, recoverFromFalls = true;
        public int seed = 1;

        public Phase Current { get; private set; } = Phase.Ready;
        public int Attempt { get; private set; }
        public float PhaseTime { get; private set; }
        public float LiveTime { get; private set; }
        public float TiltDeg { get; private set; }
        public float MaxAbsTiltDeg { get; private set; }

        public IEnumerable<Racer> Standings => Current == Phase.Result
            ? racers.OrderBy(r => r.place)
            : racers
                .OrderBy(r => r.status == "FINISHED" ? 0 : r.Racing ? 1 : 2)
                .ThenBy(r => r.status == "FINISHED" ? r.finishS : -r.progress);

        System.Random _rng;
        int _liveStartTick, _prevTick;
        float _firstFinishAt = -1f;
        bool _traitsPending = true, _bound, _resetHingePending;
        int _plankBody = -1, _hingeQposAdr = -1, _hingeDofAdr = -1, _groundGeom = -1;

        void Start() => BeginAttempt(first: true);
        public void Restart() => BeginAttempt(first: false);

        static double WrapAngle(double a)
        {
            a += Math.PI;
            a -= 2.0 * Math.PI * Math.Floor(a / (2.0 * Math.PI));
            return a - Math.PI;
        }

        /// <summary>Public steering law: drives along `dir` (+1 or -1) toward lateral `targetY` while throttling forward
        /// speed if knocked sideways so racers pivot back onto the bridge instead of running off the edge.</summary>
        public Vector3 SteerAt(double worldX, double worldY, double yaw, int dir, double targetY)
        {
            double ty = Math.Clamp(targetY, -maxTargetY, maxTargetY);
            double targetYaw = Math.Atan2(ty - worldY, dir * lookAhead);
            double err = WrapAngle(targetYaw - yaw);
            double wz = Math.Clamp(headingGain * err, -wzLimit, wzLimit);
            double absErr = Math.Abs(err);
            double align = absErr <= 2.0
                ? Math.Clamp(Math.Cos(err), 0.30, 1.0)
                : Math.Clamp(0.30 * (1.0 - (absErr - 2.0) / 0.5), 0.0, 0.30);
            double vx = commandSpeed * align;
            return new Vector3((float)vx, 0f, (float)wz);
        }

        unsafe double ComputeTargetY(MujocoLib.mjData_* d, Racer me, double worldX, double worldY)
        {
            // Pull racers gently toward their inner lane bias across the central clash zone (x = 3..9).
            double centerBlend = worldX >= 3.0 && worldX <= 9.0 ? 1.0 : 0.45;
            double ty = me.laneYBias * centerBlend;

            if (CrowdContact.Aggression > 1f)
            {
                double best = double.MaxValue;
                double oppY = 0.0;
                bool found = false;
                foreach (var o in racers)
                {
                    if (o == me || !o.Racing || o.dir == me.dir) continue;
                    int oa = o.runner.Binding.RootQposAdr;
                    double dx = d->qpos[oa] - worldX;
                    double dy = d->qpos[oa + 1] - worldY;
                    double d2 = dx * dx + dy * dy;
                    if (d2 < best && d2 < 16.0)
                    {
                        best = d2;
                        oppY = d->qpos[oa + 1];
                        found = true;
                    }
                }
                if (found)
                {
                    double lean = Math.Min((CrowdContact.Aggression - 1f) * crowdLean, 0.35);
                    ty += Math.Sign(oppY - worldY) * lean;
                }
            }
            return Math.Clamp(ty, -maxTargetY, maxTargetY);
        }

        unsafe double PlankTopZ(MujocoLib.mjData_* d, double worldX, double worldY, out bool onPlank)
        {
            if (_plankBody < 0)
            {
                onPlank = true;
                return 0.0;
            }
            double px = d->xpos[3 * _plankBody];
            double py = d->xpos[3 * _plankBody + 1];
            double pz = d->xpos[3 * _plankBody + 2];
            double r00 = d->xmat[9 * _plankBody + 0];
            double r20 = d->xmat[9 * _plankBody + 6];
            double r22 = d->xmat[9 * _plankBody + 8];
            double lx = Math.Abs(r00) > 1e-6 ? (worldX - px) / r00 : 0.0;
            double dy = worldY - py;
            if (Math.Abs(lx) <= plankHalfLen && Math.Abs(dy) <= plankHalfWidth)
            {
                onPlank = true;
                return pz + lx * r20 + plankHalfThick * r22;
            }
            onPlank = false;
            return groundZ;
        }

        unsafe double SurfaceForRunner(double worldX, double worldY)
        {
            if (!MjScene.InstanceExists || MjScene.Instance.Data == null) return 0.0;
            double z = PlankTopZ(MjScene.Instance.Data, worldX, worldY, out _);
            return Math.Clamp(z, groundZ, 1.2);
        }

        void BeginAttempt(bool first)
        {
            if (!first) Attempt++;
            _rng = new System.Random(seed + Attempt);
            foreach (var r in racers)
            {
                r.status = "";
                r.finishS = -1f;
                r.outAt = -1f;
                r.progress = 0f;
                r.upT = 0f;
                r.down = false;
                r.place = 0;
                r.runner.command = Vector3.zero;
                r.runner.steer = null;
                r.runner.SetRecovering(false);
                if (!first) r.runner.RequestReset();
            }
            if (!first) _resetHingePending = true;
            Current = Phase.Ready;
            PhaseTime = LiveTime = 0f;
            TiltDeg = MaxAbsTiltDeg = 0f;
            _firstFinishAt = -1f;
            _traitsPending = true;
        }

        void DrawTraits()
        {
            var tr = racers[0].runner.Contract.trait_ranges;
            for (int i = 0; i < racers.Count; i++)
                racers[i].runner.DrawTraits(tr, _rng, randomTraits, seed * 1000 + Attempt * 16 + i);
        }

        unsafe void Bind(MujocoLib.mjModel_* m)
        {
            var bodies = AthleteBinding.NameIndex(m, (int)MujocoLib.mjtObj.mjOBJ_BODY, (int)m->nbody);
            var joints = AthleteBinding.NameIndex(m, (int)MujocoLib.mjtObj.mjOBJ_JOINT, (int)m->njnt);
            var geoms = AthleteBinding.NameIndex(m, (int)MujocoLib.mjtObj.mjOBJ_GEOM, (int)m->ngeom);

            if (!bodies.TryGetValue(plankBodyName, out _plankBody))
                Debug.LogError($"[SeesawBridge] missing plank body '{plankBodyName}'");
            if (joints.TryGetValue(hingeJointName, out int hj))
            {
                _hingeQposAdr = m->jnt_qposadr[hj];
                _hingeDofAdr = m->jnt_dofadr[hj];
            }
            else
            {
                Debug.LogError($"[SeesawBridge] missing hinge joint '{hingeJointName}'");
            }
            geoms.TryGetValue("ground", out _groundGeom);

            foreach (var r in racers)
            {
                var p = r.runner.athletePrefix;
                r.pelvis = bodies[p + "pelvis"];
                r.torso = bodies[p + "torso"];
                r.feet = new[]
                {
                    geoms[p + "foot_l_geom0"], geoms[p + "toe_l_geom0"],
                    geoms[p + "foot_r_geom0"], geoms[p + "toe_r_geom0"],
                };
                r.runner.dynamicSurfaceHeight = SurfaceForRunner;
            }
            _bound = true;
        }

        unsafe void ResetHinge(MujocoLib.mjModel_* m, MujocoLib.mjData_* d)
        {
            if (_hingeQposAdr < 0 || _hingeDofAdr < 0) return;
            d->qpos[_hingeQposAdr] = 0.0;
            d->qvel[_hingeDofAdr] = 0.0;
            d->qacc_warmstart[_hingeDofAdr] = 0.0;
            MujocoLib.mj_forward(m, d);
        }

        unsafe void Update()
        {
            if (racers.Count == 0 || racers.Any(r => r.runner == null || !r.runner.Initialized)) return;
            if (!MjScene.InstanceExists || MjScene.Instance.Data == null) return;
            var m = MjScene.Instance.Model;
            var d = MjScene.Instance.Data;
            if (!_bound) Bind(m);
            if (_resetHingePending)
            {
                ResetHinge(m, d);
                _resetHingePending = false;
            }
            if (_traitsPending) { DrawTraits(); _traitsPending = false; }

            if (_hingeQposAdr >= 0)
            {
                TiltDeg = (float)(d->qpos[_hingeQposAdr] * 180.0 / Math.PI);
                float absTilt = Mathf.Abs(TiltDeg);
                if (Current == Phase.Live && absTilt > MaxAbsTiltDeg) MaxAbsTiltDeg = absTilt;
            }

            PhaseTime += Time.deltaTime;
            var lead = racers[0].runner;
            float tick = (float)(lead.Contract.timestep * lead.Contract.decimation);

            switch (Current)
            {
                case Phase.Ready:
                    if (HoldStart) { PhaseTime = 0; break; }
                    if (PhaseTime >= countdownSeconds)
                    {
                        Current = Phase.Live;
                        PhaseTime = 0f;
                        _liveStartTick = _prevTick = lead.ControlTick;
                        foreach (var r in racers) Go(r);
                    }
                    break;

                case Phase.Live:
                    LiveTime = (lead.ControlTick - _liveStartTick) * tick;
                    float elapsed = (lead.ControlTick - _prevTick) * tick;
                    _prevTick = lead.ControlTick;
                    var hitGround = new HashSet<int>();
                    if (_groundGeom >= 0)
                    {
                        for (int i = 0; i < d->ncon; i++)
                        {
                            var c = d->contact[i];
                            int other = c.geom1 == _groundGeom ? c.geom2 : c.geom2 == _groundGeom ? c.geom1 : -1;
                            if (other >= 0) hitGround.Add(other);
                        }
                    }
                    foreach (var r in racers.Where(r => r.Racing))
                    {
                        int ra = r.runner.Binding.RootQposAdr;
                        double wx = d->qpos[ra];
                        double wy = d->qpos[ra + 1];
                        double wz = d->qpos[ra + 2];
                        r.progress = Mathf.Max(0f, (float)((wx - r.runner.laneOriginX) * r.dir));

                        if (LiveTime >= 0.35f)
                        {
                            bool touchedGround = r.feet.Any(hitGround.Contains);
                            if (wz < groundZ + 0.75 || touchedGround)
                            {
                                r.down = false;
                                r.runner.SetRecovering(false);
                                Out(r, "OFF");
                                continue;
                            }
                        }

                        if (r.down)
                        {
                            r.upT = r.runner.Upright(d) ? r.upT + elapsed : 0f;
                            if (r.upT >= PolicyRunner.UpHoldSeconds)
                            {
                                r.down = false;
                                r.runner.SetRecovering(false);
                                Go(r);
                            }
                            continue;
                        }

                        if (LiveTime >= 0.35f)
                        {
                            double surfZ = PlankTopZ(d, wx, wy, out bool onPlank);
                            double torsoTilt = Math.Acos(Math.Clamp(d->xmat[9 * r.torso + 8], -1.0, 1.0)) * 180.0 / Math.PI;
                            if (torsoTilt > 65.0 || (onPlank && wz - surfZ < r.runner.Contract.FallPelvisZ))
                            {
                                if (recoverFromFalls && r.runner.CanRecover)
                                {
                                    r.down = true;
                                    r.upT = 0f;
                                    Stand(r);
                                    r.runner.SetRecovering(true);
                                    continue;
                                }
                                Out(r, "FELL");
                                continue;
                            }
                        }

                        if ((r.dir > 0 && wx >= westFinishX) || (r.dir < 0 && wx <= eastFinishX))
                        {
                            r.status = "FINISHED";
                            r.finishS = LiveTime;
                            if (_firstFinishAt < 0f) _firstFinishAt = LiveTime;
                            Stand(r);
                        }
                    }
                    bool graceDone = _firstFinishAt >= 0f && LiveTime - _firstFinishAt >= finishGraceSeconds;
                    if (racers.All(r => !r.Racing) || LiveTime >= EffectiveMaxSeconds || graceDone) Finish();
                    break;

                case Phase.Result:
                    if (autoRestart && PhaseTime >= resultHoldSeconds) Restart();
                    break;
            }
        }

        unsafe void Go(Racer r)
        {
            var me = r;
            r.runner.steer = (x, y, yaw, _) =>
            {
                double wx = me.runner.laneOriginX + x;
                double wy = me.runner.laneOriginY + y;
                double ty = ComputeTargetY(MjScene.Instance.Data, me, wx, wy);
                return SteerAt(wx, wy, yaw, me.dir, ty);
            };
        }

        void Out(Racer r, string status)
        {
            r.status = status;
            r.outAt = LiveTime;
            Stand(r);
        }

        void Stand(Racer r)
        {
            r.runner.steer = null;
            r.runner.command = Vector3.zero;
        }

        void Finish()
        {
            foreach (var r in racers.Where(r => r.Racing))
            {
                r.down = false;
                r.runner.SetRecovering(false);
                Out(r, "DNF");
            }
            int p = 1;
            foreach (var r in racers
                .OrderBy(r => r.status == "FINISHED" ? 0 : r.status == "DNF" ? 1 : 2)
                .ThenBy(r => r.status == "FINISHED" ? r.finishS : 0f)
                .ThenByDescending(r => r.status == "FINISHED" ? 0f : r.progress)
                .ThenByDescending(r => r.status == "FINISHED" ? 0f : r.outAt))
            {
                r.place = p++;
            }
            Current = Phase.Result;
            PhaseTime = 0f;
            var w = racers.First(r => r.place == 1);
            Debug.Log($"[SeesawBridge] heat {Attempt} seed {seed + Attempt}: winner {w.name} ({Describe(w)}) after {LiveTime:F1} s, maxTilt={MaxAbsTiltDeg:F2} deg");
        }

        public string Describe(Racer r) => r.status switch
        {
            "FINISHED" => $"{r.finishS:0.00} s",
            "" => $"{r.progress:0.0} m",
            "DNF" => $"DNF {r.progress:0.0} m",
            _ => $"{r.status} {r.progress:0.0} m",
        };

        // IBroadcastBoard
        public BoardPhase BoardState => (BoardPhase)(int)Current;
        public int Heat => Attempt;
        public bool HoldStart { get; set; }

        public bool TryWinningMark(out double value, out bool lowerIsBetter, out string text)
        {
            var w = racers.FirstOrDefault(r => r.place == 1);
            lowerIsBetter = false;
            value = 0;
            text = "";
            if (Current != Phase.Result || w == null) return false;
            if (w.status == "FINISHED")
            {
                lowerIsBetter = true;
                value = w.finishS;
                text = $"{w.finishS:0.00} s";
            }
            else
            {
                lowerIsBetter = false;
                value = w.progress;
                text = $"{w.progress:0.0} m";
            }
            return true;
        }

        public string SubtitleExtra => "12 m hinged plank · 4v4 head-on";
        public string ClockLine => $"{LiveTime:0.00} s";
        public string InfoLine => $"tilt {TiltDeg:+0.0;-0.0;0.0}° (max {MaxAbsTiltDeg:0.0}°)";
        public IEnumerable<(int place, string name, string result, bool bad, PolicyRunner runner)> Rows =>
            Standings.Select(r => (r.place, r.name, Describe(r), r.status is "FELL" or "OFF" or "DNF", r.runner));
        public string Banner => Current switch
        {
            Phase.Ready => Mathf.CeilToInt(countdownSeconds - PhaseTime).ToString(),
            Phase.Result => $"{racers.First(x => x.place == 1).name} WINS\n{Describe(racers.First(x => x.place == 1))}",
            _ => LiveTime < 0.8f ? "GO!" : "",
        };
    }
}
