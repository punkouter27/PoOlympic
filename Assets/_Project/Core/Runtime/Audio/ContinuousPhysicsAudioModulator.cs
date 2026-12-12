using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #19 (Continuous Simulation-to-Audio Parameter Router):
    /// Continuously samples live MuJoCo athlete telemetry (<see cref="AthleteTelemetry"/>, <see cref="TensionMeter"/>,
    /// <see cref="BioLimitsRunner"/>, and <see cref="Weather"/>) to compute normalized real-time acoustic modulation
    /// signals driving <see cref="GranularContactSynth"/> and <see cref="AnimalVoiceSynth"/> calls.
    /// Zero allocations per frame, zero PhysX, read-only on simulation state.
    /// </summary>
    [DefaultExecutionOrder(171)]
    public sealed class ContinuousPhysicsAudioModulator : MonoBehaviour
    {
        public TensionMeter tension;
        public GranularContactSynth granular;

        public float ExertionLevel { get; private set; }
        public float UrgencyLevel { get; private set; }
        public float PeakSpeedMps { get; private set; }
        public float PeakFatigue { get; private set; }

        void Awake()
        {
            if (tension == null) tension = FindAnyObjectByType<TensionMeter>();
            if (granular == null) granular = FindAnyObjectByType<GranularContactSynth>();
        }

        /// <summary>Builds a continuous bioacoustic state snapshot for any specific athlete runner.</summary>
        public static AnimalVoiceSynth.SimAudioState BuildAthleteAudioState(PolicyRunner runner, float baseIntensity, float globalTension)
        {
            if (runner == null) return new AnimalVoiceSynth.SimAudioState(baseIntensity, 0f, 0f, globalTension);
            var tel = runner.GetComponent<AthleteTelemetry>();
            float fatigue = runner.BioLimits != null ? runner.BioLimits.PeakFatigue : (tel != null ? tel.Fatigue : 0f);
            float speed = tel != null ? tel.SpeedMps : 0f;
            float danger = tel != null && !float.IsNaN(tel.Confidence) ? Mathf.Clamp01(1f - tel.Confidence) : globalTension;
            return new AnimalVoiceSynth.SimAudioState(baseIntensity, fatigue, speed, Mathf.Max(danger, globalTension * 0.6f));
        }

        void Update()
        {
            float maxSpeed = 0f, maxFatigue = 0f, maxEffort = 0f;
            var all = AthleteTelemetry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var t = all[i];
                if (t == null || !t.Ready) continue;
                if (t.SpeedMps > maxSpeed) maxSpeed = t.SpeedMps;
                if (t.Effort > maxEffort) maxEffort = t.Effort;
                float fat = t.Runner != null && t.Runner.BioLimits != null ? t.Runner.BioLimits.PeakFatigue : t.Fatigue;
                if (fat > maxFatigue) maxFatigue = fat;
            }

            float k = 1f - Mathf.Exp(-6f * Time.unscaledDeltaTime);
            PeakSpeedMps = Mathf.Lerp(PeakSpeedMps, maxSpeed, k);
            PeakFatigue = Mathf.Lerp(PeakFatigue, maxFatigue, k);
            ExertionLevel = Mathf.Lerp(ExertionLevel, Mathf.Clamp01(maxEffort * 0.7f + maxFatigue * 0.3f), k);
            UrgencyLevel = Mathf.Lerp(UrgencyLevel, tension != null ? Mathf.Clamp01(tension.Tension) : 0f, k);
        }
    }
}
