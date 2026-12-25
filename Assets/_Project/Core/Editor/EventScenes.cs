using System;
using System.IO;
using System.Linq;
using Mujoco;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace PoOlympic.Editor
{
    /// <summary>
    /// Phase D — authors the event scenes in-editor from the generated MJCFs. Anything the athlete can touch is a MuJoCo
    /// geom from Training/assets/*.xml; Unity-side art (stadium, dressing) is render-only.
    /// </summary>
    public static class EventScenes
    {
        public const string IronPedestalScene = "Assets/_Project/Scenes/Event_IronPedestal.unity";
        public const string DefaultRung0Brain = "matt_rung0.onnx";
        public const int AthleteLane = 3;
        public const string StadiumAsset = "Assets/_Project/Environments/Art/Stadium/Stadium.glb";

        public const string VenuesJson = "Assets/_Project/Data/Catalog/venues.json";

        /// <summary>(position, yaw°) of one competitor spot from venues.json (MuJoCo axes; written by build_venues.py).</summary>
        public static (Vector3 posMj, float yawDeg) VenueLane(int eventNum, int lane)
        {
            var root = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(VenuesJson));
            var l = root["events"][$"{eventNum:00}"]["lanes"][lane];
            var p = l["pos"];
            return (new Vector3((float)p[0], (float)p[1], (float)p[2]), (float)l["yaw_deg"]);
        }

        /// <summary>
        /// Render-only stadium (SourceArt/Stadium/stadium.blend → Stadium.glb, authored in MuJoCo axes). glTF→glTFast maps
        /// Blender (x, y, z) to Unity (−x, z, −y); a 180° yaw makes it (x, z, y) = the MuJoCo plug-in's mapping. It is then
        /// turned about the vertical by the lane's yaw (MuJoCo yaw ψ ≙ Unity Euler(0, −ψ, 0), so undoing ψ is Euler(0, +ψ, 0))
        /// and shifted so the competitor spot E##_L# lands on the MuJoCo origin: the athlete (default pose facing +x) then
        /// stands exactly on that spot facing the event direction. Spot height = surface under the athlete (pedestal top).
        /// extraYawDeg turns the athlete relative to the event direction (180 = facing away from the finish, event 9).
        /// </summary>
        public static GameObject PlaceStadium(Scene scene, int eventNum, int lane, float extraYawDeg = 0f)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(StadiumAsset) ?? throw new FileNotFoundException(StadiumAsset);
            var st = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            st.name = "Stadium";
            var (_, yaw) = VenueLane(eventNum, lane);
            yaw += extraYawDeg;
            st.transform.SetPositionAndRotation(Vector3.zero, Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(0f, 180f, 0f));
            var name = $"E{eventNum:00}_L{lane}";
            var anchor = Array.Find(st.GetComponentsInChildren<Transform>(true), t => t.name == name)
                         ?? throw new MissingReferenceException($"lane anchor {name} not in {StadiumAsset}");
            st.transform.position = -anchor.position;
            foreach (var c in st.GetComponentsInChildren<Component>(true))
                if (c is Collider || c is Rigidbody) throw new InvalidOperationException($"stadium must be render-only: {c.GetType().Name} on {c.name}");
            StadiumLook.Dress(st);
            return st;
        }

        public const string ZombieAsset = "Assets/_Project/Agents/Characters/Zombie.glb";
        public const string GrandmaAsset = "Assets/_Project/Agents/Characters/Grandma.glb";   // SourceArt/Grandma/grandma.glb (rig_grandma.py)
        // Roster scenes (Training/tools/compose_mixed.py <scene> roster): MATT (L<k>_) + zombie (Z<k>_) in every lane;
        // LaneLineup keeps the body picked in the main menu and switches the other off before MuJoCo compiles.
        public const string PedestalRosterSource = "Training/assets/scene_pedestal8_roster.xml";
        public const string PedestalRosterLayout = "Training/assets/pedestal8_roster_layout.json";
        public const string DefaultZombieRung2Brain = "zombie_rung2.onnx";
        public const string DefaultZombieRung0Brain = "zombie_rung0.onnx";
        // GRANDMA (Phase G): Rung 0 = g0_v2 it 1499 (G1 10/10); Rung 2 = g2ramp_v2 it 300 (G1 100/100, zero falls).
        // Crawl = crawl_grandma (Event 8).
        public const string DefaultGrandmaRung0Brain = "grandma_rung0.onnx";
        public const string DefaultGrandmaRung2Brain = "grandma_rung2.onnx";
        // KIM (Phase K, 2026-10-11): SourceArt/Kim/kim.glb (convert_kim.py); Rung 0 = k0_v1 it 1499 (G1 10/10), Rung 2 =
        // k2_v3 it 600 (G1 10/10, 29/30), crawl = kcrawl_v2 it 999 (30 m 5/5)
        public const string KimAsset = "Assets/_Project/Agents/Characters/Kim.glb";
        public const string DefaultKimRung0Brain = "kim_rung0.onnx";
        public const string DefaultKimRung2Brain = "kim_rung2.onnx";
        // TONG (2026-12-07): SourceArt/Tong/tong.glb (convert_tong.py), a 1.13 m toddler; Rung 0 = t0c_v1 it 299 (G1 7/10,
        // 0 falls), Rung 2 = t2_v5 it 200 (G1 8/10), get-up = tgetup_v1 it 800 (supine 10/10), slope = ts15c_v3 it 299
        // (8/8 up 15 deg), crawl = tcrawl_sq2_v1 it 1199 (10/10, 32.1-32.4 s, 100 % all fours).
        public const string TongAsset = "Assets/_Project/Agents/Characters/Tong.glb";
        public const string DefaultTongRung0Brain = "tong_rung0.onnx";
        public const string DefaultTongRung2Brain = "tong_rung2.onnx";
        // GRANDPA (2026-12-22): RIGGED_GRANDPA.blend converted by SourceArt/Grandpa/convert_grandpa.py (1.70 m elder,
        // 74 kg, prefix "P" to avoid colliding with GRANDMA's "G"). Locked in RosterManifest until ONNX brains train.
        public const string GrandpaAsset = "Assets/_Project/Agents/Characters/Grandpa.glb";
        public const string DefaultGrandpaRung0Brain = "grandpa_rung0.onnx";
        public const string DefaultGrandpaRung2Brain = "grandpa_rung2.onnx";
        // MAYA (2026-12-24): RIGGED_MAYA.glb converted by SourceArt/Maya/convert_maya.py (1.68 m, 60 kg, prefix "Y" so
        // her lane label does not collide with MATT's "M"). Rung 0 / 2, crawl and get-up brains in RL_Models/Brains.
        public const string MayaAsset = "Assets/_Project/Agents/Characters/Maya.glb";
        public const string DefaultMayaRung0Brain = "maya_rung0.onnx";
        public const string DefaultMayaRung2Brain = "maya_rung2.onnx";
        public const string CrawlMayaBrain = "crawl_maya.onnx";
        public const string FlightMayaBrain = "maya_flight.onnx";
        public const string RampMayaBrain = "slope_maya.onnx";
        public const string SumoMayaBrain = "sumo_maya.onnx";

        /// <summary>Per-body assets: contract (Models/contract[_body].json), visual (glTF) and lane label letter.</summary>
        public static (string contract, string visual, string letter) BodyAssets(string body) => body switch
        {
            "matt" => ("Assets/_Project/RL_Models/contract.json", VisualBinding.MattAsset, "M"),
            "zombie" => ("Assets/_Project/RL_Models/contract_zombie.json", ZombieAsset, "Z"),
            "grandma" => ("Assets/_Project/RL_Models/contract_grandma.json", GrandmaAsset, "G"),
            "kim" => ("Assets/_Project/RL_Models/contract_kim.json", KimAsset, "K"),
            "tong" => ("Assets/_Project/RL_Models/contract_tong.json", TongAsset, "T"),
            "grandpa" => ("Assets/_Project/RL_Models/contract_grandpa.json", GrandpaAsset, "P"),
            "maya" => ("Assets/_Project/RL_Models/contract_maya.json", MayaAsset, "Y"),
            _ => throw new ArgumentException($"unknown athlete body '{body}'"),
        };

        /// <summary>Creates a fresh Main Camera (with BroadcastCamera) and directional Sun for a new event scene.</summary>
        static GameObject CreateCameraAndSun(Scene scene)
        {
            SceneManager.SetActiveScene(scene);
            var cam = new GameObject("Main Camera") { tag = "MainCamera" };
            var c = cam.AddComponent<Camera>();
            c.nearClipPlane = 0.2f;
            c.farClipPlane = 1000f;
            cam.AddComponent<AudioListener>();
            cam.AddComponent<BroadcastCamera>();
            var sun = new GameObject("Sun");
            var light = sun.AddComponent<Light>();
            light.type = LightType.Directional;
            light.shadows = LightShadows.Soft;
            sun.transform.rotation = Quaternion.Euler(45f, -30f, 0f);
            return cam;
        }

        /// <summary>
        /// Event 1 official heat: 8 athletes shoulder to shoulder (0.7 m) on the stadium's iron beam (lane origins and the
        /// beam come from the venue layout, so physics beam = stadium beam; crowd scene: the athletes collide), 16 pooled
        /// cubes, IronPedestalHeat + HUD. Mixed meet: every lane carries its own body (layout "body"), contract, brain and
        /// visual.
        /// </summary>
        [MenuItem("PoOlympic/Events/Build Event 1 — Iron Pedestal Heat (MATT + zombie)")]
        public static string BuildIronPedestalHeat() => BuildIronPedestalHeat(DefaultRung0Brain, PedestalRosterSource, PedestalRosterLayout);

        public static string BuildIronPedestalHeat(string brainFile, string source, string layoutPath, string zombieBrain = DefaultZombieRung0Brain,
                                                   string grandmaBrain = DefaultGrandmaRung0Brain)
        {
            if (EditorApplication.isPlaying) throw new InvalidOperationException("exit Play mode first");
            ParityHarness.SyncArtifacts();
            AthleteImport.SyncModel(layoutPath);
            var layout = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(Application.dataPath), layoutPath)));
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var physics = AthleteImport.ImportIntoActiveScene(source);

            var cam = CreateCameraAndSun(scene);
            PlaceStadium(scene, 1, AthleteLane);

            var cubeMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/_Project/Environments/Materials/PoolCube.mat");
            foreach (var rend in physics.GetComponentsInChildren<Renderer>(true))
            {
                if (rend.GetComponent<MjGeom>() == null) continue;
                bool cube = rend.gameObject.name.StartsWith("cube");
                rend.enabled = cube;                         // the 8-lane beam is drawn by the stadium (identical box)
                if (cube && cubeMat != null) rend.sharedMaterial = cubeMat;
            }

            var brains = new System.Collections.Generic.Dictionary<string, string> { { "matt", brainFile }, { "zombie", zombieBrain }, { "grandma", grandmaBrain },
                                                                                     { "kim", DefaultKimRung0Brain }, { "tong", DefaultTongRung0Brain }, { "grandpa", DefaultGrandpaRung0Brain },
                                                                                     { "maya", DefaultMayaRung0Brain } };
            var pool = new GameObject("CubePool").AddComponent<MjCubePool>();
            pool.poolSize = (int)layout["n_cubes"];
            var heat = new GameObject("IronPedestalHeat").AddComponent<IronPedestalHeat>();
            heat.cubes = pool;
            MjBody focusPelvis = null;
            var lineup = new System.Collections.Generic.List<string>();
            var lanes = new GameObject("LaneLineup").AddComponent<LaneLineup>();
            lanes.physicsRoot = physics;
            lanes.pool = pool;
            lanes.focusLane = AthleteLane;
            foreach (var l in layout["lanes"])
            {
                int k = (int)l["lane"];
                string prefix = (string)l["prefix"];
                string body = (string)l["body"] ?? "matt";
                lineup.Add(body);
                var (contractPath, visualPath, letter) = BodyAssets(body);
                var o = l["origin"];
                var go = new GameObject($"Athlete_Lane{k + 1}_{body.ToUpperInvariant()}");
                var r = go.AddComponent<PolicyRunner>();
                r.contractJson = AssetDatabase.LoadAssetAtPath<TextAsset>(contractPath) ?? throw new FileNotFoundException(contractPath);
                r.brain = AssetDatabase.LoadAssetAtPath<ModelAsset>($"{ParityHarness.ModelsFolder}/Brains/{brains[body]}") ?? throw new FileNotFoundException(brains[body]);
                r.brainSidecar = AssetDatabase.LoadAssetAtPath<TextAsset>($"{ParityHarness.ModelsFolder}/Brains/{brains[body]}.json");
                r.athletePrefix = prefix;
                r.laneOriginX = (double)o[0];
                r.laneOriginY = (double)o[1];
                r.laneOriginZ = o[2] != null ? (double)o[2] : 0.0;
                r.startYawDeg = l["yaw_deg"] != null ? (double)l["yaw_deg"] : 0.0;
                r.cubeSlots = l["cubes"].Select(c => (int)c).ToArray();
                r.useStandardParityScript = false;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(visualPath) ?? throw new FileNotFoundException(visualPath);
                var visual = (GameObject)PrefabUtility.InstantiatePrefab(prefab, go.transform);
                visual.name = $"{body.ToUpperInvariant()}_Visual";
                visual.transform.SetPositionAndRotation(new Vector3((float)o[0], (float)o[2], (float)o[1]), VisualBinding.GltfToPlugin);
                var binder = visual.AddComponent<BoneBinder>();
                binder.Capture(physics.transform, prefix);
                var (pe, re) = binder.BindError();
                if (pe > 0.01f || re > 1f) throw new InvalidOperationException($"lane {k} ({body}) bind error {pe * 1000f:F2} mm / {re:F2} deg");
                heat.runners.Add(new IronPedestalHeat.Runner { runner = r, name = $"{letter}{k + 1}" });
                var pelvis = Array.Find(physics.GetComponentsInChildren<MjBody>(true), bd => bd.name == prefix + "pelvis");
                lanes.entries.Add(new LaneLineup.Entry { lane = k, body = body, runner = r, pelvis = pelvis.gameObject });
                if (k == AthleteLane && body == "matt") focusPelvis = pelvis;
            }
            pool.runner = heat.runners[0].runner;
            string version = lineup.Distinct().Count() > 1
                ? "v0 · " + string.Join(" + ", lineup.Distinct().Select(b => Path.GetFileNameWithoutExtension(brains[b])))
                : $"v0 · {Path.GetFileNameWithoutExtension(brainFile)} · 8 runners";
            lanes.broadcastCamera = cam.GetComponent<BroadcastCamera>();

            var cc = cam.GetComponent<Camera>();
            cc.nearClipPlane = 0.2f;
            cc.farClipPlane = 1000f;
            var bc = cam.GetComponent<BroadcastCamera>();
            bc.target = focusPelvis;
            bc.focusOffset = new Vector3(0f, 0f, 0.35f);     // centre of the row (lanes 1..8 at Unity z = -2.1 .. +2.8)
            bc.offset = new Vector3(4.6f, 2.4f, -6.4f);      // front-left end of the beam: the row recedes in a 9:16 frame
            AddBroadcast(heat, "IRON PEDESTAL", "Event 1 · last one standing", 1, version, cam, BroadcastDirector.Kind.Arena, Vector3.right);
            var pedBounds = new Bounds();
            pedBounds.SetMinMax(new Vector3(-10f, -0.5f, -10f), new Vector3(10f, 6f, 10f));
            HidePhantomObstacles(scene, pedBounds);
            HandTunedSave.SaveBuilt(scene, IronPedestalScene);
            return $"{IronPedestalScene}: {heat.runners.Count} athletes ({string.Join(",", lineup.Distinct())} in every lane), brains {string.Join(" / ", brains.Values)}";
        }

        public const string TrackSource = "Training/assets/scene_track8_roster.xml";
        public const string TrackLayout = "Training/assets/track8_roster_layout.json";
        // Event 9 (Inverted Sprint) runs on the plain 8-lane track (inverted16 only staggered its second row)
        public const string InvertedSource = TrackSource;
        public const string InvertedLayout = TrackLayout;
        // Event 8 (30m All Fours): 8 crawlers 1.1 m apart (venue 08; crowd scene) — the other track races keep 1.22 m lanes
        public const string CrawlSource = "Training/assets/scene_crawl8_roster.xml";
        public const string CrawlLayout = "Training/assets/crawl8_roster_layout.json";
        public const string DefaultRung2Brain = "matt_rung2.onnx";
        // Event 8 (30m All Fours): crawl brains per body (Training/poolympic/tasks/crawl_env.py)
        public const string AllFoursScene = "Assets/_Project/Scenes/Event_30mAllFours.unity";
        public const string CrawlMattBrain = "crawl_matt.onnx";
        public const string CrawlZombieBrain = "crawl_zombie.onnx";
        public const string CrawlGrandmaBrain = "crawl_grandma.onnx";
        public const string CrawlKimBrain = "crawl_kim.onnx";
        public const string CrawlTongBrain = "crawl_tong.onnx";
        // Event 13 (Steeplechase Jog) & Event 21 (Sandpit Long Jump): flight brains per body; zombie uses Rung 2 until deployed
        public const string SteepleScene = "Assets/_Project/Scenes/Event_SteeplechaseJog.unity";
        public const string FlightMattBrain = "matt_flight.onnx";
        public const string FlightKimBrain = "kim_flight.onnx";
        public const string FlightTongBrain = "tong_flight.onnx";
        public const string FlightGrandmaBrain = "grandma_flight.onnx";
        public const string FlightZombieBrain = "zombie_flight.onnx";
        // Event 14 (The Alpine Ramp): each body's slope brain (tasks PoOlympic-<Body>-Rung4-Slope15) on the track scene with
        // gravity tilted by 15 deg (TrackRaceEvent.Mode.Ramp); the stadium is turned so its ramp lies on the flat track
        public const string RampScene = "Assets/_Project/Scenes/Event_AlpineRamp.unity";
        public const string RampMattBrain = "slope_matt.onnx", RampZombieBrain = "slope_zombie.onnx", RampGrandmaBrain = "slope_grandma.onnx", RampKimBrain = "slope_kim.onnx",
                            RampTongBrain = "slope_tong.onnx";
        public const float RampFootX = 2.0f + 0.2f;   // m to shift the stadium back: its ramp foot is 2 m past the venue lane anchor (build_venues.py E14) and goes 0.2 m behind the start line (the athletes start 0.2 m up it)

        [MenuItem("PoOlympic/Events/Build Event 14 — The Alpine Ramp")]
        public static string BuildAlpineRamp() => BuildTrackRace(14, TrackRaceEvent.Mode.Ramp, "ALPINE RAMP", RampScene, RampOr(RampMattBrain, DefaultRung2Brain));

        /// <summary>A body without a slope brain races with its flat-ground Rung 2 brain (it does not get far up a 15° ramp).</summary>
        static string RampOr(string slopeBrain, string fallback) => File.Exists(Path.Combine("Assets/_Project/RL_Models/Brains", slopeBrain)) ? slopeBrain : fallback;

        /// <summary>Event 20 (Low Hurdle Dash): each body's contract v6 hurdle brain (tasks PoOlympic-<Body>-Hurdles, 2 extra inputs
        /// for the next hurdle) when one exists, else its Rung 2 brain. 2026-12-12: MATT clears the 0.30 m hurdles (64/64 CPU
        /// heats); 2026-12-13 KIM kh_v6 it599 finishes 243/256 (Hurdles-Race task); 2026-12-14 zombie zh_v5 it1250 finishes
        /// 131/192 (~13.9 s); grandma trained to 0.19 m and still falls; TONG has
        /// none yet.</summary>
        static string HurdleOr(string body, string fallback) => RampOr($"hurdle_{body}.onnx", fallback);

        /// <summary>Events 15 (Rubble), 17 (Stair Climb), 21 (Sandpit): each body's contract v7
        /// terrain-scan brain (tasks PoOlympic-&lt;Body&gt;-Terrain, 27 extra inputs for a 9x3 heading-frame height grid)
        /// when deployed, else its fallback brain (Rung 2 or Flight).</summary>
        static string TerrainOr(string body, string fallback) => RampOr($"terrain_{body}.onnx", fallback);
        // Event 27 (The Resurrection Dash): Rung 2 brains + each body's get-up brain (BroadcastFx.Install wires them)
        public const string ResurrectionScene = "Assets/_Project/Scenes/Event_ResurrectionDash.unity";

        [MenuItem("PoOlympic/Events/Build Event 27 — The Resurrection Dash")]
        public static string BuildResurrectionDash() =>
            BuildTrackRace(27, TrackRaceEvent.Mode.Resurrection, "RESURRECTION DASH", ResurrectionScene, DefaultRung2Brain);

        /// <summary>
        /// Straight-track race scene: 8 runners on scene_track8.xml (lane origins from the stadium venue), stadium snapped
        /// to the event's lane 4, TrackRaceEvent + RaceHud, broadcast camera trackside following lane 4.
        /// Backward races (Inverted): the athletes face away from the finish — the stadium is turned 180° about venue lane 5
        /// (the MuJoCo lane layout is the mirror image), so MuJoCo lane k runs in venue lane 8 - k.
        /// </summary>
        public static string BuildTrackRace(int eventNum, TrackRaceEvent.Mode mode, string title, string scenePath, string brainFile)
            => BuildTrackRace(eventNum, mode, title, scenePath, brainFile, TrackSource, TrackLayout);

        public static string BuildTrackRace(int eventNum, TrackRaceEvent.Mode mode, string title, string scenePath, string brainFile,
                                            string source, string layout, float distance = 0f)
        {
            bool reversed = mode == TrackRaceEvent.Mode.Inverted;
            bool crawl = mode == TrackRaceEvent.Mode.AllFours;
            bool steeple = mode == TrackRaceEvent.Mode.Steeplechase;
            bool terrainEvent = eventNum is 15 or 16 or 17;
            var brains = crawl ? new System.Collections.Generic.Dictionary<string, string> { { "matt", CrawlMattBrain }, { "zombie", CrawlZombieBrain },
                                                                                             { "grandma", CrawlGrandmaBrain }, { "kim", CrawlKimBrain },
                                                                                             { "tong", CrawlTongBrain }, { "grandpa", RampOr("crawl_grandpa.onnx", DefaultGrandpaRung2Brain) },
                                                                                             { "maya", CrawlMayaBrain } }
                       : eventNum == 21 ? new System.Collections.Generic.Dictionary<string, string> { { "matt", TerrainOr("matt", FlightMattBrain) }, { "zombie", TerrainOr("zombie", RampOr(FlightZombieBrain, DefaultZombieRung2Brain)) },
                                                                                               { "grandma", TerrainOr("grandma", RampOr(FlightGrandmaBrain, DefaultGrandmaRung2Brain)) }, { "kim", TerrainOr("kim", FlightKimBrain) },
                                                                                               { "tong", TerrainOr("tong", RampOr(FlightTongBrain, DefaultTongRung2Brain)) }, { "grandpa", TerrainOr("grandpa", RampOr("grandpa_flight.onnx", DefaultGrandpaRung2Brain)) },
                                                                                               { "maya", TerrainOr("maya", RampOr(FlightMayaBrain, DefaultMayaRung2Brain)) } }
                       : steeple ? new System.Collections.Generic.Dictionary<string, string> { { "matt", FlightMattBrain }, { "zombie", RampOr(FlightZombieBrain, DefaultZombieRung2Brain) },
                                                                                               { "grandma", RampOr(FlightGrandmaBrain, DefaultGrandmaRung2Brain) }, { "kim", FlightKimBrain },
                                                                                               { "tong", RampOr(FlightTongBrain, DefaultTongRung2Brain) }, { "grandpa", RampOr("grandpa_flight.onnx", DefaultGrandpaRung2Brain) },
                                                                                               { "maya", RampOr(FlightMayaBrain, DefaultMayaRung2Brain) } }
                       : terrainEvent ? new System.Collections.Generic.Dictionary<string, string> { { "matt", TerrainOr("matt", DefaultRung2Brain) },
                                                                                               { "zombie", TerrainOr("zombie", DefaultZombieRung2Brain) },
                                                                                               { "grandma", TerrainOr("grandma", DefaultGrandmaRung2Brain) }, { "kim", TerrainOr("kim", DefaultKimRung2Brain) },
                                                                                               { "tong", TerrainOr("tong", DefaultTongRung2Brain) }, { "grandpa", TerrainOr("grandpa", DefaultGrandpaRung2Brain) },
                                                                                               { "maya", TerrainOr("maya", DefaultMayaRung2Brain) } }
                       : mode == TrackRaceEvent.Mode.Ramp ? new System.Collections.Generic.Dictionary<string, string> { { "matt", RampOr(RampMattBrain, DefaultRung2Brain) },
                                                                                               { "zombie", RampOr(RampZombieBrain, DefaultZombieRung2Brain) },
                                                                                               { "grandma", RampOr(RampGrandmaBrain, DefaultGrandmaRung2Brain) }, { "kim", RampOr(RampKimBrain, DefaultKimRung2Brain) },
                                                                                               { "tong", RampOr(RampTongBrain, DefaultTongRung2Brain) }, { "grandpa", RampOr("slope_grandpa.onnx", DefaultGrandpaRung2Brain) },
                                                                                               { "maya", RampOr(RampMayaBrain, DefaultMayaRung2Brain) } }
                       : eventNum == 20 ? new System.Collections.Generic.Dictionary<string, string> { { "matt", HurdleOr("matt", DefaultRung2Brain) },
                                                                                               { "zombie", HurdleOr("zombie", DefaultZombieRung2Brain) },
                                                                                               { "grandma", HurdleOr("grandma", DefaultGrandmaRung2Brain) },
                                                                                               { "kim", HurdleOr("kim", DefaultKimRung2Brain) },
                                                                                               { "tong", HurdleOr("tong", DefaultTongRung2Brain) }, { "grandpa", HurdleOr("grandpa", DefaultGrandpaRung2Brain) },
                                                                                               { "maya", HurdleOr("maya", DefaultMayaRung2Brain) } }
                       : null;
            if (crawl) brainFile = CrawlMattBrain;
            if (eventNum == 20) brainFile = HurdleOr("matt", brainFile);
            if (terrainEvent) brainFile = TerrainOr("matt", brainFile);
            if (eventNum == 21) brainFile = TerrainOr("matt", FlightMattBrain);
            else if (steeple) brainFile = FlightMattBrain;
            // Event 27 runs on the Terminal Velocity back straightaway; Event 5 (Hourglass) uses the straight 30 m venue 22
            int venue = mode == TrackRaceEvent.Mode.Resurrection ? 19
                      : mode == TrackRaceEvent.Mode.Hourglass ? 22
                      : eventNum;
            // TONG runs Event 14 on slope_tong (2026-12-12, ts15c_v3 it 299 after a 5 -> 8 -> 11.5 -> 15 deg ladder: 8/8 up 15 deg,
            // 19.8 s); without that file its Rung 2 brain slides back down the ramp, so it sits the event out
            var parkedBodies = mode == TrackRaceEvent.Mode.Ramp && !File.Exists(Path.Combine("Assets/_Project/RL_Models/Brains", RampTongBrain))
                ? new[] { "tong" } : null;
            var meet = BuildMeetScene(source, layout, venue, reversed ? 7 - AthleteLane : AthleteLane, reversed ? 180f : 0f, brainFile, brains, parkedBodies);
            var race = new GameObject("TrackRaceEvent").AddComponent<TrackRaceEvent>();
            race.mode = mode;
            (race.distance, race.commandSpeed, race.maxSeconds) = TrackRaceEvent.Defaults(mode);
            if (distance > 0f) race.distance = distance;
            foreach (var (k, r) in meet.Lanes)
            {
                int labelNum = reversed ? EventCompetition.HeatSize - k : k + 1;
                race.runners.Add(new TrackRaceEvent.Runner { runner = r, name = LaneLabel($"L{labelNum}", r) });
                if (crawl)
                {
                    // all_fours.py prone_start: face down, head towards the finish, pelvis at 0.22 m × λ (λ = SpeedScale²)
                    double s = Contract.Parse(r.contractJson.text).SpeedScale;
                    r.startProne = true;
                    r.proneHeight = 0.22 * s * s;
                    r.crawlSteering = true;
                    EditorUtility.SetDirty(r);
                }
                if (mode == TrackRaceEvent.Mode.Resurrection)
                {
                    // track.py resurrection: on the back, pelvis at SUPINE_Z × the body's height scale (fall line / MATT's)
                    r.startSupine = true;
                    r.supineHeight = 0.22 * Contract.Parse(r.contractJson.text).FallPelvisZ / 0.55;
                    EditorUtility.SetDirty(r);
                }
            }
            meet.Pool.runner = race.runners[0].runner;

            var bc = meet.Camera.GetComponent<BroadcastCamera>();
            bc.target = meet.FocusPelvis;
            bc.focusOffset = new Vector3(reversed ? -1.0f : 1.0f, 0f, -0.6f);   // centre of the 8 lanes (Unity z = +3.66 .. -4.88), a bit ahead
            bc.offset = new Vector3(reversed ? 3.5f : -3.5f, 3.2f, -13f);      // trackside, slightly behind the pack (backward runners face it)
            if (crawl) { bc.offset = new Vector3(-3.0f, 2.0f, -9f); bc.lookHeight = 0.4f; }   // crawlers are ~0.5 m tall
            if (mode == TrackRaceEvent.Mode.Resurrection) bc.lookHeight = 0.6f;   // they start lying down
            if (mode == TrackRaceEvent.Mode.Hourglass)
            {
                bc.focusOffset = new Vector3(4.0f, 0f, -0.6f);
                bc.offset = new Vector3(-6.0f, 7.8f, -15.5f);
            }
            if (eventNum == 5)
            {
                ColorMjGeoms(name => name.StartsWith("funnel_w_in_") || name.StartsWith("funnel_w_out_"), StageMaterial("HourglassWing", new Color(0.95f, 0.45f, 0.12f), 0.45f));
                ColorMjGeoms(name => name.StartsWith("funnel_w_throat_"), StageMaterial("HourglassThroat", new Color(0.86f, 0.16f, 0.18f), 0.50f));
            }
            else if (eventNum == 15)
                ColorMjGeoms(name => name.StartsWith("rubble_"), StageMaterial("RubbleStone", new Color(0.62f, 0.44f, 0.32f), 0.25f));
            else if (eventNum == 16)
            {
                ColorMjGeoms(name => name.StartsWith("drop_") && name != "drop_foam_pad", StageMaterial("DropStep", new Color(0.36f, 0.42f, 0.50f), 0.35f));
                ColorMjGeoms(name => name == "drop_foam_pad", StageMaterial("FoamPad", new Color(0.18f, 0.72f, 0.90f), 0.45f));
            }
            else if (eventNum == 17)
            {
                ColorMjGeoms(name => name.StartsWith("step_"), StageMaterial("StairConcrete", new Color(0.54f, 0.56f, 0.60f), 0.30f));
                ColorMjGeoms(name => name == "stair_summit", StageMaterial("StairSummit", new Color(0.92f, 0.74f, 0.22f), 0.50f));
            }
            else if (eventNum == 20)
                ColorMjGeoms(name => name.StartsWith("hurdle_"), StageMaterial("LowHurdle", new Color(0.92f, 0.24f, 0.22f), 0.55f));
            else if (eventNum == 21)
            {
                ColorMjGeoms(name => name == "takeoff_board", StageMaterial("TakeoffBoard", new Color(0.96f, 0.96f, 0.96f), 0.60f));
                ColorMjGeoms(name => name == "sandpit_pad", StageMaterial("SandpitGold", new Color(0.84f, 0.72f, 0.48f), 0.15f));
            }
            AddBroadcast(race, title, $"Event {eventNum}", eventNum, BrainsLabel(brainFile), meet.Camera, BroadcastDirector.Kind.Race,
                         reversed ? Vector3.left : Vector3.right);
            if (mode == TrackRaceEvent.Mode.Hourglass && meet.Camera.TryGetComponent<BroadcastDirector>(out var hDir))
            {
                hDir.preferOverhead = true;
                EditorUtility.SetDirty(hDir);
            }
            if (mode == TrackRaceEvent.Mode.Ramp)
            {
                // the stadium's ramp onto the flat track: its foot under the start line, then everything static (stadium, sun,
                // fill lights, probes) turned by -slope about the foot; RampView turns the camera the same way
                foreach (var g in meet.Scene.GetRootGameObjects())
                {
                    if (g.name is not ("Stadium" or "Sun" or "AthleteFill" or "ArenaProbes")) continue;
                    if (g.name == "Stadium") g.transform.position += Vector3.left * RampFootX;
                    g.transform.RotateAround(new Vector3(-0.2f, 0f, 0f), Vector3.forward, -race.slopeDeg);
                }
                var view = meet.Camera.AddComponent<RampView>();
                view.slopeDeg = race.slopeDeg;
            }
            HidePhantomObstacles(race);
            HandTunedSave.SaveBuilt(meet.Scene, scenePath);
            return $"{scenePath}: {mode}, {race.runners.Count} runners, {race.distance} m, brain {brainFile}";
        }

        public const string SumoScene = "Assets/_Project/Scenes/Event_SumoRingOut.unity";
        public const string SumoSource = "Training/assets/scene_sumo8_roster.xml";
        public const string SumoLayout = "Training/assets/sumo8_roster_layout.json";

        /// <summary>Event 12: 8 athletes on a raised circular dohyo facing inward (scene_sumo8_roster.xml);
        /// SumoRingOutEvent + BroadcastHud.</summary>
        [MenuItem("PoOlympic/Events/Build Event 12 — Sumo Ring-Out")]
        public static string BuildSumoRingOut() => BuildSumoRingOut(DefaultRung2Brain);

        public static string BuildSumoRingOut(string brainFile)
        {
            var sumoBrains = new System.Collections.Generic.Dictionary<string, string>
            {
                { "matt", RampOr("sumo_matt.onnx", brainFile) },
                { "zombie", RampOr("sumo_zombie.onnx", DefaultZombieRung2Brain) },
                { "grandma", RampOr("sumo_grandma.onnx", DefaultGrandmaRung2Brain) },
                { "kim", RampOr("sumo_kim.onnx", DefaultKimRung2Brain) },
                { "tong", RampOr("sumo_tong.onnx", DefaultTongRung2Brain) },
                { "grandpa", RampOr("sumo_grandpa.onnx", DefaultGrandpaRung2Brain) },
                { "maya", RampOr(SumoMayaBrain, DefaultMayaRung2Brain) },
            };
            var meet = BuildMeetScene(SumoSource, SumoLayout, 12, AthleteLane, 0f, brainFile, sumoBrains);
            var stadium = meet.Scene.GetRootGameObjects().FirstOrDefault(g => g.name == "Stadium");
            if (stadium != null) stadium.transform.position += Vector3.down * 1.00f;

            var ev = new GameObject("SumoRingOutEvent").AddComponent<SumoRingOutEvent>();
            foreach (var (k, r) in meet.Lanes) ev.wrestlers.Add(new SumoRingOutEvent.Wrestler { runner = r, name = LaneLabel($"L{k + 1}", r) });
            meet.Pool.runner = ev.wrestlers[0].runner;

            ColorMjGeoms(name => name == "sumo_dohyo", StageMaterial("SumoDohyo", new Color(0.80f, 0.70f, 0.50f), 0.25f));
            ColorMjGeoms(name => name == "sumo_rim", StageMaterial("SumoRim", new Color(0.74f, 0.22f, 0.16f), 0.40f));
            ColorMjGeoms(name => name == "sumo_center_ring", StageMaterial("SumoCenter", new Color(0.94f, 0.80f, 0.26f), 0.45f));

            var bc = meet.Camera.GetComponent<BroadcastCamera>();
            bc.target = meet.FocusPelvis;
            bc.focusOffset = new Vector3(1.52f, 0f, -1.52f);
            bc.offset = new Vector3(0.0f, 6.2f, -9.8f);
            AddBroadcast(ev, "SUMO RING-OUT", "Event 12", 12, BrainsLabel(brainFile), meet.Camera, BroadcastDirector.Kind.Arena, Vector3.right);
            if (meet.Camera.TryGetComponent<BroadcastDirector>(out var sDir))
            {
                sDir.preferOverhead = true;
                sDir.orbitSpeed = 0.08f;
                EditorUtility.SetDirty(sDir);
            }
            var sumoBounds = new Bounds();
            sumoBounds.SetMinMax(new Vector3(-12f, -0.5f, -12f), new Vector3(12f, 6f, 12f));
            HidePhantomObstacles(meet.Scene, sumoBounds);
            HandTunedSave.SaveBuilt(meet.Scene, SumoScene);
            return $"{SumoScene}: {ev.wrestlers.Count} athletes, dohyo r={ev.startRadius}->{ev.minRadius} m, brain {brainFile}";
        }

        public const string TugScene = "Assets/_Project/Scenes/Event_TugOfWar.unity";
        public const string TugSource = "Training/assets/scene_tug8_roster.xml";
        public const string TugLayout = "Training/assets/tug8_roster_layout.json";

        /// <summary>Event 16: 4v4 Tug-of-War with random team assignment and MuJoCo 4.2.0 capstan-wrapped ropes.</summary>
        [MenuItem("PoOlympic/Events/Build Event 16 — 4v4 Tug-of-War")]
        public static string BuildTugOfWar() => BuildTugOfWar(DefaultRung2Brain);

        public static string BuildTugOfWar(string brainFile)
        {
            var meet = BuildMeetScene(TugSource, TugLayout, 22, AthleteLane, 0f, brainFile);
            var lanes = meet.Scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<LaneLineup>(true)).FirstOrDefault();
            if (lanes != null)
            {
                lanes.shuffleLanesOnAwake = true;
                EditorUtility.SetDirty(lanes);
            }

            var ev = new GameObject("TugOfWarEvent").AddComponent<TugOfWarEvent>();
            foreach (var (k, r) in meet.Lanes)
            {
                int team = k < 4 ? 0 : 1;
                float bias = (k % 2 == 0) ? 0.55f : -0.55f;
                ev.pullers.Add(new TugOfWarEvent.Puller
                {
                    runner = r,
                    name = LaneLabel($"L{k + 1}", r),
                    team = team,
                    laneYBias = bias,
                });
            }
            meet.Pool.runner = ev.pullers[0].runner;

            ColorMjGeoms(name => name == "tug_zone_blue", StageMaterial("TugZoneBlue", new Color(0.12f, 0.48f, 0.90f), 0.45f));
            ColorMjGeoms(name => name == "tug_zone_red", StageMaterial("TugZoneRed", new Color(0.90f, 0.22f, 0.16f), 0.45f));
            ColorMjGeoms(name => name == "tug_line_blue", StageMaterial("TugLineBlue", new Color(0.45f, 0.80f, 1.00f), 0.55f));
            ColorMjGeoms(name => name == "tug_line_red", StageMaterial("TugLineRed", new Color(1.00f, 0.52f, 0.45f), 0.55f));
            ColorMjGeoms(name => name == "tug_center_line", StageMaterial("TugCenterLine", new Color(0.98f, 0.90f, 0.22f), 0.55f));
            ColorMjGeoms(name => name is "tug_drum" or "tug_capstan_w" or "tug_capstan_e", StageMaterial("TugCapstan", new Color(0.32f, 0.35f, 0.40f), 0.65f));
            ColorMjGeoms(name => name is "tug_post_n" or "tug_post_s" or "tug_flag_pole", StageMaterial("TugPost", new Color(0.22f, 0.24f, 0.28f), 0.55f));
            ColorMjGeoms(name => name == "tug_flag_ribbon", StageMaterial("TugFlagRibbon", new Color(1.00f, 0.84f, 0.12f), 0.30f));

            var bc = meet.Camera.GetComponent<BroadcastCamera>();
            bc.target = meet.FocusPelvis;
            bc.focusOffset = new Vector3(0.0f, 0.0f, 0.0f);
            bc.offset = new Vector3(0.0f, 6.2f, -13.5f);
            AddBroadcast(ev, "4v4 TUG-OF-WAR", "Event 16", 16, BrainsLabel(brainFile), meet.Camera, BroadcastDirector.Kind.Arena, Vector3.right);
            if (meet.Camera.TryGetComponent<BroadcastDirector>(out var sDir))
            {
                sDir.preferOverhead = true;
                sDir.orbitSpeed = 0.04f;
                EditorUtility.SetDirty(sDir);
            }
            var tugBounds = new Bounds();
            tugBounds.SetMinMax(new Vector3(-16f, -0.5f, -10f), new Vector3(16f, 6f, 10f));
            HidePhantomObstacles(meet.Scene, tugBounds);
            HandTunedSave.SaveBuilt(meet.Scene, TugScene);
            return $"{TugScene}: {ev.pullers.Count} athletes (random 4v4), capstan tendons + PrimalNoSlip, brain {brainFile}";
        }

        [MenuItem("PoOlympic/Events/Enable MuJoCo 4.2 PrimalNoSlip (All 16 Scenes)")]
        public static void EnablePrimalNoSlipOnAllScenesCli()
        {
            if (EditorApplication.isPlaying) throw new InvalidOperationException("exit Play mode first");
            int updated = 0;
            foreach (var scenePath in EventScenePaths.Values.Distinct())
            {
                if (!File.Exists(scenePath)) continue;
                var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                int hit = 0;
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var gs in root.GetComponentsInChildren<MjGlobalSettings>(true))
                    {
                        gs.GlobalOptions.Flag.PrimalNoSlip = EnableDisableFlag.enable;
                        EditorUtility.SetDirty(gs);
                        hit++;
                    }
                if (hit > 0)
                {
                    EditorSceneManager.MarkSceneDirty(scene);
                    EditorSceneManager.SaveScene(scene);
                    updated++;
                }
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[EnablePrimalNoSlip] Enabled PrimalNoSlip on {updated} event scene(s).");
        }

        public const string SeesawScene = "Assets/_Project/Scenes/Event_SeesawBridge.unity";
        public const string SeesawSource = "Training/assets/scene_seesaw8_roster.xml";
        public const string SeesawLayout = "Training/assets/seesaw8_roster_layout.json";

        /// <summary>Event 10: 4 athletes start on each end of a narrow 12 m hinged seesaw plank (scene_seesaw8_roster.xml)
        /// and race across head-on; SeesawBridgeEvent + BroadcastHud.</summary>
        [MenuItem("PoOlympic/Events/Build Event 10 — The Seesaw Bridge")]
        public static string BuildSeesawBridge() => BuildSeesawBridge(DefaultRung2Brain);

        public static string BuildSeesawBridge(string brainFile)
        {
            var meet = BuildMeetScene(SeesawSource, SeesawLayout, 22, AthleteLane, 0f, brainFile);
            var stadium = meet.Scene.GetRootGameObjects().FirstOrDefault(g => g.name == "Stadium");
            if (stadium != null) stadium.transform.position += Vector3.down * 1.30f;

            var ev = new GameObject("SeesawBridgeEvent").AddComponent<SeesawBridgeEvent>();
            foreach (var (k, r) in meet.Lanes)
            {
                int dir = k < 4 ? 1 : -1;
                float bias = (k % 2 == 0 ? 0.34f : -0.34f) * dir;
                ev.racers.Add(new SeesawBridgeEvent.Racer
                {
                    runner = r,
                    name = LaneLabel($"L{k + 1}", r),
                    dir = dir,
                    laneYBias = bias,
                });
            }
            meet.Pool.runner = ev.racers[0].runner;

            ColorMjGeoms(name => name == "seesaw_deck", StageMaterial("SeesawDeck", new Color(0.76f, 0.56f, 0.30f), 0.35f));
            ColorMjGeoms(name => name == "seesaw_fulcrum", StageMaterial("SeesawFulcrum", new Color(0.24f, 0.27f, 0.32f), 0.55f));
            ColorMjGeoms(name => name == "seesaw_zone_west", StageMaterial("SeesawZoneWest", new Color(0.16f, 0.58f, 0.88f), 0.45f));
            ColorMjGeoms(name => name == "seesaw_zone_east", StageMaterial("SeesawZoneEast", new Color(0.88f, 0.28f, 0.20f), 0.45f));
            ColorMjGeoms(name => name == "seesaw_center_stripe", StageMaterial("SeesawCenterStripe", new Color(0.96f, 0.84f, 0.22f), 0.50f));

            var bc = meet.Camera.GetComponent<BroadcastCamera>();
            bc.target = meet.FocusPelvis;
            bc.focusOffset = new Vector3(3.8f, 0f, 0.38f);
            bc.offset = new Vector3(0.0f, 5.2f, -12.8f);
            AddBroadcast(ev, "THE SEESAW BRIDGE", "Event 10", 10, BrainsLabel(brainFile), meet.Camera, BroadcastDirector.Kind.Arena, Vector3.right);
            if (meet.Camera.TryGetComponent<BroadcastDirector>(out var sDir))
            {
                sDir.preferOverhead = true;
                sDir.orbitSpeed = 0.05f;
                EditorUtility.SetDirty(sDir);
            }
            var seesawBounds = new Bounds();
            seesawBounds.SetMinMax(new Vector3(-8f, -0.5f, -10f), new Vector3(22f, 6f, 10f));
            HidePhantomObstacles(meet.Scene, seesawBounds);
            HandTunedSave.SaveBuilt(meet.Scene, SeesawScene);
            return $"{SeesawScene}: {ev.racers.Count} athletes, 12 m hinged plank, brain {brainFile}";
        }

        public const string SlalomScene = "Assets/_Project/Scenes/Event_SlalomSprint.unity";
        public const string SlalomSource = "Training/assets/scene_slalom8_roster.xml";
        public const string SlalomLayout = "Training/assets/slalom8_roster_layout.json";

        /// <summary>Event 11: 8 runners weave through the 7 physical poles on each lane's centre line (scene_slalom8.xml,
        /// 1.4 m lanes, crowd scene: mirror slalom — neighbours meet at every other pole); SlalomEvent + StandingsHud.</summary>
        [MenuItem("PoOlympic/Events/Build Event 11 — Slalom Sprint")]
        public static string BuildSlalom() => BuildSlalom(DefaultRung2Brain);

        public static string BuildSlalom(string brainFile)
        {
            var meet = BuildMeetScene(SlalomSource, SlalomLayout, 11, AthleteLane, 0f, brainFile);
            var ev = new GameObject("SlalomEvent").AddComponent<SlalomEvent>();
            foreach (var (k, r) in meet.Lanes) ev.racers.Add(new SlalomEvent.Racer { runner = r, name = LaneLabel($"L{k + 1}", r), lane = k });
            meet.Pool.runner = ev.racers[0].runner;

            var bc = meet.Camera.GetComponent<BroadcastCamera>();
            bc.target = meet.FocusPelvis;
            bc.focusOffset = new Vector3(1.5f, 0f, -0.7f);   // centre of the 8 lanes (Unity z = +4.2 .. -5.6), ahead of the pack
            bc.offset = new Vector3(-4f, 3.4f, -12f);        // trackside, outside lane 8, slightly behind the pack
            AddBroadcast(ev, "SLALOM SPRINT", "Event 11", 11, BrainsLabel(brainFile), meet.Camera, BroadcastDirector.Kind.Race, Vector3.right);
            var slalomRunners = ev.racers.Select(x => x.runner).Where(x => x != null).ToArray();
            if (slalomRunners.Length > 0)
            {
                float sx0 = (float)slalomRunners.Min(x => x.laneOriginX);
                float sx1 = (float)slalomRunners.Max(x => x.laneOriginX);
                float sz0 = (float)slalomRunners.Min(x => x.laneOriginY);
                float sz1 = (float)slalomRunners.Max(x => x.laneOriginY);
                var slalomBounds = new Bounds();
                slalomBounds.SetMinMax(new Vector3(sx0 - 4f, -0.5f, sz0 - 3.5f), new Vector3(sx1 + 32f, 6f, sz1 + 3.5f));
                HidePhantomObstacles(meet.Scene, slalomBounds, keepPolesAndRails: true);
            }
            HandTunedSave.SaveBuilt(meet.Scene, SlalomScene);
            return $"{SlalomScene}: {ev.racers.Count} runners, {ev.nPoles} poles, {ev.speed} m/s, brain {brainFile}";
        }

        public const string HourglassScene = "Assets/_Project/Scenes/Event_HourglassChokepoint.unity";
        public const string HourglassSource = "Training/assets/scene_hourglass8_roster.xml";
        public const string HourglassLayout = "Training/assets/hourglass8_roster_layout.json";

        /// <summary>Event 5: 8 athletes sprint 30 m through a 1.5 m walled hourglass chokepoint (scene_hourglass8_roster.xml).</summary>
        [MenuItem("PoOlympic/Events/Build Event 5 — The Hourglass Chokepoint")]
        public static string BuildHourglassChokepoint() =>
            BuildTrackRace(5, TrackRaceEvent.Mode.Hourglass, "HOURGLASS CHOKEPOINT", HourglassScene, DefaultRung2Brain, HourglassSource, HourglassLayout, 30f);

        public const string HudStyle = "Assets/_Project/UI/BroadcastHud.uss";

        /// <summary>Broadcast layer of an 8-athlete event scene: UI Toolkit BroadcastHud and BroadcastDirector.</summary>
        static BroadcastHud AddBroadcast(MonoBehaviour board, string title, string subtitle, int eventNum, string version, GameObject cam,
                                         BroadcastDirector.Kind kind, Vector3 forward)
        {
            var go = new GameObject("BroadcastHUD");
            var doc = go.AddComponent<UIDocument>();
            doc.panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>(MenuPanelSettings) ?? throw new FileNotFoundException(MenuPanelSettings);
            var hud = go.AddComponent<BroadcastHud>();
            hud.board = board;
            hud.title = title;
            hud.subtitle = subtitle;
            hud.eventNumber = eventNum;
            hud.version = version;
            hud.style = AssetDatabase.LoadAssetAtPath<StyleSheet>(HudStyle) ?? throw new FileNotFoundException(HudStyle);
            var bc = cam.GetComponent<BroadcastCamera>();
            var dir = cam.GetComponent<BroadcastDirector>() ?? cam.AddComponent<BroadcastDirector>();
            dir.board = board;
            dir.kind = kind;
            dir.forward = forward;
            dir.establishing = bc.offset;
            dir.lookHeight = bc.lookHeight;
            // features 2/3/5/6/7/10: tension meter, Cinemachine rig, impact FX, audio, per-athlete telemetry + overlays
            BroadcastFx.Install(hud, dir, UnityEngine.Object.FindObjectsByType<PolicyRunner>(FindObjectsInactive.Include));
            return hud;
        }

        /// <summary>HUD lane label: the zombie's lanes read Z&lt;n&gt;, GRANDMA's G&lt;n&gt; (roster prefixes Z&lt;k&gt;_ / G&lt;k&gt;_),
        /// MATT keeps the event's own label.</summary>
        /// <summary>The athlete's initial + the lane number ("M3", "Z3"): the letter on its chip (LaneNames).</summary>
        static string LaneLabel(string label, PolicyRunner r) => LaneNames.Relabel(r, label);

        static string BrainsLabel(string brainFile) =>
            $"v0 · {Path.GetFileNameWithoutExtension(brainFile)} + " +
            (brainFile == CrawlMattBrain ? $"{Path.GetFileNameWithoutExtension(CrawlZombieBrain)} + {Path.GetFileNameWithoutExtension(CrawlGrandmaBrain)} + {Path.GetFileNameWithoutExtension(CrawlKimBrain)} + {Path.GetFileNameWithoutExtension(CrawlTongBrain)}"
                : brainFile.StartsWith("hurdle_") ? string.Join(" + ", new[] { "zombie", "grandma", "kim" }.Select(b => Path.GetFileNameWithoutExtension(HurdleOr(b, $"{b}_rung2.onnx"))))
                : $"{Path.GetFileNameWithoutExtension(DefaultZombieRung2Brain)} + {Path.GetFileNameWithoutExtension(DefaultGrandmaRung2Brain)} + {Path.GetFileNameWithoutExtension(DefaultKimRung2Brain)}");

        public sealed class MeetScene
        {
            public Scene Scene;
            public GameObject Camera;
            public MjCubePool Pool;
            public MjBody FocusPelvis;
            public readonly System.Collections.Generic.List<(int lane, PolicyRunner runner)> Lanes = new();
        }

        /// <summary>
        /// Shared setup of every 8-athlete event scene: the event MJCF (lane origins from the stadium venue), camera + sun
        /// from the testbed, the render-only stadium snapped to venue lane `anchorLane` (turned by extraYawDeg), one
        /// PolicyRunner + bound MATT visual per lane, the cube pool. MuJoCo geoms are hidden except the pool cubes (the
        /// stadium draws the props). Focus pelvis = lane AthleteLane (the MuJoCo origin).
        /// </summary>
        public static MeetScene BuildMeetScene(string source, string layoutPath, int eventNum, int anchorLane, float extraYawDeg, string brainFile,
                                               System.Collections.Generic.Dictionary<string, string> bodyBrains = null,
                                               System.Collections.Generic.ICollection<string> parkedBodies = null)
        {
            if (EditorApplication.isPlaying) throw new InvalidOperationException("exit Play mode first");
            ParityHarness.SyncArtifacts();
            AthleteImport.SyncModel(layoutPath);
            var layout = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(Application.dataPath), layoutPath)));
            var meet = new MeetScene { Scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single) };
            var physics = AthleteImport.ImportIntoActiveScene(source);
            meet.Camera = CreateCameraAndSun(meet.Scene);
            PlaceStadium(meet.Scene, eventNum, anchorLane, extraYawDeg);

            var cubeMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/_Project/Environments/Materials/PoolCube.mat");
            foreach (var rend in physics.GetComponentsInChildren<Renderer>(true))
            {
                if (rend.GetComponent<MjGeom>() == null) continue;
                bool cube = rend.gameObject.name.StartsWith("cube");
                rend.enabled = cube;
                if (cube && cubeMat != null) rend.sharedMaterial = cubeMat;
            }
            // per-lane body (layout "body", tools/compose_mixed.py; default matt): its contract, brain and visual
            bodyBrains ??= new System.Collections.Generic.Dictionary<string, string> { { "matt", brainFile }, { "zombie", DefaultZombieRung2Brain },
                                                                                       { "grandma", DefaultGrandmaRung2Brain }, { "kim", DefaultKimRung2Brain },
                                                                                       { "tong", DefaultTongRung2Brain }, { "grandpa", DefaultGrandpaRung2Brain },
                                                                                       { "maya", DefaultMayaRung2Brain } };
            string BrainOf(string body) => bodyBrains.TryGetValue(body, out var b) ? b : brainFile;
            meet.Pool = new GameObject("CubePool").AddComponent<MjCubePool>();
            meet.Pool.poolSize = (int)layout["n_cubes"];
            var lanes = new GameObject("LaneLineup").AddComponent<LaneLineup>();
            lanes.physicsRoot = physics;
            lanes.pool = meet.Pool;
            lanes.focusLane = AthleteLane;
            lanes.broadcastCamera = meet.Camera.GetComponent<BroadcastCamera>();
            foreach (var l in layout["lanes"])
            {
                int k = (int)l["lane"];
                string prefix = (string)l["prefix"];
                string body = (string)l["body"] ?? "matt";
                if (parkedBodies != null && parkedBodies.Contains(body))
                {
                    // no brain for this event (TONG on the ramp): its physics stays switched off and it gets no lane
                    // entry, so LaneLineup falls back to MATT and the menu does not offer the body for this event
                    var parked = Array.Find(physics.GetComponentsInChildren<MjBody>(true), bd => bd.name == prefix + "pelvis");
                    if (parked != null) parked.gameObject.SetActive(false);
                    continue;
                }
                var (contractPath, visualPath, _) = BodyAssets(body);
                var o = l["origin"];
                var go = new GameObject($"Athlete_Lane{k + 1}_{body.ToUpperInvariant()}");
                var r = go.AddComponent<PolicyRunner>();
                r.contractJson = AssetDatabase.LoadAssetAtPath<TextAsset>(contractPath) ?? throw new FileNotFoundException(contractPath);
                r.brain = AssetDatabase.LoadAssetAtPath<ModelAsset>($"{ParityHarness.ModelsFolder}/Brains/{BrainOf(body)}") ?? throw new FileNotFoundException(BrainOf(body));
                r.brainSidecar = AssetDatabase.LoadAssetAtPath<TextAsset>($"{ParityHarness.ModelsFolder}/Brains/{BrainOf(body)}.json");
                r.athletePrefix = prefix;
                r.laneOriginX = (double)o[0];
                r.laneOriginY = (double)o[1];
                r.laneOriginZ = o[2] != null ? (double)o[2] : 0.0;
                r.startYawDeg = l["yaw_deg"] != null ? (double)l["yaw_deg"] : 0.0;
                r.cubeSlots = l["cubes"].Select(c => (int)c).ToArray();
                r.useStandardParityScript = false;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(visualPath) ?? throw new FileNotFoundException(visualPath);
                var visual = (GameObject)PrefabUtility.InstantiatePrefab(prefab, go.transform);
                visual.name = $"{body.ToUpperInvariant()}_Visual";
                visual.transform.SetPositionAndRotation(new Vector3((float)o[0], (float)o[2], (float)o[1]), VisualBinding.GltfToPlugin);
                var binder = visual.AddComponent<BoneBinder>();
                binder.Capture(physics.transform, prefix);
                var (pe, re) = binder.BindError();
                if (pe > 0.01f || re > 1f) throw new InvalidOperationException($"lane {k} bind error {pe * 1000f:F2} mm / {re:F2} deg");
                meet.Lanes.Add((k, r));
                var pelvis = Array.Find(physics.GetComponentsInChildren<MjBody>(true), bd => bd.name == prefix + "pelvis");
                lanes.entries.Add(new LaneLineup.Entry { lane = k, body = body, runner = r, pelvis = pelvis.gameObject });
                if (k == AthleteLane && (body == "matt" || meet.FocusPelvis == null)) meet.FocusPelvis = pelvis;   // MATT, else the lane's body
            }
            var cc = meet.Camera.GetComponent<Camera>();
            cc.nearClipPlane = 0.2f;
            cc.farClipPlane = 1000f;
            return meet;
        }

        public const string CatalogJson = "Assets/_Project/Data/Catalog/events_catalog.json";
        public const int CatalogEventCount = 16;

        public const string RubbleScene = "Assets/_Project/Scenes/Event_CrossCountryRubble.unity";
        public const string RubbleSource = "Training/assets/scene_rubble8_roster.xml";
        public const string RubbleLayout = "Training/assets/rubble8_roster_layout.json";
        public const string StairsScene = "Assets/_Project/Scenes/Event_StairClimb.unity";
        public const string StairsSource = "Training/assets/scene_stairs8_roster.xml";
        public const string StairsLayout = "Training/assets/stairs8_roster_layout.json";
        public const string HurdlesScene = "Assets/_Project/Scenes/Event_LowHurdleDash.unity";
        public const string HurdlesSource = "Training/assets/scene_hurdles8_roster.xml";
        public const string HurdlesLayout = "Training/assets/hurdles8_roster_layout.json";
        public const string SandpitScene = "Assets/_Project/Scenes/Event_SandpitLongJump.unity";
        public const string SandpitSource = "Training/assets/scene_sandpit8_roster.xml";
        public const string SandpitLayout = "Training/assets/sandpit8_roster_layout.json";

        /// <summary>Retained event number → built event scene (all 16 retained catalog events playable!).</summary>
        public static readonly System.Collections.Generic.Dictionary<int, string> EventScenePaths = new()
        {
            { 1, IronPedestalScene },       // official 8-runner heat
            { 5, HourglassScene },
            { 8, AllFoursScene },
            { 9, "Assets/_Project/Scenes/Event_InvertedSprint.unity" },
            { 10, SeesawScene },
            { 11, SlalomScene },
            { 12, SumoScene },
            { 13, SteepleScene },
            { 14, RampScene },
            { 15, RubbleScene },
            { 16, TugScene },
            { 17, StairsScene },
            { 19, "Assets/_Project/Scenes/Event_TerminalVelocity.unity" },
            { 20, HurdlesScene },
            { 21, SandpitScene },
            { 27, ResurrectionScene },
        };

        [MenuItem("PoOlympic/Events/Build All 16 Playable 8-Athlete Events + Menu")]
        public static void BuildPlayableEight()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(BuildIronPedestalHeat());
            sb.AppendLine(BuildHourglassChokepoint());
            sb.AppendLine(BuildTrackRace(8, TrackRaceEvent.Mode.AllFours, "30m ALL FOURS", AllFoursScene, DefaultRung2Brain, CrawlSource, CrawlLayout));
            sb.AppendLine(BuildTrackRace(9, TrackRaceEvent.Mode.Inverted, "INVERTED SPRINT", "Assets/_Project/Scenes/Event_InvertedSprint.unity", DefaultRung2Brain, InvertedSource, InvertedLayout));
            sb.AppendLine(BuildSeesawBridge());
            sb.AppendLine(BuildSlalom());
            sb.AppendLine(BuildSumoRingOut());
            sb.AppendLine(BuildTrackRace(13, TrackRaceEvent.Mode.Steeplechase, "STEEPLECHASE JOG", SteepleScene, DefaultRung2Brain));
            sb.AppendLine(BuildAlpineRamp());
            sb.AppendLine(BuildTrackRace(15, TrackRaceEvent.Mode.Dash, "CROSS-COUNTRY RUBBLE", RubbleScene, DefaultRung2Brain, RubbleSource, RubbleLayout, 26f));
            sb.AppendLine(BuildTugOfWar());
            sb.AppendLine(BuildTrackRace(17, TrackRaceEvent.Mode.Dash, "STADIUM STAIR CLIMB", StairsScene, DefaultRung2Brain, StairsSource, StairsLayout, 19f));
            sb.AppendLine(BuildTrackRace(19, TrackRaceEvent.Mode.Terminal, "TERMINAL VELOCITY", "Assets/_Project/Scenes/Event_TerminalVelocity.unity", DefaultRung2Brain));
            sb.AppendLine(BuildTrackRace(20, TrackRaceEvent.Mode.Dash, "LOW HURDLE DASH", HurdlesScene, DefaultRung2Brain, HurdlesSource, HurdlesLayout, 30f));
            sb.AppendLine(BuildTrackRace(21, TrackRaceEvent.Mode.Steeplechase, "SANDPIT LONG JUMP", SandpitScene, DefaultRung2Brain, SandpitSource, SandpitLayout, 23f));
            sb.AppendLine(BuildResurrectionDash());
            sb.AppendLine(BuildMainMenu());
            AssetDatabase.SaveAssets();
            Debug.Log("[BuildPlayableEight]\n" + sb);
        }

        public static void FixTugLightmapCli()
        {
            if (EditorApplication.isPlaying) throw new InvalidOperationException("exit Play mode first");
            var scene = EditorSceneManager.OpenScene(TugScene, OpenSceneMode.Single);
            var ls = AssetDatabase.LoadAssetAtPath<LightingSettings>("Assets/_Project/Environments/Art/Stadium/StadiumLighting.lighting")
                  ?? Lightmapping.lightingSettings;
            string dir = "Assets/_Project/Scenes/Event_TugOfWar";
            Lightmapping.Clear();
            Lightmapping.ClearLightingDataAsset();
            if (AssetDatabase.IsValidFolder(dir))
                AssetDatabase.DeleteAsset(dir);
            AssetDatabase.Refresh();

            // Clear GI flags & ensure clean Stadium URP lighting (realtime directional sun + skybox + ambient SH).
            // Verify: if ProgressiveCPU bake produces a valid >1MB lightmap use it; otherwise keep crisp realtime lighting.
            var origMapper = ls != null ? ls.lightmapper : LightingSettings.Lightmapper.ProgressiveGPU;
            if (ls != null)
            {
                ls.lightmapper = LightingSettings.Lightmapper.ProgressiveCPU;
                ls.bakedGI = true;
                Lightmapping.lightingSettings = ls;
            }
            bool bakedOk = Lightmapping.Bake();
            if (ls != null)
            {
                ls.lightmapper = origMapper;
                EditorUtility.SetDirty(ls);
            }
            var exr = Path.Combine(dir, "Lightmap-0_comp_light.exr");
            long exrBytes = File.Exists(exr) ? new FileInfo(exr).Length : 0;
            if (!bakedOk || exrBytes < 1_000_000)
            {
                Debug.LogWarning($"[FixTugLightmapCli] CPU lightmap bake invalid (ok={bakedOk}, bytes={exrBytes}); clearing baked GI so TugOfWar uses clean realtime lighting.");
                Lightmapping.Clear();
                Lightmapping.ClearLightingDataAsset();
                if (AssetDatabase.IsValidFolder(dir)) AssetDatabase.DeleteAsset(dir);
                if (ls != null)
                {
                    var rtLs = new LightingSettings { name = "TugRealtimeLighting", bakedGI = false, realtimeGI = false };
                    Lightmapping.lightingSettings = rtLs;
                }
            }
            else
            {
                Debug.Log($"[FixTugLightmapCli] Clean CPU lightmap baked: {exrBytes:N0} bytes");
            }
            StadiumLook.AthleteFill(scene);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
        }

        public static void RebuildEvent16TugOfWarCli()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(BuildTugOfWar());
            sb.AppendLine(BuildMainMenu());
            AssetDatabase.SaveAssets();
            BakeMissingLightmaps();
            var scene = EditorSceneManager.OpenScene(TugScene, OpenSceneMode.Single);
            StadiumLook.AthleteFill(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            Debug.Log("[RebuildEvent16TugOfWarCli]\n" + sb);
        }

        public static void RebuildEvent5HourglassCli()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(BuildHourglassChokepoint());
            sb.AppendLine(BuildMainMenu());
            AssetDatabase.SaveAssets();
            BakeMissingLightmaps();
            var scene = EditorSceneManager.OpenScene(HourglassScene, OpenSceneMode.Single);
            StadiumLook.AthleteFill(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            Debug.Log("[RebuildEvent5HourglassCli]\n" + sb);
        }

        public static void RebuildEvent10SeesawCli()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(BuildSeesawBridge());
            sb.AppendLine(BuildMainMenu());
            AssetDatabase.SaveAssets();
            BakeMissingLightmaps();
            var scene = EditorSceneManager.OpenScene(SeesawScene, OpenSceneMode.Single);
            StadiumLook.AthleteFill(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            Debug.Log("[RebuildEvent10SeesawCli]\n" + sb);
        }

        public static void RebuildEvent12SumoCli()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(BuildSumoRingOut());
            sb.AppendLine(BuildMainMenu());
            AssetDatabase.SaveAssets();
            BakeMissingLightmaps();
            var scene = EditorSceneManager.OpenScene(SumoScene, OpenSceneMode.Single);
            StadiumLook.AthleteFill(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            Debug.Log("[RebuildEvent12SumoCli]\n" + sb);
        }

        [MenuItem("PoOlympic/Events/Rebind Missing BoneBinders (All 16 Scenes)")]
        public static void RebindAllAthletesCli()
        {
            if (EditorApplication.isPlaying) throw new InvalidOperationException("exit Play mode first");
            var report = new System.Text.StringBuilder();
            foreach (var scenePath in EventScenePaths.Values.Distinct())
            {
                var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                var physics = scene.GetRootGameObjects().FirstOrDefault(g => g.name == AthleteImport.SceneRootName);
                if (physics == null) continue;
                int repaired = 0, total = 0;
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var r in root.GetComponentsInChildren<PolicyRunner>(true))
                    {
                        Transform vis = r.transform.Cast<Transform>().FirstOrDefault(t => t.name.EndsWith("_Visual", StringComparison.OrdinalIgnoreCase));
                        if (vis == null)
                        {
                            var smr = r.GetComponentInChildren<SkinnedMeshRenderer>(true);
                            vis = smr != null && smr.transform.parent != null ? smr.transform.parent : null;
                        }
                        if (vis == null) continue;
                        var binder = vis.GetComponent<BoneBinder>() ?? vis.gameObject.AddComponent<BoneBinder>();
                        total++;
                        bool hasAllRefs = binder.bindings != null && binder.bindings.Count >= 16
                                          && binder.bindings.All(b => b != null && b.bone != null && b.body != null);
                        var (prePosErr, preRotErr) = hasAllRefs ? binder.BindError() : (999f, 999f);
                        float maxOff = hasAllRefs
                            ? binder.bindings.Where(b => b != null).Select(b => b.offsetPos.magnitude).DefaultIfEmpty(999f).Max()
                            : 999f;
                        bool broken = !hasAllRefs || prePosErr > 0.01f || preRotErr > 1f || maxOff > 0.02f;
                        if (!broken) continue;
                        vis.localScale = Vector3.one;
                        vis.SetPositionAndRotation(new Vector3((float)r.laneOriginX, 0f, (float)r.laneOriginY), VisualBinding.GltfToPlugin);
                        var pelvis = physics.GetComponentsInChildren<MjBody>(true).FirstOrDefault(b => b.name == r.athletePrefix + "pelvis");
                        var hips = vis.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Hips");
                        if (pelvis != null && hips != null)
                            vis.position += Vector3.up * (pelvis.transform.position.y - hips.position.y);
                        EditorUtility.SetDirty(vis);
                        binder.Capture(physics.transform, r.athletePrefix);
                        var (pe, re) = binder.BindError();
                        if (pe > 0.01f || re > 1f)
                            throw new InvalidOperationException($"{Path.GetFileNameWithoutExtension(scenePath)} / {r.name}: post-snap bind error {pe * 1000f:F2} mm / {re:F2} deg");
                        EditorUtility.SetDirty(binder);
                        repaired++;
                    }
                }
                StadiumLook.AthleteFill(scene);
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                report.AppendLine($"{Path.GetFileNameWithoutExtension(scenePath)}: repaired={repaired}, totalBinders={total}");
            }
            AssetDatabase.SaveAssets();
            Debug.Log("[RebindAllAthletes]\n" + report);
        }

        [MenuItem("PoOlympic/Events/Reassign TONG Brains (Hurdles & Terrain)")]
        public static void ReassignTongBrainsCli()
        {
            if (EditorApplication.isPlaying) throw new InvalidOperationException("exit Play mode first");
            AssetDatabase.Refresh();
            var targetScenes = new System.Collections.Generic.Dictionary<string, string>
            {
                { HurdlesScene, "hurdle_tong.onnx" },
                { RubbleScene, "terrain_tong.onnx" },
                { StairsScene, "terrain_tong.onnx" },
                { SandpitScene, "terrain_tong.onnx" },
            };
            var sb = new System.Text.StringBuilder();
            foreach (var kv in targetScenes)
            {
                var scene = EditorSceneManager.OpenScene(kv.Key, OpenSceneMode.Single);
                var brain = AssetDatabase.LoadAssetAtPath<ModelAsset>($"{ParityHarness.ModelsFolder}/Brains/{kv.Value}");
                var sidecar = AssetDatabase.LoadAssetAtPath<TextAsset>($"{ParityHarness.ModelsFolder}/Brains/{kv.Value}.json");
                if (brain == null || sidecar == null)
                    throw new FileNotFoundException($"Missing asset for {kv.Value} (brain={brain != null}, sidecar={sidecar != null})");
                int updated = 0;
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var r in root.GetComponentsInChildren<PolicyRunner>(true))
                    {
                        bool isTong = r.name.EndsWith("_TONG", StringComparison.OrdinalIgnoreCase)
                                      || (!string.IsNullOrEmpty(r.athletePrefix) && r.athletePrefix.StartsWith("T", StringComparison.OrdinalIgnoreCase));
                        if (!isTong) continue;
                        r.brain = brain;
                        r.brainSidecar = sidecar;
                        EditorUtility.SetDirty(r);
                        updated++;
                    }
                }
                if (updated == 0)
                    throw new InvalidOperationException($"{Path.GetFileNameWithoutExtension(kv.Key)}: found 0 TONG PolicyRunners");
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                sb.AppendLine($"{Path.GetFileNameWithoutExtension(kv.Key)}: assigned {kv.Value} to {updated} TONG runner(s)");
            }
            AssetDatabase.SaveAssets();
            Debug.Log("[ReassignTongBrains]\n" + sb);
        }

        [MenuItem("PoOlympic/Events/Bake Missing Lightmaps (unbaked EventScenes)")]
        public static void BakeMissingLightmaps()
        {
            if (EditorApplication.isPlaying) throw new InvalidOperationException("exit Play mode first");
            int baked = 0;
            foreach (var scenePath in EventScenePaths.Values.Distinct())
            {
                var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                if (LightmapSettings.lightmaps.Length > 0) continue;
                StadiumShowcase.ApplyLightingSettings(scene);
                Debug.Log($"[BakeMissingLightmaps] Baking {scenePath}...");
                if (!Lightmapping.Bake())
                    throw new InvalidOperationException($"Lightmapping.Bake() failed for {scenePath}");
                EditorSceneManager.SaveScene(scene);
                baked++;
                Debug.Log($"[BakeMissingLightmaps] Done {scenePath} (lightmaps={LightmapSettings.lightmaps.Length})");
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[BakeMissingLightmaps] Finished baking {baked} scene(s).");
        }

        /// <summary>Stadium obstacle dressing (SourceArt/Stadium/build_venues.py: hurdles, rubble, steps, drop platform) is
        /// visual only and is not where the event's MuJoCo obstacles are (2026-12-12 audit: Events 15, 16, 17, 20 — 0 of
        /// 193 props had a physics twin), so runners went straight through it. The physics obstacles draw themselves
        /// (ColorMjGeoms), so hide every such prop inside the race corridor. Poles and rails (Events 10, 11) do sit on
        /// their physics twins and are kept. Returns the number hidden.</summary>
        public static int HidePhantomObstacles(TrackRaceEvent race)
        {
            var runners = race.runners.Select(r => r.runner).Where(r => r != null).ToArray();
            if (runners.Length == 0) return 0;
            float x0 = (float)runners.Min(r => r.laneOriginX), x1 = (float)runners.Max(r => r.laneOriginX);
            float z0 = (float)runners.Min(r => r.laneOriginY), z1 = (float)runners.Max(r => r.laneOriginY);
            bool back = race.mode == TrackRaceEvent.Mode.Inverted;
            var corridor = new Bounds();
            corridor.SetMinMax(new Vector3(back ? x0 - race.distance - 4f : x0 - 4f, -0.5f, z0 - 3.5f),
                               new Vector3(back ? x1 + 4f : x1 + race.distance + 4f, 6f, z1 + 3.5f));
            return HidePhantomObstacles(race.gameObject.scene, corridor, keepPolesAndRails: true);
        }

        public static int HidePhantomObstacles(Scene scene, Bounds corridor, bool keepPolesAndRails = false)
        {
            var stadium = scene.GetRootGameObjects().FirstOrDefault(g => g.name == "Stadium");
            if (stadium == null) return 0;
            var pattern = keepPolesAndRails
                ? @"^E\d+_(Hurdle|HurdleLeg|Rubble|Step|Platform|Landing|DropDeck|DropRamp|Gate|Wall|Barrier|Post|Arch|Crate|Cone|Block)(_|$)"
                : @"^E\d+_(Hurdle|HurdleLeg|Rubble|Step|Platform|Landing|DropDeck|DropRamp|Gate|Wall|Barrier|Post|Arch|Rail|Pole|Crate|Cone|Block)(_|$)";
            var phantom = new System.Text.RegularExpressions.Regex(pattern);
            int hidden = 0;
            foreach (var rend in stadium.GetComponentsInChildren<Renderer>(true))
            {
                if (!rend.enabled || !phantom.IsMatch(rend.name) || !rend.bounds.Intersects(corridor)) continue;
                rend.enabled = false;
                EditorUtility.SetDirty(rend);
                hidden++;
            }
            return hidden;
        }

        static void ColorMjGeoms(Func<string, bool> match, Material mat)
        {
            foreach (var g in UnityEngine.Object.FindObjectsByType<MjGeom>(FindObjectsInactive.Include))
            {
                if (!match(g.name) || !g.TryGetComponent<Renderer>(out var rend)) continue;
                rend.enabled = true;
                rend.sharedMaterial = mat;
            }
        }

        static Material StageMaterial(string assetName, Color color, float smoothness = 0.4f)
        {
            string path = $"Assets/_Project/Environments/Materials/{assetName}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat != null) return mat;
            mat = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = assetName };
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Smoothness", smoothness);
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        /// <summary>Build Settings: main menu (first = start scene, if built) → every built event scene
        /// (<see cref="EventScenePaths"/>).</summary>
        static int SetBuildScenes()
        {
            var list = new System.Collections.Generic.List<EditorBuildSettingsScene>();
            if (File.Exists(MainMenuScene)) list.Add(new EditorBuildSettingsScene(MainMenuScene, true));
            foreach (var path in EventScenePaths.Values) list.Add(new EditorBuildSettingsScene(path, true));
            EditorBuildSettings.scenes = list.ToArray();
            return list.Count;
        }

        public const string MainMenuScene = "Assets/_Project/Scenes/MainMenu.unity";
        public const string MenuUxml = "Assets/_Project/UI/MainMenu.uxml";
        public const string MenuTheme = "Assets/_Project/UI/PoOlympicTheme.tss";
        public const string MenuPanelSettings = "Assets/_Project/UI/PoOlympicPanelSettings.asset";

        /// <summary>
        /// Main menu: display the 16 catalogue events in order. Built events draw 8 entrants and run them in one 8-lane heat;
        /// events without a built scene remain visible as Coming Soon.
        /// UI Toolkit (MainMenu.uxml),
        /// portrait reference 1080 × 1920. Becomes the first scene in Build Settings.
        /// </summary>
        public static void PlayMainMenuCli()
        {
            EditorSceneManager.OpenScene("Assets/_Project/Scenes/MainMenu.unity", OpenSceneMode.Single);
            EditorApplication.delayCall += () => { EditorApplication.isPlaying = true; };
        }

        [MenuItem("PoOlympic/Events/Build Main Menu")]
        public static string BuildMainMenu()
        {
            if (EditorApplication.isPlaying) throw new InvalidOperationException("exit Play mode first");
            var panel = AssetDatabase.LoadAssetAtPath<PanelSettings>(MenuPanelSettings);
            if (panel == null)
            {
                panel = ScriptableObject.CreateInstance<PanelSettings>();
                AssetDatabase.CreateAsset(panel, MenuPanelSettings);
            }
            panel.themeStyleSheet = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>(MenuTheme) ?? throw new FileNotFoundException(MenuTheme);
            panel.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            panel.referenceResolution = new Vector2Int(1080, 1920);
            panel.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            panel.match = 1f;                                  // fit the portrait layout to the screen height
            EditorUtility.SetDirty(panel);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var cam = new GameObject("Main Camera") { tag = "MainCamera" }.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.047f, 0.071f, 0.125f);
            var go = new GameObject("MainMenu");
            var doc = go.AddComponent<UIDocument>();
            doc.panelSettings = panel;
            doc.visualTreeAsset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(MenuUxml) ?? throw new FileNotFoundException(MenuUxml);
            var menu = go.AddComponent<MainMenuController>();
            menu.columns = 4;
            var catalog = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(CatalogJson))["events"];
            int displayNumber = 0;
            foreach (var e in catalog.OrderBy(x => (int)x["number"]))
            {
                displayNumber++;
                int num = (int)e["number"];
                bool playable = EventScenePaths.TryGetValue(num, out var path);
                menu.events.Add(new MainMenuController.MenuEvent   // roster scenes: any lineup (LaneLineup)
                {
                    number = num, displayNumber = displayNumber, name = (string)e["name"], rules = (string)e["rules"],
                    brain = num == 1 ? "rung0" : (string)e["brain"],
                    scene = playable ? Path.GetFileNameWithoutExtension(path) : "",
                    lineup = null, bodies = playable ? SceneBodies(path) : Array.Empty<string>(), participants = Array.Empty<string>(),
                });
            }
            EditorSceneManager.SaveScene(scene, MainMenuScene);
            int n = SetBuildScenes();
            return $"{MainMenuScene}: {menu.events.Count} events numbered 01–16, 8 entrants per playable event in one heat; build scenes {n}";
        }

        /// <summary>Roster athletes (MeetLineup names) a built event scene holds, from its LaneLineup; a scene of
        /// another body only (e.g. mattbio = MATT's body with a stance brain) plays as MATT.</summary>
        static string[] SceneBodies(string scenePath)
        {
            var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            try
            {
                var lanes = scene.GetRootGameObjects().Select(g => g.GetComponent<LaneLineup>()).FirstOrDefault(l => l != null);
                if (lanes == null) return new string[0];
                var held = lanes.entries.Select(e => e.body.ToUpperInvariant()).Distinct().ToArray();
                var roster = MeetLineup.Roster.Where(a => held.Contains(a)).ToArray();
                return roster.Length > 0 ? roster : new[] { MeetLineup.Roster[0] };
            }
            finally { EditorSceneManager.CloseScene(scene, true); }
        }
    }
}
