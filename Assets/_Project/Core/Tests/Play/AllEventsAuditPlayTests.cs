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

        sealed class RunAllEventRecord
        {
            public int seriesIndex;
            public int eventNumber;
            public string scene = "";
            public float configuredMaxSeconds = -1f;
            public bool reachedLive;
            public bool reachedResult;
            public bool holdStartStuck;
            public float readyGameSec;
            public float liveGameSec;
            public float wallSec;
            public bool skippedByWatchdog;
            public bool rated;
            public bool hasWinningMark;
            public string winnerName = "";
            public string winnerResult = "";
            public int creatureCount;
            public int dnfCount;
            public int dqCount;
            public int fellCount;
            public int nanCount;
            public int bodySlams;
            public bool eloChecked;
            public bool eloChainOk;
            public bool eloMathMatchesPrevious;
            public readonly List<string> issues = new();
            public readonly List<string> consoleErrors = new();
            public readonly List<string> consoleWarnings = new();
            public readonly List<string> eloSummary = new();
        }

        static float ReadConfiguredMaxSeconds(IBroadcastBoard board) => board switch
        {
            TrackRaceEvent t => t.EffectiveMaxSeconds,
            IronPedestalHeat ip => ip.EffectiveMaxSeconds,
            SlalomEvent sl => sl.EffectiveMaxSeconds,
            SeesawBridgeEvent sb => sb.EffectiveMaxSeconds,
            SumoRingOutEvent sm => sm.EffectiveMaxSeconds,
            _ => -1f,
        };

        [UnityTest, Timeout(1200000)]
        public IEnumerator VerifyRunAllSeriesEndToEnd()
        {
            string projRoot = Path.GetDirectoryName(Application.dataPath);
            string outDir = Path.Combine(projRoot, "docs", "event_audit");
            Directory.CreateDirectory(outDir);
            string reportPath = Path.Combine(outDir, "run_all_report.json");

            var seeded = new Dictionary<string, double>
            {
                ["MATT"] = 1120.0,
                ["ZOMBIE"] = 940.0,
                ["GRANDMA"] = 1060.0,
                ["KIM"] = 980.0,
                ["TONG"] = 900.0,
                ["GRANDPA"] = 1000.0,
            };
            var mem = new MemoryStatsBackend();
            var store = new StatsStore(mem);
            var seedSave = new StatsSave();
            foreach (var kv in seeded)
                seedSave.agents.Add(new AgentStats { agent = kv.Key, elo = kv.Value, elo_peak = kv.Value });
            store.Save(seedSave);
            using var seededScope = AgentElo.UseStore(store);

            foreach (var kv in seeded)
                Assert.AreEqual((float)kv.Value, AgentElo.GetElo(kv.Key), 0.01f, $"Seeded prior ELO mismatch for {kv.Key}");

            var expectedElo = new Dictionary<string, double>(seeded);
            var records = new List<RunAllEventRecord>();
            var recordsByIndex = new Dictionary<int, RunAllEventRecord>();
            long lastHistoryId = 0;

            bool returnedToMenu = false;
            bool seriesCardShown = false;
            bool counterfactualDiffers = false;
            int expectedCount = 0;
            string seriesChampion = "";
            bool seriesResultMatches = false;
            var seriesRowChecks = new List<string>();
            float totalWallStart = Time.realtimeSinceStartup;

            Action<RoundEndInfo> onRoundEnd = info =>
            {
                if (info.Skipped && MeetSeries.Active && recordsByIndex.TryGetValue(MeetSeries.Index, out var rec))
                    rec.skippedByWatchdog = true;
            };
            Action<MatchCompleteInfo> onMatchComplete = info =>
            {
                RunAllEventRecord rec = null;
                if (recordsByIndex.TryGetValue(MeetSeries.Index, out var byIdx) && byIdx.eventNumber == info.EventNumber)
                    rec = byIdx;
                else
                    rec = records.LastOrDefault(x => x.eventNumber == info.EventNumber && !x.eloChecked);
                if (rec == null) return;
                rec.rated = info.Rated;
                if (!info.Rated) return;

                var latest = AgentElo.History(1).FirstOrDefault();
                if (latest == null || latest.id == lastHistoryId || latest.event_number != info.EventNumber)
                {
                    rec.eloChecked = true;
                    rec.eloChainOk = false;
                    rec.eloMathMatchesPrevious = false;
                    rec.issues.Add("Missing MatchRecord in AgentElo.History after rated event");
                    return;
                }
                lastHistoryId = latest.id;
                rec.eloChecked = true;
                rec.eloChainOk = true;
                rec.eloMathMatchesPrevious = true;

                var beforeList = latest.entries.Select(e => e.elo_before).ToList();
                var scoreList = latest.entries.Select(e => e.score).ToList();
                var recomputed = EloMath.Event(beforeList, scoreList);

                for (int i = 0; i < latest.entries.Count; i++)
                {
                    var e = latest.entries[i];
                    if (!expectedElo.TryGetValue(e.agent, out var prevExpected))
                        prevExpected = EloMath.DefaultRating;
                    if (Math.Abs(e.elo_before - prevExpected) > 1e-3)
                    {
                        rec.eloChainOk = false;
                        rec.issues.Add($"ELO chain mismatch for {e.agent}: expected before={prevExpected:0.0000}, got {e.elo_before:0.0000}");
                    }
                    if (Math.Abs(e.elo_after - recomputed.Ratings[i]) > 1e-3)
                    {
                        rec.eloMathMatchesPrevious = false;
                        rec.issues.Add($"ELO math mismatch for {e.agent}: expected after={recomputed.Ratings[i]:0.0000}, got {e.elo_after:0.0000}");
                    }
                    rec.eloSummary.Add($"{e.agent} {e.elo_before:0.0}->{e.elo_after:0.0} (pts={e.score}, p={e.place})");
                    expectedElo[e.agent] = e.elo_after;
                }
            };

            MatchLifecycle.Global.OnRoundEnd += onRoundEnd;
            MatchLifecycle.Global.OnMatchComplete += onMatchComplete;
            try
            {
                yield return LoadMenu();
                var menu = UnityEngine.Object.FindAnyObjectByType<MainMenuController>();
                Assert.IsNotNull(menu, "MainMenuController missing");
                expectedCount = menu.events.Count(e => !string.IsNullOrEmpty(e.scene));
                Assert.AreEqual(16, expectedCount, $"Expected 16 playable events, got {expectedCount}");

                var root = menu.GetComponent<UIDocument>().rootVisualElement;
                var runAllBtn = root.Q<Button>("runAllButton");
                Assert.IsNotNull(runAllBtn, "runAllButton missing on MainMenu");
                Assert.IsTrue(runAllBtn.enabledSelf, "runAllButton is disabled on MainMenu");

                GameSettings.SimSpeed = 4f;
                Click(runAllBtn);

                // Monitor unattended execution of the entire series (global safety timeout 900s wall time)
                float globalDeadline = Time.realtimeSinceStartup + 900f;
                int activeIdx = -1;
                RunAllEventRecord cur = null;
                float curWallStart = 0f;
                float readyStartGame = -1f;
                float liveStartGame = -1f;
                bool sawReady = false;
                bool sawLive = false;
                bool sawResult = false;
                string activeSceneName = "";

                Action finalizeCurrent = () =>
                {
                    if (cur == null) return;
                    cur.wallSec = Time.realtimeSinceStartup - curWallStart;
                    cur.consoleErrors.AddRange(_evErrors);
                    cur.consoleWarnings.AddRange(_evWarnings);
                    cur.bodySlams = _bodySlams;
                    if (!cur.reachedLive) cur.issues.Add("Never reached BoardPhase.Live");
                    if (!cur.reachedResult) cur.issues.Add("Never reached BoardPhase.Result");
                    if (cur.skippedByWatchdog) cur.issues.Add("Skipped by MeetSeriesRunner watchdog");
                    if (!cur.rated) cur.issues.Add("Event was NOT rated");
                    if (cur.liveGameSec > 30.0f) cur.issues.Add($"EXCEEDED 30s: {cur.liveGameSec:0.00}s game");
                    if (cur.configuredMaxSeconds > 30.0f) cur.issues.Add($"CONFIGURED maxSeconds={cur.configuredMaxSeconds:0.#}s > 30s");
                    if (!cur.hasWinningMark) cur.issues.Add("NO FINISHER (TryWinningMark=false)");
                    if (cur.nanCount > 0) cur.issues.Add($"NaN/Infinity physics on {cur.nanCount} creature(s)");
                    if (cur.consoleErrors.Count > 0) cur.issues.Add($"{cur.consoleErrors.Count} console error(s)/exception(s)");
                    if (cur.creatureCount > 0 && (cur.dnfCount + cur.dqCount) >= Mathf.CeilToInt(cur.creatureCount * 0.5f))
                        cur.issues.Add($"High DNF/DQ rate: {cur.dnfCount} DNF, {cur.dqCount} DQ of {cur.creatureCount}");
                    if (cur.holdStartStuck) cur.issues.Add("HoldStart was unexpectedly true before scoring");
                    Debug.Log($"[RunAllAudit] {cur.seriesIndex:00}/{expectedCount} E{cur.eventNumber:00} {cur.scene}: " +
                              $"live={cur.liveGameSec:0.00}s (cap={cur.configuredMaxSeconds:0.#}s) result={cur.reachedResult} " +
                              $"rated={cur.rated} eloChain={cur.eloChainOk} eloMath={cur.eloMathMatchesPrevious} issues={cur.issues.Count}");
                    cur = null;
                };

                while (Time.realtimeSinceStartup < globalDeadline)
                {
                    if (!MeetSeries.Active)
                    {
                        finalizeCurrent();
                        break;
                    }

                    string sceneNow = SceneManager.GetActiveScene().name;
                    int idxNow = MeetSeries.Index;
                    if (idxNow != activeIdx && sceneNow != MeetLineup.MenuScene)
                    {
                        finalizeCurrent();
                        activeIdx = idxNow;
                        activeSceneName = sceneNow;
                        _evWarnings.Clear();
                        _evErrors.Clear();
                        _bodySlams = _cubeHits = _voicesSpoken = 0;
                        curWallStart = Time.realtimeSinceStartup;
                        readyStartGame = liveStartGame = -1f;
                        sawReady = sawLive = sawResult = false;
                        cur = new RunAllEventRecord
                        {
                            seriesIndex = idxNow + 1,
                            eventNumber = MeetLineup.EventNumber,
                            scene = sceneNow,
                        };
                        records.Add(cur);
                        recordsByIndex[idxNow] = cur;
                    }

                    if (cur != null && sceneNow == activeSceneName)
                    {
                        var hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                        var board = hud != null ? hud.Board : null;
                        if (board != null)
                        {
                            if (cur.configuredMaxSeconds < 0f)
                                cur.configuredMaxSeconds = ReadConfiguredMaxSeconds(board);

                            var state = board.BoardState;
                            if (state == BoardPhase.Ready && !sawLive)
                            {
                                if (!sawReady) { sawReady = true; readyStartGame = Time.time; }
                                cur.readyGameSec = Time.time - readyStartGame;
                                if (board.HoldStart && !EventCompetition.CurrentHeatScored)
                                    cur.holdStartStuck = true;
                            }
                            else if (state == BoardPhase.Live)
                            {
                                if (!sawLive) { sawLive = true; cur.reachedLive = true; liveStartGame = Time.time; }
                                cur.liveGameSec = Time.time - liveStartGame;
                                foreach (var row in board.Rows)
                                {
                                    if (row.runner == null) continue;
                                    var p = PelvisPos(row.runner);
                                    if (float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsNaN(p.z) ||
                                        float.IsInfinity(p.x) || float.IsInfinity(p.y) || float.IsInfinity(p.z))
                                        cur.nanCount++;
                                }
                            }
                            else if (state == BoardPhase.Result && !sawResult)
                            {
                                sawResult = true;
                                cur.reachedResult = true;
                                if (sawLive) cur.liveGameSec = Time.time - liveStartGame;
                                cur.hasWinningMark = board.TryWinningMark(out _, out _, out _);
                                var rows = board.Rows.ToList();
                                cur.creatureCount = rows.Count;
                                foreach (var row in rows)
                                {
                                    if (row.place == 1) { cur.winnerName = row.name ?? ""; cur.winnerResult = row.result ?? ""; }
                                    string up = (row.result ?? "").ToUpperInvariant();
                                    if (up.Contains("DQ")) cur.dqCount++;
                                    else if (up.Contains("FELL")) cur.fellCount++;
                                    else if (up.Contains("DNF")) cur.dnfCount++;
                                }
                            }
                        }
                    }

                    yield return null;
                }
                finalizeCurrent();

                // Wait for MainMenu to load back automatically
                yield return WaitUntilOrFalse(
                    () => SceneManager.GetActiveScene().name == MeetLineup.MenuScene && !MeetLineup.Loading &&
                          UnityEngine.Object.FindAnyObjectByType<MainMenuController>() != null,
                    30f, ok => returnedToMenu = ok);

                if (returnedToMenu)
                {
                    yield return null;
                    menu = UnityEngine.Object.FindAnyObjectByType<MainMenuController>();
                    seriesCardShown = menu != null && menu.SeriesCardShown;
                    if (MeetLineup.LastSeries != null)
                    {
                        seriesChampion = MeetLineup.LastSeries.Champion;
                        seriesResultMatches = true;
                        foreach (var row in MeetLineup.LastSeries.Rows)
                        {
                            double sb = seeded.TryGetValue(row.Name, out var sVal) ? sVal : EloMath.DefaultRating;
                            double fa = AgentElo.GetElo(row.Name);
                            bool okBefore = Math.Abs(row.EloBefore - sb) < 0.05;
                            bool okAfter = Math.Abs(row.EloAfter - fa) < 0.05;
                            if (!okBefore || !okAfter) seriesResultMatches = false;
                            seriesRowChecks.Add($"{row.Name}(L{row.Lane}): {row.EloBefore:0.0}->{row.EloAfter:0.0} okB={okBefore} okA={okAfter}");
                        }
                    }
                }

                // Counterfactual check: same last-event scores with uniform 1000 vs real previous ELOs must differ
                var lastMatch = AgentElo.History(1).FirstOrDefault();
                if (lastMatch != null && lastMatch.entries.Count >= 2)
                {
                    var realBefore = lastMatch.entries.Select(e => e.elo_before).ToList();
                    var flatBefore = lastMatch.entries.Select(_ => EloMath.DefaultRating).ToList();
                    var marks = lastMatch.entries.Select(e => e.score).ToList();
                    var rReal = EloMath.Event(realBefore, marks);
                    var rFlat = EloMath.Event(flatBefore, marks);
                    for (int i = 0; i < marks.Count; i++)
                        if (Math.Abs(rReal.Ratings[i] - rFlat.Ratings[i]) > 1e-3)
                            counterfactualDiffers = true;
                }
            }
            finally
            {
                MatchLifecycle.Global.OnRoundEnd -= onRoundEnd;
                MatchLifecycle.Global.OnMatchComplete -= onMatchComplete;
                GameSettings.SimSpeed = 1f;

                var sb = new StringBuilder();
                sb.AppendLine("{");
                sb.AppendLine($"  \"expectedEventCount\": {expectedCount},");
                sb.AppendLine($"  \"eventsRun\": {records.Count},");
                double est1xTotal = records.Sum(r => r.readyGameSec + r.liveGameSec + MeetSeries.ResultSeconds + 1.5f);
                sb.AppendLine($"  \"estimatedRealTime1xSec\": {est1xTotal:0.00},");
                sb.AppendLine($"  \"totalWallSec\": {Time.realtimeSinceStartup - totalWallStart:0.00},");
                sb.AppendLine($"  \"returnedToMenu\": {Bool(returnedToMenu)},");
                sb.AppendLine($"  \"seriesCardShown\": {Bool(seriesCardShown)},");
                sb.AppendLine($"  \"seriesChampion\": \"{Esc(seriesChampion)}\",");
                sb.AppendLine($"  \"seriesResultMatches\": {Bool(seriesResultMatches)},");
                sb.AppendLine($"  \"counterfactualDiffersFromFlat1000\": {Bool(counterfactualDiffers)},");
                sb.AppendLine($"  \"seriesRowChecks\": [{string.Join(", ", seriesRowChecks.Select(x => $"\"{Esc(x)}\""))}],");
                sb.AppendLine("  \"finalElos\": [");
                var roster = MeetLineup.Roster;
                for (int i = 0; i < roster.Length; i++)
                {
                    string a = roster[i];
                    var st = AgentElo.GetStats(a);
                    double seedVal = seeded.TryGetValue(a, out var sv) ? sv : EloMath.DefaultRating;
                    double finVal = st != null ? st.elo : EloMath.DefaultRating;
                    int matches = st != null ? st.matches : 0;
                    sb.Append($"    {{\"agent\":\"{a}\",\"seededElo\":{seedVal:0.0000},\"finalElo\":{finVal:0.0000},\"delta\":{finVal - seedVal:0.0000},\"matches\":{matches},\"wins\":{(st?.wins ?? 0)},\"losses\":{(st?.losses ?? 0)},\"draws\":{(st?.draws ?? 0)},\"tournamentsWon\":{(st?.tournaments_won ?? 0)}}}");
                    sb.AppendLine(i + 1 < roster.Length ? "," : "");
                }
                sb.AppendLine("  ],");
                sb.AppendLine("  \"events\": [");
                for (int i = 0; i < records.Count; i++)
                {
                    var r = records[i];
                    sb.AppendLine("    {");
                    sb.AppendLine($"      \"seriesIndex\": {r.seriesIndex},");
                    sb.AppendLine($"      \"eventNumber\": {r.eventNumber},");
                    sb.AppendLine($"      \"scene\": \"{Esc(r.scene)}\",");
                    sb.AppendLine($"      \"configuredMaxSeconds\": {r.configuredMaxSeconds:0.0},");
                    sb.AppendLine($"      \"readyGameSec\": {r.readyGameSec:0.00},");
                    sb.AppendLine($"      \"liveGameSec\": {r.liveGameSec:0.00},");
                    sb.AppendLine($"      \"wallSec\": {r.wallSec:0.00},");
                    sb.AppendLine($"      \"reachedLive\": {Bool(r.reachedLive)},");
                    sb.AppendLine($"      \"reachedResult\": {Bool(r.reachedResult)},");
                    sb.AppendLine($"      \"holdStartStuck\": {Bool(r.holdStartStuck)},");
                    sb.AppendLine($"      \"skippedByWatchdog\": {Bool(r.skippedByWatchdog)},");
                    sb.AppendLine($"      \"rated\": {Bool(r.rated)},");
                    sb.AppendLine($"      \"hasWinningMark\": {Bool(r.hasWinningMark)},");
                    sb.AppendLine($"      \"winnerName\": \"{Esc(r.winnerName)}\",");
                    sb.AppendLine($"      \"winnerResult\": \"{Esc(r.winnerResult)}\",");
                    sb.AppendLine($"      \"creatureCount\": {r.creatureCount},");
                    sb.AppendLine($"      \"dnfCount\": {r.dnfCount},");
                    sb.AppendLine($"      \"dqCount\": {r.dqCount},");
                    sb.AppendLine($"      \"fellCount\": {r.fellCount},");
                    sb.AppendLine($"      \"nanCount\": {r.nanCount},");
                    sb.AppendLine($"      \"bodySlams\": {r.bodySlams},");
                    sb.AppendLine($"      \"eloChecked\": {Bool(r.eloChecked)},");
                    sb.AppendLine($"      \"eloChainOk\": {Bool(r.eloChainOk)},");
                    sb.AppendLine($"      \"eloMathMatchesPrevious\": {Bool(r.eloMathMatchesPrevious)},");
                    sb.AppendLine($"      \"eloSummary\": [{string.Join(", ", r.eloSummary.Select(x => $"\"{Esc(x)}\""))}],");
                    sb.AppendLine($"      \"issues\": [{string.Join(", ", r.issues.Select(x => $"\"{Esc(x)}\""))}],");
                    sb.AppendLine($"      \"consoleErrors\": [{string.Join(", ", r.consoleErrors.Select(x => $"\"{Esc(x)}\""))}],");
                    sb.AppendLine($"      \"consoleWarnings\": [{string.Join(", ", r.consoleWarnings.Select(x => $"\"{Esc(x)}\""))}]");
                    sb.Append("    }");
                    sb.AppendLine(i + 1 < records.Count ? "," : "");
                }
                sb.AppendLine("  ]");
                sb.AppendLine("}");
                File.WriteAllText(reportPath, sb.ToString());
                Debug.Log($"[RunAllAudit] WROTE {reportPath} (eventsRun={records.Count}/{expectedCount}, returnedToMenu={returnedToMenu}, seriesCardShown={seriesCardShown}, seriesResultMatches={seriesResultMatches}, counterfactualDiffers={counterfactualDiffers})");
            }

            Assert.AreEqual(expectedCount, records.Count, $"Expected {expectedCount} events in RUN ALL, ran {records.Count}");
            Assert.IsTrue(returnedToMenu, "RUN ALL did not return to MainMenu automatically");
            Assert.IsTrue(seriesCardShown, "Series results card was not shown on MainMenu after RUN ALL");
            Assert.IsTrue(seriesResultMatches, $"SeriesResult ELOs did not match seeded/final ELOs: {string.Join(" | ", seriesRowChecks)}");
            Assert.IsTrue(counterfactualDiffers, "Counterfactual check failed: final ELOs did not depend on previous ELOs");
            double estTotal = records.Sum(r => r.readyGameSec + r.liveGameSec + MeetSeries.ResultSeconds + 1.5f);
            Assert.IsTrue(records.All(r => r.eloChecked && r.eloChainOk && r.eloMathMatchesPrevious),
                "One or more events failed ELO continuity check. See docs/event_audit/run_all_report.json");
            Assert.IsTrue(records.All(r => r.liveGameSec <= 30.0f),
                $"One or more events exceeded 30s: {string.Join(", ", records.Where(r => r.liveGameSec > 30.0f).Select(r => $"{r.scene}={r.liveGameSec:0.00}s"))}");
            Assert.IsTrue(records.All(r => r.hasWinningMark),
                $"One or more events had NO FINISHER: {string.Join(", ", records.Where(r => !r.hasWinningMark).Select(r => r.scene))}");
            Assert.IsTrue(records.All(r => r.consoleErrors.Count == 0 && r.nanCount == 0),
                "One or more events had console errors or NaN physics. See docs/event_audit/run_all_report.json");
            Assert.Less(estTotal, 600.0, $"Estimated 1x total for 16 events must be < 600s (10 min), got {estTotal:0.0}s");
        }

        [UnityTest, Timeout(1200000)]
        public IEnumerator RunAll16EventsWithGrandpaComparison()
        {
            string outPath = @"C:\Users\punko\.gemini\antigravity\brain\41d6a59f-43f5-4ff3-a93d-ede77fcc5d7b\scratch\grandpa_16event_comparison.json";
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));

            var roster = MeetLineup.Roster;
            Assert.Contains("GRANDPA", roster, "GRANDPA must be unlocked in MeetLineup.Roster");

            var seeded = roster.ToDictionary(a => a, _ => 1000.0);
            var mem = new MemoryStatsBackend();
            var store = new StatsStore(mem);
            var seedSave = new StatsSave();
            foreach (var kv in seeded)
                seedSave.agents.Add(new AgentStats { agent = kv.Key, elo = kv.Value, elo_peak = kv.Value });
            store.Save(seedSave);
            using var seededScope = AgentElo.UseStore(store);

            var pointsByAgent = roster.ToDictionary(a => a, _ => 0);
            var winsByAgent = roster.ToDictionary(a => a, _ => 0);
            var podiumsByAgent = roster.ToDictionary(a => a, _ => 0);
            var placesByAgent = roster.ToDictionary(a => a, _ => new List<int>());
            var eventRows = new List<string>();
            int eventsRun = 0, totalErrors = 0, totalNans = 0;

            yield return LoadMenu();
            var menu = UnityEngine.Object.FindAnyObjectByType<MainMenuController>();
            Assert.IsNotNull(menu, "MainMenuController missing");
            int expectedCount = menu.events.Count(e => !string.IsNullOrEmpty(e.scene));
            Assert.AreEqual(16, expectedCount, $"Expected 16 playable events, got {expectedCount}");

            // Build a deterministic balanced 8-lane lineup containing ALL 6 athletes (including 2 GRANDPAs? No, 1 GRANDPA + 5 rivals + MATT/KIM duplicates)
            var lineup = new[] { "MATT", "ZOMBIE", "GRANDMA", "KIM", "TONG", "GRANDPA", "MATT", "GRANDMA" };
            var seriesChoices = menu.events.Where(e => !string.IsNullOrEmpty(e.scene))
                .Select(e => new MeetSeries.EventChoice(e.number, e.name, e.scene)).ToArray();

            GameSettings.SimSpeed = 4f;
            MeetSeries.Begin(seriesChoices, lineup);

            try
            {
                float globalDeadline = Time.realtimeSinceStartup + 900f;
                int lastIdx = -1;
                bool scoredThis = false;
                float liveStart = 0f;
                bool sawLive = false;
                string activeScene = "";
                int activeNum = 0;

                while (Time.realtimeSinceStartup < globalDeadline)
                {
                    if (!MeetSeries.Active) break;
                    string sceneNow = SceneManager.GetActiveScene().name;
                    int idxNow = MeetSeries.Index;
                    if (idxNow != lastIdx && sceneNow != MeetLineup.MenuScene)
                    {
                        lastIdx = idxNow;
                        scoredThis = false;
                        sawLive = false;
                        activeScene = sceneNow;
                        activeNum = MeetLineup.EventNumber;
                        _evErrors.Clear();
                    }

                    if (!scoredThis && sceneNow == activeScene)
                    {
                        var hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                        var board = hud != null ? hud.Board : null;
                        if (board != null)
                        {
                            if (board.BoardState == BoardPhase.Live && !sawLive)
                            {
                                sawLive = true;
                                liveStart = Time.time;
                            }
                            if (board.BoardState == BoardPhase.Live)
                            {
                                foreach (var row in board.Rows)
                                {
                                    if (row.runner == null) continue;
                                    var p = PelvisPos(row.runner);
                                    if (float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsNaN(p.z)) totalNans++;
                                }
                            }
                            if (board.BoardState == BoardPhase.Result)
                            {
                                scoredThis = true;
                                eventsRun++;
                                float liveSec = sawLive ? (Time.time - liveStart) : 0f;
                                var rows = board.Rows.ToList();
                                var winner = rows.FirstOrDefault(r => r.place == 1);
                                string wBody = winner.runner != null ? Odds.BodyOf(winner.runner) : "";
                                var gRow = rows.FirstOrDefault(r => r.runner != null && Odds.BodyOf(r.runner) == "GRANDPA");
                                int gPlace = gRow.runner != null ? gRow.place : 0;
                                string gRes = gRow.runner != null ? (gRow.result ?? "") : "N/A";
                                foreach (var r in rows)
                                {
                                    if (r.runner == null) continue;
                                    string b = Odds.BodyOf(r.runner);
                                    if (!pointsByAgent.ContainsKey(b)) continue;
                                    int pts = r.place >= 1 && r.place <= Gauntlet.PointsTable.Length ? Gauntlet.PointsTable[r.place - 1] : 0;
                                    pointsByAgent[b] += pts;
                                    if (r.place == 1) winsByAgent[b]++;
                                    if (r.place >= 1 && r.place <= 3) podiumsByAgent[b]++;
                                    if (r.place > 0) placesByAgent[b].Add(r.place);
                                }
                                totalErrors += _evErrors.Count;
                                eventRows.Add($"    {{\"index\":{idxNow + 1},\"eventNumber\":{activeNum},\"scene\":\"{Esc(activeScene)}\",\"liveSec\":{liveSec:0.00},\"winner\":\"{Esc(wBody)}\",\"winnerResult\":\"{Esc(winner.result ?? "")}\",\"grandpaPlace\":{gPlace},\"grandpaResult\":\"{Esc(gRes)}\",\"errors\":{_evErrors.Count}}}");
                                Debug.Log($"[Grandpa16] {idxNow + 1:00}/16 E{activeNum:00} {activeScene}: winner={wBody} ({winner.result}) | GRANDPA P{gPlace} ({gRes}) | live={liveSec:0.0}s | errs={_evErrors.Count}");
                            }
                        }
                    }
                    yield return null;
                }

                yield return WaitUntilOrFalse(
                    () => SceneManager.GetActiveScene().name == MeetLineup.MenuScene && !MeetLineup.Loading &&
                          UnityEngine.Object.FindAnyObjectByType<MainMenuController>() != null,
                    30f, ok => Assert.IsTrue(ok, "Did not return to MainMenu after 16-event Grandpa series"));
            }
            finally
            {
                GameSettings.SimSpeed = 1f;
                var sb = new StringBuilder();
                sb.AppendLine("{");
                sb.AppendLine($"  \"eventsRun\": {eventsRun},");
                sb.AppendLine($"  \"totalErrors\": {totalErrors},");
                sb.AppendLine($"  \"totalNans\": {totalNans},");
                sb.AppendLine("  \"leaderboard\": [");
                var ordered = roster.OrderByDescending(a => AgentElo.GetElo(a)).ToList();
                for (int i = 0; i < ordered.Count; i++)
                {
                    string a = ordered[i];
                    var st = AgentElo.GetStats(a);
                    double finElo = st != null ? st.elo : 1000.0;
                    double avgPlace = placesByAgent[a].Count > 0 ? placesByAgent[a].Average() : 0.0;
                    sb.Append($"    {{\"agent\":\"{a}\",\"elo\":{finElo:0.0},\"eloDelta\":{finElo - 1000.0:0.0},\"points\":{pointsByAgent[a]},\"wins\":{winsByAgent[a]},\"podiums\":{podiumsByAgent[a]},\"avgPlace\":{avgPlace:0.00}}}");
                    sb.AppendLine(i + 1 < ordered.Count ? "," : "");
                }
                sb.AppendLine("  ],");
                sb.AppendLine("  \"events\": [");
                sb.AppendLine(string.Join(",\n", eventRows));
                sb.AppendLine("  ]");
                sb.AppendLine("}");
                File.WriteAllText(outPath, sb.ToString());
                Debug.Log($"[Grandpa16] Wrote {outPath} (eventsRun={eventsRun}, errs={totalErrors}, nans={totalNans})");
            }

            Assert.AreEqual(16, eventsRun, $"Expected 16 events scored with GRANDPA, got {eventsRun}");
            Assert.AreEqual(0, totalNans, $"NaN physics detected: {totalNans}");
            Assert.AreEqual(0, totalErrors, $"Console errors detected across 16 events: {totalErrors}");
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator VerifySeesawBridgeSingleHeat()
        {
            _evWarnings.Clear();
            _evErrors.Clear();
            _bodySlams = 0;
            _cubeHits = 0;

            MeetLineup.Set(new[] { "matt", "zombie", "grandma", "kim", "tong", "matt", "zombie", "grandma" }, 10);
            MeetLineup.Load("Event_SeesawBridge");
            BroadcastHud hud = null;
            yield return WaitUntilOrFalse(
                () =>
                {
                    if (SceneManager.GetActiveScene().name != "Event_SeesawBridge" || MeetLineup.Loading) return false;
                    hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                    return hud != null && hud.Board != null;
                },
                LoadSeconds, ok => Assert.IsTrue(ok, "Event_SeesawBridge failed to load with BroadcastHud"));

            var ev = UnityEngine.Object.FindAnyObjectByType<SeesawBridgeEvent>();
            Assert.IsNotNull(ev, "Expected SeesawBridgeEvent in Event_SeesawBridge");
            ev.autoRestart = false;

            yield return WaitUntilOrFalse(
                () => hud.Board.BoardState == BoardPhase.Live,
                ReadySeconds, ok => Assert.IsTrue(ok, "Event_SeesawBridge did not reach BoardPhase.Live"));

            var runners = UnityEngine.Object.FindObjectsByType<PolicyRunner>()
                .Where(r => r != null && r.isActiveAndEnabled && r.gameObject.activeInHierarchy).ToArray();
            Assert.AreEqual(8, runners.Length, $"Expected 8 active runners, got {runners.Length}");

            int nanCount = 0;
            float deadline = Time.realtimeSinceStartup + 90f;
            while (hud.Board.BoardState == BoardPhase.Live && Time.realtimeSinceStartup < deadline)
            {
                foreach (var r in runners)
                {
                    if (r == null) continue;
                    var p = PelvisPos(r);
                    if (float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsNaN(p.z) ||
                        float.IsInfinity(p.x) || float.IsInfinity(p.y) || float.IsInfinity(p.z))
                        nanCount++;
                }
                yield return null;
            }

            bool reachedResult = hud.Board.BoardState == BoardPhase.Result;
            bool hasWinningMark = hud.Board.TryWinningMark(out double winVal, out bool lowerIsBetter, out string winText);
            int finishers = ev.racers.Count(r => r.status == "FINISHED");
            int fell = ev.racers.Count(r => r.status == "FELL");
            int off = ev.racers.Count(r => r.status == "OFF");
            int dnf = ev.racers.Count(r => r.status == "DNF");
            var winner = ev.racers.FirstOrDefault(r => r.place == 1);

            Debug.Log($"[SeesawVerify] result={reachedResult} live={ev.LiveTime:0.00}s maxTilt={ev.MaxAbsTiltDeg:0.00}deg " +
                      $"finishers={finishers} fell={fell} off={off} dnf={dnf} slams={_bodySlams} " +
                      $"mark='{winText}' ({winVal:0.00}, lower={lowerIsBetter}) winner='{winner?.name}' " +
                      $"nan={nanCount} errs={_evErrors.Count} warns={_evWarnings.Count}");

            Assert.IsTrue(reachedResult, $"Event_SeesawBridge did not reach Result (live={ev.LiveTime:0.00}s)");
            Assert.LessOrEqual(ev.LiveTime, 30.0f, $"Event_SeesawBridge exceeded 30s: {ev.LiveTime:0.00}s");
            Assert.IsTrue(hasWinningMark, "Event_SeesawBridge returned no winning mark");
            Assert.GreaterOrEqual(ev.MaxAbsTiltDeg, 0.8f, $"Expected plank to tilt >= 0.8 deg, got {ev.MaxAbsTiltDeg:0.00} deg");
            Assert.AreEqual(0, nanCount, "NaN/Infinity physics detected in Event_SeesawBridge");
            var realWarns = _evWarnings.Where(w => !w.Contains("HudAnchors")).ToList();
            Assert.AreEqual(0, _evErrors.Count, $"Console errors: {string.Join(" | ", _evErrors)}");
            Assert.AreEqual(0, realWarns.Count, $"Console warnings: {string.Join(" | ", realWarns)}");
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator VerifySumoRingOutSingleHeat()
        {
            _evWarnings.Clear();
            _evErrors.Clear();
            _bodySlams = 0;
            _cubeHits = 0;

            MeetLineup.Set(new[] { "matt", "zombie", "grandma", "kim", "tong", "matt", "zombie", "grandma" }, 12);
            MeetLineup.Load("Event_SumoRingOut");
            BroadcastHud hud = null;
            yield return WaitUntilOrFalse(
                () =>
                {
                    if (SceneManager.GetActiveScene().name != "Event_SumoRingOut" || MeetLineup.Loading) return false;
                    hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                    return hud != null && hud.Board != null;
                },
                LoadSeconds, ok => Assert.IsTrue(ok, "Event_SumoRingOut failed to load with BroadcastHud"));

            var ev = UnityEngine.Object.FindAnyObjectByType<SumoRingOutEvent>();
            Assert.IsNotNull(ev, "Expected SumoRingOutEvent in Event_SumoRingOut");
            ev.autoRestart = false;

            yield return WaitUntilOrFalse(
                () => hud.Board.BoardState == BoardPhase.Live,
                ReadySeconds, ok => Assert.IsTrue(ok, "Event_SumoRingOut did not reach BoardPhase.Live"));

            var runners = UnityEngine.Object.FindObjectsByType<PolicyRunner>()
                .Where(r => r != null && r.isActiveAndEnabled && r.gameObject.activeInHierarchy).ToArray();
            Assert.AreEqual(8, runners.Length, $"Expected 8 active runners, got {runners.Length}");

            int nanCount = 0;
            float deadline = Time.realtimeSinceStartup + 90f;
            while (hud.Board.BoardState == BoardPhase.Live && Time.realtimeSinceStartup < deadline)
            {
                foreach (var r in runners)
                {
                    if (r == null) continue;
                    var p = PelvisPos(r);
                    if (float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsNaN(p.z) ||
                        float.IsInfinity(p.x) || float.IsInfinity(p.y) || float.IsInfinity(p.z))
                        nanCount++;
                }
                yield return null;
            }

            bool reachedResult = hud.Board.BoardState == BoardPhase.Result;
            bool hasWinningMark = hud.Board.TryWinningMark(out double winVal, out bool lowerIsBetter, out string winText);
            int eliminated = ev.wrestlers.Count(w => !w.In);
            int ringOuts = ev.wrestlers.Count(w => w.status == "RING OUT");
            int offs = ev.wrestlers.Count(w => w.status == "OFF");
            var winner = ev.wrestlers.FirstOrDefault(w => w.place == 1);

            Debug.Log($"[SumoVerify] result={reachedResult} live={ev.LiveTime:0.00}s ring={ev.ActiveRadius:0.00}m " +
                      $"in={ev.StillIn} eliminated={eliminated} ringOut={ringOuts} off={offs} slams={_bodySlams} " +
                      $"mark='{winText}' ({winVal:0.00}, lower={lowerIsBetter}) winner='{winner?.name}' " +
                      $"nan={nanCount} errs={_evErrors.Count} warns={_evWarnings.Count}");

            Assert.IsTrue(reachedResult, $"Event_SumoRingOut did not reach Result (live={ev.LiveTime:0.00}s)");
            Assert.LessOrEqual(ev.LiveTime, 30.0f, $"Event_SumoRingOut exceeded 30s: {ev.LiveTime:0.00}s");
            Assert.IsTrue(hasWinningMark, "Event_SumoRingOut returned no winning mark");
            Assert.Greater(_bodySlams, 0, "Expected body collisions in Sumo Ring-Out");
            Assert.GreaterOrEqual(eliminated, 2, $"Expected at least 2 eliminations in Sumo Ring-Out, got {eliminated}");
            Assert.AreEqual(0, nanCount, "NaN/Infinity physics detected in Event_SumoRingOut");
            var realWarns = _evWarnings.Where(w => !w.Contains("HudAnchors")).ToList();
            Assert.AreEqual(0, _evErrors.Count, $"Console errors: {string.Join(" | ", _evErrors)}");
            Assert.AreEqual(0, realWarns.Count, $"Console warnings: {string.Join(" | ", realWarns)}");
        }

        [UnityTest, Timeout(180000)]
        public IEnumerator CaptureNewEventsShowcase()
        {
            string projRoot = Path.GetDirectoryName(Application.dataPath);
            string outDir = Path.Combine(projRoot, "docs", "event_audit", "showcase");
            Directory.CreateDirectory(outDir);

            var statsSb = new StringBuilder();
            statsSb.AppendLine("{");
            var created = new List<string>();
            var roster = new[] { "matt", "zombie", "grandma", "kim", "tong", "matt", "zombie", "grandma" };

            // 1. Event 12 — Sumo Ring-Out
            {
                _bodySlams = 0; _evWarnings.Clear(); _evErrors.Clear();
                MeetLineup.Set(roster, 12);
                MeetLineup.Load("Event_SumoRingOut");
                BroadcastHud hud = null;
                yield return WaitUntilOrFalse(
                    () => SceneManager.GetActiveScene().name == "Event_SumoRingOut" && !MeetLineup.Loading
                          && (hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>()) != null && hud.Board != null,
                    LoadSeconds, ok => Assert.IsTrue(ok, "Event_SumoRingOut failed to load"));
                var ev = UnityEngine.Object.FindAnyObjectByType<SumoRingOutEvent>();
                Assert.IsNotNull(ev);
                ev.autoRestart = false;

                float t0 = Time.time;
                while (Time.time - t0 < 0.5f && hud.Board.BoardState == BoardPhase.Ready) yield return null;
                string pStart = Path.Combine(outDir, "sumo_start.png");
                Assert.IsTrue(CaptureCam(pStart, 1280, 720), "sumo_start capture failed");
                created.Add(pStart);

                yield return WaitUntilOrFalse(() => hud.Board.BoardState == BoardPhase.Live, ReadySeconds, ok => Assert.IsTrue(ok, "Sumo did not reach Live"));
                float live0 = Time.time;
                bool tookLive = false;
                float deadline = Time.realtimeSinceStartup + 90f;
                while (hud.Board.BoardState == BoardPhase.Live && Time.realtimeSinceStartup < deadline)
                {
                    if (!tookLive && Time.time - live0 >= 4.5f)
                    {
                        string pLive = Path.Combine(outDir, "sumo_live.png");
                        Assert.IsTrue(CaptureCam(pLive, 1280, 720), "sumo_live capture failed");
                        created.Add(pLive);
                        tookLive = true;
                    }
                    yield return null;
                }
                if (!tookLive)
                {
                    string pLive = Path.Combine(outDir, "sumo_live.png");
                    Assert.IsTrue(CaptureCam(pLive, 1280, 720), "sumo_live fallback capture failed");
                    created.Add(pLive);
                }
                float settle = Time.realtimeSinceStartup + 0.8f;
                while (Time.realtimeSinceStartup < settle) yield return null;
                string pRes = Path.Combine(outDir, "sumo_result.png");
                Assert.IsTrue(CaptureCam(pRes, 1280, 720), "sumo_result capture failed");
                created.Add(pRes);

                var w = ev.wrestlers.FirstOrDefault(x => x.place == 1);
                statsSb.AppendLine($"  \"sumo\": {{\"winner\":\"{Esc(w?.name ?? "")}\",\"liveSec\":{ev.LiveTime:0.00},\"finalRingM\":{ev.ActiveRadius:0.00},\"slams\":{_bodySlams},\"ringOuts\":{ev.wrestlers.Count(x => x.status == "RING OUT")},\"offs\":{ev.wrestlers.Count(x => x.status == "OFF")},\"stillIn\":{ev.StillIn}}},");
            }

            // 2. Event 10 — The Seesaw Bridge
            {
                _bodySlams = 0; _evWarnings.Clear(); _evErrors.Clear();
                MeetLineup.Set(roster, 10);
                MeetLineup.Load("Event_SeesawBridge");
                BroadcastHud hud = null;
                yield return WaitUntilOrFalse(
                    () => SceneManager.GetActiveScene().name == "Event_SeesawBridge" && !MeetLineup.Loading
                          && (hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>()) != null && hud.Board != null,
                    LoadSeconds, ok => Assert.IsTrue(ok, "Event_SeesawBridge failed to load"));
                var ev = UnityEngine.Object.FindAnyObjectByType<SeesawBridgeEvent>();
                Assert.IsNotNull(ev);
                ev.autoRestart = false;

                yield return WaitUntilOrFalse(() => hud.Board.BoardState == BoardPhase.Live, ReadySeconds, ok => Assert.IsTrue(ok, "Seesaw did not reach Live"));
                float live0 = Time.time;
                bool tookLive = false;
                float deadline = Time.realtimeSinceStartup + 90f;
                while (hud.Board.BoardState == BoardPhase.Live && Time.realtimeSinceStartup < deadline)
                {
                    if (!tookLive && Time.time - live0 >= 3.2f)
                    {
                        string pLive = Path.Combine(outDir, "seesaw_live.png");
                        Assert.IsTrue(CaptureCam(pLive, 1280, 720), "seesaw_live capture failed");
                        created.Add(pLive);
                        tookLive = true;
                    }
                    yield return null;
                }
                if (!tookLive)
                {
                    string pLive = Path.Combine(outDir, "seesaw_live.png");
                    Assert.IsTrue(CaptureCam(pLive, 1280, 720), "seesaw_live fallback capture failed");
                    created.Add(pLive);
                }
                float settle = Time.realtimeSinceStartup + 0.8f;
                while (Time.realtimeSinceStartup < settle) yield return null;
                string pRes = Path.Combine(outDir, "seesaw_result.png");
                Assert.IsTrue(CaptureCam(pRes, 1280, 720), "seesaw_result capture failed");
                created.Add(pRes);

                var w = ev.racers.FirstOrDefault(x => x.place == 1);
                hud.Board.TryWinningMark(out _, out _, out string mark);
                statsSb.AppendLine($"  \"seesaw\": {{\"winner\":\"{Esc(w?.name ?? "")}\",\"mark\":\"{Esc(mark)}\",\"liveSec\":{ev.LiveTime:0.00},\"maxTiltDeg\":{ev.MaxAbsTiltDeg:0.00},\"slams\":{_bodySlams},\"finishers\":{ev.racers.Count(x => x.status == "FINISHED")},\"offs\":{ev.racers.Count(x => x.status == "OFF")},\"dnfs\":{ev.racers.Count(x => x.status == "DNF")}}},");
            }

            // 3. Event 5 — The Hourglass Chokepoint
            {
                _bodySlams = 0; _evWarnings.Clear(); _evErrors.Clear();
                MeetLineup.Set(roster, 5);
                MeetLineup.Load("Event_HourglassChokepoint");
                BroadcastHud hud = null;
                yield return WaitUntilOrFalse(
                    () => SceneManager.GetActiveScene().name == "Event_HourglassChokepoint" && !MeetLineup.Loading
                          && (hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>()) != null && hud.Board != null,
                    LoadSeconds, ok => Assert.IsTrue(ok, "Event_HourglassChokepoint failed to load"));
                var race = UnityEngine.Object.FindAnyObjectByType<TrackRaceEvent>();
                Assert.IsNotNull(race);
                race.autoRestart = false;

                yield return WaitUntilOrFalse(() => hud.Board.BoardState == BoardPhase.Live, ReadySeconds, ok => Assert.IsTrue(ok, "Hourglass did not reach Live"));
                float live0 = Time.time;
                float deadline = Time.realtimeSinceStartup + 60f;
                while (hud.Board.BoardState == BoardPhase.Live && Time.time - live0 < 4.5f && Time.realtimeSinceStartup < deadline)
                    yield return null;

                string pLive = Path.Combine(outDir, "hourglass_live.png");
                Assert.IsTrue(CaptureCam(pLive, 1280, 720), "hourglass_live capture failed");
                created.Add(pLive);
                statsSb.AppendLine($"  \"hourglass\": {{\"leaderX\":{race.LeaderX:0.00},\"liveSec\":{Time.time - live0:0.00},\"slams\":{_bodySlams}}}");
            }

            statsSb.AppendLine("}");
            string statsPath = Path.Combine(outDir, "stats.json");
            File.WriteAllText(statsPath, statsSb.ToString());
            foreach (var p in created)
                Assert.IsTrue(File.Exists(p) && new FileInfo(p).Length > 1000, $"Missing or empty screenshot: {p}");
            Debug.Log($"[CaptureNewEventsShowcase] captured {created.Count} screenshots -> {outDir}");
        }

        [UnityTest, Timeout(180000)]
        public IEnumerator VerifyHourglassChokepointMattPoseAndCollisions()
        {
            string projRoot = Path.GetDirectoryName(Application.dataPath);
            string outDir = Path.Combine(projRoot, "docs", "event_audit");
            Directory.CreateDirectory(outDir);

            _evWarnings.Clear();
            _evErrors.Clear();
            _bodySlams = 0;
            _cubeHits = 0;

            MeetLineup.Set(new[] { "matt", "zombie", "grandma", "kim", "tong", "matt", "zombie", "grandma" }, 5);
            MeetLineup.Load("Event_HourglassChokepoint");
            BroadcastHud hud = null;
            yield return WaitUntilOrFalse(
                () =>
                {
                    if (SceneManager.GetActiveScene().name != "Event_HourglassChokepoint" || MeetLineup.Loading) return false;
                    hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                    return hud != null && hud.Board != null;
                },
                LoadSeconds, ok => Assert.IsTrue(ok, "Event_HourglassChokepoint failed to load with BroadcastHud"));

            yield return WaitUntilOrFalse(
                () => hud.Board.BoardState == BoardPhase.Live,
                ReadySeconds, ok => Assert.IsTrue(ok, "Event_HourglassChokepoint did not reach BoardPhase.Live"));

            var runners = UnityEngine.Object.FindObjectsByType<PolicyRunner>()
                .Where(r => r != null && r.isActiveAndEnabled && r.gameObject.activeInHierarchy).ToArray();
            Assert.GreaterOrEqual(runners.Length, 8, $"Expected 8 active runners, got {runners.Length}");

            var race = UnityEngine.Object.FindAnyObjectByType<TrackRaceEvent>();
            Assert.IsNotNull(race, "Expected TrackRaceEvent in Event_HourglassChokepoint");
            Assert.AreEqual(TrackRaceEvent.Mode.Hourglass, race.mode);

            float liveStart = Time.time;
            float deadline = Time.realtimeSinceStartup + 90f;
            float maxLeaderX = 0f;
            while (Time.time - liveStart < 8.0f && hud.Board.BoardState == BoardPhase.Live && Time.realtimeSinceStartup < deadline)
            {
                if (race.LeaderX > maxLeaderX) maxLeaderX = race.LeaderX;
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
            if (race.LeaderX > maxLeaderX) maxLeaderX = race.LeaderX;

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

            string shotPath = Path.Combine(outDir, "02_Event_HourglassChokepoint_verify.png");
            Assert.IsTrue(CaptureCam(shotPath, 960, 540), "Failed to capture 02_Event_HourglassChokepoint_verify.png");
            Debug.Log($"[HourglassVerify] OK: runners={runners.Length} gameSec={Time.time - liveStart:0.00} maxLeaderX={maxLeaderX:0.00} slams={_bodySlams} cubes={_cubeHits} warns={_evWarnings.Count} errs={_evErrors.Count} shot={shotPath}");
            Assert.Greater(maxLeaderX, 5.0f, $"Expected at least one athlete to sprint past x > 5.0 m into the funnel, got {maxLeaderX:0.00}");
            Assert.AreEqual(0, _evErrors.Count, $"Console errors: {string.Join(" | ", _evErrors.Take(5))}");
        }

        [UnityTest, Timeout(360000)]
        public IEnumerator CaptureSessionShowcaseMedia()
        {
            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "docs", "session_showcase", "media"));
            Directory.CreateDirectory(outDir);

            // 1. MainMenu 6-card Roster Grid (UI Toolkit rendered to dedicated RenderTexture)
            _evWarnings.Clear();
            _evErrors.Clear();
            yield return LoadMenu();
            yield return null;
            yield return null;
            var menuCtrl = UnityEngine.Object.FindAnyObjectByType<MainMenuController>();
            Assert.NotNull(menuCtrl, "MainMenuController missing");
            var uiDoc = menuCtrl.GetComponent<UIDocument>();
            if (uiDoc != null && uiDoc.panelSettings != null)
            {
                var ps = uiDoc.panelSettings;
                var prevRt = ps.targetTexture;
                var prevActive = RenderTexture.active;
                var uiRt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
                try
                {
                    ps.targetTexture = uiRt;
                    yield return null;
                    yield return null;
                    RenderTexture.active = uiRt;
                    var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                    tex.Apply();
                    File.WriteAllBytes(Path.Combine(outDir, "mainmenu_roster6.png"), tex.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(tex);
                }
                finally
                {
                    ps.targetTexture = prevRt;
                    RenderTexture.active = prevActive;
                    uiRt.Release();
                    UnityEngine.Object.DestroyImmediate(uiRt);
                }
            }
            yield return null;

            // 2. Capture 4 live new/rebuilt events: Hero PNG + 14 sequential frames each
            var eventsToCapture = new[]
            {
                (scene: "Event_HourglassChokepoint", num: 5, tag: "hourglass", waitLiveS: 1.4f, frameStepS: 0.28f),
                (scene: "Event_SeesawBridge", num: 10, tag: "seesaw", waitLiveS: 0.9f, frameStepS: 0.26f),
                (scene: "Event_SumoRingOut", num: 12, tag: "sumo", waitLiveS: 0.8f, frameStepS: 0.26f),
                (scene: "Event_TugOfWar", num: 16, tag: "tug", waitLiveS: 0.3f, frameStepS: 0.25f),
            };

            string tugBlue = "", tugRed = "", tugMark = "";
            float tugTime = 0f, tugKnot = 0f;
            float seesawMaxTilt = 0f;
            var eventTimes = new Dictionary<string, string>();

            foreach (var spec in eventsToCapture)
            {
                _evWarnings.Clear();
                _evErrors.Clear();
                GameSettings.SimSpeed = 1f;
                MeetLineup.Set(new[] { "kim", "matt", "zombie", "grandma", "tong", "kim", "matt", "kim" }, spec.num);
                MeetLineup.Load(spec.scene);

                BroadcastHud hud = null;
                yield return WaitUntilOrFalse(
                    () =>
                    {
                        if (SceneManager.GetActiveScene().name != spec.scene || MeetLineup.Loading) return false;
                        hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                        return hud != null && hud.Board != null;
                    },
                    LoadSeconds, ok => Assert.IsTrue(ok, $"{spec.scene} failed to load"));

                yield return WaitUntilOrFalse(
                    () => hud.Board.BoardState == BoardPhase.Live,
                    ReadySeconds, ok => Assert.IsTrue(ok, $"{spec.scene} did not reach Live"));

                float liveStart = Time.time;
                while (Time.time - liveStart < spec.waitLiveS && hud.Board.BoardState == BoardPhase.Live)
                    yield return null;

                // Capture 14 action frames (frame 5 doubles as peak moment; also capture 1024x576 hero)
                for (int f = 0; f < 14; f++)
                {
                    CaptureCam(Path.Combine(outDir, $"{spec.tag}_f{f:00}.png"), 640, 360);
                    if (f == 5)
                        CaptureCam(Path.Combine(outDir, $"{spec.tag}_hero.png"), 1024, 576);
                    float nextT = Time.time + spec.frameStepS;
                    while (Time.time < nextT && hud.Board.BoardState == BoardPhase.Live)
                        yield return null;
                }

                // Wait for Result for Tug-of-War & Seesaw stats
                float resDeadline = Time.realtimeSinceStartup + 45f;
                if (spec.tag == "tug" || spec.tag == "seesaw")
                {
                    GameSettings.SimSpeed = 2f;
                    while (hud.Board.BoardState == BoardPhase.Live && Time.realtimeSinceStartup < resDeadline)
                        yield return null;
                    CaptureCam(Path.Combine(outDir, $"{spec.tag}_result.png"), 1024, 576);
                }

                if (spec.tag == "tug")
                {
                    var tev = UnityEngine.Object.FindAnyObjectByType<TugOfWarEvent>();
                    if (tev != null)
                    {
                        tugBlue = tev.BlueRosterText;
                        tugRed = tev.RedRosterText;
                        tugTime = tev.LiveTime;
                        tugKnot = tev.MaxAbsKnotX;
                        hud.Board.TryWinningMark(out _, out _, out tugMark);
                    }
                }
                else if (spec.tag == "seesaw")
                {
                    var sev = UnityEngine.Object.FindAnyObjectByType<SeesawBridgeEvent>();
                    if (sev != null) seesawMaxTilt = sev.MaxAbsTiltDeg;
                }
                eventTimes[spec.tag] = $"{Time.time - liveStart:0.00}";
                Debug.Log($"[ShowcaseCapture] {spec.tag}: done (errs={_evErrors.Count})");
            }

            string statsJson = "{\n"
                + $"  \"tugBlue\": \"{Esc(tugBlue)}\",\n"
                + $"  \"tugRed\": \"{Esc(tugRed)}\",\n"
                + $"  \"tugMark\": \"{Esc(tugMark)}\",\n"
                + $"  \"tugLiveTimeS\": {tugTime:0.00},\n"
                + $"  \"tugMaxKnotM\": {tugKnot:0.00},\n"
                + $"  \"seesawMaxTiltDeg\": {seesawMaxTilt:0.0}\n"
                + "}\n";
            File.WriteAllText(Path.Combine(outDir, "session_stats.json"), statsJson);
            Debug.Log("[ShowcaseCapture] ALL MEDIA CAPTURED -> " + outDir);
        }

        [UnityTest, Timeout(240000)]
        public IEnumerator VerifyTugOfWarEvent()
        {
            _evWarnings.Clear();
            _evErrors.Clear();
            GameSettings.SimSpeed = 2f;
            MeetLineup.Set(new[] { "kim", "matt", "zombie", "grandma", "tong", "kim", "matt", "kim" }, 16);
            MeetLineup.Load("Event_TugOfWar");

            BroadcastHud hud = null;
            yield return WaitUntilOrFalse(
                () =>
                {
                    if (SceneManager.GetActiveScene().name != "Event_TugOfWar" || MeetLineup.Loading) return false;
                    hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                    return hud != null && hud.Board != null;
                },
                LoadSeconds, ok => Assert.IsTrue(ok, "Event_TugOfWar failed to load"));

            yield return WaitUntilOrFalse(
                () => hud.Board.BoardState == BoardPhase.Live,
                ReadySeconds, ok => Assert.IsTrue(ok, "Event_TugOfWar did not reach Live"));

            var ev = UnityEngine.Object.FindAnyObjectByType<TugOfWarEvent>();
            Assert.NotNull(ev, "Missing TugOfWarEvent");
            Assert.AreEqual(8, ev.pullers.Count, "Expected 8 active pullers");
            Assert.AreEqual(4, ev.pullers.Count(p => p.team == 0), "Expected 4 Blue pullers");
            Assert.AreEqual(4, ev.pullers.Count(p => p.team == 1), "Expected 4 Red pullers");

            float deadline = Time.realtimeSinceStartup + 110f;
            while (hud.Board.BoardState == BoardPhase.Live && Time.realtimeSinceStartup < deadline)
            {
                foreach (var p in ev.pullers)
                {
                    var pos = PelvisPos(p.runner);
                    Assert.IsFalse(float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsNaN(pos.z), $"NaN pelvis on {p.name}");
                }
                yield return null;
            }

            Assert.AreEqual(BoardPhase.Result, hud.Board.BoardState, "Event_TugOfWar timed out in Live");
            Assert.IsTrue(hud.Board.TryWinningMark(out _, out _, out var mark), "Event_TugOfWar missing winning mark");
            Assert.LessOrEqual(ev.LiveTime, 30f, $"Event_TugOfWar took {ev.LiveTime:0.00} s (> 30 s)");
            Assert.Greater(ev.MaxAbsKnotX, 0.15f, $"Expected rope flag to move > 0.15 m, got {ev.MaxAbsKnotX:0.00} m");
            Debug.Log($"[TugOfWarVerify] OK: mark='{mark}' maxAbsKnotX={ev.MaxAbsKnotX:0.00} m liveTime={ev.LiveTime:0.00} s errs={_evErrors.Count} warns={_evWarnings.Count} BLUE=[{ev.BlueRosterText}] RED=[{ev.RedRosterText}]");
            Assert.AreEqual(0, _evErrors.Count, $"Event_TugOfWar errors: {string.Join(" | ", _evErrors.Take(5))}");
        }

        [UnityTest, Timeout(240000)]
        public IEnumerator VerifyPreAndPostRaceFaceCloseups()
        {
            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "docs", "session_showcase", "media"));
            Directory.CreateDirectory(outDir);
            _evWarnings.Clear();
            _evErrors.Clear();
            GameSettings.SimSpeed = 1f;
            MeetLineup.Set(new[] { "kim", "matt", "zombie", "grandma", "tong", "kim", "matt", "kim" }, 16);
            MeetLineup.Load("Event_TugOfWar");

            BroadcastHud hud = null;
            BroadcastDirector dir = null;
            yield return WaitUntilOrFalse(
                () =>
                {
                    if (SceneManager.GetActiveScene().name != "Event_TugOfWar" || MeetLineup.Loading) return false;
                    hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                    dir = UnityEngine.Object.FindAnyObjectByType<BroadcastDirector>();
                    return hud != null && hud.Board != null && dir != null;
                },
                LoadSeconds, ok => Assert.IsTrue(ok, "Event_TugOfWar failed to load"));

            // Helper local funcs
            static FaceExpressionController FaceOf(PolicyRunner r) =>
                r == null ? null : (r.GetComponent<FaceExpressionController>() ?? r.GetComponentInChildren<FaceExpressionController>(true));
            static BoneBinder BinderOf(PolicyRunner r) =>
                r == null ? null : r.GetComponentInChildren<BoneBinder>(true);
            static void AssertCloseupFraming(string label, PolicyRunner r)
            {
                var cam = Camera.main;
                Assert.NotNull(cam, $"{label}: Camera.main missing");
                var binder = BinderOf(r);
                var head = binder != null && binder.HeadTransform != null ? binder.HeadTransform : FaceExpressionController.FindHead(r.transform);
                Assert.NotNull(head, $"{label}: head transform missing on {r.name}");
                float dist = Vector3.Distance(cam.transform.position, head.position);
                Assert.That(dist, Is.InRange(0.55f, 1.65f), $"{label}: camera distance {dist:0.00} m out of range [0.55, 1.65]");
                var vp = cam.WorldToViewportPoint(head.position + Vector3.up * 0.06f);
                Assert.Greater(vp.z, 0.2f, $"{label}: head behind camera");
                Assert.That(vp.x, Is.InRange(0.28f, 0.72f), $"{label}: head off-center horizontally (vp.x={vp.x:0.00})");
                Assert.That(vp.y, Is.InRange(0.25f, 0.78f), $"{label}: head off-center vertically (vp.y={vp.y:0.00})");
                if (binder != null && binder.IsUpright)
                {
                    var toCam = (cam.transform.position - head.position);
                    toCam.y = 0f;
                    float frontDot = Vector3.Dot(toCam.normalized, binder.FacingForward);
                    Assert.Greater(frontDot, 0.35f, $"{label}: camera not in front of face (dot={frontDot:0.00})");
                }
            }

            // 1. Pre-race Happy close-up
            yield return WaitUntilOrFalse(
                () => hud.Board.BoardState == BoardPhase.Ready &&
                      dir.Current == BroadcastDirector.Shot.PreRaceFace &&
                      dir.Subject != null &&
                      FaceOf(dir.Subject) is { CurrentMood: FaceMood.Happy, Smile: > 0.5f },
                ReadySeconds, ok => Assert.IsTrue(ok, "Did not reach PreRaceFace Happy shot"));
            var preHappySubject = dir.Subject;
            float waitEnd = Time.time + 0.35f;
            while (Time.time < waitEnd && dir.Subject == preHappySubject) yield return null;
            AssertCloseupFraming("pre_happy", preHappySubject);
            Assert.IsTrue(CaptureCam(Path.Combine(outDir, "face_pre_happy.png"), 960, 540), "Failed to capture face_pre_happy.png");
            Debug.Log($"[FaceCloseupVerify] pre_happy: {preHappySubject.name} mood={FaceOf(preHappySubject).CurrentMood} smile={FaceOf(preHappySubject).Smile:0.00} brow={FaceOf(preHappySubject).Brow:0.00} mouth={FaceOf(preHappySubject).MouthOpen:0.00}");
            Assert.Greater(FaceOf(preHappySubject).Smile, 0.5f, "pre_happy smile dropped before capture");

            // 2. Pre-race Sad close-up (distinct athlete)
            yield return WaitUntilOrFalse(
                () => hud.Board.BoardState == BoardPhase.Ready &&
                      dir.Current == BroadcastDirector.Shot.PreRaceFace &&
                      dir.Subject != null &&
                      dir.Subject != preHappySubject &&
                      FaceOf(dir.Subject) is { CurrentMood: FaceMood.Sad, Smile: < -0.5f },
                ReadySeconds, ok => Assert.IsTrue(ok, "Did not reach PreRaceFace Sad shot"));
            var preSadSubject = dir.Subject;
            waitEnd = Time.time + 0.35f;
            while (Time.time < waitEnd && dir.Subject == preSadSubject) yield return null;
            AssertCloseupFraming("pre_sad", preSadSubject);
            Assert.IsTrue(CaptureCam(Path.Combine(outDir, "face_pre_sad.png"), 960, 540), "Failed to capture face_pre_sad.png");
            Debug.Log($"[FaceCloseupVerify] pre_sad: {preSadSubject.name} mood={FaceOf(preSadSubject).CurrentMood} smile={FaceOf(preSadSubject).Smile:0.00} brow={FaceOf(preSadSubject).Brow:0.00} mouth={FaceOf(preSadSubject).MouthOpen:0.00}");
            Assert.Less(FaceOf(preSadSubject).Smile, -0.5f, "pre_sad smile rose before capture");

            // Wait for Live, speed up slightly, then wait for Result at 1x speed
            yield return WaitUntilOrFalse(() => hud.Board.BoardState == BoardPhase.Live, ReadySeconds, ok => Assert.IsTrue(ok, "Event_TugOfWar never went Live"));
            GameSettings.SimSpeed = 2f;
            yield return WaitUntilOrFalse(() => hud.Board.BoardState == BoardPhase.Result, 110f, ok => Assert.IsTrue(ok, "Event_TugOfWar never reached Result"));
            GameSettings.SimSpeed = 1f;

            // 3. Post-race Winner Celebrate/Happy close-up
            yield return WaitUntilOrFalse(
                () => hud.Board.BoardState == BoardPhase.Result &&
                      dir.Current == BroadcastDirector.Shot.Winner &&
                      dir.Subject != null &&
                      FaceOf(dir.Subject) is { CurrentMood: FaceMood.Celebrate, Smile: > 0.7f },
                15f, ok => Assert.IsTrue(ok, "Did not reach Post-Race Winner Celebrate shot"));
            var postWinnerSubject = dir.Subject;
            waitEnd = Time.time + 0.45f;
            while (Time.time < waitEnd && dir.Subject == postWinnerSubject) yield return null;
            AssertCloseupFraming("post_happy", postWinnerSubject);
            Assert.IsTrue(CaptureCam(Path.Combine(outDir, "face_post_happy.png"), 960, 540), "Failed to capture face_post_happy.png");
            Debug.Log($"[FaceCloseupVerify] post_happy: {postWinnerSubject.name} mood={FaceOf(postWinnerSubject).CurrentMood} smile={FaceOf(postWinnerSubject).Smile:0.00} brow={FaceOf(postWinnerSubject).Brow:0.00} mouth={FaceOf(postWinnerSubject).MouthOpen:0.00}");
            Assert.Greater(FaceOf(postWinnerSubject).Smile, 0.7f, "post_happy smile dropped before capture");

            // 4. Post-race Loser Sad close-up (distinct athlete)
            yield return WaitUntilOrFalse(
                () => hud.Board.BoardState == BoardPhase.Result &&
                      dir.Current == BroadcastDirector.Shot.Loser &&
                      dir.Subject != null &&
                      dir.Subject != postWinnerSubject &&
                      FaceOf(dir.Subject) is { CurrentMood: FaceMood.Sad, Smile: < -0.5f },
                15f, ok => Assert.IsTrue(ok, "Did not reach Post-Race Loser Sad shot"));
            var postLoserSubject = dir.Subject;
            waitEnd = Time.time + 0.45f;
            while (Time.time < waitEnd && dir.Subject == postLoserSubject) yield return null;
            AssertCloseupFraming("post_sad", postLoserSubject);
            Assert.IsTrue(CaptureCam(Path.Combine(outDir, "face_post_sad.png"), 960, 540), "Failed to capture face_post_sad.png");
            Debug.Log($"[FaceCloseupVerify] post_sad: {postLoserSubject.name} mood={FaceOf(postLoserSubject).CurrentMood} smile={FaceOf(postLoserSubject).Smile:0.00} brow={FaceOf(postLoserSubject).Brow:0.00} mouth={FaceOf(postLoserSubject).MouthOpen:0.00} errs={_evErrors.Count}");
            Assert.Less(FaceOf(postLoserSubject).Smile, -0.5f, "post_sad smile rose before capture");

            Assert.AreEqual(0, _evErrors.Count, $"VerifyPreAndPostRaceFaceCloseups errors: {string.Join(" | ", _evErrors.Take(5))}");
        }

        [UnityTest, Timeout(240000)]
        public IEnumerator CaptureFacialShowcaseGifs()
        {
            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "docs", "facial_expressions_showcase", "media"));
            Directory.CreateDirectory(outDir);
            _evWarnings.Clear();
            _evErrors.Clear();
            GameSettings.SimSpeed = 1f;
            MeetLineup.Set(new[] { "kim", "matt", "zombie", "grandma", "tong", "kim", "matt", "kim" }, 16);
            MeetLineup.Load("Event_TugOfWar");

            BroadcastHud hud = null;
            BroadcastDirector dir = null;
            yield return WaitUntilOrFalse(
                () =>
                {
                    if (SceneManager.GetActiveScene().name != "Event_TugOfWar" || MeetLineup.Loading) return false;
                    hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                    dir = UnityEngine.Object.FindAnyObjectByType<BroadcastDirector>();
                    return hud != null && hud.Board != null && dir != null;
                },
                LoadSeconds, ok => Assert.IsTrue(ok, "Event_TugOfWar failed to load"));

            static FaceExpressionController FaceOf(PolicyRunner r) =>
                r == null ? null : (r.GetComponent<FaceExpressionController>() ?? r.GetComponentInChildren<FaceExpressionController>(true));
            static BoneBinder BinderOf(PolicyRunner r) =>
                r == null ? null : r.GetComponentInChildren<BoneBinder>(true);
            static void AssertCenteredHero(string label, PolicyRunner r)
            {
                var cam = Camera.main;
                Assert.NotNull(cam, $"{label}: Camera.main missing");
                var binder = BinderOf(r);
                var head = binder != null && binder.HeadTransform != null ? binder.HeadTransform : FaceExpressionController.FindHead(r.transform);
                Assert.NotNull(head, $"{label}: head transform missing on {r.name}");
                float dist = Vector3.Distance(cam.transform.position, head.position);
                Assert.That(dist, Is.InRange(0.55f, 1.65f), $"{label}: camera distance {dist:0.00} m out of range");
                var vp = cam.WorldToViewportPoint(head.position + Vector3.up * 0.06f);
                Assert.Greater(vp.z, 0.2f, $"{label}: head behind camera");
                Assert.That(vp.x, Is.InRange(0.28f, 0.72f), $"{label}: head off-center X ({vp.x:0.00})");
                Assert.That(vp.y, Is.InRange(0.25f, 0.78f), $"{label}: head off-center Y ({vp.y:0.00})");
            }

            string JsonEntry(string tag, PolicyRunner r)
            {
                var fc = FaceOf(r);
                string body = Odds.BodyOf(r);
                string pretty = body.Length > 0 ? char.ToUpperInvariant(body[0]) + body.Substring(1).ToLowerInvariant() : "Athlete";
                return $"    \"{tag}\": {{\"body\": \"{Esc(body)}\", \"name\": \"{Esc(pretty)}\", \"lane\": \"{Esc(r.name)}\", " +
                       $"\"mood\": \"{fc.CurrentMood}\", \"smile\": {fc.Smile:0.00}, \"brow\": {fc.Brow:0.00}, \"mouth\": {fc.MouthOpen:0.00}, \"eyeOpen\": {fc.EyeOpen:0.00}}}";
            }

            var entries = new List<string>();

            IEnumerator CaptureSequence(string tag, BoardPhase wantPhase, PolicyRunner subj, float stepS)
            {
                // 1-frame settle so CM_Winner snaps cleanly
                yield return null;
                for (int f = 0; f < 10; f++)
                {
                    CaptureCam(Path.Combine(outDir, $"live_{tag}_f{f:00}.png"), 560, 315);
                    if (f == 5)
                    {
                        AssertCenteredHero(tag, subj);
                        CaptureCam(Path.Combine(outDir, $"live_{tag}_hero.png"), 960, 540);
                    }
                    if (f < 9)
                    {
                        float nextT = Time.time + stepS;
                        while (Time.time < nextT && hud.Board.BoardState == wantPhase && dir.Subject == subj)
                            yield return null;
                    }
                }
                entries.Add(JsonEntry(tag, subj));
                Debug.Log($"[FacialShowcase] {tag}: {subj.name} mood={FaceOf(subj).CurrentMood} smile={FaceOf(subj).Smile:0.00} brow={FaceOf(subj).Brow:0.00} mouth={FaceOf(subj).MouthOpen:0.00}");
            }

            // 1. Pre-race Happy
            yield return WaitUntilOrFalse(
                () => hud.Board.BoardState == BoardPhase.Ready &&
                      dir.Current == BroadcastDirector.Shot.PreRaceFace &&
                      dir.Subject != null &&
                      FaceOf(dir.Subject) is { CurrentMood: FaceMood.Happy, Smile: > 0.5f },
                ReadySeconds, ok => Assert.IsTrue(ok, "Did not reach PreRaceFace Happy"));
            var preHappySubj = dir.Subject;
            yield return CaptureSequence("pre_happy", BoardPhase.Ready, preHappySubj, 0.065f);

            // 2. Pre-race Sad
            yield return WaitUntilOrFalse(
                () => hud.Board.BoardState == BoardPhase.Ready &&
                      dir.Current == BroadcastDirector.Shot.PreRaceFace &&
                      dir.Subject != null &&
                      dir.Subject != preHappySubj &&
                      FaceOf(dir.Subject) is { CurrentMood: FaceMood.Sad, Smile: < -0.5f },
                ReadySeconds, ok => Assert.IsTrue(ok, "Did not reach PreRaceFace Sad"));
            var preSadSubj = dir.Subject;
            yield return CaptureSequence("pre_sad", BoardPhase.Ready, preSadSubj, 0.065f);

            // Wait for Tug-of-War to finish
            yield return WaitUntilOrFalse(() => hud.Board.BoardState == BoardPhase.Live, ReadySeconds, ok => Assert.IsTrue(ok, "Never went Live"));
            GameSettings.SimSpeed = 2f;
            yield return WaitUntilOrFalse(() => hud.Board.BoardState == BoardPhase.Result, 110f, ok => Assert.IsTrue(ok, "Never reached Result"));
            GameSettings.SimSpeed = 1f;

            string tugMark = "", tugBlue = "", tugRed = "";
            float tugTime = 0f;
            var tev = UnityEngine.Object.FindAnyObjectByType<TugOfWarEvent>();
            if (tev != null)
            {
                tugBlue = tev.BlueRosterText;
                tugRed = tev.RedRosterText;
                tugTime = tev.LiveTime;
                hud.Board.TryWinningMark(out _, out _, out tugMark);
            }

            // 3. Post-race Winner Celebrate
            yield return WaitUntilOrFalse(
                () => hud.Board.BoardState == BoardPhase.Result &&
                      dir.Current == BroadcastDirector.Shot.Winner &&
                      dir.Subject != null &&
                      FaceOf(dir.Subject) is { CurrentMood: FaceMood.Celebrate, Smile: > 0.7f },
                15f, ok => Assert.IsTrue(ok, "Did not reach Post-Race Winner Celebrate"));
            var postWinSubj = dir.Subject;
            yield return CaptureSequence("post_happy", BoardPhase.Result, postWinSubj, 0.14f);

            // 4. Post-race Loser Sad
            yield return WaitUntilOrFalse(
                () => hud.Board.BoardState == BoardPhase.Result &&
                      dir.Current == BroadcastDirector.Shot.Loser &&
                      dir.Subject != null &&
                      dir.Subject != postWinSubj &&
                      FaceOf(dir.Subject) is { CurrentMood: FaceMood.Sad, Smile: < -0.5f },
                15f, ok => Assert.IsTrue(ok, "Did not reach Post-Race Loser Sad"));
            var postLoseSubj = dir.Subject;
            yield return CaptureSequence("post_sad", BoardPhase.Result, postLoseSubj, 0.14f);

            string statsJson = "{\n"
                + $"  \"tugMark\": \"{Esc(tugMark)}\",\n"
                + $"  \"tugBlue\": \"{Esc(tugBlue)}\",\n"
                + $"  \"tugRed\": \"{Esc(tugRed)}\",\n"
                + $"  \"tugTimeS\": {tugTime:0.00},\n"
                + "  \"shots\": {\n"
                + string.Join(",\n", entries) + "\n"
                + "  }\n}\n";
            File.WriteAllText(Path.Combine(outDir, "face_showcase_stats.json"), statsJson);
            Debug.Log($"[FacialShowcase] COMPLETE -> {outDir} (errs={_evErrors.Count})");
            Assert.AreEqual(0, _evErrors.Count, $"CaptureFacialShowcaseGifs errors: {string.Join(" | ", _evErrors.Take(5))}");
        }

        [UnityTest, Timeout(420000)]
        public IEnumerator VerifyAllAgentsUseAllExpressionsAcrossEvents()
        {
            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "docs", "facial_expressions_showcase", "media"));
            Directory.CreateDirectory(outDir);
            _evWarnings.Clear();
            _evErrors.Clear();

            string[] activeBodies = { "MATT", "ZOMBIE", "GRANDMA", "KIM", "TONG" };
            var allMoods = new[] { FaceMood.Neutral, FaceMood.Happy, FaceMood.Celebrate, FaceMood.Sad, FaceMood.Angry, FaceMood.Hurt };
            var bodyMoodCounts = activeBodies.ToDictionary(b => b, _ => new int[6]);
            var bodyPeakWeights = activeBodies.ToDictionary(b => b, _ => new float[6]); // smile, frown, jaw, browDown, browUp, blink
            var bodyHasShapes = activeBodies.ToDictionary(b => b, _ => false);
            var eventMoodCounts = new Dictionary<string, int[]>();

            bool AllBodiesHaveAllMoods()
            {
                foreach (var b in activeBodies)
                    for (int m = 0; m < 6; m++)
                        if (bodyMoodCounts[b][m] <= 0) return false;
                return true;
            }

            // Sample real heats across 4 distinct events (plus up to 2 extra Tug heats if RNG kept one body off winning team)
            var schedule = new List<(string scene, int num, string label)>
            {
                ("Event_HourglassChokepoint", 5, "Hourglass"),
                ("Event_SumoRingOut", 12, "Sumo"),
                ("Event_SeesawBridge", 10, "Seesaw"),
                ("Event_TugOfWar", 16, "Tug #1"),
                ("Event_TugOfWar", 16, "Tug #2"),
            };

            int extraTug = 0;
            int heatIdx = 0;
            while (heatIdx < schedule.Count || (extraTug < 2 && !AllBodiesHaveAllMoods()))
            {
                (string scene, int num, string label) spec;
                if (heatIdx < schedule.Count) spec = schedule[heatIdx++];
                else { extraTug++; spec = ("Event_TugOfWar", 16, $"Tug #{2 + extraTug}"); }

                if (!eventMoodCounts.ContainsKey(spec.label)) eventMoodCounts[spec.label] = new int[6];

                GameSettings.SimSpeed = 2f;
                // Rotate roster slots slightly so all 5 characters experience different lanes & teams
                string[] lineup = extraTug switch
                {
                    1 => new[] { "tong", "zombie", "grandma", "kim", "matt", "tong", "zombie", "grandma" },
                    2 => new[] { "zombie", "tong", "matt", "grandma", "kim", "zombie", "tong", "matt" },
                    _ => new[] { "matt", "zombie", "grandma", "kim", "tong", "kim", "matt", "zombie" },
                };
                MeetLineup.Set(lineup, spec.num);
                MeetLineup.Load(spec.scene);

                BroadcastHud hud = null;
                yield return WaitUntilOrFalse(
                    () =>
                    {
                        if (SceneManager.GetActiveScene().name != spec.scene || MeetLineup.Loading) return false;
                        hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                        return hud != null && hud.Board != null;
                    },
                    LoadSeconds, ok => Assert.IsTrue(ok, $"{spec.scene} failed to load"));

                var runners = new List<(PolicyRunner r, FaceExpressionController fc, string body, int[] lastCounts)>();
                float waitRunners = Time.realtimeSinceStartup + 20f;
                while (Time.realtimeSinceStartup < waitRunners && runners.Count == 0)
                {
                    foreach (var r in UnityEngine.Object.FindObjectsByType<PolicyRunner>())
                    {
                        if (r == null || !r.isActiveAndEnabled || !r.gameObject.activeInHierarchy) continue;
                        var fc = r.GetComponent<FaceExpressionController>() ?? r.GetComponentInChildren<FaceExpressionController>(true);
                        if (fc == null) continue;
                        string body = Odds.BodyOf(r);
                        if (!bodyMoodCounts.ContainsKey(body)) continue;
                        if (fc.HasBlendShapes) bodyHasShapes[body] = true;
                        fc.ResetMoodCounts();
                        runners.Add((r, fc, body, new int[6]));
                    }
                    if (runners.Count == 0) yield return null;
                }
                Assert.Greater(runners.Count, 0, $"{spec.scene}: no FaceExpressionController found");

                void PollFaces()
                {
                    for (int i = 0; i < runners.Count; i++)
                    {
                        var item = runners[i];
                        if (item.fc == null) continue;
                        if (item.fc.HasBlendShapes) bodyHasShapes[item.body] = true;
                        for (int m = 0; m < 6; m++)
                        {
                            int cur = item.fc.GetMoodCount((FaceMood)m);
                            int delta = cur - item.lastCounts[m];
                            if (delta > 0)
                            {
                                bodyMoodCounts[item.body][m] += delta;
                                eventMoodCounts[spec.label][m] += delta;
                                item.lastCounts[m] = cur;
                            }
                        }
                        var aw = item.fc.AppliedWeights;
                        var pk = bodyPeakWeights[item.body];
                        if (aw.smile > pk[0]) pk[0] = aw.smile;
                        if (aw.frown > pk[1]) pk[1] = aw.frown;
                        if (aw.jaw > pk[2]) pk[2] = aw.jaw;
                        if (aw.browDown > pk[3]) pk[3] = aw.browDown;
                        if (aw.browUp > pk[4]) pk[4] = aw.browUp;
                        if (aw.blink > pk[5]) pk[5] = aw.blink;
                    }
                }

                // Poll through Ready -> Live -> Result (~2s into Result for post-race moods)
                float heatDeadline = Time.realtimeSinceStartup + 95f;
                float resultSeenAt = -1f;
                while (Time.realtimeSinceStartup < heatDeadline)
                {
                    PollFaces();
                    if (hud.Board.BoardState == BoardPhase.Result)
                    {
                        if (resultSeenAt < 0f) resultSeenAt = Time.realtimeSinceStartup;
                        else if (Time.realtimeSinceStartup - resultSeenAt >= 1.5f) break;
                    }
                    yield return null;
                }
                PollFaces();
                Debug.Log($"[ExprAudit] {spec.label} ({spec.scene}) done: totalMoodEvents={eventMoodCounts[spec.label].Sum()}");
            }

            // Build & write expression_audit_report.json
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine($"  \"heatsRun\": {eventMoodCounts.Count},");
            sb.AppendLine($"  \"errors\": {_evErrors.Count},");
            sb.AppendLine("  \"moods\": [\"Neutral\", \"Happy\", \"Celebrate\", \"Sad\", \"Angry\", \"Hurt\"],");
            sb.AppendLine("  \"athletes\": {");
            for (int i = 0; i < activeBodies.Length; i++)
            {
                string b = activeBodies[i];
                var mc = bodyMoodCounts[b];
                var pk = bodyPeakWeights[b];
                sb.Append($"    \"{b}\": {{\"hasBlendShapes\": {Bool(bodyHasShapes[b])}, ");
                sb.Append($"\"counts\": {{\"Neutral\": {mc[0]}, \"Happy\": {mc[1]}, \"Celebrate\": {mc[2]}, \"Sad\": {mc[3]}, \"Angry\": {mc[4]}, \"Hurt\": {mc[5]}}}, ");
                sb.Append($"\"peaks\": {{\"smile\": {pk[0]:0.0}, \"frown\": {pk[1]:0.0}, \"jaw\": {pk[2]:0.0}, \"browDown\": {pk[3]:0.0}, \"browUp\": {pk[4]:0.0}, \"blink\": {pk[5]:0.0}}}}}");
                sb.AppendLine(i + 1 < activeBodies.Length ? "," : "");
                Debug.Log($"[ExprAudit] {b}: N={mc[0]} H={mc[1]} C={mc[2]} S={mc[3]} A={mc[4]} U={mc[5]} | shapes={bodyHasShapes[b]} | peak(sm={pk[0]:0},fr={pk[1]:0},jw={pk[2]:0},bd={pk[3]:0},bu={pk[4]:0},bl={pk[5]:0})");
            }
            sb.AppendLine("  },");
            sb.AppendLine("  \"events\": {");
            var evKeys = eventMoodCounts.Keys.ToList();
            for (int i = 0; i < evKeys.Count; i++)
            {
                string k = evKeys[i];
                var mc = eventMoodCounts[k];
                sb.Append($"    \"{Esc(k)}\": {{\"Neutral\": {mc[0]}, \"Happy\": {mc[1]}, \"Celebrate\": {mc[2]}, \"Sad\": {mc[3]}, \"Angry\": {mc[4]}, \"Hurt\": {mc[5]}}}");
                sb.AppendLine(i + 1 < evKeys.Count ? "," : "");
            }
            sb.AppendLine("  }");
            sb.AppendLine("}");
            string reportPath = Path.Combine(outDir, "expression_audit_report.json");
            File.WriteAllText(reportPath, sb.ToString());
            Debug.Log($"[ExprAudit] Wrote {reportPath}");

            Assert.AreEqual(0, _evErrors.Count, $"Console errors: {string.Join(" | ", _evErrors.Take(5))}");
            var missing = new List<string>();
            foreach (var b in activeBodies)
            {
                Assert.IsTrue(bodyHasShapes[b], $"{b}: missing 3D blendshapes in live event");
                var pk = bodyPeakWeights[b];
                Assert.Greater(pk[0], 0f, $"{b}: smile weight stayed 0");
                Assert.Greater(pk[1], 0f, $"{b}: frown weight stayed 0");
                Assert.Greater(pk[2], 0f, $"{b}: jaw weight stayed 0");
                Assert.Greater(pk[3], 0f, $"{b}: browDown weight stayed 0");
                Assert.Greater(pk[4], 0f, $"{b}: browUp weight stayed 0");
                for (int m = 0; m < 6; m++)
                    if (bodyMoodCounts[b][m] <= 0)
                        missing.Add($"{b}:{allMoods[m]}");
            }
            Assert.IsEmpty(missing, $"Missing natural live expression triggers: {string.Join(", ", missing)}");
        }

        [UnityTest, Timeout(240000)]
        public IEnumerator VerifyVictoryDancePlaysOnWinner()
        {
            _evWarnings.Clear();
            _evErrors.Clear();
            GameSettings.SimSpeed = 2f;
            MeetLineup.Set(new[] { "kim", "matt", "zombie", "grandma", "tong", "kim", "matt", "kim" }, 16);
            MeetLineup.Load("Event_TugOfWar");

            BroadcastHud hud = null;
            yield return WaitUntilOrFalse(
                () =>
                {
                    if (SceneManager.GetActiveScene().name != "Event_TugOfWar" || MeetLineup.Loading) return false;
                    hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                    return hud != null && hud.Board != null;
                },
                LoadSeconds, ok => Assert.IsTrue(ok, "Event_TugOfWar failed to load"));

            yield return WaitUntilOrFalse(() => hud.Board.BoardState == BoardPhase.Live, ReadySeconds, ok => Assert.IsTrue(ok, "Never went Live"));
            yield return WaitUntilOrFalse(() => hud.Board.BoardState == BoardPhase.Result, 110f, ok => Assert.IsTrue(ok, "Never reached Result"));
            GameSettings.SimSpeed = 1f;

            // Find winner (place == 1) and loser (place >= 5)
            var rows = hud.Board.Rows.ToList();
            var winRunner = rows.FirstOrDefault(r => r.place == 1).runner;
            var loseRunner = rows.FirstOrDefault(r => r.place >= 5).runner;
            Assert.NotNull(winRunner, "Missing winner runner");
            Assert.NotNull(loseRunner, "Missing loser runner");

            var winDance = winRunner.GetComponent<VictoryDanceController>();
            var loseDance = loseRunner.GetComponent<VictoryDanceController>();
            Assert.NotNull(winDance, "Missing VictoryDanceController on winner");
            Assert.NotNull(loseDance, "Missing VictoryDanceController on loser");

            // Allow blend-in + verify bones visibly animate over ~0.6 s
            Transform winArm = winRunner.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "LeftArm");
            float end1 = Time.time + 0.35f;
            while (Time.time < end1 && hud.Board.BoardState == BoardPhase.Result) yield return null;
            Assert.IsTrue(winDance.IsDancing, "Winner should be dancing during Result");
            Assert.AreEqual("victory_groove", winDance.ActiveClipName, "Expected victory_groove clip");
            Assert.GreaterOrEqual(winDance.AppliedBoneCount, 12, "Expected >= 12 bones driven by VictoryDanceController");
            Assert.IsFalse(loseDance.IsDancing, "Loser must NOT dance");

            var fc = winRunner.GetComponent<FaceExpressionController>() ?? winRunner.GetComponentInChildren<FaceExpressionController>(true);
            Assert.NotNull(fc);
            Assert.AreEqual(FaceMood.Celebrate, fc.CurrentMood, "Dancing winner should keep Celebrate expression");

            Quaternion armRotA = winArm != null ? winArm.rotation : Quaternion.identity;
            float end2 = Time.time + 0.55f;
            while (Time.time < end2 && hud.Board.BoardState == BoardPhase.Result) yield return null;
            Quaternion armRotB = winArm != null ? winArm.rotation : Quaternion.identity;
            float armDeltaDeg = Quaternion.Angle(armRotA, armRotB);
            Debug.Log($"[VictoryDanceVerify] OK: winner={winRunner.name} clip={winDance.ActiveClipName} bones={winDance.AppliedBoneCount} blend={winDance.Blend01:0.00} armDelta={armDeltaDeg:0.0} deg mood={fc.CurrentMood} errs={_evErrors.Count}");
            if (winArm != null) Assert.Greater(armDeltaDeg, 5f, $"Winner LeftArm should visibly pump while dancing (delta={armDeltaDeg:0.0} deg)");
            Assert.AreEqual(0, _evErrors.Count, $"VerifyVictoryDancePlaysOnWinner errors: {string.Join(" | ", _evErrors.Take(5))}");
        }

        static IEnumerator CaptureWithUiOverlay(string fullPath, UIDocument uiDoc, bool includeCamera = true, int w = 1280, int h = 720)
        {
            var cam = includeCamera ? (Camera.main != null ? Camera.main : UnityEngine.Object.FindAnyObjectByType<Camera>()) : null;
            var ps = uiDoc != null ? uiDoc.panelSettings : null;
            if (ps == null && cam == null) yield break;

            RenderTexture camRt = null, uiRt = null;
            RenderTexture prevCamTarget = cam != null ? cam.targetTexture : null;
            RenderTexture prevUiTarget = ps != null ? ps.targetTexture : null;
            bool prevClearColor = ps != null && ps.clearColor;
            Color prevClearVal = ps != null ? ps.colorClearValue : Color.clear;
            var prevActive = RenderTexture.active;
            Texture2D camTex = null, uiTex = null, outTex = null;

            try
            {
                if (ps != null)
                {
                    uiRt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
                    ps.targetTexture = uiRt;
                    ps.clearColor = true;
                    ps.colorClearValue = includeCamera ? new Color(0f, 0f, 0f, 0f) : new Color(0.047f, 0.07f, 0.125f, 1f);
                    // Wait 2 frames so UI Toolkit lays out & repaints at target RT size
                    yield return null;
                    yield return null;
                }

                if (cam != null)
                {
                    camRt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
                    cam.targetTexture = camRt;
                    cam.Render();
                    RenderTexture.active = camRt;
                    camTex = new Texture2D(w, h, TextureFormat.RGBA32, false);
                    camTex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    camTex.Apply();
                }

                if (uiRt != null)
                {
                    RenderTexture.active = uiRt;
                    uiTex = new Texture2D(w, h, TextureFormat.RGBA32, false);
                    uiTex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    uiTex.Apply();
                }

                outTex = new Texture2D(w, h, TextureFormat.RGB24, false);
                if (camTex != null && uiTex != null)
                {
                    var cp = camTex.GetPixels32();
                    var up = uiTex.GetPixels32();
                    var op = new Color32[cp.Length];
                    for (int i = 0; i < cp.Length; i++)
                    {
                        float a = up[i].a / 255f;
                        float inv = 1f - a;
                        op[i] = new Color32(
                            (byte)Mathf.Clamp(Mathf.RoundToInt(up[i].r * a + cp[i].r * inv), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(up[i].g * a + cp[i].g * inv), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(up[i].b * a + cp[i].b * inv), 0, 255),
                            255);
                    }
                    outTex.SetPixels32(op);
                    outTex.Apply();
                }
                else if (uiTex != null)
                {
                    outTex.SetPixels32(uiTex.GetPixels32());
                    outTex.Apply();
                }
                else if (camTex != null)
                {
                    outTex.SetPixels32(camTex.GetPixels32());
                    outTex.Apply();
                }

                File.WriteAllBytes(fullPath, outTex.EncodeToPNG());
            }
            finally
            {
                if (cam != null) cam.targetTexture = prevCamTarget;
                if (ps != null)
                {
                    ps.targetTexture = prevUiTarget;
                    ps.clearColor = prevClearColor;
                    ps.colorClearValue = prevClearVal;
                }
                RenderTexture.active = prevActive;
                if (camRt != null) { camRt.Release(); UnityEngine.Object.DestroyImmediate(camRt); }
                if (uiRt != null) { uiRt.Release(); UnityEngine.Object.DestroyImmediate(uiRt); }
                if (camTex != null) UnityEngine.Object.DestroyImmediate(camTex);
                if (uiTex != null) UnityEngine.Object.DestroyImmediate(uiTex);
                if (outTex != null) UnityEngine.Object.DestroyImmediate(outTex);
            }
        }

        [UnityTest, Timeout(240000)]
        public IEnumerator CaptureUiBeforeMedia()
        {
            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "docs", "ui_redesign_showcase", "media"));
            Directory.CreateDirectory(outDir);
            _evWarnings.Clear();
            _evErrors.Clear();

            // 1. Before MainMenu
            yield return LoadMenu();
            yield return null;
            yield return null;
            var menuCtrl = UnityEngine.Object.FindAnyObjectByType<MainMenuController>();
            Assert.NotNull(menuCtrl, "MainMenuController missing");
            yield return CaptureWithUiOverlay(Path.Combine(outDir, "before_mainmenu.png"), menuCtrl.GetComponent<UIDocument>(), includeCamera: false, 1280, 720);

            // 2. Before Tug-of-War HUD (Live + Close-up)
            GameSettings.SimSpeed = 1f;
            MeetLineup.Set(new[] { "kim", "matt", "zombie", "grandma", "tong", "kim", "matt", "kim" }, 16);
            MeetLineup.Load("Event_TugOfWar");

            BroadcastHud hud = null;
            yield return WaitUntilOrFalse(
                () =>
                {
                    if (SceneManager.GetActiveScene().name != "Event_TugOfWar" || MeetLineup.Loading) return false;
                    hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                    return hud != null && hud.Board != null;
                },
                LoadSeconds, ok => Assert.IsTrue(ok, "Event_TugOfWar failed to load"));

            var director = UnityEngine.Object.FindAnyObjectByType<BroadcastDirector>();
            var hudDoc = hud.GetComponent<UIDocument>();

            // Capture PreRaceFace close-up if available during Ready
            bool gotCloseup = false;
            float readyDeadline = Time.realtimeSinceStartup + 25f;
            while (hud.Board.BoardState == BoardPhase.Ready && Time.realtimeSinceStartup < readyDeadline)
            {
                if (director != null && director.Current == BroadcastDirector.Shot.PreRaceFace)
                {
                    float settle = Time.unscaledTime + 0.35f;
                    while (Time.unscaledTime < settle) yield return null;
                    yield return CaptureWithUiOverlay(Path.Combine(outDir, "before_hud_closeup.png"), hudDoc, includeCamera: true, 1280, 720);
                    gotCloseup = true;
                    Debug.Log($"[UiBefore] captured PreRaceFace close-up (shot={director.Current})");
                    break;
                }
                yield return null;
            }

            yield return WaitUntilOrFalse(() => hud.Board.BoardState == BoardPhase.Live, ReadySeconds, ok => Assert.IsTrue(ok, "Event_TugOfWar did not reach Live"));
            float liveWait = Time.time + 2.2f;
            while (Time.time < liveWait && hud.Board.BoardState == BoardPhase.Live) yield return null;
            yield return CaptureWithUiOverlay(Path.Combine(outDir, "before_hud_tug.png"), hudDoc, includeCamera: true, 1280, 720);
            Debug.Log($"[UiBefore] captured live tug HUD (shot={(director != null ? director.Current.ToString() : "none")})");

            if (!gotCloseup)
            {
                GameSettings.SimSpeed = 2f;
                yield return WaitUntilOrFalse(() => hud.Board.BoardState == BoardPhase.Result, 90f, ok => Assert.IsTrue(ok, "Event_TugOfWar did not reach Result"));
                GameSettings.SimSpeed = 1f;
                float resWait = Time.unscaledTime + 0.8f;
                while (Time.unscaledTime < resWait) yield return null;
                yield return CaptureWithUiOverlay(Path.Combine(outDir, "before_hud_closeup.png"), hudDoc, includeCamera: true, 1280, 720);
                Debug.Log($"[UiBefore] captured Result close-up fallback (shot={(director != null ? director.Current.ToString() : "none")})");
            }

            foreach (var f in new[] { "before_mainmenu.png", "before_hud_tug.png", "before_hud_closeup.png" })
                Assert.IsTrue(File.Exists(Path.Combine(outDir, f)), $"Missing {f}");
            Debug.Log($"[UiBefore] OK -> {outDir} (errs={_evErrors.Count})");
        }

        [UnityTest, Timeout(360000)]
        public IEnumerator CaptureUiAfterMedia()
        {
            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "docs", "ui_redesign_showcase", "media"));
            Directory.CreateDirectory(outDir);
            _evWarnings.Clear();
            _evErrors.Clear();

            // 1. After MainMenu
            yield return LoadMenu();
            yield return null;
            yield return null;
            var menuCtrl = UnityEngine.Object.FindAnyObjectByType<MainMenuController>();
            Assert.NotNull(menuCtrl, "MainMenuController missing");
            yield return CaptureWithUiOverlay(Path.Combine(outDir, "after_mainmenu.png"), menuCtrl.GetComponent<UIDocument>(), includeCamera: false, 1280, 720);

            // 2. After Tug-of-War HUD (PreRaceFace close-up + Live Tug bar + Victory Dance)
            GameSettings.SimSpeed = 1f;
            MeetLineup.Set(new[] { "kim", "matt", "zombie", "grandma", "tong", "kim", "matt", "kim" }, 16);
            MeetLineup.Load("Event_TugOfWar");

            BroadcastHud hud = null;
            yield return WaitUntilOrFalse(
                () =>
                {
                    if (SceneManager.GetActiveScene().name != "Event_TugOfWar" || MeetLineup.Loading) return false;
                    hud = UnityEngine.Object.FindAnyObjectByType<BroadcastHud>();
                    return hud != null && hud.Board != null;
                },
                LoadSeconds, ok => Assert.IsTrue(ok, "Event_TugOfWar failed to load"));

            var director = UnityEngine.Object.FindAnyObjectByType<BroadcastDirector>();
            var hudDoc = hud.GetComponent<UIDocument>();

            bool gotCloseup = false;
            float readyDeadline = Time.realtimeSinceStartup + 25f;
            while (hud.Board.BoardState == BoardPhase.Ready && Time.realtimeSinceStartup < readyDeadline)
            {
                if (director != null && director.Current == BroadcastDirector.Shot.PreRaceFace)
                {
                    for (int f = 0; f < 12; f++)
                    {
                        yield return CaptureWithUiOverlay(Path.Combine(outDir, $"after_closeup_f{f:00}.png"), hudDoc, includeCamera: true, 640, 360);
                        if (f == 5)
                        {
                            yield return CaptureWithUiOverlay(Path.Combine(outDir, "after_hud_closeup.png"), hudDoc, includeCamera: true, 1280, 720);
                            gotCloseup = true;
                        }
                        float nextT = Time.unscaledTime + 0.14f;
                        while (Time.unscaledTime < nextT && hud.Board.BoardState == BoardPhase.Ready) yield return null;
                    }
                    Debug.Log($"[UiAfter] captured PreRaceFace close-up sequence (gotHero={gotCloseup})");
                    break;
                }
                yield return null;
            }

            yield return WaitUntilOrFalse(() => hud.Board.BoardState == BoardPhase.Live, ReadySeconds, ok => Assert.IsTrue(ok, "Event_TugOfWar did not reach Live"));
            float liveStart = Time.time;
            while (Time.time - liveStart < 1.2f && hud.Board.BoardState == BoardPhase.Live) yield return null;

            for (int f = 0; f < 12; f++)
            {
                yield return CaptureWithUiOverlay(Path.Combine(outDir, $"after_tug_hud_f{f:00}.png"), hudDoc, includeCamera: true, 640, 360);
                if (f == 5)
                    yield return CaptureWithUiOverlay(Path.Combine(outDir, "after_hud_tug.png"), hudDoc, includeCamera: true, 1280, 720);
                float nextT = Time.time + 0.22f;
                while (Time.time < nextT && hud.Board.BoardState == BoardPhase.Live) yield return null;
            }
            Debug.Log("[UiAfter] captured live tug HUD hero + 12 frames");

            // Wait for Result to capture Victory Dance + fallback close-up if Ready skipped it
            GameSettings.SimSpeed = 2f;
            yield return WaitUntilOrFalse(() => hud.Board.BoardState == BoardPhase.Result, 110f, ok => Assert.IsTrue(ok, "Event_TugOfWar did not reach Result"));
            GameSettings.SimSpeed = 1f;

            float settle = Time.unscaledTime + 0.35f;
            while (Time.unscaledTime < settle) yield return null;
            for (int f = 0; f < 12; f++)
            {
                yield return CaptureWithUiOverlay(Path.Combine(outDir, $"after_dance_f{f:00}.png"), hudDoc, includeCamera: true, 640, 360);
                if (!gotCloseup && f == 4)
                {
                    yield return CaptureWithUiOverlay(Path.Combine(outDir, "after_hud_closeup.png"), hudDoc, includeCamera: true, 1280, 720);
                    gotCloseup = true;
                }
                if (!gotCloseup || !File.Exists(Path.Combine(outDir, "after_closeup_f00.png")))
                    File.Copy(Path.Combine(outDir, $"after_dance_f{f:00}.png"), Path.Combine(outDir, $"after_closeup_f{f:00}.png"), true);
                float nextT = Time.unscaledTime + 0.16f;
                while (Time.unscaledTime < nextT) yield return null;
            }
            Debug.Log($"[UiAfter] captured victory dance 12 frames (errs={_evErrors.Count})");

            foreach (var f in new[] { "after_mainmenu.png", "after_hud_tug.png", "after_hud_closeup.png" })
                Assert.IsTrue(File.Exists(Path.Combine(outDir, f)), $"Missing {f}");
            Assert.AreEqual(0, _evErrors.Count, $"CaptureUiAfterMedia errors: {string.Join(" | ", _evErrors.Take(5))}");
        }

        [UnityTest, Timeout(240000)]
        public IEnumerator VerifyPlatformDropAndStairClimbFinishers()
        {
            var scenes = new[] { ("Event_StairClimb", 17) };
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
