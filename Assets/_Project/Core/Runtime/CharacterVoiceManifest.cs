using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// voices.json (schema po-voice-manifest/2, 2026-12-06), next to the recordings in
    /// <c>Assets/_Project/Environments/Audio/Characters/voices.json</c>: every roster athlete × the 5 × 5
    /// <see cref="VoiceMatrix"/> (emotion × intensity tier), each cell naming its voice line and its non-vocal effect
    /// by the deterministic asset names (<c>&lt;EntityID&gt;/VOX_&lt;EntityID&gt;_&lt;Emotion&gt;_&lt;01-05&gt;.wav</c>, same for SFX)
    /// with an exists flag, plus the athlete's procedural voice profile. One recording per cell (schema 1 had 5 takes
    /// per cell under other names; none were ever recorded).
    /// Written by the editor generator (PoOlympic › Audio › Rebuild Voice Manifest): exists is true only for a file that
    /// is a real recording (not synth-baked) and passes the ingestion rules. The runtime (<see cref="CharacterVoiceBank"/>)
    /// plays a VOX file only where the manifest says it exists, otherwise the procedural imitation; an SFX plays only
    /// when recorded.
    /// </summary>
    [Serializable]
    public class CharacterVoiceManifest
    {
        public const string Schema = "po-voice-manifest/2";
        public const string Root = "Assets/_Project/Environments/Audio/Characters";
        public const string Naming = "[Prefix]_[EntityID]_[Emotion]_[01-05]";
        /// <summary>Manifest emotion order (the matrix's), mapped onto <see cref="CharacterEmotion"/>.</summary>
        public static readonly CharacterEmotion[] EmotionOrder = VoiceMatrix.Emotions;

        [Serializable]
        public class Voice
        {
            public float pitchHz, formantScale, breath, rasp, vibratoHz, vibratoDepth, tempo, nasal;
            public string timbre = "";

            public static Voice From(CharacterVoiceSynth.VoiceProfile p) => new()
            {
                pitchHz = p.BaseF0, formantScale = p.FormantScale, breath = p.Breathiness, rasp = p.Grit,
                vibratoHz = p.VibratoHz, vibratoDepth = p.VibratoDepth, tempo = p.TempoScale, nasal = p.NasalBoost, timbre = p.Timbre,
            };

            public bool Valid => pitchHz > 20f && formantScale > 0.3f && tempo > 0.2f;

            public CharacterVoiceSynth.VoiceProfile ToProfile() =>
                new(pitchHz, formantScale, vibratoHz, vibratoDepth, rasp, breath, nasal, tempo, timbre);
        }

        [Serializable]
        public class Cell
        {
            public string emotion = "";
            public int tier;
            public string vox = "";
            public bool voxExists;
            public string sfx = "";
            public bool sfxExists;

            public string File(VoiceMatrix.Prefix p) => p == VoiceMatrix.Prefix.VOX ? vox : sfx;
            public bool Exists(VoiceMatrix.Prefix p) => p == VoiceMatrix.Prefix.VOX ? voxExists : sfxExists;
        }

        [Serializable]
        public class Character
        {
            public string id = "", name = "", entity = "";
            public Voice voice = new();
            /// <summary>25 cells in matrix order (<see cref="VoiceMatrix.CellIndex"/>).</summary>
            public Cell[] cells = Array.Empty<Cell>();

            public Cell CellAt(CharacterEmotion emotion, int tier)
            {
                int i = VoiceMatrix.CellIndex(emotion, tier);
                return cells != null && i < cells.Length ? cells[i] : null;
            }
        }

        public string schema = Schema, game = "PoOlympic", generated = "", root = Root, naming = Naming, fallback = "procedural";
        public string[] emotions = Array.Empty<string>();
        public int[] tiers = Array.Empty<int>();
        public Character[] characters = Array.Empty<Character>();

        // ------------------------------------------------------------------------------------------ queries
        public Character Find(string characterId)
        {
            string id = CharacterVoiceSynth.NormalizeId(characterId);
            foreach (var c in characters)
                if (c != null && string.Equals(c.name, id, StringComparison.OrdinalIgnoreCase)) return c;
            return null;
        }

        /// <summary>The manifest says this cell's VOX (or SFX) file is a usable recording.</summary>
        public bool Exists(string characterId, CharacterEmotion emotion, int tier, VoiceMatrix.Prefix prefix = VoiceMatrix.Prefix.VOX)
        {
            if (tier < 1 || tier > VoiceMatrix.TierCount) return false;
            var cell = Find(characterId)?.CellAt(emotion, tier);
            return cell != null && cell.Exists(prefix);
        }

        /// <summary>Parse voices.json (JsonUtility). Null when missing, unparsable or of another schema.</summary>
        public static CharacterVoiceManifest Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var m = JsonUtility.FromJson<CharacterVoiceManifest>(json);
                return m != null && m.schema == Schema && m.characters != null ? m : null;
            }
            catch (ArgumentException) { return null; }
        }

        [Serializable] class ProfilesOnly { public ProfileRow[] characters = Array.Empty<ProfileRow>(); }
        [Serializable] class ProfileRow { public string name = ""; public Voice voice; }

        /// <summary>The voice profiles of any voices.json, whatever its schema (so a schema change keeps the tuning).</summary>
        public static Dictionary<string, Voice> ReadVoiceProfiles(string json)
        {
            var result = new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(json)) return result;
            try
            {
                var p = JsonUtility.FromJson<ProfilesOnly>(json);
                if (p?.characters != null)
                    foreach (var c in p.characters)
                        if (c != null && !string.IsNullOrEmpty(c.name) && c.voice != null && c.voice.Valid) result[c.name] = c.voice;
            }
            catch (ArgumentException) { }
            return result;
        }

        // ------------------------------------------------------------------------------------------ building
        /// <summary>
        /// Every athlete × 25 cells. <paramref name="recorded"/>(athlete, prefix, emotion, tier) returns the file found for
        /// the cell relative to <see cref="Root"/> when it is a usable recording, else null (the cell then lists the
        /// expected .wav name). <paramref name="keepVoice"/> returns the profile to keep (null = built-in).
        /// </summary>
        public static CharacterVoiceManifest Build(IEnumerable<string> roster, Func<string, VoiceMatrix.Prefix, CharacterEmotion, int, string> recorded,
                                                   Func<string, Voice> keepVoice, string generatedUtc)
        {
            var m = new CharacterVoiceManifest { generated = generatedUtc ?? "" };
            m.emotions = Array.ConvertAll(EmotionOrder, e => e.ToString());
            m.tiers = new int[VoiceMatrix.TierCount];
            for (int t = 0; t < m.tiers.Length; t++) m.tiers[t] = t + 1;
            var list = new List<Character>();
            foreach (var raw in roster)
            {
                if (AgentElo.IsBye(raw)) continue;                     // BYE is not a character
                string id = CharacterVoiceSynth.NormalizeId(raw);
                var kept = keepVoice?.Invoke(id);
                var c = new Character
                {
                    id = id.ToLowerInvariant(), name = id, entity = VoiceMatrix.EntityId(id),
                    voice = kept != null && kept.Valid ? kept : Voice.From(CharacterVoiceSynth.BuiltInProfile(id)),
                    cells = new Cell[VoiceMatrix.CellCount],
                };
                for (int i = 0; i < VoiceMatrix.CellCount; i++)
                {
                    var (emotion, tier) = VoiceMatrix.CellOf(i);
                    string vox = recorded?.Invoke(id, VoiceMatrix.Prefix.VOX, emotion, tier);
                    string sfx = recorded?.Invoke(id, VoiceMatrix.Prefix.SFX, emotion, tier);
                    c.cells[i] = new Cell
                    {
                        emotion = emotion.ToString(), tier = tier,
                        vox = vox ?? VoiceMatrix.RelativePath(VoiceMatrix.Prefix.VOX, id, emotion, tier), voxExists = vox != null,
                        sfx = sfx ?? VoiceMatrix.RelativePath(VoiceMatrix.Prefix.SFX, id, emotion, tier), sfxExists = sfx != null,
                    };
                }
                list.Add(c);
            }
            m.characters = list.ToArray();
            return m;
        }

        /// <summary>Stable, readable JSON (2-space indent, invariant numbers, one cell per line).</summary>
        public string ToJson()
        {
            var sb = new StringBuilder();
            string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
            string Q(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            string B(bool b) => b ? "true" : "false";
            sb.Append("{\n");
            sb.Append($"  \"schema\": {Q(schema)},\n  \"game\": {Q(game)},\n  \"generated\": {Q(generated)},\n");
            sb.Append($"  \"root\": {Q(root)},\n  \"naming\": {Q(naming)},\n");
            sb.Append("  \"emotions\": [").Append(string.Join(", ", Array.ConvertAll(emotions, Q))).Append("],\n");
            sb.Append("  \"tiers\": [").Append(string.Join(", ", Array.ConvertAll(tiers, l => l.ToString(CultureInfo.InvariantCulture)))).Append("],\n");
            sb.Append($"  \"fallback\": {Q(fallback)},\n");
            sb.Append("  \"characters\": [\n");
            for (int ci = 0; ci < characters.Length; ci++)
            {
                var c = characters[ci];
                var v = c.voice;
                sb.Append("    {\n");
                sb.Append($"      \"id\": {Q(c.id)},\n      \"name\": {Q(c.name)},\n      \"entity\": {Q(c.entity)},\n");
                sb.Append($"      \"voice\": {{ \"pitchHz\": {F(v.pitchHz)}, \"formantScale\": {F(v.formantScale)}, \"breath\": {F(v.breath)}, " +
                          $"\"rasp\": {F(v.rasp)}, \"vibratoHz\": {F(v.vibratoHz)}, \"vibratoDepth\": {F(v.vibratoDepth)}, " +
                          $"\"tempo\": {F(v.tempo)}, \"nasal\": {F(v.nasal)}, \"timbre\": {Q(v.timbre)} }},\n");
                sb.Append("      \"cells\": [\n");
                for (int k = 0; k < c.cells.Length; k++)
                {
                    var cell = c.cells[k];
                    sb.Append($"        {{ \"emotion\": {Q(cell.emotion)}, \"tier\": {cell.tier}, \"vox\": {Q(cell.vox)}, \"voxExists\": {B(cell.voxExists)}, " +
                              $"\"sfx\": {Q(cell.sfx)}, \"sfxExists\": {B(cell.sfxExists)} }}");
                    sb.Append(k + 1 < c.cells.Length ? ",\n" : "\n");
                }
                sb.Append("      ]\n    }").Append(ci + 1 < characters.Length ? ",\n" : "\n");
            }
            sb.Append("  ]\n}\n");
            return sb.ToString();
        }

        public int RecordedCount(VoiceMatrix.Prefix prefix)
        {
            int n = 0;
            foreach (var c in characters)
                foreach (var cell in c.cells) if (cell.Exists(prefix)) n++;
            return n;
        }

        /// <summary>Cells per prefix (athletes × 25).</summary>
        public int CellCount() => characters.Length * VoiceMatrix.CellCount;
    }
}
