using System.Collections.Generic;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #4 (URP Surface Wetness &amp; Olympic Slit-Scan Photo-Finish):
    ///   1. Wetness: smoothly elevates smoothness/specular sheen on track and venue renderers when <see cref="Weather.Wet"/>
    ///      is active, using a MaterialPropertyBlock (no material duplication).
    ///   2. Photo-Finish Slit-Scan: during close finishes in <see cref="TrackRaceEvent"/>, records a horizontal time-slice
    ///      diagram of athlete lane positions across the finish line into a crisp <see cref="Texture2D"/> strip so
    ///      <see cref="BroadcastHud"/> / <see cref="ScreenFeed"/> can display an authentic millisecond finish strip.
    /// Render-only; never touches physics.
    /// </summary>
    [DefaultExecutionOrder(175)]
    public sealed class PhotoFinishRecorder : MonoBehaviour
    {
        public TrackRaceEvent race;
        [Tooltip("Optional venue/track renderers whose specular sheen responds to Weather.Wet.")]
        public Renderer[] wetSurfaces;
        [Range(0f, 1f)] public float wetSmoothnessBoost = 0.42f;
        public Color wetAlbedoTint = new(0.76f, 0.78f, 0.82f, 1f);

        [Header("Slit-Scan Strip")]
        public int stripWidth = 256;
        public int stripHeight = 96;
        public float captureWindowMeters = 2.5f;

        static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        public Texture2D StripTexture { get; private set; }
        /// <summary>A strip worth showing: enough columns, and an athlete drawn near the line in at least one of them
        /// (the 256 columns can run out before anyone reaches the line when the leader falls there, which left an
        /// empty strip on the match card).</summary>
        public bool HasCapture => _columnsWritten > 8 && _drewAthlete;
        public bool Capturing { get; private set; }
        public float WetLevel { get; private set; }
        public float ClosestMarginSeconds { get; private set; } = float.NaN;

        Color32[] _pixels;
        int _columnsWritten;
        bool _drewAthlete;
        TrackRaceEvent.Phase _lastPhase = TrackRaceEvent.Phase.Ready;
        float _finishX;
        float _sign = 1f;
        MaterialPropertyBlock _mpb;

        static readonly Color32[] LaneColors =
        {
            new(235, 82, 72, 255),  new(66, 170, 245, 255), new(78, 214, 128, 255), new(245, 196, 62, 255),
            new(196, 108, 245, 255), new(250, 136, 56, 255), new(72, 224, 216, 255), new(240, 110, 178, 255),
        };

        void Awake()
        {
            if (race == null) race = FindAnyObjectByType<TrackRaceEvent>();
            _mpb = new MaterialPropertyBlock();
            AllocateStrip();
        }

        public void AllocateStrip()
        {
            if (StripTexture != null && StripTexture.width == stripWidth && StripTexture.height == stripHeight) return;
            StripTexture = new Texture2D(stripWidth, stripHeight, TextureFormat.RGBA32, false)
            {
                name = "PhotoFinishStrip",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            _pixels = new Color32[stripWidth * stripHeight];
            ClearStrip();
        }

        public void ClearStrip()
        {
            if (_pixels == null) AllocateStrip();
            var bg = new Color32(18, 22, 28, 255);
            for (int i = 0; i < _pixels.Length; i++) _pixels[i] = bg;
            // Subtle horizontal lane dividers
            var div = new Color32(42, 48, 58, 255);
            for (int lane = 1; lane < 8; lane++)
            {
                int y = lane * stripHeight / 8;
                for (int x = 0; x < stripWidth; x++) _pixels[y * stripWidth + x] = div;
            }
            _columnsWritten = 0;
            _drewAthlete = false;
            ClosestMarginSeconds = float.NaN;
            StripTexture.SetPixels32(_pixels);
            StripTexture.Apply(false);
        }

        /// <summary>Records one vertical time-slice column from normalized signed distances to the finish plane.</summary>
        public void RecordSlice(IReadOnlyList<float> distToFinishMeters, bool markFinishLine)
        {
            if (_pixels == null) AllocateStrip();
            if (_columnsWritten >= stripWidth) return;
            int col = _columnsWritten++;
            int laneCount = Mathf.Min(8, distToFinishMeters.Count);
            int band = Mathf.Max(1, stripHeight / 8);

            // Red finish laser reference tick every 16 frames
            if (markFinishLine || (col % 32 == 0))
            {
                var tick = markFinishLine ? new Color32(255, 58, 58, 255) : new Color32(55, 62, 74, 255);
                for (int y = 0; y < stripHeight; y++) _pixels[y * stripWidth + col] = tick;
            }

            for (int lane = 0; lane < laneCount; lane++)
            {
                float d = distToFinishMeters[lane];
                if (Mathf.Abs(d) > captureWindowMeters) continue;
                float prox = 1f - Mathf.Clamp01(Mathf.Abs(d) / 0.45f);
                if (prox <= 0.05f) continue;
                Color32 baseC = LaneColors[lane % LaneColors.Length];
                byte a = (byte)Mathf.RoundToInt(prox * 255f);
                var c = new Color32(
                    (byte)(baseC.r * a / 255),
                    (byte)(baseC.g * a / 255),
                    (byte)(baseC.b * a / 255),
                    255);
                _drewAthlete = true;
                int y0 = lane * band + 1;
                int y1 = Mathf.Min(stripHeight - 1, (lane + 1) * band - 1);
                for (int y = y0; y <= y1; y++) _pixels[y * stripWidth + col] = c;
            }

            StripTexture.SetPixels32(_pixels);
            StripTexture.Apply(false);
        }

        void LateUpdate()
        {
            UpdateWetness();
            UpdateCapture();
        }

        void UpdateWetness()
        {
            float targetWet = Weather.Active && Weather.Wet ? Mathf.Clamp01(Weather.RainMm / (Weather.WetRainMm * 2f) + 0.35f) : 0f;
            WetLevel = Mathf.MoveTowards(WetLevel, targetWet, Time.unscaledDeltaTime * 0.5f);
            if (wetSurfaces == null || wetSurfaces.Length == 0) return;
            foreach (var r in wetSurfaces)
            {
                if (r == null) continue;
                if (WetLevel <= 0.005f) { r.SetPropertyBlock(null); continue; }
                var mat = r.sharedMaterial;
                if (mat == null) continue;
                _mpb.Clear();
                if (mat.HasProperty(SmoothnessId))
                    _mpb.SetFloat(SmoothnessId, Mathf.Lerp(mat.GetFloat(SmoothnessId), 0.92f, WetLevel * wetSmoothnessBoost));
                if (mat.HasProperty(BaseColorId))
                    _mpb.SetColor(BaseColorId, Color.Lerp(mat.GetColor(BaseColorId), mat.GetColor(BaseColorId) * wetAlbedoTint, WetLevel));
                r.SetPropertyBlock(_mpb);
            }
        }

        readonly List<float> _scratchDist = new(8);

        void UpdateCapture()
        {
            if (race == null || race.runners == null || race.runners.Count == 0) return;
            // a new heat starts: wipe the last strip. Not on Ready itself: a finished single event (or gauntlet stage)
            // sits in Ready behind its match card, and the card shows this very texture (it went blank under it)
            var phase = race.Current;
            if (phase != TrackRaceEvent.Phase.Ready && _lastPhase == TrackRaceEvent.Phase.Ready && _columnsWritten > 0) ClearStrip();
            _lastPhase = phase;
            if (phase == TrackRaceEvent.Phase.Ready)
            {
                Capturing = false;
                return;
            }

            if (race.PhotoFinishActive && !Capturing)
            {
                Capturing = true;
                _sign = race.commandSpeed < 0f ? -1f : 1f;
                _finishX = (float)race.runners[0].runner.laneOriginX + _sign * race.distance;
            }

            if (!Capturing) return;
            if (race.Current == TrackRaceEvent.Phase.Result && _columnsWritten >= stripWidth)
            {
                Capturing = false;
                ComputeFinishMargin();
                return;
            }

            _scratchDist.Clear();
            bool crossing = false;
            for (int i = 0; i < race.runners.Count; i++)
            {
                var r = race.runners[i];
                float px = r.runner != null && r.runner.PelvisTransform != null ? r.runner.PelvisTransform.position.x : _finishX - _sign * 99f;
                float dist = (_finishX - px) * _sign;
                _scratchDist.Add(dist);
                if (Mathf.Abs(dist) < 0.12f) crossing = true;
            }
            RecordSlice(_scratchDist, crossing);
            ComputeFinishMargin();
        }

        void ComputeFinishMargin()
        {
            if (race == null || race.runners == null) return;
            float first = float.MaxValue, second = float.MaxValue;
            foreach (var r in race.runners)
            {
                if (r.finishS <= 0f) continue;
                if (r.finishS < first) { second = first; first = r.finishS; }
                else if (r.finishS < second) second = r.finishS;
            }
            ClosestMarginSeconds = second < float.MaxValue ? second - first : float.NaN;
        }
    }
}
