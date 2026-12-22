using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace PoOlympic.Editor
{
    /// <summary>
    /// Ingestion rules for the voice/SFX matrix files (VOX_* / SFX_* under <see cref="CharacterVoiceManifest.Root"/>):
    ///   name       [Prefix]_[EntityID]_[Emotion]_[01-05] (<see cref="VoiceMatrix.TryParse"/>), in the folder named
    ///              after its EntityID
    ///   container  .wav holding integer PCM (16/24/32-bit), or .ogg holding Vorbis
    ///   rate       48 000 Hz
    ///   loudness   −16 LUFS integrated (±<see cref="ToleranceLu"/> LU), true peak ≤ −1.0 dBTP (<see cref="LoudnessMeter"/>)
    /// A file that breaks a rule is logged as an error on import and is not used: the voice manifest keeps exists = false
    /// for it, so the game falls back to the procedural voice (VOX) or to nothing (SFX). WAVs are measured from their
    /// own samples; OGGs from the imported clip, decoded (the importer sets Decompress On Load for these files).
    /// PoOlympic › Audio › Normalize Selected VOX/SFX WAVs applies the gain that reaches −16 LUFS without passing −1 dBTP.
    /// </summary>
    public static class AudioIngestion
    {
        public const int SampleRate = 48000;
        public const double TargetLufs = -16.0;
        public const double ToleranceLu = 1.0;
        public const double MaxTruePeakDb = -1.0;

        public sealed class AudioData
        {
            public string Container = "";       // wav / ogg
            public string Codec = "";           // pcm / float / vorbis / opus / …
            public int SampleRate, Channels, BitsPerSample;
            public float[][] Samples;           // planar, ±1 (null when not decoded)
            public string Error = "";
        }

        public sealed class Result
        {
            public string Path = "";
            public readonly List<string> Errors = new();
            public readonly List<string> Warnings = new();
            public double Lufs = double.NaN, TruePeakDb = double.NaN;
            public int SampleRate;
            public string Codec = "";
            public bool Ok => Errors.Count == 0;
            public override string ToString() =>
                $"{System.IO.Path.GetFileName(Path)}: {(Ok ? "OK" : "REJECTED")} — {SampleRate} Hz {Codec}, {Lufs:0.0} LUFS, {TruePeakDb:0.0} dBTP" +
                (Errors.Count > 0 ? "\n  errors: " + string.Join("; ", Errors) : "") +
                (Warnings.Count > 0 ? "\n  warnings: " + string.Join("; ", Warnings) : "");
        }

        /// <summary>A file the rules cover: VOX_/SFX_ audio under the voice root.</summary>
        public static bool Covers(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith(CharacterVoiceManifest.Root + "/", StringComparison.Ordinal)) return false;
            string ext = System.IO.Path.GetExtension(assetPath).ToLowerInvariant();
            if (ext != ".wav" && ext != ".ogg" && ext != ".mp3" && ext != ".aif" && ext != ".aiff" && ext != ".flac") return false;
            string name = System.IO.Path.GetFileNameWithoutExtension(assetPath);
            return name.StartsWith("VOX_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("SFX_", StringComparison.OrdinalIgnoreCase);
        }

        // =========================================================================================== probing
        /// <summary>Parse a RIFF/WAVE file: format, rate, channels and (integer PCM or float) samples.</summary>
        public static AudioData ReadWav(byte[] b)
        {
            var d = new AudioData { Container = "wav" };
            if (b == null || b.Length < 12 || Encoding.ASCII.GetString(b, 0, 4) != "RIFF" || Encoding.ASCII.GetString(b, 8, 4) != "WAVE")
            { d.Error = "not a RIFF/WAVE file"; return d; }
            int pos = 12, format = 0, dataAt = -1, dataLen = 0, blockAlign = 0;
            while (pos + 8 <= b.Length)
            {
                string id = Encoding.ASCII.GetString(b, pos, 4);
                int len = BitConverter.ToInt32(b, pos + 4);
                int body = pos + 8;
                if (len < 0 || body + len > b.Length) len = Math.Max(0, b.Length - body);   // truncated last chunk
                if (id == "fmt " && len >= 16)
                {
                    format = BitConverter.ToUInt16(b, body);
                    d.Channels = BitConverter.ToUInt16(b, body + 2);
                    d.SampleRate = BitConverter.ToInt32(b, body + 4);
                    blockAlign = BitConverter.ToUInt16(b, body + 12);
                    d.BitsPerSample = BitConverter.ToUInt16(b, body + 14);
                    if (format == 0xFFFE && len >= 26) format = BitConverter.ToUInt16(b, body + 24);   // extensible: sub-format
                }
                else if (id == "data") { dataAt = body; dataLen = len; }
                pos = body + len + (len & 1);
            }
            d.Codec = format == 1 ? "pcm" : format == 3 ? "float" : format == 0 ? "" : $"format {format}";
            if (format == 0) { d.Error = "no fmt chunk"; return d; }
            if (dataAt < 0) { d.Error = "no data chunk"; return d; }
            if (d.Channels <= 0 || blockAlign <= 0) { d.Error = "bad channel layout"; return d; }
            int bytes = d.BitsPerSample / 8;
            bool pcm = format == 1 && (bytes == 2 || bytes == 3 || bytes == 4);
            bool flt = format == 3 && bytes == 4;
            if (!pcm && !flt) return d;                          // header known, samples not decodable here
            int frames = dataLen / blockAlign;
            d.Samples = new float[d.Channels][];
            for (int c = 0; c < d.Channels; c++) d.Samples[c] = new float[frames];
            for (int f = 0; f < frames; f++)
                for (int c = 0; c < d.Channels; c++)
                {
                    int o = dataAt + f * blockAlign + c * bytes;
                    d.Samples[c][f] = flt ? BitConverter.ToSingle(b, o)
                        : bytes == 2 ? BitConverter.ToInt16(b, o) / 32768f
                        : bytes == 3 ? ((b[o] | (b[o + 1] << 8) | (b[o + 2] << 16)) << 8 >> 8) / 8388608f
                        : BitConverter.ToInt32(b, o) / 2147483648f;
                }
            return d;
        }

        /// <summary>Read the codec and rate from an Ogg file's first packet (no decoding).</summary>
        public static AudioData ReadOggHeader(byte[] b)
        {
            var d = new AudioData { Container = "ogg" };
            if (b == null || b.Length < 28 || Encoding.ASCII.GetString(b, 0, 4) != "OggS") { d.Error = "not an Ogg file"; return d; }
            int segments = b[26], packet = 27 + segments;
            if (packet + 16 > b.Length) { d.Error = "truncated Ogg header"; return d; }
            if (b[packet] == 1 && Encoding.ASCII.GetString(b, packet + 1, 6) == "vorbis")
            {
                d.Codec = "vorbis";
                d.Channels = b[packet + 11];
                d.SampleRate = BitConverter.ToInt32(b, packet + 12);
            }
            else if (Encoding.ASCII.GetString(b, packet, 8) == "OpusHead")
            {
                d.Codec = "opus";
                d.Channels = b[packet + 9];
                d.SampleRate = BitConverter.ToInt32(b, packet + 12);       // the input rate; Opus always decodes at 48 k
            }
            else d.Codec = "unknown";
            return d;
        }

        /// <summary>Decode an imported clip (editor) into planar samples; null when its data cannot be read.</summary>
        public static float[][] DecodeClip(AudioClip clip)
        {
            if (clip == null || clip.samples <= 0 || clip.channels <= 0) return null;
            if (clip.loadState != AudioDataLoadState.Loaded && !clip.LoadAudioData()) return null;
            var inter = new float[clip.samples * clip.channels];
            if (!clip.GetData(inter, 0)) return null;
            var planar = new float[clip.channels][];
            for (int c = 0; c < clip.channels; c++)
            {
                planar[c] = new float[clip.samples];
                for (int i = 0; i < clip.samples; i++) planar[c][i] = inter[i * clip.channels + c];
            }
            return planar;
        }

        // =========================================================================================== rules
        /// <summary>Check one file against every rule. <paramref name="bytes"/>/<paramref name="decoded"/> override the
        /// file on disk / the imported clip (tests).</summary>
        public static Result Check(string assetPath, byte[] bytes = null, float[][] decoded = null, IReadOnlyList<string> roster = null)
        {
            var r = new Result { Path = assetPath ?? "" };
            string file = System.IO.Path.GetFileName(r.Path), name = System.IO.Path.GetFileNameWithoutExtension(r.Path);
            string ext = System.IO.Path.GetExtension(r.Path);

            if (!VoiceMatrix.TryParse(name, out var parsed, out var nameError)) r.Errors.Add($"name '{name}': {nameError}");
            else
            {
                string folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(r.Path) ?? "");
                if (folder != parsed.Entity) r.Errors.Add($"must sit in the folder '{parsed.Entity}/' (is in '{folder}/')");
                var ids = (roster ?? MeetLineup.Roster).Select(VoiceMatrix.EntityId);
                if (!ids.Contains(parsed.Entity)) r.Warnings.Add($"no roster athlete has EntityID {parsed.Entity}");
            }
            if (ext != ".wav" && ext != ".ogg") { r.Errors.Add($"'{ext}' is not allowed: .wav (PCM) or .ogg (Vorbis)"); return r; }

            if (bytes == null)
            {
                try { bytes = File.ReadAllBytes(r.Path); }
                catch (Exception e) { r.Errors.Add($"unreadable: {e.Message}"); return r; }
            }
            AudioData d = ext == ".wav" ? ReadWav(bytes) : ReadOggHeader(bytes);
            r.SampleRate = d.SampleRate;
            r.Codec = d.Codec;
            if (d.Error.Length > 0) { r.Errors.Add(d.Error); return r; }
            if (ext == ".wav" && d.Codec != "pcm") r.Errors.Add($"WAV must be integer PCM (is {d.Codec}{(d.Codec == "float" ? ": export as 16- or 24-bit" : "")})");
            if (ext == ".ogg" && d.Codec != "vorbis") r.Errors.Add($"OGG must be Vorbis (is {d.Codec})");
            if (d.SampleRate != SampleRate) r.Errors.Add($"sample rate {d.SampleRate} Hz (must be {SampleRate})");
            if (ext == ".wav" && d.Codec == "pcm" && CharacterVoiceSynth.IsPlaceholderWav(bytes)) r.Errors.Add("synth-baked placeholder, not a recording");

            var samples = decoded ?? d.Samples;
            if (samples == null && ext == ".ogg") samples = DecodeClip(AssetDatabase.LoadAssetAtPath<AudioClip>(r.Path));
            if (samples == null || samples.Length == 0 || samples[0].Length == 0)
            {
                r.Errors.Add("could not decode the audio to measure loudness" + (ext == ".ogg" ? " (reimport: the importer sets Decompress On Load)" : ""));
                return r;
            }
            r.Lufs = LoudnessMeter.IntegratedLufs(samples, d.SampleRate > 0 ? d.SampleRate : SampleRate);
            r.TruePeakDb = LoudnessMeter.TruePeakDb(samples);
            if (Math.Abs(r.Lufs - TargetLufs) > ToleranceLu)
                r.Errors.Add($"integrated loudness {r.Lufs:0.0} LUFS (must be {TargetLufs:0} ± {ToleranceLu:0.0}): run PoOlympic › Audio › Normalize Selected VOX/SFX WAVs");
            if (r.TruePeakDb > MaxTruePeakDb + 1e-6)
                r.Errors.Add($"true peak {r.TruePeakDb:0.00} dBTP (must be ≤ {MaxTruePeakDb:0.0})");
            return r;
        }

        // =========================================================================================== normalize
        /// <summary>The gain (dB) that brings a clip to −16 LUFS, reduced if needed so the true peak stays ≤ −1 dBTP.</summary>
        public static double NormalizationGainDb(double lufs, double truePeakDb)
        {
            if (double.IsNaN(lufs) || lufs <= LoudnessMeter.SilenceLufs) return 0.0;
            double gain = TargetLufs - lufs;
            if (truePeakDb + gain > MaxTruePeakDb) gain = MaxTruePeakDb - truePeakDb;
            return gain;
        }

        /// <summary>A PCM WAV (16/24-bit) of the planar samples.</summary>
        public static byte[] WriteWav(float[][] samples, int sampleRate, int bits)
        {
            int ch = samples.Length, frames = samples[0].Length, bytes = bits / 8;
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("RIFF"));
            w.Write(36 + frames * ch * bytes);
            w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)ch); w.Write(sampleRate);
            w.Write(sampleRate * ch * bytes); w.Write((short)(ch * bytes)); w.Write((short)bits);
            w.Write(Encoding.ASCII.GetBytes("data"));
            w.Write(frames * ch * bytes);
            for (int f = 0; f < frames; f++)
                for (int c = 0; c < ch; c++)
                {
                    double v = Math.Max(-1.0, Math.Min(1.0, samples[c][f]));
                    if (bytes == 2) w.Write((short)Math.Round(v * 32767.0));
                    else
                    {
                        int s = (int)Math.Round(v * 8388607.0);
                        w.Write((byte)(s & 0xFF)); w.Write((byte)((s >> 8) & 0xFF)); w.Write((byte)((s >> 16) & 0xFF));
                    }
                }
            return ms.ToArray();
        }

        /// <summary>CLI entry point: normalizes every .wav under CharacterVoiceManifest.Root to -16 LUFS / &lt;= -1 dBTP and rebuilds the manifest.</summary>
        public static void NormalizeAllVoiceWavsCli()
        {
            if (!Directory.Exists(CharacterVoiceManifest.Root))
            {
                Debug.Log("[AudioIngestion] voice folder missing: " + CharacterVoiceManifest.Root);
                return;
            }
            var report = new List<string>();
            foreach (var f in Directory.GetFiles(CharacterVoiceManifest.Root, "*.wav", SearchOption.AllDirectories))
            {
                string path = f.Replace('\\', '/');
                var d = ReadWav(File.ReadAllBytes(path));
                if (d.Codec != "pcm" || d.Samples == null) { report.Add($"{path}: skipped ({d.Codec} {d.Error})"); continue; }
                if (d.SampleRate != SampleRate) { report.Add($"{path}: skipped ({d.SampleRate} Hz)"); continue; }
                double lufs = LoudnessMeter.IntegratedLufs(d.Samples, d.SampleRate), tp = LoudnessMeter.TruePeakDb(d.Samples);
                double gain = NormalizationGainDb(lufs, tp);
                float k = (float)Math.Pow(10.0, gain / 20.0);
                foreach (var ch in d.Samples) for (int i = 0; i < ch.Length; i++) ch[i] *= k;
                File.WriteAllBytes(path, WriteWav(d.Samples, d.SampleRate, d.BitsPerSample == 16 ? 16 : 24));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var after = Check(path);
                report.Add($"{path}: {lufs:0.0} -> {after.Lufs:0.0} LUFS, {after.TruePeakDb:0.0} dBTP ({gain:+0.0;-0.0} dB) ok={after.Ok}");
            }
            Debug.Log("[AudioIngestion] CLI normalized:\n" + string.Join("\n", report));
            CharacterVoiceAssets.Rebuild();
        }

        [MenuItem("PoOlympic/Audio/Normalize Selected VOX-SFX WAVs (-16 LUFS, -1 dBTP)")]
        static void NormalizeSelected()
        {
            var report = new List<string>();
            foreach (var guid in Selection.assetGUIDs)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".wav", StringComparison.Ordinal)) continue;
                var d = ReadWav(File.ReadAllBytes(path));
                if (d.Codec != "pcm" || d.Samples == null) { report.Add($"{path}: skipped ({d.Codec} {d.Error}): only integer PCM WAVs"); continue; }
                if (d.SampleRate != SampleRate) { report.Add($"{path}: skipped ({d.SampleRate} Hz): resample to 48 kHz first"); continue; }
                double lufs = LoudnessMeter.IntegratedLufs(d.Samples, d.SampleRate), tp = LoudnessMeter.TruePeakDb(d.Samples);
                double gain = NormalizationGainDb(lufs, tp);
                float k = (float)Math.Pow(10.0, gain / 20.0);
                foreach (var ch in d.Samples) for (int i = 0; i < ch.Length; i++) ch[i] *= k;
                File.WriteAllBytes(path, WriteWav(d.Samples, d.SampleRate, d.BitsPerSample == 16 ? 16 : 24));
                AssetDatabase.ImportAsset(path);
                var after = Check(path);
                report.Add($"{path}: {lufs:0.0} → {after.Lufs:0.0} LUFS, {after.TruePeakDb:0.0} dBTP ({gain:+0.0;-0.0} dB){(after.Ok ? "" : " — still fails: " + string.Join("; ", after.Errors))}");
            }
            Debug.Log("[AudioIngestion] " + (report.Count == 0 ? "select VOX_/SFX_ WAV files first" : string.Join("\n", report)));
        }

        /// <summary>Import settings for matrix files, and the rules check after import.</summary>
        sealed class Importer : AssetPostprocessor
        {
            void OnPreprocessAudio()
            {
                if (!Covers(assetPath) || assetImporter is not AudioImporter importer) return;
                var s = importer.defaultSampleSettings;
                s.loadType = AudioClipLoadType.DecompressOnLoad;   // short one-shots; also lets the rules decode OGGs
                s.sampleRateSetting = AudioSampleRateSetting.PreserveSampleRate;
                importer.defaultSampleSettings = s;
                importer.loadInBackground = false;
            }

            static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
            {
                var mine = imported.Concat(moved).Where(Covers).ToList();
                if (mine.Count == 0) return;
                EditorApplication.delayCall += () =>
                {
                    foreach (var p in mine)
                    {
                        var r = Check(p);
                        if (!r.Ok) Debug.LogError($"[AudioIngestion] {r}", AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(p));
                        else if (r.Warnings.Count > 0) Debug.LogWarning($"[AudioIngestion] {r}");
                    }
                };
            }
        }
    }
}
