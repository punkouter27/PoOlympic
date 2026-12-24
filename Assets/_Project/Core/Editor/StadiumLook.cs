using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace PoOlympic.Editor
{
    /// <summary>
    /// Unity half of the stadium realism pass (Blender half: SourceArt/Stadium/build_realism.py). Builds, once, the
    /// assets the user tunes by hand afterwards:
    ///   Settings/StadiumLook_Volume.asset   ACES tonemapping, bloom, colour adjustments, vignette
    ///   Materials/Sky_Stadium.mat           procedural sky
    ///   Prefabs/StadiumAtmosphere.prefab    StadiumAtmosphere (sky/fog/ambient) + global Volume + reflection probe +
    ///                                       4 floodlight banks on the roof's floodlight ring
    /// and dresses every placed stadium (EventScenes.PlaceStadium): atmosphere instance, flag wave, cauldron flicker,
    /// camera post-processing. Existing assets are kept, so Inspector tweaks survive scene rebuilds; use
    /// "Rebuild Stadium Look assets" to regenerate them. All render-only.
    /// </summary>
    public static class StadiumLook
    {
        const string ProfilePath = "Assets/_Project/Data/Settings/StadiumLook_Volume.asset";
        const string SkyPath = "Assets/_Project/Environments/Materials/Sky_Stadium.mat";
        public const string HdriPath = "Assets/_Project/Environments/Textures/Sky_Stadium_HDRI.exr";
        const string PrefabPath = "Assets/_Project/Environments/Prefabs/StadiumAtmosphere.prefab";

        [MenuItem("PoOlympic/Stadium/Apply HDRI Skybox")]
        public static string ApplyHdriSkybox()
        {
            var imp = AssetImporter.GetAtPath(HdriPath) as TextureImporter;
            if (imp == null)
            {
                AssetDatabase.ImportAsset(HdriPath, ImportAssetOptions.ForceSynchronousImport);
                imp = AssetImporter.GetAtPath(HdriPath) as TextureImporter;
            }
            if (imp == null) throw new FileNotFoundException("HDRI skybox not found", HdriPath);
            imp.textureShape = TextureImporterShape.Texture2D;
            imp.sRGBTexture = false;
            imp.mipmapEnabled = false;
            imp.wrapModeU = TextureWrapMode.Repeat;
            imp.wrapModeV = TextureWrapMode.Clamp;
            imp.maxTextureSize = 2048;
            imp.SaveAndReimport();

            var hdri = AssetDatabase.LoadAssetAtPath<Texture2D>(HdriPath);
            var mat = AssetDatabase.LoadAssetAtPath<Material>(SkyPath);
            var pano = Shader.Find("Skybox/Panoramic") ?? throw new InvalidOperationException("Skybox/Panoramic shader missing");
            if (mat == null)
            {
                mat = new Material(pano) { name = "Sky_Stadium" };
                AssetDatabase.CreateAsset(mat, SkyPath);
            }
            else if (mat.shader != pano)
            {
                mat.shader = pano;
            }
            mat.SetTexture("_MainTex", hdri);
            mat.SetFloat("_Mapping", 1f);
            mat.SetFloat("_ImageType", 0f);
            mat.SetFloat("_Exposure", 0.88f);
            mat.SetColor("_Tint", new Color(0.52f, 0.54f, 0.58f, 1f));
            mat.SetFloat("_Rotation", 0f);
            EditorUtility.SetDirty(mat);
            AssetDatabase.SaveAssets();
            string msg = $"applied HDRI skybox {HdriPath} -> {SkyPath}";
            Debug.Log("[StadiumLook] " + msg);
            return msg;
        }

        [MenuItem("PoOlympic/Stadium/Rebuild Stadium Look assets")]
        public static void RebuildAssets()
        {
            foreach (var p in new[] { PrefabPath, ProfilePath, SkyPath })
                AssetDatabase.DeleteAsset(p);
            EnsurePrefab();
            Debug.Log($"[StadiumLook] rebuilt {PrefabPath}, {ProfilePath}, {SkyPath}");
        }

        /// <summary>Apply the current code defaults to the EXISTING assets in place (keeps their GUIDs, so built scenes
        /// pick the change up without a rebuild).</summary>
        [MenuItem("PoOlympic/Stadium/Retune Stadium Look assets in place")]
        public static string Retune()
        {
            var p = AssetDatabase.LoadAssetAtPath<VolumeProfile>(ProfilePath);
            foreach (var c in p.components.ToArray()) { p.Remove(c.GetType()); UnityEngine.Object.DestroyImmediate(c, true); }
            FillProfile(p);
            var root = PrefabUtility.LoadPrefabContents(PrefabPath);
            try
            {
                UnityEngine.Object.DestroyImmediate(root.transform.Find("Floodlights").gameObject);
                AddFloodlights(root.transform);
                PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
            AssetDatabase.SaveAssets();
            return "retuned " + ProfilePath + ", " + PrefabPath;
        }

        /// <summary>Called by EventScenes.PlaceStadium on the fresh stadium instance.</summary>
        public static void Dress(GameObject stadium)
        {
            var prefab = EnsurePrefab();
            var atmo = (GameObject)PrefabUtility.InstantiatePrefab(prefab, stadium.scene);
            atmo.transform.SetParent(stadium.transform, false);
            atmo.GetComponent<StadiumAtmosphere>().Apply();

            foreach (var t in stadium.GetComponentsInChildren<Transform>(true))
            {
                if (t.name.StartsWith("Flag_") && t.GetComponent<FlagWave>() == null)
                    t.gameObject.AddComponent<FlagWave>();
                else if (t.name == "Cauldron_Flame" && t.GetComponent<FlameFlicker>() == null)
                {
                    var f = t.gameObject.AddComponent<FlameFlicker>();
                    var glow = new GameObject("FlameGlow").AddComponent<Light>();
                    glow.transform.SetParent(t, false);
                    glow.transform.localPosition = new Vector3(0f, 3f, 0f);
                    glow.type = LightType.Point;
                    glow.color = new Color(1f, 0.62f, 0.25f);
                    glow.range = 45f;
                    glow.shadows = LightShadows.None;
                    f.glow = glow;
                }
            }

            foreach (var root in stadium.scene.GetRootGameObjects())
                foreach (var cam in root.GetComponentsInChildren<Camera>(true))
                {
                    var data = cam.GetUniversalAdditionalCameraData();
                    data.renderPostProcessing = true;
                    if (!Application.isMobilePlatform && EditorUserBuildSettings.activeBuildTarget != BuildTarget.WebGL)
                    {
                        data.antialiasing = AntialiasingMode.TemporalAntiAliasing;
                        data.antialiasingQuality = AntialiasingQuality.High;
                        data.taaSettings.contrastAdaptiveSharpening = 0.25f;
                    }
                    else
                    {
                        data.antialiasing = AntialiasingMode.FastApproximateAntialiasing;
                    }
                }
            StadiumLighting(stadium);
            StadiumShowcase.Dress(stadium, false);        // screens go live when the broadcast layer is installed
        }

        // ---------------------------------------------------------------- outdoor daylight (open-air bowl)
        /// <summary>Sun of the open-air look: 45 deg up, rays travelling away from the broadcast camera (it looks down +z),
        /// so the athletes' camera-facing sides are lit and their shadows fall behind them, as long as they are tall.</summary>
        public static readonly Vector3 SunEuler = new(24f, 48f, 0f);
        public const float SunIntensity = 1.55f;
        public static readonly Color SunColor = new(1f, 0.84f, 0.62f);

        /// <summary>The closed-roof parts of the stadium glTF (SourceArt/Stadium/build_indoor.py) hidden by the daylight
        /// look: roof, ceiling, trusses, rigging, columns, the spot fixtures and their beam cones, the floodlight ring and
        /// the video cube that hangs from the rigging.</summary>
        static readonly System.Text.RegularExpressions.Regex RoofParts =
            new(@"^(Roof_|Ceiling_|Spot_Fixtures|Spot_Lenses|Light_Beams|Floodlight_Ring|VideoCube)");

        /// <summary>
        /// Outdoor daylight on a placed stadium (user 2026-12-06: "make the outdoor lighting more realistic"; reverses
        /// the closed-roof arena of 2026-09-28). One real sun is the only direct light: soft shadows at full strength,
        /// 45 deg up; the sky (skybox ambient, baked into the lightmaps and probes with the sun's bounce) does the fill.
        /// The roof parts are hidden (renderers off, objects kept), the indoor arena spots (Stadium/ArenaLights) and the
        /// roof-ring floodlights are removed or switched off, and the atmosphere goes outdoor. The static stadium is
        /// marked for static batching (flags + flame stay dynamic). Rebake each scene afterwards (StadiumShowcase.BakeOpenScene).
        /// </summary>
        public static int StadiumLighting(GameObject stadium)
        {
            int hidden = 0;
            foreach (var r in stadium.GetComponentsInChildren<Renderer>(true))
                if (RoofParts.IsMatch(r.name))
                {
                    r.enabled = false;
                    r.shadowCastingMode = ShadowCastingMode.Off;
                    hidden++;
                }

            foreach (var root in stadium.scene.GetRootGameObjects())
                foreach (var l in root.GetComponentsInChildren<Light>(true))
                    if (l.type == LightType.Directional && l.transform.parent == null)   // the scene's Sun (not a fill rig)
                    {
                        l.transform.rotation = Quaternion.Euler(SunEuler);
                        l.intensity = SunIntensity;
                        l.color = SunColor;
                        l.shadows = LightShadows.Soft;
                        l.shadowStrength = 1f;
                        RenderSettings.sun = l;
                        EditorUtility.SetDirty(l);
                    }

            var old = stadium.transform.Find("ArenaLights");
            if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);

            // the broadcast camera cleared to a solid navy under the roof; open-air, the sky is in frame above the stands
            foreach (var root in stadium.scene.GetRootGameObjects())
                foreach (var cam in root.GetComponentsInChildren<Camera>(true))
                    if (cam.CompareTag("MainCamera") && cam.clearFlags == CameraClearFlags.SolidColor)
                    {
                        cam.clearFlags = CameraClearFlags.Skybox;
                        EditorUtility.SetDirty(cam);
                    }

            var atmo = stadium.GetComponentInChildren<StadiumAtmosphere>(true);
            if (atmo != null)
            {
                var flood = atmo.transform.Find("Floodlights");
                if (flood != null) flood.gameObject.SetActive(false);
                atmo.indoor = false;
                atmo.Apply();
                EditorUtility.SetDirty(atmo);
            }

            foreach (var t in stadium.GetComponentsInChildren<Transform>(true))
            {
                bool animated = t.name.StartsWith("Flag_") || t.name == "Cauldron_Flame" || t.GetComponentInParent<Light>() != null
                                || t.GetComponent<StadiumAtmosphere>() != null;
                // OR-ed in: the GI flags StadiumShowcase.Dress set for the bake must survive a relight on its own
                GameObjectUtility.SetStaticEditorFlags(t.gameObject, animated ? 0 : GameObjectUtility.GetStaticEditorFlags(t.gameObject) |
                    StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic | StaticEditorFlags.ReflectionProbeStatic);
            }
            return hidden;
        }

        public const uint AthleteLayer = 1u << 1;               // URP rendering layer 1: athlete-only lights

        /// <summary>
        /// Athlete light rig (scene root AthleteFill) and the athlete rendering layer. History: under the closed-roof arena
        /// (near-vertical key, dim probes) six shadow-free fills were added here (2026-10-02 / 10-12 / 10-13: Fill_120,
        /// Fill_300, Fill_Up, Fill_30 on the athlete layer, Arena_45 / Arena_225 on the default layer). Together they
        /// were about 3x the key light and lit the athletes from every side, so nothing was ever in shade (user
        /// 2026-12-06: "why is it so bright, where are the shadows?"). In the outdoor daylight look the sky does that
        /// fill (skybox ambient, baked into the probes), so those lights are removed; the rig stays, empty, for any
        /// athlete-only light tuned by hand in a scene, and every athlete mesh still carries the athlete layer.
        /// </summary>
        public static int AthleteFill(UnityEngine.SceneManagement.Scene scene)
        {
            var rig = scene.GetRootGameObjects().FirstOrDefault(g => g.name == "AthleteFill");
            if (rig == null)
            {
                rig = new GameObject("AthleteFill");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(rig, scene);
            }
            foreach (var name in new[] { "Fill_120", "Fill_300", "Fill_Up", "Fill_30", "Arena_45", "Arena_225" })
            {
                var have = rig.transform.Find(name);
                if (have != null) UnityEngine.Object.DestroyImmediate(have.gameObject);
            }
            var athletes = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<SkinnedMeshRenderer>(true)).Cast<Renderer>()
                .Concat(scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<PodiumCeremony>(true))
                    .SelectMany(p => p.statueSlots).SelectMany(s => s.GetComponentsInChildren<MeshRenderer>(true))).ToArray();
            foreach (var r in athletes) { r.renderingLayerMask |= AthleteLayer; EditorUtility.SetDirty(r); }
            return athletes.Length;
        }

        /// <summary>Athlete light rig of every built scene brought up to date (removes the old fills; baked lighting untouched).</summary>
        [MenuItem("PoOlympic/Stadium/Update athlete fill lights (all scenes)")]
        public static string AthleteFillAllScenes()
        {
            var report = new System.Text.StringBuilder();
            foreach (var guid in AssetDatabase.FindAssets("t:Scene", new[] { "Assets/_Project/Scenes" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(path, UnityEditor.SceneManagement.OpenSceneMode.Single);
                if (!scene.GetRootGameObjects().Any(g => g.name == "AthleteFill")) continue;
                int n = AthleteFill(scene);
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
                UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene);
                report.Append($"{Path.GetFileNameWithoutExtension(path)}: {n}; ");
            }
            Debug.Log("[AthleteFill] " + report);
            return report.ToString();
        }

        /// <summary>Re-light every built scene that holds a placed stadium (outdoor daylight: StadiumLighting + athlete rig +
        /// lighting settings), without rebuilding it. Baked lighting is then stale: rebake each scene (StadiumShowcase.BakeOpenScene).</summary>
        [MenuItem("PoOlympic/Stadium/Apply outdoor daylight to all scenes")]
        public static string RelightAllScenes()
        {
            var report = new System.Text.StringBuilder();
            foreach (var guid in AssetDatabase.FindAssets("t:Scene", new[] { "Assets/_Project/Scenes" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(path, UnityEditor.SceneManagement.OpenSceneMode.Single);
                var stadium = scene.GetRootGameObjects().FirstOrDefault(g => g.name == "Stadium");
                if (stadium == null) continue;
                int n = StadiumLighting(stadium);
                AthleteFill(scene);
                StadiumShowcase.ApplyLightingSettings(scene);
                UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene);
                report.Append($"{Path.GetFileNameWithoutExtension(path)}: {n} roof parts hidden; ");
            }
            return report.ToString();
        }

        static GameObject EnsurePrefab()
        {
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (existing != null) return existing;
            Directory.CreateDirectory(Path.GetDirectoryName(PrefabPath));

            var root = new GameObject("StadiumAtmosphere");
            try
            {
                var atmo = root.AddComponent<StadiumAtmosphere>();
                atmo.skybox = EnsureSky();

                var vol = new GameObject("PostVolume").AddComponent<Volume>();
                vol.transform.SetParent(root.transform, false);
                vol.isGlobal = true;
                vol.sharedProfile = EnsureProfile();

                // one realtime capture at scene start (cheap on phones, no bake step), covering the bowl
                var probe = new GameObject("ReflectionProbe").AddComponent<ReflectionProbe>();
                probe.transform.SetParent(root.transform, false);
                probe.transform.localPosition = new Vector3(0f, 4f, 0f);
                probe.mode = ReflectionProbeMode.Realtime;
                probe.refreshMode = ReflectionProbeRefreshMode.OnAwake;
                probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;
                probe.size = new Vector3(260f, 80f, 200f);
                probe.resolution = 128;
                probe.hdr = true;

                AddFloodlights(root.transform);
                return PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        /// <summary>Four floodlight banks at the diagonal extremes of the roof's Floodlight_Ring (stadium-local).</summary>
        static void AddFloodlights(Transform parent)
        {
            var stadium = AssetDatabase.LoadAssetAtPath<GameObject>(EventScenes.StadiumAsset);
            var ring = stadium.GetComponentsInChildren<MeshFilter>(true).FirstOrDefault(m => m.name.StartsWith("Floodlight_Ring"))
                       ?? throw new MissingReferenceException("Floodlight_Ring not in " + EventScenes.StadiumAsset);
            var verts = ring.sharedMesh.vertices.Select(v => stadium.transform.InverseTransformPoint(ring.transform.TransformPoint(v))).ToArray();
            var banks = new GameObject("Floodlights").transform;
            banks.SetParent(parent, false);
            int k = 0;
            foreach (var (sx, sz) in new[] { (1f, 1f), (-1f, 1f), (-1f, -1f), (1f, -1f) })
            {
                var dir = new Vector2(sx, sz).normalized;
                var p = verts.OrderByDescending(v => v.x * dir.x + v.z * dir.y).First();
                var l = new GameObject($"Floodlight_{k++}").AddComponent<Light>();
                l.transform.SetParent(banks, false);
                // 3 m in from the ring and 2 m below it: a light ON the roof geometry blows the roof up to thousands
                // of times the scene brightness and bloom smears it over the whole frame
                var inward = new Vector3(-p.x, 0f, -p.z).normalized;
                p += inward * 3f + Vector3.down * 2f;
                l.transform.localPosition = p;
                l.transform.localRotation = Quaternion.LookRotation(new Vector3(0f, 0f, 0f) - p);
                l.type = LightType.Spot;
                l.spotAngle = 75f;
                l.innerSpotAngle = 45f;
                l.range = 180f;
                l.intensity = 35f;
                l.color = new Color(1f, 0.97f, 0.92f);
                l.shadows = LightShadows.None;
            }
        }

        static VolumeProfile EnsureProfile()
        {
            var p = AssetDatabase.LoadAssetAtPath<VolumeProfile>(ProfilePath);
            if (p != null) return p;
            Directory.CreateDirectory(Path.GetDirectoryName(ProfilePath));
            p = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(p, ProfilePath);
            FillProfile(p);
            return p;
        }

        [MenuItem("PoOlympic/Stadium/Retune Volume Profile Only")]
        public static string RetuneVolumeCli()
        {
            var p = AssetDatabase.LoadAssetAtPath<VolumeProfile>(ProfilePath);
            if (p == null) { EnsureProfile(); return "created " + ProfilePath; }
            foreach (var c in p.components.ToArray()) { p.Remove(c.GetType()); UnityEngine.Object.DestroyImmediate(c, true); }
            FillProfile(p);
            Debug.Log("[StadiumLook] retuned volume profile in place: " + ProfilePath);
            return "retuned " + ProfilePath;
        }

        static void FillProfile(VolumeProfile p)
        {
            var tm = Add<Tonemapping>(p);
            tm.mode.value = TonemappingMode.ACES;       // smooth highlight roll-off prevents blown-out whites
            var bloom = Add<Bloom>(p);
            bloom.threshold.value = 1.35f;
            bloom.intensity.value = 0.10f;
            bloom.scatter.value = 0.55f;
            bloom.highQualityFiltering.value = true;
            bloom.clamp.value = 8f;                     // no single hot pixel can flood the frame
            var ca = Add<ColorAdjustments>(p);
            ca.postExposure.value = -0.25f;
            ca.contrast.value = 8f;
            ca.saturation.value = 6f;
            var st = Add<SplitToning>(p);
            st.shadows.value = new Color(0.28f, 0.39f, 0.58f);
            st.highlights.value = new Color(1.0f, 0.87f, 0.64f);
            st.balance.value = 14f;
            var vig = Add<Vignette>(p);
            vig.intensity.value = 0.20f;
            vig.smoothness.value = 0.48f;

            EditorUtility.SetDirty(p);
            AssetDatabase.SaveAssets();
        }

        static T Add<T>(VolumeProfile p) where T : VolumeComponent
        {
            var c = p.Add<T>(true);
            c.name = typeof(T).Name;
            AssetDatabase.AddObjectToAsset(c, p);
            return c;
        }

        static Material EnsureSky()
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(SkyPath);
            if (m != null) return m;
            var hdri = AssetDatabase.LoadAssetAtPath<Texture2D>(HdriPath);
            var pano = Shader.Find("Skybox/Panoramic");
            if (hdri != null && pano != null)
            {
                m = new Material(pano) { name = "Sky_Stadium" };
                m.SetTexture("_MainTex", hdri);
                m.SetFloat("_Mapping", 1f);
                m.SetFloat("_ImageType", 0f);
                m.SetFloat("_Exposure", 0.88f);
                m.SetColor("_Tint", new Color(0.52f, 0.54f, 0.58f, 1f));
                m.SetFloat("_Rotation", 0f);
                AssetDatabase.CreateAsset(m, SkyPath);
                return m;
            }
            m = new Material(Shader.Find("Skybox/Procedural") ?? throw new InvalidOperationException("Skybox/Procedural shader missing"));
            m.SetFloat("_SunSize", 0.035f);
            m.SetFloat("_SunSizeConvergence", 6f);
            m.SetFloat("_AtmosphereThickness", 0.85f);
            m.SetColor("_SkyTint", new Color(0.52f, 0.6f, 0.72f));
            m.SetColor("_GroundColor", new Color(0.33f, 0.35f, 0.33f));
            m.SetFloat("_Exposure", 0.90f);
            AssetDatabase.CreateAsset(m, SkyPath);
            return m;
        }
    }
}
