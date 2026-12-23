using System.Collections.Generic;
using System.Linq;
using Mujoco;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace PoOlympic
{
    /// <summary>
    /// Broadcast camera director (D3, feature 2: tension-driven Cinemachine cuts). Framing targets — the most relevant
    /// athletes as the heat runs (user, 2026-09-29):
    ///   Race  — focus = the current winner (TensionMeter.Leader), a metre ahead of them, on their lane
    ///   Arena — focus = the current winner (live ranking; in a tie, e.g. last one standing, the steadiest athlete)
    ///   Hot   — an athlete close to falling (TensionMeter danger ≥ hotCutDanger) takes over the shot while in danger
    ///   Winner — place 1 at the result
    /// The director only moves three proxy transforms (focus / hot / winner) and chooses which Cinemachine camera is
    /// live (priority); Cinemachine does the following, damping, blends, hand-held noise and impact shake (impulse):
    ///   Ready   establishing (the authored BroadcastCamera offset)
    ///   Live    calm broadcast pacing (user, 2026-09-29: "too many cuts, closer on the current winner so you can see
    ///           the face"): a front full-body close-up of the current winner (closeupSeconds) alternating with
    ///           one context shot (contextSeconds: trackside / head-on / high-wide for races, the slow orbit for
    ///           arenas); no shot shorter than minShotSeconds; the close-up changes athlete at most every
    ///           leaderSwitchSeconds (a pan, not a cut). A real near fall (danger ≥ hotCutDanger, hotCooldown apart)
    ///           eases to a close-up of that athlete and holds it while the danger lasts
    ///   Result  eases to a front three-quarter close-up of the winner; during the medal ceremony (PodiumCeremony) cuts
    ///           to the fixed podium camera, then back to the winner
    /// Scenes without the Cinemachine rig (wide == null) keep the original direct-transform framing.
    /// Letterboxing stays with BroadcastCamera (its target is cleared, so it only letterboxes).
    /// </summary>
    [RequireComponent(typeof(Camera))]
    [DefaultExecutionOrder(-50)]      // before CinemachineBrain (order 0) reads the proxies
    public class BroadcastDirector : MonoBehaviour
    {
        public enum Kind { Race, Arena }
        public enum Shot { Establishing, Trackside, HeadOn, HighWide, Hot, Winner, Podium, Leader, PreRaceFace, Loser }
        public enum CameraMode { Broadcast, Follow, Orbit, Free }
        public static CameraMode Mode { get; set; } = CameraMode.Broadcast;
        public static Vector3 FreeOffset { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetCameraStatics()
        {
            Mode = CameraMode.Broadcast;
            FreeOffset = Vector3.zero;
        }

        public static CameraMode CycleCameraMode() => Mode = (CameraMode)(((int)Mode + 1) % 4);
        public static void AddFreeOffset(Vector3 delta) => FreeOffset += delta;
        public MonoBehaviour board;                     // IBroadcastBoard
        public Kind kind = Kind.Race;
        [Tooltip("Race direction in Unity world space (MuJoCo +x = Unity +x).")]
        public Vector3 forward = Vector3.right;
        [Tooltip("Establishing shot: camera offset from the focus in world space (as authored by the scene builder).")]
        public Vector3 establishing = new(-3.5f, 3.2f, -13f);
        public float lookHeight = 0.9f;
        public float shotSeconds = 5f;
        public float followSharpness = 3f;
        public float orbitSpeed = 0.12f;                // rad/s (arena)
        [Tooltip("Cap on the camera height (m): Event 23 keeps every shot under the trench ceiling.")]
        public float maxCameraHeight = 100f;
        [Tooltip("Keep live broadcast shots on elevated wide / high-wide angles instead of ground-level close-ups (Event 5 Hourglass).")]
        public bool preferOverhead = false;

        [Header("Cinemachine rig (PoOlympic › Broadcast › Upgrade broadcast FX)")]
        public CinemachineCamera wide;
        public CinemachineCamera headOn, high, hot, winner;
        public Transform focusProxy, hotProxy, winnerProxy;
        public TensionMeter tension;
        [Tooltip("Medal ceremony (optional): its podium camera is live while PodiumCeremony.ShowPodium.")]
        public CinemachineCamera podium;
        public PodiumCeremony ceremony;
        [Tooltip("Danger (TensionMeter) at which the director cuts to the athlete in trouble.")]
        public float hotCutDanger = 0.7f;
        public float minShotSeconds = 4f;
        [Tooltip("Seconds after a hot close-up before the next one (unless the danger is extreme, ≥ 0.95).")]
        public float hotCooldown = 8f;
        [Header("Stadium bowl (cameras never go past the track's outer edge into the stands)")]
        [Tooltip("Stadium centre (Stadium.glb AudioAnchor_PA_Centre); unset = no clamp.")]
        public Transform bowlCentre;
        [Tooltip("Unit vector along the stadium's long axis (the straights), world space.")]
        public Vector3 bowlAxis = Vector3.right;
        [Tooltip("Half length of the straights (m) and the largest camera distance from them (track outer edge 47.5 m + 1).")]
        public float bowlHalfStraight = 42.2f, bowlRadius = 48.5f;
        [Header("Leader close-up")]
        public CinemachineCamera leaderClose;
        public Transform leaderProxy;
        public float closeupSeconds = 14f, contextSeconds = 2.5f, leaderSwitchSeconds = 1.5f;

        [Header("Calm camera (user, 2026-09-30: \"fast movements hurt my eyes\")")]
        [Tooltip("Ease-in/out blend between shots inside a heat (s): no hard cuts. Only a new heat cuts to the start line.")]
        public float shotBlendSeconds = 2.5f;
        [Tooltip("Blend into / out of the close-up of an athlete in trouble (s).")]
        public float hotBlendSeconds = 2.0f;
        [Tooltip("Only cameras this close (m) and this similar in direction (deg) blend; farther apart = a cut (a long " +
                 "blend is a fast fly-through).")]
        public float blendMaxDistance = 15f, blendMaxAngle = 45f;
        [Tooltip("Scales every shot length (min shot, close-up, context, leader switch, hot cooldown): fewer shot changes.")]
        public float pacingScale = 1.0f;
        [Tooltip("Framing targets move with the athlete's average velocity (no lag); the stride sway (horizontal) and " +
                 "bob (vertical) are filtered with these time constants (s).")]
        public float targetSmoothH = 0.25f, targetSmoothV = 1.2f;
        [Tooltip("Fastest the framing slides over to a different athlete (m/s, on top of the running speed).")]
        public float switchSpeed = 6.0f;
        [Tooltip("Fastest the close-up cameras swing round to follow where an athlete faces (deg/s): a spinning athlete " +
                 "no longer whips the camera around.")]
        public float maxOrbitDegPerSec = 20f;
        [Tooltip("Floors for the Cinemachine position / aim damping of the shots (s); close-ups use half.")]
        public float minPositionDamping = 0.6f, minAimDamping = 0.5f;
        [Tooltip("Hand-held noise caps (amplitude 0 = tripod).")]
        public float handheldAmplitude = 0.15f, handheldFrequency = 0.5f;
        [Tooltip("Camera shake from body slams (Cinemachine impulse gain; 0 = none).")]
        public float impactShakeGain = 0f;

        [Header("Pre/Post-race face close-ups")]
        public float faceCloseupFov = 28f;
        public float faceCloseupDist = 1.00f;
        public float faceCloseupTongDist = 1.22f;
        public float preRaceHappySeconds = 1.15f;
        public float preRaceSadSeconds = 1.15f;
        public float postRaceWinnerSeconds = 2.3f;
        public float postRaceLoserSeconds = 2.3f;

        [Header("Tension framing (GameSettings.TensionZoom / FocusBlur)")]
        [Tooltip("Close-ups narrow their lens by this share as the athlete on camera gets into trouble (eased over zoomSeconds).")]
        public float tensionZoom = 0.18f;
        public float zoomSeconds = 1.2f;
        [Tooltip("Close-ups: the background goes soft from this far behind the athlete (m) to focusFar; 0 radius = off.")]
        public float focusNear = 2f, focusFar = 14f, focusRadius = 1f;
        [Tooltip("Follow spot on the athlete the shot is about (scene object, BroadcastFX/FocusSpot): intensity at full " +
                 "tension, and its height / offset behind the athlete (m).")]
        public Light focusSpot;
        public float spotIntensity = 4.5f, spotHeight = 9f, spotBack = 3f;
        [Tooltip("The spot flares on a body slam of this many body weights (for spotFlareSeconds, on the impact point), " +
                 "and opens up by spotSweepDeg while a record glows.")]
        public float spotFlareWeights = 3f;
        public float spotFlareSeconds = 1.2f, spotSweepDeg = 14f;

        public Shot Current => _shotNow;
        /// <summary>Spectator focus lock (BroadcastHud: tap a standings row): while the heat is live the close-up stays
        /// on this athlete — no context shots, no near-fall cuts — until it is cleared or the athlete is out.</summary>
        public PolicyRunner FocusLock { get; set; }
        /// <summary>Spectator orbit around the locked athlete (degrees, drag on the picture); 0 = the director's angle.</summary>
        public float UserOrbitDeg { get; set; }
        /// <summary>BroadcastHud: an instant replay is running (time is frozen): Cinemachine keeps following anyway.</summary>
        public bool Replaying { set { if (_brain != null) _brain.IgnoreTimeScale = value; } }
        /// <summary>The athlete the live shot is about: the one close to falling (Hot), the winner at the result, else
        /// the current winner of the heat. The HUD stats card follows it.</summary>
        public PolicyRunner Subject { get; private set; }

        IBroadcastBoard B => board as IBroadcastBoard;
        float _shotClock;
        int _shot;
        BoardPhase _last = BoardPhase.Ready;
        float _orbit;
        Vector3 _pos, _look;
        bool _init;
        Shot _shotNow = Shot.Establishing;
        float _shotHeld, _hotClock, _hotLeft = -99f;
        PolicyRunner _hotRunner, _closeRunner;
        PolicyRunner _preHappyRunner, _preSadRunner, _postWinnerRunner, _postLoserRunner, _faceSubject;
        int _preMoodsHeat = -1, _postMoodsHeat = -1;
        bool _portraitGazeActive;
        System.Func<BoneBinder, Vector3?> _portraitGazeFn;
        float _closeSince = -99f;
        CinemachineBrain _brain;
        readonly Dictionary<PolicyRunner, Quaternion> _startRot = new();
        readonly Dictionary<PolicyRunner, Vector3> _faceSmooth = new();
        readonly Dictionary<PolicyRunner, int> _faceFrame = new();
        readonly Dictionary<PolicyRunner, BoneBinder> _binders = new();
        readonly Dictionary<PolicyRunner, Transform> _heads = new();
        readonly Dictionary<PolicyRunner, FaceExpressionController> _faces = new();
        readonly List<Vector3> _otherBuf = new(16);
        readonly Glide _focusGlide = new(), _hotGlide = new(), _leaderGlide = new(), _winnerGlide = new();

        /// <summary>
        /// A framing target that follows an athlete smoothly without lagging behind: it moves with the target's average
        /// velocity (low-passed, so the stride sway does not get in) and corrects the remaining error slowly (horizontal /
        /// vertical time constants), at most switchSpeed m/s — a new athlete (a jump of the raw target) is glided to,
        /// not snapped to.
        /// </summary>
        sealed class Glide
        {
            const float MaxTrackSpeed = 12f, VelocitySmooth = 0.4f;
            Vector3 _p, _v, _last;
            bool _init;

            public Vector3 Step(Vector3 target, bool snap, BroadcastDirector d)
            {
                float dt = Time.unscaledDeltaTime;
                if (!_init || snap) { _p = _last = target; _v = Vector3.zero; _init = true; return _p; }
                if (dt <= 0f) return _p;
                var step = (target - _last) / dt;
                _last = target;
                if (step.magnitude < MaxTrackSpeed)                      // a jump = another athlete: not a speed
                    _v = Vector3.Lerp(_v, step, 1f - Mathf.Exp(-dt / VelocitySmooth));
                _p += _v * dt;
                var e = target - _p;
                float h = 1f - Mathf.Exp(-dt / Mathf.Max(0.01f, d.targetSmoothH)), v = 1f - Mathf.Exp(-dt / Mathf.Max(0.01f, d.targetSmoothV));
                _p += Vector3.ClampMagnitude(new Vector3(e.x * h, e.y * v, e.z * h), d.switchSpeed * dt);
                return _p;
            }
        }

        static float DistPointToSegment(Vector3 p, Vector3 a, Vector3 b)
        {
            var ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq < 1e-6f) return Vector3.Distance(p, a);
            float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / lenSq);
            return Vector3.Distance(p, a + ab * t);
        }

        /// <summary>Computes a portrait close-up camera offset and look target in front of an athlete's head,
        /// handling upright, supine, prone, fallen, and small-athlete (TONG) framing while dodging nearby teammates.</summary>
        public static Vector3 ComputeFaceCloseupOffset(
            Vector3 headPos,
            Vector3 facingForward,
            bool isUpright,
            bool startSupine,
            bool startProne,
            bool isTong,
            float adultDist,
            float tongDist,
            IReadOnlyList<Vector3> otherBodies,
            out Vector3 lookTarget)
        {
            var f = new Vector3(facingForward.x, 0f, facingForward.z);
            f = f.sqrMagnitude > 1e-4f ? f.normalized : Vector3.right;
            float dist = isTong ? tongDist : adultDist;
            var left = Vector3.Cross(Vector3.up, f).normalized;

            if (startSupine && !isUpright)
            {
                lookTarget = headPos + Vector3.up * 0.04f;
                return Vector3.up * (dist * 0.90f) + f * (dist * 0.30f);
            }
            if (startProne && !isUpright)
            {
                lookTarget = headPos + Vector3.up * 0.04f;
                var off = f * (dist * 0.95f) + left * (dist * 0.22f) + Vector3.up * 0.26f;
                if (lookTarget.y + off.y < 0.38f) off.y = 0.38f - lookTarget.y;
                return off;
            }
            if (!isUpright)
            {
                lookTarget = headPos + Vector3.up * 0.05f;
                var off = f * dist + left * (dist * 0.22f) + Vector3.up * 0.52f;
                float minY = Mathf.Max(0.42f, headPos.y + 0.14f);
                if (lookTarget.y + off.y < minY) off.y = minY - lookTarget.y;
                return off;
            }

            lookTarget = headPos + Vector3.up * 0.06f;
            float[] yaws = { 10f, -10f, 24f, -24f, 40f, -40f };
            Vector3 chosen = Quaternion.AngleAxis(yaws[0], Vector3.up) * f * dist + Vector3.up * 0.03f;
            float bestClearance = -1f;
            for (int i = 0; i < yaws.Length; i++)
            {
                var off = Quaternion.AngleAxis(yaws[i], Vector3.up) * f * dist + Vector3.up * 0.03f;
                if (lookTarget.y + off.y < 0.38f) off.y = 0.38f - lookTarget.y;
                var camPos = lookTarget + off;
                float minClearance = float.MaxValue;
                bool occluded = false;
                if (otherBodies != null)
                {
                    for (int j = 0; j < otherBodies.Count; j++)
                    {
                        var o = otherBodies[j];
                        if (Vector3.Distance(o, lookTarget) < 0.35f) continue;
                        float d = DistPointToSegment(o, camPos, lookTarget);
                        if (d < minClearance) minClearance = d;
                        if (d < 0.36f) occluded = true;
                    }
                }
                if (!occluded)
                {
                    chosen = off;
                    break;
                }
                if (minClearance > bestClearance)
                {
                    bestClearance = minClearance;
                    chosen = off;
                }
            }
            if (lookTarget.y + chosen.y < 0.38f) chosen.y = 0.38f - lookTarget.y;
            return chosen;
        }

        BoneBinder BinderOf(PolicyRunner r)
        {
            if (r == null) return null;
            if (!_binders.TryGetValue(r, out var b))
                _binders[r] = b = r.GetComponentInChildren<BoneBinder>(true);
            return b;
        }

        Transform HeadOf(PolicyRunner r)
        {
            if (r == null) return null;
            var binder = BinderOf(r);
            if (binder != null && binder.HeadTransform != null) return binder.HeadTransform;
            if (!_heads.TryGetValue(r, out var h) || h == null)
                _heads[r] = h = FaceExpressionController.FindHead(r.transform);
            return h != null ? h : Pelvis(r);
        }

        FaceExpressionController FaceCtrlOf(PolicyRunner r)
        {
            if (r == null) return null;
            if (!_faces.TryGetValue(r, out var fc) || fc == null)
                _faces[r] = fc = r.GetComponent<FaceExpressionController>() ?? r.GetComponentInChildren<FaceExpressionController>(true);
            return fc;
        }

        /// <summary>Where the athlete faces (horizontal): prefers BoneBinder.FacingForward when upright (correct for
        /// Tug-of-War Blue team and Sumo radial starts), else falls back to pelvis delta yaw from startYawDeg.</summary>
        Vector3 FaceOf(PolicyRunner r)
        {
            var binder = BinderOf(r);
            Vector3 face;
            if (binder != null && binder.IsUpright)
            {
                face = binder.FacingForward;
            }
            else
            {
                var p = Pelvis(r);
                if (p == null) return Vector3.right;
                if (!_startRot.TryGetValue(r, out var q0)) _startRot[r] = q0 = p.rotation;
                var startForward = Quaternion.AngleAxis(-(float)r.startYawDeg, Vector3.up) * Vector3.right;
                face = p.rotation * Quaternion.Inverse(q0) * startForward;
                face.y = 0f;
                face = face.sqrMagnitude > 0.05f ? face.normalized : startForward;
            }
            // ~1.5 s smoothing (the pelvis sways with every stride, the camera must not) and a turn-rate cap (a spinning
            // athlete must not swing the camera round); once per frame even when two shots ask
            if (!_faceSmooth.TryGetValue(r, out var sm)) sm = face;
            if (!_faceFrame.TryGetValue(r, out var fr) || fr != Time.frameCount)
            {
                float dt = Time.unscaledDeltaTime;
                var eased = Vector3.Slerp(sm, face, 1f - Mathf.Exp(-dt / 1.5f));
                sm = Vector3.RotateTowards(sm, eased, maxOrbitDegPerSec * Mathf.Deg2Rad * dt, 0f);
                _faceSmooth[r] = sm;
                _faceFrame[r] = Time.frameCount;
            }
            return sm.sqrMagnitude > 0.01f ? sm.normalized : Vector3.right;
        }

        /// <summary>The camera tunables of the ShowcaseSettings asset (one place for every event scene).</summary>
        public void ApplySettings(ShowcaseSettings s)
        {
            shotSeconds = s.shotSeconds;
            followSharpness = s.followSharpness;
            orbitSpeed = s.orbitSpeed;
            closeupSeconds = s.closeupSeconds;
            contextSeconds = s.contextSeconds;
            shotBlendSeconds = s.shotBlendSeconds;
            pacingScale = s.pacingScale;
            handheldAmplitude = s.handheldAmplitude;
        }

        void Start()
        {
            ApplySettings(ShowcaseSettings.Current);
            var cam = GetComponent<BroadcastCamera>();
            if (cam != null) cam.target = null;         // this director owns the framing
            _brain = GetComponent<CinemachineBrain>();
            _portraitGazeFn = bb => (_portraitGazeActive && _faceSubject != null && bb == BinderOf(_faceSubject))
                ? (winner != null ? winner.transform.position : (Camera.main != null ? Camera.main.transform.position : (Vector3?)null))
                : (Vector3?)null;
            if (tension == null) tension = FindAnyObjectByType<TensionMeter>();
            ApplyCalm();
            InitLook();
            ApplyQualityOptics();
            GameSettings.Changed += ApplyShake;
            GameSettings.Changed += ApplyQualityOptics;
            AthleteTelemetry.Impact += OnImpact;
        }

        void OnDestroy()
        {
            if (_portraitGazeActive && BoneBinder.GazeTarget == _portraitGazeFn)
                BoneBinder.GazeTarget = null;
            _portraitGazeActive = false;
            GameSettings.Changed -= ApplyShake;
            GameSettings.Changed -= ApplyQualityOptics;
            AthleteTelemetry.Impact -= OnImpact;
        }

        /// <summary>A heavy body slam: the follow spot snaps to where it happened and flares.</summary>
        void OnImpact(ImpactEvent e)
        {
            if (e.kind != ImpactEvent.Kind.BodySlam || e.weightRatio < spotFlareWeights) return;
            if (e.runner != null && e.runner.crawlSteering) return;       // crawlers put hands and knees down all the time
            _flare = 1f;
            _flareAt = e.position;
        }

        void ApplyShake()
        {
            float gain = impactShakeGain;
            foreach (var c in new[] { wide, headOn, high, hot, winner, podium, leaderClose })
                if (c != null && c.TryGetComponent<CinemachineImpulseListener>(out var shake)) shake.Gain = gain;
        }

        // ---------------------------------------------------------------- look: tension zoom, focus blur, glow, follow spot
        Volume _volume;
        DepthOfField _dof;
        Bloom _bloom;
        MotionBlur _motionBlur;
        ColorAdjustments _colorAdj;
        float _bloomBase, _pulse, _zoom, _closeFov, _hotFov, _flare, _spotAngle;
        Vector3 _flareAt;

        /// <summary>The scene's global volume gets a runtime copy of its profile (Volume.profile), so nothing here is
        /// written back to Settings/StadiumLook_Volume.asset.</summary>
        void InitLook()
        {
            if (leaderClose != null) _closeFov = leaderClose.Lens.FieldOfView;
            if (hot != null) _hotFov = hot.Lens.FieldOfView;
            _volume = FindObjectsByType<Volume>().FirstOrDefault(v => v.isGlobal && v.sharedProfile != null);
            if (_volume == null) return;
            var p = _volume.profile;
            if (!p.TryGet(out _dof)) _dof = p.Add<DepthOfField>(false);
            _dof.mode.Override(DepthOfFieldMode.Gaussian);
            _dof.highQualitySampling.Override(false);
            _dof.active = false;
            if (p.TryGet(out _bloom)) _bloomBase = _bloom.intensity.value;
            if (!p.TryGet(out _motionBlur)) _motionBlur = p.Add<MotionBlur>(false);
            _motionBlur.intensity.Override(0.22f);
            _motionBlur.clamp.Override(0.04f);
            _motionBlur.quality.Override(MotionBlurQuality.Medium);
            _motionBlur.active = false;
            if (!p.TryGet(out _colorAdj)) _colorAdj = p.Add<ColorAdjustments>(false);
        }

        /// <summary>Applies TAA+CAS, telephoto Bokeh DoF, motion blur & grading per QualityTier / Weather (GFX realism #16-#19).</summary>
        void ApplyQualityOptics()
        {
            bool desktop = !Application.isMobilePlatform && Application.platform != RuntimePlatform.WebGLPlayer;
            var camData = GetComponent<Camera>()?.GetUniversalAdditionalCameraData();
            if (camData != null)
            {
                if (desktop && GameSettings.Quality >= QualityTier.UrpBalanced)
                {
                    camData.antialiasing = AntialiasingMode.TemporalAntiAliasing;
                    camData.antialiasingQuality = AntialiasingQuality.High;
                    camData.taaSettings.contrastAdaptiveSharpening = 0.25f;
                }
                else
                {
                    camData.antialiasing = AntialiasingMode.FastApproximateAntialiasing;
                }
            }
            if (_motionBlur != null)
                _motionBlur.active = desktop && GameSettings.Quality == QualityTier.High && GameSettings.CameraFx;
            if (_colorAdj != null)
            {
                _colorAdj.colorFilter.Override(GameSettings.Weather == WeatherPreset.GoldenHour ? new Color(1f, 0.96f, 0.90f)
                                              : GameSettings.Weather == WeatherPreset.Rain ? new Color(0.92f, 0.95f, 1f)
                                              : Color.white);
            }
        }

        /// <summary>A short glow (BroadcastHud: new world record), with the follow spot flashing.</summary>
        public void Pulse() => _pulse = 1f;

        void UpdateLook(Transform target, bool closeUp)
        {
            float dt = Time.unscaledDeltaTime;
            // lens: ease in on the athlete in trouble (slow — calm camera)
            float danger = Subject != null && tension != null && tension.Danger.TryGetValue(Subject, out var dz) ? dz : 0f;
            float want = GameSettings.TensionZoom && closeUp ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.3f, 0.9f, danger)) : 0f;
            _zoom += (want - _zoom) * (1f - Mathf.Exp(-dt / Mathf.Max(0.05f, zoomSeconds)));
            SetFov(leaderClose, _closeFov * (1f - tensionZoom * _zoom));
            SetFov(hot, _hotFov * (1f - tensionZoom * _zoom));

            _pulse = Mathf.Max(0f, _pulse - dt / 0.9f);
            bool cinematic = GameSettings.FocusBlur;
            if (_dof != null)
            {
                _dof.active = cinematic && closeUp && focusRadius > 0f && target != null;
                if (_dof.active)
                {
                    float d = Vector3.Distance(transform.position, target.position);
                    bool isFaceShot = Current is Shot.PreRaceFace or Shot.Winner or Shot.Loser;
                    bool tightShot = isFaceShot || Current == Shot.Hot;
                    bool bokeh = tightShot && !Application.isMobilePlatform && Application.platform != RuntimePlatform.WebGLPlayer && GameSettings.Quality == QualityTier.High;
                    _dof.mode.Override(bokeh ? DepthOfFieldMode.Bokeh : DepthOfFieldMode.Gaussian);
                    if (bokeh)
                    {
                        _dof.focusDistance.Override(Mathf.Max(isFaceShot ? 0.4f : 0.5f, d));
                        _dof.focalLength.Override(isFaceShot ? 42f : 65f);
                        _dof.aperture.Override(isFaceShot ? 7.1f : 4.2f);
                    }
                    else if (isFaceShot)
                    {
                        _dof.gaussianStart.Override(d + 0.9f);
                        _dof.gaussianEnd.Override(d + 7.0f);
                        _dof.gaussianMaxRadius.Override(0.5f);
                    }
                    else
                    {
                        _dof.gaussianStart.Override(d + (tightShot ? focusNear : focusNear * 2.5f));
                        _dof.gaussianEnd.Override(d + (tightShot ? focusFar : focusFar * 2.5f));
                        _dof.gaussianMaxRadius.Override(tightShot ? focusRadius : Mathf.Min(focusRadius, 0.35f));
                    }
                }
            }
            if (_bloom != null) _bloom.intensity.Override(_bloomBase * (1f + (cinematic ? 2.5f * _pulse : 0f)));

            if (focusSpot == null) return;
            if (Current is Shot.PreRaceFace or Shot.Winner or Shot.Loser && target != null)
            {
                if (_spotAngle <= 0f) _spotAngle = focusSpot.spotAngle;
                focusSpot.enabled = true;
                focusSpot.intensity = 0.65f;
                focusSpot.spotAngle = 50f;
                var camPos = transform.position;
                var toFace = target.position - camPos;
                if (toFace.sqrMagnitude > 1e-4f)
                {
                    var keyPos = camPos + Vector3.up * 0.45f;
                    focusSpot.transform.SetPositionAndRotation(keyPos, Quaternion.LookRotation(target.position - keyPos));
                }
                return;
            }
            _flare = Mathf.Max(0f, _flare - dt / Mathf.Max(0.05f, spotFlareSeconds));
            float level = Mathf.Max(_pulse, tension != null ? Mathf.InverseLerp(0.45f, 0.9f, tension.Tension) : 0f);
            focusSpot.enabled = (target != null && level > 0.01f) || _flare > 0.01f;
            if (!focusSpot.enabled) return;
            if (_spotAngle <= 0f) _spotAngle = focusSpot.spotAngle;
            focusSpot.intensity = spotIntensity * Mathf.Max(level, 1.5f * _flare);
            focusSpot.spotAngle = _spotAngle + spotSweepDeg * _pulse;        // a record: the cone opens and closes again
            // on the athlete; while a slam flares, on where it landed
            var at = target == null ? _flareAt : Vector3.Lerp(target.position, _flareAt, Mathf.Clamp01(_flare * 2f));
            var f = new Vector3(forward.x, 0, forward.z).normalized;
            var from = at + Vector3.up * spotHeight - f * spotBack;
            focusSpot.transform.SetPositionAndRotation(from, Quaternion.LookRotation(at - from));
        }

        static void SetFov(CinemachineCamera cam, float fov)
        {
            if (cam == null || fov <= 1f) return;
            var lens = cam.Lens;
            lens.FieldOfView = fov;
            cam.Lens = lens;
        }

        /// <summary>Calm camera on the rig the scene builder made (BroadcastFx): damping floors, hand-held noise caps, no
        /// impact shake, longer shots. At runtime, so the 11 event scenes need no rebuild; tune the fields above.</summary>
        void ApplyCalm()
        {
            foreach (var c in new[] { wide, headOn, high, hot, podium, leaderClose })
            {
                if (c == null) continue;
                float s = c == leaderClose || c == hot ? 0.5f : 1f;       // close-ups stay on a moving athlete
                if (c.TryGetComponent<CinemachineFollow>(out var follow))
                    follow.TrackerSettings.PositionDamping = Vector3.Max(follow.TrackerSettings.PositionDamping, Vector3.one * (minPositionDamping * s));
                if (c.TryGetComponent<CinemachineRotationComposer>(out var aim))
                    aim.Damping = Vector2.Max(aim.Damping, Vector2.one * (minAimDamping * s));
                if (c.TryGetComponent<CinemachineBasicMultiChannelPerlin>(out var noise))
                {
                    noise.AmplitudeGain = Mathf.Min(noise.AmplitudeGain, handheldAmplitude);
                    noise.FrequencyGain = Mathf.Min(noise.FrequencyGain, handheldFrequency);
                }
            }
            if (winner != null)
            {
                SetFov(winner, faceCloseupFov);
                if (winner.TryGetComponent<CinemachineFollow>(out var wf))
                    wf.TrackerSettings.PositionDamping = Vector3.zero;
                if (winner.TryGetComponent<CinemachineRotationComposer>(out var wa))
                {
                    wa.Damping = Vector2.zero;
                    var comp = wa.Composition;
                    comp.ScreenPosition = Vector2.zero;
                    wa.Composition = comp;
                }
                if (winner.TryGetComponent<CinemachineBasicMultiChannelPerlin>(out var wn))
                {
                    wn.AmplitudeGain = 0f;
                    wn.FrequencyGain = Mathf.Min(wn.FrequencyGain, handheldFrequency);
                }
            }
            ApplyShake();
            float p = Mathf.Max(1f, pacingScale);
            minShotSeconds *= p; closeupSeconds *= p; contextSeconds *= p; leaderSwitchSeconds *= p; hotCooldown *= p;
        }

        PolicyRunner ResolveLiveLeader(List<((int place, string name, string result, bool bad, PolicyRunner runner) r, Transform t)> bodies)
        {
            if (bodies.Count == 0) return null;
            var active = bodies.Where(x => !x.r.bad && x.r.runner != null).ToList();
            if (active.Count == 0) return bodies[0].r.runner;
            bool tiedStanding = kind == Kind.Arena && B is IronPedestalHeat && active.Count >= 2 && active[0].r.place == active[1].r.place;
            if (tiedStanding && tension != null && tension.Leader != null && active.Any(x => x.r.runner == tension.Leader))
                return tension.Leader;
            return active[0].r.runner;
        }

        Vector3 LeaderPosition(List<((int place, string name, string result, bool bad, PolicyRunner runner) r, Transform t)> bodies)
        {
            var leader = ResolveLiveLeader(bodies);
            var lead = bodies.FirstOrDefault(x => x.r.runner == leader);
            if (lead.t == null) lead = bodies.FirstOrDefault(x => !x.r.bad);
            return (lead.t != null ? lead.t : bodies[0].t).position;
        }

        Transform Pelvis(PolicyRunner r) => r != null ? r.PelvisTransform : null;      // cached by the runner, misses too

        void LateUpdate()
        {
            var b = B;
            if (b == null) return;
            var rows = b.Rows.ToList();
            var bodies = rows.Select(r => (r, t: Pelvis(r.runner))).Where(x => x.t != null && x.r.runner.gameObject.activeInHierarchy).ToList();
            if (bodies.Count == 0) return;
            var f = new Vector3(forward.x, 0, forward.z).normalized;
            var left = Vector3.Cross(Vector3.up, f);    // Unity is left-handed: up × forward = left

            var centre = bodies.Aggregate(Vector3.zero, (s, x) => s + x.t.position) / bodies.Count;
            Vector3 focus;
            if (kind == Kind.Race)
            {
                // the current winner, a little ahead of them, on their own lane
                focus = LeaderPosition(bodies) + f * 1.0f;
            }
            else focus = LeaderPosition(bodies);        // arena: the current winner, not the middle of the group
            focus.y = lookHeight;

            bool phaseChanged = b.BoardState != _last;
            if (phaseChanged)
            {
                _shotClock = 0; _shot = 0; _last = b.BoardState; _snap = true; FreeOffset = Vector3.zero;
                _faceSubject = null;
                if (b.BoardState == BoardPhase.Ready)
                {
                    _startRot.Clear(); _faceSmooth.Clear();
                    _preMoodsHeat = -1; _postMoodsHeat = -1;
                    _preHappyRunner = _preSadRunner = _postWinnerRunner = _postLoserRunner = null;
                }
            }
            if (b.BoardState == BoardPhase.Ready && !b.HoldStart && _preMoodsHeat != b.Heat)
                ApplyPreRaceExpressions(b, bodies);
            else if (b.BoardState == BoardPhase.Result && _postMoodsHeat != b.Heat)
                ApplyPostRaceExpressions(b, bodies);
            _shotClock += (b.BoardState is BoardPhase.Ready or BoardPhase.Result)
                ? Mathf.Min(Time.deltaTime, 0.35f)
                : IdleClock.Step(Time.unscaledDeltaTime);
            if (Mode == CameraMode.Free)
            {
                Vector3 freeLook = focus + FreeOffset;
                Vector3 freeWant = freeLook + establishing;
                freeWant.y = Mathf.Min(freeWant.y, maxCameraHeight);
                transform.position = freeWant;
                transform.rotation = Quaternion.LookRotation(freeLook - freeWant, Vector3.up);
                return;
            }
            if (wide != null) Direct(b, bodies, focus, f, left);
            else Legacy(b, bodies, focus, f, left);
        }

        void ApplyPreRaceExpressions(IBroadcastBoard b, List<((int place, string name, string result, bool bad, PolicyRunner runner) r, Transform t)> bodies)
        {
            if (bodies.Count == 0) return;
            var upright = bodies.Where(x =>
            {
                var binder = BinderOf(x.r.runner);
                return binder != null && binder.IsUpright && FaceCtrlOf(x.r.runner) != null;
            }).Select(x => x.r.runner).ToList();
            var pool = upright.Count >= 2 ? upright : bodies.Where(x => FaceCtrlOf(x.r.runner) != null).Select(x => x.r.runner).ToList();
            if (pool.Count == 0) return;

            _preMoodsHeat = b.Heat;
            int hIdx = Mathf.Abs(b.Heat) % pool.Count;
            _preHappyRunner = pool[hIdx];
            string happyBody = Odds.BodyOf(_preHappyRunner);

            PolicyRunner sadPick = null;
            for (int off = 1; off < pool.Count; off++)
            {
                var cand = pool[(hIdx + off) % pool.Count];
                if (Odds.BodyOf(cand) != happyBody) { sadPick = cand; break; }
            }
            if (sadPick == null && pool.Count > 1) sadPick = pool[(hIdx + 1) % pool.Count];
            _preSadRunner = sadPick;

            for (int i = 0; i < bodies.Count; i++)
            {
                var r = bodies[i].r.runner;
                var fc = FaceCtrlOf(r);
                if (fc == null) continue;
                if (r == _preHappyRunner)
                {
                    fc.SetMood(FaceMood.Happy, 5f);
                    fc.TriggerSpeechPulse(0.22f);
                }
                else if (r == _preSadRunner)
                {
                    fc.SetMood(FaceMood.Sad, 5f);
                }
                else
                {
                    var mix = ((i + Mathf.Abs(b.Heat)) % 3) switch
                    {
                        0 => FaceMood.Happy,
                        1 => FaceMood.Angry,
                        _ => FaceMood.Sad,
                    };
                    fc.SetMood(mix, 4f);
                }
            }
        }

        void ApplyPostRaceExpressions(IBroadcastBoard b, List<((int place, string name, string result, bool bad, PolicyRunner runner) r, Transform t)> bodies)
        {
            if (bodies.Count == 0) return;
            if (!bodies.Any(x => FaceCtrlOf(x.r.runner) != null)) return;
            _postMoodsHeat = b.Heat;
            bool isTug = b is TugOfWarEvent;

            foreach (var x in bodies)
            {
                var fc = FaceCtrlOf(x.r.runner);
                if (fc == null) continue;
                if (isTug)
                {
                    if (x.r.place >= 1 && x.r.place <= 4)
                    {
                        fc.SetMood(FaceMood.Celebrate, 12f);
                        fc.TriggerSpeechPulse(0.65f);
                    }
                    else
                    {
                        fc.SetMood(FaceMood.Sad, 12f);
                    }
                }
                else
                {
                    if (x.r.place == 1)
                    {
                        fc.SetMood(FaceMood.Celebrate, 12f);
                        fc.TriggerSpeechPulse(0.65f);
                    }
                    else if ((x.r.place == 2 || x.r.place == 3) && !x.r.bad)
                    {
                        fc.SetMood(FaceMood.Happy, 12f);
                    }
                    else
                    {
                        fc.SetMood(FaceMood.Sad, 12f);
                    }
                }
            }

            var win = bodies.FirstOrDefault(x => x.r.place == 1);
            _postWinnerRunner = win.r.runner != null ? win.r.runner : bodies[0].r.runner;

            var loserCands = bodies
                .Where(x => x.r.runner != _postWinnerRunner && (isTug ? x.r.place >= 5 : (x.r.place >= 4 || x.r.bad)))
                .ToList();
            if (loserCands.Count == 0)
                loserCands = bodies.Where(x => x.r.runner != _postWinnerRunner && x.r.place >= 2).ToList();
            if (loserCands.Count == 0)
                loserCands = bodies.Where(x => x.r.runner != _postWinnerRunner).ToList();

            var loserPick = loserCands
                .OrderByDescending(x => { var binder = BinderOf(x.r.runner); return binder != null && binder.IsUpright ? 1 : 0; })
                .ThenByDescending(x => x.r.place)
                .FirstOrDefault();
            _postLoserRunner = loserPick.r.runner;

            var wfc = FaceCtrlOf(_postWinnerRunner);
            if (wfc != null) { wfc.SetMood(FaceMood.Celebrate, 12f); wfc.TriggerSpeechPulse(0.65f); }
            var lfc = FaceCtrlOf(_postLoserRunner);
            if (lfc != null) lfc.SetMood(FaceMood.Sad, 12f);
        }

        // ---------------------------------------------------------------- Cinemachine
        void Direct(IBroadcastBoard b, List<((int place, string name, string result, bool bad, PolicyRunner runner) r, Transform t)> bodies,
                    Vector3 focus, Vector3 f, Vector3 left)
        {
            // only a new heat (back at the start line) is a hard cut: no drifting back along the track; the gun and the
            // result blend (calm camera)
            bool snap = !_init || (_snap && b.BoardState == BoardPhase.Ready);
            focusProxy.position = _focusGlide.Step(focus, snap, this);
            if (b.BoardState == BoardPhase.Live)
                PoOlympicLiveHub.LatestLookahead = LookaheadTrajectoryPlanner.Plan(SceneManager.GetActiveScene().name, focusProxy.position, 0f, 6);
            if (snap) foreach (var c in new[] { wide, headOn, high, hot, winner, leaderClose }) if (c != null) c.PreviousStateIsValid = false;
            _snap = false;
            _init = true;
            _shotHeld += IdleClock.Step(Time.unscaledDeltaTime);

            // who is the story right now
            var hotRunner = tension != null && tension.HotDanger >= hotCutDanger ? tension.Hot : null;
            // never cut to an athlete already out (fallen off a platform, DQ) or trailing outside the top 2
            if (hotRunner != null)
            {
                int hotRankIdx = bodies.Where(x => !x.r.bad && x.r.runner != null).ToList().FindIndex(x => x.r.runner == hotRunner);
                if (hotRankIdx < 0 || hotRankIdx >= 2) hotRunner = null;
            }
            var w = bodies.FirstOrDefault(x => x.r.place == 1);
            Shot want;
            PolicyRunner faceRunner = null;
            switch (b.BoardState)
            {
                case BoardPhase.Result:
                {
                    float winSec = MeetSeries.Active ? MeetSeries.ResultSeconds * 0.5f : postRaceWinnerSeconds;
                    if (podium != null && ceremony != null && ceremony.ShowPodium)
                        want = Shot.Podium;
                    else if (_shotClock < winSec || _postLoserRunner == null)
                    {
                        want = Shot.Winner;
                        faceRunner = _postWinnerRunner != null ? _postWinnerRunner : (w.r.runner != null ? w.r.runner : bodies[0].r.runner);
                    }
                    else
                    {
                        want = Shot.Loser;
                        faceRunner = _postLoserRunner;
                    }
                    break;
                }
                case BoardPhase.Live:
                {
                    float now = Time.unscaledTime;
                    // Follow the current live #1 leader smoothly even while on Shot.Leader once leaderSwitchSeconds has elapsed.
                    var lead = ResolveLiveLeader(bodies);
                    bool closeOk = _closeRunner != null && bodies.Any(x => x.r.runner == _closeRunner && !x.r.bad);
                    if (!closeOk || (lead != null && lead != _closeRunner && now - _closeSince >= leaderSwitchSeconds)) { _closeRunner = lead; _closeSince = now; }
                    bool hotOk = _hotRunner != null && bodies.Any(x => x.r.runner == _hotRunner && !x.r.bad);
                    // no shot shorter than minShotSeconds; the winner close-up is only interrupted after 3/4 of its time
                    bool canCut = _shotHeld >= (_shotNow == Shot.Leader ? Mathf.Max(minShotSeconds, closeupSeconds * 0.75f) : minShotSeconds);
                    if (FocusLock != null && (leaderClose == null || !bodies.Any(x => x.r.runner == FocusLock && !x.r.bad))) { FocusLock = null; UserOrbitDeg = 0f; }
                    if (FocusLock != null)
                    {
                        want = Shot.Leader;                                  // the spectator's athlete, for as long as they like
                        if (_closeRunner != FocusLock) { _closeRunner = FocusLock; _closeSince = now; }
                    }
                    else if (preferOverhead)
                    {
                        if (_shotNow is not (Shot.Trackside or Shot.HighWide)) want = Shot.Trackside;
                        else if (_shotHeld > Mathf.Max(closeupSeconds, minShotSeconds)) { _shot++; want = (_shot % 2 == 0) ? Shot.Trackside : Shot.HighWide; }
                        else want = _shotNow;
                    }
                    else if (_shotNow == Shot.Hot && hotOk && (_hotClock < minShotSeconds ||
                        (tension != null && tension.Danger.TryGetValue(_hotRunner, out var dz) && dz > 0.35f && _hotClock < 5f)))
                        want = Shot.Hot;                                     // stay with the top-2 athlete in trouble
                    else if (hotRunner != null && _shotNow != Shot.Hot && canCut &&
                             (now - _hotLeft >= hotCooldown || tension.HotDanger >= 0.95f))
                    {
                        want = Shot.Hot;
                        _hotRunner = hotRunner;
                        _hotClock = 0f;
                    }
                    else
                    {
                        // Lead-focused pacing: enter leader close-up right at Live, hold closeupSeconds, brief context cut, repeat.
                        Shot context = kind == Kind.Race ? (_shot % 3) switch { 1 => Shot.HeadOn, 2 => Shot.HighWide, _ => Shot.Trackside } : Shot.Trackside;
                        if (_shotNow is Shot.Establishing or Shot.PreRaceFace) want = leaderClose != null ? Shot.Leader : Shot.Trackside;
                        else if (_shotNow == Shot.Hot) want = leaderClose != null ? Shot.Leader : context;
                        else if (_shotNow == Shot.Leader) { want = _shotHeld > closeupSeconds ? context : Shot.Leader; if (want != Shot.Leader) _shot++; }
                        else want = _shotHeld > Mathf.Max(contextSeconds, minShotSeconds) && leaderClose != null ? Shot.Leader : _shotNow;
                        if (want == Shot.Leader && _shotNow != Shot.Leader && lead != null) { _closeRunner = lead; _closeSince = now; }
                    }
                    break;
                }
                default:
                    // a held start after the heat (gauntlet stage / single event done): the ceremony keeps the podium
                    if (podium != null && ceremony != null && ceremony.ShowPodium)
                        want = Shot.Podium;
                    else if (!b.HoldStart && winner != null && _preHappyRunner != null && _shotClock < preRaceHappySeconds + preRaceSadSeconds)
                    {
                        want = Shot.PreRaceFace;
                        faceRunner = _shotClock < preRaceHappySeconds ? _preHappyRunner : (_preSadRunner ?? _preHappyRunner);
                    }
                    else
                        want = Shot.Establishing;
                    _orbit = 0;
                    break;
            }
            if (want == Shot.Hot)
            {
                _hotClock += IdleClock.Step(Time.unscaledDeltaTime);
                var ht = Pelvis(_hotRunner);
                // entering: placed on the athlete (the hot camera is not live yet, the blend does the move); then glides
                if (ht != null) hotProxy.position = _hotGlide.Step(ht.position, snap || _shotNow != Shot.Hot, this);
            }
            if (Mode == CameraMode.Follow && leaderClose != null)
                want = Shot.Leader;
            else if (Mode == CameraMode.Orbit)
                want = Shot.Establishing;
            // leader close-up target: chest height (the composer centres it, the face sits in the upper third)
            bool crawl = _closeRunner != null && _closeRunner.crawlSteering;
            var lt = Pelvis(_closeRunner);
            if (leaderProxy != null && lt != null)
            {
                // mid-body; Glide follows without lag (a lag = a runner off-frame) but filters the stride bob / sway and
                // slides over to a new leader instead of jumping
                leaderProxy.position = _leaderGlide.Step(lt.position + Vector3.up * (crawl ? 0.1f : 0.05f), snap, this);
            }

            // offsets (world space, relative to the proxies)
            if (Mode == CameraMode.Orbit || (kind == Kind.Arena && b.BoardState == BoardPhase.Live))
            {
                if (Mode == CameraMode.Orbit || _shotClock > shotSeconds * 1.5f) _orbit += orbitSpeed * Time.unscaledDeltaTime;
                SetOffset(wide, focusProxy, Quaternion.AngleAxis(Mathf.Rad2Deg * _orbit, Vector3.up) * establishing);
            }
            else SetOffset(wide, focusProxy, establishing);
            SetOffset(headOn, focusProxy, f * 9f + Vector3.up * 1.6f - left * 2.0f);
            SetOffset(high, focusProxy, preferOverhead ? -f * 10f + Vector3.up * 9.5f - left * 7.5f : -f * 11f + Vector3.up * 7f - left * 6f);
            bool low = _hotRunner != null && _hotRunner.crawlSteering;
            var hf = _hotRunner != null ? FaceOf(_hotRunner) : f;
            // front three-quarter, full body; a crawler from 1.1 m (0.6 m skimmed the floor, which filled the frame)
            SetOffset(hot, hotProxy, hf * 3.2f + Vector3.Cross(Vector3.up, hf) * 2.8f + Vector3.up * (low ? 1.1f : 1.0f));
            if (leaderClose != null && _closeRunner != null)
            {
                var lf = FaceOf(_closeRunner);
                // in front, a little to the side, from chest height: 3.2 m with a 42° lens = the whole body, face visible
                // (user, 2026-09-29: "back up about 2 feet so the whole body is in picture")
                var around = Quaternion.AngleAxis(FocusLock != null ? UserOrbitDeg : 0f, Vector3.up);
                SetOffset(leaderClose, leaderProxy, around * (lf * 3.2f + Vector3.Cross(Vector3.up, lf) * 1.0f) + Vector3.up * (crawl ? 0.4f : 0.45f));
            }
            bool isFaceShot = want is Shot.PreRaceFace or Shot.Winner or Shot.Loser;
            bool forceFaceCut = false;
            if (isFaceShot && faceRunner != null && winner != null && winnerProxy != null)
            {
                var ht = HeadOf(faceRunner);
                var headPos = ht != null ? ht.position : (Pelvis(faceRunner)?.position ?? focus);
                var binder = BinderOf(faceRunner);
                bool upright = binder != null && binder.IsUpright;
                var facing = upright ? binder.FacingForward : FaceOf(faceRunner);
                _otherBuf.Clear();
                for (int i = 0; i < bodies.Count; i++)
                {
                    if (bodies[i].r.runner == faceRunner) continue;
                    _otherBuf.Add(bodies[i].t.position);
                    var oh = HeadOf(bodies[i].r.runner);
                    if (oh != null) _otherBuf.Add(oh.position);
                }
                bool isTong = Odds.BodyOf(faceRunner) == "TONG";
                var off = ComputeFaceCloseupOffset(headPos, facing, upright, faceRunner.startSupine, faceRunner.startProne,
                                                   isTong, faceCloseupDist, faceCloseupTongDist, _otherBuf, out var lookTarget);
                forceFaceCut = want != _shotNow || faceRunner != _faceSubject || snap;
                winnerProxy.position = lookTarget;
                SetOffset(winner, winnerProxy, off);
                if (forceFaceCut)
                {
                    winner.PreviousStateIsValid = false;
                    _faceSubject = faceRunner;
                }
                if (!_portraitGazeActive)
                {
                    _portraitGazeActive = true;
                    BoneBinder.GazeTarget = _portraitGazeFn;
                }
            }
            else
            {
                if (_portraitGazeActive)
                {
                    _portraitGazeActive = false;
                    if (BoneBinder.GazeTarget == _portraitGazeFn) BoneBinder.GazeTarget = null;
                }
                if (w.t != null) winnerProxy.position = _winnerGlide.Step(w.t.position + Vector3.up * 0.2f, snap, this);
                SetOffset(winner, winnerProxy, f * 5.5f - left * 3.2f + Vector3.up * 1.2f);
            }

            if (want != _shotNow || !_liveSet || forceFaceCut) Activate(want, forceFaceCut);
            Subject = isFaceShot && faceRunner != null ? faceRunner
                    : want == Shot.Hot ? _hotRunner
                    : want == Shot.Winner || want == Shot.Podium ? w.r.runner
                    : _closeRunner != null ? _closeRunner : bodies.FirstOrDefault(x => !x.r.bad).r.runner;
            UpdateLook(want == Shot.Hot ? hotProxy : want == Shot.Leader ? leaderProxy : isFaceShot ? winnerProxy : Pelvis(Subject),
                       want == Shot.Hot || want == Shot.Leader || isFaceShot);
        }

        bool _liveSet, _snap;

        void Activate(Shot s, bool forceCut = false)
        {
            var from = _shotNow;
            if (from == Shot.Hot) _hotLeft = Time.unscaledTime;
            _shotNow = s;
            _shotHeld = 0f;
            _liveSet = true;
            if (_brain != null)
            {
                // calm camera (user, 2026-09-30): slow ease-in/out blends between nearby cameras; a far move is a cut —
                // blending 90 m to the podium in 2.5 s flew the camera at 75 m/s (measured), the worst whip of all
                var a = CameraOf(from);
                var bCam = CameraOf(s);
                bool near = a != null && bCam != null &&
                            Vector3.Distance(a.transform.position, bCam.transform.position) <= blendMaxDistance &&
                            Vector3.Angle(a.transform.forward, bCam.transform.forward) <= blendMaxAngle;
                float secs = s == Shot.Hot || from == Shot.Hot ? hotBlendSeconds : shotBlendSeconds;
                bool cut = forceCut || s == Shot.Establishing || s is Shot.PreRaceFace or Shot.Winner or Shot.Loser || !near;
                _brain.DefaultBlend = cut
                    ? new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.Cut, 0f)
                    : new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.EaseInOut, secs);
                // a cut lands on a camera at rest: no damping catch-up slide just after it (0.4 s at up to 60 m/s measured)
                if (cut && bCam != null) bCam.PreviousStateIsValid = false;
            }
            var live = CameraOf(s);
            foreach (var c in new[] { wide, headOn, high, hot, winner, podium, leaderClose })
                if (c != null) c.Priority = c == live ? 20 : 10;
        }

        CinemachineCamera CameraOf(Shot s) => s switch
        {
            Shot.HeadOn => headOn,
            Shot.HighWide => high,
            Shot.Hot => hot,
            Shot.Winner => winner,
            Shot.PreRaceFace => winner,
            Shot.Loser => winner,
            Shot.Podium => podium,
            Shot.Leader => leaderClose,
            _ => wide,
        };

        /// <summary>Pull a camera position back inside the stadium curve (distance ≤ bowlRadius from the centre segment of
        /// the straights): outer-lane shots used to end up in the crowd (user, 2026-09-29).</summary>
        public Vector3 ClampToBowl(Vector3 p)
        {
            if (bowlCentre == null) return p;
            var c = bowlCentre.position;
            var axis = new Vector3(bowlAxis.x, 0f, bowlAxis.z).normalized;
            var v = new Vector3(p.x - c.x, 0f, p.z - c.z);
            float along = Mathf.Clamp(Vector3.Dot(v, axis), -bowlHalfStraight, bowlHalfStraight);
            var d = v - axis * along;
            float dist = d.magnitude;
            if (dist <= bowlRadius) return p;
            var q = axis * along + d / dist * bowlRadius;
            return new Vector3(c.x + q.x, p.y, c.z + q.z);
        }

        void SetOffset(CinemachineCamera cam, Transform target, Vector3 offset)
        {
            if (cam == null) return;
            offset.y = Mathf.Min(offset.y, maxCameraHeight - target.position.y);
            offset = ClampToBowl(target.position + offset) - target.position;
            var follow = cam.GetComponent<CinemachineFollow>();
            if (follow != null) follow.FollowOffset = offset;
        }

        // ---------------------------------------------------------------- original direct framing (no rig)
        void Legacy(IBroadcastBoard b, List<((int place, string name, string result, bool bad, PolicyRunner runner) r, Transform t)> bodies,
                    Vector3 focus, Vector3 f, Vector3 left)
        {
            Vector3 want, look = focus;
            bool cut = !_init;                     // calm camera: shot changes glide too (was a hard cut per shot)
            switch (b.BoardState)
            {
                case BoardPhase.Result:
                {
                    float winSec = MeetSeries.Active ? MeetSeries.ResultSeconds * 0.5f : postRaceWinnerSeconds;
                    bool showLoser = _shotClock >= winSec && _postLoserRunner != null;
                    var targetRunner = showLoser ? _postLoserRunner : (_postWinnerRunner ?? bodies.FirstOrDefault(x => x.r.place == 1).r.runner ?? bodies[0].r.runner);
                    var ht = HeadOf(targetRunner);
                    var headPos = ht != null ? ht.position : focus;
                    var binder = BinderOf(targetRunner);
                    bool upright = binder != null && binder.IsUpright;
                    var facing = upright ? binder.FacingForward : FaceOf(targetRunner);
                    var off = ComputeFaceCloseupOffset(headPos, facing, upright, targetRunner.startSupine, targetRunner.startProne,
                                                       Odds.BodyOf(targetRunner) == "TONG", faceCloseupDist, faceCloseupTongDist, null, out look);
                    want = look + off;
                    _shotNow = showLoser ? Shot.Loser : Shot.Winner;
                    Subject = targetRunner;
                    cut = true;
                    break;
                }
                case BoardPhase.Live when kind == Kind.Race:
                    if (_shotClock > shotSeconds) { _shotClock = 0; _shot = (_shot + 1) % 3; }
                    want = _shot switch
                    {
                        1 => focus + f * 9f + Vector3.up * 1.6f - left * 2.0f,          // head-on, looking back at the pack
                        2 => focus - f * 11f + Vector3.up * 7f - left * 6f,            // high and wide from behind
                        _ => focus + establishing,                                    // trackside (establishing offset)
                    };
                    break;
                case BoardPhase.Live:
                    if (_shotClock > shotSeconds * 1.5f) _orbit += orbitSpeed * Time.unscaledDeltaTime;
                    want = focus + Quaternion.AngleAxis(Mathf.Rad2Deg * _orbit, Vector3.up) * establishing;
                    break;
                default:
                    _orbit = 0;
                    if (!b.HoldStart && _preHappyRunner != null && _shotClock < preRaceHappySeconds + preRaceSadSeconds)
                    {
                        var targetRunner = _shotClock < preRaceHappySeconds ? _preHappyRunner : (_preSadRunner ?? _preHappyRunner);
                        var ht = HeadOf(targetRunner);
                        var headPos = ht != null ? ht.position : focus;
                        var binder = BinderOf(targetRunner);
                        bool upright = binder != null && binder.IsUpright;
                        var facing = upright ? binder.FacingForward : FaceOf(targetRunner);
                        var off = ComputeFaceCloseupOffset(headPos, facing, upright, targetRunner.startSupine, targetRunner.startProne,
                                                           Odds.BodyOf(targetRunner) == "TONG", faceCloseupDist, faceCloseupTongDist, null, out look);
                        want = look + off;
                        _shotNow = Shot.PreRaceFace;
                        Subject = targetRunner;
                        cut = true;
                    }
                    else
                    {
                        want = focus + establishing;
                        _shotNow = Shot.Establishing;
                    }
                    break;
            }
            want.y = Mathf.Min(want.y, maxCameraHeight);
            float k = 1f - Mathf.Exp(-followSharpness * Time.unscaledDeltaTime);
            k = Mathf.Min(k, 1f - Mathf.Exp(-1.2f * Time.unscaledDeltaTime));
            _pos = cut ? want : Vector3.Lerp(_pos, want, k);
            _look = cut ? look : Vector3.Lerp(_look, look, k);
            _init = true;
            transform.position = _pos;
            transform.rotation = Quaternion.LookRotation(_look - _pos, Vector3.up);
        }
    }
}
