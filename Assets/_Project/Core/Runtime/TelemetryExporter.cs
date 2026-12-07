using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #20 (Structured Heat Telemetry &amp; Automated Peak-Tension Highlight Bookmarking):
    /// Records compact, deterministic JSONL telemetry frames during a heat (athlete speeds, peak impact forces,
    /// biomechanical fatigue, ELO ratings) and automatically bookmarks the highest-drama timestamp from
    /// <see cref="TensionMeter"/> for one-click highlight export alongside <see cref="InstantReplay"/>.
    /// Read-only on physics; zero impact on parity.
    /// </summary>
    [DefaultExecutionOrder(180)]
    public sealed class TelemetryExporter : MonoBehaviour
    {
        public MonoBehaviour board; // IBroadcastBoard
        public TensionMeter tension;
        public LiveOddsEngine odds;
        [Tooltip("Sample interval in seconds while a heat is live.")]
        public float sampleInterval = 0.25f;
        [Tooltip("Automatically write a JSONL summary to persistentDataPath/Telemetry when each heat finishes.")]
        public bool autoWriteOnResult;

        [Serializable]
        public sealed class HeatSample
        {
            public float t;
            public float tension;
            public float peakSpeedMps;
            public float peakFatigue;
            public int favoriteLane;
            public float favoriteProb;
        }

        [Serializable]
        public sealed class HighlightBookmark
        {
            public string eventName = "";
            public float peakTimeSeconds;
            public float peakTension;
            public string featuredAthlete = "";
            public float peakImpactWeights;
            public int sampleCount;
        }

        public HighlightBookmark BestHighlight { get; private set; } = new();
        public int SampleCount => _samples.Count;
        public string LastExportPath { get; private set; } = "";

        readonly List<HeatSample> _samples = new(256);
        IBroadcastBoard B => board as IBroadcastBoard;
        BoardPhase _prevPhase = BoardPhase.Ready;
        float _nextSampleAt;
        float _heatStart;
        float _peakImpactW;

        void OnEnable()
        {
            AthleteTelemetry.Impact += OnImpact;
            if (tension == null) tension = FindAnyObjectByType<TensionMeter>();
            if (odds == null) odds = FindAnyObjectByType<LiveOddsEngine>();
        }

        void OnDisable()
        {
            AthleteTelemetry.Impact -= OnImpact;
        }

        void OnImpact(ImpactEvent e)
        {
            if (e.weightRatio > _peakImpactW)
            {
                _peakImpactW = e.weightRatio;
                BestHighlight.peakImpactWeights = _peakImpactW;
            }
        }

        public void BeginHeat(string eventName)
        {
            _samples.Clear();
            _heatStart = Time.unscaledTime;
            _nextSampleAt = _heatStart;
            _peakImpactW = 0f;
            BestHighlight = new HighlightBookmark { eventName = eventName ?? "PoOlympics" };
        }

        public void RecordSample(float elapsedS, float tensionVal, float peakSpeed, float peakFatigue, int favLane, float favProb, string featuredAthlete = "")
        {
            var s = new HeatSample
            {
                t = elapsedS,
                tension = tensionVal,
                peakSpeedMps = peakSpeed,
                peakFatigue = peakFatigue,
                favoriteLane = favLane,
                favoriteProb = favProb,
            };
            _samples.Add(s);
            BestHighlight.sampleCount = _samples.Count;
            if (tensionVal >= BestHighlight.peakTension)
            {
                BestHighlight.peakTension = tensionVal;
                BestHighlight.peakTimeSeconds = elapsedS;
                if (!string.IsNullOrEmpty(featuredAthlete)) BestHighlight.featuredAthlete = featuredAthlete;
            }
        }

        /// <summary>Serializes the highlight header and all recorded samples as newline-delimited JSON (JSONL).</summary>
        public string BuildJsonl()
        {
            var sb = new StringBuilder(_samples.Count * 120 + 256);
            sb.AppendLine(JsonUtility.ToJson(BestHighlight));
            for (int i = 0; i < _samples.Count; i++)
                sb.AppendLine(JsonUtility.ToJson(_samples[i]));
            return sb.ToString();
        }

        public string FlushToDisk(string directory = null)
        {
            if (_samples.Count == 0) return "";
            string dir = string.IsNullOrEmpty(directory) ? Path.Combine(Application.persistentDataPath, "Telemetry") : directory;
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"heat_{DateTime.UtcNow:yyyyMMdd_HHmmss}.jsonl");
            File.WriteAllText(file, BuildJsonl(), Encoding.UTF8);
            LastExportPath = file;
            return file;
        }

        void Update()
        {
            var b = B;
            var phase = b != null ? b.BoardState : BoardPhase.Live;
            if (phase != _prevPhase)
            {
                if (phase == BoardPhase.Live) BeginHeat(gameObject.scene.name);
                else if (phase == BoardPhase.Result && autoWriteOnResult && _samples.Count > 0) FlushToDisk();
                _prevPhase = phase;
            }
            if (phase != BoardPhase.Live || Time.unscaledTime < _nextSampleAt) return;
            _nextSampleAt = Time.unscaledTime + Mathf.Max(0.05f, sampleInterval);

            float peakSpd = 0f, peakFat = 0f;
            string leaderName = "";
            var all = AthleteTelemetry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var t = all[i];
                if (t == null || !t.Ready) continue;
                if (t.SpeedMps > peakSpd) { peakSpd = t.SpeedMps; leaderName = t.name; }
                float fat = t.Runner != null && t.Runner.BioLimits != null ? t.Runner.BioLimits.PeakFatigue : t.Fatigue;
                if (fat > peakFat) peakFat = fat;
            }

            RecordSample(
                Time.unscaledTime - _heatStart,
                tension != null ? tension.Tension : 0f,
                peakSpd,
                peakFat,
                odds != null ? odds.FavoriteLane : -1,
                odds != null ? odds.FavoriteProbability : 0f,
                leaderName);
        }
    }
}
