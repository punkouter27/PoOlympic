using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace PoOlympic
{
    /// <summary>
    /// Comprehensive runtime display-only stadium realism pass (zero PhysX, zero runtime Instantiate/Destroy):
    ///   - #2  Volumetric additive floodlight shafts from stadium corners
    ///   - #8  Grounded per-foot soft contact shadow discs following every active athlete's feet
    ///   - #9  Cool sky rim directional light on AthleteLayer for silhouette pop
    ///   - #11 Mowed-turf PBR shader (PoOlympic/URP/StadiumSurface kind=0)
    ///   - #12 Mondo rubber track PBR shader (kind=1) + live weather roughness/puddle gloss
    ///   - #13 Textured PBR prop shaders: lacquered wood Seesaw (2), brushed steel Tug/fulcrum (3), clay Sumo (4), rope (5)
    ///   - #14 Soft fabric micro-detail & roughness tuning on athlete meshes
    ///   - #15 Animated HDR emissive LED ribbon boards framing the active venue + brighter jumbotron screens
    ///   - #17 Trackside timing totems, broadcast camera cranes & wind-animated corner flags
    ///   - #18 Glass VIP broadcast booths (PoRefractiveGlass.shader) + warm accent light strips
    ///   - #19 Pre-pooled turf/chalk dust burst ParticleSystems on hard impacts & foot plants
    ///   - #20 Live WeatherPreset integration (GoldenHour / Clear / Overcast / Rain puddles)
    /// </summary>
    [DefaultExecutionOrder(140)]
    public sealed class StadiumRealismRig : MonoBehaviour
    {
        public static Texture2D SharedTrackMicroTex { get; private set; }
        public int PuddleCount => _puddles.Count;
        public static bool UsesPhysX => false;

        const uint AthleteRenderingLayer = 1u << 1;

        readonly List<GameObject> _puddles = new();
        readonly List<Renderer> _trackRenderers = new();
        readonly List<VerletClothRibbon> _ribbons = new();
        readonly List<Transform> _flagCloth = new();
        readonly List<FootShadowTracker> _footShadows = new();
        readonly List<DustPoolSlot> _dustPool = new();
        readonly List<AthleteBurstTracker> _burstTrackers = new();

        MaterialPropertyBlock _trackMpb;
        Material _puddleMat;
        Material _glassMat;
        Material _ledMat;
        Material _beamMat;
        Material _contactShadowMat;
        Material _dustMat;
        Light _rimLight;
        int _dustCursor;

        static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
        static readonly int BumpMapId = Shader.PropertyToID("_DetailNormalMap");
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int SurfaceKindId = Shader.PropertyToID("_SurfaceKind");
        static readonly int UseTexAlbedoId = Shader.PropertyToID("_UseTexAlbedo");
        static readonly int StripeScaleId = Shader.PropertyToID("_StripeScale");
        static readonly int MetallicId = Shader.PropertyToID("_Metallic");
        static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        static readonly int IntensityId = Shader.PropertyToID("_Intensity");
        static Texture2D s_softDustTex;

        static Texture2D BuildOrGetSoftDustTexture()
        {
            if (s_softDustTex != null) return s_softDustTex;
            const int sz = 64;
            var tex = new Texture2D(sz, sz, TextureFormat.RGBA32, false) { name = "SoftDustPuff", wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[sz * sz];
            for (int y = 0; y < sz; y++)
                for (int x = 0; x < sz; x++)
                {
                    float dx = (x + 0.5f) / sz * 2f - 1f;
                    float dy = (y + 0.5f) / sz * 2f - 1f;
                    float r = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                    byte a = (byte)Mathf.RoundToInt(r * r * 255f);
                    px[y * sz + x] = new Color32(255, 245, 224, a);
                }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            s_softDustTex = tex;
            return tex;
        }

        sealed class FootShadowTracker
        {
            public Transform foot;
            public Transform disc;
            public MeshRenderer mr;
        }

        sealed class DustPoolSlot
        {
            public GameObject go;
            public ParticleSystem ps;
        }

        sealed class AthleteBurstTracker
        {
            public Transform pelvis;
            public Vector3 prevVel;
            public bool hasPrev;
            public float cooldown;
        }

        void OnEnable()
        {
            GameSettings.Changed -= ApplyWeather;
            GameSettings.Changed += ApplyWeather;
            if (Application.isPlaying)
            {
                BuildOrGetTrackMicroTexture();
                BindAndUpgradeStadiumVisuals();
                ApplyWeather();
            }
        }

        void OnDisable() => GameSettings.Changed -= ApplyWeather;

        /// <summary>Builds a deterministic 256x256 procedural Mondo rubber granule micro-grain texture (shared).</summary>
        public static Texture2D BuildOrGetTrackMicroTexture()
        {
            if (SharedTrackMicroTex != null) return SharedTrackMicroTex;
            const int sz = 256;
            var tex = new Texture2D(sz, sz, TextureFormat.RGBA32, true)
            {
                name = "MondoTrackMicroGrain",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
            };
            var px = new Color32[sz * sz];
            uint rng = 0x4D4F4E44u;
            for (int i = 0; i < px.Length; i++)
            {
                rng = rng * 1664525u + 1013904223u;
                byte g = (byte)(110 + ((rng >> 24) % 45));
                px[i] = new Color32(g, g, 238, 255);
            }
            tex.SetPixels32(px);
            tex.Apply(true, false);
            SharedTrackMicroTex = tex;
            return tex;
        }

        static Color ExtractBaseColor(Material src, Color fallback)
        {
            if (src == null) return fallback;
            if (src.HasProperty("baseColorFactor")) return src.GetColor("baseColorFactor");
            if (src.HasProperty("_BaseColor")) return src.GetColor("_BaseColor");
            if (src.HasProperty("_Color")) return src.GetColor("_Color");
            return fallback;
        }

        static Texture ExtractBaseTex(Material src)
        {
            if (src == null) return null;
            if (src.HasProperty("baseColorTexture")) { var t = src.GetTexture("baseColorTexture"); if (t != null) return t; }
            if (src.HasProperty("_BaseMap")) { var t = src.GetTexture("_BaseMap"); if (t != null) return t; }
            if (src.HasProperty("_MainTex")) { var t = src.GetTexture("_MainTex"); if (t != null) return t; }
            return null;
        }

        Material MakeSurfaceMat(Shader s, string matName, int kind, Color col, Texture baseTex, float smooth, float metal, float stripeScale = 1.0f)
        {
            var m = new Material(s) { name = matName };
            m.SetFloat(SurfaceKindId, kind);
            m.SetColor(BaseColorId, col);
            m.SetFloat(SmoothnessId, smooth);
            m.SetFloat(MetallicId, metal);
            m.SetFloat(StripeScaleId, stripeScale);
            if (baseTex != null)
            {
                m.SetTexture(BaseMapId, baseTex);
                m.SetFloat(UseTexAlbedoId, 1f);
            }
            else
            {
                m.SetFloat(UseTexAlbedoId, 0f);
            }
            return m;
        }

        void BindAndUpgradeStadiumVisuals()
        {
            _trackMpb ??= new MaterialPropertyBlock();
            _trackRenderers.Clear();
            _ribbons.Clear();
            var surfaceShader = Shader.Find("PoOlympic/URP/StadiumSurface");
            var glassShader = Shader.Find("PoOlympic/URP/RefractiveGlass");
            var ledShader = Shader.Find("PoOlympic/URP/LedRibbon");

            var matCache = new Dictionary<string, Material>();
            Material CachedSurface(string key, int kind, Color col, Texture tex, float smooth, float metal, float scale = 1f)
            {
                if (!matCache.TryGetValue(key, out var m))
                    matCache[key] = m = MakeSurfaceMat(surfaceShader, key, kind, col, tex, smooth, metal, scale);
                return m;
            }

            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (r == null) continue;
                string n = r.gameObject.name;

                // Track & Turf (#11, #12) — preserve original vibrant glTF terracotta red & emerald grass textures
                // while applying subtle micro-grain & weather roughness via MaterialPropertyBlock
                if (n.IndexOf("Track", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (n.IndexOf("Wear", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    _trackRenderers.Add(r);
                }
                // Textured PBR Event Props (#13)
                else if (surfaceShader != null && n.StartsWith("seesaw_deck", StringComparison.OrdinalIgnoreCase))
                {
                    r.sharedMaterial = CachedSurface("PoSeesawWood", 2, new Color(0.84f, 0.62f, 0.34f), null, 0.58f, 0.0f);
                }
                else if (surfaceShader != null && (n.StartsWith("seesaw_fulcrum", StringComparison.OrdinalIgnoreCase) ||
                                                   n.StartsWith("tug_drum", StringComparison.OrdinalIgnoreCase) ||
                                                   n.StartsWith("tug_capstan", StringComparison.OrdinalIgnoreCase) ||
                                                   n.StartsWith("tug_post", StringComparison.OrdinalIgnoreCase) ||
                                                   n.StartsWith("tug_flag_pole", StringComparison.OrdinalIgnoreCase)))
                {
                    r.sharedMaterial = CachedSurface("PoBrushedSteel", 3, new Color(0.62f, 0.66f, 0.72f), null, 0.68f, 0.85f);
                }
                else if (surfaceShader != null && n.StartsWith("sumo_dohyo", StringComparison.OrdinalIgnoreCase))
                {
                    r.sharedMaterial = CachedSurface("PoSumoClay", 4, new Color(0.86f, 0.78f, 0.62f), null, 0.14f, 0.0f);
                }
                else if (surfaceShader != null && n.StartsWith("Tug", StringComparison.OrdinalIgnoreCase) && r is LineRenderer lr)
                {
                    var col = ExtractBaseColor(lr.sharedMaterial, new Color(0.95f, 0.84f, 0.42f));
                    lr.sharedMaterial = CachedSurface($"PoRope_{col.GetHashCode()}", 5, col, null, 0.22f, 0.0f);
                }
                // Glass / VIP booth refractive shader (#14 / #18)
                else if (glassShader != null &&
                         (n.IndexOf("Glass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          n.IndexOf("Acrylic", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          n.IndexOf("Booth", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    _glassMat ??= new Material(glassShader) { name = "PoGlass_Runtime" };
                    r.sharedMaterial = _glassMat;
                }
                // Brighten Jumbotron / Screens (#15)
                else if (n.IndexOf("Screen_Live", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("VideoCube", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (r.sharedMaterial != null && r.sharedMaterial.HasProperty("_EmissionColor"))
                        r.sharedMaterial.SetColor("_EmissionColor", Color.white * 1.15f);
                }
            }

            // Soft fabric micro-detail on athletes (#14)
            var clothMpb = new MaterialPropertyBlock();
            clothMpb.SetFloat(SmoothnessId, 0.26f);
            if (SharedTrackMicroTex != null) clothMpb.SetTexture(BumpMapId, SharedTrackMicroTex);
            foreach (var smr in FindObjectsByType<SkinnedMeshRenderer>(FindObjectsSortMode.None))
            {
                if (smr != null && smr.gameObject.activeInHierarchy)
                {
                    smr.renderingLayerMask |= AthleteRenderingLayer;
                    smr.SetPropertyBlock(clothMpb);
                }
            }

            foreach (var rib in FindObjectsByType<VerletClothRibbon>(FindObjectsSortMode.None))
                if (rib != null) _ribbons.Add(rib);

            // Compute active event anchor center cleanly from live PolicyRunners
            Vector3 center = Vector3.zero;
            var runners = FindObjectsByType<PolicyRunner>(FindObjectsSortMode.None)
                .Where(x => x != null && x.gameObject.activeInHierarchy).ToArray();
            if (runners.Length > 0)
            {
                center = new Vector3(
                    runners.Average(x => (float)x.laneOriginX),
                    0f,
                    runners.Average(x => (float)x.laneOriginY));
            }

            EnsureRimLight();
            EnsurePuddles(center);
            EnsureContactShadows(runners);
            EnsureVolumetricBeams(center);
            EnsureVenueDressing(center, ledShader, glassShader);
            EnsureDustPool();
        }

        // #10 Cool sky rim light so athletes pop crisply from the track & turf
        void EnsureRimLight()
        {
            if (_rimLight != null) return;
            var go = new GameObject("AthleteRimLight");
            go.transform.SetParent(transform, false);
            go.transform.rotation = Quaternion.Euler(28f, -135f, 0f);
            _rimLight = go.AddComponent<Light>();
            _rimLight.type = LightType.Directional;
            _rimLight.color = new Color(0.68f, 0.84f, 1.0f);
            _rimLight.intensity = 0.22f;
            _rimLight.shadows = LightShadows.None;
            _rimLight.renderingLayerMask = (int)AthleteRenderingLayer;
        }

        // #13 / #20 Rain puddles bound to PoFluidRipple shader
        void EnsurePuddles(Vector3 center)
        {
            if (_puddles.Count > 0) return;
            var rippleShader = Shader.Find("PoOlympic/URP/FluidRipple");
            if (rippleShader == null) return;
            _puddleMat ??= new Material(rippleShader) { name = "PoRainPuddle_Runtime" };

            Vector3[] offsets = { new(-4f, 0.014f, -1.8f), new(3.5f, 0.014f, 1.4f), new(9.2f, 0.014f, -0.8f) };
            for (int i = 0; i < offsets.Length; i++)
            {
                var q = new GameObject($"RainPuddle_{i:00}");
                q.transform.SetParent(transform, false);
                q.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
                q.transform.position = center + offsets[i];
                q.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                q.transform.localScale = new Vector3(4.8f, 3.0f, 1f);
                var mr = q.AddComponent<MeshRenderer>();
                mr.sharedMaterial = _puddleMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                q.SetActive(false);
                _puddles.Add(q);
            }
        }

        // #8 Grounded per-foot soft contact shadows
        void EnsureContactShadows(PolicyRunner[] runners)
        {
            if (_footShadows.Count > 0) return;
            var sh = Shader.Find("PoOlympic/URP/ContactShadow") ?? Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) return;
            _contactShadowMat = new Material(sh) { name = "PoFootContactShadow" };
            if (_contactShadowMat.HasProperty(BaseColorId))
                _contactShadowMat.SetColor(BaseColorId, new Color(0f, 0f, 0f, 0.48f));
            var quad = Resources.GetBuiltinResource<Mesh>("Quad.fbx");

            foreach (var r in runners)
            {
                if (r.PelvisTransform != null)
                    _burstTrackers.Add(new AthleteBurstTracker { pelvis = r.PelvisTransform });

                foreach (var t in r.GetComponentsInChildren<Transform>(true))
                {
                    string tn = t.name;
                    if (!tn.EndsWith("LeftFoot", StringComparison.OrdinalIgnoreCase) &&
                        !tn.EndsWith("RightFoot", StringComparison.OrdinalIgnoreCase)) continue;
                    var disc = new GameObject($"FootShadow_{r.name}_{tn}");
                    disc.transform.SetParent(transform, false);
                    disc.AddComponent<MeshFilter>().sharedMesh = quad;
                    var mr = disc.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = _contactShadowMat;
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                    disc.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                    disc.transform.localScale = new Vector3(0.32f, 0.44f, 1f);
                    _footShadows.Add(new FootShadowTracker { foot = t, disc = disc.transform, mr = mr });
                }
            }
        }

        // #2 Volumetric stadium floodlight shafts framing the venue (delicate atmospheric glow)
        void EnsureVolumetricBeams(Vector3 center)
        {
            var sh = Shader.Find("PoOlympic/URP/VolumetricSmoke") ?? Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) return;
            _beamMat = new Material(sh) { name = "PoFloodlightBeam" };
            if (_beamMat.HasProperty(BaseColorId))
                _beamMat.SetColor(BaseColorId, new Color(1.0f, 0.86f, 0.60f, 0.018f));
            var cyl = Resources.GetBuiltinResource<Mesh>("Cylinder.fbx");

            Vector3[] corners =
            {
                center + new Vector3(-26f, 22f, 20f),
                center + new Vector3(26f, 22f, 20f),
                center + new Vector3(-26f, 22f, -20f),
                center + new Vector3(26f, 22f, -20f),
            };
            for (int i = 0; i < corners.Length; i++)
            {
                var go = new GameObject($"VolumetricBeam_{i:00}");
                go.transform.SetParent(transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = cyl;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = _beamMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                Vector3 target = center + new Vector3(i % 2 == 0 ? -4f : 4f, 0f, 4f);
                Vector3 mid = (corners[i] + target) * 0.5f;
                go.transform.position = mid;
                go.transform.up = (corners[i] - target).normalized;
                float len = Vector3.Distance(corners[i], target);
                go.transform.localScale = new Vector3(1.85f, len * 0.5f, 1.85f);
            }
        }

        // #15 LED Ribbon Boards + #17 Timing Totems, Camera Cranes, Corner Flags + #18 Glass VIP Booths
        void EnsureVenueDressing(Vector3 center, Shader ledShader, Shader glassShader)
        {
            var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            var cyl = Resources.GetBuiltinResource<Mesh>("Cylinder.fbx");
            var steelMat = MakeSurfaceMat(Shader.Find("PoOlympic/URP/StadiumSurface") ?? Shader.Find("Universal Render Pipeline/Lit"),
                "PoDressingSteel", 3, new Color(0.28f, 0.31f, 0.36f), null, 0.65f, 0.85f);

            // Animated HDR LED ribbon boards safely behind the far side of the event (never blocking camera or play)
            if (ledShader != null)
            {
                _ledMat = new Material(ledShader) { name = "PoLedRibbon_Mat" };
                for (int i = 0; i < 2; i++)
                {
                    var board = new GameObject($"LedRibbonBoard_{i}");
                    board.transform.SetParent(transform, false);
                    board.AddComponent<MeshFilter>().sharedMesh = cube;
                    var mr = board.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = _ledMat;
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                    board.transform.position = center + new Vector3(i == 0 ? -12f : 12f, 0.36f, 13.5f);
                    board.transform.localScale = new Vector3(16f, 0.58f, 0.14f);
                }
            }

            // 2 Timing Totems + 2 Camera Cranes + 2 Glass VIP Booths along far perimeter
            var goldUnlit = new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Standard")) { name = "PoGoldGlow" };
            if (goldUnlit.HasProperty(BaseColorId)) goldUnlit.SetColor(BaseColorId, new Color(1.15f, 0.90f, 0.25f, 1f));
            var redTally = new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Standard")) { name = "PoTallyRed" };
            if (redTally.HasProperty(BaseColorId)) redTally.SetColor(BaseColorId, new Color(2.4f, 0.25f, 0.2f, 1f));

            foreach (float sx in new[] { -10.5f, 10.5f })
            {
                // Timing Totem
                var totem = new GameObject(sx < 0 ? "TimingTotem_W" : "TimingTotem_E");
                totem.transform.SetParent(transform, false);
                totem.AddComponent<MeshFilter>().sharedMesh = cube;
                totem.AddComponent<MeshRenderer>().sharedMaterial = steelMat;
                totem.transform.position = center + new Vector3(sx, 1.25f, 12.5f);
                totem.transform.localScale = new Vector3(0.55f, 2.5f, 0.32f);

                var strip = new GameObject("TotemLed");
                strip.transform.SetParent(totem.transform, false);
                strip.AddComponent<MeshFilter>().sharedMesh = cube;
                strip.AddComponent<MeshRenderer>().sharedMaterial = goldUnlit;
                strip.transform.localPosition = new Vector3(0f, 0.2f, -0.54f);
                strip.transform.localScale = new Vector3(0.68f, 0.42f, 0.08f);

                // Glass VIP Booth (smoked architectural glass positioned cleanly behind far corridor)
                if (glassShader != null)
                {
                    if (_glassMat == null)
                    {
                        _glassMat = new Material(glassShader) { name = "PoGlass_Runtime" };
                        if (_glassMat.HasProperty(BaseColorId))
                            _glassMat.SetColor(BaseColorId, new Color(0.14f, 0.24f, 0.38f, 0.42f));
                    }
                    var booth = new GameObject(sx < 0 ? "VipBooth_W" : "VipBooth_E");
                    booth.transform.SetParent(transform, false);
                    booth.AddComponent<MeshFilter>().sharedMesh = cube;
                    var bmr = booth.AddComponent<MeshRenderer>();
                    bmr.sharedMaterial = _glassMat;
                    bmr.shadowCastingMode = ShadowCastingMode.Off;
                    booth.transform.position = center + new Vector3(sx * 1.9f, 1.3f, 18.5f);
                    booth.transform.localScale = new Vector3(4.2f, 2.2f, 2.0f);
                }

                // Broadcast Camera Crane
                var crane = new GameObject(sx < 0 ? "CameraCrane_W" : "CameraCrane_E");
                crane.transform.SetParent(transform, false);
                crane.AddComponent<MeshFilter>().sharedMesh = cyl;
                crane.AddComponent<MeshRenderer>().sharedMaterial = steelMat;
                crane.transform.position = center + new Vector3(sx * 0.6f, 1.6f, 14.5f);
                crane.transform.localScale = new Vector3(0.18f, 1.6f, 0.18f);

                var tally = new GameObject("TallyLed");
                tally.transform.SetParent(crane.transform, false);
                tally.AddComponent<MeshFilter>().sharedMesh = cube;
                tally.AddComponent<MeshRenderer>().sharedMaterial = redTally;
                tally.transform.localPosition = new Vector3(0f, 1.05f, 0f);
                tally.transform.localScale = new Vector3(1.1f, 0.18f, 1.1f);
            }

            // 4 Fluttering Corner Flags (kept well outside all event corridors)
            Color[] flagCols = { new(0.96f, 0.78f, 0.20f), new(0.18f, 0.62f, 1.0f), new(0.96f, 0.26f, 0.22f), new(0.22f, 0.85f, 0.56f) };
            Vector3[] fpos =
            {
                center + new Vector3(-14.0f, 0f, 12.0f), center + new Vector3(14.0f, 0f, 12.0f),
                center + new Vector3(-14.0f, 0f, -12.0f), center + new Vector3(14.0f, 0f, -12.0f),
            };
            for (int i = 0; i < 4; i++)
            {
                var pole = new GameObject($"CornerFlagPole_{i}");
                pole.transform.SetParent(transform, false);
                pole.AddComponent<MeshFilter>().sharedMesh = cyl;
                pole.AddComponent<MeshRenderer>().sharedMaterial = steelMat;
                pole.transform.position = fpos[i] + Vector3.up * 0.9f;
                pole.transform.localScale = new Vector3(0.05f, 0.9f, 0.05f);

                var cloth = new GameObject($"CornerFlagCloth_{i}");
                cloth.transform.SetParent(pole.transform, false);
                cloth.AddComponent<MeshFilter>().sharedMesh = cube;
                var fm = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard")) { name = $"FlagMat_{i}" };
                if (fm.HasProperty(BaseColorId)) fm.SetColor(BaseColorId, flagCols[i]);
                cloth.AddComponent<MeshRenderer>().sharedMaterial = fm;
                cloth.transform.localPosition = new Vector3(5.0f, 0.72f, 0f);
                cloth.transform.localScale = new Vector3(9.0f, 0.26f, 0.4f);
                _flagCloth.Add(cloth.transform);
            }
        }

        // #19 Pre-pooled lightweight turf/chalk dust burst particles (zero runtime Instantiate/Destroy)
        void EnsureDustPool()
        {
            if (_dustPool.Count > 0) return;
            var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Particles/Standard Unlit");
            if (sh == null) return;
            _dustMat = new Material(sh) { name = "PoDustBurstMat" };
            var dustTex = BuildOrGetSoftDustTexture();
            if (_dustMat.HasProperty(BaseMapId)) _dustMat.SetTexture(BaseMapId, dustTex);
            if (_dustMat.HasProperty("_MainTex")) _dustMat.SetTexture("_MainTex", dustTex);
            if (_dustMat.HasProperty("_Surface")) _dustMat.SetFloat("_Surface", 1f);
            _dustMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            _dustMat.DisableKeyword("_ALPHATEST_ON");
            _dustMat.SetOverrideTag("RenderType", "Transparent");
            _dustMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            _dustMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            _dustMat.SetInt("_ZWrite", 0);
            _dustMat.renderQueue = (int)RenderQueue.Transparent;
            if (_dustMat.HasProperty(BaseColorId))
                _dustMat.SetColor(BaseColorId, new Color(0.95f, 0.86f, 0.70f, 0.30f));

            for (int i = 0; i < 8; i++)
            {
                var go = new GameObject($"DustPool_{i:00}");
                go.transform.SetParent(transform, false);
                var ps = go.AddComponent<ParticleSystem>();
                var main = ps.main;
                main.playOnAwake = false;
                main.loop = false;
                main.startLifetime = 0.55f;
                main.startSpeed = 1.6f;
                main.startSize = 0.22f;
                main.gravityModifier = 0.35f;
                main.maxParticles = 24;
                var em = ps.emission;
                em.enabled = false;
                var shape = ps.shape;
                shape.shapeType = ParticleSystemShapeType.Hemisphere;
                shape.radius = 0.18f;
                var pr = go.GetComponent<ParticleSystemRenderer>();
                pr.sharedMaterial = _dustMat;
                pr.shadowCastingMode = ShadowCastingMode.Off;
                _dustPool.Add(new DustPoolSlot { go = go, ps = ps });
            }
        }

        void EmitDust(Vector3 pos, int count = 6)
        {
            if (_dustPool.Count == 0) return;
            var slot = _dustPool[_dustCursor++ % _dustPool.Count];
            slot.go.transform.position = pos + Vector3.up * 0.06f;
            slot.ps.Emit(count);
        }

        void LateUpdate()
        {
            if (!Application.isPlaying) return;
            float t = Time.time;
            float dt = Mathf.Max(0.001f, Time.deltaTime);

            // Animate corner flags cleanly with wind
            for (int i = 0; i < _flagCloth.Count; i++)
                if (_flagCloth[i] != null)
                    _flagCloth[i].localRotation = Quaternion.Euler(0f, Mathf.Sin(t * 4.2f + i * 1.1f) * 18f, Mathf.Cos(t * 6.5f + i) * 4f);

            // Update per-foot grounded contact shadows (#8)
            for (int i = 0; i < _footShadows.Count; i++)
            {
                var fs = _footShadows[i];
                if (fs.foot == null || fs.disc == null) continue;
                Vector3 fp = fs.foot.position;
                bool show = fs.foot.gameObject.activeInHierarchy && fp.y < 0.70f;
                if (fs.mr != null) fs.mr.enabled = show;
                if (show)
                {
                    float s = Mathf.Lerp(1.0f, 0.45f, Mathf.Clamp01(fp.y / 0.55f));
                    fs.disc.position = new Vector3(fp.x, 0.015f, fp.z);
                    fs.disc.localScale = new Vector3(0.32f * s, 0.44f * s, 1f);
                }
            }

            // Detect hard foot plants / shoves and trigger pooled dust bursts (#19)
            for (int i = 0; i < _burstTrackers.Count; i++)
            {
                var bt = _burstTrackers[i];
                if (bt.pelvis == null || !bt.pelvis.gameObject.activeInHierarchy) continue;
                bt.cooldown -= dt;
                Vector3 vel = bt.pelvis.position;
                if (bt.hasPrev)
                {
                    Vector3 curV = (bt.pelvis.position - bt.prevVel) / dt;
                    if (bt.cooldown <= 0f && curV.sqrMagnitude > 5.0f && bt.pelvis.position.y < 1.15f)
                    {
                        EmitDust(new Vector3(bt.pelvis.position.x, 0.02f, bt.pelvis.position.z), 4);
                        bt.cooldown = 0.75f;
                    }
                }
                bt.prevVel = vel;
                bt.hasPrev = true;
            }
        }

        public void ApplyWeather()
        {
            var weather = GameSettings.Weather;
            var lut = StadiumWeatherLut.Build(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name, weather);
            bool rain = weather == WeatherPreset.Rain && GameSettings.Quality != QualityTier.Mobile;
            float windScale = GameSettings.Quality == QualityTier.Mobile ? 0.5f
                            : weather == WeatherPreset.Rain ? 2.4f
                            : weather == WeatherPreset.Overcast ? 1.5f
                            : weather == WeatherPreset.GoldenHour ? 1.15f
                            : 1.0f;

            for (int i = 0; i < _puddles.Count; i++)
                if (_puddles[i] != null) _puddles[i].SetActive(rain);

            float smoothness = Mathf.Clamp01(1f - lut.TrackRoughness);
            for (int i = 0; i < _trackRenderers.Count; i++)
            {
                var r = _trackRenderers[i];
                if (r == null) continue;
                _trackMpb.Clear();
                _trackMpb.SetFloat(SmoothnessId, weather == WeatherPreset.Rain ? Mathf.Max(0.75f, smoothness) : 0.28f);
                if (SharedTrackMicroTex != null) _trackMpb.SetTexture(BumpMapId, SharedTrackMicroTex);
                if (weather == WeatherPreset.Rain) _trackMpb.SetColor(BaseColorId, new Color(0.55f, 0.20f, 0.18f, 1f));
                r.SetPropertyBlock(_trackMpb);
            }

            if (_ledMat != null)
                _ledMat.SetFloat(IntensityId, weather == WeatherPreset.Rain ? 3.2f : weather == WeatherPreset.GoldenHour ? 2.6f : 2.1f);

            for (int i = 0; i < _ribbons.Count; i++)
                if (_ribbons[i] != null) _ribbons[i].windScale = windScale;
        }
    }
}
