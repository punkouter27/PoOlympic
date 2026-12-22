using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace PoOlympic.Tests
{
    /// <summary>
    /// Full live PlayMode watch &amp; rule-compliance audit across all 16 playable PoOlympics events.
    /// Drives each event through the real MainMenu -> PLAY path, tracks every creature's pelvis motion,
    /// yaw rotation, NaN safety, blendshapes, collisions, voices, rankings, and console logs, captures
    /// live + result GPU screenshots to docs/event_audit/, and writes audit_report.json.
    /// Run: Unity -batchmode -runTests -testPlatform PlayMode -testFilter AllEventsAuditPlayTests
    /// </summary>
    public class AllEventsAuditPlayTests
    {
        const float LoadSeconds = 90f;
        const float ReadySeconds = 90f;
        const float HeatRealSeconds = 120f;
        const float LiveShotAtGameSec = 3.5f;

        readonly List<string> _evWarnings = new();
        readonly List<string> _evErrors = new();
        int _bodySlams, _cubeHits, _voicesSpoken;
        IDisposable _elo;

        sealed class CreatureTrack
        {
            public PolicyRunner runner;
            public string name;
            public Vector3 startPos;
            public Vector3 prevPos;
            public float startYaw;
            public float prevYaw;
            public float pathM;
            public float maxDispM;
            public float peakSpeedMps;
            public float totalYawDeg;
            public bool hasNaN;
            public bool hasBlendShapes;
            public int blendShapeCount;
            public string finalStatus = "";
            public int place;
            public bool bad;
        }

        sealed class EventReport
        {
            public int index;
            public int displayNumber;
            public string name;
            public string scene;
            public bool loaded;
            public bool reachedLive;
            public bool reachedResult;
            public float liveGameSec;
            public float wallSec;
            public bool validPlaces;
            public bool hasWinningMark;
            public string winnerName = "";
            public string winnerResult = "";
            public int creatureCount;
            public int initializedCount;
            public int immobileCount;
            public int nanCount;
            public int blendShapeReadyCount;
            public float minPathM;
            public float maxPathM;
            public float maxYawDeg;
            public int bodySlams;
            public int cubeHits;
            public int voicesSpoken;
            public int finishedCount;
            public int fellCount;
            public int dqCount;
            public int dnfCount;
            public int otherCount;
            public string liveShot = "";
            public string resultShot = "";
            public readonly List<string> issues = new();
            public readonly List<string> warnings = new();
            public readonly List<string> errors = new();
            public readonly List<CreatureTrack> creatures = new();
        }

        void OnLog(string message, string stack, LogType type)
        {
            if (type == LogType.Warning)
            {
                if (!message.StartsWith("Compilation was requested for method", StringComparison.Ordinal))
                    _evWarnings.Add(Trunc(message, 180));
            }
            else if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
            {
                _evErrors.Add(Trunc(message, 200));
            }
        }

        void OnImpact(ImpactEvent e)
        {
            if (e.kind == ImpactEvent.Kind.BodySlam) _bodySlams++;
            else if (e.kind == ImpactEvent.Kind.CubeHit) _cubeHits++;
        }

        void OnVoice(PolicyRunner r, CharacterEmotion emo, float intensity) => _voicesSpoken++;

        [SetUp]
        public void SetUp()
        {
            _elo = AgentElo.UseMemoryStore();
            Application.logMessageReceived += OnLog;
            AthleteTelemetry.Impact += OnImpact;
            ArenaAudio.VoiceSpoken += OnVoice;
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= OnLog;
            AthleteTelemetry.Impact -= OnImpact;
            ArenaAudio.VoiceSpoken -= OnVoice;
            GameSettings.SimSpeed = 1f;
            MeetLineup.LastSeries = null;
            if (BroadcastHud.Paused) Time.timeScale = 1f;
            _elo?.Dispose();
        }

        [UnityTest, Timeout(1200000)]
        public IEnumerator WatchAndVerifyAll16Events()
        {
            string projRoot = Path.GetDirectoryName(Application.dataPath);
            string outDir = Path.Combine(projRoot, "docs", "event_audit");
            Directory.CreateDirectory(outDir);

            yield return LoadMenu();
            var menu = UnityEngine.Object.FindAnyObjectByType<MainMenuController>();
            Assert.IsNotNull(menu, "MainMenuController missing");
            int totalEvents = menu.events.Count;
            Assert.GreaterOrEqual(totalEvents, 16, $"Expected 16 events on menu, got {totalEvents}");

            var reports = new List<EventReport>(totalEvents);
            int catastrophic = 0;

            for (int i = 0; i < totalEvents; i++)
            {
                yield return LoadMenu();
                menu = UnityEngine.Object.FindAnyObjectByType<MainMenuController>();
                var ev = menu.events[i];
                var rep = new EventReport
                {
                    index = i,
                    displayNumber = ev.displayNumber > 0 ? ev.displayNumber : (i + 1),
                    name = ev.name,
                    scene = ev.scene,
                };
                reports.Add(rep);

                _evWarnings.Clear();
                _evErrors.Clear();
                _bodySlams = _cubeHits = _voicesSpoken = 0;
                float tStart = Time.realtimeSinceStartup;

                // Click event tile and PLAY
                var root = menu.GetComponent<UIDocument>().rootVisualElement;
                var tiles = root.Query<Button>(className: "event-button").ToList();
                if (i >= tiles.Count || !tiles[i].enabledSelf)
                {
                    rep.issues.Add("Menu tile missing or disabled");
                    FinalizeLogs(rep);
                    catastrophic++;
                    continue;
                }
                Click(tiles[i]);
                yield return null;
                var play = root.Q<Button>("playButton");
                if (play == null || !play.enabledSelf)
                {
                    rep.issues.Add("PLAY button disabled or missing");
                    FinalizeLogs(rep);
                    catastrophic++;
                    continue;
                }
                Click(play);

                // Wait for scene load
                yield return WaitUntilOrFalse(
                    () => SceneManager.GetActiveScene().name == ev.scene && !MeetLineup.Loading &&
                          UnityEngine.Object.FindAnyObjectByType<BroadcastHud>() != null,
                    LoadSeconds, ok => rep.loaded = ok);
                if (!rep.loaded)
                {
                    rep.issues.Add($"Failed to load scene {ev.scene} within {LoadSeconds:0}s");
                    FinalizeLogs(rep);
                    catastrophic++;
                    continue;
                }

                var hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                yield return WaitUntilOrFalse(() => hud.Board != null, 10f, _ => { });
                if (hud.Board == null)
                {
                    rep.issues.Add("BroadcastHud has no IBroadcastBoard");
                    FinalizeLogs(rep);
                    catastrophic++;
                    continue;
                }

                // Speed up playback cleanly for full 16-event watch
                GameSettings.SimSpeed = 2f;

                // Wait for Live
                yield return WaitUntilOrFalse(() => hud.Board.BoardState == BoardPhase.Live, ReadySeconds, ok => rep.reachedLive = ok);
                if (!rep.reachedLive)
                {
                    rep.issues.Add($"Never reached BoardPhase.Live within {ReadySeconds:0}s");
                    CaptureCam(Path.Combine(outDir, $"{rep.displayNumber:00}_{ev.scene}_live.png"));
                    rep.liveShot = $"docs/event_audit/{rep.displayNumber:00}_{ev.scene}_live.png";
                    FinalizeLogs(rep);
                    catastrophic++;
                    continue;
                }

                // Snapshot creatures at Live start
                var tracks = new Dictionary<PolicyRunner, CreatureTrack>();
                var rows0 = hud.Board.Rows.ToList();
                foreach (var row in rows0)
                {
                    var r = row.runner;
                    if (r == null || tracks.ContainsKey(r)) continue;
                    var pos = PelvisPos(r);
                    float yaw = PelvisYaw(r);
                    var face = r.GetComponent<FaceExpressionController>() ?? r.GetComponentInChildren<FaceExpressionController>(true);
                    tracks[r] = new CreatureTrack
                    {
                        runner = r,
                        name = row.name ?? r.name,
                        startPos = pos,
                        prevPos = pos,
                        startYaw = yaw,
                        prevYaw = yaw,
                        hasBlendShapes = face != null && face.HasBlendShapes,
                        blendShapeCount = face != null ? face.BlendShapeCount : 0,
                    };
                    if (r.Initialized && !r.holdDefaultPose) rep.initializedCount++;
                }
                rep.creatureCount = tracks.Count;
                rep.blendShapeReadyCount = tracks.Values.Count(t => t.hasBlendShapes && t.blendShapeCount >= 6);

                // Monitor every Live frame until Result or HeatRealSeconds
                float liveStartGame = Time.time;
                float prevFrameGame = Time.time;
                bool tookLiveShot = false;
                float deadline = Time.realtimeSinceStartup + HeatRealSeconds;

                while (hud.Board.BoardState == BoardPhase.Live && Time.realtimeSinceStartup < deadline)
                {
                    yield return null;
                    float nowGame = Time.time;
                    float dt = Mathf.Max(0.001f, nowGame - prevFrameGame);
                    prevFrameGame = nowGame;
                    float elapsedLive = nowGame - liveStartGame;

                    foreach (var ct in tracks.Values)
                    {
                        if (ct.runner == null) continue;
                        var p = PelvisPos(ct.runner);
                        if (float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsNaN(p.z) ||
                            float.IsInfinity(p.x) || float.IsInfinity(p.y) || float.IsInfinity(p.z))
                        {
                            ct.hasNaN = true;
                            continue;
                        }
                        float step = Vector3.Distance(p, ct.prevPos);
                        ct.pathM += step;
                        ct.maxDispM = Mathf.Max(ct.maxDispM, Vector3.Distance(p, ct.startPos));
                        ct.peakSpeedMps = Mathf.Max(ct.peakSpeedMps, step / dt);
                        ct.prevPos = p;

                        float yaw = PelvisYaw(ct.runner);
                        ct.totalYawDeg += Mathf.Abs(Mathf.DeltaAngle(ct.prevYaw, yaw));
                        ct.prevYaw = yaw;
                    }

                    if (!tookLiveShot && elapsedLive >= LiveShotAtGameSec)
                    {
                        string p = Path.Combine(outDir, $"{rep.displayNumber:00}_{ev.scene}_live.png");
                        if (CaptureCam(p)) rep.liveShot = $"docs/event_audit/{rep.displayNumber:00}_{ev.scene}_live.png";
                        tookLiveShot = true;
                    }
                }

                rep.liveGameSec = Time.time - liveStartGame;
                rep.reachedResult = hud.Board.BoardState == BoardPhase.Result;

                if (!tookLiveShot)
                {
                    string p = Path.Combine(outDir, $"{rep.displayNumber:00}_{ev.scene}_live.png");
                    if (CaptureCam(p)) rep.liveShot = $"docs/event_audit/{rep.displayNumber:00}_{ev.scene}_live.png";
                }

                // Wait 1.2s real time at Result for banners/voices/expressions to show clearly
                float settleEnd = Time.realtimeSinceStartup + 1.2f;
                while (Time.realtimeSinceStartup < settleEnd) yield return null;

                {
                    string p = Path.Combine(outDir, $"{rep.displayNumber:00}_{ev.scene}_result.png");
                    if (CaptureCam(p)) rep.resultShot = $"docs/event_audit/{rep.displayNumber:00}_{ev.scene}_result.png";
                }

                // Evaluate final standings & rules
                var finalRows = hud.Board.Rows.ToList();
                rep.hasWinningMark = hud.Board.TryWinningMark(out _, out _, out _);
                var places = new List<int>();
                foreach (var row in finalRows)
                {
                    places.Add(row.place);
                    string res = row.result ?? "";
                    if (row.runner != null && tracks.TryGetValue(row.runner, out var ct))
                    {
                        ct.place = row.place;
                        ct.finalStatus = res;
                        ct.bad = row.bad;
                    }
                    if (row.place == 1) { rep.winnerName = row.name ?? ""; rep.winnerResult = res; }

                    string up = res.ToUpperInvariant();
                    if (up.Contains("DQ")) rep.dqCount++;
                    else if (up.Contains("FELL")) rep.fellCount++;
                    else if (up.Contains("DNF")) rep.dnfCount++;
                    else if (up.Contains(" s") || up.Contains("M/S") || up.Contains("IN") || up.Contains("FINISHED") || !row.bad) rep.finishedCount++;
                    else rep.otherCount++;
                }

                places.Sort();
                rep.validPlaces = finalRows.Count > 0 && places.SequenceEqual(Enumerable.Range(1, finalRows.Count));
                rep.creatures.AddRange(tracks.Values.OrderBy(t => t.place <= 0 ? 99 : t.place));
                if (tracks.Count > 0)
                {
                    rep.minPathM = tracks.Values.Min(t => t.pathM);
                    rep.maxPathM = tracks.Values.Max(t => t.pathM);
                    rep.maxYawDeg = tracks.Values.Max(t => t.totalYawDeg);
                    rep.immobileCount = tracks.Values.Count(t => t.pathM < 0.25f && t.totalYawDeg < 15f);
                    rep.nanCount = tracks.Values.Count(t => t.hasNaN);
                }

                rep.bodySlams = _bodySlams;
                rep.cubeHits = _cubeHits;
                rep.voicesSpoken = _voicesSpoken;
                rep.wallSec = Time.realtimeSinceStartup - tStart;

                // Record rule / quality flags
                if (!rep.reachedResult) { rep.issues.Add($"TIMEOUT: still Live after {HeatRealSeconds:0}s real ({rep.liveGameSec:0.0}s game)"); catastrophic++; }
                if (!rep.validPlaces) rep.issues.Add("Invalid place permutation");
                if (!rep.hasWinningMark) rep.issues.Add("NO FINISHER (TryWinningMark returned false)");
                if (rep.nanCount > 0) { rep.issues.Add($"NaN/Infinity physics detected on {rep.nanCount} creature(s)"); catastrophic++; }
                if (rep.initializedCount < rep.creatureCount) rep.issues.Add($"Only {rep.initializedCount}/{rep.creatureCount} creatures initialized");
                if (rep.immobileCount > 0) rep.issues.Add($"{rep.immobileCount} creature(s) barely moved (path<0.25m & yaw<15deg)");
                if (rep.creatureCount > 0 && (rep.dnfCount + rep.dqCount) >= Mathf.CeilToInt(rep.creatureCount * 0.5f))
                    rep.issues.Add($"High DQ/DNF rate: {rep.dnfCount} DNF, {rep.dqCount} DQ of {rep.creatureCount}");
                if (rep.blendShapeReadyCount < rep.creatureCount)
                    rep.issues.Add($"Only {rep.blendShapeReadyCount}/{rep.creatureCount} creatures have 6+ FaceExpression blendshapes bound");

                FinalizeLogs(rep);
                if (rep.errors.Count > 0) rep.issues.Add($"{rep.errors.Count} console error(s)/exception(s)");
                if (rep.warnings.Count > 0) rep.issues.Add($"{rep.warnings.Count} console warning(s)");

                Debug.Log($"[All16Audit] #{rep.displayNumber:00} {rep.name}: result={rep.reachedResult} mark={rep.hasWinningMark} " +
                          $"winner='{rep.winnerName} ({rep.winnerResult})' move=[{rep.minPathM:0.00}..{rep.maxPathM:0.00}]m yaw={rep.maxYawDeg:0}deg " +
                          $"slams={rep.bodySlams} cubes={rep.cubeHits} voices={rep.voicesSpoken} faces={rep.blendShapeReadyCount}/{rep.creatureCount} issues={rep.issues.Count}");
            }

            // Write full JSON report
            string jsonPath = Path.Combine(outDir, "audit_report.json");
            File.WriteAllText(jsonPath, SerializeReport(reports));
            Debug.Log($"[All16Audit] WROTE {jsonPath} ({reports.Count} events, catastrophic={catastrophic})");

            Assert.AreEqual(0, catastrophic, $"Catastrophic failures across 16 events: {catastrophic}. See docs/event_audit/audit_report.json");
        }

        [UnityTest, Timeout(180000)]
        public IEnumerator VerifyGustGauntletMattPoseAndCollisions()
        {
            string projRoot = Path.GetDirectoryName(Application.dataPath);
            string outDir = Path.Combine(projRoot, "docs", "event_audit");
            Directory.CreateDirectory(outDir);

            _evWarnings.Clear();
            _evErrors.Clear();
            _bodySlams = 0;
            _cubeHits = 0;

            MeetLineup.Set(new[] { "matt", "zombie", "grandma", "kim", "tong", "matt", "zombie", "grandma" }, 5);
            MeetLineup.Load("Event_GustGauntlet");
            BroadcastHud hud = null;
            yield return WaitUntilOrFalse(
                () =>
                {
                    if (SceneManager.GetActiveScene().name != "Event_GustGauntlet" || MeetLineup.Loading) return false;
                    hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                    return hud != null && hud.Board != null;
                },
                LoadSeconds, ok => Assert.IsTrue(ok, "Event_GustGauntlet failed to load with BroadcastHud"));

            yield return WaitUntilOrFalse(
                () => hud.Board.BoardState == BoardPhase.Live,
                ReadySeconds, ok => Assert.IsTrue(ok, "Event_GustGauntlet did not reach BoardPhase.Live"));

            var runners = UnityEngine.Object.FindObjectsByType<PolicyRunner>()
                .Where(r => r != null && r.isActiveAndEnabled && r.gameObject.activeInHierarchy).ToArray();
            Assert.GreaterOrEqual(runners.Length, 8, $"Expected 8 active runners, got {runners.Length}");

            float liveStart = Time.time;
            float deadline = Time.realtimeSinceStartup + 60f;
            while (Time.time - liveStart < 4.0f && hud.Board.BoardState == BoardPhase.Live && Time.realtimeSinceStartup < deadline)
            {
                foreach (var r in runners)
                {
                    if (r == null) continue;
                    var p = PelvisPos(r);
                    Assert.IsFalse(float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsNaN(p.z) ||
                                   float.IsInfinity(p.x) || float.IsInfinity(p.y) || float.IsInfinity(p.z),
                        $"NaN/Infinity pelvis on {r.name}");
                }
                yield return null;
            }

            var bodyField = typeof(BoneBinder.Binding).GetField("body");
            foreach (var r in runners)
            {
                var binder = r.GetComponentInChildren<BoneBinder>(true);
                Assert.IsNotNull(binder, $"Missing BoneBinder on {r.name}");
                Assert.GreaterOrEqual(binder.bindings.Count, 16, $"Incomplete BoneBinder on {r.name}: {binder.bindings.Count}");
                foreach (var b in binder.bindings)
                {
                    Assert.IsNotNull(b.bone, $"Null bone on {r.name}");
                    var bodyComp = bodyField?.GetValue(b) as Component;
                    Assert.IsNotNull(bodyComp, $"Null body on {r.name}");
                    Assert.LessOrEqual(b.offsetPos.magnitude, 0.02f, $"offsetPos too large on {r.name}/{b.bone.name}: {b.offsetPos.magnitude:F3} m");
                    if (b.bone.name == "LeftArm" || b.bone.name == "RightArm")
                    {
                        float dist = Vector3.Distance(b.bone.position, bodyComp.transform.position);
                        Assert.LessOrEqual(dist, 0.05f, $"{r.name}/{b.bone.name} drifted {dist:F3} m from {bodyComp.name}");
                    }
                }
            }

            string shotPath = Path.Combine(outDir, "02_Event_GustGauntlet_matt_fixed.png");
            Assert.IsTrue(CaptureCam(shotPath, 960, 540), "Failed to capture 02_Event_GustGauntlet_matt_fixed.png");
            Debug.Log($"[MattPoseVerify] OK: runners={runners.Length} gameSec={Time.time - liveStart:0.00} slams={_bodySlams} cubes={_cubeHits} warns={_evWarnings.Count} errs={_evErrors.Count} shot={shotPath}");
            Assert.AreEqual(0, _evErrors.Count, $"Console errors: {string.Join(" | ", _evErrors.Take(5))}");
        }

        [UnityTest, Timeout(240000)]
        public IEnumerator VerifyPlatformDropAndStairClimbFinishers()
        {
            var scenes = new[] { ("Event_PlatformDrop", 16), ("Event_StairClimb", 17) };
            foreach (var (sceneName, evNum) in scenes)
            {
                _evWarnings.Clear();
                _evErrors.Clear();
                GameSettings.SimSpeed = 2f;
                MeetLineup.Set(new[] { "kim", "matt", "zombie", "grandma", "tong", "kim", "matt", "kim" }, evNum);
                MeetLineup.Load(sceneName);

                BroadcastHud hud = null;
                yield return WaitUntilOrFalse(
                    () =>
                    {
                        if (SceneManager.GetActiveScene().name != sceneName || MeetLineup.Loading) return false;
                        hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                        return hud != null && hud.Board != null;
                    },
                    LoadSeconds, ok => Assert.IsTrue(ok, $"{sceneName} failed to load"));

                yield return WaitUntilOrFalse(
                    () => hud.Board.BoardState == BoardPhase.Live,
                    ReadySeconds, ok => Assert.IsTrue(ok, $"{sceneName} did not reach Live"));

                var runners = UnityEngine.Object.FindObjectsByType<PolicyRunner>()
                    .Where(r => r != null && r.isActiveAndEnabled && r.gameObject.activeInHierarchy).ToArray();
                Assert.GreaterOrEqual(runners.Length, 8, $"{sceneName}: expected 8 runners");

                float deadline = Time.realtimeSinceStartup + 110f;
                while (hud.Board.BoardState == BoardPhase.Live && Time.realtimeSinceStartup < deadline)
                {
                    foreach (var r in runners)
                    {
                        if (r == null) continue;
                        var p = PelvisPos(r);
                        Assert.IsFalse(float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsNaN(p.z), $"{sceneName}: NaN pelvis on {r.name}");
                    }
                    yield return null;
                }

                Assert.AreEqual(BoardPhase.Result, hud.Board.BoardState, $"{sceneName}: timed out in Live");
                var finalRows = hud.Board.Rows.ToList();
                bool hasMark = hud.Board.TryWinningMark(out _, out _, out _);
                var winner = finalRows.FirstOrDefault(x => x.place == 1);
                string wName = winner.name ?? "", wRes = winner.result ?? "";
                int finished = finalRows.Count(x =>
                {
                    string up = (x.result ?? "").ToUpperInvariant();
                    return !up.Contains("DNF") && !up.Contains("FELL") && !up.Contains("DQ") && !x.bad;
                });
                Debug.Log($"[DropStairsVerify] {sceneName}: hasMark={hasMark} finished={finished}/{finalRows.Count} winner='{wName} ({wRes})' errs={_evErrors.Count}");
                Assert.AreEqual(0, _evErrors.Count, $"{sceneName} errors: {string.Join(" | ", _evErrors.Take(5))}");
                Assert.IsTrue(hasMark, $"{sceneName}: no finisher (winner='{wName} ({wRes})')");
            }
        }

        void FinalizeLogs(EventReport rep)
        {
            rep.warnings.AddRange(_evWarnings.Distinct().Take(12));
            rep.errors.AddRange(_evErrors.Distinct().Take(12));
        }

        static Vector3 PelvisPos(PolicyRunner r)
        {
            var t = r.PelvisTransform != null ? r.PelvisTransform : r.transform;
            return t.position;
        }

        static float PelvisYaw(PolicyRunner r)
        {
            var t = r.PelvisTransform != null ? r.PelvisTransform : r.transform;
            return t.eulerAngles.y;
        }

        static bool CaptureCam(string fullPath, int w = 512, int h = 360)
        {
            var cam = Camera.main;
            if (cam == null) cam = UnityEngine.Object.FindAnyObjectByType<Camera>();
            if (cam == null) return false;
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
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[All16Audit] Screenshot failed ({Path.GetFileName(fullPath)}): {ex.Message}");
                return false;
            }
            finally
            {
                cam.targetTexture = prevTarget;
                RenderTexture.active = prevActive;
                rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
            }
        }

        static IEnumerator LoadMenu()
        {
            GameSettings.SimSpeed = 1f;
            MeetLineup.Load(MeetLineup.MenuScene);
            yield return WaitUntilOrFalse(
                () => SceneManager.GetActiveScene().name == MeetLineup.MenuScene && !MeetLineup.Loading &&
                      UnityEngine.Object.FindAnyObjectByType<MainMenuController>() != null,
                LoadSeconds, ok => Assert.IsTrue(ok, "MainMenu failed to load"));
            yield return null;
        }

        static IEnumerator WaitUntilOrFalse(Func<bool> cond, float seconds, Action<bool> done)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (!cond())
            {
                if (Time.realtimeSinceStartup > end) { done(false); yield break; }
                yield return null;
            }
            done(true);
        }

        static void Click(Button b)
        {
            using var e = NavigationSubmitEvent.GetPooled();
            e.target = b;
            b.SendEvent(e);
        }

        static string Trunc(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length > max ? s.Substring(0, max) + "..." : s;
        }

        static string Esc(string s) =>
            (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");

        static string SerializeReport(List<EventReport> reports)
        {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine($"  \"eventCount\": {reports.Count},");
            sb.AppendLine("  \"events\": [");
            for (int i = 0; i < reports.Count; i++)
            {
                var r = reports[i];
                sb.AppendLine("    {");
                sb.AppendLine($"      \"displayNumber\": {r.displayNumber},");
                sb.AppendLine($"      \"name\": \"{Esc(r.name)}\",");
                sb.AppendLine($"      \"scene\": \"{Esc(r.scene)}\",");
                sb.AppendLine($"      \"loaded\": {Bool(r.loaded)},");
                sb.AppendLine($"      \"reachedLive\": {Bool(r.reachedLive)},");
                sb.AppendLine($"      \"reachedResult\": {Bool(r.reachedResult)},");
                sb.AppendLine($"      \"liveGameSec\": {r.liveGameSec:0.00},");
                sb.AppendLine($"      \"wallSec\": {r.wallSec:0.00},");
                sb.AppendLine($"      \"validPlaces\": {Bool(r.validPlaces)},");
                sb.AppendLine($"      \"hasWinningMark\": {Bool(r.hasWinningMark)},");
                sb.AppendLine($"      \"winnerName\": \"{Esc(r.winnerName)}\",");
                sb.AppendLine($"      \"winnerResult\": \"{Esc(r.winnerResult)}\",");
                sb.AppendLine($"      \"creatureCount\": {r.creatureCount},");
                sb.AppendLine($"      \"initializedCount\": {r.initializedCount},");
                sb.AppendLine($"      \"immobileCount\": {r.immobileCount},");
                sb.AppendLine($"      \"nanCount\": {r.nanCount},");
                sb.AppendLine($"      \"blendShapeReadyCount\": {r.blendShapeReadyCount},");
                sb.AppendLine($"      \"minPathM\": {r.minPathM:0.00},");
                sb.AppendLine($"      \"maxPathM\": {r.maxPathM:0.00},");
                sb.AppendLine($"      \"maxYawDeg\": {r.maxYawDeg:0.0},");
                sb.AppendLine($"      \"bodySlams\": {r.bodySlams},");
                sb.AppendLine($"      \"cubeHits\": {r.cubeHits},");
                sb.AppendLine($"      \"voicesSpoken\": {r.voicesSpoken},");
                sb.AppendLine($"      \"finishedCount\": {r.finishedCount},");
                sb.AppendLine($"      \"fellCount\": {r.fellCount},");
                sb.AppendLine($"      \"dqCount\": {r.dqCount},");
                sb.AppendLine($"      \"dnfCount\": {r.dnfCount},");
                sb.AppendLine($"      \"liveShot\": \"{Esc(r.liveShot)}\",");
                sb.AppendLine($"      \"resultShot\": \"{Esc(r.resultShot)}\",");
                sb.AppendLine($"      \"issues\": [{string.Join(", ", r.issues.Select(x => $"\"{Esc(x)}\""))}],");
                sb.AppendLine($"      \"warnings\": [{string.Join(", ", r.warnings.Select(x => $"\"{Esc(x)}\""))}],");
                sb.AppendLine($"      \"errors\": [{string.Join(", ", r.errors.Select(x => $"\"{Esc(x)}\""))}],");
                sb.AppendLine("      \"creatures\": [");
                for (int j = 0; j < r.creatures.Count; j++)
                {
                    var c = r.creatures[j];
                    sb.Append($"        {{\"name\":\"{Esc(c.name)}\",\"place\":{c.place},\"status\":\"{Esc(c.finalStatus)}\",\"bad\":{Bool(c.bad)},\"pathM\":{c.pathM:0.00},\"dispM\":{c.maxDispM:0.00},\"peakMps\":{c.peakSpeedMps:0.00},\"yawDeg\":{c.totalYawDeg:0.0},\"nan\":{Bool(c.hasNaN)},\"blendShapes\":{c.blendShapeCount}}}");
                    sb.AppendLine(j + 1 < r.creatures.Count ? "," : "");
                }
                sb.AppendLine("      ]");
                sb.Append("    }");
                sb.AppendLine(i + 1 < reports.Count ? "," : "");
            }
            sb.AppendLine("  ]");
            sb.AppendLine("}");
            return sb.ToString();
        }

        static string Bool(bool v) => v ? "true" : "false";
    }
}
