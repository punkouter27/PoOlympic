using UnityEngine;
using UnityEngine.SceneManagement;

namespace PoOlympic
{
    /// <summary>
    /// Render-only stadium look (sky, fog, ambient) applied to the scene's RenderSettings. Lives on the
    /// StadiumAtmosphere prefab (with the post-processing Volume, reflection probe and floodlights as children) so the
    /// values can be tuned in the Inspector instead of in code. Never touches physics.
    /// </summary>
    [ExecuteAlways]
    public sealed class StadiumAtmosphere : MonoBehaviour
    {
        static readonly int TrackRoughnessId = Shader.PropertyToID("_PoTrackRoughness");
        static readonly int WeatherHazeId = Shader.PropertyToID("_PoWeatherHaze");
        static readonly int GlassIorId = Shader.PropertyToID("_PoGlassIor");

        public Material skybox;
        [Range(0f, 2f)] public float ambientIntensity = 1.0f;
        public bool fog = true;
        public Color fogColor = new Color(0.72f, 0.78f, 0.86f);
        [Tooltip("Linear fog start/end (m): the skyline ring sits 420-700 m out, the park 95-355 m.")]
        public float fogStart = 180f;
        public float fogEnd = 950f;
        [Header("Indoor arena (closed roof, SourceArt/Stadium/build_indoor.py); off = outdoor daylight (2026-12-06)")]
        [Tooltip("Closed roof: ambient from the trilight colours below instead of the sky. Off: ambient from the skybox.")]
        public bool indoor = false;
        public Color indoorSky = new Color(0.34f, 0.34f, 0.36f);        // light bounced off the ceiling / rig
        public Color indoorEquator = new Color(0.30f, 0.29f, 0.28f);    // stands
        public Color indoorGround = new Color(0.20f, 0.19f, 0.17f);     // track + infield bounce

        void OnEnable()
        {
            GameSettings.Changed -= Apply;
            GameSettings.Changed += Apply;
            Apply();
        }
        void Start()
        {
            if (Application.isPlaying && GetComponent<StadiumRealismRig>() == null)
                gameObject.AddComponent<StadiumRealismRig>();
        }
        void OnDisable() => GameSettings.Changed -= Apply;
        void OnValidate() => Apply();

        public void Apply()
        {
            var weather = Application.isPlaying ? GameSettings.Weather : WeatherPreset.Clear;
            var lut = StadiumWeatherLut.Build(SceneManager.GetActiveScene().name, weather);
            PoOlympicLiveHub.LatestWeatherLut = lut;
            float ambScale = weather == WeatherPreset.Rain ? 0.76f : weather == WeatherPreset.Overcast ? 0.88f : weather == WeatherPreset.GoldenHour ? 0.92f : 1f;
            float effAmb = ambientIntensity * ambScale;

            if (skybox != null) RenderSettings.skybox = skybox;
            if (RenderSettings.skybox != null)
            {
                if (RenderSettings.skybox.HasProperty("_Tint") && RenderSettings.skybox.HasProperty("_MainTex"))
                {
                    RenderSettings.skybox.SetColor("_Tint", weather == WeatherPreset.GoldenHour ? new Color(0.78f, 0.54f, 0.38f, 1f)
                                                            : weather == WeatherPreset.Overcast ? new Color(0.44f, 0.47f, 0.52f, 1f)
                                                            : weather == WeatherPreset.Rain ? new Color(0.32f, 0.38f, 0.46f, 1f)
                                                            : new Color(0.52f, 0.54f, 0.58f, 1f));
                    RenderSettings.skybox.SetFloat("_Exposure", weather == WeatherPreset.Rain ? 0.72f
                                                              : weather == WeatherPreset.Overcast ? 0.88f
                                                              : weather == WeatherPreset.GoldenHour ? 1.05f
                                                              : 1.12f);
                }
                else if (RenderSettings.skybox.HasProperty("_AtmosphereThickness"))
                {
                    RenderSettings.skybox.SetFloat("_AtmosphereThickness", weather == WeatherPreset.GoldenHour ? 1.55f : weather == WeatherPreset.Rain ? 1.25f : 0.85f);
                    RenderSettings.skybox.SetColor("_SkyTint", weather == WeatherPreset.GoldenHour ? new Color(0.85f, 0.56f, 0.42f) : weather == WeatherPreset.Rain ? new Color(0.36f, 0.42f, 0.52f) : new Color(0.52f, 0.60f, 0.72f));
                    RenderSettings.skybox.SetFloat("_Exposure", weather == WeatherPreset.Rain ? 0.78f : weather == WeatherPreset.Overcast ? 0.92f : weather == WeatherPreset.GoldenHour ? 1.08f : 1.15f);
                }
            }

            if (Application.isPlaying && RenderSettings.sun != null)
            {
                var sun = RenderSettings.sun;
                switch (weather)
                {
                    case WeatherPreset.GoldenHour:
                        sun.transform.rotation = Quaternion.Euler(20f, 52f, 0f);
                        sun.color = new Color(1f, 0.78f, 0.52f);
                        sun.intensity = 2.65f;
                        break;
                    case WeatherPreset.Overcast:
                        sun.transform.rotation = Quaternion.Euler(50f, 35f, 0f);
                        sun.color = new Color(0.90f, 0.93f, 0.98f);
                        sun.intensity = 1.45f;
                        break;
                    case WeatherPreset.Rain:
                        sun.transform.rotation = Quaternion.Euler(48f, 35f, 0f);
                        sun.color = new Color(0.74f, 0.80f, 0.90f);
                        sun.intensity = 1.05f;
                        break;
                    default:
                        sun.transform.rotation = Quaternion.Euler(45f, 35f, 0f);
                        sun.color = new Color(1f, 0.95f, 0.88f);
                        sun.intensity = 2.20f;
                        break;
                }
            }

            if (indoor)
            {
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
                RenderSettings.ambientSkyColor = indoorSky * effAmb;
                RenderSettings.ambientEquatorColor = indoorEquator * effAmb;
                RenderSettings.ambientGroundColor = indoorGround * effAmb;
            }
            else
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Skybox;
            RenderSettings.ambientIntensity = effAmb;
            RenderSettings.fog = fog;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = weather == WeatherPreset.Rain ? Color.Lerp(fogColor, new Color(0.42f, 0.48f, 0.56f), 0.55f)
                                  : weather == WeatherPreset.Overcast ? Color.Lerp(fogColor, new Color(0.60f, 0.64f, 0.70f), 0.4f)
                                  : weather == WeatherPreset.GoldenHour ? Color.Lerp(fogColor, new Color(0.96f, 0.76f, 0.58f), 0.42f)
                                  : fogColor;
            RenderSettings.fogStartDistance = fogStart;
            RenderSettings.fogEndDistance = fogEnd * (weather == WeatherPreset.Rain ? 0.65f : weather == WeatherPreset.Overcast ? 0.82f : weather == WeatherPreset.GoldenHour ? 0.88f : 1f);
            Shader.SetGlobalFloat(TrackRoughnessId, lut.TrackRoughness);
            Shader.SetGlobalFloat(WeatherHazeId, lut.Haze01);
            Shader.SetGlobalFloat(GlassIorId, PoOlympicLiveHub.GlassBudget.Ior);

            if (Application.isPlaying)
            {
                var probe = GetComponentInChildren<ReflectionProbe>(true);
                if (probe != null && probe.enabled && probe.gameObject.activeInHierarchy)
                {
                    if (!Application.isMobilePlatform && GameSettings.Quality == QualityTier.High && probe.resolution < 256)
                        probe.resolution = 256;
                    probe.RenderProbe();
                }
            }
            DynamicGI.UpdateEnvironment();
        }
    }
}
