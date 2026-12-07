using System;
using System.Collections.Generic;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #18 (Low-Latency Procedural Micro-Interaction UI Audio):
    /// Synthesizes tactile, harmonic UI sound cues in memory (hover tick, button press, tab switch, sheet slide,
    /// record chime) scaled continuously by interaction pitch index (0..1) so rapid UI navigation feels crisp and
    /// musical without needing external SFX assets. Zero Instantiate/Destroy.
    /// </summary>
    public static class ReactiveUiAudio
    {
        public enum Cue { HoverTick, ButtonPress, TabSwitch, SheetOpen, SheetClose, ToggleOn, ToggleOff, RecordChime }

        public const int SampleRate = 22050;
        static readonly Dictionary<int, AudioClip> Cache = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Cache.Clear();

        /// <summary>Generates deterministic PCM samples scaled by continuous normalized pitch parameter (0..1).</summary>
        public static float[] SynthesizeCue(Cue cue, float pitchParam01 = 0.5f, int sampleRate = SampleRate)
        {
            pitchParam01 = Mathf.Clamp01(pitchParam01);
            sampleRate = Math.Max(8000, sampleRate);
            float dur = cue switch
            {
                Cue.HoverTick => 0.024f,
                Cue.ButtonPress => 0.055f,
                Cue.TabSwitch => 0.075f,
                Cue.SheetOpen or Cue.SheetClose => 0.14f,
                Cue.RecordChime => 0.28f,
                _ => 0.065f,
            };
            int n = Math.Max(64, Mathf.RoundToInt(dur * sampleRate));
            var buf = new float[n];

            // Pentatonic-friendly continuous frequency scaling
            float semitoneShift = Mathf.Pow(2f, (pitchParam01 - 0.5f) * 7f / 12f);
            float fStart, fEnd, harmonic;
            switch (cue)
            {
                case Cue.HoverTick: fStart = 1180f; fEnd = 1320f; harmonic = 0.2f; break;
                case Cue.ButtonPress: fStart = 540f; fEnd = 780f; harmonic = 0.35f; break;
                case Cue.TabSwitch: fStart = 660f; fEnd = 990f; harmonic = 0.30f; break;
                case Cue.SheetOpen: fStart = 320f; fEnd = 680f; harmonic = 0.25f; break;
                case Cue.SheetClose: fStart = 640f; fEnd = 280f; harmonic = 0.25f; break;
                case Cue.ToggleOn: fStart = 587f; fEnd = 880f; harmonic = 0.35f; break;
                case Cue.ToggleOff: fStart = 660f; fEnd = 440f; harmonic = 0.25f; break;
                default: fStart = 880f; fEnd = 1318.5f; harmonic = 0.45f; break;
            }
            fStart *= semitoneShift;
            fEnd *= semitoneShift;

            float phase = 0f, twoPi = 6.2831853f, invSr = 1f / sampleRate;
            for (int i = 0; i < n; i++)
            {
                float u = i / (float)n;
                float env = u < 0.06f ? u / 0.06f : Mathf.Exp(-5.5f * (u - 0.06f));
                float freq = Mathf.Lerp(fStart, fEnd, u);
                phase += twoPi * freq * invSr;
                float s = Mathf.Sin(phase) * (1f - harmonic) + Mathf.Sin(phase * 2f) * harmonic;
                buf[i] = Mathf.Clamp(s * env * 0.75f, -0.95f, 0.95f);
            }
            return buf;
        }

        public static AudioClip GetClip(Cue cue, float pitchParam01 = 0.5f)
        {
            int q = Mathf.RoundToInt(Mathf.Clamp01(pitchParam01) * 8f);
            int key = ((int)cue << 5) | q;
            if (Cache.TryGetValue(key, out var cached) && cached != null) return cached;
            var pcm = SynthesizeCue(cue, q / 8f, SampleRate);
            var clip = AudioClip.Create($"UiCue_{cue}_{q}", pcm.Length, 1, SampleRate, false);
            clip.SetData(pcm, 0);
            Cache[key] = clip;
            return clip;
        }
    }
}
