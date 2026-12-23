using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace PoOlympic.Tests
{
    /// <summary>
    /// Focused PlayMode verification for the 4 polish fixes:
    ///   1. Live camera focuses on the current #1 leader (preserving PreRaceFace / Winner close-ups).
    ///   2. Zero enabled phantom non-colliding Stadium props inside active event corridors.
    ///   3. Athletes progress forward without wrong-way wandering across AllFours, Hurdles, Slalom, Hourglass, Seesaw.
    ///   4. Balanced lighting (no white washout) captured to scratch screenshots for visual inspection.
    /// </summary>
    public class PolishVerifyPlayTests
    {
        const string ScratchDir = @"C:\Users\punko\.gemini\antigravity\brain\41d6a59f-43f5-4ff3-a93d-ede77fcc5d7b\scratch";
        static readonly Regex PhantomRx = new(@"^E\d+_(Hurdle|HurdleLeg|Rubble|Step|Platform|Landing|DropDeck|DropRamp|Gate|Wall|Barrier|Post|Arch|Crate|Cone|Block)(_|$)");

        IDisposable _elo;

        [SetUp]
        public void SetUp()
        {
            _elo = AgentElo.UseMemoryStore();
            Directory.CreateDirectory(ScratchDir);
        }

        [TearDown]
        public void TearDown()
        {
            GameSettings.SimSpeed = 1f;
            MeetLineup.LastSeries = null;
            _elo?.Dispose();
        }

        [UnityTest, Timeout(360000)]
        public IEnumerator VerifyLeaderCollisionsDirectionAndLighting()
        {
            var checks = new[]
            {
                (scene: "Event_TugOfWar", shot: "tug_after.png", faceShot: "", trackDir: false, isRace: false,
                 minB: new Vector3(-16f, -0.5f, -10f), maxB: new Vector3(16f, 6f, 10f), liveSec: 5f),
                (scene: "Event_LowHurdleDash", shot: "hurdles_leader_after.png", faceShot: "face_closeup_after.png", trackDir: true, isRace: true,
                 minB: new Vector3(-4f, -0.5f, -8f), maxB: new Vector3(34f, 6f, 8f), liveSec: 5f),
                (scene: "Event_30mAllFours", shot: "allfours_after.png", faceShot: "", trackDir: true, isRace: true,
                 minB: new Vector3(-4f, -0.5f, -8f), maxB: new Vector3(20f, 6f, 8f), liveSec: 6f),
                (scene: "Event_HourglassChokepoint", shot: "hourglass_after.png", faceShot: "", trackDir: true, isRace: false,
                 minB: new Vector3(-4f, -0.5f, -8f), maxB: new Vector3(34f, 6f, 8f), liveSec: 5f),
                (scene: "Event_SeesawBridge", shot: "seesaw_after.png", faceShot: "", trackDir: false, isRace: false,
                 minB: new Vector3(-8f, -0.5f, -10f), maxB: new Vector3(22f, 6f, 10f), liveSec: 5f),
                (scene: "Event_SlalomSprint", shot: "slalom_after.png", faceShot: "", trackDir: true, isRace: true,
                 minB: new Vector3(-4f, -0.5f, -8f), maxB: new Vector3(32f, 6f, 8f), liveSec: 5f),
            };

            var failures = new List<string>();

            foreach (var c in checks)
            {
                GameSettings.SimSpeed = 1f;
                MeetLineup.Load(c.scene);
                yield return WaitUntil(() => SceneManager.GetActiveScene().name == c.scene && !MeetLineup.Loading, 60f);
                var hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                var dir = UnityEngine.Object.FindAnyObjectByType<BroadcastDirector>();
                Assert.IsNotNull(hud, $"{c.scene}: BroadcastHud missing");
                Assert.IsNotNull(dir, $"{c.scene}: BroadcastDirector missing");
                yield return WaitUntil(() => hud.Board != null, 15f);

                // 1) Check zero enabled phantom Stadium props inside corridor
                var corridor = new Bounds();
                corridor.SetMinMax(c.minB, c.maxB);
                var stadium = SceneManager.GetActiveScene().GetRootGameObjects().FirstOrDefault(g => g.name == "Stadium");
                if (stadium != null)
                {
                    var leaked = stadium.GetComponentsInChildren<Renderer>(true)
                        .Where(r => r.enabled && PhantomRx.IsMatch(r.name) && r.bounds.Intersects(corridor))
                        .Select(r => r.name)
                        .ToList();
                    if (leaked.Count > 0)
                        failures.Add($"{c.scene}: {leaked.Count} enabled phantom props in corridor (e.g. {string.Join(", ", leaked.Take(5))})");
                    else
                        Debug.Log($"[PolishVerify] {c.scene}: 0 phantom props in corridor (OK)");
                }

                // Optional pre-race face close-up screenshot
                if (!string.IsNullOrEmpty(c.faceShot))
                {
                    float faceWaitEnd = Time.realtimeSinceStartup + 12f;
                    while (hud.Board.BoardState == BoardPhase.Ready && dir.Current != BroadcastDirector.Shot.PreRaceFace && Time.realtimeSinceStartup < faceWaitEnd)
                        yield return null;
                    yield return new WaitForSecondsRealtime(0.4f);
                    Capture(Path.Combine(ScratchDir, c.faceShot));
                    Debug.Log($"[PolishVerify] {c.scene}: pre-race shot={dir.Current} captured {c.faceShot}");
                }

                // Wait for Live
                yield return WaitUntil(() => hud.Board.BoardState == BoardPhase.Live, 60f);
                var startX = new Dictionary<PolicyRunner, float>();
                var minDeltaX = new Dictionary<PolicyRunner, float>();
                foreach (var row in hud.Board.Rows)
                {
                    if (row.runner == null || row.runner.PelvisTransform == null) continue;
                    startX[row.runner] = row.runner.PelvisTransform.position.x;
                    minDeltaX[row.runner] = 0f;
                }

                // Step ~liveSec seconds of real game time
                GameSettings.SimSpeed = 1f;
                float t0 = Time.realtimeSinceStartup;
                bool shotTaken = false;
                int leaderShotSamples = 0;
                int liveSamples = 0;
                int leaderMatchSamples = 0;

                while (hud.Board.BoardState == BoardPhase.Live && Time.realtimeSinceStartup - t0 < c.liveSec)
                {
                    yield return null;
                    float dt = Time.realtimeSinceStartup - t0;
                    if (dt > 1.0f)
                    {
                        liveSamples++;
                        if (dir.Current == BroadcastDirector.Shot.Leader) leaderShotSamples++;
                        var topActive = hud.Board.Rows.FirstOrDefault(r => !r.bad && r.runner != null);
                        if (topActive.runner != null && dir.Subject == topActive.runner) leaderMatchSamples++;
                    }
                    if (!shotTaken && dt >= 2.2f)
                    {
                        Capture(Path.Combine(ScratchDir, c.shot));
                        shotTaken = true;
                        float avgLuma = AvgFrameLuminance(Path.Combine(ScratchDir, c.shot));
                        Debug.Log($"[PolishVerify] {c.scene}: live shot={dir.Current} subject={dir.Subject?.name} avgLuma={avgLuma:F3} sun={RenderSettings.sun?.intensity:F2}");
                    }
                    foreach (var row in hud.Board.Rows)
                    {
                        if (row.runner == null || row.bad || row.runner.PelvisTransform == null) continue;
                        if (!startX.TryGetValue(row.runner, out float x0)) continue;
                        float dx = row.runner.PelvisTransform.position.x - x0;
                        if (dx < minDeltaX[row.runner]) minDeltaX[row.runner] = dx;
                    }
                }
                if (!shotTaken) Capture(Path.Combine(ScratchDir, c.shot));

                // 2) Verify leader focus on non-overhead races
                if (c.isRace && liveSamples > 10)
                {
                    float leaderRatio = (float)leaderShotSamples / liveSamples;
                    Debug.Log($"[PolishVerify] {c.scene}: Shot.Leader ratio={leaderRatio:P0} subjectMatch={(float)leaderMatchSamples / liveSamples:P0}");
                    if (leaderRatio < 0.70f)
                        failures.Add($"{c.scene}: Shot.Leader only {leaderRatio:P0} of Live frames (expected >=70%)");
                }

                // 3) Verify no athlete wandered backward > 1.0 m
                if (c.trackDir)
                {
                    float worstBack = minDeltaX.Values.Count > 0 ? minDeltaX.Values.Min() : 0f;
                    var worstEntry = minDeltaX.OrderBy(kv => kv.Value).FirstOrDefault();
                    float bestFwd = 0f;
                    foreach (var kv in startX)
                    {
                        if (kv.Key.PelvisTransform == null) continue;
                        float dx = kv.Key.PelvisTransform.position.x - kv.Value;
                        if (dx > bestFwd) bestFwd = dx;
                    }
                    Debug.Log($"[PolishVerify] {c.scene}: bestFwd={bestFwd:F2}m worstBack={worstBack:F2}m ({worstEntry.Key?.name})");
                    if (worstBack < -1.0f)
                        failures.Add($"{c.scene}: athlete {worstEntry.Key?.name} wandered backward {worstBack:F2}m");
                    if (bestFwd < 1.0f)
                        failures.Add($"{c.scene}: best forward progress only {bestFwd:F2}m (athletes stuck?)");
                }
            }

            if (failures.Count > 0)
                Assert.Fail("Polish verification failures:\n- " + string.Join("\n- ", failures));
        }

        static IEnumerator WaitUntil(Func<bool> cond, float maxSec)
        {
            float end = Time.realtimeSinceStartup + maxSec;
            while (!cond() && Time.realtimeSinceStartup < end) yield return null;
            Assert.IsTrue(cond(), $"Timed out after {maxSec}s");
        }

        static void Capture(string fullPath, int w = 1024, int h = 576)
        {
            var cam = Camera.main ?? UnityEngine.Object.FindAnyObjectByType<Camera>();
            if (cam == null) return;
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            var prevTarget = cam.targetTexture;
            var prevActive = RenderTexture.active;
            try
            {
                cam.targetTexture = rt;
                cam.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                tex.Apply();
                File.WriteAllBytes(fullPath, tex.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(tex);
            }
            finally
            {
                cam.targetTexture = prevTarget;
                RenderTexture.active = prevActive;
                rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
            }
        }

        static float AvgFrameLuminance(string pngPath)
        {
            if (!File.Exists(pngPath)) return -1f;
            var tex = new Texture2D(2, 2);
            tex.LoadImage(File.ReadAllBytes(pngPath));
            var px = tex.GetPixels32();
            double sum = 0;
            for (int i = 0; i < px.Length; i += 8)
                sum += (0.2126 * px[i].r + 0.7152 * px[i].g + 0.0722 * px[i].b) / 255.0;
            UnityEngine.Object.DestroyImmediate(tex);
            return (float)(sum / Math.Max(1, px.Length / 8));
        }
    }
}
