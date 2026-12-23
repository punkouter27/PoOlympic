using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace PoOlympic.Tests
{
    /// <summary>Offline EditMode tests for Azure Table Storage ELO sync (zero live Azure calls).</summary>
    public class AzureEloSyncTests
    {
        [Test]
        public void ResolveEndpoint_HandlesWebGlAndroidWindowsAndOverride()
        {
            const string baseUrl = "https://icy-field-055e0430f.6.azurestaticapps.net";

            Assert.AreEqual("/api/elo",
                AzureEloSync.ResolveEndpoint("/api/elo", RuntimePlatform.WebGLPlayer, "", baseUrl),
                "WebGL uses same-origin relative path (zero CORS)");
            Assert.AreEqual(baseUrl + "/api/elo",
                AzureEloSync.ResolveEndpoint("/api/elo", RuntimePlatform.Android, "", baseUrl),
                "Android uses configured Static Web App API origin");
            Assert.AreEqual(baseUrl + "/api/elo",
                AzureEloSync.ResolveEndpoint("/api/elo", RuntimePlatform.WindowsEditor, "", baseUrl),
                "Windows Editor uses configured Static Web App API origin");
            Assert.AreEqual(baseUrl + "/api/elo",
                AzureEloSync.ResolveEndpoint("/api/elo", RuntimePlatform.WindowsPlayer, "", baseUrl + "/"),
                "Trailing slash trimmed cleanly");
            Assert.AreEqual("http://localhost:7071/api/elo",
                AzureEloSync.ResolveEndpoint("api/elo", RuntimePlatform.WebGLPlayer, "http://localhost:7071/", baseUrl),
                "Env override always wins across platforms");
        }

        [Test]
        public void ConfigResource_LoadsValidAzureEndpoint()
        {
            var cfg = AzureEloSync.LoadConfig();
            Assert.IsNotNull(cfg);
            Assert.IsTrue(cfg.enabled);
            StringAssert.StartsWith("https://", cfg.apiBaseUrl);
            Assert.IsFalse(AzureEloSync.UsesPhysX);
        }

        [Test]
        public void ApplyCloudSnapshot_MergesAndRespectsOfflineLocalProgress()
        {
            using (AgentElo.UseMemoryStore())
            {
                Assert.IsTrue(AgentElo.IsCustomStore, "Custom/memory stores never trigger live Azure HTTP sync");
                int changedCount = 0;
                void OnChanged() => changedCount++;
                AgentElo.Changed += OnChanged;
                try
                {
                    // Empty cloud when local has data -> signals push upward
                    AgentElo.RecordEvent(new[] { "MATT", "KIM" }, new[] { 10, 8 }, 1, "Event_LowHurdleDash");
                    Assert.Greater(changedCount, 0);
                    Assert.IsTrue(AgentElo.ApplyCloudSnapshot(new StatsSave()), "Empty cloud should trigger upload");

                    // Newer cloud snapshot -> updates local and raises Changed
                    int before = changedCount;
                    var cloud = new StatsSave { schema_version = 1, next_match_id = 50 };
                    cloud.agents.Add(new AgentStats { agent = "GRANDPA", elo = 1321.5, matches = 12, match_wins = 5 });
                    cloud.matches.Add(new MatchRecord { id = 49, event_number = 16, event_name = "Event_TugOfWar" });
                    bool needsPush = AgentElo.ApplyCloudSnapshot(cloud);
                    Assert.IsFalse(needsPush, "Cloud ahead should not trigger push back");
                    Assert.Greater(changedCount, before, "Changed event must refresh menu UI");
                    Assert.AreEqual(1321.5f, AgentElo.GetElo("GRANDPA"), 0.01f);
                    Assert.AreEqual(49, AgentElo.History(1).Single().id);

                    // Older cloud snapshot -> local kept, signals push
                    var staleCloud = new StatsSave { schema_version = 1, next_match_id = 2 };
                    staleCloud.agents.Add(new AgentStats { agent = "GRANDPA", elo = 900.0 });
                    Assert.IsTrue(AgentElo.ApplyCloudSnapshot(staleCloud), "Stale cloud must not overwrite newer local save");
                    Assert.AreEqual(1321.5f, AgentElo.GetElo("GRANDPA"), 0.01f);
                }
                finally
                {
                    AgentElo.Changed -= OnChanged;
                }
            }
        }
    }
}
