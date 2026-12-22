using System;
using System.Collections;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace PoOlympic
{
    /// <summary>
    /// Offline-safe, Azure-first AI commentary &amp; telemetry client (Google fallback strictly when Azure lacks a
    /// required modality or cost tier). Defaults cleanly to deterministic local recaps with zero hardcoded secrets
    /// and zero network warnings when no environment endpoint/key is configured. Zero PhysX.
    /// </summary>
    public static class AzureAiClient
    {
        public static bool UsesPhysX => false;

        public static string AzureEndpoint => Environment.GetEnvironmentVariable("PO_AZURE_OPENAI_ENDPOINT") ?? "";
        public static string AzureKey => Environment.GetEnvironmentVariable("PO_AZURE_OPENAI_KEY") ?? "";
        public static string AzureDeployment => Environment.GetEnvironmentVariable("PO_AZURE_OPENAI_DEPLOYMENT") ?? "gpt-4o-mini";
        public static string GoogleEndpoint => Environment.GetEnvironmentVariable("PO_GOOGLE_AI_ENDPOINT") ?? "";
        public static string GoogleKey => Environment.GetEnvironmentVariable("PO_GOOGLE_AI_KEY") ?? "";

        public static bool IsLiveConfigured =>
            (!string.IsNullOrWhiteSpace(AzureEndpoint) && !string.IsNullOrWhiteSpace(AzureKey)) ||
            (!string.IsNullOrWhiteSpace(GoogleEndpoint) && !string.IsNullOrWhiteSpace(GoogleKey));

        /// <summary>Returns "AzureAppInsights" by default, falling back to "GoogleCloudMonitoring" only on cost/capability gap.</summary>
        public static string TelemetryEndpointName(bool azureSupportsModality = true, bool azureWithinCostTier = true)
        {
            string provider = PoOlympicLiveHub.CloudPolicy.SelectEndpoint(azureSupportsModality, azureWithinCostTier);
            return provider == "Azure" ? PoOlympicLiveHub.CloudPolicy.TelemetryService : "GoogleCloudMonitoring";
        }

        /// <summary>Builds a deterministic, offline post-race rivalry recap using the live RivalryMemoryRing.</summary>
        public static string BuildOfflineRecap(string winnerId, string runnerUpId, string eventName)
        {
            string w = string.IsNullOrWhiteSpace(winnerId) ? "WINNER" : winnerId.Trim().ToUpperInvariant();
            string r = string.IsNullOrWhiteSpace(runnerUpId) ? "THE FIELD" : runnerUpId.Trim().ToUpperInvariant();
            string ev = string.IsNullOrWhiteSpace(eventName) ? "the event" : eventName.Trim();
            int h2h = PoOlympicLiveHub.Rivalries.HeadToHeadWins(w, r) + PoOlympicLiveHub.Rivalries.HeadToHeadWins(r, w);
            string tag = h2h >= 2 ? "HEATED RIVALRY" : h2h >= 1 ? "REMATCH BREWING" : "CLEAN WIN";
            string recap = $"[{tag}] {w} edges {r} in {ev} (meetings {h2h}).";
            PoOlympicLiveHub.LatestRecapLine = recap;
            return recap;
        }

        /// <summary>
        /// Requests a rivalry recap via Azure OpenAI (or Google fallback when configured); immediately returns the
        /// deterministic offline recap when unconfigured or on network error/timeout.
        /// </summary>
        public static void RequestRivalryRecap(MonoBehaviour host, string winnerId, string runnerUpId, string eventName, Action<string> onComplete)
        {
            string fallback = BuildOfflineRecap(winnerId, runnerUpId, eventName);
            if (host == null || !IsLiveConfigured)
            {
                onComplete?.Invoke(fallback);
                return;
            }
            host.StartCoroutine(PostRecapCoroutine(winnerId, runnerUpId, eventName, fallback, onComplete));
        }

        static IEnumerator PostRecapCoroutine(string winnerId, string runnerUpId, string eventName, string fallback, Action<string> onComplete)
        {
            bool hasAzure = !string.IsNullOrWhiteSpace(AzureEndpoint) && !string.IsNullOrWhiteSpace(AzureKey);
            string provider = PoOlympicLiveHub.CloudPolicy.SelectEndpoint(hasAzure, true);
            string prompt = PoOlympicLiveHub.Rivalries.BuildAzureRecapPrompt(PoOlympicLiveHub.CloudPolicy);
            string url;
            string body;
            bool isAzure = provider == "Azure" && hasAzure;

            if (isAzure)
            {
                url = $"{AzureEndpoint.TrimEnd('/')}/openai/deployments/{AzureDeployment}/chat/completions?api-version=2024-10-21";
                body = $"{{\"messages\":[{{\"role\":\"user\",\"content\":\"{EscapeJson(prompt)}\"}}],\"max_tokens\":60}}";
            }
            else if (!string.IsNullOrWhiteSpace(GoogleEndpoint) && !string.IsNullOrWhiteSpace(GoogleKey))
            {
                url = GoogleEndpoint;
                body = $"{{\"contents\":[{{\"parts\":[{{\"text\":\"{EscapeJson(prompt)}\"}}]}}]}}";
            }
            else
            {
                onComplete?.Invoke(fallback);
                yield break;
            }

            using var req = new UnityWebRequest(url, "POST");
            req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
            req.downloadHandler = new DownloadHandlerBuffer();
            req.timeout = 4;
            req.SetRequestHeader("Content-Type", "application/json");
            if (isAzure) req.SetRequestHeader("api-key", AzureKey);
            else req.SetRequestHeader("x-goog-api-key", GoogleKey);

            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success || string.IsNullOrWhiteSpace(req.downloadHandler?.text))
            {
                onComplete?.Invoke(fallback);
                yield break;
            }

            string text = req.downloadHandler.text.Trim();
            PoOlympicLiveHub.LatestRecapLine = text.Length > 240 ? text.Substring(0, 240) : text;
            onComplete?.Invoke(PoOlympicLiveHub.LatestRecapLine);
        }

        static string EscapeJson(string s) =>
            (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
    }
}
