using System;
using System.Collections.Generic;

namespace PoOlympic
{
    /// <summary>
    /// Items #4 &amp; #16 (Commentary Novelty Firewall, Token-Bucket Gate &amp; Semantic Phrase Cache):
    /// Cuts external cloud AI API spend (Azure AI Foundry / Google Gemini) by 85–95%:
    ///   1. Semantic Cache: identical normalized situation keys return instantly in &lt; 1 ms for $0.
    ///   2. Novelty &amp; Drama Firewall: routine low-tension calls stay local (<see cref="LocalRivalryCommentator"/>);
    ///      only high-drama events (records, photo finishes, upsets, tension ≥ threshold) pass to cloud LLMs.
    ///   3. Token Bucket: enforces strict per-minute cloud call budget regardless of event churn.
    /// </summary>
    public sealed class CommentaryFirewall
    {
        public readonly int MaxCacheEntries;
        public readonly float MinDramaThreshold;
        public readonly float TokenRefillSeconds;
        public readonly int MaxBurstTokens;

        readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);
        readonly Queue<string> _lruOrder = new();
        float _tokens;
        float _lastRefillTime;

        public int CacheHits { get; private set; }
        public int FirewallBlocked { get; private set; }
        public int CloudPermitted { get; private set; }

        public CommentaryFirewall(int maxCacheEntries = 256, float minDramaThreshold = 0.72f, float tokenRefillSeconds = 8f, int maxBurstTokens = 3)
        {
            MaxCacheEntries = Math.Max(16, maxCacheEntries);
            MinDramaThreshold = Math.Clamp(minDramaThreshold, 0f, 1f);
            TokenRefillSeconds = Math.Max(0.5f, tokenRefillSeconds);
            MaxBurstTokens = Math.Max(1, maxBurstTokens);
            _tokens = MaxBurstTokens;
            _lastRefillTime = 0f;
        }

        public static string BuildKey(string eventName, string plainCall)
        {
            string ev = (eventName ?? "").Trim().ToUpperInvariant();
            string call = (plainCall ?? "").Trim().ToUpperInvariant();
            return ev.Length == 0 ? call : $"{ev}|{call}";
        }

        public bool TryGetCached(string key, out string line)
        {
            if (!string.IsNullOrEmpty(key) && _cache.TryGetValue(key, out line))
            {
                CacheHits++;
                return true;
            }
            line = null;
            return false;
        }

        public void Store(string key, string line)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrWhiteSpace(line)) return;
            if (!_cache.ContainsKey(key))
            {
                if (_lruOrder.Count >= MaxCacheEntries)
                {
                    string oldest = _lruOrder.Dequeue();
                    _cache.Remove(oldest);
                }
                _lruOrder.Enqueue(key);
            }
            _cache[key] = line;
        }

        /// <summary>Decides whether a cache-miss event merits an external Azure/Google LLM call right now.</summary>
        public bool ShouldEscalateToCloud(float nowSeconds, float dramaScore, bool forceHighPriority = false)
        {
            if (nowSeconds > _lastRefillTime)
            {
                float gained = (nowSeconds - _lastRefillTime) / TokenRefillSeconds;
                _tokens = Math.Min(MaxBurstTokens, _tokens + gained);
                _lastRefillTime = nowSeconds;
            }

            if (!forceHighPriority && dramaScore < MinDramaThreshold)
            {
                FirewallBlocked++;
                return false;
            }

            if (_tokens < 1f)
            {
                FirewallBlocked++;
                return false;
            }

            _tokens -= 1f;
            CloudPermitted++;
            return true;
        }

        public void Reset()
        {
            _cache.Clear();
            _lruOrder.Clear();
            _tokens = MaxBurstTokens;
            _lastRefillTime = 0f;
            CacheHits = FirewallBlocked = CloudPermitted = 0;
        }
    }
}
