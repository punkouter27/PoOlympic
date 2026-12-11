using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PoOlympic
{
    /// <summary>
    /// Simulation speed: the viewing speeds 0.5×, 1×, 2×, 4× (<see cref="GameSettings.SimSpeed"/>) and a headless
    /// fast-forward. Only how much simulated time passes per rendered frame changes:
    ///   - Time.fixedDeltaTime (5 ms, 200 Hz: ProjectSettings/TimeManager) is never touched, so MuJoCo (MjScene.
    ///     FixedUpdate) and the brains, which tick on those steps, run the very same step sequence at every speed;
    ///   - Time.timeScale = the speed, and Time.maximumDeltaTime (the most simulated time one frame may catch up,
    ///     0.1 s at 1×) scales with it, so 4× really is 4× on a 30 fps phone instead of silently capping at 3×;
    ///   - fast-forward: timeScale <see cref="FastForwardScale"/>, cameras off, audio paused, no frame cap, the frame
    ///     budget raised to <see cref="FastForwardMaxDelta"/> — the run goes as fast as the CPU steps it.
    ///     Start it with <see cref="SetFastForward"/>, or the command-line flag <see cref="CommandLineFlag"/>.
    /// A freeze (hit-stop, instant replay, pause: timeScale 0) stays a freeze; the code that ends it restores
    /// <see cref="EffectiveScale"/>, and so does every scene load (MeetLineup.Load clears a pause too).
    /// Not covered: event referees that keep their clocks with Time.deltaTime in Update (PhaseTime in the *Event
    /// scripts) are sampled once per rendered frame, so their decisions land on whichever physics step the frame ends on.
    /// </summary>
    public static class SimSpeedController
    {
        public static readonly float[] ViewingSpeeds = { 0.5f, 1f, 2f, 4f };
        public const float FastForwardScale = 20f;
        public const float BaseMaxDelta = 0.1f;
        public const float FastForwardMaxDelta = 1f;
        public const string CommandLineFlag = "-poolympic-fastforward";

        public static bool FastForward { get; private set; }

        /// <summary>The time scale the simulation should run at when not frozen.</summary>
        public static float EffectiveScale => FastForward ? FastForwardScale : GameSettings.SimSpeed;

        /// <summary>Most simulated time one frame may catch up at this scale (viewing: 0.1 s × speed; FF: 1 s).</summary>
        public static float MaxDeltaFor(float scale, bool fastForward) =>
            fastForward ? FastForwardMaxDelta : BaseMaxDelta * Mathf.Max(1f, scale);

        /// <summary>Physics steps that cover <paramref name="simSeconds"/> of simulated time: the same at every speed.</summary>
        public static long StepsFor(double simSeconds, float fixedDeltaTime) =>
            fixedDeltaTime <= 0f ? 0 : (long)System.Math.Round(simSeconds / fixedDeltaTime);

        /// <summary>Push the current speed into Time (keeps a freeze frozen).</summary>
        public static void Apply()
        {
            float scale = EffectiveScale;
            Time.maximumDeltaTime = MaxDeltaFor(scale, FastForward);
            if (Time.timeScale > 0f) Time.timeScale = scale;
        }

        static readonly List<Camera> _disabledCameras = new();
        static int _savedFrameRate, _savedVSync;
        static bool _savedAudioPause;

        public static void SetFastForward(bool on)
        {
            if (on == FastForward) return;
            FastForward = on;
            if (on)
            {
                _savedFrameRate = Application.targetFrameRate;
                _savedVSync = QualitySettings.vSyncCount;
                _savedAudioPause = AudioListener.pause;
                Application.targetFrameRate = -1;
                QualitySettings.vSyncCount = 0;
                AudioListener.pause = true;
                DisableCameras();
                SceneManager.sceneLoaded += OnSceneLoaded;
            }
            else
            {
                SceneManager.sceneLoaded -= OnSceneLoaded;
                foreach (var c in _disabledCameras) if (c != null) c.enabled = true;
                _disabledCameras.Clear();
                Application.targetFrameRate = _savedFrameRate;
                QualitySettings.vSyncCount = _savedVSync;
                AudioListener.pause = _savedAudioPause;
            }
            Apply();
        }

        static void OnSceneLoaded(Scene s, LoadSceneMode m) => DisableCameras();

        static void DisableCameras()
        {
            if (!Application.isPlaying) return;
            foreach (var c in Object.FindObjectsByType<Camera>(FindObjectsSortMode.None))
                if (c.enabled) { c.enabled = false; _disabledCameras.Add(c); }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            FastForward = false;
            _disabledCameras.Clear();
            Time.maximumDeltaTime = BaseMaxDelta;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void FromCommandLine()
        {
            foreach (var arg in System.Environment.GetCommandLineArgs())
                if (arg == CommandLineFlag) { SetFastForward(true); return; }
        }
    }
}
