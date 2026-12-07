using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace PoOlympic
{
    /// <summary>
    /// Items #1 (MegaLights / URP Forward+ Many-Light Rig) &amp; #2 (Lumen Lite / APV &amp; Atmosphere Scenario Blending).
    /// Render-only automated stadium lighting director:
    ///   - Orchestrates dynamic floodlight dimming, a tracking winner/leader spotlight, and a pooled Forward+ array of
    ///     transient camera-flash point lights synced to <see cref="CrowdDirector.FlashLevel"/>.
    ///   - Automatically blends lighting mood scenarios (DayClear / OvercastRain / NightFloodlight / CeremonyDim) from
    ///     live <see cref="Weather"/> and <see cref="IBroadcastBoard.BoardState"/>, invoking URP Adaptive Probe Volumes
    ///     scenario blending when configured and smoothly tinting <see cref="StadiumAtmosphere"/> as universal fallback.
    /// Zero PhysX, read-only on simulation state.
    /// </summary>
    [DefaultExecutionOrder(165)]
    public sealed class StadiumLightingDirector : MonoBehaviour
    {
        public enum LightingMood { DayClear, OvercastRain, NightFloodlight, CeremonyDim }

        public MonoBehaviour board; // IBroadcastBoard
        public StadiumAtmosphere atmosphere;
        public CrowdDirector crowd;
        public BroadcastDirector director;
        public TensionMeter tension;

        [Header("Forward+ Spotlight & Flash Array (Item #1)")]
        [Tooltip("Tracking spotlight that follows the leader / winner / podium.")]
        public Light heroSpot;
        [Tooltip("Pooled Forward+ point lights flashed across the stands on records and results.")]
        public Light[] flashStrobes;
        public float flashPeakIntensity = 18f;
        public float flashRange = 28f;
        public float spotHeight = 14f;
        public float spotIntensityLive = 12f;
        public float spotIntensityCeremony = 26f;

        [Header("Scenario Blending (Item #2 — APV / Atmosphere)")]
        public float moodBlendSpeed = 1.6f;
        public string apvDayScenario = "DayClear";
        public string apvRainScenario = "OvercastRain";
        public string apvCeremonyScenario = "CeremonyDim";

        public LightingMood ActiveMood { get; private set; } = LightingMood.DayClear;
        public float MoodBlend { get; private set; } = 1f;
        public int ActiveStrobeCount { get; private set; }

        IBroadcastBoard B => board as IBroadcastBoard;
        readonly System.Random _rng = new(1337);
        float[] _strobeTtl;
        float _strobeCooldown;
        LightingMood _prevMood = LightingMood.DayClear;
        Color _curSky, _curEq, _curGround;
        float _curAmbient = 1f;
        bool _initializedColors;

        void Awake()
        {
            if (atmosphere == null) atmosphere = FindAnyObjectByType<StadiumAtmosphere>();
            if (crowd == null) crowd = FindAnyObjectByType<CrowdDirector>();
            if (director == null) director = FindAnyObjectByType<BroadcastDirector>();
            if (tension == null) tension = FindAnyObjectByType<TensionMeter>();
            EnsureRigLights();
            SnapshotBaseColors();
        }

        void SnapshotBaseColors()
        {
            if (atmosphere != null)
            {
                _curSky = atmosphere.indoorSky;
                _curEq = atmosphere.indoorEquator;
                _curGround = atmosphere.indoorGround;
                _curAmbient = atmosphere.ambientIntensity;
            }
            else
            {
                _curSky = new Color(0.34f, 0.34f, 0.36f);
                _curEq = new Color(0.30f, 0.29f, 0.28f);
                _curGround = new Color(0.20f, 0.19f, 0.17f);
                _curAmbient = 1f;
            }
            _initializedColors = true;
        }

        /// <summary>Creates lightweight Forward+ spotlight + strobe pool children if not authored in the scene.</summary>
        public void EnsureRigLights(int strobeCount = 8)
        {
            if (heroSpot == null)
            {
                var go = new GameObject("HeroSpotLight");
                go.transform.SetParent(transform, false);
                heroSpot = go.AddComponent<Light>();
                heroSpot.type = LightType.Spot;
                heroSpot.spotAngle = 32f;
                heroSpot.innerSpotAngle = 14f;
                heroSpot.range = 42f;
                heroSpot.color = new Color(1f, 0.96f, 0.88f);
                heroSpot.intensity = 0f;
                heroSpot.shadows = LightShadows.None;
            }

            bool enableStrobes = SystemInfo.graphicsDeviceType != GraphicsDeviceType.OpenGLES3 || Application.isEditor;
            if (flashStrobes == null || flashStrobes.Length == 0)
            {
                int n = enableStrobes ? Math.Max(0, strobeCount) : 0;
                flashStrobes = new Light[n];
                for (int i = 0; i < n; i++)
                {
                    var go = new GameObject($"FlashStrobe_{i:00}");
                    go.transform.SetParent(transform, false);
                    float ang = i * (Mathf.PI * 2f / Math.Max(1, n));
                    go.transform.position = new Vector3(Mathf.Cos(ang) * 36f, 12f + (i % 3) * 3f, Mathf.Sin(ang) * 26f);
                    var l = go.AddComponent<Light>();
                    l.type = LightType.Point;
                    l.range = flashRange;
                    l.color = new Color(0.92f, 0.96f, 1f);
                    l.intensity = 0f;
                    l.shadows = LightShadows.None;
                    l.enabled = false;
                    flashStrobes[i] = l;
                }
            }
            _strobeTtl = new float[flashStrobes.Length];
        }

        /// <summary>Pure mood selection function (deterministic and unit-testable).</summary>
        public static LightingMood ResolveMood(BoardPhase phase, bool ceremonyActive, bool wetWeather, float tensionLevel)
        {
            if (ceremonyActive) return LightingMood.CeremonyDim;
            if (wetWeather) return LightingMood.OvercastRain;
            if (phase == BoardPhase.Result || tensionLevel >= 0.85f) return LightingMood.NightFloodlight;
            return LightingMood.DayClear;
        }

        public static (Color sky, Color eq, Color ground, float ambient) MoodPalette(LightingMood mood) => mood switch
        {
            LightingMood.OvercastRain => (new Color(0.24f, 0.27f, 0.32f), new Color(0.22f, 0.24f, 0.27f), new Color(0.15f, 0.16f, 0.18f), 0.82f),
            LightingMood.NightFloodlight => (new Color(0.22f, 0.25f, 0.34f), new Color(0.26f, 0.26f, 0.30f), new Color(0.18f, 0.17f, 0.16f), 0.92f),
            LightingMood.CeremonyDim => (new Color(0.12f, 0.14f, 0.20f), new Color(0.14f, 0.14f, 0.18f), new Color(0.10f, 0.10f, 0.12f), 0.60f),
            _ => (new Color(0.34f, 0.34f, 0.36f), new Color(0.30f, 0.29f, 0.28f), new Color(0.20f, 0.19f, 0.17f), 1.0f),
        };

        void Update()
        {
            if (!_initializedColors) SnapshotBaseColors();
            float dt = Time.unscaledDeltaTime;
            var phase = B != null ? B.BoardState : BoardPhase.Live;
            bool ceremony = director != null && director.ceremony != null && director.ceremony.ShowPodium;
            float t = tension != null ? tension.Tension : 0f;

            var targetMood = ResolveMood(phase, ceremony, Weather.Active && Weather.Wet, t);
            if (targetMood != ActiveMood)
            {
                _prevMood = ActiveMood;
                ActiveMood = targetMood;
                MoodBlend = 0f;
            }
            MoodBlend = Mathf.MoveTowards(MoodBlend, 1f, dt * moodBlendSpeed);

            ApplyMoodBlend(dt);
            UpdateHeroSpot(phase, ceremony, dt);
            UpdateFlashStrobes(dt);
        }

        void ApplyMoodBlend(float dt)
        {
            var (sky, eq, grd, amb) = MoodPalette(ActiveMood);
            float k = 1f - Mathf.Exp(-moodBlendSpeed * 2.5f * dt);
            _curSky = Color.Lerp(_curSky, sky, k);
            _curEq = Color.Lerp(_curEq, eq, k);
            _curGround = Color.Lerp(_curGround, grd, k);
            _curAmbient = Mathf.Lerp(_curAmbient, amb, k);

            if (atmosphere != null)
            {
                atmosphere.indoorSky = _curSky;
                atmosphere.indoorEquator = _curEq;
                atmosphere.indoorGround = _curGround;
                atmosphere.ambientIntensity = _curAmbient;
                if (atmosphere.indoor)   // outdoors the ambient comes from the skybox: only its intensity follows the mood
                {
                    RenderSettings.ambientSkyColor = _curSky * _curAmbient;
                    RenderSettings.ambientEquatorColor = _curEq * _curAmbient;
                    RenderSettings.ambientGroundColor = _curGround * _curAmbient;
                }
                RenderSettings.ambientIntensity = _curAmbient;
            }

            // URP Adaptive Probe Volumes scenario blending when an APV bake is active on the scene
            var prv = ProbeReferenceVolume.instance;
            if (prv != null && prv.isInitialized && prv.lightingScenario != null)
            {
                string want = ActiveMood switch
                {
                    LightingMood.OvercastRain => apvRainScenario,
                    LightingMood.CeremonyDim => apvCeremonyScenario,
                    _ => apvDayScenario,
                };
                if (!string.IsNullOrEmpty(want) && prv.lightingScenario != want)
                    prv.BlendLightingScenario(want, MoodBlend);
            }
        }

        void UpdateHeroSpot(BoardPhase phase, bool ceremony, float dt)
        {
            if (heroSpot == null) return;
            Transform target = null;
            if (director != null)
            {
                if (ceremony && director.podium != null) target = director.podium.LookAt;
                else if (phase == BoardPhase.Result && director.winnerProxy != null) target = director.winnerProxy;
                else if (director.leaderProxy != null) target = director.leaderProxy;
                else if (director.focusProxy != null) target = director.focusProxy;
            }

            float wantIntensity = ceremony ? spotIntensityCeremony : (phase == BoardPhase.Result ? spotIntensityCeremony * 0.75f : spotIntensityLive);
            heroSpot.intensity = Mathf.MoveTowards(heroSpot.intensity, target != null ? wantIntensity : 0f, dt * 30f);
            heroSpot.enabled = heroSpot.intensity > 0.05f;
            if (target != null)
            {
                Vector3 anchor = target.position + new Vector3(-3f, spotHeight, -4f);
                heroSpot.transform.position = Vector3.Lerp(heroSpot.transform.position, anchor, 1f - Mathf.Exp(-4f * dt));
                heroSpot.transform.LookAt(target.position + Vector3.up * 0.9f);
            }
        }

        void UpdateFlashStrobes(float dt)
        {
            if (flashStrobes == null || flashStrobes.Length == 0) return;
            float flash = crowd != null ? crowd.FlashLevel : 0f;
            _strobeCooldown -= dt;
            if (flash > 0.05f && _strobeCooldown <= 0f)
            {
                _strobeCooldown = Mathf.Lerp(0.24f, 0.04f, flash);
                int idx = _rng.Next(flashStrobes.Length);
                _strobeTtl[idx] = 0.08f + (float)_rng.NextDouble() * 0.06f;
                // scatter flash position slightly around the stadium bowl
                if (director != null && director.focusProxy != null && flashStrobes[idx] != null)
                {
                    float ang = (float)(_rng.NextDouble() * Math.PI * 2.0);
                    float rad = 22f + (float)_rng.NextDouble() * 18f;
                    flashStrobes[idx].transform.position = director.focusProxy.position + new Vector3(Mathf.Cos(ang) * rad, 9f + (float)_rng.NextDouble() * 8f, Mathf.Sin(ang) * rad);
                }
            }

            int active = 0;
            for (int i = 0; i < flashStrobes.Length; i++)
            {
                var l = flashStrobes[i];
                if (l == null) continue;
                if (_strobeTtl[i] > 0f)
                {
                    _strobeTtl[i] -= dt;
                    float env = Mathf.Clamp01(_strobeTtl[i] / 0.1f);
                    l.intensity = flashPeakIntensity * env * Mathf.Clamp01(0.4f + flash);
                    l.enabled = true;
                    active++;
                }
                else
                {
                    l.intensity = 0f;
                    l.enabled = false;
                }
            }
            ActiveStrobeCount = active;
        }
    }
}
