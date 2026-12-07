using System;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #12 (MetaSounds Grain Player Equivalent — Real-Time Procedural Granular Audio Engine):
    /// Lock-free, zero-GC procedural granular synthesizer driven directly by live MuJoCo physics:
    ///   - Continuous surface-contact micro-grains (clay grit, metallic ring, glass squeak) modulated by
    ///     <see cref="AthleteTelemetry.SlideSpeed"/> and <see cref="AthleteTelemetry.GroundWeights"/>.
    ///   - Aerodynamic wind-gust bed modulated by <see cref="Weather.WindMps"/>.
    /// Uses <see cref="OnAudioFilterRead"/> on native targets and exposes deterministic <see cref="SynthesizeBlock"/>
    /// for offline baking / WebGL AudioClip playback and EditMode testing.
    /// </summary>
    [RequireComponent(typeof(AudioSource))]
    [DefaultExecutionOrder(172)]
    public sealed class GranularContactSynth : MonoBehaviour
    {
        [Range(0f, 1f)] public float masterGain = 0.35f;
        public float slideFromMps = 0.8f;
        public float slideFullMps = 4.5f;

        volatile float _slideIntensity;
        volatile float _surfaceMode;      // 0 = Track (gravel/clay), 1 = Metal (ring), 2 = Glass (squeak)
        volatile float _windIntensity;
        volatile float _fatigueIntensity;
        volatile float _gain = 0.35f;

        public float SlideIntensity => _slideIntensity;
        public float WindIntensity => _windIntensity;

        // Audio-thread DSP state (no allocations)
        uint _rngState = 0x5EED1234u;
        float _lpState, _bpState, _bpPrev;
        float _grainEnv, _grainPhase, _grainFreq = 320f;
        int _grainSamplesLeft;
        float _windLp;
        int _sampleRate = 44100;

        void Awake()
        {
            _sampleRate = Math.Max(8000, AudioSettings.outputSampleRate);
            var src = GetComponent<AudioSource>();
            src.playOnAwake = true;
            src.loop = true;
            src.spatialBlend = 0f;
            if (src.clip == null && !src.isPlaying)
                src.Play();
        }

        void Update()
        {
            float maxSlide = 0f;
            Surface bestSurface = Surface.Track;
            float maxFatigue = 0f;

            var all = AthleteTelemetry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var t = all[i];
                if (t == null || !t.Ready) continue;
                if (t.SlideSpeed > maxSlide)
                {
                    maxSlide = t.SlideSpeed;
                    bestSurface = t.SlideSurface;
                }
                if (t.Fatigue > maxFatigue) maxFatigue = t.Fatigue;
            }

            _slideIntensity = Mathf.InverseLerp(slideFromMps, slideFullMps, maxSlide);
            _surfaceMode = (int)bestSurface;
            _windIntensity = Weather.Active ? Mathf.Clamp01(Weather.WindMps / Weather.MaxWind) : 0f;
            _fatigueIntensity = Mathf.Clamp01(maxFatigue);
            _gain = masterGain * GameSettings.VolMaster * GameSettings.VolSfx;
        }

        /// <summary>Sets modulation targets manually (useful for previewing or unit tests).</summary>
        public void SetParameters(float slideIntensity, Surface surface, float windIntensity, float fatigueIntensity, float gain = 0.5f)
        {
            _slideIntensity = Mathf.Clamp01(slideIntensity);
            _surfaceMode = (int)surface;
            _windIntensity = Mathf.Clamp01(windIntensity);
            _fatigueIntensity = Mathf.Clamp01(fatigueIntensity);
            _gain = Mathf.Clamp01(gain);
        }

        void OnAudioFilterRead(float[] data, int channels)
        {
            SynthesizeBlock(data, channels, _sampleRate);
        }

        /// <summary>Deterministic granular DSP render pass (safe on audio thread and in EditMode tests).</summary>
        public void SynthesizeBlock(float[] buffer, int channels, int sampleRate)
        {
            if (buffer == null || buffer.Length == 0 || channels <= 0) return;
            float slide = _slideIntensity;
            float wind = _windIntensity;
            float g = _gain;
            if (g <= 1e-4f || (slide <= 1e-3f && wind <= 1e-3f))
            {
                Array.Clear(buffer, 0, buffer.Length);
                return;
            }

            int surf = (int)_surfaceMode;
            float sr = Math.Max(8000, sampleRate);
            float twoPi = 6.2831853f;
            // Bandpass / resonant frequency depends on MuJoCo contact surface
            float centerHz = surf == 1 ? 1450f + 700f * slide : (surf == 2 ? 2400f + 900f * slide : 620f + 680f * slide);
            float fCoeff = Math.Min(0.45f, 2f * (float)Math.Sin(Math.PI * centerHz / sr));
            float qDamp = surf == 1 ? 0.14f : (surf == 2 ? 0.10f : 0.48f);
            float windCut = Math.Min(0.25f, 2f * (float)Math.Sin(Math.PI * (180f + 520f * wind) / sr));

            int frames = buffer.Length / channels;
            for (int n = 0; n < frames; n++)
            {
                float white = NextWhiteNoise();

                // 1. Contact micro-grain generator (density & length scale with slip intensity)
                float grainSample = 0f;
                if (slide > 1e-3f)
                {
                    if (_grainSamplesLeft <= 0)
                    {
                        float grainMs = surf == 0 ? (6f + 16f * (1f - slide)) : (18f + 28f * (1f - slide));
                        _grainSamplesLeft = Math.Max(32, (int)(sr * grainMs * 0.001f));
                        _grainFreq = centerHz * (0.85f + 0.3f * NextUnit());
                        _grainPhase = 0f;
                        _grainEnv = 1f;
                    }
                    _grainSamplesLeft--;
                    float env = _grainEnv;
                    _grainEnv *= 0.996f;

                    // State-variable bandpass filter for gritty clay / ringing steel / squeaky glass
                    float exc = white * 0.65f + (surf > 0 ? (float)Math.Sin(_grainPhase) * 0.45f : 0f);
                    _grainPhase += twoPi * _grainFreq / sr;
                    if (_grainPhase > twoPi) _grainPhase -= twoPi;

                    float hp = exc - _lpState - qDamp * _bpState;
                    _bpState += fCoeff * hp;
                    _lpState += fCoeff * _bpState;
                    _bpPrev = _bpState;
                    grainSample = Math.Clamp(_bpState * env * slide * 0.85f, -0.95f, 0.95f);
                }

                // 2. Aerodynamic wind-gust filtered noise bed
                float windSample = 0f;
                if (wind > 1e-3f)
                {
                    _windLp += windCut * (white - _windLp);
                    windSample = _windLp * wind * 0.45f;
                }

                float mix = Math.Clamp((grainSample + windSample) * g, -0.95f, 0.95f);
                int idx = n * channels;
                for (int c = 0; c < channels; c++) buffer[idx + c] = mix;
            }
        }

        float NextUnit()
        {
            // xorshift32 (branchless, allocation-free)
            uint x = _rngState;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            _rngState = x;
            return (x & 0x00FFFFFFu) / 16777216f;
        }

        float NextWhiteNoise() => NextUnit() * 2f - 1f;
    }
}
