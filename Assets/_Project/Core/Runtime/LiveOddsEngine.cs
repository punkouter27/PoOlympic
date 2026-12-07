using System;
using System.Collections.Generic;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #10 (Real-Time Dynamic Win-Probability Engine):
    /// Combines live race/arena rank progress, neural critic confidence (<see cref="AthleteTelemetry.Confidence"/>),
    /// biomechanical fatigue, and <see cref="AgentElo"/> ratings into smooth, normalized 0..1 live win probabilities
    /// per lane for broadcast tickers and Jumbotron boards. Read-only on simulation state.
    /// </summary>
    [DefaultExecutionOrder(155)]
    public sealed class LiveOddsEngine : MonoBehaviour
    {
        public readonly struct LaneSignal
        {
            public readonly string AthleteId;
            public readonly float Progress;     // 0..1 race/event progress (higher is better)
            public readonly float Confidence;   // 0..1 critic P(upright), NaN if unavailable
            public readonly float Fatigue;      // 0..1 biomechanical fatigue
            public readonly float Elo;          // AgentElo rating (baseline 1000)
            public readonly bool Eliminated;

            public LaneSignal(string athleteId, float progress, float confidence, float fatigue, float elo, bool eliminated)
            {
                AthleteId = athleteId;
                Progress = progress;
                Confidence = confidence;
                Fatigue = fatigue;
                Elo = elo;
                Eliminated = eliminated;
            }
        }

        public MonoBehaviour board; // IBroadcastBoard
        public float smoothingRate = 3.5f;

        public float[] Probabilities => _smoothed;
        public int FavoriteLane { get; private set; } = -1;
        public float FavoriteProbability { get; private set; }

        float[] _smoothed = Array.Empty<float>();
        readonly List<LaneSignal> _signals = new(8);

        /// <summary>
        /// Pure softmax win-probability estimator over active lane signals.
        /// Guarantees probabilities are non-negative and sum to 1.0 whenever at least one lane is active.
        /// </summary>
        public static void ComputeProbabilities(IReadOnlyList<LaneSignal> signals, float[] output)
        {
            int n = signals.Count;
            if (n == 0 || output.Length < n) return;

            int active = 0;
            float maxLogit = float.NegativeInfinity;
            Span<float> logits = stackalloc float[Math.Min(n, 32)];
            for (int i = 0; i < n; i++)
            {
                var s = signals[i];
                if (s.Eliminated)
                {
                    logits[i] = float.NegativeInfinity;
                    continue;
                }
                active++;
                float conf = float.IsNaN(s.Confidence) ? 0.65f : Mathf.Clamp01(s.Confidence);
                float eloTerm = (s.Elo - 1000f) / 400f;
                float logit = 4.2f * s.Progress + 1.8f * conf - 1.1f * Mathf.Clamp01(s.Fatigue) + 0.65f * eloTerm;
                logits[i] = logit;
                if (logit > maxLogit) maxLogit = logit;
            }

            if (active == 0)
            {
                for (int i = 0; i < n; i++) output[i] = 0f;
                return;
            }

            float sum = 0f;
            for (int i = 0; i < n; i++)
            {
                if (float.IsNegativeInfinity(logits[i])) { output[i] = 0f; continue; }
                float e = Mathf.Exp(logits[i] - maxLogit);
                output[i] = e;
                sum += e;
            }
            if (sum <= 1e-8f) return;
            float inv = 1f / sum;
            for (int i = 0; i < n; i++) output[i] *= inv;
        }

        void LateUpdate()
        {
            var runners = PolicyRunner.Live;
            int n = runners.Count;
            if (n == 0) return;

            if (_smoothed.Length != n)
            {
                _smoothed = new float[n];
                float eq = 1f / n;
                for (int i = 0; i < n; i++) _smoothed[i] = eq;
            }

            _signals.Clear();
            float minX = float.MaxValue, maxX = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                float x = runners[i].PelvisTransform != null ? runners[i].PelvisTransform.position.x : 0f;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
            }
            float span = Mathf.Max(1f, maxX - minX);

            for (int i = 0; i < n; i++)
            {
                var r = runners[i];
                var tel = r.GetComponent<AthleteTelemetry>();
                float x = r.PelvisTransform != null ? r.PelvisTransform.position.x : 0f;
                float prog = Mathf.Clamp01((x - minX) / span);
                float conf = tel != null ? tel.Confidence : float.NaN;
                float fat = r.BioLimits != null ? r.BioLimits.PeakFatigue : (tel != null ? tel.Fatigue : 0f);
                string body = r.Contract != null ? r.Contract.BodyName.ToUpperInvariant() : "MATT";
                float elo = AgentElo.GetElo(body);
                bool down = r.Recovering || r.lieStill;
                _signals.Add(new LaneSignal(body, prog, conf, fat, elo, down && conf < 0.05f));
            }

            float[] instant = new float[n];
            ComputeProbabilities(_signals, instant);

            float k = 1f - Mathf.Exp(-smoothingRate * Time.unscaledDeltaTime);
            float norm = 0f;
            int fav = -1;
            float best = -1f;
            for (int i = 0; i < n; i++)
            {
                _smoothed[i] = Mathf.Lerp(_smoothed[i], instant[i], k);
                norm += _smoothed[i];
            }
            if (norm > 1e-6f)
            {
                for (int i = 0; i < n; i++)
                {
                    _smoothed[i] /= norm;
                    if (_smoothed[i] > best) { best = _smoothed[i]; fav = i; }
                }
            }
            FavoriteLane = fav;
            FavoriteProbability = Mathf.Max(0f, best);
        }
    }
}
