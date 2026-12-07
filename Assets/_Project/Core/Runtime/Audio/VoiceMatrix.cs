using System;
using System.Text;
using System.Text.RegularExpressions;

namespace PoOlympic
{
    /// <summary>
    /// The 5 × 5 emotion-by-intensity voice/SFX matrix: 5 emotions (Angry, Happy, Hurt, Insult, Celebrate) × 5 intensity
    /// tiers (01–05) = 25 cells per entity, each with at most one voice line (VOX) and one non-vocal effect (SFX).
    ///
    /// Intensity: a normalized event magnitude in [0, 1] maps to a tier by equal fifths — [0, 0.2) → 01 … [0.8, 1] → 05
    /// (<see cref="Tier"/>); out-of-range values clamp, NaN reads as 0.
    ///
    /// Asset names (<see cref="AssetName"/>, checked by <see cref="TryParse"/>):
    ///   [Prefix]_[EntityID]_[Emotion]_[01-05]   e.g. VOX_Matt_Angry_03, SFX_Grandma_Hurt_05
    ///   Prefix   VOX (voice lines) or SFX (non-vocal sound effects), exactly
    ///   EntityID UpperCamelCase: a capital then lower-case letters / digits, per word (Matt, Zombie, MattBio)
    ///   Emotion  exactly one of the 5 enum names, as written above
    ///   tier     zero-padded 01–05
    /// Files live at <c>Characters/&lt;EntityID&gt;/&lt;name&gt;.wav|.ogg</c> under the audio folder; the ingestion rules
    /// (48 kHz, PCM WAV or Vorbis OGG, −16 LUFS integrated, ≤ −1.0 dBTP) are enforced by the editor importer.
    /// </summary>
    public static class VoiceMatrix
    {
        public const int EmotionCount = 5;
        public const int TierCount = 5;
        public const int CellCount = EmotionCount * TierCount;

        public enum Prefix { VOX, SFX }

        /// <summary>The matrix's emotion order (also voices.json's).</summary>
        public static readonly CharacterEmotion[] Emotions =
            { CharacterEmotion.Angry, CharacterEmotion.Happy, CharacterEmotion.Hurt, CharacterEmotion.Insult, CharacterEmotion.Celebrate };

        public static readonly string[] Extensions = { ".wav", ".ogg" };

        /// <summary>Tier 1–5 for a normalized magnitude (equal fifths; clamped; NaN → 1).</summary>
        public static int Tier(float magnitude)
        {
            if (float.IsNaN(magnitude) || magnitude <= 0f) return 1;
            if (magnitude >= 1f) return TierCount;
            return Math.Min(TierCount, (int)(magnitude * TierCount) + 1);
        }

        /// <summary>The magnitude range a tier covers: [min, max) (the last tier includes 1).</summary>
        public static (float min, float max) TierRange(int tier)
        {
            int t = Math.Max(1, Math.Min(TierCount, tier));
            return ((t - 1) / (float)TierCount, t / (float)TierCount);
        }

        public static int EmotionIndex(CharacterEmotion e) => Array.IndexOf(Emotions, e);

        /// <summary>Cell 0–24: emotion (matrix order) × 5 + tier − 1.</summary>
        public static int CellIndex(CharacterEmotion emotion, int tier)
        {
            int e = EmotionIndex(emotion);
            if (e < 0) throw new ArgumentOutOfRangeException(nameof(emotion));
            return e * TierCount + Math.Max(1, Math.Min(TierCount, tier)) - 1;
        }

        public static (CharacterEmotion emotion, int tier) CellOf(int index) =>
            (Emotions[Math.Max(0, Math.Min(CellCount - 1, index)) / TierCount], Math.Max(0, Math.Min(CellCount - 1, index)) % TierCount + 1);

        static readonly Regex EntityPattern = new(@"^[A-Z][a-z0-9]+(?:[A-Z][a-z0-9]+)*$");
        static readonly Regex NamePattern = new(@"^(?<prefix>[^_]+)_(?<entity>[^_]+)_(?<emotion>[^_]+)_(?<tier>[^_]+)$");

        public static bool IsUpperCamel(string entityId) => !string.IsNullOrEmpty(entityId) && EntityPattern.IsMatch(entityId);

        /// <summary>Roster id → EntityID: "MATT" → "Matt", "MATT_BIO" / "matt-bio" → "MattBio".</summary>
        public static string EntityId(string rosterId)
        {
            var sb = new StringBuilder();
            foreach (var word in (rosterId ?? "").Split(new[] { '_', '-', ' ', '.' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string w = Regex.Replace(word, "[^A-Za-z0-9]", "");
                if (w.Length == 0) continue;
                sb.Append(char.ToUpperInvariant(w[0])).Append(w.Substring(1).ToLowerInvariant());
            }
            return sb.ToString();
        }

        /// <summary>The asset name of a cell, e.g. VOX_Matt_Angry_03 (no extension).</summary>
        public static string AssetName(Prefix prefix, string rosterOrEntityId, CharacterEmotion emotion, int tier)
        {
            string entity = IsUpperCamel(rosterOrEntityId) ? rosterOrEntityId : EntityId(rosterOrEntityId);
            if (!IsUpperCamel(entity)) throw new ArgumentException($"'{rosterOrEntityId}' gives no UpperCamelCase EntityID", nameof(rosterOrEntityId));
            if (EmotionIndex(emotion) < 0) throw new ArgumentOutOfRangeException(nameof(emotion));
            if (tier < 1 || tier > TierCount) throw new ArgumentOutOfRangeException(nameof(tier), "tier is 1-5");
            return $"{prefix}_{entity}_{emotion}_{tier:00}";
        }

        /// <summary>Path of a cell's file relative to the Characters folder: &lt;EntityID&gt;/&lt;name&gt;&lt;ext&gt;.</summary>
        public static string RelativePath(Prefix prefix, string rosterId, CharacterEmotion emotion, int tier, string extension = ".wav") =>
            $"{EntityId(rosterId)}/{AssetName(prefix, rosterId, emotion, tier)}{extension}";

        public readonly struct ParsedName
        {
            public readonly Prefix Prefix;
            public readonly string Entity;
            public readonly CharacterEmotion Emotion;
            public readonly int Tier;
            public ParsedName(Prefix p, string entity, CharacterEmotion e, int tier) { Prefix = p; Entity = entity; Emotion = e; Tier = tier; }
        }

        /// <summary>Parse an asset name (no extension; case-sensitive). <paramref name="error"/> says what is wrong.</summary>
        public static bool TryParse(string name, out ParsedName parsed, out string error)
        {
            parsed = default;
            var m = NamePattern.Match(name ?? "");
            if (!m.Success) { error = "expected [Prefix]_[EntityID]_[Emotion]_[01-05]"; return false; }
            string p = m.Groups["prefix"].Value, ent = m.Groups["entity"].Value, emo = m.Groups["emotion"].Value, t = m.Groups["tier"].Value;
            if (p != "VOX" && p != "SFX") { error = $"prefix '{p}' must be VOX or SFX"; return false; }
            if (!IsUpperCamel(ent)) { error = $"EntityID '{ent}' must be UpperCamelCase (e.g. Matt, MattBio)"; return false; }
            int ei = Array.FindIndex(Emotions, x => x.ToString() == emo);
            if (ei < 0) { error = $"emotion '{emo}' must be one of Angry, Happy, Hurt, Insult, Celebrate"; return false; }
            if (t.Length != 2 || t[0] != '0' || t[1] < '1' || t[1] > '5') { error = $"intensity '{t}' must be 01-05"; return false; }
            parsed = new ParsedName(p == "VOX" ? Prefix.VOX : Prefix.SFX, ent, Emotions[ei], t[1] - '0');
            error = "";
            return true;
        }

        public static bool TryParse(string name, out ParsedName parsed) => TryParse(name, out parsed, out _);
    }
}
