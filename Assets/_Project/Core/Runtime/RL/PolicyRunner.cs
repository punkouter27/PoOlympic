using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Mujoco;
using Unity.InferenceEngine;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Drives one athlete from an ONNX brain at the contract's control rate:
    ///   every mj_step:  write cached float64 ctrl   (the plug-in's MjActuator.OnSyncState overwrites mjData.ctrl
    ///                                                with its float32 `Control` after each step — so we re-assert)
    ///   every Nth step: read state → advance phase → build obs → infer → cache ctrl → apply disturbances
    /// Hooked on MjScene.preUpdateEvent, which fires immediately before each mj_step in MjScene.FixedUpdate.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public unsafe class PolicyRunner : MonoBehaviour
    {
        [Header("Contract & brain")]
        public TextAsset contractJson;
        public ModelAsset brain;
        public TextAsset brainSidecar;
        [Tooltip("Hold the default pose (ctrl = default) instead of running the brain.")]
        public bool holdDefaultPose;

        [Header("Athlete")]
        public string athletePrefix = "";
        public Vector3 command;
        [Tooltip("Race steering: overwrite command.z every control tick with the contract's lane-keeping yaw rate " +
                 "(heading along +x, back to this lane's centre line). Off for parity runs (fixed commands).")]
        public bool laneKeeping;
        /// <summary>Event steering (runtime only): called every control tick before the observation is built, with the
        /// root position relative to the lane origin, the heading and the current command; returns the new command.
        /// Same tick as the Python event loops, so event commands stay tick-exact. Runs after laneKeeping.</summary>
        public Func<double, double, double, Vector3, Vector3> steer;
        /// <summary>Optional dynamic walkable surface height callback (world MuJoCo x, y -> z) for moving platforms
        /// such as the Event 10 Seesaw Bridge plank.</summary>
        [NonSerialized] public Func<double, double, double> dynamicSurfaceHeight;

        [Header("Stance skills (contract v4 brains only)")]
        [Tooltip("Stance-skill command (body units) appended to the observation of a contract v4 brain; ignored by v3 brains.")]
        public SkillCommand skill;

        [Header("All-fours events (30m All Fours)")]
        [Tooltip("Reset face down on the lane line, head towards +x (the finish), pelvis at proneHeight — " +
                 "Training/poolympic/events/all_fours.py prone_start.")]
        public bool startProne;
        public double proneHeight = 0.22;
        [Tooltip("Lane keeping on the crawl heading (Contract.CrawlSteerYawRate) instead of the standing heading.")]
        public bool crawlSteering;

        [Header("Get-up events (27 The Resurrection Dash)")]
        [Tooltip("Reset flat on the back, feet towards +x (the finish), pelvis at supineHeight — track.py resurrection.")]
        public bool startSupine;
        public double supineHeight = 0.22;
        /// <summary>Runtime: hold the default joint pose instead of running a brain (lying at the start line).</summary>
        [NonSerialized] public bool lieStill;

        [Header("Lane (meet scenes; solo = no prefix, origin 0, cube slots 0..3)")]
        [Tooltip("MuJoCo world x/y/z of this lane's origin: root position = contract default + origin.")]
        public double laneOriginX, laneOriginY, laneOriginZ;
        [Tooltip("Initial heading yaw (deg) about world +Z applied on ResetToDefault (0 = default +X).")]
        public double startYawDeg;
        [Tooltip("Pool cube slots this lane owns: a lane-local script's cube<i> is cube<cubeSlots[i]> in the scene.")]
        public int[] cubeSlots = { 0, 1, 2, 3 };

        [Header("Athlete traits (per-lane stats → odds; nominal = parity)")]
        [Tooltip("Scales this athlete's actuator force limits (training DR: effort limits x[0.85, 1.15]).")]
        public float strength = 1f;
        [Tooltip("Physics substeps (0-4) before a new ctrl reaches the actuators (mjlab XmlActuator delay).")]
        public int latencySubsteps;
        [Tooltip("Scales the training observation noise (contract.obs_noise); 0 = clean.")]
        public float obsNoise;
        public int noiseSeed;

        [Header("Biomechanics (Contract v5 Hill torque-speed + 6-group fatigue)")]
        [Tooltip("Enable physics-side Hill torque-speed decay and 6-group leaky fatigue (auto-enabled for v5 brains).")]
        public bool useBioLimits;
        public BioLimitsRunner BioLimits { get; private set; }

        [Header("Autonomy Safety & Compute Budget")]
        [Tooltip("Enable kinematic joint-range & NaN/slew safety shield before mjData.ctrl (safe for INT8/OOD policies).")]
        public bool enableSafetyShield;
        public float maxControlDeltaRad = 0f;
        [Tooltip("Dynamically throttle critic inference on safe non-leader lanes (60-75% less critic CPU).")]
        public bool adaptiveCriticBudget;
        public KinematicSafetyShield SafetyShield { get; private set; }
        double[] _rangeLo, _rangeHi;

        [Header("Disturbances")]
        public bool useStandardParityScript = true;
        public List<Disturbance> disturbances = new();

        [Header("Brain confidence (broadcast telemetry; tools/export_critic.py)")]
        [Tooltip("The brain's PPO critic (<brain>.critic.onnx). Optional and read-only: it sees the brain's observation " +
                 "but never touches ctrl, so parity is unaffected.")]
        public ModelAsset critic;
        [Tooltip("Critic rate: every N control ticks (5 = 10 Hz), staggered per lane.")]
        public int criticEvery = 5;

        [Header("Fall recovery (events that let a fallen athlete get up; Training/poolympic/events/track.py)")]
        [Tooltip("This body's get-up brain (getup_<body>.onnx, same contract version as the brain). Optional.")]
        public ModelAsset recoverBrain;
        public TextAsset recoverSidecar;
        /// <summary>One recovery cycle in control ticks (= track.py Recovery: RELAX_S, RETRY_S, RELAX_STEP_S,
        /// RELAX_MAX_STEPS): lie still in the default joint pose for RelaxTicks, then the get-up brain for
        /// RetryTicks − RelaxTicks; still down: lie still again, RelaxStepTicks longer each time (a retry from the same
        /// pose repeats the same failure), up to RelaxMaxSteps steps.</summary>
        public const int RelaxTicks = 50, RetryTicks = 250, RelaxStepTicks = 25, RelaxMaxSteps = 4;
        /// <summary>"Up" again (= track.py UP_Z, UP_TILT_DEG, UP_HOLD_S): pelvis above UpZ × the fall line and the torso
        /// within UpTiltDeg of vertical, held for UpHoldSeconds.</summary>
        public const double UpZ = 0.85 / 0.55, UpTiltDeg = 20.0;
        public const float UpHoldSeconds = 0.5f;

        [Header("Recording (parity G5)")]
        public string recordName = "";
        public int recordTicks = 250;

        public int ControlTick { get; private set; }
        public bool Initialized { get; private set; }
        public Contract Contract { get; private set; }
        public AthleteBinding Binding { get; private set; }
        /// <summary>Contract version of the loaded brain (sidecar): 3 = 84 obs, 4 = + stance-skill block.</summary>
        public int BrainVersion { get; private set; } = 3;
        /// <summary>Latest critic value (NaN without a critic) and how many times it has been evaluated.</summary>
        public float CriticValue { get; private set; } = float.NaN;
        public int CriticEvaluations { get; private set; }
        public bool CanRecover => _recover != null;
        /// <summary>The get-up brain is driving (zero command expected), see <see cref="SetRecovering"/>.</summary>
        public bool Recovering { get; private set; }
        /// <summary>Feature 10: current stage of the fall-recovery director (RELAX → ROLL → RISE, or "" when upright).</summary>
        public string RecoveryStage
        {
            get
            {
                if (lieStill) return "RELAX";
                if (!Recovering) return "";
                int relaxFor = RelaxTicks + RelaxStepTicks * Math.Min(_attempt, RelaxMaxSteps);
                if (_cycleTick < relaxFor) return "RELAX";
                if (MjScene.InstanceExists && MjScene.Instance.Data != null && Contract != null &&
                    PelvisHeight(MjScene.Instance.Data) > 0.65 * UpZ * Contract.FallPelvisZ)
                    return "RISE";
                return "ROLL";
            }
        }
        /// <summary>Feature 7: external disturbance / wind drag force currently applied to the torso (Unity world N).</summary>
        public Vector3 AppliedForce { get; private set; }
        /// <summary>Brain inference time per control tick (ms, smoothed over ~20 ticks): the debug readout.</summary>
        public float BrainMs { get; private set; }
        public int NanInfCount { get; private set; }
        /// <summary>Tab overlay: reward of this episode so far (alive bonus + the RewardPenalties terms: torque², pelvis
        /// angular velocity², action rate, foot slip, joint velocity²; per second as in training). Reset with the athlete.
        /// Read-only: no physics.</summary>
        public float EpisodeReward { get; private set; }
        /// <summary>Each penalty term's share of EpisodeReward this episode (≤ 0; a 0 weight gives 0), in the order of
        /// PenaltyNames — the readout and the PlayMode test that every term is charged.</summary>
        public readonly float[] PenaltyTotals = new float[5];
        public static readonly string[] PenaltyNames = { "torque", "ang vel", "action rate", "foot slip", "joint vel" };
        int[] _footBodies;                         // foot_l, foot_r body ids of this athlete (foot-slip term)
        /// <summary>Tab overlay: the curriculum stage of the brain driving now: its rung / skill (brain asset name
        /// without the body), "get-up" while the recovery brain drives.</summary>
        public string CurriculumStage
        {
            get
            {
                if (Recovering) return "get-up" + (recoverBrain != null ? $" ({recoverBrain.name})" : "");
                if (holdDefaultPose || brain == null) return "hold pose";
                string stage = string.Join("_", System.Array.FindAll(brain.name.Split('_'),
                    t => System.Array.IndexOf(MeetLineup.Roster, t.ToUpperInvariant()) < 0 && t != "mattbio"));
                return stage.Length == 0 || stage == brain.name ? brain.name : $"{stage} ({brain.name})";
            }
        }
        static readonly List<PolicyRunner> _live = new();
        /// <summary>Enabled runners (Tab overlay: mean inference latency).</summary>
        public static IReadOnlyList<PolicyRunner> Live => _live;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetLive() => _live.Clear();
        void OnEnable() { if (!_live.Contains(this)) _live.Add(this); }
        void OnDisable() => _live.Remove(this);
        public int ActiveSeed { get; private set; } = 42;

        /// <summary>Hot-swap the loaded ONNX policy at runtime or toggle fallback pose hold when no alternate asset is provided.</summary>
        public bool HotSwapBrain(ModelAsset nextBrain = null, TextAsset nextSidecar = null)
        {
            if (nextBrain == null || nextSidecar == null)
            {
                holdDefaultPose = !holdDefaultPose;
                return true;
            }
            var sc = JsonUtility.FromJson<BrainSidecar>(nextSidecar.text);
            if (sc == null || sc.fingerprint_sha256 != Contract.fingerprint_sha256) return false;
            var swapped = new PolicyBrain(nextBrain, _obs.Length);
            _brain?.Dispose();
            _brain = swapped;
            brain = nextBrain;
            brainSidecar = nextSidecar;
            holdDefaultPose = false;
            return true;
        }

        Transform _pelvisT;
        bool _pelvisSearched;
        /// <summary>This athlete's pelvis MjBody transform (cameras, podium, screens); searched once, null if absent.</summary>
        public Transform PelvisTransform
        {
            get
            {
                if (_pelvisSearched) return _pelvisT;
                _pelvisSearched = true;
                foreach (var b in FindObjectsByType<MjBody>(FindObjectsInactive.Include))
                    if (b.name == athletePrefix + "pelvis") { _pelvisT = b.transform; break; }
                return _pelvisT;
            }
        }

        PolicyBrain _brain, _recover;
        int _cycleTick, _attempt, _torso = -1;
        bool _windOn;
        PolicyCritic _critic;
        int _criticStagger;
        Dictionary<string, int> _jointIndex;
        readonly Dictionary<int, List<Disturbance>> _byTick = new();
        readonly List<Disturbance> _pending = new();
        bool _resetRequested;
        float[] _obs, _ctrlF, _actionRaw, _lastAction, _skill;
        double[] _ctrl, _ctrlPrev, _baseForceRange;
        System.Random _noiseRng;
        double _phase;
        int _substep;
        StringBuilder _rec;
        int _recFrames;

        void Awake()
        {
            if (int.TryParse(Environment.GetEnvironmentVariable("POOLYMPIC_SEED"), out int envSeed))
                ActiveSeed = envSeed;
            var cli = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < cli.Length; i++)
                if (cli[i] == "-seed" && int.TryParse(cli[i + 1], out int cliSeed)) ActiveSeed = cliSeed;
            if (noiseSeed == 0) noiseSeed = ActiveSeed;
            Contract = Contract.Parse(contractJson.text);
            if (!holdDefaultPose) ValidateBrain();
            var scene = MjScene.Instance;
            scene.postInitEvent += OnPostInit;
            scene.preUpdateEvent += OnPreStep;
            var list = useStandardParityScript ? Disturbance.StandardParityScript(Contract.SpeedScale) : disturbances;
            foreach (var local in list)
            {
                var d = local.InLane(athletePrefix, cubeSlots, laneOriginX, laneOriginY);
                if (!_byTick.TryGetValue(d.tick, out var l)) _byTick[d.tick] = l = new List<Disturbance>();
                l.Add(d);
            }
        }

        void ValidateBrain()
        {
            if (brain == null || brainSidecar == null) throw new InvalidOperationException("PolicyRunner: brain + sidecar required");
            var sc = JsonUtility.FromJson<BrainSidecar>(brainSidecar.text);
            if (sc.fingerprint_sha256 != Contract.fingerprint_sha256)
                throw new InvalidOperationException($"Brain '{sc.name}' was trained on model {sc.fingerprint_sha256[..12]}…, contract is {Contract.fingerprint_sha256[..12]}… — refusing to run.");
            BrainVersion = int.Parse(sc.contract_version, CultureInfo.InvariantCulture);
            bool ok = BrainVersion == Contract.contract_version || (BrainVersion == 4 && Contract.SupportsSkills) || BrainVersion == 5
                      || BrainVersion == Contract.HurdleVersion || BrainVersion == Contract.TerrainVersion;
            if (!ok) throw new InvalidOperationException($"Brain '{sc.name}' contract version {sc.contract_version} does not match contract {Contract.contract_version}" +
                                                        (Contract.SupportsSkills ? " (+ skill block v4)" : ""));
            if (int.Parse(sc.decimation) != Contract.decimation || Math.Abs(double.Parse(sc.timestep, CultureInfo.InvariantCulture) - Contract.timestep) > 0)
                throw new InvalidOperationException("Brain timestep/decimation mismatch");
        }

        void OnPostInit(object sender, MjStepArgs args)
        {
            var m = args.model;
            var d = args.data;
            if (m->opt.timestep != Contract.timestep)
            {
                Debug.LogError($"[PolicyRunner] model timestep {m->opt.timestep:R} != contract {Contract.timestep:R} (check TimeManager Fixed Timestep ticks) — overriding.");
                m->opt.timestep = Contract.timestep;
            }
            Binding = new AthleteBinding(m, Contract, athletePrefix);
            _jointIndex = AthleteBinding.NameIndex(m, (int)MujocoLib.mjtObj.mjOBJ_JOINT, (int)m->njnt);
            ResetToDefault(m, d);
            CacheWalkableSurfaces(m, d);

            int n = Contract.num_actions;
            _obs = new float[Contract.ObsDimFor(BrainVersion)];
            _skill = BrainVersion == 4 && Contract.SupportsSkills ? new float[ObservationBuilder.SkillDim] : null;
            if (BrainVersion == Contract.HurdleVersion) CacheHurdles(m, d);
            if (BrainVersion == Contract.TerrainVersion) CacheTerrain(m, d);
            _ctrlF = new float[n];
            _actionRaw = new float[n];
            _lastAction = new float[n];
            _ctrl = new double[n];
            _ctrlPrev = new double[n];
            Array.Copy(Binding.DefaultPos, _ctrl, n);
            Array.Copy(Binding.DefaultPos, _ctrlPrev, n);
            _baseForceRange = new double[2 * n];
            for (int i = 0; i < n; i++)
            {
                _baseForceRange[2 * i] = m->actuator_forcerange[2 * Binding.ActuatorIds[i]];
                _baseForceRange[2 * i + 1] = m->actuator_forcerange[2 * Binding.ActuatorIds[i] + 1];
            }
            ApplyTraits(m);
            var actNames = new string[Contract.actuators.Length];
            _rangeLo = new double[Contract.actuators.Length];
            _rangeHi = new double[Contract.actuators.Length];
            for (int i = 0; i < actNames.Length; i++)
            {
                actNames[i] = Contract.actuators[i].name;
                _rangeLo[i] = Contract.actuators[i].range_lo_rad;
                _rangeHi[i] = Contract.actuators[i].range_hi_rad;
            }
            BioLimits = new BioLimitsRunner(actNames, _baseForceRange, Contract.timestep * Contract.decimation);
            SafetyShield = new KinematicSafetyShield(maxControlDeltaRad);
            if (!holdDefaultPose) _brain = new PolicyBrain(brain, _obs.Length);
            if (!holdDefaultPose && recoverBrain != null && recoverSidecar != null && _recover == null)
            {
                var sc = JsonUtility.FromJson<BrainSidecar>(recoverSidecar.text);
                int rv = int.Parse(sc.contract_version, CultureInfo.InvariantCulture);
                // a v3 get-up brain also serves v6 hurdle and v7 terrain brains (both append their tail after the v3 obs)
                bool prefix = rv == Contract.contract_version
                              && (BrainVersion == Contract.HurdleVersion || BrainVersion == Contract.TerrainVersion);
                if (sc.fingerprint_sha256 == Contract.fingerprint_sha256 && (rv == BrainVersion || prefix))
                    _recover = new PolicyBrain(recoverBrain, prefix ? Contract.obs_dim : _obs.Length);
                else Debug.LogWarning($"[PolicyRunner] get-up brain '{sc.name}' does not match {name}'s body / brain version — no fall recovery.");
            }
            _torso = ModelFingerprint.Id(m, (int)MujocoLib.mjtObj.mjOBJ_BODY, athletePrefix + "torso");
            if (!holdDefaultPose && critic != null && _critic == null)
            {
                _critic = new PolicyCritic(critic);
                if (_critic.ObsDim != _obs.Length) { _critic.Dispose(); _critic = null; }   // e.g. a v4 brain with a v3 critic
                foreach (var ch in athletePrefix) _criticStagger += ch;
            }
            if (!string.IsNullOrEmpty(recordName)) BeginRecording(m);
            ControlTick = 0;
            _substep = 0;
            _phase = 0;
            Initialized = true;
        }

        double[] _hurdleX, _hurdleTop;

        /// <summary>Contract v6 brains (Event 20): the scene's static hurdle boxes (geoms named hurdle_*), world centre x and top
        /// height, read once after the init mj_forward. Mirrors Training/poolympic/events/iron_pedestal.py _Lane.</summary>
        void CacheHurdles(MujocoLib.mjModel_* m, MujocoLib.mjData_* d)
        {
            var xs = new List<double>();
            var tops = new List<double>();
            for (int g = 0; g < (int)m->ngeom; g++)
            {
                if (!(ModelFingerprint.Name(m, (int)MujocoLib.mjtObj.mjOBJ_GEOM, g) ?? "").StartsWith("hurdle_")) continue;
                xs.Add(d->geom_xpos[3 * g]);
                tops.Add(d->geom_xpos[3 * g + 2] + m->geom_size[3 * g + 2]);
            }
            if (xs.Count == 0) Debug.LogWarning($"[PolicyRunner] {name}: hurdle brain but no hurdle_* geoms in the scene");
            _hurdleX = xs.ToArray();
            _hurdleTop = tops.ToArray();
        }

        double[] _terrainCx, _terrainCy, _terrainHx, _terrainHy, _terrainTop;
        double[] _walkCx, _walkCy, _walkHx, _walkHy, _walkTop;

        void CacheWalkableSurfaces(MujocoLib.mjModel_* m, MujocoLib.mjData_* d)
        {
            var cx = new List<double>();
            var cy = new List<double>();
            var hx = new List<double>();
            var hy = new List<double>();
            var top = new List<double>();
            for (int g = 0; g < (int)m->ngeom; g++)
            {
                if (m->geom_type[g] != (int)MujocoLib.mjtGeom.mjGEOM_BOX) continue;
                string gname = ModelFingerprint.Name(m, (int)MujocoLib.mjtObj.mjOBJ_GEOM, g);
                if (!Contract.IsTerrainGeomName(gname) || gname.StartsWith("hurdle_", StringComparison.Ordinal)) continue;
                cx.Add(d->geom_xpos[3 * g]);
                cy.Add(d->geom_xpos[3 * g + 1]);
                hx.Add(m->geom_size[3 * g]);
                hy.Add(m->geom_size[3 * g + 1]);
                top.Add(d->geom_xpos[3 * g + 2] + m->geom_size[3 * g + 2]);
            }
            _walkCx = cx.ToArray();
            _walkCy = cy.ToArray();
            _walkHx = hx.ToArray();
            _walkHy = hy.ToArray();
            _walkTop = top.ToArray();
        }

        public double SurfaceHeightAt(double x, double y)
        {
            if (dynamicSurfaceHeight != null) return dynamicSurfaceHeight(x, y);
            if (_walkTop == null || _walkTop.Length == 0) return 0.0;
            double z = 0.0;
            for (int i = 0; i < _walkTop.Length; i++)
                if (Math.Abs(x - _walkCx[i]) <= _walkHx[i] && Math.Abs(y - _walkCy[i]) <= _walkHy[i] && _walkTop[i] > z)
                    z = _walkTop[i];
            return z;
        }

        /// <summary>Contract v7 brains (Events 15/16/17/21): static terrain box geoms matching Contract.TerrainPrefixes,
        /// read once after init mj_forward. Mirrors Training/poolympic/contract.py terrain_boxes_from_model.</summary>
        void CacheTerrain(MujocoLib.mjModel_* m, MujocoLib.mjData_* d)
        {
            var cx = new List<double>();
            var cy = new List<double>();
            var hx = new List<double>();
            var hy = new List<double>();
            var top = new List<double>();
            for (int g = 0; g < (int)m->ngeom; g++)
            {
                if (m->geom_type[g] != (int)MujocoLib.mjtGeom.mjGEOM_BOX) continue;
                string gname = ModelFingerprint.Name(m, (int)MujocoLib.mjtObj.mjOBJ_GEOM, g);
                if (!Contract.IsTerrainGeomName(gname)) continue;
                cx.Add(d->geom_xpos[3 * g]);
                cy.Add(d->geom_xpos[3 * g + 1]);
                hx.Add(m->geom_size[3 * g]);
                hy.Add(m->geom_size[3 * g + 1]);
                top.Add(d->geom_xpos[3 * g + 2] + m->geom_size[3 * g + 2]);
            }
            _terrainCx = cx.ToArray();
            _terrainCy = cy.ToArray();
            _terrainHx = hx.ToArray();
            _terrainHy = hy.ToArray();
            _terrainTop = top.ToArray();
        }

        /// <summary>
        /// This athlete only (other lanes keep running): the contract's default state by joint name with the root
        /// shifted to the lane origin, zero velocity and solver warm start on its own dofs, then mj_forward.
        /// Mirrors Training/poolympic/meet.py::reset_lane. At scene init mjData is fresh from mj_makeData, so this
        /// equals the solo reference's mj_resetDataKeyframe. Cubes are not touched (see <see cref="RequestReset"/>).
        /// </summary>
        public void ResetToDefault(MujocoLib.mjModel_* m, MujocoLib.mjData_* d)
        {
            foreach (var jq in Contract.default_joint_qpos)
            {
                if (jq.joint.StartsWith("cube")) continue;
                if (!_jointIndex.TryGetValue(athletePrefix + jq.joint, out var j)) throw new KeyNotFoundException($"joint '{athletePrefix + jq.joint}'");
                int qa = m->jnt_qposadr[j];
                bool free = m->jnt_type[j] == 0;
                for (int i = 0; i < jq.qpos.Length; i++)
                    d->qpos[qa + i] = jq.qpos[i] + (free && i == 0 ? laneOriginX : free && i == 1 ? laneOriginY : free && i == 2 ? laneOriginZ : 0.0);
            }
            if (Math.Abs(startYawDeg) > 1e-6)
            {
                int r = Binding.RootQposAdr;
                double a = startYawDeg * Math.PI / 360.0, cz = Math.Cos(a), sz = Math.Sin(a);
                double w = d->qpos[r + 3], x = d->qpos[r + 4], y = d->qpos[r + 5], z = d->qpos[r + 6];
                d->qpos[r + 3] = cz * w - sz * z; d->qpos[r + 4] = cz * x - sz * y;
                d->qpos[r + 5] = cz * y + sz * x; d->qpos[r + 6] = cz * z + sz * w;
            }
            if (startProne)
            {
                // = mju_euler2Quat((0, π/2, 0), "XYZ"): pitch +90°, face down, spine (and head) along +x
                int r = Binding.RootQposAdr;
                d->qpos[r] = laneOriginX; d->qpos[r + 1] = laneOriginY; d->qpos[r + 2] = proneHeight;
                d->qpos[r + 3] = Math.Cos(Math.PI / 4); d->qpos[r + 4] = 0.0; d->qpos[r + 5] = Math.Sin(Math.PI / 4); d->qpos[r + 6] = 0.0;
            }
            if (startSupine)
            {
                // pitch −90°: on the back, head away from the finish (rising turns the face towards +x)
                int r = Binding.RootQposAdr;
                d->qpos[r] = laneOriginX; d->qpos[r + 1] = laneOriginY; d->qpos[r + 2] = supineHeight;
                d->qpos[r + 3] = Math.Cos(Math.PI / 4); d->qpos[r + 4] = 0.0; d->qpos[r + 5] = -Math.Sin(Math.PI / 4); d->qpos[r + 6] = 0.0;
            }
            foreach (var j in Binding.OwnJoints)
            {
                int da = m->jnt_dofadr[j];
                for (int i = 0; i < AthleteBinding.DofDim(m->jnt_type[j]); i++) d->qvel[da + i] = d->qacc_warmstart[da + i] = 0;
            }
            MujocoLib.mj_forward(m, d);
        }

        /// <summary>Set this athlete's traits (takes effect immediately; strength rescales its actuator force limits).</summary>
        public void SetTraits(float strengthScale, int latency, float noise, int seed)
        {
            strength = strengthScale;
            latencySubsteps = Math.Clamp(latency, 0, Contract != null ? Contract.decimation : 4);
            obsNoise = noise;
            noiseSeed = seed;
            if (Initialized && MjScene.InstanceExists) ApplyTraits(MjScene.Instance.Model);
        }

        /// <summary>A heat's traits for this athlete, drawn from the event's seeded stream: strength, latency, noise —
        /// in that order, three draws (the Python event loops draw the same way, so heats stay seed-exact). Nominal
        /// traits and no draw when the event has random traits off or the contract gives no ranges.</summary>
        public void DrawTraits(Contract.TraitRanges tr, System.Random rng, bool random, int seed)
        {
            if (!random || tr == null) { SetTraits(1f, 0, 0f, 0); return; }
            float str = (float)(tr.strength[0] + rng.NextDouble() * (tr.strength[1] - tr.strength[0]));
            int lat = rng.Next((int)tr.latency_substeps[0], (int)tr.latency_substeps[1] + 1);
            float noise = (float)(tr.obs_noise[0] + rng.NextDouble() * (tr.obs_noise[1] - tr.obs_noise[0]));
            SetTraits(str, lat, noise, seed);
        }

        void ApplyTraits(MujocoLib.mjModel_* m)
        {
            for (int i = 0; i < Binding.ActuatorIds.Length; i++)
            {
                m->actuator_forcerange[2 * Binding.ActuatorIds[i]] = _baseForceRange[2 * i] * strength;
                m->actuator_forcerange[2 * Binding.ActuatorIds[i] + 1] = _baseForceRange[2 * i + 1] * strength;
            }
            _noiseRng = new System.Random(noiseSeed);
        }

        /// <summary>Queue a native-MuJoCo disturbance for the next control tick. World frame: "root" means this
        /// athlete's root; cube targets are scene pool slots (MjCubePool).</summary>
        public void Request(Disturbance d)
        {
            if (d.target == "root") { d = d.Clone(); d.target = athletePrefix + "root"; }
            lock (_pending) _pending.Add(d);
        }

        /// <summary>Reset this athlete to the contract default state and park its own cube slots, at the next
        /// control tick.</summary>
        public void RequestReset()
        {
            _resetRequested = true;
            foreach (var c in cubeSlots) Request(new Disturbance { kind = "park", target = $"cube{c}_free" });
        }

        /// <summary>Fallen: hand over to the get-up brain (lie still first, see <see cref="RelaxTicks"/>); back on its
        /// feet: back to the brain. The caller sets the command (zero while down). No-op without a get-up brain.</summary>
        public void SetRecovering(bool on, bool skipRelax = false)
        {
            Recovering = on && _recover != null;
            _attempt = 0;
            _cycleTick = skipRelax ? RelaxTicks : 0;
        }

        /// <summary>Back on its feet right now (hold it for <see cref="UpHoldSeconds"/> before racing on).</summary>
        public bool Upright(MujocoLib.mjData_* d)
        {
            int ra = Binding.RootQposAdr;
            double relZ = d->qpos[ra + 2] - SurfaceHeightAt(d->qpos[ra], d->qpos[ra + 1]);
            return relZ > UpZ * Contract.FallPelvisZ &&
                   Math.Acos(Math.Clamp(d->xmat[9 * _torso + 8], -1.0, 1.0)) * 180.0 / Math.PI < UpTiltDeg;
        }

        public double PelvisHeight(MujocoLib.mjData_* d) => d->qpos[Binding.RootQposAdr + 2];

        void OnPreStep(object sender, MjStepArgs args)
        {
            if (!Initialized) return;
            var m = args.model;
            var d = args.data;
            if (_substep % Contract.decimation == 0 && _resetRequested)
            {
                _resetRequested = false;
                Recovering = false;
                ResetToDefault(m, d);
                Array.Copy(Binding.DefaultPos, _ctrl, _ctrl.Length);
                Array.Copy(Binding.DefaultPos, _ctrlPrev, _ctrlPrev.Length);
                Array.Clear(_lastAction, 0, _lastAction.Length);
                BioLimits?.Reset(m, Binding.ActuatorIds, _baseForceRange, strength);
                _phase = 0;
                EpisodeReward = 0f;
                Array.Clear(PenaltyTotals, 0, PenaltyTotals.Length);
            }
            if (_substep % Contract.decimation == 0) ControlStep(m, d);
            // latency trait: a new ctrl reaches the actuators `latencySubsteps` physics steps after its control tick
            var applied = _substep % Contract.decimation >= latencySubsteps ? _ctrl : _ctrlPrev;
            for (int i = 0; i < applied.Length; i++) d->ctrl[Binding.ActuatorIds[i]] = applied[i];
            if (_substep % Contract.decimation == 0)
            {
                if (_byTick.TryGetValue(ControlTick, out var list))
                    foreach (var dist in list) dist.Apply(m, d, _jointIndex);
                lock (_pending)
                {
                    foreach (var dist in _pending) dist.Apply(m, d, _jointIndex);
                    _pending.Clear();
                }
            }
            if (_torso >= 0)
                AppliedForce = new Vector3((float)d->xfrc_applied[6 * _torso], (float)d->xfrc_applied[6 * _torso + 2], (float)d->xfrc_applied[6 * _torso + 1]);
            _substep++;
            if (_substep % Contract.decimation == 0) ControlTick++;
        }

        /// <summary>Event command (MATT units) → this body's command: speeds × √λ, yaw rate ÷ √λ (Contract.SpeedScale),
        /// forward speed capped at the body's own top command (contract vx_max: GRANDMA 2.8 m/s). Identity for MATT.
        /// Python mirror: Training/poolympic/events/iron_pedestal.py body_command.</summary>
        public Vector3 BodyCommand(Vector3 c)
        {
            float k = (float)Contract.SpeedScale;
            if (k == 1f) return c;
            float vx = c.x * k;
            if (Contract.vx_max > 0.0) vx = Mathf.Min(vx, (float)Contract.vx_max);
            return new Vector3(vx, c.y * k, c.z / k);
        }

        void ControlStep(MujocoLib.mjModel_* m, MujocoLib.mjData_* d)
        {
            if (_rec != null && _recFrames < recordTicks) RecordStateHead(m, d);
            if (laneKeeping)
            {
                int r = Binding.RootQposAdr;
                command.z = crawlSteering
                    ? (float)Contract.CrawlSteerYawRate(d->qpos[r + 3], d->qpos[r + 4], d->qpos[r + 5], d->qpos[r + 6], d->qpos[r + 1] - laneOriginY)
                    : (float)Contract.SteerYawRate(d->qpos[r + 3], d->qpos[r + 4], d->qpos[r + 5], d->qpos[r + 6],
                                                   d->qpos[r + 1] - laneOriginY, command.x);
            }
            if (steer != null)
            {
                int r = Binding.RootQposAdr;
                double w = d->qpos[r + 3], qx = d->qpos[r + 4], qy = d->qpos[r + 5], qz = d->qpos[r + 6];
                double yaw = Math.Atan2(2.0 * (w * qz + qx * qy), 1.0 - 2.0 * (qy * qy + qz * qz));
                command = steer(d->qpos[r] - laneOriginX, d->qpos[r + 1] - laneOriginY, yaw, command);
            }
            Vector3 effCommand = command;
            if (laneKeeping && !crawlSteering && steer == null && effCommand.x > 0f)
            {
                int r = Binding.RootQposAdr;
                double w = d->qpos[r + 3], qx = d->qpos[r + 4], qy = d->qpos[r + 5], qz = d->qpos[r + 6];
                double yaw = Math.Atan2(2.0 * (w * qz + qx * qy), 1.0 - 2.0 * (qy * qy + qz * qz));
                double desiredYaw = Math.Atan(-Contract.steering.lane_gain * (d->qpos[r + 1] - laneOriginY));
                double yawErr = desiredYaw - yaw + Math.PI;
                yawErr = yawErr - 2.0 * Math.PI * Math.Floor(yawErr / (2.0 * Math.PI)) - Math.PI;
                if (Math.Abs(yawErr) > Math.PI / 3.0)
                    effCommand.x *= (float)Math.Clamp(Math.Cos(yawErr) * 2.0, 0.0, 1.0);
            }
            var bodyCommand = BodyCommand(effCommand);
            if (useBioLimits || BrainVersion == 5)
                BioLimits?.Tick(m, d, Binding, _baseForceRange, strength);
            if (_skill != null) skill.ToArray(_skill);
            _phase = Contract.AdvancePhase(_phase, bodyCommand, _skill != null ? skill.marchHz : 0.0);
            ObservationBuilder.Build(Contract, Binding, d->qpos, d->qvel, bodyCommand, _phase, _lastAction, _obs, _skill,
                                     _skill != null ? 0 : _obs.Length - Contract.obs_dim);
            if ((dynamicSurfaceHeight != null || (_walkTop != null && _walkTop.Length > 0)) && BrainVersion != Contract.TerrainVersion)
            {
                int ra = Binding.RootQposAdr;
                double surfZ = SurfaceHeightAt(d->qpos[ra], d->qpos[ra + 1]);
                if (dynamicSurfaceHeight != null || surfZ > 0.0) _obs[9] = (float)(d->qpos[ra + 2] - surfZ);
            }
            if (BrainVersion == 5 && BioLimits != null && _obs.Length >= Contract.obs_dim + BioLimitsRunner.GroupCount)
                for (int g = 0; g < BioLimitsRunner.GroupCount; g++)
                    _obs[Contract.obs_dim + g] = (float)BioLimits.Levels[g];
            if (_hurdleX != null)
            {
                Contract.HurdleObs(d->qpos[Binding.RootQposAdr], _hurdleX, _hurdleTop, out double dist, out double top);
                _obs[Contract.obs_dim] = (float)dist;
                _obs[Contract.obs_dim + 1] = (float)top;
            }
            if (_terrainTop != null)
            {
                int tr = Binding.RootQposAdr;
                double tw = d->qpos[tr + 3], tqx = d->qpos[tr + 4], tqy = d->qpos[tr + 5], tqz = d->qpos[tr + 6];
                double tyaw = Math.Atan2(2.0 * (tw * tqz + tqx * tqy), 1.0 - 2.0 * (tqy * tqy + tqz * tqz));
                Contract.TerrainObs(d->qpos[tr], d->qpos[tr + 1], d->qpos[tr + 2], tyaw,
                                    _terrainCx, _terrainCy, _terrainHx, _terrainHy, _terrainTop, _obs, Contract.obs_dim);
            }
            int relaxFor = RelaxTicks + RelaxStepTicks * Math.Min(_attempt, RelaxMaxSteps);
            bool relax = lieStill || (Recovering && _cycleTick < relaxFor);
            if (Recovering && ++_cycleTick >= relaxFor + RetryTicks - RelaxTicks) { _cycleTick = 0; _attempt++; }
            if (!relax && obsNoise > 0f && Contract.obs_noise != null)
                foreach (var t in Contract.obs_noise)
                    for (int i = 0; i < t.size; i++)
                        _obs[t.offset + i] += (float)((_noiseRng.NextDouble() * 2.0 - 1.0) * t.amplitude * obsNoise);
            Array.Copy(_ctrl, _ctrlPrev, _ctrl.Length);
            if (holdDefaultPose || relax)
            {
                Array.Copy(Binding.DefaultPos, _ctrl, _ctrl.Length);
                Array.Clear(_actionRaw, 0, _actionRaw.Length);
            }
            else
            {
                for (int i = 0; i < _obs.Length; i++)
                    if (!float.IsFinite(_obs[i])) { NanInfCount++; _obs[i] = 0f; }
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                (Recovering ? _recover : _brain).Run(_obs, _ctrlF, _actionRaw);
                float ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000f / System.Diagnostics.Stopwatch.Frequency;
                BrainMs += (ms - BrainMs) * 0.05f;
                var ran = Recovering ? recoverBrain : brain;
                if (ran != null) InferenceLog.Note(ran.name, $"{name}, CPU, {_obs.Length} obs -> {_ctrl.Length} actions, {ms:0.00} ms");
                for (int i = 0; i < _ctrl.Length; i++)
                {
                    if (!float.IsFinite(_ctrlF[i])) { NanInfCount++; _ctrl[i] = Binding.DefaultPos[i]; }
                    else _ctrl[i] = _ctrlF[i];
                    if (!float.IsFinite(_actionRaw[i])) { NanInfCount++; _actionRaw[i] = 0f; }
                }
                if (enableSafetyShield && SafetyShield != null)
                {
                    SafetyShield.MaxDeltaPerTick = maxControlDeltaRad;
                    SafetyShield.Filter(_ctrl, _ctrlPrev, Binding.DefaultPos, _rangeLo, _rangeHi);
                }
            }
            if (!relax && !holdDefaultPose) AccumulateReward(m, d);
            Array.Copy(_actionRaw, _lastAction, _lastAction.Length);
            if (ActionLog.Active)
            {
                int r = Binding.RootQposAdr;
                ActionLog.Tick(ControlTick, athletePrefix, bodyCommand, d->qpos[r] - laneOriginX, d->qpos[r + 1] - laneOriginY, d->qpos[r + 2], _actionRaw, _ctrl);
            }
            int stride = Math.Max(1, criticEvery);
            if (adaptiveCriticBudget)
            {
                var tel = GetComponent<AthleteTelemetry>();
                float conf = tel != null ? tel.Confidence : float.NaN;
                stride = CriticCadence.Stride(false, false, conf);
            }
            if (_critic != null && !Recovering && (ControlTick + _criticStagger) % stride == 0)
            {
                CriticValue = _critic.Run(_obs);
                CriticEvaluations++;
            }
            if (_rec != null && _recFrames < recordTicks) RecordTail();
        }

        /// <summary>Episode-reward readout (reads mjData only): one control tick of alive + penalties, each term as in
        /// Training/poolympic/tasks (mjlab joint_torques_l2, body_angular_velocity_penalty, action_rate_l2, mdp.foot_slip =
        /// Σ foot planar speed² while the foot touches something, joint_vel_l2).</summary>
        void AccumulateReward(MujocoLib.mjModel_* m, MujocoLib.mjData_* d)
        {
            var w = RewardPenalties.Current;
            double torque = 0, rate = 0, ang = 0, slip = 0, jvel = 0;
            for (int i = 0; i < Binding.ActuatorIds.Length; i++) { double f = d->actuator_force[Binding.ActuatorIds[i]]; torque += f * f; }
            for (int i = 0; i < _actionRaw.Length; i++) { double da = _actionRaw[i] - _lastAction[i]; rate += da * da; }
            for (int i = 3; i < 6; i++) { double v = d->qvel[Binding.RootDofAdr + i]; ang += v * v; }
            for (int i = 0; i < Binding.JointDofAdr.Length; i++) { double v = d->qvel[Binding.JointDofAdr[i]]; jvel += v * v; }
            if (_footBodies == null)
            {
                var bodies = AthleteBinding.NameIndex(m, (int)MujocoLib.mjtObj.mjOBJ_BODY, (int)m->nbody);
                _footBodies = new[] { bodies.TryGetValue(athletePrefix + "foot_l", out var l) ? l : -1, bodies.TryGetValue(athletePrefix + "foot_r", out var r) ? r : -1 };
            }
            var vel = stackalloc double[6];
            foreach (int b in _footBodies)
            {
                if (b < 0 || !Touches(m, d, b)) continue;
                MujocoLib.mj_objectVelocity(m, d, (int)MujocoLib.mjtObj.mjOBJ_BODY, b, vel, 0);   // [ang(3), lin(3)], world frame
                slip += vel[3] * vel[3] + vel[4] * vel[4];                                          // MuJoCo z is up: x, y planar
            }
            double dt = Contract.timestep * Contract.decimation;
            double[] terms = { w.torqueL2 * torque, w.bodyAngVelL2 * ang, w.actionRateL2 * rate, w.footSlip * slip, w.jointVelL2 * jvel };
            double sum = w.aliveBonus;
            for (int i = 0; i < terms.Length; i++) { PenaltyTotals[i] += (float)(dt * terms[i]); sum += terms[i]; }
            EpisodeReward += (float)(dt * sum);
        }

        static bool Touches(MujocoLib.mjModel_* m, MujocoLib.mjData_* d, int body)
        {
            for (int i = 0; i < d->ncon; i++)
            {
                var c = d->contact[i];
                if (m->geom_bodyid[c.geom1] == body || m->geom_bodyid[c.geom2] == body) return true;
            }
            return false;
        }

        // ---------------------------------------------------------------- recording (G5 closed-loop comparison)
        /// <summary>Editor: the repo's parity/ folder; player builds (Android parity APK): the app's persistent data.</summary>
        public static string RecordDir => Application.isEditor ? Path.Combine(Application.dataPath, "..", "parity") : Application.persistentDataPath;
        string _recPath;
        int[] _recQ, _recV; // recorded qpos / qvel addresses: own joints + own cube slots, in joint order

        void BeginRecording(MujocoLib.mjModel_* m)
        {
            _recPath = Path.GetFullPath(Path.Combine(RecordDir, $"unity_run_{recordName}.json"));
            var joints = new List<int>(Binding.OwnJoints);
            foreach (var c in cubeSlots)
                if (_jointIndex.TryGetValue($"cube{c}_free", out var cj)) joints.Add(cj);
            joints.Sort();
            var q = new List<int>();
            var v = new List<int>();
            string R(double x) => x.ToString("R", CultureInfo.InvariantCulture);
            _rec = new StringBuilder();
            _rec.Append("{\"meta\":{\"source\":\"unity\",\"record_name\":\"").Append(recordName)
                .Append("\",\"timestep\":").Append(R(m->opt.timestep))
                .Append(",\"decimation\":").Append(Contract.decimation)
                .Append(",\"prefix\":\"").Append(athletePrefix)
                .Append("\",\"origin\":[").Append(R(laneOriginX)).Append(',').Append(R(laneOriginY)).Append(",0]")
                .Append(",\"cube_slots\":[").Append(string.Join(",", cubeSlots))
                .Append("],\"joints\":[");
            for (int k = 0; k < joints.Count; k++)
            {
                int j = joints[k], t = m->jnt_type[j];
                if (k > 0) _rec.Append(',');
                _rec.Append("{\"name\":\"").Append(ModelFingerprint.Name(m, (int)MujocoLib.mjtObj.mjOBJ_JOINT, j))
                    .Append("\",\"type\":").Append(t).Append(",\"qposadr\":").Append(q.Count)
                    .Append(",\"dofadr\":").Append(v.Count).Append('}');
                for (int i = 0; i < AthleteBinding.QposDim(t); i++) q.Add(m->jnt_qposadr[j] + i);
                for (int i = 0; i < AthleteBinding.DofDim(t); i++) v.Add(m->jnt_dofadr[j] + i);
            }
            _recQ = q.ToArray();
            _recV = v.ToArray();
            _rec.Append("]},\"frames\":[");
            _recFrames = 0;
        }


        void RecordStateHead(MujocoLib.mjModel_* m, MujocoLib.mjData_* d)
        {
            if (_recFrames > 0) _rec.Append(',');
            _rec.Append("{\"tick\":").Append(ControlTick)
                .Append(",\"t\":").Append((ControlTick * Contract.timestep * Contract.decimation).ToString("R", CultureInfo.InvariantCulture));
            AppendGather("qpos", d->qpos, _recQ);
            AppendGather("qvel", d->qvel, _recV);
            var f = stackalloc double[Binding.ActuatorIds.Length];
            for (int i = 0; i < Binding.ActuatorIds.Length; i++) f[i] = d->actuator_force[Binding.ActuatorIds[i]];
            AppendArray("actuator_force_prev", f, Binding.ActuatorIds.Length);
        }

        void RecordTail()
        {
            _rec.Append(",\"phase\":").Append(_phase.ToString("R", CultureInfo.InvariantCulture));
            AppendFloats("obs", _obs);
            AppendFloats("action_raw", _actionRaw);
            var c = stackalloc double[_ctrl.Length];
            for (int i = 0; i < _ctrl.Length; i++) c[i] = _ctrl[i];
            AppendArray("ctrl", c, _ctrl.Length);
            _rec.Append('}');
            _recFrames++;
            if (_recFrames == recordTicks) FlushRecording();
        }

        void AppendArray(string key, double* p, int n)
        {
            _rec.Append(",\"").Append(key).Append("\":[");
            for (int i = 0; i < n; i++)
            {
                if (i > 0) _rec.Append(',');
                _rec.Append(p[i].ToString("R", CultureInfo.InvariantCulture));
            }
            _rec.Append(']');
        }

        void AppendGather(string key, double* p, int[] idx)
        {
            _rec.Append(",\"").Append(key).Append("\":[");
            for (int i = 0; i < idx.Length; i++)
            {
                if (i > 0) _rec.Append(',');
                _rec.Append(p[idx[i]].ToString("R", CultureInfo.InvariantCulture));
            }
            _rec.Append(']');
        }

        void AppendFloats(string key, float[] a)
        {
            _rec.Append(",\"").Append(key).Append("\":[");
            for (int i = 0; i < a.Length; i++)
            {
                if (i > 0) _rec.Append(',');
                _rec.Append(((double)a[i]).ToString("R", CultureInfo.InvariantCulture));
            }
            _rec.Append(']');
        }

        void FlushRecording()
        {
            if (_rec == null) return;
            _rec.Append("]}");
            Directory.CreateDirectory(Path.GetDirectoryName(_recPath));
            File.WriteAllText(_recPath, _rec.ToString());
            Debug.Log($"[PolicyRunner] recorded {_recFrames} control ticks → {_recPath}");
            _rec = null;
        }

        void OnDestroy()
        {
            FlushRecording();
            _brain?.Dispose();
            _recover?.Dispose();
            _critic?.Dispose();
            if (MjScene.InstanceExists)
            {
                MjScene.Instance.postInitEvent -= OnPostInit;
                MjScene.Instance.preUpdateEvent -= OnPreStep;
            }
        }
    }
}
