using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Follow-Up #2 (One-Click Highlight Sharing &amp; Post-Race Photo-Finish Exporter):
    /// Exports a self-contained highlight package for the finished heat:
    ///   - <c>photo_finish.png</c> (when <see cref="PhotoFinishRecorder"/> captured a finish strip)
    ///   - <c>highlight_card.json</c> (event title, winner, close-finish margin, peak tension timestamp)
    ///   - <c>telemetry.jsonl</c> (structured heat telemetry from <see cref="TelemetryExporter"/>)
    ///   - <c>replay_meta.json</c> (recorded fp16 replay buffer stats from <see cref="InstantReplay"/>)
    /// Zero Instantiate/Destroy calls (passes RuntimeRulesTests), zero PhysX, WebGL-safe fallback.
    /// </summary>
    public static class HighlightClipExporter
    {
        [Serializable]
        public sealed class HighlightCard
        {
            public string eventTitle = "";
            public string subtitle = "";
            public int heatNumber;
            public string winner = "";
            public string winningMark = "";
            public float photoMarginSeconds;
            public bool hasPhotoFinishPng;
            public float peakTensionTimeSeconds;
            public float peakTension;
            public string exportedUtc = "";
        }

        public readonly struct ExportResult
        {
            public readonly bool SavedToDisk;
            public readonly string OutputFolder;
            public readonly string SummaryLabel;
            public readonly string CardJson;

            public ExportResult(bool savedToDisk, string outputFolder, string summaryLabel, string cardJson)
            {
                SavedToDisk = savedToDisk;
                OutputFolder = outputFolder;
                SummaryLabel = summaryLabel;
                CardJson = cardJson;
            }
        }

        public static event Action<ExportResult> OnHighlightExported;

        public static ExportResult ExportHighlight(
            string eventTitle,
            string subtitle,
            int heatNumber,
            string winner,
            string winningMark,
            PhotoFinishRecorder photoFinish,
            TelemetryExporter telemetry,
            InstantReplay replay,
            string overrideRootDir = null)
        {
            bool hasPhoto = photoFinish != null && photoFinish.StripTexture != null && photoFinish.HasCapture;
            var card = new HighlightCard
            {
                eventTitle = eventTitle ?? "PoOlympics",
                subtitle = subtitle ?? "",
                heatNumber = heatNumber,
                winner = winner ?? "",
                winningMark = winningMark ?? "",
                photoMarginSeconds = photoFinish != null && !float.IsNaN(photoFinish.ClosestMarginSeconds)
                    ? photoFinish.ClosestMarginSeconds : -1f,
                hasPhotoFinishPng = hasPhoto,
                peakTensionTimeSeconds = telemetry != null ? telemetry.BestHighlight.peakTimeSeconds : 0f,
                peakTension = telemetry != null ? telemetry.BestHighlight.peakTension : 0f,
                exportedUtc = DateTime.UtcNow.ToString("o"),
            };
            string cardJson = JsonUtility.ToJson(card, true);

            // WebGL sandboxes local file paths unless overridden in tests
            if (Application.platform == RuntimePlatform.WebGLPlayer && string.IsNullOrEmpty(overrideRootDir))
            {
                var webRes = new ExportResult(false, "", "Highlight ready (Web)", cardJson);
                OnHighlightExported?.Invoke(webRes);
                return webRes;
            }

            try
            {
                string root = string.IsNullOrEmpty(overrideRootDir)
                    ? Path.Combine(Application.persistentDataPath, "Highlights")
                    : overrideRootDir;
                string safeName = Sanitize(eventTitle ?? "Event");
                string folder = Path.Combine(root, $"{safeName}_H{heatNumber}_{DateTime.UtcNow:yyyyMMdd_HHmmss}");
                Directory.CreateDirectory(folder);

                File.WriteAllText(Path.Combine(folder, "highlight_card.json"), cardJson, Encoding.UTF8);

                if (hasPhoto)
                {
                    byte[] png = photoFinish.StripTexture.EncodeToPNG();
                    if (png != null && png.Length > 0)
                        File.WriteAllBytes(Path.Combine(folder, "photo_finish.png"), png);
                }

                if (telemetry != null && telemetry.SampleCount > 0)
                    File.WriteAllText(Path.Combine(folder, "telemetry.jsonl"), telemetry.BuildJsonl(), Encoding.UTF8);

                if (replay != null)
                    File.WriteAllText(Path.Combine(folder, "replay_meta.json"), replay.ExportMetadataJson(), Encoding.UTF8);

                var res = new ExportResult(true, folder, "Saved Clip ✓", cardJson);
                OnHighlightExported?.Invoke(res);
                return res;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[HighlightClipExporter] Export failed: {ex.Message}");
                return new ExportResult(false, "", "Save Failed", cardJson);
            }
        }

        static string Sanitize(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
                sb.Append(char.IsLetterOrDigit(c) ? c : '_');
            return sb.Length > 0 ? sb.ToString() : "Heat";
        }
    }
}
