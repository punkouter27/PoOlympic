using System;

namespace PoOlympic
{
    /// <summary>
    /// Item #2 (Kinematic Safety Shield &amp; Quantization OOD Clamp):
    /// Deterministic, zero-allocation pre-step filter between ONNX policy outputs and <c>mjData-&gt;ctrl</c>.
    ///   - Replaces any NaN / Infinity with the safe previous control (or default joint pose).
    ///   - Clamps every actuator target strictly inside <c>[rangeLo, rangeHi]</c>.
    ///   - Optional slew-rate limiter (<c>maxDeltaRad</c>) prevents INT8/OOD action spikes from exploding MuJoCo LCP contacts.
    /// Equivalent to UE 5.8 SIMD <c>mjcb_control</c> clamp and .NET 10 Blazor WASM <c>Vector128&lt;float&gt;</c> clamp.
    /// </summary>
    public sealed class KinematicSafetyShield
    {
        public double MaxDeltaPerTick { get; set; }
        public int NanSanitizedCount { get; private set; }
        public int ClampedCount { get; private set; }
        public int SlewLimitedCount { get; private set; }

        public KinematicSafetyShield(double maxDeltaPerTick = 0.0)
        {
            MaxDeltaPerTick = Math.Max(0.0, maxDeltaPerTick);
        }

        public void ResetStats()
        {
            NanSanitizedCount = 0;
            ClampedCount = 0;
            SlewLimitedCount = 0;
        }

        /// <summary>Sanitizes, clamps, and optionally rate-limits <paramref name="ctrl"/> in place.</summary>
        public void Filter(double[] ctrl, double[] prevCtrl, double[] defaultPos, double[] rangeLo, double[] rangeHi)
        {
            if (ctrl == null) return;
            int n = ctrl.Length;
            double maxDelta = MaxDeltaPerTick;
            bool slewOn = maxDelta > 1e-9 && prevCtrl != null && prevCtrl.Length >= n;

            for (int i = 0; i < n; i++)
            {
                double v = ctrl[i];
                if (!double.IsFinite(v))
                {
                    v = (prevCtrl != null && i < prevCtrl.Length && double.IsFinite(prevCtrl[i]))
                        ? prevCtrl[i]
                        : (defaultPos != null && i < defaultPos.Length ? defaultPos[i] : 0.0);
                    NanSanitizedCount++;
                }

                if (slewOn)
                {
                    double p = prevCtrl[i];
                    double delta = v - p;
                    if (delta > maxDelta) { v = p + maxDelta; SlewLimitedCount++; }
                    else if (delta < -maxDelta) { v = p - maxDelta; SlewLimitedCount++; }
                }

                if (rangeLo != null && rangeHi != null && i < rangeLo.Length && i < rangeHi.Length)
                {
                    double lo = rangeLo[i], hi = rangeHi[i];
                    if (v < lo) { v = lo; ClampedCount++; }
                    else if (v > hi) { v = hi; ClampedCount++; }
                }

                ctrl[i] = v;
            }
        }
    }
}
