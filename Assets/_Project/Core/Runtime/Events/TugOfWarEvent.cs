using System;
using System.Collections.Generic;
using System.Linq;
using Mujoco;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// 16 4v4 Tug-of-War — 8 athletes are randomly teamed 4v4 across opposing sides of a sliding center carriage
    /// with MuJoCo 4.2.0 capstan-wrapped spatial tendons (`capstan="0.22"`, `tensionref="mean"`) and `primalnoslip`
    /// foot traction. Pull the center flag past your team's line to win.
    ///   Ready (countdown) → Live → Result → auto restart (new seed)
    /// Strictly zero PhysX, zero runtime Instantiate/Destroy.
    /// </summary>
    public class TugOfWarEvent : MonoBehaviour, IBroadcastBoard, ILaneRoster
    {
        public enum Phase { Ready, Live, Result }

        [Serializable]
        public class Puller
        {
            public PolicyRunner runner;
            public string name;
            public int team;                    // 0 = Blue (West, -x), 1 = Red (East, +x)
            public float laneYBias;
            [NonSerialized] public string status = "";
            [NonSerialized] public int tendonId = -1;
            [NonSerialized] public int pelvis, torso;
            [NonSerialized] public int[] feet = Array.Empty<int>();
            [NonSerialized] public float peakTension, upT, downT, currentDist;
            [NonSerialized] public bool down;
            [NonSerialized] public int place;
            [NonSerialized] public LineRenderer ropeLine;
        }

        public List<Puller> pullers = new();

        public void DropInactiveLanes()
        {
            pullers.RemoveAll(x => x.runner == null || !x.runner.gameObject.activeInHierarchy);
            foreach (var x in pullers) x.name = LaneNames.Relabel(x.runner, x.name);
        }

        [Header("Geometry & Rules")]
        public string knotBodyName = "tug_knot";
        public string slideJointName = "tug_slide";
        public string blueCapstanName = "tug_capstan_w";
        public string redCapstanName = "tug_capstan_e";
        public float winPullX = 2.60f;
        public float capstanHalfSpan = 0.85f;
        public float ropeHeight = 0.85f;

        [Header("Steering & Timing")]
        public float basePullSpeed = 2.10f;
        public float surgeAmplitude = 0.45f;
        public float surgeHz = 0.85f;
        public float headingGain = 2.8f;
        public float wzLimit = 1.6f;
        public float maxTargetY = 0.85f;
        public const float HardMaxLiveSeconds = 26.5f;
        public float EffectiveMaxSeconds => Mathf.Min(maxSeconds, HardMaxLiveSeconds);
        public float maxSeconds = 26.5f;
        public float countdownSeconds = 3f;
        public float resultHoldSeconds = 6f;
        public bool autoRestart = true, randomTraits = true, recoverFromFalls = true;
        public int seed = 1;

        public Phase Current { get; private set; } = Phase.Ready;
        public int Attempt { get; private set; }
        public float PhaseTime { get; private set; }
        public float LiveTime { get; private set; }
        public float KnotX { get; private set; }
        public float MaxAbsKnotX { get; private set; }
        public int WinningTeam { get; private set; } = -1; // -1 none, 0 Blue, 1 Red
        public string BlueRosterText { get; private set; } = "";
        public string RedRosterText { get; private set; } = "";

        public IEnumerable<Puller> Standings => Current == Phase.Result
            ? pullers.OrderBy(p => p.place)
            : pullers
                .OrderBy(p => LeaderTeam() == p.team ? 0 : 1)
                .ThenByDescending(p => p.peakTension)
                .ThenByDescending(p => p.upT);

        System.Random _rng;
        int _liveStartTick, _prevTick;
        int _slideQposAdr = -1, _slideDofAdr = -1, _knotBodyId = -1;
        bool _traitsPending = true, _bound, _resetSlidePending;
        LineRenderer _centerRope;
        Material _centerMat, _blueMat, _redMat;

        int LeaderTeam() => WinningTeam >= 0 ? WinningTeam : (KnotX < -0.02f ? 0 : KnotX > 0.02f ? 1 : -1);

        /// <summary>Fisher-Yates permutation for randomizing 4v4 teams across seeds.</summary>
        public static int[] ShuffleIndices(int count, int shuffleSeed)
        {
            var arr = new int[count];
            for (int i = 0; i < count; i++) arr[i] = i;
            var rng = new System.Random(shuffleSeed);
            for (int i = count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (arr[i], arr[j]) = (arr[j], arr[i]);
            }
            return arr;
        }

        static double WrapAngle(double a)
        {
            a += Math.PI;
            a -= 2.0 * Math.PI * Math.Floor(a / (2.0 * Math.PI));
            return a - Math.PI;
        }

        /// <summary>Outward team pull steering: Blue (team 0) drives West (-x, yaw=PI), Red (team 1) drives East (+x, yaw=0).</summary>
        public Vector3 SteerAt(double worldX, double worldY, double yaw, int team, double targetY, float surgeFactor)
        {
            int dir = team == 0 ? -1 : 1;
            double ty = Math.Clamp(targetY, -maxTargetY, maxTargetY);
            double desiredYaw = Math.Atan2(ty - worldY, dir * 2.5);
            double err = WrapAngle(desiredYaw - yaw);
            double wz = Math.Clamp(headingGain * err, -wzLimit, wzLimit);
            double align = Math.Clamp(Math.Cos(err), 0.35, 1.0);
            double vx = basePullSpeed * Math.Clamp(surgeFactor, 0.70f, 1.35f) * align;
            return new Vector3((float)vx, 0f, (float)wz);
        }

        void Start()
        {
            RefreshTeamText();
            CreateRopeVisuals();
            BeginAttempt(first: true);
        }

        public void Restart() => BeginAttempt(first: false);

        void RefreshTeamText()
        {
            BlueRosterText = string.Join(" ", pullers.Where(p => p.team == 0).Select(p => p.name));
            RedRosterText = string.Join(" ", pullers.Where(p => p.team == 1).Select(p => p.name));
        }

        Material MakeUnlitMat(string matName, Color col)
        {
            var shader = Shader.Find("Universal Render Pipeline/Unlit")
                      ?? Shader.Find("Universal Render Pipeline/Lit")
                      ?? Shader.Find("Unlit/Color");
            var mat = new Material(shader) { name = matName };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", col);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", col);
            return mat;
        }

        LineRenderer MakeLine(string goName, Material mat, float width)
        {
            var go = new GameObject(goName);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.sharedMaterial = mat;
            lr.startWidth = width;
            lr.endWidth = width;
            lr.numCapVertices = 4;
            lr.numCornerVertices = 4;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.positionCount = 2;
            return lr;
        }

        void CreateRopeVisuals()
        {
            if (_centerRope != null) return;
            _centerMat = MakeUnlitMat("TugCenterRopeMat", new Color(0.95f, 0.84f, 0.42f, 1f));
            _blueMat = MakeUnlitMat("TugBlueRopeMat", new Color(0.20f, 0.65f, 1.00f, 1f));
            _redMat = MakeUnlitMat("TugRedRopeMat", new Color(1.00f, 0.28f, 0.22f, 1f));
            _centerRope = MakeLine("TugCenterRope", _centerMat, 0.065f);
            _centerRope.positionCount = 3;
            for (int i = 0; i < pullers.Count; i++)
            {
                var p = pullers[i];
                if (p.ropeLine == null)
                    p.ropeLine = MakeLine($"TugRope_{i}_{p.name}", p.team == 0 ? _blueMat : _redMat, 0.032f);
            }
        }

        unsafe void Bind()
        {
            if (_bound || !MjScene.InstanceExists || MjScene.Instance.Model == null) return;
            var m = MjScene.Instance.Model;
            var bodies = AthleteBinding.NameIndex(m, (int)MujocoLib.mjtObj.mjOBJ_BODY, (int)m->nbody);
            var joints = AthleteBinding.NameIndex(m, (int)MujocoLib.mjtObj.mjOBJ_JOINT, (int)m->njnt);
            var tendons = AthleteBinding.NameIndex(m, (int)MujocoLib.mjtObj.mjOBJ_TENDON, (int)m->ntendon);

            if (bodies.TryGetValue(knotBodyName, out int kb)) _knotBodyId = kb;
            if (joints.TryGetValue(slideJointName, out int jid))
            {
                _slideQposAdr = m->jnt_qposadr[jid];
                _slideDofAdr = m->jnt_dofadr[jid];
            }
            foreach (var p in pullers)
            {
                string pre = p.runner.Binding.Prefix;
                p.pelvis = bodies.TryGetValue(pre + "pelvis", out int pid) ? pid : -1;
                p.torso = bodies.TryGetValue(pre + "chest", out int cid) ? cid : (bodies.TryGetValue(pre + "torso", out int tid) ? tid : p.pelvis);
                p.feet = new[] { "foot_l", "foot_r" }
                    .Select(n => bodies.TryGetValue(pre + n, out int fid) ? fid : -1)
                    .Where(id => id >= 0).ToArray();
                p.tendonId = tendons.TryGetValue(pre + "tug_rope", out int tn) ? tn : -1;
            }
            _bound = true;
        }

        void BeginAttempt(bool first)
        {
            Attempt = first ? 1 : Attempt + 1;
            _rng = new System.Random(seed + Attempt * 97);
            Current = Phase.Ready;
            PhaseTime = 0f;
            LiveTime = 0f;
            KnotX = 0f;
            MaxAbsKnotX = 0f;
            WinningTeam = -1;
            _resetSlidePending = !first;
            _traitsPending = true;
            foreach (var p in pullers)
            {
                p.status = "";
                p.peakTension = 0f;
                p.upT = 0f;
                p.downT = 0f;
                p.down = false;
                p.place = 0;
                p.runner.SetRecovering(false);
                if (!first) p.runner.RequestReset();
                Stand(p);
            }
            RefreshTeamText();
        }

        void DrawTraits()
        {
            var tr = pullers[0].runner.Contract.trait_ranges;
            for (int i = 0; i < pullers.Count; i++)
                pullers[i].runner.DrawTraits(tr, _rng, randomTraits, seed * 1000 + Attempt * 16 + i);
        }

        unsafe void UpdateRopeVisuals(MujocoLib.mjModel_* m, MujocoLib.mjData_* d)
        {
            if (_centerRope == null || m == null || d == null) return;
            float kx = KnotX;
            _centerRope.SetPosition(0, new Vector3(kx - capstanHalfSpan, ropeHeight, 0f));
            _centerRope.SetPosition(1, new Vector3(kx, ropeHeight, 0f));
            _centerRope.SetPosition(2, new Vector3(kx + capstanHalfSpan, ropeHeight, 0f));

            int ntendon = (int)m->ntendon;
            int nbody = (int)m->nbody;
            foreach (var p in pullers)
            {
                if (p.ropeLine == null) continue;
                int tid = p.tendonId;
                if (tid >= 0 && tid < ntendon)
                {
                    int wadr = d->ten_wrapadr[tid];
                    int wnum = d->ten_wrapnum[tid];
                    if (wnum >= 2 && wadr >= 0)
                    {
                        p.ropeLine.positionCount = wnum;
                        for (int j = 0; j < wnum; j++)
                        {
                            double* wp = d->wrap_xpos + 3 * (wadr + j);
                            p.ropeLine.SetPosition(j, MjEngineTool.UnityVector3(wp));
                        }
                        continue;
                    }
                }
                if (p.torso >= 0 && p.torso < nbody)
                {
                    var chest = MjEngineTool.UnityVector3(d->xpos + 3 * p.torso);
                    float capX = p.team == 0 ? kx - capstanHalfSpan : kx + capstanHalfSpan;
                    p.ropeLine.positionCount = 3;
                    p.ropeLine.SetPosition(0, chest);
                    p.ropeLine.SetPosition(1, new Vector3(capX, ropeHeight, 0f));
                    p.ropeLine.SetPosition(2, new Vector3(kx, ropeHeight, 0f));
                }
            }
        }

        unsafe void Update()
        {
            if (pullers.Count == 0 || pullers.Any(p => p.runner == null || !p.runner.Initialized)) return;
            if (!MjScene.InstanceExists || MjScene.Instance.Model == null || MjScene.Instance.Data == null) return;
            var m = MjScene.Instance.Model;
            var d = MjScene.Instance.Data;
            if (!_bound) Bind();

            if (_resetSlidePending && _slideQposAdr >= 0)
            {
                d->qpos[_slideQposAdr] = 0.0;
                d->qvel[_slideDofAdr] = 0.0;
                d->qacc_warmstart[_slideDofAdr] = 0.0;
                MujocoLib.mj_forward(m, d);
                _resetSlidePending = false;
            }

            if (_slideQposAdr >= 0)
            {
                KnotX = (float)d->qpos[_slideQposAdr];
                float absK = Mathf.Abs(KnotX);
                if (absK > MaxAbsKnotX) MaxAbsKnotX = absK;
            }
            UpdateRopeVisuals(m, d);

            if (_traitsPending) { DrawTraits(); _traitsPending = false; }

            var lead = pullers[0].runner;
            float tick = (float)(lead.Contract.timestep * lead.Contract.decimation);
            int ntendon = (int)m->ntendon;
            int nbody = (int)m->nbody;

            PhaseTime += Time.deltaTime;
            switch (Current)
            {
                case Phase.Ready:
                    if (HoldStart) { PhaseTime = 0f; break; }
                    if (PhaseTime >= countdownSeconds)
                    {
                        Current = Phase.Live;
                        PhaseTime = 0f;
                        LiveTime = 0f;
                        _liveStartTick = _prevTick = lead.ControlTick;
                        foreach (var p in pullers) Go(p);
                    }
                    break;

                case Phase.Live:
                    LiveTime = (lead.ControlTick - _liveStartTick) * tick;
                    float elapsed = (lead.ControlTick - _prevTick) * tick;
                    _prevTick = lead.ControlTick;

                    foreach (var p in pullers)
                    {
                        if (p.tendonId >= 0 && p.tendonId < ntendon)
                        {
                            float len = (float)d->ten_length[p.tendonId];
                            float rangeHi = (float)m->tendon_range[2 * p.tendonId + 1];
                            float stretch = Mathf.Max(0f, len - rangeHi);
                            float forceEst = stretch * (float)m->tendon_stiffness[p.tendonId];
                            if (forceEst > p.peakTension) p.peakTension = forceEst;
                            p.currentDist = len;
                        }
                        if (p.down)
                        {
                            p.downT += elapsed;
                            p.upT = p.runner.Upright(d) ? p.upT + elapsed : 0f;
                            if (p.upT >= PolicyRunner.UpHoldSeconds)
                            {
                                p.down = false;
                                p.runner.SetRecovering(false);
                                Go(p);
                            }
                            continue;
                        }
                        if (p.pelvis >= 0 && p.pelvis < nbody)
                        {
                            double pz = d->xpos[3 * p.pelvis + 2];
                            double torsoTilt = p.torso >= 0 && p.torso < nbody
                                ? Math.Acos(Math.Clamp(d->xmat[9 * p.torso + 8], -1.0, 1.0)) * 180.0 / Math.PI
                                : 0.0;
                            if (LiveTime >= 0.35f && (torsoTilt > 65.0 || pz < p.runner.Contract.FallPelvisZ))
                            {
                                p.downT += elapsed;
                                if (recoverFromFalls && p.runner.CanRecover)
                                {
                                    p.down = true;
                                    p.upT = 0f;
                                    Stand(p);
                                    p.runner.SetRecovering(true);
                                    continue;
                                }
                            }
                            else
                            {
                                p.upT += elapsed;
                            }
                        }
                    }

                    if (KnotX <= -winPullX) { WinningTeam = 0; Finish(); }
                    else if (KnotX >= winPullX) { WinningTeam = 1; Finish(); }
                    else if (LiveTime >= EffectiveMaxSeconds)
                    {
                        WinningTeam = KnotX <= 0f ? 0 : 1;
                        Finish();
                    }
                    break;

                case Phase.Result:
                    if (autoRestart && PhaseTime >= resultHoldSeconds) Restart();
                    break;
            }
        }

        void Go(Puller p)
        {
            var me = p;
            me.runner.steer = (x, y, yaw, _) =>
            {
                double wx = me.runner.laneOriginX + x;
                double wy = me.runner.laneOriginY + y;
                float phase = LiveTime * surgeHz * 2f * Mathf.PI + (me.team == 0 ? 0f : Mathf.PI * 0.5f);
                float surge = 1.0f + (surgeAmplitude / Math.Max(0.1f, basePullSpeed)) * Mathf.Sin(phase);
                return SteerAt(wx, wy, yaw, me.team, me.laneYBias, surge);
            };
        }

        void Stand(Puller p)
        {
            p.runner.steer = null;
            p.runner.command = Vector3.zero;
        }

        void Finish()
        {
            foreach (var p in pullers)
            {
                p.down = false;
                p.runner.SetRecovering(false);
                p.status = p.team == WinningTeam ? "WIN" : "LOSS";
                Stand(p);
            }
            int rank = 1;
            foreach (var p in pullers
                .OrderBy(p => p.team == WinningTeam ? 0 : 1)
                .ThenByDescending(p => p.peakTension)
                .ThenByDescending(p => p.upT))
            {
                p.place = rank++;
            }
            Current = Phase.Result;
            PhaseTime = 0f;
            string winnerTeam = WinningTeam == 0 ? "BLUE" : "RED";
            Debug.Log($"[TugOfWar] heat {Attempt} seed {seed + Attempt}: {winnerTeam} WINS (knotX={KnotX:+0.00;-0.00;0.00} m, maxAbs={MaxAbsKnotX:0.00} m) after {LiveTime:F1} s | BLUE=[{BlueRosterText}] RED=[{RedRosterText}]");
        }

        public string Describe(Puller p)
        {
            string tag = p.team == 0 ? "B" : "R";
            return p.status.Length > 0 ? $"{tag} · {p.status}" : $"{tag} · {p.peakTension:0} N";
        }

        // IBroadcastBoard
        public BoardPhase BoardState => (BoardPhase)(int)Current;
        public int Heat => Attempt;
        public bool HoldStart { get; set; }

        public bool TryWinningMark(out double value, out bool lowerIsBetter, out string text)
        {
            if (Current != Phase.Result || WinningTeam < 0)
            {
                value = 0; lowerIsBetter = false; text = "";
                return false;
            }
            value = Math.Abs(KnotX);
            lowerIsBetter = false;
            text = $"{(WinningTeam == 0 ? "BLUE" : "RED")} {value:0.00} m";
            return true;
        }

        public string SubtitleExtra => "MuJoCo 4.2 Capstan · Random 4v4";
        public string ClockLine => $"{LiveTime:0.00} s";
        public string InfoLine => $"flag {KnotX:+0.00;-0.00;0.00} m  (win ±{winPullX:0.0} m)";
        public IEnumerable<(int place, string name, string result, bool bad, PolicyRunner runner)> Rows =>
            Standings.Select(p => (p.place, p.name, Describe(p), p.status == "LOSS", p.runner));
        public string Banner => Current switch
        {
            Phase.Ready => Mathf.CeilToInt(countdownSeconds - PhaseTime).ToString(),
            Phase.Result => $"{(WinningTeam == 0 ? "BLUE" : "RED")} TEAM WINS\nflag {Mathf.Abs(KnotX):0.00} m · {LiveTime:0.0} s",
            _ => LiveTime < 0.8f ? "PULL!" : "",
        };
    }
}
