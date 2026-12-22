using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PoOlympic.Editor
{
    /// <summary>
    /// Opens a scene and enters Play mode from the CLI (-executeMethod) or the Editor menu.
    /// Example:
    ///   Unity.exe -projectPath . -executeMethod PoOlympic.Editor.PlaySceneLauncher.OpenAndPlay [-scene MainMenu]
    /// </summary>
    public static class PlaySceneLauncher
    {
        public const string DefaultScenePath = EventScenes.MainMenuScene;
        public const string ScenesFolder = "Assets/_Project/Scenes";

        public static string ResolveScenePath(string[] args, Func<string, bool> exists = null)
        {
            string raw = FindSceneArg(args);
            if (string.IsNullOrWhiteSpace(raw))
                return DefaultScenePath;

            raw = raw.Trim().Replace('\\', '/');
            var fileExists = exists ?? File.Exists;

            if (raw.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) && fileExists(raw))
                return raw;

            if (raw.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                && !raw.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)
                && fileExists(raw + ".unity"))
                return raw + ".unity";

            return raw.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)
                ? $"{ScenesFolder}/{raw}"
                : $"{ScenesFolder}/{raw}.unity";
        }

        public static void OpenAndPlay()
        {
            OpenAndPlayScene(ResolveScenePath(Environment.GetCommandLineArgs()));
        }

        [MenuItem("PoOlympic/Play/Play Main Menu")]
        public static void PlayMainMenu() => OpenAndPlayScene(DefaultScenePath);

        [MenuItem("PoOlympic/Play/Open Facial Expression Lab")]
        public static void PlayFacialExpressionLab() => OpenAndPlayScene(FacialExpressionLabBuilder.ScenePath);

        public static void OpenAndPlayScene(string scenePath)
        {
            if (Application.isBatchMode)
            {
                Debug.LogWarning("[PlaySceneLauncher] Cannot enter Play mode in batchmode.");
                return;
            }

            if (EditorApplication.isPlaying)
            {
                Debug.LogWarning("[PlaySceneLauncher] Exit Play mode first.");
                return;
            }

            if (string.IsNullOrWhiteSpace(scenePath) || !File.Exists(scenePath))
            {
                Debug.LogError($"[PlaySceneLauncher] Scene not found: {scenePath}");
                return;
            }

            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            EditorApplication.delayCall += () => EditorApplication.EnterPlaymode();
        }

        static string FindSceneArg(string[] args)
        {
            if (args == null) return null;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.IsNullOrEmpty(arg)) continue;

                if (string.Equals(arg, "-scene", StringComparison.OrdinalIgnoreCase))
                    return i + 1 < args.Length ? args[i + 1] : null;

                if (arg.StartsWith("-scene=", StringComparison.OrdinalIgnoreCase))
                    return arg.Substring("-scene=".Length);
            }

            return null;
        }
    }
}
