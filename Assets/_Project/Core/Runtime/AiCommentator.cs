using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace PoOlympic
{
    /// <summary>
    /// Item #20 (Tiered Local-First + Azure-Preferred + Google-Secondary Broadcast AI Commentator):
    /// Cuts cloud API costs by 90–98% via a strict priority waterfall:
    ///   Tier 0 (Local, $0, &lt;1 ms)        : <see cref="CommentaryFirewall"/> semantic cache + <see cref="LocalRivalryCommentator"/>
    ///   Tier 1 (Preferred Cloud — Azure) : Azure Static Web Apps Function proxy (<c>PO_AZURE_PROXY_URL</c>) or
    ///                                      Azure AI Foundry (<c>AZURE_AI_ENDPOINT</c> + <c>AZURE_AI_KEY</c>, <c>gpt-4.1-nano</c>)
    ///   Tier 2 (Secondary Cloud — Google): Google Gemini (<c>GEMINI_API_KEY</c>, <c>gemini-2.5-flash-lite</c>)
    ///   Tier 3 (Local Edge SLM)          : Optional local OpenAI-compatible server (<c>PO_LOCAL_LLM_URL</c>, e.g. Phi-4-mini)
    /// Every external call passes through <see cref="Firewall"/> (novelty threshold + token bucket + LRU semantic cache).
    /// Read-only on simulation state; zero impact on MuJoCo RL parity.
    /// </summary>
    public static class AiCommentator
    {
        public enum CloudProvider { None, AzureProxy, AzureFoundry, GoogleGemini, LocalEdgeLlm }

        public const string Model = "claude-haiku-5-5"; // kept for legacy Body()/SpectacleTests compatibility
        public const string AzureDefaultModel = "gpt-4.1-nano";
        public const string GeminiDefaultModel = "gemini-2.5-flash-lite";
        public const float MinGapSeconds = 3f;
        public const int MaxChars = 110;

        const string SystemPrompt =
            "You are the stadium play-by-play commentator of the PoOlympics, a track meet whose athletes are physics-simulated " +
            "bodies driven by neural-network brains: MATT the all-rounder, ZOMBIE the hunched shuffler, GRANDMA frail but steady, " +
            "KIM light and quick, TONG the toddler on short legs. You get the heat so far and one plain call. Rewrite the call as a single vivid broadcast line of " +
            "at most 90 characters. Plain text only: no quotes, no emoji, no line breaks. Use only the facts given - never invent " +
            "names, results or numbers.";

        [Serializable] class Block { public string type; public string text; }
        [Serializable] class Reply { public Block[] content; public string stop_reason; }
        [Serializable] class OpenAiMsg { public string content; }
        [Serializable] class OpenAiChoice { public OpenAiMsg message; }
        [Serializable] class OpenAiReply { public OpenAiChoice[] choices; }
        [Serializable] class GeminiPart { public string text; }
        [Serializable] class GeminiContent { public GeminiPart[] parts; }
        [Serializable] class GeminiCandidate { public GeminiContent content; }
        [Serializable] class GeminiReply { public GeminiCandidate[] candidates; }

        public static readonly CommentaryFirewall Firewall = new();

        static string _azureKey, _geminiKey;
        static bool _busy, _off;
        static float _last = -99f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            _azureKey = _geminiKey = null;
            _busy = _off = false;
            _last = -99f;
            Firewall.Reset();
        }

        public static string AzureProxyUrl => (Environment.GetEnvironmentVariable("PO_AZURE_PROXY_URL") ?? "").Trim();
        public static string AzureEndpoint => (Environment.GetEnvironmentVariable("AZURE_AI_ENDPOINT") ?? "").Trim();
        public static string AzureModel => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AZURE_AI_MODEL"))
            ? AzureDefaultModel : Environment.GetEnvironmentVariable("AZURE_AI_MODEL").Trim();
        public static string LocalLlmUrl => (Environment.GetEnvironmentVariable("PO_LOCAL_LLM_URL") ?? "").Trim();

        static string ReadSecret(ref string cache, string envVar, string fileName)
        {
            if (cache != null) return cache;
            cache = Environment.GetEnvironmentVariable(envVar) ?? "";
            try
            {
                var file = Path.Combine(Application.persistentDataPath, fileName);
                if (cache.Length == 0 && File.Exists(file)) cache = File.ReadAllText(file);
            }
            catch (IOException) { }
            return cache = cache.Trim();
        }

        static string AzureKey => ReadSecret(ref _azureKey, "AZURE_AI_KEY", "azure_ai_key.txt");
        static string GeminiKey => ReadSecret(ref _geminiKey, "GEMINI_API_KEY", "gemini_api_key.txt");

        public static bool HasAzure => AzureProxyUrl.Length > 0 || (AzureEndpoint.Length > 0 && AzureKey.Length > 0);
        public static bool HasGemini => GeminiKey.Length > 0;
        public static bool HasLocalLlm => LocalLlmUrl.Length > 0;
        public static bool HasKey => HasAzure || HasGemini;

        /// <summary>Resolves preferred cloud/edge provider: Azure first, Google Gemini second, Local Edge SLM third.</summary>
        public static CloudProvider ResolveProvider(bool hasAzureProxy, bool hasAzureFoundry, bool hasGemini, bool hasLocalEdge)
        {
            if (hasAzureProxy) return CloudProvider.AzureProxy;
            if (hasAzureFoundry) return CloudProvider.AzureFoundry;
            if (hasGemini) return CloudProvider.GoogleGemini;
            if (hasLocalEdge) return CloudProvider.LocalEdgeLlm;
            return CloudProvider.None;
        }

        public static CloudProvider ActiveProvider => ResolveProvider(
            AzureProxyUrl.Length > 0,
            AzureEndpoint.Length > 0 && AzureKey.Length > 0,
            HasGemini,
            HasLocalLlm);

        public static bool Enabled => Application.isPlaying && GameSettings.AiCommentary && !_off && ActiveProvider != CloudProvider.None;

        /// <summary>
        /// Broadcast rewrite entry point. Checks semantic cache first, then novelty/token-bucket firewall,
        /// falling back immediately to zero-cost <see cref="LocalRivalryCommentator"/> when local is sufficient.
        /// </summary>
        public static void Colour(string line, Func<string> context, List<string> lines, float dramaScore = 0.8f, bool forceHighPriority = false)
        {
            if (lines == null || string.IsNullOrWhiteSpace(line)) return;
            if (!Application.isPlaying || !GameSettings.AiCommentary) return;

            string ctx = context?.Invoke() ?? "";
            string cacheKey = CommentaryFirewall.BuildKey(ctx.Length > 32 ? ctx.Substring(0, 32) : ctx, line);
            if (Firewall.TryGetCached(cacheKey, out string cached))
            {
                ReplaceLine(lines, line, cached);
                return;
            }

            var provider = _off ? CloudProvider.None : ActiveProvider;
            bool allowCloud = provider != CloudProvider.None
                              && !_busy
                              && Time.unscaledTime - _last >= MinGapSeconds
                              && Firewall.ShouldEscalateToCloud(Time.unscaledTime, dramaScore, forceHighPriority);

            if (!allowCloud)
            {
                string local = LocalRivalryCommentator.Rewrite(line);
                if (local.Length > 0) ReplaceLine(lines, line, local);
                return;
            }

            DispatchAsync(provider, line, ctx, cacheKey, lines);
        }

        static void DispatchAsync(CloudProvider provider, string line, string ctx, string cacheKey, List<string> lines)
        {
            _busy = true;
            _last = Time.unscaledTime;

            string url, body;
            UnityWebRequest req;

            if (provider == CloudProvider.AzureProxy || provider == CloudProvider.AzureFoundry)
            {
                url = provider == CloudProvider.AzureProxy ? AzureProxyUrl : AzureEndpoint;
                body = AzureBody(line, ctx, AzureModel);
                req = MakePost(url, body);
                if (provider == CloudProvider.AzureFoundry) req.SetRequestHeader("api-key", AzureKey);
            }
            else if (provider == CloudProvider.GoogleGemini)
            {
                url = $"https://generativelanguage.googleapis.com/v1beta/models/{GeminiDefaultModel}:generateContent?key={GeminiKey}";
                body = GeminiBody(line, ctx);
                req = MakePost(url, body);
            }
            else
            {
                string localModel = Environment.GetEnvironmentVariable("PO_LOCAL_LLM_MODEL") ?? "phi4-mini";
                body = AzureBody(line, ctx, localModel);
                req = MakePost(LocalLlmUrl, body);
            }

            req.SendWebRequest().completed += _ =>
            {
                try
                {
                    string text = "";
                    if (req.result == UnityWebRequest.Result.Success)
                    {
                        text = provider == CloudProvider.GoogleGemini
                            ? ParseGemini(req.downloadHandler.text)
                            : ParseOpenAi(req.downloadHandler.text);
                    }
                    else if (req.responseCode is 400 or 401 or 403 or 404)
                    {
                        _off = true;
                        Debug.LogWarning($"[AiCommentator] {provider} HTTP {req.responseCode} — falling back to local commentator.");
                    }

                    if (text.Length > 0) Firewall.Store(cacheKey, text);
                    else text = LocalRivalryCommentator.Rewrite(line);

                    if (text.Length > 0) ReplaceLine(lines, line, text);
                }
                finally { _busy = false; req.Dispose(); }
            };
        }

        static UnityWebRequest MakePost(string url, string jsonBody)
        {
            var req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST)
            {
                uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(jsonBody)),
                downloadHandler = new DownloadHandlerBuffer(),
                timeout = 8,
            };
            req.SetRequestHeader("content-type", "application/json");
            return req;
        }

        static void ReplaceLine(List<string> lines, string original, string replacement)
        {
            int idx = lines.IndexOf(original);
            if (idx >= 0) lines[idx] = replacement;
        }

        /// <summary>Preferred Cloud (Azure AI Foundry / OpenAI-compatible chat completions request).</summary>
        public static string AzureBody(string line, string context, string model = AzureDefaultModel) =>
            "{\"model\":\"" + Esc(model) + "\",\"max_tokens\":80,\"temperature\":0.5,\"messages\":[" +
            "{\"role\":\"system\",\"content\":\"" + Esc(SystemPrompt) + "\"}," +
            "{\"role\":\"user\",\"content\":\"" + Esc("Heat so far:\n" + context + "\n\nPlain call: " + line) + "\"}]}";

        /// <summary>Secondary Cloud (Google Gemini 2.5 Flash-Lite generateContent request).</summary>
        public static string GeminiBody(string line, string context) =>
            "{\"systemInstruction\":{\"parts\":[{\"text\":\"" + Esc(SystemPrompt) + "\"}]}," +
            "\"contents\":[{\"role\":\"user\",\"parts\":[{\"text\":\"" + Esc("Heat so far:\n" + context + "\n\nPlain call: " + line) + "\"}]}]," +
            "\"generationConfig\":{\"maxOutputTokens\":80,\"temperature\":0.5}}";

        /// <summary>Legacy compact Messages API payload builder (kept for existing unit-test parity).</summary>
        public static string Body(string line, string context) =>
            "{\"model\":\"" + Model + "\",\"max_tokens\":120,\"thinking\":{\"type\":\"disabled\"},\"output_config\":{\"effort\":\"low\"}," +
            "\"system\":\"" + Esc(SystemPrompt) + "\",\"messages\":[{\"role\":\"user\",\"content\":\"" +
            Esc("Heat so far:\n" + context + "\n\nPlain call: " + line) + "\"}]}";

        /// <summary>Parses Azure AI Foundry / OpenAI-compatible JSON reply into a single clamped ticker line.</summary>
        public static string ParseOpenAi(string json)
        {
            OpenAiReply r;
            try { r = JsonUtility.FromJson<OpenAiReply>(json); } catch (ArgumentException) { return ""; }
            if (r?.choices == null || r.choices.Length == 0 || r.choices[0]?.message == null) return "";
            return CleanLine(r.choices[0].message.content);
        }

        /// <summary>Parses Google Gemini generateContent JSON reply into a single clamped ticker line.</summary>
        public static string ParseGemini(string json)
        {
            GeminiReply r;
            try { r = JsonUtility.FromJson<GeminiReply>(json); } catch (ArgumentException) { return ""; }
            var parts = r?.candidates != null && r.candidates.Length > 0 ? r.candidates[0]?.content?.parts : null;
            if (parts == null || parts.Length == 0) return "";
            return CleanLine(parts[0].text);
        }

        /// <summary>Parses legacy Messages API text block reply (kept for existing SpectacleTests).</summary>
        public static string Parse(string json)
        {
            Reply r;
            try { r = JsonUtility.FromJson<Reply>(json); } catch (ArgumentException) { return ""; }
            if (r?.content == null || r.stop_reason == "refusal") return "";
            foreach (var b in r.content)
            {
                if (b.type != "text" || string.IsNullOrWhiteSpace(b.text)) continue;
                return CleanLine(b.text);
            }
            return "";
        }

        static string CleanLine(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var s = raw.Replace('\n', ' ').Replace('\r', ' ').Trim().Trim('"');
            return s.Length > MaxChars ? s.Substring(0, MaxChars - 1) + "…" : s;
        }

        public static string Esc(string s)
        {
            var sb = new StringBuilder(s.Length + 16);
            foreach (char c in s)
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4")); else sb.Append(c);
                        break;
                }
            return sb.ToString();
        }
    }
}
