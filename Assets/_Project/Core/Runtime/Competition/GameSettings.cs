using System;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Player options (PlayerPrefs, per device), edited in the settings sheet of the HudAnchors frame (menu and every
    /// event). Defaults keep the earlier rulings: no camera shake (user, 2026-09-30: "fast movements hurt my eyes"),
    /// real-time heats. Nothing here touches ctrl or the physics
    /// step size: SimSpeed is Time.timeScale, so a slowed heat is the same simulation watched slower.
    /// </summary>
    public static class GameSettings
    {
        /// <summary>Raised after any option changes (listeners re-read what they use).</summary>
        public static event Action Changed;

        // read every frame by the audio mix and the camera: cached, PlayerPrefs only on first read and on change
        static readonly System.Collections.Generic.Dictionary<string, float> Cache = new();
        static float F(string key, float def) =>
            Cache.TryGetValue(key, out var v) ? v : Cache[key] = PlayerPrefs.GetFloat("poolympic.set." + key, def);
        static bool B(string key, bool def) => F(key, def ? 1f : 0f) > 0.5f;
        static void Set(string key, float v) { Cache[key] = v; PlayerPrefs.SetFloat("poolympic.set." + key, v); Changed?.Invoke(); }
        static void Set(string key, bool v) => Set(key, v ? 1f : 0f);

        // ---- audio: a multiplier on ArenaAudio's own mix (the mixer snapshots keep doing the phase ducking)
        public static float VolMaster { get => F("vol", 1f); set => Set("vol", Mathf.Clamp01(value)); }

        // ---- display (unified CameraFx toggle + fine-grained accessors)
        public static bool CameraFx
        {
            get => B("cameraFx", true);
            set
            {
                Set("cameraFx", value);
                Set("tensionZoom", value);
                Set("marks", value);
                Set("focusBlur", value && !Application.isMobilePlatform);
            }
        }
        public static bool TensionZoom { get => B("tensionZoom", true); set => Set("tensionZoom", value); }
        public static bool FocusBlur { get => B("focusBlur", !Application.isMobilePlatform); set => Set("focusBlur", value); }
        public static bool ImpactMarks { get => B("marks", true); set => Set("marks", value); }

        /// <summary>Draw the MuJoCo collision shapes and contact forces over the athletes (ColliderXray). A developer
        /// view: always off in release builds (a save from a development build cannot switch it on).</summary>
        public static bool ColliderView { get => HudAnchors.DevTools && B("colliders", false); set => Set("colliders", value); }

        /// <summary>Phone vibration on body slams and cube hits, scaled by the contact force.</summary>
        public static bool Haptics { get => B("haptics", true); set => Set("haptics", value); }

        // ---- dev
        /// <summary>Per-heat action log (PolicyRunner → persistentDataPath/actions): every control tick of every lane.</summary>
        public static bool LogActions { get => B("logActions", Application.isEditor); set => Set("logActions", value); }

        /// <summary>The settings sheet's cycle (tap = next): real time first, then faster, then the slow look.</summary>
        public static readonly float[] Speeds = { 1f, 2f, 4f, 0.5f };
        static float _speed = 1f;
        /// <summary>Viewing speed of the simulation (this session only): 0.5, 1, 2 or 4 (SimSpeedController: the
        /// physics step never changes, only how much of it a frame shows).</summary>
        public static float SimSpeed
        {
            get => _speed;
            set
            {
                _speed = Mathf.Clamp(value, 0.1f, 4f);
                SimSpeedController.Apply();                            // not during a hit-stop: ImpactFx restores to the speed
                Changed?.Invoke();
            }
        }

        /// <summary>The next speed of <see cref="Speeds"/> (menu sheet: one item that cycles).</summary>
        public static void NextSpeed() => SimSpeed = Speeds[(Array.IndexOf(Speeds, _speed) + 1) % Speeds.Length];

        public static string SpeedLabel => SimSpeedController.FastForward ? "FF" : _speed == 1f ? "1×" : $"{_speed:0.##}×";

        // ---- weather & quality (#04, #16, Golden Hour)
        public static WeatherPreset Weather
        {
            get => (WeatherPreset)Mathf.Clamp(Mathf.RoundToInt(F("weather", 1f)), 0, 3);
            set => Set("weather", (int)value);
        }
        public static void NextWeather() => Weather = (WeatherPreset)(((int)Weather + 1) % 4);
        public static string WeatherLabel => Weather == WeatherPreset.GoldenHour ? "Golden Hour" : Weather.ToString();

        public static QualityTier Quality
        {
            get => (QualityTier)Mathf.Clamp(Mathf.RoundToInt(F("quality", 1f)), 0, 2);
            set => Set("quality", (int)value);
        }
        public static void NextQuality() => Quality = (QualityTier)(((int)Quality + 1) % 3);
        public static string QualityLabel => Quality.ToString();

        // ---- collision / brawl chaos knob (Calm=1, Normal=2, Chaos=3.5)
        public enum BrawlLevel { Calm, Normal, Chaos }
        public static BrawlLevel Brawl
        {
            get => (BrawlLevel)Mathf.Clamp(Mathf.RoundToInt(F("brawl", 1f)), 0, 2);
            set
            {
                Set("brawl", (int)value);
                CrowdContact.Aggression = value == BrawlLevel.Chaos ? 3.5f : value == BrawlLevel.Normal ? 2.0f : 1.0f;
            }
        }
        public static void NextBrawl() => Brawl = (BrawlLevel)(((int)Brawl + 1) % 3);
        public static string BrawlLabel => Brawl.ToString();

        /// <summary>Wipe the save: every world record, the demo season, and Elo ratings. Options stay.</summary>
        public static void ResetSave(System.Collections.Generic.IEnumerable<int> eventNumbers)
        {
            foreach (var ev in eventNumbers) Records.Clear(ev);
            DemoSeason.Reset();
            AgentElo.Reset();
            Changed?.Invoke();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Changed = null;
            Cache.Clear();
            _speed = 1f;
            Time.timeScale = 1f;
        }
    }
}
