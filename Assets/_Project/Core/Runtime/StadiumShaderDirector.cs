using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #16 (Stadium Shader Global Director):
    /// Allocation-free bridge updating global URP shader properties (<c>_PoRainLevel</c>, <c>_PoWindDir</c>,
    /// <c>_PoSmokeDensity</c>, <c>_PoTensionGlow</c>) every frame from <see cref="Weather"/> and
    /// <see cref="TensionMeter"/> so glass refraction, fluid advection, volumetric smoke, and laser curtains react
    /// cohesively across every event scene. Zero PhysX, read-only on simulation state.
    /// </summary>
    [DefaultExecutionOrder(166)]
    public sealed class StadiumShaderDirector : MonoBehaviour
    {
        public TensionMeter tension;
        [Range(0f, 1.5f)] public float baseSmokeDensity = 0.65f;

        static readonly int RainLevelId = Shader.PropertyToID("_PoRainLevel");
        static readonly int WindDirId = Shader.PropertyToID("_PoWindDir");
        static readonly int SmokeDensityId = Shader.PropertyToID("_PoSmokeDensity");
        static readonly int TensionGlowId = Shader.PropertyToID("_PoTensionGlow");

        public float RainLevel { get; private set; }
        public float TensionGlow { get; private set; }

        void Awake()
        {
            if (tension == null) tension = FindAnyObjectByType<TensionMeter>();
        }

        void OnDisable()
        {
            Shader.SetGlobalFloat(RainLevelId, 0f);
            Shader.SetGlobalFloat(TensionGlowId, 0f);
        }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            float wantRain = Weather.Active && Weather.Wet ? Mathf.Clamp01(Weather.RainMm / (Weather.WetRainMm * 2f) + 0.35f) : 0f;
            float wantTension = tension != null ? Mathf.Clamp01(tension.Tension) : 0f;
            float k = 1f - Mathf.Exp(-4f * dt);

            RainLevel = Mathf.Lerp(RainLevel, wantRain, k);
            TensionGlow = Mathf.Lerp(TensionGlow, wantTension, k);

            float windRad = (Weather.Active ? Weather.WindFromDeg : 35f) * Mathf.Deg2Rad;
            float windSpd = Weather.Active ? Weather.WindMps : 1.5f;
            var windVec = new Vector4(-Mathf.Cos(windRad), -Mathf.Sin(windRad), windSpd, 0f);

            Shader.SetGlobalFloat(RainLevelId, RainLevel);
            Shader.SetGlobalVector(WindDirId, windVec);
            Shader.SetGlobalFloat(SmokeDensityId, baseSmokeDensity + RainLevel * 0.25f);
            Shader.SetGlobalFloat(TensionGlowId, TensionGlow);
        }
    }
}
