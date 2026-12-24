using System;
using System.Collections.Generic;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Advanced procedural bioacoustic animal sound synthesizer for the PoOlympics agents.
    /// Physically inspired procedural animal vocalization engine assigning every agent a distinctive biological voice:
    ///   - MATT    → Lion / Red Stag   (subharmonic chest roar, low pharyngeal formants, powerful bellow)
    ///   - ZOMBIE  → Raven / Hyena     (AM-rattled harsh caw, turbulent glottal rasp, nasal cackle)
    ///   - GRANDMA → Songbird / Owl    (dual-syrinx melodic FM warble &amp; breathy owl hoot)
    ///   - KIM     → Cheetah / Falcon  (high-velocity staccato chirrup &amp; downward hawk keen)
    /// Every call is dynamically shaped by continuous simulation parameters (intensity, fatigue, speed, danger) using
    /// dual-oscillator syrinx FM, subharmonic roughness, aspiration turbulence, and cascaded biquad formant resonators.
    /// Zero external WAVs, zero Instantiate/Destroy, deterministic and cached for sub-millisecond playback latency.
    /// </summary>
    public static class AnimalVoiceSynth
    {
        public enum Species { LionStag, RavenHyena, SongbirdOwl, CheetahFalcon, OtterPup, BearWalrus }
        public enum CallKind { EffortGrunt, DangerAlarm, ImpactYelp, LeadTaunt, VictoryCall, SadWhimper }

        public readonly struct SimAudioState
        {
            public readonly float Intensity;  // 0..1 impact / excitement level
            public readonly float Fatigue;    // 0..1 biomechanical tiredness (adds breathiness & lowers F0)
            public readonly float SpeedMps;   // 0..8 athlete speed (tightens call rhythm & raises pitch)
            public readonly float Danger;     // 0..1 balance danger (increases vibrato / FM instability)

            public SimAudioState(float intensity, float fatigue = 0f, float speedMps = 0f, float danger = 0f)
            {
                Intensity = Mathf.Clamp01(intensity);
                Fatigue = Mathf.Clamp01(fatigue);
                SpeedMps = Mathf.Clamp(speedMps, 0f, 10f);
                Danger = Mathf.Clamp01(danger);
            }
        }

        public const int SampleRate = 22050;
        static readonly Dictionary<int, AudioClip> ClipCache = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => ClipCache.Clear();

        /// <summary>Maps each PoOlympics agent ID deterministically to its procedural animal species.</summary>
        public static Species SpeciesOf(string characterId)
        {
            string id = CharacterVoiceSynth.NormalizeId(characterId);
            return id switch
            {
                "MATT" => Species.LionStag,
                "ZOMBIE" => Species.RavenHyena,
                "GRANDMA" => Species.SongbirdOwl,
                "KIM" => Species.CheetahFalcon,
                "TONG" => Species.OtterPup,
                "GRANDPA" => Species.BearWalrus,
                "MAYA" => Species.CheetahFalcon,
                _ => (Species)(Math.Abs(id.GetHashCode()) % 6),
            };
        }

        /// <summary>
        /// Synthesizes a mono [-1, 1] procedural bioacoustic animal call driven by continuous simulation state.
        /// </summary>
        public static float[] SynthesizeSamples(string characterId, CallKind call, SimAudioState state, int variant = 0, int sampleRate = SampleRate)
        {
            var species = SpeciesOf(characterId);
            sampleRate = Math.Max(8000, sampleRate);
            float durSec = DurationFor(species, call, state);
            int n = Math.Max(256, Mathf.RoundToInt(durSec * sampleRate));
            var buf = new float[n];

            // Species bioacoustic parameters
            float f0Base, f0End, fmRateHz, fmDepth, subHarm, breath, form1Hz, form2Hz, q1, q2;
            switch (species)
            {
                case Species.LionStag:
                    f0Base = call == CallKind.VictoryCall ? 112f : 86f;
                    f0End = call == CallKind.ImpactYelp ? 62f : 72f;
                    fmRateHz = 14f + 10f * state.Danger;
                    fmDepth = 0.08f + 0.07f * state.Intensity;
                    subHarm = 0.55f + 0.30f * state.Intensity;
                    breath = 0.30f + 0.35f * state.Fatigue;
                    form1Hz = 430f; form2Hz = 1090f; q1 = 5.5f; q2 = 7.0f;
                    break;
                case Species.RavenHyena:
                    f0Base = call == CallKind.LeadTaunt ? 285f : 215f;
                    f0End = call == CallKind.DangerAlarm ? 340f : 165f;
                    fmRateHz = 34f + 18f * state.Intensity; // harsh avian/hyena rattle
                    fmDepth = 0.18f + 0.12f * state.Danger;
                    subHarm = 0.42f;
                    breath = 0.45f + 0.25f * state.Fatigue;
                    form1Hz = 780f; form2Hz = 1950f; q1 = 4.2f; q2 = 6.0f;
                    break;
                case Species.SongbirdOwl:
                    f0Base = call == CallKind.EffortGrunt ? 520f : 1080f;
                    f0End = call == CallKind.VictoryCall ? 1420f : (call == CallKind.ImpactYelp ? 640f : 880f);
                    fmRateHz = 19f + 11f * state.SpeedMps * 0.15f; // rapid syrinx trill
                    fmDepth = 0.14f + 0.10f * state.Intensity;
                    subHarm = 0.05f;
                    breath = 0.16f + 0.28f * state.Fatigue;
                    form1Hz = 1150f; form2Hz = 2600f; q1 = 7.5f; q2 = 9.0f;
                    break;
                case Species.OtterPup:
                    f0Base = call == CallKind.VictoryCall ? 1120f : call == CallKind.SadWhimper ? 620f : 780f;
                    f0End = call == CallKind.LeadTaunt ? 1240f : call == CallKind.SadWhimper ? 440f : 960f;
                    fmRateHz = 22f + 12f * state.Intensity; // bouncy toddler-otter chirps
                    fmDepth = 0.16f + 0.10f * state.Danger;
                    subHarm = 0.08f;
                    breath = 0.20f + 0.22f * state.Fatigue;
                    form1Hz = 960f; form2Hz = 2420f; q1 = 6.2f; q2 = 7.8f;
                    break;
                case Species.BearWalrus:
                    f0Base = call == CallKind.VictoryCall ? 96f : call == CallKind.SadWhimper ? 68f : 76f;
                    f0End = call == CallKind.ImpactYelp ? 54f : call == CallKind.SadWhimper ? 52f : 66f;
                    fmRateHz = 11f + 7f * state.Danger; // deep gravelly elder rumble
                    fmDepth = 0.09f + 0.06f * state.Intensity;
                    subHarm = 0.62f + 0.24f * state.Intensity;
                    breath = 0.36f + 0.30f * state.Fatigue;
                    form1Hz = 360f; form2Hz = 920f; q1 = 5.0f; q2 = 6.5f;
                    break;
                default: // CheetahFalcon
                    f0Base = call == CallKind.VictoryCall ? 1850f : 1480f;
                    f0End = call == CallKind.LeadTaunt ? 2250f : 980f; // crisp falcon keen sweep
                    fmRateHz = 28f + 16f * state.Intensity;
                    fmDepth = 0.11f + 0.14f * state.Danger;
                    subHarm = 0.12f;
                    breath = 0.20f + 0.25f * state.Fatigue;
                    form1Hz = 1520f; form2Hz = 3100f; q1 = 6.5f; q2 = 8.5f;
                    break;
            }
            if (call == CallKind.SadWhimper)
            {
                // Dejected downward minor-third contour across all 5 species
                f0End = f0Base * 0.72f;
                breath = Mathf.Clamp01(breath + 0.18f);
                fmRateHz *= 0.65f;
            }

            // Continuous simulation state modulation
            float speedPitch = 1f + 0.12f * Mathf.Clamp01(state.SpeedMps / 6f);
            float fatigueDrop = 1f - 0.14f * state.Fatigue;
            float variantJitter = 1f + ((variant % 5) - 2) * 0.03f;
            float pitchMul = speedPitch * fatigueDrop * variantJitter;
            f0Base *= pitchMul;
            f0End *= pitchMul;

            // Dual cascaded 2-pole formant resonator states
            float y1a = 0f, y1b = 0f, y2a = 0f, y2b = 0f;
            ComputeResonator(form1Hz, q1, sampleRate, out float a11, out float a12, out float g1);
            ComputeResonator(form2Hz, q2, sampleRate, out float a21, out float a22, out float g2);

            uint rng = (uint)((int)species * 7919 ^ (int)call * 104729 ^ (variant * 31337 + 0x51A7F00D));
            float phase = 0f, subPhase = 0f, syrinxPhase = 0f;
            float twoPi = 6.2831853f;
            float invSr = 1f / sampleRate;
            int pulses = species == Species.CheetahFalcon && call != CallKind.ImpactYelp ? 2 :
                         (species == Species.OtterPup && call != CallKind.SadWhimper ? 3 :
                         (species == Species.RavenHyena && call == CallKind.LeadTaunt ? 3 : 1));

            for (int i = 0; i < n; i++)
            {
                float u = i / (float)n;
                // Smooth contour + multi-chirp pulsing for bird/cheetah/hyena species
                float env = Envelope(u, pulses);
                float pitch = Mathf.Lerp(f0Base, f0End, u * u);
                float vibrato = 1f + fmDepth * Mathf.Sin(twoPi * fmRateHz * (i * invSr));
                float instF0 = Math.Max(45f, pitch * vibrato);

                phase += twoPi * instF0 * invSr;
                if (phase > twoPi) phase -= twoPi;
                subPhase += twoPi * (instF0 * 0.5f) * invSr;
                if (subPhase > twoPi) subPhase -= twoPi;
                syrinxPhase += twoPi * (instF0 * 1.498f) * invSr; // fifth harmonic syrinx coupling
                if (syrinxPhase > twoPi) syrinxPhase -= twoPi;

                // Glottal / syrinx excitation: saw-sine blend + subharmonic growl + syrinx second voice
                float saw = (phase / Mathf.PI) - 1f;
                float glottal = species == Species.SongbirdOwl
                    ? Mathf.Sin(phase) * 0.72f + Mathf.Sin(syrinxPhase) * 0.28f
                    : saw * 0.55f + Mathf.Sin(phase) * 0.45f;
                float growl = Mathf.Sin(subPhase) * subHarm * (0.5f + 0.5f * Mathf.Sin(phase));
                float noise = NextNoise(ref rng) * breath;

                float exc = (glottal + growl + noise) * env;

                // Vocal tract formant 1 + formant 2 parallel-cascade blend
                float f1Out = g1 * exc - a11 * y1a - a12 * y1b;
                y1b = y1a; y1a = f1Out;
                float f2Out = g2 * (exc * 0.5f + f1Out * 0.5f) - a21 * y2a - a22 * y2b;
                y2b = y2a; y2a = f2Out;

                float sample = (f1Out * 0.65f + f2Out * 0.35f) * (0.55f + 0.45f * state.Intensity);
                buf[i] = (float)Math.Tanh(sample * 1.35f);
            }
            return buf;
        }

        /// <summary>Returns a cached low-latency AudioClip quantized over continuous simulation parameters.</summary>
        public static AudioClip GetClip(string characterId, CallKind call, SimAudioState state, int variant = 0)
        {
            var sp = SpeciesOf(characterId);
            int qInt = Mathf.RoundToInt(state.Intensity * 4f);
            int qFat = Mathf.RoundToInt(state.Fatigue * 3f);
            int qSpd = Mathf.RoundToInt(Mathf.Clamp01(state.SpeedMps / 6f) * 3f);
            int key = ((int)sp << 16) | ((int)call << 12) | ((variant & 7) << 8) | (qInt << 5) | (qFat << 2) | qSpd;
            if (ClipCache.TryGetValue(key, out var cached) && cached != null) return cached;

            var pcm = SynthesizeSamples(characterId, call, state, variant, SampleRate);
            var clip = AudioClip.Create($"AnimalVoice_{sp}_{call}_{key}", pcm.Length, 1, SampleRate, false);
            clip.SetData(pcm, 0);
            ClipCache[key] = clip;
            return clip;
        }

        static float DurationFor(Species species, CallKind call, SimAudioState s)
        {
            float baseDur = species switch
            {
                Species.LionStag => call == CallKind.VictoryCall ? 0.85f : 0.46f,
                Species.RavenHyena => call == CallKind.LeadTaunt ? 0.58f : 0.34f,
                Species.SongbirdOwl => call == CallKind.VictoryCall ? 0.68f : 0.38f,
                _ => call == CallKind.VictoryCall ? 0.55f : 0.28f,
            };
            return Mathf.Clamp(baseDur * (0.85f + 0.35f * s.Intensity) * (1f - 0.12f * Mathf.Clamp01(s.SpeedMps / 7f)), 0.16f, 1.15f);
        }

        static float Envelope(float u, int pulses)
        {
            float macro = u < 0.08f ? u / 0.08f : (u > 0.82f ? (1f - u) / 0.18f : 1f);
            if (pulses <= 1) return Mathf.Clamp01(macro);
            float p = (u * pulses) % 1f;
            float micro = p < 0.72f ? Mathf.Sin(p / 0.72f * Mathf.PI) : 0.08f;
            return Mathf.Clamp01(macro * micro);
        }

        static void ComputeResonator(float freqHz, float q, int sr, out float a1, out float a2, out float gain)
        {
            float bw = Math.Max(25f, freqHz / Math.Max(0.5f, q));
            float r = (float)Math.Exp(-Math.PI * bw / sr);
            float w = 2f * Mathf.PI * Math.Min(freqHz, sr * 0.45f) / sr;
            a1 = -2f * r * (float)Math.Cos(w);
            a2 = r * r;
            gain = (1f - r) * 1.4f;
        }

        static float NextNoise(ref uint state)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return ((state & 0x00FFFFFFu) / 8388608f) - 1f;
        }
    }
}
