using System;
using System.Collections.Generic;
using System.IO;
using Mujoco;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PoOlympic.Editor
{
    /// <summary>
    /// C6 — the 8-lane testbed. Builds Testbed_Rung1.unity from the generated meet MJCF
    /// (Training/assets/scene_meet8.xml + meet8_layout.json): one PolicyRunner + bound MATT visual per lane, one shared
    /// 16-cube pool, and the camera / light / track / HUD look of Testbed_ZeroBrain. SetBrain puts a brain on every lane.
    /// </summary>
    public static class MeetTestbed
    {
        public const string ScenePath = "Assets/_Project/Scenes/Testbed_Rung1.unity";
        // Phase Z7: the same testbed as a mixed meet — MATT in lanes 0/2/4/6, the zombie in 1/3/5/7
        // (Training/tools/compose_mixed.py meet8 matt,zombie,…).
        public const string MixedScenePath = "Assets/_Project/Scenes/Testbed_Mixed.unity";
        public const string MixedSourceRelative = "Training/assets/scene_meet8_mzmzmzmz.xml";
        public const string MixedLayoutRelative = "Training/assets/meet8_mzmzmzmz_layout.json";

        [Serializable] class LaneLayout { public int lane; public string prefix; public string body; public double[] origin; public int[] cubes; }
        [Serializable] class Layout { public int n_lanes; public double lane_width; public int n_cubes; public LaneLayout[] lanes; }

        static string ProjectRoot => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        static Layout LoadLayout(string layoutRelative) =>
            JsonUtility.FromJson<Layout>(File.ReadAllText(Path.Combine(ProjectRoot, layoutRelative)));

        static string BodyOf(string body) => string.IsNullOrEmpty(body) ? "matt" : body;

        [MenuItem("PoOlympic/Build Testbed_Rung1 (8 lanes)")]
        public static string Build() => Build(AthleteImport.MeetSourceRelative, AthleteImport.MeetLayoutRelative, ScenePath, "v0 · rung 1 · G6");

        [MenuItem("PoOlympic/Build Testbed_Mixed (8 lanes, MATT + zombie)")]
        public static string BuildMixed() => Build(MixedSourceRelative, MixedLayoutRelative, MixedScenePath, "v0 · MATT + zombie · G6");

        /// <summary>8-lane testbed from a meet MJCF + lane table; every lane gets its layout body's contract and visual.</summary>
        public static string Build(string sourceRelative, string layoutRelative, string scenePath, string version)
        {
            if (EditorApplication.isPlaying) throw new InvalidOperationException("exit Play mode first");
            ParityHarness.SyncArtifacts();
            var layout = LoadLayout(layoutRelative);
            AthleteImport.SyncModel(layoutRelative);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var physics = AthleteImport.ImportIntoActiveScene(sourceRelative);

            // Look & feel copied from the zero-brain testbed (camera, light, render-only track, HUD).
            var src = EditorSceneManager.OpenScene(ParityHarness.TestbedScene, OpenSceneMode.Additive);
            GameObject Copy(string name)
            {
                var original = Array.Find(src.GetRootGameObjects(), g => g.name == name) ?? throw new MissingReferenceException(name);
                var clone = UnityEngine.Object.Instantiate(original);
                clone.name = name;
                SceneManager.MoveGameObjectToScene(clone, scene);
                return clone;
            }
            var cam = Copy("Main Camera");
            Copy("Sun");
            Copy("TrackVisual");
            var hudGo = Copy("TestbedHUD");
            EditorSceneManager.CloseScene(src, true);
            SceneManager.SetActiveScene(scene);

            // Physics geoms are simulation-only; cubes stay visible with the pool material.
            var cubeMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/_Project/Environments/Materials/PoolCube.mat");
            foreach (var rend in physics.GetComponentsInChildren<Renderer>(true))
            {
                if (rend.GetComponent<MjGeom>() == null) continue;
                bool cube = rend.gameObject.name.StartsWith("cube");
                rend.enabled = cube;
                if (cube && cubeMat != null) rend.sharedMaterial = cubeMat;
            }

            var runners = new List<PolicyRunner>();
            var pool = new GameObject("CubePool").AddComponent<MjCubePool>();
            pool.poolSize = layout.n_cubes;
            foreach (var l in layout.lanes)
            {
                var body = BodyOf(l.body);
                var (contractPath, visualPath, _) = EventScenes.BodyAssets(body);
                var go = new GameObject(body == "matt" ? $"Athlete_Lane{l.lane}" : $"Athlete_Lane{l.lane}_{body.ToUpperInvariant()}");
                var r = go.AddComponent<PolicyRunner>();
                r.contractJson = AssetDatabase.LoadAssetAtPath<TextAsset>(contractPath) ?? throw new FileNotFoundException(contractPath);
                r.athletePrefix = l.prefix;
                r.laneOriginX = l.origin[0];
                r.laneOriginY = l.origin[1];
                r.cubeSlots = l.cubes;
                r.holdDefaultPose = true; // until a brain is assigned (SetBrain)
                r.useStandardParityScript = false;
                runners.Add(r);

                var visual = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(visualPath), go.transform);
                visual.name = $"{body.ToUpperInvariant()}_Visual";
                // MuJoCo (x, y, z) sits on Unity (x, z, y) in the plug-in; the bind pose is captured in place.
                visual.transform.SetPositionAndRotation(new Vector3((float)l.origin[0], 0f, (float)l.origin[1]), VisualBinding.GltfToPlugin);
                var binder = visual.AddComponent<BoneBinder>();
                binder.Capture(physics.transform, l.prefix);
                var (p, rot) = binder.BindError();
                if (p > 0.01f || rot > 1f) throw new InvalidOperationException($"lane {l.lane} bind error {p * 1000f:F2} mm / {rot:F2}°");
            }
            pool.runner = runners[0];

            var mid = runners[layout.n_lanes / 2];
            var bc = cam.GetComponent<BroadcastCamera>();
            bc.target = Array.Find(physics.GetComponentsInChildren<MjBody>(true), b => b.name == mid.athletePrefix + "pelvis");
            bc.offset = new Vector3(-2.5f, 2.6f, -11f); // right-hand stand, slightly behind: all 8 lanes in a 9:16 frame
            var hud = hudGo.GetComponent<TestbedHud>();
            hud.runner = mid;
            hud.lanes = runners.ToArray();
            hud.cubes = pool;
            hud.title = "PoOlympics — Testbed · 8 lanes";
            hud.version = version;

            EditorSceneManager.SaveScene(scene, scenePath);
            Debug.Log($"[MeetTestbed] built {scenePath}: {runners.Count} lanes, {layout.n_cubes} pool cubes");
            return scenePath;
        }

        /// <summary>Assign one brain to every lane (holdDefaultPose off).</summary>
        public static void SetBrain(string brainFile)
        {
            foreach (var r in UnityEngine.Object.FindObjectsByType<PolicyRunner>()) SetBrain(r, brainFile);
        }

        static void SetBrain(PolicyRunner r, string brainFile)
        {
            r.brain = AssetDatabase.LoadAssetAtPath<ModelAsset>($"{ParityHarness.ModelsFolder}/Brains/{brainFile}")
                      ?? throw new FileNotFoundException($"brain {brainFile} not synced — PoOlympic › Parity › Sync Contract + Brains");
            r.brainSidecar = AssetDatabase.LoadAssetAtPath<TextAsset>($"{ParityHarness.ModelsFolder}/Brains/{brainFile}.json");
            r.holdDefaultPose = false;
            EditorUtility.SetDirty(r);
        }
    }
}
