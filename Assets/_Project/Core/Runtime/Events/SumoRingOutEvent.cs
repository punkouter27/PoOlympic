using System;
using System.Collections.Generic;
using System.Linq;
using Mujoco;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// 12 Sumo Ring-Out (Shrinking Dohyo) — 8 athletes start around a raised circular platform (scene_sumo8_roster.xml)
    /// facing inward and charge to shove rivals off the edge as the safe ring shrinks. On-platform falls recover;
    /// stepping past the shrinking boundary or falling off the dohyo eliminates immediately. Last remaining wins.
    ///   Ready (countdown) → Live → Result → auto restart (new seed)
    /// </summary>
    public class SumoRingOutEvent : MonoBehaviour, IBroadcastBoard, ILaneRoster
    {
        public enum Phase { Ready, Live, Result }

        [Serializable]
        public class Wrestler
        {
            public PolicyRunner runner;
            public string name;
            [NonSerialized] public string status = "";
            [NonSerialized] public float outAt = -1f, distFromCenter, upT, downT;
            [NonSerialized] public bool down;
            [NonSerialized] public int place;
            [NonSerialized] public int pelvis, torso;
            [NonSerialized] public int[] feet = Array.Empty<int>();
            public bool In => status.Length == 0;
        }

        public List<Wrestler> wrestlers = new();

        /// <summary>Roster scenes: drop the athletes LaneLineup switched off (list order stays lane order).</summary>
        public void DropInactiveLanes()
        {
            wrestlers.RemoveAll(x => x.runner == null || !x.runner.gameObject.activeInHierarchy);
            foreach (var x in wrestlers) x.name = LaneNames.Relabel(x.runner, x.name);
        }

        [Header("Dohyo & Rules")]
        public float startRadius = 3.15f;
        public float minRadius = 1.05f;
        public float shrinkDelaySeconds = 3.0f;
        public float shrinkDurationSeconds = 20.0f;
        public float ringOutGraceMargin = 0.18f;
        public float edgeSafetyMargin = 0.85f;
        public float groundZ = -1.00f;

        [Header("Steering & Recovery")]
        public float chargeSpeed = 1.65f;
        public float closePushSpeed = 1.35f;
        public float maxBackSpeed = 1.15f;
        public float maxStrafeSpeed = 0.95f;
        public float inwardRetreatSpeed = 1.35f;
        public float maxLateralAccel = 3.0f;
        public float headingGain = 2.8f;
        public float wzLimit = 2.4f;
        public float pinSeconds = 2.5f;
        public bool recoverFromFalls = true;
        public const float HardMaxLiveSeconds = 27.5f;
        public float EffectiveMaxSeconds => Mathf.Min(maxSeconds, HardMaxLiveSeconds);
        public float maxSeconds = 27.5f;
        public float countdownSeconds = 3f;
        public float resultHoldSeconds = 6f;
        public bool autoRestart = true, randomTraits = true;
        public int seed = 1;

        public Phase Current { get; private set; } = Phase.Ready;
        public int Attempt { get; private set; }
        public float PhaseTime { get; private set; }
        public float LiveTime { get; private set; }
        public int StillIn => wrestlers.Count(w => w.In);

        public float ActiveRadius => Current == Phase.Ready || LiveTime <= shrinkDelaySeconds
            ? startRadius
            : Mathf.Lerp(startRadius, minRadius, Mathf.Clamp01((LiveTime - shrinkDelaySeconds) / Mathf.Max(0.1f, shrinkDurationSeconds)));

        public IEnumerable<Wrestler> Standings => Current == Phase.Result
            ? wrestlers.OrderBy(w => w.place)
            : wrestlers.OrderBy(w => w.In ? 0 : 1).ThenBy(w => w.In ? w.distFromCenter : -w.outAt);

        System.Random _rng;
        int _liveStartTick, _prevTick, _groundGeom = -1;
        bool _traitsPending = true, _bound;
        GameObject _ringVisual;
        Mesh _ringMesh;
        Material _ringMat;

        void Start()
        {
            CreateRingVisual();
            BeginAttempt(first: true);
        }

        public void Restart() => BeginAttempt(first: false);

        void CreateRingVisual()
        {
            if (_ringVisual != null) return;
            _ringVisual = new GameObject("ShrinkingRingVisual");
            _ringVisual.transform.SetParent(transform, false);
            _ringVisual.transform.position = new Vector3(0f, 0.03f, 0f);
            var mf = _ringVisual.AddComponent<MeshFilter>();
            var mr = _ringVisual.AddComponent<MeshRenderer>();

            const int segs = 64;
            const float rIn = 0.94f, rOut = 1.00f;
            var verts = new Vector3[segs * 2];
            var tris = new int[segs * 6];
            for (int i = 0; i < segs; i++)
            {
                float a = i * (2f * Mathf.PI / segs);
                float c = Mathf.Cos(a), s = Mathf.Sin(a);
                verts[2 * i] = new Vector3(c * rIn, 0f, s * rIn);
                verts[2 * i + 1] = new Vector3(c * rOut, 0f, s * rOut);
                int n = (i + 1) % segs;
                int t = i * 6;
                tris[t] = 2 * i;
                tris[t + 1] = 2 * n + 1;
                tris[t + 2] = 2 * i + 1;
                tris[t + 3] = 2 * i;
                tris[t + 4] = 2 * n;
                tris[t + 5] = 2 * n + 1;
            }
            _ringMesh = new Mesh { name = "ShrinkingRingAnnulus", vertices = verts, triangles = tris };
            _ringMesh.RecalculateNormals();
            _ringMesh.RecalculateBounds();
            mf.sharedMesh = _ringMesh;

            var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Unlit/Color");
            _ringMat = new Material(shader) { name = "ShrinkingRingMat" };
            var col = new Color(1.0f, 0.22f, 0.14f, 1f);
            if (_ringMat.HasProperty("_BaseColor")) _ringMat.SetColor("_BaseColor", col);
            if (_ringMat.HasProperty("_Color")) _ringMat.SetColor("_Color", col);
            mr.sharedMaterial = _ringMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            _ringVisual.transform.localScale = new Vector3(startRadius, 1f, startRadius);
        }

        static double WrapAngle(double a)
        {
            a += Math.PI;
            a -= 2.0 * Math.PI * Math.Floor(a / (2.0 * Math.PI));
            return a - Math.PI;
        }

        /// <summary>Omnidirectional steering law exploiting rung2's full (vx, vy, wz) envelope: drives toward opponents
        /// with center-bias ringcraft inside the safe zone, backpedals/strafes inward near the shrinking edge instead of
        /// attempting suicidal forward U-turns, and respects lateral-acceleration feasibility.</summary>
        public Vector3 SteerAt(double worldX, double worldY, double yaw, double targetX, double targetY, double activeRadius)
        {
            double dist = Math.Sqrt(worldX * worldX + worldY * worldY);
            double ox = targetX - worldX;
            double oy = targetY - worldY;
            double oppDist = Math.Sqrt(ox * ox + oy * oy);
            double inX = dist > 1e-4 ? -worldX / dist : 0.0;
            double inY = dist > 1e-4 ? -worldY / dist : 0.0;

            double faceYaw = (dist > activeRadius - 0.35 || oppDist <= 0.08)
                ? Math.Atan2(-worldY, -worldX)
                : Math.Atan2(oy, ox);
            double err = WrapAngle(faceYaw - yaw);
            double wz = Math.Clamp(headingGain * err, -wzLimit, wzLimit);

            double edgeFactor = Math.Clamp((dist - (activeRadius - edgeSafetyMargin)) / 0.55, 0.0, 1.0);

            double driveX, driveY;
            if (oppDist > 0.08)
            {
                double ux = ox / oppDist;
                double uy = oy / oppDist;
                if (oppDist > 0.90)
                {
                    // Ringcraft: add tangential component of inward vector so wrestlers circle back toward center
                    double dot = inX * ux + inY * uy;
                    double px = inX - dot * ux;
                    double py = inY - dot * uy;
                    double bx = ux + 0.35 * px;
                    double by = uy + 0.35 * py;
                    double bl = Math.Sqrt(bx * bx + by * by);
                    if (bl > 1e-4) { bx /= bl; by /= bl; }
                    driveX = bx * chargeSpeed;
                    driveY = by * chargeSpeed;
                }
                else
                {
                    driveX = ux * closePushSpeed;
                    driveY = uy * closePushSpeed;
                }
            }
            else
            {
                driveX = inX * 0.5;
                driveY = inY * 0.5;
            }

            double desWx = (1.0 - edgeFactor) * driveX + edgeFactor * inX * inwardRetreatSpeed;
            double desWy = (1.0 - edgeFactor) * driveY + edgeFactor * inY * inwardRetreatSpeed;

            double c = Math.Cos(yaw);
            double s = Math.Sin(yaw);
            double vx = Math.Clamp(c * desWx + s * desWy, -maxBackSpeed, chargeSpeed);
            double vy = Math.Clamp(-s * desWx + c * desWy, -maxStrafeSpeed, maxStrafeSpeed);

            double speed = Math.Sqrt(vx * vx + vy * vy);
            if (speed > 0.25 && Math.Abs(wz) > maxLateralAccel / speed)
            {
                if (edgeFactor > 0.5)
                {
                    wz = Math.Sign(wz) * (maxLateralAccel / speed);
                }
                else
                {
                    double scale = (maxLateralAccel / Math.Abs(wz)) / speed;
                    vx *= scale;
                    vy *= scale;
                }
            }
            return new Vector3((float)vx, (float)vy, (float)wz);
        }

        unsafe (double tx, double ty) PickTarget(MujocoLib.mjData_* d, Wrestler me, double wx, double wy)
        {
            Wrestler best = null;
            double bestD2 = double.MaxValue;
            // Prefer standing opponents first, fall back to any active opponent.
            for (int pass = 0; pass < 2 && best == null; pass++)
            {
                bool allowDown = pass == 1;
                foreach (var o in wrestlers)
                {
                    if (o == me || !o.In || (!allowDown && o.down)) continue;
                    int oa = o.runner.Binding.RootQposAdr;
                    double dx = d->qpos[oa] - wx, dy = d->qpos[oa + 1] - wy;
                    double d2 = dx * dx + dy * dy;
                    if (d2 < bestD2) { bestD2 = d2; best = o; }
                }
            }
            if (best == null) return (0.0, 0.0);
            int ba = best.runner.Binding.RootQposAdr;
            double ox = d->qpos[ba], oy = d->qpos[ba + 1];
            double r = Math.Sqrt(ox * ox + oy * oy);
            if (r > 0.05) return (ox + 0.35 * (ox / r), oy + 0.35 * (oy / r));
            return (ox, oy);
        }

        void BeginAttempt(bool first)
        {
            if (!first) Attempt++;
            _rng = new System.Random(seed + Attempt);
            foreach (var w in wrestlers)
            {
                w.status = "";
                w.outAt = -1f;
                w.distFromCenter = 0f;
                w.upT = 0f;
                w.downT = 0f;
                w.down = false;
                w.place = 0;
                w.runner.command = Vector3.zero;
                w.runner.steer = null;
                w.runner.SetRecovering(false);
                if (!first) w.runner.RequestReset();
            }
            Current = Phase.Ready;
            PhaseTime = LiveTime = 0f;
            _traitsPending = true;
            if (_ringVisual != null) _ringVisual.transform.localScale = new Vector3(startRadius, 1f, startRadius);
        }

        void DrawTraits()
        {
            var tr = wrestlers[0].runner.Contract.trait_ranges;
            for (int i = 0; i < wrestlers.Count; i++)
                wrestlers[i].runner.DrawTraits(tr, _rng, randomTraits, seed * 1000 + Attempt * 16 + i);
        }

        unsafe void Bind(MujocoLib.mjModel_* m)
        {
            var bodies = AthleteBinding.NameIndex(m, (int)MujocoLib.mjtObj.mjOBJ_BODY, (int)m->nbody);
            var geoms = AthleteBinding.NameIndex(m, (int)MujocoLib.mjtObj.mjOBJ_GEOM, (int)m->ngeom);
            geoms.TryGetValue("ground", out _groundGeom);
            foreach (var w in wrestlers)
            {
                var p = w.runner.athletePrefix;
                w.pelvis = bodies[p + "pelvis"];
                w.torso = bodies[p + "torso"];
                w.feet = new[]
                {
                    geoms[p + "foot_l_geom0"], geoms[p + "toe_l_geom0"],
                    geoms[p + "foot_r_geom0"], geoms[p + "toe_r_geom0"],
                };
            }
            _bound = true;
        }

        unsafe void Go(Wrestler w)
        {
            var me = w;
            w.runner.steer = (x, y, yaw, _) =>
            {
                double wx = me.runner.laneOriginX + x;
                double wy = me.runner.laneOriginY + y;
                var (tx, ty) = PickTarget(MjScene.Instance.Data, me, wx, wy);
                return SteerAt(wx, wy, yaw, tx, ty, ActiveRadius);
            };
        }

        unsafe void Update()
        {
            if (wrestlers.Count == 0 || wrestlers.Any(w => w.runner == null || !w.runner.Initialized)) return;
            if (!MjScene.InstanceExists || MjScene.Instance.Data == null) return;
            var m = MjScene.Instance.Model;
            var d = MjScene.Instance.Data;
            if (!_bound) Bind(m);
            if (_traitsPending) { DrawTraits(); _traitsPending = false; }

            if (_ringVisual != null)
            {
                float r = ActiveRadius;
                _ringVisual.transform.localScale = new Vector3(r, 1f, r);
            }

            PhaseTime += Time.deltaTime;
            var lead = wrestlers[0].runner;
            float tick = (float)(lead.Contract.timestep * lead.Contract.decimation);

            switch (Current)
            {
                case Phase.Ready:
                    if (HoldStart) { PhaseTime = 0f; break; }
                    if (PhaseTime >= countdownSeconds)
                    {
                        Current = Phase.Live;
                        PhaseTime = 0f;
                        _liveStartTick = _prevTick = lead.ControlTick;
                        foreach (var w in wrestlers) Go(w);
                    }
                    break;

                case Phase.Live:
                    LiveTime = (lead.ControlTick - _liveStartTick) * tick;
                    float elapsed = (lead.ControlTick - _prevTick) * tick;
                    _prevTick = lead.ControlTick;
                    float radiusNow = ActiveRadius;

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

                    foreach (var w in wrestlers.Where(w => w.In))
                    {
                        int ra = w.runner.Binding.RootQposAdr;
                        double wx = d->qpos[ra];
                        double wy = d->qpos[ra + 1];
                        double wz = d->qpos[ra + 2];
                        w.distFromCenter = (float)Math.Sqrt(wx * wx + wy * wy);

                        if (LiveTime >= 0.35f)
                        {
                            bool touchedGround = w.feet.Any(hitGround.Contains);
                            if (wz < groundZ + 0.65 || touchedGround)
                            {
                                w.down = false;
                                w.runner.SetRecovering(false);
                                Out(w, "OFF");
                                continue;
                            }
                            if (w.distFromCenter > radiusNow + ringOutGraceMargin)
                            {
                                w.down = false;
                                w.runner.SetRecovering(false);
                                Out(w, "RING OUT");
                                continue;
                            }
                        }

                        if (w.down)
                        {
                            w.downT += elapsed;
                            if (w.downT >= pinSeconds)
                            {
                                w.down = false;
                                w.downT = 0f;
                                w.runner.SetRecovering(false);
                                Out(w, "PINNED");
                                continue;
                            }
                            w.upT = w.runner.Upright(d) ? w.upT + elapsed : 0f;
                            if (w.upT >= PolicyRunner.UpHoldSeconds)
                            {
                                w.down = false;
                                w.downT = 0f;
                                w.runner.SetRecovering(false);
                                Go(w);
                            }
                            continue;
                        }

                        if (LiveTime >= 0.35f)
                        {
                            double torsoTilt = Math.Acos(Math.Clamp(d->xmat[9 * w.torso + 8], -1.0, 1.0)) * 180.0 / Math.PI;
                            if (torsoTilt > 65.0 || wz < w.runner.Contract.FallPelvisZ)
                            {
                                if (recoverFromFalls && w.runner.CanRecover)
                                {
                                    w.down = true;
                                    w.upT = 0f;
                                    w.downT = 0f;
                                    Stand(w);
                                    w.runner.SetRecovering(true);
                                    continue;
                                }
                                Out(w, "FELL");
                                continue;
                            }
                        }
                    }

                    if (StillIn <= 1 || LiveTime >= EffectiveMaxSeconds) Finish();
                    break;

                case Phase.Result:
                    if (autoRestart && PhaseTime >= resultHoldSeconds) Restart();
                    break;
            }
        }

        void Out(Wrestler w, string status)
        {
            w.status = status;
            w.outAt = LiveTime;
            Stand(w);
        }

        void Stand(Wrestler w)
        {
            w.runner.steer = null;
            w.runner.command = Vector3.zero;
        }

        void Finish()
        {
            int p = 1;
            foreach (var w in wrestlers
                .OrderBy(w => w.In ? 0 : 1)
                .ThenBy(w => w.In ? w.distFromCenter : -w.outAt)
                .ThenBy(w => w.distFromCenter))
            {
                w.down = false;
                w.runner.SetRecovering(false);
                Stand(w);
                w.place = p++;
            }
            Current = Phase.Result;
            PhaseTime = 0f;
            var win = wrestlers.First(w => w.place == 1);
            Debug.Log($"[SumoRingOut] heat {Attempt} seed {seed + Attempt}: winner {win.name} ({Describe(win)}) after {LiveTime:F1} s, ring={ActiveRadius:F2} m, in={StillIn}");
        }

        public string Describe(Wrestler w) => w.In
            ? (Current == Phase.Result ? "WINNER" : $"{w.distFromCenter:0.0} m")
            : $"{w.status} {w.outAt:0.0} s";

        // IBroadcastBoard
        public BoardPhase BoardState => (BoardPhase)(int)Current;
        public int Heat => Attempt;
        public bool HoldStart { get; set; }

        public bool TryWinningMark(out double value, out bool lowerIsBetter, out string text)
        {
            lowerIsBetter = false;
            value = LiveTime;
            text = $"{LiveTime:0.0} s";
            return Current == Phase.Result && wrestlers.Count > 0;
        }

        public string SubtitleExtra => "Shrinking dohyo · last in wins";
        public string ClockLine => $"{LiveTime:0.0} s";
        public string InfoLine => $"ring {ActiveRadius:0.0} m · {StillIn} of {wrestlers.Count} in";
        public IEnumerable<(int place, string name, string result, bool bad, PolicyRunner runner)> Rows =>
            Standings.Select(w => (w.place, w.name, Describe(w), !w.In, w.runner));
        public string Banner => Current switch
        {
            Phase.Ready => Mathf.CeilToInt(countdownSeconds - PhaseTime).ToString(),
            Phase.Result => $"{wrestlers.First(x => x.place == 1).name} WINS\n{LiveTime:0.0} s",
            _ => LiveTime < 0.8f ? "FIGHT!" : "",
        };
    }
}
