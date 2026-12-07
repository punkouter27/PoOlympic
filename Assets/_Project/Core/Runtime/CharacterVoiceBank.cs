using System;
using System.Collections.Generic;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Per-character voice/SFX library on the 5 × 5 <see cref="VoiceMatrix"/> (Angry, Happy, Hurt, Insult, Celebrate ×
    /// intensity tiers 1–5). <see cref="manifest"/> (voices.json, <see cref="CharacterVoiceManifest"/>) is loaded once and
    /// says which cells have a usable recording: those play their file (bound in <see cref="CharacterSet.vox"/> /
    /// <see cref="CharacterSet.sfx"/> by the generator, PoOlympic › Audio › Rebuild Voice Manifest). A cell without a
    /// VOX recording plays the procedural imitation (<see cref="CharacterVoiceSynth"/>, which still varies its 5 takes);
    /// a cell without an SFX recording plays no SFX. No manifest (or an invalid one): procedural for everything, with
    /// one warning. File names: <see cref="VoiceMatrix.RelativePath"/> (e.g. <c>Characters/Kim/VOX_Kim_Celebrate_05.wav</c>).
    /// </summary>
    [CreateAssetMenu(menuName = "PoOlympic/Character Voice Bank", fileName = "CharacterVoiceBank")]
    public class CharacterVoiceBank : ScriptableObject
    {
        public const string ResourceName = "CharacterVoiceBank";

        [Serializable]
        public class CharacterSet
        {
            public string characterId = "";
            [Tooltip("25 voice lines = [emotion (matrix order) * 5 + tier - 1].")]
            public AudioClip[] vox = new AudioClip[VoiceMatrix.CellCount];
            [Tooltip("25 non-vocal effects, same layout.")]
            public AudioClip[] sfx = new AudioClip[VoiceMatrix.CellCount];

            public AudioClip[] Of(VoiceMatrix.Prefix p) => p == VoiceMatrix.Prefix.VOX ? vox : sfx;
        }

        public List<CharacterSet> characters = new();
        [Tooltip("voices.json — which cells are recorded, and each athlete's procedural voice profile.")]
        public TextAsset manifest;

        static CharacterVoiceBank _default;
        [NonSerialized] CharacterVoiceManifest _manifest;
        [NonSerialized] bool _manifestLoaded;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => _default = null;

        /// <summary>The parsed manifest (loaded once; registers every athlete's voice profile with the synth). Null when
        /// missing or invalid — then every cell is procedural.</summary>
        public CharacterVoiceManifest Manifest
        {
            get
            {
                if (_manifestLoaded) return _manifest;
                _manifestLoaded = true;
                _manifest = CharacterVoiceManifest.Parse(manifest != null ? manifest.text : null);
                if (_manifest == null)
                {
                    Debug.LogWarning("[CharacterVoiceBank] voices.json missing or invalid: every athlete voice is procedural.");
                    return null;
                }
                foreach (var c in _manifest.characters)
                    if (c?.voice != null && c.voice.Valid) CharacterVoiceSynth.RegisterProfile(c.name, c.voice.ToProfile());
                return _manifest;
            }
        }

        /// <summary>Forget the parsed manifest (the generator rewrote voices.json).</summary>
        public void ReloadManifest() { _manifestLoaded = false; _manifest = null; }

        public static CharacterVoiceBank Default
        {
            get
            {
                if (_default == null)
                    _default = Resources.Load<CharacterVoiceBank>(ResourceName) ?? CreateInstance<CharacterVoiceBank>();
                return _default;
            }
        }

        /// <summary>Slot of a cell: <see cref="VoiceMatrix.CellIndex"/> (tier clamped to 1–5).</summary>
        public static int SlotIndex(CharacterEmotion emotion, int tier) => VoiceMatrix.CellIndex(emotion, tier);

        public CharacterSet GetOrAddSet(string characterId)
        {
            string id = CharacterVoiceSynth.NormalizeId(characterId);
            foreach (var set in characters)
            {
                if (!string.Equals(set.characterId, id, StringComparison.OrdinalIgnoreCase)) continue;
                if (set.vox == null || set.vox.Length != VoiceMatrix.CellCount) Array.Resize(ref set.vox, VoiceMatrix.CellCount);
                if (set.sfx == null || set.sfx.Length != VoiceMatrix.CellCount) Array.Resize(ref set.sfx, VoiceMatrix.CellCount);
                return set;
            }
            var created = new CharacterSet { characterId = id };
            characters.Add(created);
            return created;
        }

        AudioClip Bound(string characterId, VoiceMatrix.Prefix prefix, CharacterEmotion emotion, int tier)
        {
            string id = CharacterVoiceSynth.NormalizeId(characterId);
            int idx = SlotIndex(emotion, tier);
            foreach (var set in characters)
                if (string.Equals(set.characterId, id, StringComparison.OrdinalIgnoreCase))
                {
                    var clips = set.Of(prefix);
                    return clips != null && idx < clips.Length ? clips[idx] : null;
                }
            return null;
        }

        /// <summary>A recording plays for this cell: the manifest says it exists and the clip is bound.</summary>
        public bool HasRecording(string characterId, CharacterEmotion emotion, int tier, VoiceMatrix.Prefix prefix = VoiceMatrix.Prefix.VOX)
        {
            int t = Mathf.Clamp(tier, 1, VoiceMatrix.TierCount);
            var m = Manifest;
            return m != null && m.Exists(characterId, emotion, t, prefix) && Bound(characterId, prefix, emotion, t) != null;
        }

        /// <summary>The athlete's voice line for (emotion, tier 1–5): the recording when voices.json says it exists, else the
        /// procedural imitation (take <paramref name="variant"/> 0–4; a recording has one take).</summary>
        public AudioClip GetClip(string characterId, CharacterEmotion emotion, int variant, int tier)
        {
            string id = CharacterVoiceSynth.NormalizeId(characterId);
            int t = Mathf.Clamp(tier, 1, VoiceMatrix.TierCount);
            if (HasRecording(id, emotion, t)) return Bound(id, VoiceMatrix.Prefix.VOX, emotion, t);
            _ = Manifest;                                        // registers the manifest's voice profiles first
            return CharacterVoiceSynth.GetOrCreateClip(id, emotion, variant, t);
        }

        /// <summary>The cell for a normalized event magnitude in [0, 1] (<see cref="VoiceMatrix.Tier"/>).</summary>
        public AudioClip GetClipForMagnitude(string characterId, CharacterEmotion emotion, int variant, float magnitude) =>
            GetClip(characterId, emotion, variant, VoiceMatrix.Tier(magnitude));

        /// <summary>The athlete's recorded non-vocal effect for the cell, or null (SFX are never synthesized).</summary>
        public AudioClip GetSfxClip(string characterId, CharacterEmotion emotion, int tier)
        {
            int t = Mathf.Clamp(tier, 1, VoiceMatrix.TierCount);
            return HasRecording(characterId, emotion, t, VoiceMatrix.Prefix.SFX) ? Bound(characterId, VoiceMatrix.Prefix.SFX, emotion, t) : null;
        }
    }
}
