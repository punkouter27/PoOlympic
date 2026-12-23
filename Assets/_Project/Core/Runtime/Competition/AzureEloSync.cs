using System;
using System.Collections;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace PoOlympic
{
    [Serializable]
    public sealed class AzureEloConfig
    {
        public bool enabled = true;
        public string apiBaseUrl = "https://icy-field-055e0430f.6.azurestaticapps.net";
        public int timeoutSeconds = 8;
    }

    /// <summary>
    /// Offline-first Azure Table Storage sync client for <see cref="AgentElo"/>.
    /// Talks to the PoOlympic Static Web App's managed Azure Functions API (`/api/elo`):
    ///   - WebGL Static Web App -> relative `/api/elo` (same-origin, zero CORS)
    ///   - Local PC / Editor / Android phone -> `AzureEloConfig.apiBaseUrl` + `/api/elo`
    ///   - Optional env override `PO_ELO_API_URL` (e.g., local `func start` testing)
    /// Zero PhysX, zero runtime Instantiate/Destroy, never touches live Azure during unit/PlayMode tests
    /// (`AgentElo.IsCustomStore` skips sync automatically).
    /// </summary>
    public sealed class AzureEloSync : MonoBehaviour
    {
        public const string ConfigResource = "AzureEloConfig";
        public const string EnvOverrideKey = "PO_ELO_API_URL";
        public const string EloApiPath = "/api/elo";
        public const string HealthApiPath = "/api/elo/health";

        static AzureEloSync _instance;
        static AzureEloConfig _cachedConfig;
        static bool _warnedOffline;

        bool _syncInFlight;
        bool _resetPending;
        StatsSave _pendingPush;
        bool _hasPendingPush;
        bool _initialPullDone;

        public static bool UsesPhysX => false;
        public static bool IsActive => _instance != null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            _instance = null;
            _cachedConfig = null;
            _warnedOffline = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AutoBootstrap()
        {
            if (!Application.isPlaying || AgentElo.IsCustomStore) return;
            var cfg = LoadConfig();
            if (cfg == null || !cfg.enabled) return;
            EnsureInstance();
        }

        public static AzureEloConfig LoadConfig()
        {
            if (_cachedConfig != null) return _cachedConfig;
            var ta = Resources.Load<TextAsset>(ConfigResource);
            if (ta != null && !string.IsNullOrWhiteSpace(ta.text))
            {
                try { _cachedConfig = JsonUtility.FromJson<AzureEloConfig>(ta.text); }
                catch (ArgumentException) { _cachedConfig = null; }
            }
            _cachedConfig ??= new AzureEloConfig();
            return _cachedConfig;
        }

        /// <summary>Pure endpoint resolver (unit-tested offline across WebGL, Android, Windows, and env override).</summary>
        public static string ResolveEndpoint(string relativeApiPath, RuntimePlatform platform, string envOverride, string configuredBaseUrl)
        {
            string rel = string.IsNullOrWhiteSpace(relativeApiPath) ? EloApiPath : relativeApiPath.Trim();
            if (!rel.StartsWith("/")) rel = "/" + rel;

            if (!string.IsNullOrWhiteSpace(envOverride))
                return envOverride.Trim().TrimEnd('/') + rel;

            if (platform == RuntimePlatform.WebGLPlayer)
                return rel;

            string baseUrl = (configuredBaseUrl ?? "").Trim().TrimEnd('/');
            return string.IsNullOrEmpty(baseUrl) ? rel : baseUrl + rel;
        }

        public static string CurrentEloUrl() =>
            ResolveEndpoint(EloApiPath, Application.platform, Environment.GetEnvironmentVariable(EnvOverrideKey), LoadConfig().apiBaseUrl);

        static void EnsureInstance()
        {
            if (_instance != null) return;
            var go = new GameObject("AzureEloSync");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<AzureEloSync>();
        }

        public static void NotifyLocalSave(StatsSave snapshot)
        {
            if (!Application.isPlaying || AgentElo.IsCustomStore) return;
            var cfg = LoadConfig();
            if (cfg == null || !cfg.enabled || snapshot == null) return;
            EnsureInstance();
            _instance._pendingPush = snapshot;
            _instance._hasPendingPush = true;
            _instance._resetPending = false;
            _instance.PumpQueue();
        }

        public static void NotifyLocalReset()
        {
            if (!Application.isPlaying || AgentElo.IsCustomStore) return;
            var cfg = LoadConfig();
            if (cfg == null || !cfg.enabled) return;
            EnsureInstance();
            _instance._pendingPush = null;
            _instance._hasPendingPush = false;
            _instance._resetPending = true;
            _instance.PumpQueue();
        }

        void Start()
        {
            if (AgentElo.IsCustomStore || _initialPullDone) return;
            _initialPullDone = true;
            StartCoroutine(PullFromCloud());
        }

        void PumpQueue()
        {
            if (_syncInFlight || !gameObject.activeInHierarchy) return;
            if (_resetPending)
            {
                _resetPending = false;
                StartCoroutine(DeleteCloud());
            }
            else if (_hasPendingPush && _pendingPush != null)
            {
                var snap = _pendingPush;
                _pendingPush = null;
                _hasPendingPush = false;
                StartCoroutine(PushToCloud(snap));
            }
        }

        IEnumerator PullFromCloud()
        {
            _syncInFlight = true;
            string url = CurrentEloUrl();
            int timeout = Mathf.Clamp(LoadConfig().timeoutSeconds, 2, 30);

            using var req = UnityWebRequest.Get(url);
            req.timeout = timeout;
            yield return req.SendWebRequest();

            _syncInFlight = false;
            if (AgentElo.IsCustomStore) yield break;

            if (req.result != UnityWebRequest.Result.Success || string.IsNullOrWhiteSpace(req.downloadHandler?.text))
            {
                LogOfflineOnce($"GET {url} failed ({req.error}); continuing with local cache.");
                PumpQueue();
                yield break;
            }

            StatsSave cloud = null;
            try { cloud = JsonUtility.FromJson<StatsSave>(req.downloadHandler.text); }
            catch (ArgumentException e)
            {
                LogOfflineOnce($"GET {url} returned invalid JSON ({e.Message}); continuing with local cache.");
                PumpQueue();
                yield break;
            }

            if (cloud != null)
            {
                bool needsPush = AgentElo.ApplyCloudSnapshot(cloud);
                if (needsPush && !_hasPendingPush && !_resetPending)
                {
                    _pendingPush = AgentElo.ExportSnapshotCopy();
                    _hasPendingPush = true;
                }
            }
            PumpQueue();
        }

        IEnumerator PushToCloud(StatsSave snapshot)
        {
            _syncInFlight = true;
            string url = CurrentEloUrl();
            int timeout = Mathf.Clamp(LoadConfig().timeoutSeconds, 2, 30);
            string json = JsonUtility.ToJson(snapshot);

            using var req = new UnityWebRequest(url, "POST");
            req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
            req.downloadHandler = new DownloadHandlerBuffer();
            req.timeout = timeout;
            req.SetRequestHeader("Content-Type", "application/json");
            yield return req.SendWebRequest();

            _syncInFlight = false;
            if (req.result != UnityWebRequest.Result.Success)
                LogOfflineOnce($"POST {url} failed ({req.error}); local save retained.");

            PumpQueue();
        }

        IEnumerator DeleteCloud()
        {
            _syncInFlight = true;
            string url = CurrentEloUrl();
            int timeout = Mathf.Clamp(LoadConfig().timeoutSeconds, 2, 30);

            using var req = UnityWebRequest.Delete(url);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.timeout = timeout;
            req.SetRequestHeader("X-Confirm-Reset", "true");
            yield return req.SendWebRequest();

            _syncInFlight = false;
            if (req.result != UnityWebRequest.Result.Success)
                LogOfflineOnce($"DELETE {url} failed ({req.error}); local reset retained.");

            PumpQueue();
        }

        static void LogOfflineOnce(string msg)
        {
            if (_warnedOffline) return;
            _warnedOffline = true;
            Debug.LogWarning("[AzureEloSync] " + msg);
        }
    }
}
