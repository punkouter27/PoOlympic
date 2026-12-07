using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace PoOlympic.Editor
{
    /// <summary>
    /// Voice manifest generator. Scans <see cref="CharacterVoiceManifest.Root"/> for every roster athlete × the 25
    /// matrix cells × VOX/SFX (<c>&lt;EntityID&gt;/VOX_&lt;EntityID&gt;_&lt;Emotion&gt;_&lt;01-05&gt;.wav|.ogg</c>), rewrites
    /// <c>voices.json</c> (exists flags; the <c>voice</c> profiles already in the file are kept, from any schema), binds the
    /// usable recordings into <c>Data/Resources/CharacterVoiceBank.asset</c> (and nothing else), and logs
    /// "VOX n of M, SFX n of M recorded; missing: …" plus every file it rejected or did not recognise. Runs from
    /// PoOlympic › Audio › Rebuild Voice Manifest, from the FX upgrade (BroadcastFx), and by itself whenever an audio
    /// file under the voice folder is imported, moved or deleted.
    ///
    /// Usable = the file exists, is not synth-baked (<see cref="CharacterVoiceSynth.PlaceholderMarker"/>) and passes the
    /// ingestion rules (<see cref="AudioIngestion"/>: name, PCM WAV / Vorbis OGG, 48 kHz, −16 LUFS, ≤ −1 dBTP). With both
    /// a .wav and an .ogg for one cell, the .wav is used and the duplicate reported.
    /// </summary>
    public static class CharacterVoiceAssets
    {
        public const string BankAssetPath = "Assets/_Project/Data/Resources/CharacterVoiceBank.asset";
        public const string ManifestPath = CharacterVoiceManifest.Root + "/voices.json";
        static readonly string[] AudioExtensions = { ".wav", ".ogg", ".mp3", ".aif", ".aiff", ".flac" };

        [MenuItem("PoOlympic/Audio/Rebuild Voice Manifest (voices.json)")]
        public static string RebuildMenu()
        {
            var (vox, sfx, total, _) = Rebuild();
            return $"voices.json: VOX {vox} of {total}, SFX {sfx} of {total} recorded";
        }

        /// <summary>Asset path of a cell's file with the given extension.</summary>
        public static string AssetPathOf(string characterId, VoiceMatrix.Prefix prefix, CharacterEmotion emotion, int tier, string ext = ".wav") =>
            $"{CharacterVoiceManifest.Root}/{VoiceMatrix.RelativePath(prefix, characterId, emotion, tier, ext)}";

        /// <summary>Rewrite voices.json and rebind the bank. Returns (VOX recorded, SFX recorded, cells per prefix, problems).</summary>
        public static (int vox, int sfx, int total, List<string> problems) Rebuild()
        {
            var problems = new List<string>();
            var profiles = File.Exists(ManifestPath) ? CharacterVoiceManifest.ReadVoiceProfiles(File.ReadAllText(ManifestPath)) : new Dictionary<string, CharacterVoiceManifest.Voice>();
            var expected = new HashSet<string>(StringComparer.Ordinal);

            string Recorded(string id, VoiceMatrix.Prefix prefix, CharacterEmotion e, int tier)
            {
                string found = null;
                foreach (var ext in VoiceMatrix.Extensions)
                {
                    string path = AssetPathOf(id, prefix, e, tier, ext);
                    expected.Add(path);
                    if (!File.Exists(path)) continue;
                    if (found != null) { problems.Add($"{path}: duplicate of {Path.GetFileName(found)} (the .wav is used)"); continue; }
                    var r = AudioIngestion.Check(path);
                    if (!r.Ok)
                    {
                        if (!r.Errors.Any(x => x.StartsWith("synth-baked", StringComparison.Ordinal))) problems.Add(r.ToString());
                        continue;
                    }
                    found = path;
                }
                return found?.Substring(CharacterVoiceManifest.Root.Length + 1);
            }

            var manifest = CharacterVoiceManifest.Build(MeetLineup.Roster, Recorded,
                id => profiles.TryGetValue(id, out var v) ? v : null,
                DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"));

            // audio under the voice folder that no cell claims: misnamed, wrong folder, unknown athlete, wrong format
            if (Directory.Exists(CharacterVoiceManifest.Root))
                foreach (var f in Directory.GetFiles(CharacterVoiceManifest.Root, "*.*", SearchOption.AllDirectories))
                {
                    string p = f.Replace('\\', '/');
                    if (!AudioExtensions.Contains(Path.GetExtension(p).ToLowerInvariant()) || expected.Contains(p)) continue;
                    var r = AudioIngestion.Check(p);
                    problems.Add($"{p}: not a cell of the matrix" + (r.Ok ? (r.Warnings.Count > 0 ? $" ({string.Join("; ", r.Warnings)})" : "") : $" ({string.Join("; ", r.Errors)})"));
                }

            // only touch the file when something but the timestamp changed (no churn on every import)
            string json = manifest.ToJson();
            string Strip(string s) => string.Join("\n", (s ?? "").Replace("\r\n", "\n").Split('\n').Where(x => !x.TrimStart().StartsWith("\"generated\"")));
            bool changed = !File.Exists(ManifestPath) || Strip(File.ReadAllText(ManifestPath)) != Strip(json);
            if (changed)
            {
                Directory.CreateDirectory(CharacterVoiceManifest.Root);
                File.WriteAllText(ManifestPath, json);
                AssetDatabase.ImportAsset(ManifestPath, ImportAssetOptions.ForceSynchronousImport);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(BankAssetPath));
            var bank = AssetDatabase.LoadAssetAtPath<CharacterVoiceBank>(BankAssetPath);
            if (bank == null)
            {
                bank = ScriptableObject.CreateInstance<CharacterVoiceBank>();
                AssetDatabase.CreateAsset(bank, BankAssetPath);
            }
            bank.manifest = AssetDatabase.LoadAssetAtPath<TextAsset>(ManifestPath);
            foreach (var c in manifest.characters)
            {
                var set = bank.GetOrAddSet(c.name);
                for (int i = 0; i < VoiceMatrix.CellCount; i++)
                {
                    var cell = c.cells[i];
                    set.vox[i] = cell.voxExists ? AssetDatabase.LoadAssetAtPath<AudioClip>($"{CharacterVoiceManifest.Root}/{cell.vox}") : null;
                    set.sfx[i] = cell.sfxExists ? AssetDatabase.LoadAssetAtPath<AudioClip>($"{CharacterVoiceManifest.Root}/{cell.sfx}") : null;
                }
            }
            bank.ReloadManifest();
            EditorUtility.SetDirty(bank);
            AssetDatabase.SaveAssets();

            int vox = manifest.RecordedCount(VoiceMatrix.Prefix.VOX), sfx = manifest.RecordedCount(VoiceMatrix.Prefix.SFX), total = manifest.CellCount();
            var missing = new List<string>();
            foreach (var c in manifest.characters)
                foreach (var e in CharacterVoiceManifest.EmotionOrder)
                {
                    int miss = Enumerable.Range(1, VoiceMatrix.TierCount).Count(t => !c.CellAt(e, t).voxExists);
                    if (miss > 0) missing.Add($"{c.entity} {e} ({miss})");
                }
            string summary = missing.Count == 0 ? "none" : string.Join(", ", missing);
            Debug.Log($"[VoiceManifest] VOX {vox} of {total}, SFX {sfx} of {total} recorded; VOX missing: {summary}" +
                      (changed ? $" — wrote {ManifestPath}" : ""));
            foreach (var p in problems) Debug.LogWarning($"[VoiceManifest] {p}");
            return (vox, sfx, total, problems);
        }

        /// <summary>Re-runs the generator when audio under the voice folder changes (cheap: a file scan).</summary>
        sealed class Watcher : AssetPostprocessor
        {
            static bool _queued;

            static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
            {
                bool Voice(string p) => p.StartsWith(CharacterVoiceManifest.Root + "/", StringComparison.Ordinal) &&
                                        AudioExtensions.Contains(Path.GetExtension(p).ToLowerInvariant());
                if (_queued || !imported.Concat(deleted).Concat(moved).Concat(movedFrom).Any(Voice)) return;
                _queued = true;
                EditorApplication.delayCall += () => { _queued = false; Rebuild(); };
            }
        }
    }
}
