using System;
using System.Collections.Generic;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Cloud AI routing policy (default: Azure OpenAI / Azure AI Speech / Azure App Insights;
    /// Google fallback strictly when Azure lacks a required modality or cost tier).
    /// </summary>
    public sealed class AzureCloudAiPolicy
    {
        public string Provider { get; set; } = "Azure";
        public string InferenceService { get; set; } = "AzureOpenAI";
        public string SpeechService { get; set; } = "AzureAISpeech";
        public string TelemetryService { get; set; } = "AzureAppInsights";
        public string FallbackProvider { get; set; } = "Google";
        public bool FallbackOnlyOnCapabilityOrCostGap { get; set; } = true;

        public string SelectEndpoint(bool azureSupportsModality, bool azureWithinCostTier) =>
            (!FallbackOnlyOnCapabilityOrCostGap || (azureSupportsModality && azureWithinCostTier))
                ? Provider
                : FallbackProvider;
    }

    public enum WeatherPreset { Clear, GoldenHour, Overcast, Rain }
    public enum QualityTier { Mobile, UrpBalanced, High }
    public enum RuleAlertSeverity { None, Info, Warning, Fault }

    // --- [01] GPU-Composited Event & Meet Card Deck ---
    public readonly struct EventDeckCardState
    {
        public readonly Vector2 TranslatePx;
        public readonly float Scale;
        public readonly float Opacity;

        public EventDeckCardState(Vector2 translatePx, float scale, float opacity)
        {
            TranslatePx = translatePx;
            Scale = scale;
            Opacity = opacity;
        }
    }

    public static class EventDeckMotion
    {
        public static EventDeckCardState Evaluate(int cardIndex, int selectedIndex, float animAlpha01)
        {
            float t = Mathf.Clamp01(animAlpha01);
            float eased = 1f - Mathf.Pow(1f - t, 3f);
            float delta = cardIndex - selectedIndex;
            bool selected = cardIndex == selectedIndex;
            return new EventDeckCardState(
                new Vector2(delta * 12f * (1f - eased), selected ? -4f * eased : 0f),
                selected ? Mathf.Lerp(0.98f, 1.03f, eased) : 0.98f,
                selected ? 1f : Mathf.Lerp(0.76f, 0.86f, eased));
        }
    }

    // --- [02] Micro-Leaderboard & Photo-Finish Ticker ---
    public readonly struct MicroLeaderboardSlot
    {
        public readonly int LaneIndex;
        public readonly int Rank;
        public readonly float ProgressM;
        public readonly float TranslateYPx;
        public readonly float Opacity;

        public MicroLeaderboardSlot(int laneIndex, int rank, float progressM, float translateYPx, float opacity)
        {
            LaneIndex = laneIndex;
            Rank = rank;
            ProgressM = progressM;
            TranslateYPx = translateYPx;
            Opacity = opacity;
        }
    }

    public static class MicroLeaderboardTicker
    {
        public static MicroLeaderboardSlot[] ComputeSlots(float[] progressByLaneM, float rowHeightPx = 30f)
        {
            int n = progressByLaneM?.Length ?? 0;
            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;

            Array.Sort(order, (a, b) =>
            {
                int cmp = progressByLaneM[b].CompareTo(progressByLaneM[a]);
                return cmp != 0 ? cmp : a.CompareTo(b);
            });

            var slots = new MicroLeaderboardSlot[n];
            for (int rankIdx = 0; rankIdx < n; rankIdx++)
            {
                int lane = order[rankIdx];
                slots[lane] = new MicroLeaderboardSlot(lane, rankIdx + 1, progressByLaneM[lane], rankIdx * rowHeightPx, rankIdx < 3 ? 1f : 0.82f);
            }
            return slots;
        }
    }

    // --- [03] Rule-Based Telemetry & Brain Alert Pill (AI Archetype 1: Rule-based logic) ---
    public sealed class RuleAlertState
    {
        public RuleAlertSeverity Severity { get; }
        public bool Expanded => ActiveCodes.Count > 0;
        public IReadOnlyList<string> ActiveCodes { get; }
        public string Summary => ActiveCodes.Count == 0 ? "OK" : string.Join(" · ", ActiveCodes);

        public RuleAlertState(RuleAlertSeverity severity, List<string> activeCodes)
        {
            Severity = severity;
            ActiveCodes = activeCodes;
        }
    }

    public static class TelemetryRuleEvaluator
    {
        public static RuleAlertState Evaluate(float heightM, float homeHeightM, float maxTorqueRatio, float stallSec, bool localBrainValid)
        {
            var codes = new List<string>(4);
            var sev = RuleAlertSeverity.None;

            if (!localBrainValid)
            {
                codes.Add("BRAIN_INVALID");
                sev = RuleAlertSeverity.Fault;
            }
            if (homeHeightM > 0.05f && heightM < homeHeightM * 0.55f)
            {
                codes.Add("FALL_BELOW_0.55x");
                sev = RuleAlertSeverity.Fault;
            }
            if (maxTorqueRatio > 0.90f)
            {
                codes.Add("TORQUE_HIGH");
                if (sev < RuleAlertSeverity.Warning) sev = RuleAlertSeverity.Warning;
            }
            if (stallSec >= 2.0f)
            {
                codes.Add("STALL_WATCHDOG");
                if (sev < RuleAlertSeverity.Warning) sev = RuleAlertSeverity.Warning;
            }
            return new RuleAlertState(sev, codes);
        }
    }

    // --- [04] Safe-Area Settings, Weather & Quality Drawer ---
    public static class SafeAreaDrawerMotion
    {
        public static float ComputeTranslateX(bool open, float alpha01, float widthPx = 320f)
        {
            float t = Mathf.Clamp01(alpha01);
            float eased = 1f - Mathf.Pow(1f - t, 3f);
            float target = open ? eased : (1f - eased);
            return (1f - target) * widthPx;
        }
    }

    public sealed class StadiumVisualSettings
    {
        public WeatherPreset Weather { get; set; } = WeatherPreset.Clear;
        public QualityTier Quality { get; set; } = QualityTier.UrpBalanced;
        public float SimSpeed { get; set; } = 1.0f;
        public bool AudioEnabled { get; set; } = true;
        public float ClampedSimSpeed => Mathf.Clamp(SimSpeed, 0.5f, 20.0f);
    }

    // --- [05] Priority-Scored Broadcast Spotlight & Tension Rail (AI Archetype 2: Priority scoring) ---
    public readonly struct LanePriorityInput
    {
        public readonly int LaneIndex;
        public readonly float DistanceToLeaderM;
        public readonly float EloUpsetDelta;
        public readonly float DangerTilt01;
        public readonly float TorquePeak01;

        public LanePriorityInput(int laneIndex, float distanceToLeaderM, float eloUpsetDelta, float dangerTilt01, float torquePeak01)
        {
            LaneIndex = laneIndex;
            DistanceToLeaderM = distanceToLeaderM;
            EloUpsetDelta = eloUpsetDelta;
            DangerTilt01 = dangerTilt01;
            TorquePeak01 = torquePeak01;
        }
    }

    public sealed class BroadcastSpotlightResult
    {
        public int FocusLane { get; }
        public float Tension01 { get; }
        public float NeedleAngleDeg { get; }
        public float[] LaneWeights { get; }

        public BroadcastSpotlightResult(int focusLane, float tension01, float[] laneWeights)
        {
            FocusLane = focusLane;
            Tension01 = tension01;
            NeedleAngleDeg = Mathf.Lerp(-60f, 60f, tension01);
            LaneWeights = laneWeights;
        }
    }

    public static class BroadcastPriorityScorer
    {
        public static BroadcastSpotlightResult Score(LanePriorityInput[] inputs)
        {
            int n = inputs?.Length ?? 0;
            var weights = new float[n];
            int focus = 0;
            float best = -1f;
            float maxT = 0f;

            for (int i = 0; i < n; i++)
            {
                var x = inputs[i];
                float gap = Mathf.Clamp01(1f - (x.DistanceToLeaderM / 4f));
                float upset = Mathf.Clamp01(Mathf.Abs(x.EloUpsetDelta) / 40f);
                float tilt = Mathf.Clamp01(x.DangerTilt01);
                float torque = Mathf.Clamp01(x.TorquePeak01);
                float w = 0.35f * gap + 0.25f * upset + 0.20f * tilt + 0.20f * torque;
                weights[i] = w;
                if (w > maxT) maxT = w;
                if (w > best) { best = w; focus = x.LaneIndex; }
            }
            return new BroadcastSpotlightResult(focus, Mathf.Clamp01(maxT), weights);
        }
    }

    // --- [06] Biomechanical Radar Metrics ---
    public readonly struct BioRadarMetrics
    {
        public readonly float Stability01;
        public readonly float TorqueHeadroom01;
        public readonly float Speed01;
        public readonly float EloNormalized01;

        public BioRadarMetrics(float stability01, float torqueHeadroom01, float speed01, float eloNormalized01)
        {
            Stability01 = stability01;
            TorqueHeadroom01 = torqueHeadroom01;
            Speed01 = speed01;
            EloNormalized01 = eloNormalized01;
        }

        public static BioRadarMetrics Compute(float uprightDot01, float maxTorqueRatio, float speedMps, float elo) =>
            new(
                Mathf.Clamp01(uprightDot01),
                Mathf.Clamp01(1f - maxTorqueRatio),
                Mathf.Clamp01(speedMps / 6f),
                Mathf.Clamp01((elo - 800f) / 600f));
    }

    // --- [07] Path & Goal-Planning Lookahead Chevrons (AI Archetype 3: Path/goal planning) ---
    public readonly struct LookaheadWaypoint
    {
        public readonly Vector3 PositionM;
        public readonly float TargetYawRad;
        public readonly float TargetSpeedMps;
        public readonly float SlopeDeg;

        public LookaheadWaypoint(Vector3 positionM, float targetYawRad, float targetSpeedMps, float slopeDeg)
        {
            PositionM = positionM;
            TargetYawRad = targetYawRad;
            TargetSpeedMps = targetSpeedMps;
            SlopeDeg = slopeDeg;
        }
    }

    public static class LookaheadTrajectoryPlanner
    {
        public const float MaxRampSlopeDeg = 8.0f;

        public static LookaheadWaypoint[] Plan(string eventKey, Vector3 currentPosM, float currentYawRad, int horizonSteps = 6)
        {
            int steps = Mathf.Clamp(horizonSteps, 1, 24);
            bool slalom = eventKey != null && eventKey.IndexOf("Slalom", StringComparison.OrdinalIgnoreCase) >= 0;
            bool ramp = eventKey != null && eventKey.IndexOf("Ramp", StringComparison.OrdinalIgnoreCase) >= 0;
            float slopeDeg = ramp ? MaxRampSlopeDeg : 0f;
            float stepM = 0.85f;
            float speed = slalom ? 3.2f : (ramp ? 2.6f : 3.8f);
            var outPath = new LookaheadWaypoint[steps];

            for (int s = 1; s <= steps; s++)
            {
                float x = currentPosM.x + s * stepM;
                float z = slalom ? currentPosM.z + Mathf.Sin(x * 0.9f) * 0.75f : currentPosM.z;
                float y = ramp ? currentPosM.y + s * stepM * Mathf.Tan(slopeDeg * Mathf.Deg2Rad) : currentPosM.y;
                float yaw = slalom ? Mathf.Atan2(Mathf.Cos(x * 0.9f) * 0.9f * 0.75f, 1f) : currentYawRad;
                outPath[s - 1] = new LookaheadWaypoint(new Vector3(x, y, z), yaw, speed, slopeDeg);
            }
            return outPath;
        }
    }

    // --- [08] Lightweight-Memory Rivalry Ring Buffer (AI Archetype 4: Lightweight memory) ---
    public readonly struct MatchMemoryEntry
    {
        public readonly string EventKey;
        public readonly string WinnerId;
        public readonly string RunnerUpId;
        public readonly float FallHotspotXM;
        public readonly bool HadUpset;

        public MatchMemoryEntry(string eventKey, string winnerId, string runnerUpId, float fallHotspotXM, bool hadUpset)
        {
            EventKey = eventKey;
            WinnerId = winnerId;
            RunnerUpId = runnerUpId;
            FallHotspotXM = fallHotspotXM;
            HadUpset = hadUpset;
        }
    }

    public sealed class RivalryMemoryRing
    {
        public const int Capacity = 250;
        readonly List<MatchMemoryEntry> _entries = new(Capacity);
        int _writeIdx;

        public int Count => _entries.Count;

        public void Record(MatchMemoryEntry entry)
        {
            if (_entries.Count < Capacity) _entries.Add(entry);
            else _entries[_writeIdx] = entry;
            _writeIdx = (_writeIdx + 1) % Capacity;
        }

        public int HeadToHeadWins(string athleteA, string athleteB)
        {
            int wins = 0;
            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                if (string.Equals(e.WinnerId, athleteA, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(e.RunnerUpId, athleteB, StringComparison.OrdinalIgnoreCase))
                    wins++;
            }
            return wins;
        }

        public string BuildAzureRecapPrompt(AzureCloudAiPolicy policy)
        {
            string provider = policy.SelectEndpoint(true, true);
            if (_entries.Count == 0) return $"[{provider}/{policy.InferenceService}] No heats recorded.";
            var last = _entries.Count < Capacity ? _entries[^1] : _entries[(_writeIdx + Capacity - 1) % Capacity];
            return $"[{provider}/{policy.InferenceService}] Recap {last.EventKey}: winner={last.WinnerId}, runner_up={last.RunnerUpId}, upset={last.HadUpset}, count={_entries.Count}";
        }
    }

    // --- [09] Zero-Reflow /diag Sparkline Ring Buffer & Replay Scrubber ---
    public sealed class DiagRingSparkline
    {
        public const int MaxSamples = 120;
        readonly float[] _buf = new float[MaxSamples];
        int _count;
        int _writeIdx;

        public int Count => _count;

        public void Push(float valueMs)
        {
            float safe = float.IsNaN(valueMs) || float.IsInfinity(valueMs) ? 0f : Mathf.Max(0f, valueMs);
            _buf[_writeIdx] = safe;
            _writeIdx = (_writeIdx + 1) % MaxSamples;
            if (_count < MaxSamples) _count++;
        }

        public float Average()
        {
            if (_count == 0) return 0f;
            double sum = 0;
            for (int i = 0; i < _count; i++) sum += _buf[i];
            return (float)(sum / _count);
        }

        public static float ClampScrubber01(float raw) =>
            float.IsNaN(raw) || float.IsInfinity(raw) ? 0f : Mathf.Clamp01(raw);
    }

    // --- [10] Background ML/RL Shadow-Eval Coordinator (local ONNX brains only, AI Archetype 5) ---
    public sealed class ShadowBrainEvalCoordinator
    {
        public const string LocalBrainsDir = "Assets/_Project/RL_Models/Brains/";
        public string ActiveBrainId { get; private set; } = "none";
        public string CandidateBrainId { get; private set; } = "";
        public bool CandidateVerified { get; private set; }
        public bool CandidateBeatsActive { get; private set; }
        public float ActiveMeanReward { get; private set; }
        public float CandidateMeanReward { get; private set; }

        public bool StageCandidate(string candidateId, string assetPath, bool obsActionMatch, float meanReward, int rollouts)
        {
            CandidateBrainId = candidateId;
            CandidateMeanReward = meanReward;
            bool localPathOk = !string.IsNullOrEmpty(assetPath) && assetPath.Replace('\\', '/').StartsWith(LocalBrainsDir, StringComparison.OrdinalIgnoreCase);
            CandidateVerified = localPathOk && obsActionMatch;
            CandidateBeatsActive = CandidateVerified && rollouts >= 5 && meanReward > ActiveMeanReward;
            return CandidateVerified;
        }

        public bool TryHotSwap()
        {
            if (!CandidateVerified || !CandidateBeatsActive) return false;
            ActiveBrainId = CandidateBrainId;
            ActiveMeanReward = CandidateMeanReward;
            CandidateBeatsActive = false;
            return true;
        }

        public string BuildTelemetryJson(AzureCloudAiPolicy policy) =>
            $"{{\"provider\":\"{policy.SelectEndpoint(true, true)}\",\"telemetry\":\"{policy.TelemetryService}\",\"active\":\"{ActiveBrainId}\",\"candidate\":\"{CandidateBrainId}\",\"verified\":{CandidateVerified.ToString().ToLowerInvariant()}}}";
    }

    // --- [11] Refractive Glass Budget ---
    public sealed class GlassRefractionBudget
    {
        public float Ior { get; set; } = 1.45f;
        public int MaxTranslucentPasses { get; set; } = 1;
        public float EstimatedGpuMs { get; set; } = 0.35f;

        public bool IsWithinBudget(float budgetMs = 0.5f) =>
            MaxTranslucentPasses <= 1 && EstimatedGpuMs <= budgetMs && Ior >= 1f && Ior <= 2.5f;
    }

    // --- [12] Water-Jump & Rain-Puddle Fluid Advection Surface ---
    public sealed class FluidAdvectionSurface
    {
        public const int GridSize = 32;
        float[] _h = new float[GridSize * GridSize];
        readonly float[] _v = new float[GridSize * GridSize];
        float[] _next = new float[GridSize * GridSize];

        public void InjectFootImpulse(float u, float v, float impulseN)
        {
            int x = Mathf.Clamp(Mathf.RoundToInt(u * (GridSize - 1)), 1, GridSize - 2);
            int y = Mathf.Clamp(Mathf.RoundToInt(v * (GridSize - 1)), 1, GridSize - 2);
            _v[y * GridSize + x] -= Mathf.Clamp(impulseN / 500f, -0.5f, 0.5f);
        }

        public void Step(float dt)
        {
            float d = Mathf.Clamp(dt, 0f, 0.033f);
            for (int y = 1; y < GridSize - 1; y++)
            {
                for (int x = 1; x < GridSize - 1; x++)
                {
                    int i = y * GridSize + x;
                    float lap = (_h[i - 1] + _h[i + 1] + _h[i - GridSize] + _h[i + GridSize]) * 0.25f - _h[i];
                    _v[i] = (_v[i] + lap * 12f * d) * 0.96f;
                    _next[i] = Mathf.Clamp(_h[i] + _v[i] * d, -0.5f, 0.5f);
                }
            }
            (_h, _next) = (_next, _h);
        }

        public float MaxAbsHeight
        {
            get
            {
                float max = 0f;
                for (int i = 0; i < _h.Length; i++) max = Mathf.Max(max, Mathf.Abs(_h[i]));
                return max;
            }
        }

        public void WriteToPixels(Color32[] dst)
        {
            if (dst == null || dst.Length < _h.Length) return;
            for (int i = 0; i < _h.Length; i++)
            {
                byte shade = (byte)Mathf.Clamp(Mathf.RoundToInt(128f + _h[i] * 250f), 0, 255);
                dst[i] = new Color32((byte)(shade / 2), (byte)(shade * 0.85f), 255, 190);
            }
        }
    }

    // --- [13] Volumetric Starter-Gun & Dust Smoke Plumes ---
    public sealed class SmokePlumeSim
    {
        public const int MaxParticles = 2000;
        struct Particle { public Vector3 Pos, Vel; public float Age, Life; }
        readonly List<Particle> _particles = new(256);

        public int ActiveCount => _particles.Count;

        public void EmitBurst(Vector3 origin, int count, float speedScale = 1f)
        {
            for (int i = 0; i < count && _particles.Count < MaxParticles; i++)
            {
                float ang = i * 2.39996f;
                _particles.Add(new Particle
                {
                    Pos = origin,
                    Vel = new Vector3(Mathf.Cos(ang) * 0.8f, 1.4f + (i % 5) * 0.25f, Mathf.Sin(ang) * 0.8f) * speedScale,
                    Age = 0f,
                    Life = 1.8f + (i % 4) * 0.35f,
                });
            }
        }

        public void Step(float dt, Vector3 windMps)
        {
            float d = Mathf.Clamp(dt, 0f, 0.05f);
            for (int i = _particles.Count - 1; i >= 0; i--)
            {
                var p = _particles[i];
                p.Age += d;
                if (p.Age >= p.Life) { _particles.RemoveAt(i); continue; }
                var curl = new Vector3(Mathf.Sin(p.Pos.y * 1.7f + p.Age) * 0.6f, 0.35f, Mathf.Cos(p.Pos.x * 1.7f + p.Age) * 0.6f);
                p.Vel = Vector3.Lerp(p.Vel, windMps * 0.45f + curl, d * 2.5f);
                p.Pos += p.Vel * d;
                _particles[i] = p;
            }
        }
    }

    // --- [14] PhysX-Free Softbody Sandpit Indent Grid (pairs with VerletClothRibbon.cs) ---
    public sealed class SandpitSoftbodyIndent
    {
        public const int Size = 16;
        public static bool UsesPhysX => false;
        readonly float[] _depthM = new float[Size * Size];

        public void StampFoot(float u, float v, float forceN)
        {
            int x = Mathf.Clamp(Mathf.RoundToInt(u * (Size - 1)), 0, Size - 1);
            int y = Mathf.Clamp(Mathf.RoundToInt(v * (Size - 1)), 0, Size - 1);
            _depthM[y * Size + x] = Mathf.Min(0.12f, _depthM[y * Size + x] + Mathf.Clamp(forceN / 25000f, 0f, 0.08f));
        }

        public float GetDepth(int x, int y) => _depthM[Mathf.Clamp(y, 0, Size - 1) * Size + Mathf.Clamp(x, 0, Size - 1)];
    }

    // --- [15] Actuator Torque-Heat Rim Shader Packer ---
    public static class TorqueHeatRimPacker
    {
        public static void Pack(float[] torqueRatios, float[] outRimIntensity, out float heatHaze01)
        {
            int n = Mathf.Min(torqueRatios.Length, outRimIntensity.Length);
            float maxLoad = 0f;
            for (int i = 0; i < n; i++)
            {
                float load = Mathf.Clamp01(Mathf.Abs(torqueRatios[i]));
                outRimIntensity[i] = Mathf.Clamp01((load - 0.45f) / 0.55f);
                if (load > maxLoad) maxLoad = load;
            }
            heatHaze01 = Mathf.Clamp01((maxLoad - 0.70f) / 0.30f);
        }
    }

    // --- [16] Stadium Weather LUT & Modular Prop Counts ---
    public readonly struct StadiumWeatherLut
    {
        public readonly int CrowdInstances;
        public readonly int BannerInstances;
        public readonly int HurdleInstances;
        public readonly float TrackRoughness;
        public readonly float SunIntensity;
        public readonly float Haze01;

        public StadiumWeatherLut(int crowd, int banners, int hurdles, float roughness, float sun, float haze)
        {
            CrowdInstances = crowd;
            BannerInstances = banners;
            HurdleInstances = hurdles;
            TrackRoughness = roughness;
            SunIntensity = sun;
            Haze01 = haze;
        }

        public static StadiumWeatherLut Build(string eventKey, WeatherPreset weather)
        {
            bool hurdle = eventKey != null && (eventKey.Contains("Hurdle") || eventKey.Contains("Steeplechase"));
            int crowd = eventKey != null && eventKey.Contains("Terminal") ? 640 : 480;
            return weather switch
            {
                WeatherPreset.Rain => new StadiumWeatherLut(crowd, 28, hurdle ? 16 : 0, 0.24f, 1.05f, 0.58f),
                WeatherPreset.Overcast => new StadiumWeatherLut(crowd, 24, hurdle ? 16 : 0, 0.54f, 1.45f, 0.36f),
                WeatherPreset.GoldenHour => new StadiumWeatherLut(crowd, 26, hurdle ? 16 : 0, 0.58f, 2.65f, 0.24f),
                _ => new StadiumWeatherLut(crowd, 24, hurdle ? 16 : 0, 0.62f, 2.20f, 0.12f),
            };
        }
    }

    // --- [17] Velocity-Scaled Granular Contact Modulator ---
    public readonly struct GranularContactCue
    {
        public readonly float GrainRateHz;
        public readonly float PitchScale;
        public readonly float GainDb;
        public readonly float FilterCutoffHz;

        public GranularContactCue(float grainRateHz, float pitchScale, float gainDb, float filterCutoffHz)
        {
            GrainRateHz = grainRateHz;
            PitchScale = pitchScale;
            GainDb = gainDb;
            FilterCutoffHz = filterCutoffHz;
        }

        public static GranularContactCue Compute(float impulseN, float slipMps, Surface surface)
        {
            float imp = Mathf.Clamp01(impulseN / 800f);
            float slip = Mathf.Clamp01(Mathf.Abs(slipMps) / 4f);
            float m = Mathf.Max(imp, slip);
            float sp = surface == Surface.Metal ? 1.35f : (surface == Surface.Glass ? 1.55f : 1.0f);
            return new GranularContactCue(8f + 56f * m, sp * (0.88f + 0.30f * imp), -32f + 30f * imp, 450f + 4350f * m);
        }
    }

    // --- [18] Animal Mascot Vocal Router (integrates with AnimalVoiceSynth + Azure TTS) ---
    public readonly struct MascotVocalRoute
    {
        public readonly AnimalVoiceSynth.Species Species;
        public readonly AnimalVoiceSynth.CallKind CallKind;
        public readonly string CloudTtsRoute;

        public MascotVocalRoute(AnimalVoiceSynth.Species species, AnimalVoiceSynth.CallKind callKind, string cloudTtsRoute)
        {
            Species = species;
            CallKind = callKind;
            CloudTtsRoute = cloudTtsRoute;
        }

        public static MascotVocalRoute Resolve(string characterId, float tension01, AzureCloudAiPolicy policy, bool azureSupportsVoice = true)
        {
            var species = AnimalVoiceSynth.SpeciesOf(characterId);
            var call = tension01 > 0.8f
                ? AnimalVoiceSynth.CallKind.DangerAlarm
                : (tension01 > 0.55f ? AnimalVoiceSynth.CallKind.EffortGrunt : AnimalVoiceSynth.CallKind.LeadTaunt);
            return new MascotVocalRoute(species, call, policy.SelectEndpoint(azureSupportsVoice, true));
        }
    }

    // --- [19] Gust-Field Aero-Whoosh & Turntable Doppler ---
    public readonly struct AeroDopplerCue
    {
        public readonly float BandpassHz;
        public readonly float QFactor;
        public readonly float DopplerRatio;
        public readonly float Gain;

        public AeroDopplerCue(float bandpassHz, float qFactor, float dopplerRatio, float gain)
        {
            BandpassHz = bandpassHz;
            QFactor = qFactor;
            DopplerRatio = dopplerRatio;
            Gain = gain;
        }

        public static AeroDopplerCue Compute(float windMps, float turntableOmegaRadS, float relSpeedMps)
        {
            float air = Mathf.Abs(windMps) + Mathf.Abs(turntableOmegaRadS) * 2.5f;
            float rel = Mathf.Clamp(relSpeedMps, -40f, 40f);
            return new AeroDopplerCue(Mathf.Clamp(180f + air * 65f, 180f, 2800f), Mathf.Clamp(1.2f + Mathf.Abs(turntableOmegaRadS) * 0.4f, 1.2f, 5.5f), 343f / (343f - rel), Mathf.Clamp(air / 18f, 0f, 0.85f));
        }
    }

    // --- [20] Dynamic Crowd Excitement & Open-Air Stadium Acoustics ---
    public readonly struct CrowdAcousticsCue
    {
        public readonly float MurmurGain;
        public readonly float RoarGain;
        public readonly float SlapbackDelayMs;
        public readonly float ReverbWetMix;

        public CrowdAcousticsCue(float murmurGain, float roarGain, float slapbackDelayMs, float reverbWetMix)
        {
            MurmurGain = murmurGain;
            RoarGain = roarGain;
            SlapbackDelayMs = slapbackDelayMs;
            ReverbWetMix = reverbWetMix;
        }

        public static CrowdAcousticsCue Compute(float tension01, float cameraDistM, WeatherPreset weather)
        {
            float t = Mathf.Clamp01(tension01);
            float d = Mathf.Clamp(cameraDistM, 2f, 120f);
            float wetBoost = weather == WeatherPreset.Rain ? 0.09f : 0f;
            return new CrowdAcousticsCue(0.18f + 0.24f * t, 0.02f + 0.88f * t * t, Mathf.Clamp(35f + d * 1.4f, 35f, 220f), Mathf.Clamp(0.12f + (d / 160f) * 0.25f + wetBoost, 0.10f, 0.48f));
        }
    }

    /// <summary>
    /// Shared live runtime hub wired into BroadcastHud, MainMenuController, BroadcastDirector,
    /// ImpactFx, StadiumAtmosphere, and ArenaAudio (Domain-Reload-Disabled safe).
    /// </summary>
    public static class PoOlympicLiveHub
    {
        public static AzureCloudAiPolicy CloudPolicy { get; private set; } = new();
        public static RivalryMemoryRing Rivalries { get; private set; } = new();
        public static DiagRingSparkline SimSparkline { get; private set; } = new();
        public static DiagRingSparkline InfSparkline { get; private set; } = new();
        public static ShadowBrainEvalCoordinator ShadowEval { get; private set; } = new();
        public static FluidAdvectionSurface Fluid { get; private set; } = new();
        public static SmokePlumeSim Smoke { get; private set; } = new();
        public static SandpitSoftbodyIndent Sand { get; private set; } = new();
        public static GlassRefractionBudget GlassBudget { get; private set; } = new();

        public static BroadcastSpotlightResult LatestSpotlight { get; set; }
        public static RuleAlertState LatestAlert { get; set; }
        public static LookaheadWaypoint[] LatestLookahead { get; set; } = Array.Empty<LookaheadWaypoint>();
        public static float LatestHeatHaze01 { get; set; }
        public static StadiumWeatherLut LatestWeatherLut { get; set; } = StadiumWeatherLut.Build("", WeatherPreset.Clear);
        public static GranularContactCue LatestGranularCue { get; set; }
        public static MascotVocalRoute LatestMascotRoute { get; set; }
        public static string LatestRecapLine { get; set; } = "";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset()
        {
            CloudPolicy = new AzureCloudAiPolicy();
            Rivalries = new RivalryMemoryRing();
            SimSparkline = new DiagRingSparkline();
            InfSparkline = new DiagRingSparkline();
            ShadowEval = new ShadowBrainEvalCoordinator();
            Fluid = new FluidAdvectionSurface();
            Smoke = new SmokePlumeSim();
            Sand = new SandpitSoftbodyIndent();
            GlassBudget = new GlassRefractionBudget();
            LatestSpotlight = null;
            LatestAlert = null;
            LatestLookahead = Array.Empty<LookaheadWaypoint>();
            LatestHeatHaze01 = 0f;
            LatestWeatherLut = StadiumWeatherLut.Build("", WeatherPreset.Clear);
            LatestGranularCue = default;
            LatestMascotRoute = default;
            LatestRecapLine = "";
        }
    }
}
