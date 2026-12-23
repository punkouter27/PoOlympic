using System;
using System.Collections.Generic;
using System.Linq;
using Mujoco;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Straight-track races for 8 runners (Rung 2 brain) — mirror of Training/poolympic/events/track.py:
    ///   Dash      (8  The 30m Dash)        sprint `distance` from standstill; rank by finish time
    ///   Terminal  (19 Terminal Velocity)   open sprint of the back straight at the max trained command; rank by peak 1 s speed.
    ///                                      Lane break (track.py pack_target): past breakX the field squeezes to the
    ///                                      inside (the runner's left): each runner lines up next to the runners alongside
    ///                                      it (two MATTs 0.61 m apart), at most mergeDeg off straight — shoulder to shoulder
    ///   Inverted  (9  The Inverted Sprint)  20 m backwards (command vx &lt; 0; runners face away from the finish, the scene
    ///                                      turns the stadium 180°); pelvis more than `laneHalf` off the lane line = DQ
    ///   AllFours  (8  30m All Fours)       crawl brains (events/all_fours.py): start face down, get onto all fours during
    ///                                      the countdown, crawl 30 m; falls never eliminate (tumbles are counted), standing
    ///                                      up for more than standDqSeconds = DQ; rank by finish time, then (stuck in a
    ///                                      tangle when the clock runs out) by distance covered
    ///   Resurrection (27 The Resurrection Dash) start flat on the back (PolicyRunner.startSupine), rise and sprint 5 m:
    ///                                      the get-up brain drives from the gun; a body without one stays down (DNF);
    ///                                      falling again = down again, not out; rank by finish time
    ///   Steeplechase (13 Steeplechase Jog) 50 m at 3.5 m/s with the flight brain; scored on ground time = finish time −
    ///                                      hang time (flights: both feet off the ground ≥ minFlight, counted per physics
    ///                                      substep like track.py FootGait); rank by ground time, then finish time
    ///   Ramp      (14 The Alpine Ramp)     the flat track with gravity tilted by slopeDeg (uphill = +x); finishers hold
    ///                                      the top; rank by finish time
    /// Runners steer with the contract's lane keeping (PolicyRunner.laneKeeping). Traits are drawn per heat.
    /// Fall recovery (recoverFromFalls, = track.py `recover`; not AllFours): a runner with a get-up brain
    /// (PolicyRunner.recoverBrain) is not out when it falls — it lies still, gets up and runs on; it cannot finish
    /// while down, and its falls show in its result.
    ///   Ready (countdown) → Live → Result → auto restart (new seed)
    /// </summary>
    public class TrackRaceEvent : MonoBehaviour, IBroadcastBoard, ILaneRoster
    {
        // Values are serialized as ints in the scenes: keep them fixed. Gaps (2, 8+) are retired modes.
        public enum Mode { Dash = 0, Terminal = 1, Inverted = 3, AllFours = 4, Steeplechase = 5, Resurrection = 6, Ramp = 7, Hourglass = 8 }
        public enum Phase { Ready, Live, Result }

        [Serializable]
        public class Runner
        {
            public PolicyRunner runner;
            public string name;
            [NonSerialized] public AthleteJudge judge;
            [NonSerialized] public string status = "";
            [NonSerialized] public float finishS = -1, peakMps, x, prevX, v, y;
            [NonSerialized] public int place, tumbles, torsoId = -1;
            [NonSerialized] public float standT, lambda = 1f, halfWidth;   // halfWidth: lane break (track.py half_width)
            [NonSerialized] public bool wasOnFours;
            [NonSerialized] public FootGait gait;
            [NonSerialized] public bool down;                  // recovery: fallen, the get-up brain is driving
            [NonSerialized] public int falls;
            [NonSerialized] public float upT;
            [NonSerialized] public float scoreS = float.NaN;   // steeplechase: ground time
            [NonSerialized] public readonly Queue<float> speedWindow = new();
            public bool Racing => status.Length == 0;
        }

        public Mode mode = Mode.Dash;
        public List<Runner> runners = new();

        /// <summary>Roster scenes: drop the athletes LaneLineup switched off (list order stays lane order).</summary>
        public void DropInactiveLanes()
        {
            runners.RemoveAll(x => x.runner == null || !x.runner.gameObject.activeInHierarchy);
            foreach (var x in runners) x.name = LaneNames.Relabel(x.runner, x.name);
        }
        [Header("Rules (= track.py MODES)")]
        public float distance = 30f;
        public float commandSpeed = 3.8f;
        public float maxSeconds = 25f;
        public float laneHalf = 0.61f;
        public float countdownSeconds = 3f, resultHoldSeconds = 6f;
        [Header("Terminal lane break (= track.py BREAK_X, MERGE_DEG, PACK, PACK_X)")]
        public bool laneBreak = true;
        public float breakX = 15f, mergeDeg = 12f, pack = 0.61f / 0.64f, packX = 1.5f;
        [Header("Hourglass chokepoint (Event 5)")]
        public float hourglassCenterY = -0.61f;
        public float hourglassEntryX = 4f, hourglassThroatStartX = 12f, hourglassThroatEndX = 15f, hourglassExitX = 23f;
        public float hourglassThroatHalfY = 0.80f, hourglassLookahead = 2.5f;
        [Header("Aggressive pack brawl (Feature 4: happy to collide in races)")]
        public bool aggressivePack = true;
        public float brawlRangeX = 2.0f, brawlRangeY = 1.45f, brawlPull = 0.32f, brawlSurge = 1.05f, brawlPackScale = 0.80f;
        [Header("Steeplechase (= track.py steeple)")]
        public float minFlight = 0.02f;
        [Header("All fours (= all_fours.py)")]
        public float standDqSeconds = 1f;
        public Vector2 crawlBand = new(0.25f, 0.8f);   // pelvis height band (m) × λ
        [Header("Ramp (= track.py ramp): the flat track with gravity tilted by the slope, uphill = +x")]
        public float slopeDeg = 15f, holdGain = 1f, holdCap = 0.2f;
        public const float HardMaxLiveSeconds = 27.5f;
        [Header("Pacing & 30 s cap")]
        [Tooltip("Seconds after the first legal finisher crosses before wrapping up stragglers (keeps 16-event RUN ALL under 10 min).")]
        public float finishGraceSeconds = 8.5f;
        [Header("Fall recovery (= track.py recover)")]
        public bool recoverFromFalls = true;
        public bool autoRestart = true, randomTraits = true;
        public int seed = 1;

        public Phase Current { get; private set; } = Phase.Ready;
        public int Attempt { get; private set; }
        public float PhaseTime { get; private set; }
        public float LiveTime { get; private set; }
        public float LeaderX => runners.Count == 0 ? 0 : runners.Max(r => r.x);
        /// <summary>Feature 6: photo-finish laser plane activates when the leader is within 3.5 m of the line in a live race.</summary>
        public bool PhotoFinishActive => Current == Phase.Live && LeaderX >= EffectiveDistance - 3.5f && LeaderX <= EffectiveDistance + 0.5f;
        /// <summary>Result: by place. Live: finishers by finish time (they stop past the line), then the rest by distance.</summary>
        public IEnumerable<Runner> Standings => Current == Phase.Result ? runners.OrderBy(r => r.place)
            : runners.OrderBy(r => r.status == "FINISHED" ? 0 : 1).ThenBy(r => r.status == "FINISHED" ? r.finishS : 0f).ThenByDescending(r => r.x);

        System.Random _rng;
        int _liveStartTick, _prevTick;
        float _firstFinishAt = -1f;
        bool _traitsPending = true;
        string _sceneName = "";

        bool IsStairClimb => _sceneName.IndexOf("StairClimb", StringComparison.OrdinalIgnoreCase) >= 0;
        bool IsRubble => _sceneName.IndexOf("Rubble", StringComparison.OrdinalIgnoreCase) >= 0;
        bool IsHurdles => _sceneName.IndexOf("Hurdle", StringComparison.OrdinalIgnoreCase) >= 0;
        bool IsSandpit => _sceneName.IndexOf("Sandpit", StringComparison.OrdinalIgnoreCase) >= 0;
        bool IsRubbleOrHurdles => IsRubble || IsHurdles;

        public float EffectiveMaxSeconds => IsStairClimb ? HardMaxLiveSeconds : Mathf.Min(maxSeconds, HardMaxLiveSeconds);
        public float EffectiveDistance =>
            mode == Mode.AllFours ? Mathf.Min(distance, 15f)
          : mode == Mode.Terminal ? Mathf.Min(distance, 55f)
          : mode == Mode.Hourglass ? Mathf.Min(distance, 26f)
          : IsStairClimb ? Mathf.Min(distance, 8.0f)
          : IsRubble ? Mathf.Min(distance, 18f)
          : IsHurdles ? Mathf.Min(distance, 20f)
          : IsSandpit ? Mathf.Min(distance, 18f)
          : distance;
        float EffectiveCommandSpeed =>
            IsStairClimb ? Mathf.Min(commandSpeed, 1.65f)
          : IsRubbleOrHurdles ? Mathf.Min(commandSpeed, 2.60f)
          : commandSpeed;

        public static (float distance, float speed, float maxS) Defaults(Mode m) => m switch
        {
            Mode.Dash => (30f, 3.8f, 25f),
            Mode.Terminal => (55f, 4.0f, 27.5f),
            Mode.Inverted => (20f, -1.5f, 27.5f),
            Mode.AllFours => (15f, 1.2f, 27.5f),
            Mode.Steeplechase => (50f, 3.5f, 27.5f),
            Mode.Resurrection => (5f, 3.8f, 20f),
            Mode.Ramp => (9f, 0.6f, 27.5f),
            Mode.Hourglass => (30f, 3.4f, 27.5f),
            _ => (30f, 3.0f, 25f),
        };

        void Start() => BeginAttempt(first: true);
        public void Restart() => BeginAttempt(first: false);

        void BeginAttempt(bool first)
        {
            _sceneName = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            if (!first) Attempt++;
            _rng = new System.Random(seed + Attempt);
            foreach (var r in runners)
            {
                r.status = ""; r.finishS = -1; r.peakMps = 0; r.place = 0;
                r.x = r.prevX = r.v = r.y = 0;
                r.tumbles = 0; r.standT = 0; r.wasOnFours = false;
                r.down = false; r.falls = 0; r.upT = 0;
                r.runner.SetRecovering(false);
                r.runner.lieStill = mode == Mode.Resurrection;
                r.gait?.Clear(); r.scoreS = float.NaN;
                r.speedWindow.Clear();
                r.runner.command = Vector3.zero;
                r.runner.laneKeeping = false;
                r.runner.steer = null;
                if (!first) r.runner.RequestReset();
            }
            Current = Phase.Ready;
            PhaseTime = LiveTime = 0;
            _firstFinishAt = -1f;
            _traitsPending = true;
        }

        void DrawTraits()
        {
            var tr = runners[0].runner.Contract.trait_ranges;
            for (int i = 0; i < runners.Count; i++)
                runners[i].runner.DrawTraits(tr, _rng, randomTraits, seed * 1000 + Attempt * 16 + i);
        }

        unsafe void Update()
        {
            if (runners.Count == 0 || runners.Any(r => r.runner == null || !r.runner.Initialized)) return;
            if (!MjScene.InstanceExists || MjScene.Instance.Data == null) return;
            var m = MjScene.Instance.Model;
            var d = MjScene.Instance.Data;
            foreach (var r in runners)
            {
                r.judge ??= new AthleteJudge(m, r.runner, "ground");
                if (mode == Mode.Steeplechase && r.gait == null) r.gait = new FootGait(m, r.runner.athletePrefix, minFlight);
                if (r.torsoId < 0)
                {
                    r.torsoId = ModelFingerprint.Id(m, (int)MujocoLib.mjtObj.mjOBJ_BODY, r.runner.athletePrefix + "torso");
                    double k = r.runner.Contract.SpeedScale;
                    r.lambda = (float)(k * k);
                    r.halfWidth = HalfWidth(r);     // first frame: still in the contract's default pose, as track.py measures it
                }
            }
            if (_traitsPending) { DrawTraits(); _traitsPending = false; }
            if (mode == Mode.Ramp)
            {
                double a = slopeDeg * Math.PI / 180.0;
                m->opt.gravity[0] = -9.81 * Math.Sin(a); m->opt.gravity[1] = 0; m->opt.gravity[2] = -9.81 * Math.Cos(a);
            }
            if (mode == Mode.Steeplechase && !_stepHooked) { MjScene.Instance.postUpdateEvent += OnPostStep; _stepHooked = true; }
            PhaseTime += Time.deltaTime;
            var lead = runners[0].runner;
            float tick = (float)(lead.Contract.timestep * lead.Contract.decimation);
            float sign = commandSpeed < 0f ? -1f : 1f;   // progress is measured along the race direction
            foreach (var r in runners)
            {
                int ra = r.runner.Binding.RootQposAdr, da = r.runner.Binding.RootDofAdr;
                double theta = r.runner.startYawDeg * Math.PI / 180.0;
                double cx = Math.Cos(theta), sy = Math.Sin(theta);
                double dx = d->qpos[ra] - r.runner.laneOriginX;
                double dy = d->qpos[ra + 1] - r.runner.laneOriginY;
                r.prevX = r.x;
                r.x = sign * (float)(dx * cx + dy * sy);
                r.v = sign * (float)(d->qvel[da] * cx + d->qvel[da + 1] * sy);
                r.y = (float)(-dx * sy + dy * cx);
            }
            // ramp: finishers hold the top (standing still, a slope brain creeps back down the ramp)
            if (mode == Mode.Ramp && Current != Phase.Ready)
                foreach (var r in runners.Where(r => r.status == "FINISHED"))
                    r.runner.command = new Vector3(Mathf.Clamp((EffectiveDistance - r.x) * holdGain, -holdCap, holdCap), 0f, 0f);
            switch (Current)
            {
                case Phase.Ready:
                    // ramp: a standing slope brain creeps downhill (0.6-0.9 m in a 3 s countdown): walk back to the start
                    // spot at holdGain /s, at most holdCap m/s (= march.py hold_command); the race clock starts at GO
                    if (mode == Mode.Ramp)
                        foreach (var r in runners) r.runner.command = new Vector3(Mathf.Clamp(-r.x * holdGain, -holdCap, holdCap), 0f, 0f);
                    if (HoldStart) { PhaseTime = 0; break; }   // betting window (BroadcastHud)
                    if (PhaseTime >= countdownSeconds)
                    {
                        Current = Phase.Live;
                        PhaseTime = 0;
                        _liveStartTick = _prevTick = lead.ControlTick;
                        foreach (var r in runners)
                        {
                            if (mode != Mode.Resurrection) { Go(r); continue; }
                            if (!r.runner.CanRecover) { r.status = "DNF"; continue; }      // no get-up brain: lies there
                            r.runner.lieStill = false;
                            r.down = true; r.upT = 0f;
                            r.runner.SetRecovering(true, skipRelax: true);
                        }
                    }
                    break;
                case Phase.Live:
                    LiveTime = (lead.ControlTick - _liveStartTick) * tick;
                    float elapsed = (lead.ControlTick - _prevTick) * tick;     // control time since the last frame
                    _prevTick = lead.ControlTick;
                    foreach (var r in runners.Where(r => r.Racing))
                    {
                        r.speedWindow.Enqueue(r.v);
                        while (r.speedWindow.Count > Mathf.RoundToInt(1f / Mathf.Max(Time.deltaTime, 1e-3f))) r.speedWindow.Dequeue();
                        r.peakMps = Mathf.Max(r.peakMps, r.speedWindow.Average());
                        if (mode == Mode.AllFours)
                        {
                            int ra = r.runner.Binding.RootQposAdr;
                            float z = (float)d->qpos[ra + 2];
                            float tilt = Mathf.Rad2Deg * Mathf.Acos(Mathf.Clamp((float)d->xmat[9 * r.torsoId + 8], -1f, 1f));
                            bool on4 = z > crawlBand.x * r.lambda && z < crawlBand.y * r.lambda && tilt > 50f;
                            if (r.wasOnFours && z < crawlBand.x * r.lambda) r.tumbles++;
                            r.wasOnFours = on4;
                            r.standT = z > crawlBand.y * r.lambda && tilt < 40f ? r.standT + elapsed : 0f;
                            if (r.standT > standDqSeconds) { Out(r, "DQ"); continue; }
                            if (r.x >= EffectiveDistance) { r.status = "FINISHED"; r.finishS = SubstepFinishTime(r, elapsed, tick); if (_firstFinishAt < 0f) _firstFinishAt = LiveTime; Stand(r); }
                            continue;
                        }
                        if (r.down)
                        {
                            r.upT = r.runner.Upright(d) ? r.upT + elapsed : 0f;
                            if (r.upT >= PolicyRunner.UpHoldSeconds) { r.down = false; r.runner.SetRecovering(false); Go(r); }
                            continue;
                        }
                        var why = r.judge.Eliminated(m, d);
                        if (why == "FELL")
                        {
                            if (recoverFromFalls && r.runner.CanRecover)
                            {
                                r.down = true; r.upT = 0f; r.falls++;
                                Stand(r);
                                r.runner.SetRecovering(true);
                                continue;
                            }
                            Out(r, "FELL"); continue;
                        }
                        if (mode == Mode.Inverted && Mathf.Abs(r.y) > Mathf.Max(laneHalf, 0.88f)) { Out(r, "DQ"); continue; }
                        if (r.x >= EffectiveDistance) { r.status = "FINISHED"; r.finishS = SubstepFinishTime(r, elapsed, tick); if (_firstFinishAt < 0f) _firstFinishAt = LiveTime; Stand(r); }
                    }
                    bool graceDone = _firstFinishAt >= 0f && LiveTime - _firstFinishAt >= finishGraceSeconds;
                    if (runners.All(r => !r.Racing) || LiveTime >= EffectiveMaxSeconds || graceDone) Finish();
                    break;
                case Phase.Result:
                    if (autoRestart && PhaseTime >= resultHoldSeconds) Restart();
                    break;
            }
        }

        bool _stepHooked;

        /// <summary>Steeplechase: foot contacts after every mj_step (track.py FootGait.step), racing runners only.</summary>
        unsafe void OnPostStep(object sender, MjStepArgs e)
        {
            if (Current != Phase.Live) return;
            foreach (var r in runners)
                if (r.Racing && r.gait != null) r.gait.Step(e.data);
        }

        void OnDestroy()
        {
            if (_stepHooked && MjScene.InstanceExists) MjScene.Instance.postUpdateEvent -= OnPostStep;
        }

        // IStandingsBoard / IBroadcastBoard (BroadcastHud)
        public BoardPhase BoardState => (BoardPhase)(int)Current;
        public int Heat => Attempt;
        public bool HoldStart { get; set; }
        public string SubtitleExtra => mode switch
        {
            Mode.Terminal => $"{EffectiveDistance:0.##} m · peak 1 s speed",
            Mode.Inverted => $"{EffectiveDistance:0} m backwards",
            Mode.AllFours => $"{EffectiveDistance:0} m on hands and feet",
            Mode.Steeplechase => $"{EffectiveDistance:0} m · ground time = finish − air",
            Mode.Resurrection => $"get up, sprint {EffectiveDistance:0} m",
            Mode.Ramp => $"{EffectiveDistance:0} m up a {slopeDeg:0}° ramp",
            Mode.Hourglass => $"{EffectiveDistance:0} m · {hourglassThroatHalfY * 2f:0.0} m chokepoint",
            _ => $"{EffectiveDistance:0} m",
        };
        public string ClockLine => $"{LiveTime:0.00} s";
        public string InfoLine => $"leader {LeaderX:0.0} / {EffectiveDistance:0.#} m";
        public IEnumerable<(int place, string name, string result, bool bad, PolicyRunner runner)> Rows =>
            Standings.Select(x => (x.place, x.name,
                Current == Phase.Result || !x.Racing ? Describe(x)
                    : x.down ? "DOWN · getting up"
                    : mode == Mode.Steeplechase ? $"{x.x:0.0} m · air {x.gait?.Hang ?? 0:0.0} s" : $"{x.x:0.0} m · {x.v:0.0} m/s",
                x.status is "DQ" or "FELL", x.runner));
        public string Banner => Current switch
        {
            Phase.Ready => Mathf.CeilToInt(countdownSeconds - PhaseTime).ToString(),
            // a heat nobody completed has no winner (place 1 is then just the first lane)
            Phase.Result => TryWinningMark(out _, out _, out _) ? $"{runners.First(x => x.place == 1).name} WINS\n{Describe(runners.First(x => x.place == 1))}" : "NO FINISHER",
            _ => LiveTime < 0.8f ? "GO!" : "",
        };
        public bool TryWinningMark(out double value, out bool lowerIsBetter, out string text)
        {
            var w = runners.FirstOrDefault(r => r.place == 1);
            value = 0; text = ""; lowerIsBetter = mode != Mode.Terminal;
            if (Current != Phase.Result || w == null) return false;
            switch (mode)
            {
                case Mode.Terminal: if (w.status == "FELL") return false; value = w.peakMps; text = $"{w.peakMps:0.00} m/s"; return true;
                case Mode.Steeplechase: if (w.status != "FINISHED") return false; value = w.scoreS; text = $"{w.scoreS:0.00} s ground"; return true;
                default: if (w.status != "FINISHED") return false; value = w.finishS; text = $"{w.finishS:0.00} s"; return true;
            }
        }

        /// <summary>Feature 6: Substep photo-finish interpolation across the crossing frame for millisecond precision.</summary>
        float SubstepFinishTime(Runner r, float elapsed, float tick)
        {
            float dt = Mathf.Max(elapsed, tick);
            float dx = r.x - r.prevX;
            float alpha = dx > 1e-4f ? Mathf.Clamp01((EffectiveDistance - r.prevX) / dx) : 1f;
            return Mathf.Max(0f, LiveTime - dt * (1f - alpha));
        }

        void Out(Runner r, string status) { r.status = status; Stand(r); }
        /// <summary>Race command + steering (the start, and a fallen runner back on its feet).</summary>
        void Go(Runner r)
        {
            float vx0 = EffectiveCommandSpeed;
            r.runner.command = new Vector3(vx0, 0f, 0f);
            if (mode == Mode.Hourglass)
            {
                r.runner.laneKeeping = false;
                r.runner.steer = (x, y, yaw, c) => HourglassSteer(r, x, yaw, new Vector3(vx0, c.y, c.z));
                return;
            }
            r.runner.laneKeeping = true;
            // PolicyRunner writes the steer result back into `command` every control tick, so each steer must start from
            // the race speed, not from its own last output: the brawl surge (×brawlSurge) otherwise compounds tick after
            // tick up to the 4 m/s cap. That sent the Alpine Ramp field (0.6 m/s event) up a 15° slope at 4 m/s, where every
            // slope brain slid backwards and DNF'd (2026-12-07). Lane keeping's yaw (c.z) is kept.
            // #1 Enable break-to-inside pack merge on forward upright flat races (exclude AllFours so crawlers keep CrawlSteerYawRate)
            bool useBreak = mode != Mode.Inverted && mode != Mode.Ramp && mode != Mode.AllFours && !IsStairClimb && !IsRubbleOrHurdles && (laneBreak || CrowdContact.Aggression > 1.2f);
            if (useBreak)
                r.runner.steer = (x, y, yaw, c) => BreakSteer(r, x, yaw, new Vector3(vx0, c.y, c.z));
            else if (aggressivePack && !IsStairClimb && mode != Mode.AllFours)
                r.runner.steer = (x, y, yaw, c) => BrawlSteer(r, x, yaw, new Vector3(vx0, c.y, c.z));
        }
        void Stand(Runner r) { r.runner.command = Vector3.zero; r.runner.laneKeeping = false; r.runner.steer = null; }

        /// <summary>Half the width of a standing athlete: its widest collider (the forearms) from the pelvis line
        /// (= track.py half_width).</summary>
        unsafe float HalfWidth(Runner r)
        {
            var m = MjScene.Instance.Model;
            var d = MjScene.Instance.Data;
            int pelvis = AthleteBinding.NameIndex(m, (int)MujocoLib.mjtObj.mjOBJ_BODY, (int)m->nbody)[r.runner.Binding.Prefix + "pelvis"];
            double y0 = d->qpos[r.runner.Binding.RootQposAdr + 1], w = 0;
            for (int g = 0; g < (int)m->ngeom; g++)
            {
                if (m->body_rootid[m->geom_bodyid[g]] != pelvis) continue;
                double size = m->geom_size[3 * g + (m->geom_type[g] == (int)MujocoLib.mjtGeom.mjGEOM_BOX ? 1 : 0)];
                w = Math.Max(w, Math.Abs(d->geom_xpos[3 * g + 1] - y0) + size);
            }
            return (float)w;
        }

        /// <summary>Terminal lane break (PolicyRunner.steer, every control tick after lane keeping): past breakX, steer for
        /// the pack line (track.py pack_target) through the contract law with the offset capped at mergeDeg (track.py
        /// merge_offset). Pack rule: the runner lines up outside every racing runner of a lower lane (the inside) that is
        /// within packX of it along the track, pack × their half-widths apart — the field closes up shoulder to shoulder
        /// with whoever is alongside (`runners` is in lane order). x = progress from this runner's lane origin.</summary>
        unsafe Vector3 BreakSteer(Runner me, double x, double yaw, Vector3 cmd)
        {
            double effBreak = mode == Mode.Terminal ? breakX : IsRubbleOrHurdles ? Math.Min(breakX, 8.0) : Math.Min(breakX, 4.0);
            if (x < effBreak) return aggressivePack ? BrawlSteer(me, x, yaw, cmd) : cmd;
            var d = MjScene.Instance.Data;
            double myY = d->qpos[me.runner.Binding.RootQposAdr + 1];
            double target = runners[0].runner.laneOriginY;
            Runner prev = null;
            float leaderX = (float)x;
            float effPack = aggressivePack ? pack * Mathf.Pow(brawlPackScale, CrowdContact.Aggression) : pack;
            bool contactNear = false;
            double draftOff = 0.0;
            foreach (var o in runners)
            {
                double ox = d->qpos[o.runner.Binding.RootQposAdr] - o.runner.laneOriginX;
                if (o.Racing && ox > leaderX) leaderX = (float)ox;
                bool alongside = o.Racing && !o.down && Math.Abs(ox - x) < packX;
                if (o != me && o.Racing && !o.down)
                    draftOff += CrowdContact.DraftAndCutOffOffset(x, myY, ox, d->qpos[o.runner.Binding.RootQposAdr + 1], CrowdContact.Aggression);
                if (o != me && !alongside) continue;
                if (o != me && Math.Abs(ox - x) < brawlRangeX) contactNear = true;
                if (prev != null) target -= effPack * (prev.halfWidth + o.halfWidth);
                prev = o;
                if (o == me) break;
            }
            // #2 Funnel + #5/#6 Draft/Cut-off + #18 Center gate + #16 Slick patch + #19 Outer bumper
            // Anchor funnel & center pulls to actual track center Y so lanes centered off y=0 aren't pulled sideways.
            double firstLaneY = runners[0].runner.laneOriginY;
            double lastLaneY = runners[runners.Count - 1].runner.laneOriginY;
            double trackCenterY = 0.5 * (firstLaneY + lastLaneY);
            double minLaneY = Math.Min(firstLaneY, lastLaneY);
            double maxLaneY = Math.Max(firstLaneY, lastLaneY);
            target = CrowdContact.FunnelTargetY(target - trackCenterY, x) + trackCenterY
                   + Math.Clamp(draftOff, -0.5, 0.5)
                   + CrowdContact.CenterBonusGatePull(x, myY - trackCenterY)
                   + 0.35 * CrowdContact.SlickPatchSkid(x, myY, cmd.x, GameSettings.Weather == WeatherPreset.Rain)
                   + CrowdContact.OuterBumperNudge(myY, minLaneY - 0.8, maxLaneY + 0.8);
            float speedCap = mode == Mode.AllFours ? Mathf.Max(commandSpeed * 1.25f, 1.5f)
                           : mode == Mode.Ramp ? Mathf.Max(commandSpeed * 1.12f, 0.72f)
                           : IsRubbleOrHurdles ? Mathf.Min(commandSpeed * 1.05f, 3.6f)
                           : 4.0f;
            if (cmd.x > 0f)
                cmd.x = Mathf.Min(speedCap, CrowdContact.RubberBandSpeed(cmd.x, (float)x, leaderX, CrowdContact.Aggression));
            if (aggressivePack && contactNear) cmd.x = Mathf.Min(speedCap, cmd.x * brawlSurge);
            double cap = Math.Tan(mergeDeg * Math.PI / 180.0) / me.runner.Contract.steering.lane_gain;
            double off = Math.Clamp(myY - target, -cap, cap);
            if (mode != Mode.Inverted && cmd.x > 0f)
            {
                double desiredYaw = Math.Atan(-me.runner.Contract.steering.lane_gain * off);
                double err = desiredYaw - yaw + Math.PI;
                err = err - 2.0 * Math.PI * Math.Floor(err / (2.0 * Math.PI)) - Math.PI;
                if (Math.Abs(err) > Math.PI / 3.0)
                    cmd.x *= (float)Math.Clamp(Math.Cos(err) * 2.0, 0.0, 1.0);
            }
            cmd.z = (float)me.runner.Contract.SteerYawRateFromYaw(yaw, off, cmd.x);
            return cmd;
        }

        /// <summary>Event 5 Hourglass Chokepoint: desired world-Y racing line for `laneOriginY` at progress `x`,
        /// smoothly converging all 8 lanes into the narrow throat around `hourglassCenterY` and fanning back out.</summary>
        public double HourglassTargetY(double laneOriginY, double x)
        {
            double rel = laneOriginY - hourglassCenterY;
            double target;
            if (x < hourglassThroatStartX)
            {
                double u = Math.Clamp((x - 1.0) / Math.Max(0.5, hourglassThroatStartX - 1.8), 0.0, 1.0);
                double ease = 0.5 - 0.5 * Math.Cos(Math.PI * u);
                double factor = 1.0 - 0.94 * ease;
                target = hourglassCenterY + rel * factor;
            }
            else if (x <= hourglassThroatEndX)
            {
                target = hourglassCenterY + Math.Clamp(rel * 0.06, -0.26, 0.26);
            }
            else
            {
                double u = Math.Clamp((x - hourglassThroatEndX) / Math.Max(0.5, hourglassExitX - hourglassThroatEndX), 0.0, 1.0);
                double ease = 0.5 - 0.5 * Math.Cos(Math.PI * u);
                target = hourglassCenterY + rel * (0.05 + 0.50 * ease);
            }

            if (x >= hourglassEntryX && x <= hourglassExitX)
            {
                double entryHalf = 5.10;
                double wallHalfY;
                if (x < hourglassThroatStartX)
                {
                    double t = (x - hourglassEntryX) / Math.Max(0.1, hourglassThroatStartX - hourglassEntryX);
                    wallHalfY = entryHalf + (hourglassThroatHalfY - entryHalf) * t;
                }
                else if (x <= hourglassThroatEndX)
                {
                    wallHalfY = hourglassThroatHalfY;
                }
                else
                {
                    double t = (x - hourglassThroatEndX) / Math.Max(0.1, hourglassExitX - hourglassThroatEndX);
                    wallHalfY = hourglassThroatHalfY + (entryHalf - hourglassThroatHalfY) * t;
                }
                double maxRel = Math.Max(0.20, wallHalfY - 0.34);
                target = hourglassCenterY + Math.Clamp(target - hourglassCenterY, -maxRel, maxRel);
            }
            return target;
        }

        /// <summary>Pure helper (unit-tested in SpectacleTests): steers an athlete toward the hourglass chokepoint,
        /// optionally nudging toward a nearby rival inside the throat corridor while staying clear of the walls.</summary>
        public Vector3 HourglassCommand(double x, double myY, double laneOriginY, double yaw, float baseVx, Contract contract,
                                        float leaderX, double rivalY = double.NaN)
        {
            double aimX = Math.Min(EffectiveDistance, x + hourglassLookahead);
            double aimY = HourglassTargetY(laneOriginY, aimX);
            if (!double.IsNaN(rivalY) && x >= hourglassEntryX && x <= hourglassThroatEndX + 2.0)
            {
                double bias = Math.Sign(rivalY - myY) * Math.Min(0.18 * CrowdContact.Aggression, 0.25);
                aimY += bias;
                if (aimX >= hourglassThroatStartX - 1.5 && aimX <= hourglassThroatEndX + 0.5)
                {
                    double maxRel = Math.Max(0.14, hourglassThroatHalfY - 0.28);
                    aimY = hourglassCenterY + Math.Clamp(aimY - hourglassCenterY, -maxRel, maxRel);
                }
            }
            double desiredYaw = Math.Clamp(Math.Atan2(aimY - myY, Math.Max(0.4, aimX - x)), -42.0 * Math.PI / 180.0, 42.0 * Math.PI / 180.0);
            double err = desiredYaw - yaw + Math.PI;
            err = err - 2.0 * Math.PI * Math.Floor(err / (2.0 * Math.PI)) - Math.PI;
            double wz = Math.Clamp(contract.steering.heading_gain * err, -contract.steering.wz_limit, contract.steering.wz_limit);
            float vx = baseVx;
            if (x < hourglassThroatStartX && vx > 0f)
                vx = Mathf.Min(3.8f, CrowdContact.RubberBandSpeed(vx, (float)x, leaderX, CrowdContact.Aggression));
            if (x >= hourglassThroatStartX - 1.5 && x <= hourglassThroatEndX)
                vx = Mathf.Min(vx, 3.0f);
            double align = Math.Abs(err) <= Math.PI / 3.0
                ? Math.Clamp(1.0 - 0.25 * Math.Abs(err), 0.72, 1.0)
                : Math.Clamp(Math.Cos(err) * 1.44, 0.0, 0.72);
            vx *= (float)align;
            return new Vector3(vx, 0f, (float)wz);
        }

        unsafe Vector3 HourglassSteer(Runner me, double x, double yaw, Vector3 cmd)
        {
            var d = MjScene.Instance.Data;
            double myY = d->qpos[me.runner.Binding.RootQposAdr + 1];
            float leaderX = (float)x;
            double bestDist = double.MaxValue;
            double rivalY = double.NaN;
            foreach (var o in runners)
            {
                if (!o.Racing || o.down) continue;
                int ra = o.runner.Binding.RootQposAdr;
                double ox = d->qpos[ra] - o.runner.laneOriginX;
                if (ox > leaderX) leaderX = (float)ox;
                if (o == me) continue;
                double dx = ox - x;
                double oy = d->qpos[ra + 1];
                double dy = oy - myY;
                if (Math.Abs(dx) < 2.2 && Math.Abs(dy) < 1.8)
                {
                    double dist = dx * dx + dy * dy;
                    if (dist < bestDist) { bestDist = dist; rivalY = oy; }
                }
            }
            return HourglassCommand(x, myY, me.runner.laneOriginY, yaw, cmd.x, me.runner.Contract, leaderX, rivalY);
        }

        /// <summary>The brawl lean scaled by <see cref="CrowdContact.Aggression"/>, capped just under half a lane (0.6 m): two
        /// neighbours leaning into each other meet on the lane line, shoulder to shoulder.</summary>
        public double BrawlPull => Math.Min(brawlPull * CrowdContact.Aggression, 0.6);

        /// <summary>Feature 4: Aggressive pack steering — runners seek shoulder-to-shoulder contact with nearby rivals,
        /// leaning toward the closest neighbour's lateral line and surging forward speed to rub shoulders.</summary>
        unsafe Vector3 BrawlSteer(Runner me, double x, double yaw, Vector3 cmd)
        {
            if (!aggressivePack) return cmd;
            var d = MjScene.Instance.Data;
            double myY = d->qpos[me.runner.Binding.RootQposAdr + 1];
            double bestDy = double.MaxValue;
            double rivalY = myY;
            foreach (var o in runners)
            {
                if (o == me || !o.Racing || o.down) continue;
                int ra = o.runner.Binding.RootQposAdr;
                double dx = d->qpos[ra] - o.runner.laneOriginX - x;
                double oy = d->qpos[ra + 1];
                double dy = Math.Abs(oy - myY);
                if (Math.Abs(dx) < brawlRangeX * CrowdContact.Aggression && dy < brawlRangeY * CrowdContact.Aggression && dy < bestDy)
                {
                    bestDy = dy;
                    rivalY = oy;
                }
            }
            if (bestDy == double.MaxValue) return cmd;
            double rivalBonus = CrowdContact.RivalryPullBonus(Odds.BodyOf(me.runner), null);
            double lean = Math.Min(0.6, BrawlPull + rivalBonus);
            if (mode == Mode.Inverted) lean = Math.Min(0.24, BrawlPull * 0.40);
            else if (IsStairClimb) lean = Math.Min(0.08, BrawlPull * 0.20);
            else if (IsRubbleOrHurdles) lean = Math.Min(0.22, BrawlPull * 0.40);
            var outCmd = BrawlCommand(myY, me.runner.laneOriginY, rivalY, yaw, cmd.x, me.runner.Contract, lean);
            if (mode == Mode.Ramp)
                outCmd.x = Mathf.Min(outCmd.x, Mathf.Max(commandSpeed * 1.12f, 0.72f));
            else if (IsStairClimb)
                outCmd.x = Mathf.Min(outCmd.x, EffectiveCommandSpeed * 1.04f);
            if (mode != Mode.Inverted && outCmd.x > 0f)
            {
                double pull = Math.Sign(rivalY - myY) * lean;
                double off = myY - (me.runner.laneOriginY + pull);
                double desiredYaw = Math.Atan(-me.runner.Contract.steering.lane_gain * off);
                double err = desiredYaw - yaw + Math.PI;
                err = err - 2.0 * Math.PI * Math.Floor(err / (2.0 * Math.PI)) - Math.PI;
                if (Math.Abs(err) > Math.PI / 3.0)
                    outCmd.x *= (float)Math.Clamp(Math.Cos(err) * 2.0, 0.0, 1.0);
            }
            return outCmd;
        }

        /// <summary>Pure helper (unit-tested in SpectacleTests): leans the target line toward a rival at `rivalY` and surges.</summary>
        public Vector3 BrawlCommand(double myY, double laneOriginY, double rivalY, double yaw, float baseVx, Contract contract,
                                    double? lean = null)
        {
            double pull = Math.Sign(rivalY - myY) * (lean ?? brawlPull);
            double targetY = laneOriginY + pull;
            float vx = baseVx > 0f ? Mathf.Min(4.0f, baseVx * brawlSurge) : baseVx;
            float wz = (float)contract.SteerYawRateFromYaw(yaw, myY - targetY, vx);
            return new Vector3(vx, 0f, wz);
        }

        void Finish()
        {
            foreach (var r in runners.Where(r => r.Racing)) { r.status = "DNF"; Stand(r); }
            if (mode == Mode.Steeplechase)
                foreach (var r in runners.Where(r => r.status == "FINISHED")) r.scoreS = r.finishS - (float)r.gait.Hang;
            IEnumerable<Runner> order = mode switch
            {
                Mode.AllFours => runners.OrderBy(r => r.status == "FINISHED" ? 0 : r.status == "DNF" ? 1 : 2).ThenBy(r => r.finishS)
                                        .ThenByDescending(r => r.status == "DNF" ? Mathf.Min(r.x, EffectiveDistance) : 0f),
                Mode.Steeplechase => runners.OrderBy(r => r.status == "FINISHED" ? 0 : 1).ThenBy(r => r.status == "FINISHED" ? r.scoreS : 0f).ThenBy(r => r.finishS),
                Mode.Terminal => runners.OrderBy(r => r.status == "FELL" ? 1 : 0).ThenByDescending(r => r.peakMps),
                // Dash, Inverted, Resurrection, Ramp: finishers by time, then the rest by how far they got (a heat nobody
                // finished was ranked by lane number: lane 1 took the points and the rating), a DQ after a DNF
                _ => runners.OrderBy(r => r.status == "FINISHED" ? 0 : r.status == "DQ" ? 2 : 1)
                            .ThenBy(r => r.status == "FINISHED" ? r.finishS : 0f)
                            .ThenByDescending(r => r.status == "FINISHED" ? 0f : Mathf.Min(r.x, EffectiveDistance)),
            };
            int p = 1;
            foreach (var r in order) r.place = p++;
            Current = Phase.Result;
            PhaseTime = 0;
            var w = runners.First(r => r.place == 1);
            Debug.Log($"[TrackRace] {mode} heat {Attempt} seed {seed + Attempt}: " +
                      (TryWinningMark(out _, out _, out _) ? "winner" : "no finisher, first") + $" {w.name} ({Describe(w)}) after {LiveTime:F1} s");
        }

        public string Describe(Runner r) => Mark(r) + (r.falls == 0 ? "" : r.down ? " · still down" : r.falls == 1 ? " · got up" : $" · got up ×{r.falls}");

        string Mark(Runner r) => mode switch
        {
            Mode.Inverted => r.status == "FINISHED" ? $"{r.finishS:0.00} s" : r.status == "DQ" ? "DQ (left lane)" : r.status,
            Mode.AllFours => (r.status == "FINISHED" ? $"{r.finishS:0.00} s" : r.status == "DQ" ? "DQ (stood up)"
                              : r.status == "DNF" ? $"DNF · {Mathf.Min(r.x, EffectiveDistance):0.0} m" : r.status)
                             + (r.tumbles > 0 ? $" · {r.tumbles} tumble" + (r.tumbles > 1 ? "s" : "") : ""),
            Mode.Terminal => $"{r.peakMps:0.00} m/s" + (r.status == "FELL" ? " FELL" : ""),
            Mode.Steeplechase => r.status == "FINISHED"
                ? (float.IsNaN(r.scoreS) ? $"{r.finishS:0.00} s" : $"{r.scoreS:0.00} s ground") + $" · air {r.gait.Hang:0.0} s"
                : r.status == "" ? $"air {r.gait?.Hang ?? 0:0.0} s · {r.gait?.Flights ?? 0} flights" : r.status,
            _ => r.status == "FINISHED" ? $"{r.finishS:0.00} s" : r.status,   // Dash, Resurrection, Ramp
        };
    }

    /// <summary>Steeplechase flights of one athlete (= track.py FootGait): after every mj_step, is any foot/toe geom of
    /// the athlete touching the ground? Both feet off for ≥ minFlight = one flight (contact chatter ignored).</summary>
    public sealed unsafe class FootGait
    {
        readonly int _ground;
        readonly int[] _feet;
        readonly int _minSubsteps;
        readonly double _dt;
        int _air;
        public int Flights { get; private set; }
        public double Hang { get; private set; }
        public double Longest { get; private set; }

        public FootGait(MujocoLib.mjModel_* m, string prefix, float minFlight)
        {
            var geoms = AthleteBinding.NameIndex(m, (int)MujocoLib.mjtObj.mjOBJ_GEOM, (int)m->ngeom);   // as AthleteJudge
            _ground = geoms["ground"];
            _feet = new[] { "foot_l_geom0", "toe_l_geom0", "foot_r_geom0", "toe_r_geom0" }.Select(n => geoms[prefix + n]).ToArray();
            _dt = m->opt.timestep;
            _minSubsteps = (int)Math.Round(minFlight / _dt);
        }

        public void Clear() { _air = 0; Flights = 0; Hang = Longest = 0; }

        public void Step(MujocoLib.mjData_* d)
        {
            bool on = false;
            for (int i = 0; i < d->ncon && !on; i++)
            {
                var c = d->contact[i];
                on = (c.geom1 == _ground && Array.IndexOf(_feet, c.geom2) >= 0) || (c.geom2 == _ground && Array.IndexOf(_feet, c.geom1) >= 0);
            }
            if (!on) { _air++; return; }
            if (_air >= _minSubsteps)
            {
                Flights++;
                Hang += _air * _dt;
                Longest = Math.Max(Longest, _air * _dt);
            }
            _air = 0;
        }
    }
}
