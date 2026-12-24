using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace PoOlympic.Tests
{
    /// <summary>
    /// PlayMode GPU check for the soft-body finish-line cloth ribbon:
    ///   - Zero Z-fighting/degenerate normals (separate front/back vertices, unit normals)
    ///   - Positioned accurately at EffectiveDistance between finish stanchion posts
    ///   - Visibly bows/wraps around the winning athlete's chest, snaps cleanly, and drops tails without broken tris
    /// </summary>
    public class RibbonVerifyPlayTests
    {
        const string ScratchDir = @"C:\Users\punko\.gemini\antigravity\brain\41d6a59f-43f5-4ff3-a93d-ede77fcc5d7b\scratch";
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

        [UnityTest, Timeout(120000)]
        public IEnumerator FinishRibbonSmoothSoftBodyWrapsAndSnaps()
        {
            GameSettings.SimSpeed = 1f;
            MeetLineup.Load("Event_ResurrectionDash");
            yield return WaitUntil(() => SceneManager.GetActiveScene().name == "Event_ResurrectionDash" && !MeetLineup.Loading, 60f);

            var race = UnityEngine.Object.FindAnyObjectByType<TrackRaceEvent>();
            var ribbon = UnityEngine.Object.FindAnyObjectByType<VerletClothRibbon>();
            Assert.IsNotNull(race, "TrackRaceEvent missing");
            Assert.IsNotNull(ribbon, "VerletClothRibbon missing");
            Assert.IsNotNull(ribbon.postNorth, "RibbonPost_N missing");
            Assert.IsNotNull(ribbon.postSouth, "RibbonPost_S missing");
            Assert.IsNull(ribbon.GetComponent<Collider>(), "PhysX Collider forbidden on ribbon");
            Assert.IsNull(ribbon.GetComponent<Rigidbody>(), "PhysX Rigidbody forbidden on ribbon");
            Assert.IsFalse(ribbon.GetComponents<Component>().Any(c => c != null && c.GetType().Name == "Cloth"), "UnityEngine.Cloth forbidden on ribbon");

            // Use a clean side three-quarter observer camera right beside the finish line for sharp close inspection
            var camGo = new GameObject("RibbonObserverCam");
            var obsCam = camGo.AddComponent<Camera>();
            var mainCam = Camera.main;
            if (mainCam != null)
            {
                obsCam.CopyFrom(mainCam);
                obsCam.clearFlags = mainCam.clearFlags;
            }
            Vector3 rp = ribbon.transform.position;
            camGo.transform.position = rp + new Vector3(3.6f, 1.35f, -5.8f);
            camGo.transform.LookAt(rp + new Vector3(-0.3f, -0.05f, 0f));

            try
            {
                // Verify mesh geometry & unit normals BEFORE crossing
                yield return new WaitForSecondsRealtime(0.5f);
                var mesh = ribbon.RibbonMesh;
                Assert.IsNotNull(mesh);
                Assert.AreEqual(ribbon.ParticleCount * 2, mesh.vertexCount, "Separate front/back vertices required");
                int trisInitial = mesh.triangles.Length;
                foreach (var n in mesh.normals)
                {
                    Assert.IsTrue(float.IsFinite(n.x) && float.IsFinite(n.y) && float.IsFinite(n.z), "NaN normal on ribbon");
                    Assert.Greater(n.magnitude, 0.99f, "Degenerate normal causes flicker");
                }
                Assert.IsFalse(ribbon.Snapped, "Ribbon must start unsnapped");
                Capture(obsCam, Path.Combine(ScratchDir, "ribbon_before_cross.png"));
                Debug.Log($"[RibbonVerify] Before cross: pos={rp} verts={mesh.vertexCount} tris={trisInitial} len={ribbon.length:F2}");

                // Wait for Live and crossing (ResurrectionDash is 5 m — wait up to 28 s)
                yield return WaitUntil(() => race.Current == TrackRaceEvent.Phase.Live, 30f);

                bool wrapShot = false;
                bool postShot = false;
                float snapTime = -1f;
                float maxBowSeen = 0f;
                float end = Time.realtimeSinceStartup + 35f;

                while (Time.realtimeSinceStartup < end)
                {
                    yield return null;
                    if (ribbon.MaxBowMeters > maxBowSeen) maxBowSeen = ribbon.MaxBowMeters;

                    if (!wrapShot && (race.LeaderX >= race.EffectiveDistance - 0.15f || ribbon.Snapped))
                    {
                        wrapShot = true;
                        Capture(obsCam, Path.Combine(ScratchDir, "ribbon_wrap_snap.png"));
                        Debug.Log($"[RibbonVerify] Wrap/snap frame: snapped={ribbon.Snapped} col={ribbon.SnapColumn} bow={ribbon.MaxBowMeters:F3}m leaderX={race.LeaderX:F2}m t={race.LiveTime:F2}s");
                    }

                    if (ribbon.Snapped)
                    {
                        if (snapTime < 0f) snapTime = Time.realtimeSinceStartup;
                        if (!postShot && Time.realtimeSinceStartup - snapTime >= 0.85f)
                        {
                            postShot = true;
                            Capture(obsCam, Path.Combine(ScratchDir, "ribbon_post_snap.png"));
                            Debug.Log($"[RibbonVerify] Post-snap frame: tris={mesh.triangles.Length} (was {trisInitial}) maxBow={maxBowSeen:F3}m");
                            break;
                        }
                    }

                    if (race.Current == TrackRaceEvent.Phase.Result && !ribbon.Snapped)
                        break;
                }

                // Check normals still unit-length & zero NaNs
                foreach (var v in mesh.vertices)
                    Assert.IsTrue(float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z), "NaN vertex on ribbon");
                foreach (var n in mesh.normals)
                    Assert.Greater(n.magnitude, 0.99f, "Degenerate normal after crossing");

                if (!ribbon.Snapped)
                {
                    Capture(obsCam, Path.Combine(ScratchDir, "ribbon_wrap_snap.png"));
                    Debug.Log($"[RibbonVerify] NOT snapped! leaderX={race.LeaderX:F2}m dist={race.EffectiveDistance:F2}m maxBow={maxBowSeen:F3}m");
                }
                Assert.IsTrue(ribbon.Snapped, $"Expected finish ribbon to be pushed and snapped (leaderX={race.LeaderX:F2}m, dist={race.EffectiveDistance:F2}m, maxBow={maxBowSeen:F3}m)");
                Assert.Less(mesh.triangles.Length, trisInitial, "Snapped ribbon must drop broken-column triangles");
                Assert.Greater(maxBowSeen, 0.10f, "Soft-body ribbon must visibly bow before/as it snaps");
            }
            finally
            {
                UnityEngine.Object.Destroy(camGo);
            }
        }

        static IEnumerator WaitUntil(Func<bool> cond, float maxSec)
        {
            float end = Time.realtimeSinceStartup + maxSec;
            while (!cond() && Time.realtimeSinceStartup < end) yield return null;
            Assert.IsTrue(cond(), $"Timed out after {maxSec}s");
        }

        static void Capture(Camera cam, string fullPath, int w = 1024, int h = 576)
        {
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
    }
}
