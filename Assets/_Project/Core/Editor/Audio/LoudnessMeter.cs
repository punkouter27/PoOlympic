using System;
using System.Collections.Generic;

namespace PoOlympic.Editor
{
    /// <summary>
    /// ITU-R BS.1770-4 / EBU R128 integrated loudness (LUFS) and true peak (dBTP), for the audio ingestion rules.
    /// Pure C#, double precision.
    ///   - K-weighting: the BS.1770 pre-filter (high shelf) and RLB high-pass, derived for any sample rate (at 48 kHz they
    ///     are the standard's published coefficients);
    ///   - 400 ms blocks with 75 % overlap, absolute gate −70 LUFS, relative gate −10 LU; channel weights 1.0, and 1.41 for
    ///     the surrounds of a 5.1 file (its LFE is ignored);
    ///   - a clip shorter than one block is measured as a single block over its whole length (the standard leaves it
    ///     undefined; short SFX hits need a number);
    ///   - true peak: 4× oversampling with a 48-tap windowed-sinc interpolator (BS.1770 Annex 2 asks for ≥ 4× and
    ///     accepts about ±0.5 dB at this filter length).
    /// </summary>
    public static class LoudnessMeter
    {
        public const double SilenceLufs = -120.0;

        struct Biquad
        {
            public double B0, B1, B2, A1, A2;
            double _x1, _x2, _y1, _y2;

            public double Step(double x)
            {
                double y = B0 * x + B1 * _x1 + B2 * _x2 - A1 * _y1 - A2 * _y2;
                _x2 = _x1; _x1 = x;
                _y2 = _y1; _y1 = y;
                return y;
            }
        }

        static (Biquad shelf, Biquad highPass) KWeighting(int sampleRate)
        {
            // pre-filter (high shelf, +4 dB above ~1.7 kHz)
            double g = 3.999843853973347, f0 = 1681.974450955533, q = 0.7071752369554196;
            double k = Math.Tan(Math.PI * f0 / sampleRate);
            double vh = Math.Pow(10.0, g / 20.0), vb = Math.Pow(vh, 0.4996667741545416);
            double a0 = 1.0 + k / q + k * k;
            var shelf = new Biquad
            {
                B0 = (vh + vb * k / q + k * k) / a0, B1 = 2.0 * (k * k - vh) / a0, B2 = (vh - vb * k / q + k * k) / a0,
                A1 = 2.0 * (k * k - 1.0) / a0, A2 = (1.0 - k / q + k * k) / a0,
            };
            // RLB high-pass (~38 Hz)
            f0 = 38.13547087602444; q = 0.5003270373238773;
            k = Math.Tan(Math.PI * f0 / sampleRate);
            double d = 1.0 + k / q + k * k;
            var hp = new Biquad { B0 = 1.0, B1 = -2.0, B2 = 1.0, A1 = 2.0 * (k * k - 1.0) / d, A2 = (1.0 - k / q + k * k) / d };
            return (shelf, hp);
        }

        static double Weight(int channel, int channels) =>
            channels < 6 ? 1.0 : channel == 3 ? 0.0 : channel >= 4 ? 1.41 : 1.0;

        /// <summary>Integrated loudness in LUFS of planar samples (channels[c][i], full scale ±1). Silence → −120.</summary>
        public static double IntegratedLufs(IReadOnlyList<float[]> channels, int sampleRate)
        {
            if (channels == null || channels.Count == 0 || sampleRate <= 0) return SilenceLufs;
            int n = channels[0].Length;
            if (n == 0) return SilenceLufs;
            int nc = channels.Count;

            // K-weighted squares, per channel
            var sq = new double[nc][];
            for (int c = 0; c < nc; c++)
            {
                var (shelf, hp) = KWeighting(sampleRate);
                var x = channels[c];
                var s = sq[c] = new double[n];
                for (int i = 0; i < n; i++)
                {
                    double y = hp.Step(shelf.Step(x[i]));
                    s[i] = y * y;
                }
            }

            int block = (int)Math.Round(0.4 * sampleRate), hop = (int)Math.Round(0.1 * sampleRate);
            var energies = new List<double>();
            if (n < block)
                energies.Add(BlockEnergy(sq, 0, n, nc));
            else
            {
                // prefix sums make every 400 ms block O(channels)
                var prefix = new double[nc][];
                for (int c = 0; c < nc; c++)
                {
                    var p = prefix[c] = new double[n + 1];
                    for (int i = 0; i < n; i++) p[i + 1] = p[i] + sq[c][i];
                }
                for (int start = 0; start + block <= n; start += hop)
                {
                    double e = 0.0;
                    for (int c = 0; c < nc; c++) e += Weight(c, nc) * (prefix[c][start + block] - prefix[c][start]) / block;
                    energies.Add(e);
                }
            }

            double L(double e) => e <= 0.0 ? double.NegativeInfinity : -0.691 + 10.0 * Math.Log10(e);
            var absGated = energies.FindAll(e => L(e) > -70.0);
            if (absGated.Count == 0) return SilenceLufs;
            double relGate = L(Mean(absGated)) - 10.0;
            var gated = absGated.FindAll(e => L(e) > relGate);
            return gated.Count == 0 ? SilenceLufs : L(Mean(gated));
        }

        static double BlockEnergy(double[][] sq, int start, int len, int nc)
        {
            double e = 0.0;
            for (int c = 0; c < nc; c++)
            {
                double sum = 0.0;
                for (int i = start; i < start + len; i++) sum += sq[c][i];
                e += Weight(c, nc) * sum / len;
            }
            return e;
        }

        static double Mean(List<double> v)
        {
            double s = 0.0;
            foreach (var x in v) s += x;
            return s / v.Count;
        }

        const int Taps = 12;            // per phase: 4 phases × 12 = 48 taps

        static readonly double[][] Phases = BuildPhases();

        static double[][] BuildPhases()
        {
            var phases = new double[3][];
            for (int p = 1; p <= 3; p++)
            {
                double frac = p / 4.0;
                var h = phases[p - 1] = new double[Taps];
                double sum = 0.0;
                for (int k = 0; k < Taps; k++)
                {
                    double t = frac - (k - Taps / 2 + 1);           // distance from sample t+k-5 to the point t+frac
                    double sinc = Math.Abs(t) < 1e-12 ? 1.0 : Math.Sin(Math.PI * t) / (Math.PI * t);
                    double w = 0.5 * (1.0 + Math.Cos(Math.PI * t / (Taps / 2 + 0.5)));   // Hann over the span
                    h[k] = sinc * w;
                    sum += h[k];
                }
                for (int k = 0; k < Taps; k++) h[k] /= sum;          // unity gain at DC
            }
            return phases;
        }

        /// <summary>True peak in dBTP (4× oversampled). Silence → −120.</summary>
        public static double TruePeakDb(IReadOnlyList<float[]> channels)
        {
            double peak = 0.0;
            if (channels != null)
                foreach (var x in channels)
                {
                    int n = x.Length;
                    for (int i = 0; i < n; i++)
                    {
                        peak = Math.Max(peak, Math.Abs(x[i]));
                        foreach (var h in Phases)
                        {
                            double y = 0.0;
                            for (int k = 0; k < Taps; k++)
                            {
                                int j = i + k - Taps / 2 + 1;
                                if (j >= 0 && j < n) y += h[k] * x[j];
                            }
                            peak = Math.Max(peak, Math.Abs(y));
                        }
                    }
                }
            return peak <= 0.0 ? SilenceLufs : 20.0 * Math.Log10(peak);
        }

        public static double SamplePeakDb(IReadOnlyList<float[]> channels)
        {
            double peak = 0.0;
            if (channels != null)
                foreach (var x in channels)
                    foreach (var v in x) peak = Math.Max(peak, Math.Abs(v));
            return peak <= 0.0 ? SilenceLufs : 20.0 * Math.Log10(peak);
        }
    }
}
