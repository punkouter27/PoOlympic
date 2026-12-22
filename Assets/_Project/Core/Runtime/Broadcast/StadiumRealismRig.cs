using System.Collections.Generic;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Runtime display-only stadium realism pass (zero PhysX, zero scene edits):
    ///   - #11 Mondo rubber track PBR micro-grain texture + live weather roughness modulation
    ///   - #13 Rain puddles bound to PoOlympic/URP/FluidRipple driven by _PoRippleTex
    ///   - #14 Glass/acrylic barrier shader upgrade (PoOlympic/URP/RefractiveGlass)
    ///   - #15 Trackside pennant/cloth wind scale coupled to live WeatherPreset
    /// </summary>
    [DefaultExecutionOrder(140)]
    public sealed class StadiumRealismRig : MonoBehaviour
    {
        public static Texture2D SharedTrackMicroTex { get; private set; }
        public int PuddleCount => _puddles.Count;
        public static bool UsesPhysX => false;

        readonly List<GameObject> _puddles = new();
        readonly List<Renderer> _trackRenderers = new();
        readonly List<VerletClothRibbon> _ribbons = new();
        MaterialPropertyBlock _trackMpb;
        Material _puddleMat;
        Material _glassMat;
        static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
        static readonly int BumpMapId = Shader.PropertyToID("_DetailNormalMap");
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        void OnEnable()
        {
            GameSettings.Changed -= ApplyWeather;
            GameSettings.Changed += ApplyWeather;
            if (Application.isPlaying)
            {
                BuildOrGetTrackMicroTexture();
                BindStadiumVisuals();
                ApplyWeather();
            }
        }

        void OnDisable() => GameSettings.Changed -= ApplyWeather;

        /// <summary>Builds a deterministic 256x256 procedural Mondo rubber granule micro-grain texture (shared, zero churn).</summary>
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

        void BindStadiumVisuals()
        {
            _trackMpb ??= new MaterialPropertyBlock();
            _trackRenderers.Clear();
            _ribbons.Clear();
            var glassShader = Shader.Find("PoOlympic/URP/RefractiveGlass");

            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (r == null) continue;
                string n = r.gameObject.name;
                if (n.IndexOf("Track", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _trackRenderers.Add(r);
                }
                else if (glassShader != null &&
                         (n.IndexOf("Glass", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                          n.IndexOf("Acrylic", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                          n.IndexOf("Booth", System.StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    _glassMat ??= new Material(glassShader) { name = "PoGlass_Runtime" };
                    r.sharedMaterial = _glassMat;
                }
            }

            foreach (var rib in FindObjectsByType<VerletClothRibbon>(FindObjectsSortMode.None))
                if (rib != null) _ribbons.Add(rib);

            EnsurePuddles();
        }

        void EnsurePuddles()
        {
            if (_puddles.Count > 0) return;
            var rippleShader = Shader.Find("PoOlympic/URP/FluidRipple");
            if (rippleShader == null) return;
            _puddleMat ??= new Material(rippleShader) { name = "PoRainPuddle_Runtime" };

            Vector3[] coords = { new(-4f, 0.014f, -1.8f), new(3.5f, 0.014f, 1.4f), new(9.2f, 0.014f, -0.8f) };
            for (int i = 0; i < coords.Length; i++)
            {
                var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
                q.name = $"RainPuddle_{i:00}";
                q.transform.SetParent(transform, false);
                q.transform.position = coords[i];
                q.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                q.transform.localScale = new Vector3(4.5f, 2.8f, 1f);
                // Strictly zero PhysX (PhysXGuard compliance)
                var col = q.GetComponent<Collider>();
                if (col != null) Destroy(col);
                var mr = q.GetComponent<MeshRenderer>();
                mr.sharedMaterial = _puddleMat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                q.SetActive(false);
                _puddles.Add(q);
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
                _trackMpb.SetFloat(SmoothnessId, smoothness);
                if (SharedTrackMicroTex != null) _trackMpb.SetTexture(BumpMapId, SharedTrackMicroTex);
                if (weather == WeatherPreset.Rain) _trackMpb.SetColor(BaseColorId, new Color(0.55f, 0.20f, 0.18f, 1f));
                r.SetPropertyBlock(_trackMpb);
            }

            for (int i = 0; i < _ribbons.Count; i++)
                if (_ribbons[i] != null) _ribbons[i].windScale = windScale;
        }
    }
}
