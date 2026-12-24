using System;
using System.Collections.Generic;
using System.Linq;
using Mujoco;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Lane tags: the athlete's initial + the lane number (M3, Z4, G5, K6, T7), the letter on its chip everywhere (HUD,
    /// results, records). Scenes built before 2026-12-11 named MATT's lanes per event (L3 on the tracks, S3 on the
    /// turntable and in the gust gauntlet), so the same athlete read M, L or S: <see cref="Relabel"/> fixes them at load.
    /// Only the digits carry the lane (Gauntlet.LaneOf), so scoring does not depend on the letter.
    /// </summary>
    public static class LaneNames
    {
        /// <summary>Lane prefix initial for an athlete ('P' for GRANDPA to avoid colliding with GRANDMA's 'G').</summary>
        public static char InitialOf(string athlete)
        {
            if (string.IsNullOrEmpty(athlete)) return '?';
            return string.Equals(athlete, "GRANDPA", StringComparison.OrdinalIgnoreCase) ? 'P'
                : string.Equals(athlete, "MAYA", StringComparison.OrdinalIgnoreCase) ? 'Y'
                : char.ToUpperInvariant(athlete[0]);
        }

        /// <summary>"G8" for GRANDMA in lane 8; "P8" for GRANDPA; an empty slot (BYE) reads "–8".</summary>
        public static string Tag(string athlete, int lane) =>
            AgentElo.IsBye(athlete) ? $"–{lane}" : $"{InitialOf(athlete)}{lane}";

        /// <summary>A scene's lane name ("L3", "S3") with the runner's own initial ("M3"); any other name is kept.</summary>
        public static string Relabel(PolicyRunner r, string name) => r == null ? name : Relabel(name, Odds.BodyOf(r));

        /// <summary>The same with the athlete's name: also mends labels saved before lanes carried the initial (a record
        /// held by "L4" whose body is MATT reads "M4").</summary>
        public static string Relabel(string name, string athlete)
        {
            if (string.IsNullOrEmpty(athlete) || string.IsNullOrEmpty(name) || name.Length < 2 || !char.IsLetter(name[0])) return name;
            for (int i = 1; i < name.Length; i++) if (!char.IsDigit(name[i])) return name;
            return InitialOf(athlete) + name.Substring(1);
        }
    }

    /// <summary>An event whose lane list can drop the athletes LaneLineup switched off (roster scenes).</summary>
    public interface ILaneRoster
    {
        void DropInactiveLanes();
    }

    /// <summary>
    /// Roster event scenes (Training/tools/compose_mixed.py &lt;scene&gt; roster) hold EVERY roster body in every lane:
    /// MATT as L&lt;k&gt;_, the zombie as Z&lt;k&gt;_, same lane collision bits. Before MuJoCo compiles the scene (MjScene.Start),
    /// this keeps the body picked in the main menu (MeetLineup.Athletes; MATT when that body is missing) and switches
    /// off the others — runner, visual, physics bodies, their actuators and contact excludes — so the running model is
    /// compose(scene, lineup). Then each event drops the switched-off athletes and the camera follows the kept pelvis.
    /// A lane past the end of the lineup (a scene built with more lanes than <see cref="EventCompetition.HeatSize"/>,
    /// e.g. a 16-lane scene not yet rebuilt for 8-athlete events) has every body switched off, so an event never runs
    /// more athletes than the lineup holds.
    /// </summary>
    [DefaultExecutionOrder(-10000)]
    public sealed class LaneLineup : MonoBehaviour
    {
        [Serializable]
        public class Entry
        {
            public int lane;
            public string body;          // lower case (contract body)
            public PolicyRunner runner;
            public GameObject pelvis;    // root MjBody of this athlete in the physics scene
        }

        public List<Entry> entries = new();
        public GameObject physicsRoot;
        public MjCubePool pool;
        public BroadcastCamera broadcastCamera;
        public int focusLane = 3;
        [Tooltip("Randomly permute MeetLineup.Athletes across lanes on Awake (e.g. random 4v4 teams in Tug-of-War).")]
        public bool shuffleLanesOnAwake;
        /// <summary>Optional deterministic seed override for the next shuffled load (0 = random, auto-reset).</summary>
        public static int NextTestShuffleSeed;
        static int s_shuffleCounter;

        /// <summary>Body kept in each lane (after Awake).</summary>
        public string[] Kept { get; private set; } = new string[0];
        /// <summary>Original MeetLineup.Athletes index assigned to each lane.</summary>
        public int[] LaneSourceIndices { get; private set; } = Array.Empty<int>();

        void Awake()
        {
            int lanes = entries.Count == 0 ? 0 : entries.Max(e => e.lane) + 1;
            Kept = new string[lanes];
            int used = MeetLineup.Athletes.Length > 0 ? Math.Min(lanes, MeetLineup.Athletes.Length) : lanes;
            var perm = new int[used];
            for (int i = 0; i < used; i++) perm[i] = i;
            if (shuffleLanesOnAwake && used > 1)
            {
                int seedVal = NextTestShuffleSeed != 0
                    ? NextTestShuffleSeed
                    : (Environment.TickCount ^ (++s_shuffleCounter * 7919));
                NextTestShuffleSeed = 0;
                var rng = new System.Random(seedVal);
                for (int i = used - 1; i > 0; i--)
                {
                    int j = rng.Next(i + 1);
                    (perm[i], perm[j]) = (perm[j], perm[i]);
                }
            }
            LaneSourceIndices = perm;
            for (int k = used; k < lanes; k++)
                foreach (var e in entries.Where(e => e.lane == k))
                {
                    e.runner.gameObject.SetActive(false);
                    e.pelvis.SetActive(false);
                }
            for (int k = 0; k < used; k++)
            {
                int src = perm[k];
                string want = src < MeetLineup.Athletes.Length ? MeetLineup.Athletes[src].ToLowerInvariant() : "matt";
                if (!entries.Any(e => e.lane == k && e.body == want))   // MATT, else the lane's only body (Event 3: mattbio)
                    want = entries.Any(e => e.lane == k && e.body == "matt") ? "matt" : entries.First(e => e.lane == k).body;
                Kept[k] = want;
                foreach (var e in entries.Where(e => e.lane == k && e.body != want))
                {
                    e.runner.gameObject.SetActive(false);
                    e.pelvis.SetActive(false);
                }
            }
            // actuators / excludes / spatial tendons live outside the athlete trees: switch off those referencing inactive parts
            foreach (var a in physicsRoot.GetComponentsInChildren<MjActuator>(true))
                if (a.Joint != null && !a.Joint.gameObject.activeInHierarchy) a.gameObject.SetActive(false);
            foreach (var x in physicsRoot.GetComponentsInChildren<MjExclude>(true))
                if ((x.Body1 != null && !x.Body1.gameObject.activeInHierarchy) || (x.Body2 != null && !x.Body2.gameObject.activeInHierarchy))
                    x.gameObject.SetActive(false);
            foreach (var t in physicsRoot.GetComponentsInChildren<MjSpatialTendon>(true))
                if (t.ViapointsList != null && t.ViapointsList.Any(v => v.Site != null && !v.Site.gameObject.activeInHierarchy))
                    t.gameObject.SetActive(false);

            // Belt-and-suspenders: heal any missing/broken BoneBinder (prevents frozen T-pose after GLB re-exports)
            // and tighten athlete-to-athlete MuJoCo contact stiffness & clothing clearance (skip feet/toes to match RL training).
            foreach (var e in entries.Where(x => x.lane < used && x.body == Kept[x.lane]))
            {
                if (e.runner != null && physicsRoot != null)
                {
                    var binder = e.runner.GetComponentInChildren<BoneBinder>(true);
                    bool broken = binder == null || binder.bindings == null || binder.bindings.Count < 12
                                  || binder.bindings.Any(b => b == null || b.bone == null || b.body == null)
                                  || binder.bindings.Any(b => b.offsetPos.magnitude > 0.05f);
                    if (broken)
                    {
                        var smr = e.runner.GetComponentInChildren<SkinnedMeshRenderer>(true);
                        Transform visRoot = binder != null ? binder.transform
                                          : smr != null && smr.transform.parent != null ? smr.transform.parent
                                          : e.runner.transform.childCount > 0 ? e.runner.transform.GetChild(0)
                                          : e.runner.transform;
                        visRoot.localScale = Vector3.one;
                        visRoot.SetPositionAndRotation(new Vector3((float)e.runner.laneOriginX, 0f, (float)e.runner.laneOriginY), Quaternion.Euler(0f, 90f, 0f));
                        var pelvisBody = e.pelvis != null ? e.pelvis.GetComponent<MjBody>() : null;
                        var hipsBone = visRoot.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Hips");
                        if (pelvisBody != null && hipsBone != null)
                            visRoot.position += Vector3.up * (pelvisBody.transform.position.y - hipsBone.position.y);
                        binder ??= visRoot.gameObject.AddComponent<BoneBinder>();
                        binder.Capture(physicsRoot.transform, e.runner.athletePrefix);
                        Debug.Log($"[LaneLineup] Self-healed BoneBinder for {e.runner.name} ({binder.bindings.Count} bones)");
                    }
                }
                if (e.pelvis != null)
                {
                    foreach (var g in e.pelvis.GetComponentsInChildren<MjGeom>(true))
                    {
                        string gn = g.gameObject.name;
                        if (gn.IndexOf("foot", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            gn.IndexOf("toe", StringComparison.OrdinalIgnoreCase) >= 0)
                            continue;
                        bool core = gn.IndexOf("pelvis", StringComparison.OrdinalIgnoreCase) >= 0
                                 || gn.IndexOf("torso", StringComparison.OrdinalIgnoreCase) >= 0
                                 || gn.IndexOf("chest", StringComparison.OrdinalIgnoreCase) >= 0
                                 || gn.IndexOf("head", StringComparison.OrdinalIgnoreCase) >= 0;
                        g.Settings.Solver.SolRef.TimeConst = 0.01f;
                        g.Settings.Solver.SolRef.DampRatio = 1.0f;
                        g.Settings.Solver.SolImp.DMin = 0.95f;
                        g.Settings.Solver.SolImp.DMax = 0.99f;
                        g.Settings.Solver.SolImp.Width = 0.001f;
                        g.Settings.Solver.Margin = Mathf.Max(g.Settings.Solver.Margin, core ? 0.018f : 0.012f);
                    }
                }
            }

            foreach (var ev in FindObjectsByType<MonoBehaviour>().OfType<ILaneRoster>())
                ev.DropInactiveLanes();

            if (pool != null && (pool.runner == null || !pool.runner.gameObject.activeInHierarchy))
                pool.runner = entries.First(e => e.body == Kept[e.lane]).runner;
            if (broadcastCamera != null)
            {
                int lane = Mathf.Clamp(focusLane, 0, Math.Max(0, used - 1));
                var focus = entries.FirstOrDefault(e => e.lane == lane && e.body == Kept[lane]);
                if (focus != null) broadcastCamera.target = focus.pelvis.GetComponent<MjBody>();
            }
            Debug.Log($"[LaneLineup] {string.Join(" ", Kept.Select((b, k) => b == null ? $"-{k + 1}" : $"{char.ToUpperInvariant(b[0])}{k + 1}"))}");
        }
    }
}
