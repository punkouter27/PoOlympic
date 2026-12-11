using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PoOlympic.Editor;
using UnityEditor;
using UnityEngine;

namespace PoOlympic.Tests
{
    /// <summary>
    /// Verifies character voice coverage (the 5 x 5 emotion-by-intensity matrix, one VOX + one SFX file name per cell;
    /// the procedural synth keeps 5 takes per cell), the voices.json manifest, the advanced procedural imitation and its fallback, persistent ELO ratings (head-to-head and from the
    /// placings of an event), the 8-athlete event field and the 8-lane scenes every playable event is built from.
    /// </summary>
    public class SeriesAndVoiceTests
    {
        IDisposable _store;

        [SetUp]
        public void SetUp() => _store = AgentElo.UseMemoryStore();     // never the real save

        [TearDown]
        public void TearDown() => _store.Dispose();

        static float Rms(float[] samples)
        {
            double sum = 0.0;
            for (int i = 0; i < samples.Length; i++) sum += samples[i] * samples[i];
            return (float)Math.Sqrt(sum / Math.Max(1, samples.Length));
        }

        [Test]
        public void VoiceManifest_CoversEveryAthleteAndMatrixCell()
        {
            Assert.AreEqual(5, CharacterVoiceSynth.EmotionCount);
            Assert.AreEqual(5, CharacterVoiceSynth.ExpressivenessLevels);
            Assert.AreEqual(25, VoiceMatrix.CellCount);

            Assert.IsTrue(File.Exists(CharacterVoiceAssets.ManifestPath), "voices.json missing");
            var m = CharacterVoiceManifest.Parse(File.ReadAllText(CharacterVoiceAssets.ManifestPath));
            Assert.NotNull(m, "voices.json does not parse as " + CharacterVoiceManifest.Schema);
            CollectionAssert.AreEqual(new[] { "Angry", "Happy", "Hurt", "Insult", "Celebrate" }, m.emotions);
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 }, m.tiers);
            Assert.AreEqual("procedural", m.fallback);
            Assert.AreEqual(CharacterVoiceManifest.Root, m.root);
            Assert.AreEqual("[Prefix]_[EntityID]_[Emotion]_[01-05]", m.naming);
            CollectionAssert.AreEquivalent(MeetLineup.Roster, m.characters.Select(c => c.name), "one entry per roster athlete, no BYE");

            foreach (var c in m.characters)
            {
                Assert.AreEqual(c.name.ToLowerInvariant(), c.id);
                Assert.AreEqual(VoiceMatrix.EntityId(c.name), c.entity);
                Assert.IsTrue(VoiceMatrix.IsUpperCamel(c.entity), c.entity);
                Assert.IsTrue(c.voice != null && c.voice.Valid && !string.IsNullOrEmpty(c.voice.timbre), $"{c.name}: voice profile");
                Assert.AreEqual(VoiceMatrix.CellCount, c.cells.Length, $"{c.name}: cells");
                for (int i = 0; i < VoiceMatrix.CellCount; i++)
                {
                    var (emotion, tier) = VoiceMatrix.CellOf(i);
                    var cell = c.cells[i];
                    Assert.AreEqual(emotion.ToString(), cell.emotion);
                    Assert.AreEqual(tier, cell.tier);
                    foreach (var prefix in new[] { VoiceMatrix.Prefix.VOX, VoiceMatrix.Prefix.SFX })
                    {
                        string file = cell.File(prefix);
                        string name = Path.GetFileNameWithoutExtension(file);
                        Assert.IsTrue(VoiceMatrix.TryParse(name, out var parsed, out var err), $"{file}: {err}");
                        Assert.AreEqual((prefix, c.entity, emotion, tier), (parsed.Prefix, parsed.Entity, parsed.Emotion, parsed.Tier), file);
                        Assert.AreEqual(c.entity, Path.GetDirectoryName(file), $"{file}: folder");
                        // exists is the generator's: true only for a real, rule-compliant recording
                        string asset = $"{m.root}/{file}";
                        bool usable = File.Exists(asset) && AudioIngestion.Check(asset).Ok;
                        Assert.AreEqual(usable, cell.Exists(prefix), $"{file}: stale exists flag — run PoOlympic › Audio › Rebuild Voice Manifest");
                    }
                }
            }
            var bank = AssetDatabase.LoadAssetAtPath<CharacterVoiceBank>(CharacterVoiceAssets.BankAssetPath);
            Assert.NotNull(bank, "CharacterVoiceBank asset missing");
            Assert.AreEqual(AssetDatabase.LoadAssetAtPath<TextAsset>(CharacterVoiceAssets.ManifestPath), bank.manifest, "the bank loads voices.json");
            foreach (var c in m.characters)
                foreach (var emotion in CharacterVoiceManifest.EmotionOrder)
                    for (int tier = 1; tier <= 5; tier++)
                    {
                        Assert.AreEqual(m.Exists(c.name, emotion, tier), bank.HasRecording(c.name, emotion, tier), $"{c.name} {emotion} {tier}");
                        Assert.AreEqual(m.Exists(c.name, emotion, tier, VoiceMatrix.Prefix.SFX), bank.GetSfxClip(c.name, emotion, tier) != null);
                        Assert.NotNull(bank.GetClip(c.name, emotion, 0, tier));
                    }
        }

        [Test]
        public void VoiceManifest_SynthBakedWavIsAPlaceholderNotARecording()
        {
            string path = Path.Combine(Path.GetTempPath(), "poolympic_placeholder_test.wav");   // outside the project
            try
            {
                CharacterVoiceSynth.WriteWavFile(path, CharacterVoiceSynth.GenerateSamples("MATT", CharacterEmotion.Happy, 0, 3));
                var bytes = File.ReadAllBytes(path);
                Assert.IsTrue(CharacterVoiceSynth.IsPlaceholderWav(bytes));
                var check = AudioIngestion.Check(CharacterVoiceManifest.Root + "/Matt/VOX_Matt_Happy_03.wav", bytes);
                Assert.IsTrue(check.Errors.Any(e => e.StartsWith("synth-baked")), "a placeholder is never ingested as a recording");
                // the same audio without the marker is what a recording looks like
                var marker = System.Text.Encoding.ASCII.GetBytes(CharacterVoiceSynth.PlaceholderMarker);
                int at = Enumerable.Range(0, bytes.Length - marker.Length).First(i => bytes.Skip(i).Take(marker.Length).SequenceEqual(marker));
                bytes[at] = (byte)'X';
                Assert.IsFalse(CharacterVoiceSynth.IsPlaceholderWav(bytes));
            }
            finally { File.Delete(path); }
        }

        [Test]
        public void ProceduralVoice_EveryCellAudibleScaledDeterministicAndPerAthlete()
        {
            foreach (var characterId in MeetLineup.Roster)
                foreach (CharacterEmotion emotion in Enum.GetValues(typeof(CharacterEmotion)))
                    for (int take = 0; take < CharacterVoiceSynth.VariantsPerEmotion; take++)
                    {
                        var l1 = CharacterVoiceSynth.GenerateSamples(characterId, emotion, take, 1);
                        var l5 = CharacterVoiceSynth.GenerateSamples(characterId, emotion, take, 5);
                        string what = $"{characterId} {emotion} take {take + 1}";
                        Assert.Greater(Rms(l1), 0.01f, $"{what}: level 1 silent");
                        Assert.Greater(Rms(l5), Rms(l1), $"{what}: level 5 not louder than 1");
                        Assert.Greater(l5.Length, l1.Length, $"{what}: level 5 not longer than 1");
                        CollectionAssert.AreEqual(l5, CharacterVoiceSynth.GenerateSamples(characterId, emotion, take, 5), $"{what}: not deterministic");
                    }
            for (int a = 0; a < MeetLineup.Roster.Length; a++)
                for (int b = a + 1; b < MeetLineup.Roster.Length; b++)
                {
                    var x = CharacterVoiceSynth.GenerateSamples(MeetLineup.Roster[a], CharacterEmotion.Angry, 0, 3);
                    var y = CharacterVoiceSynth.GenerateSamples(MeetLineup.Roster[b], CharacterEmotion.Angry, 0, 3);
                    Assert.IsFalse(x.Length == y.Length && x.SequenceEqual(y), $"{MeetLineup.Roster[a]} and {MeetLineup.Roster[b]} sound the same");
                }
        }

        [Test]
        public void CharacterVoices_MissingWavFallsBackProcedurallyForFutureCharacters()
        {
            var bank = ScriptableObject.CreateInstance<CharacterVoiceBank>();
            try
            {
                foreach (CharacterEmotion emotion in Enum.GetValues(typeof(CharacterEmotion)))
                {
                    for (int v = 0; v < 5; v++)
                    {
                        for (int lvl = 1; lvl <= 5; lvl++)
                        {
                            Assert.IsFalse(bank.HasRecording("CYBORG", emotion, lvl));
                            Assert.IsNull(bank.GetSfxClip("CYBORG", emotion, lvl), "SFX are never synthesized");
                            var clip = bank.GetClip("CYBORG", emotion, v, lvl);
                            Assert.NotNull(clip, $"Procedural fallback failed for CYBORG {emotion} v{v} L{lvl}");
                            Assert.Greater(clip.samples, 100);
                        }
                    }
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(bank);
            }
        }

        [Test]
        public void CharacterVoices_MatrixSlotsAndCelebrateIsDistinctFromHappy()
        {
            // matrix order: Angry 0-4, Happy 5-9, Hurt 10-14, Insult 15-19, Celebrate 20-24
            Assert.AreEqual(0, CharacterVoiceBank.SlotIndex(CharacterEmotion.Angry, 1));
            Assert.AreEqual(19, CharacterVoiceBank.SlotIndex(CharacterEmotion.Insult, 5));
            Assert.AreEqual(20, CharacterVoiceBank.SlotIndex(CharacterEmotion.Celebrate, 1));
            Assert.AreEqual(24, CharacterVoiceBank.SlotIndex(CharacterEmotion.Celebrate, 5));
            Assert.AreEqual("Kim/VOX_Kim_Celebrate_05.wav", VoiceMatrix.RelativePath(VoiceMatrix.Prefix.VOX, "kim", CharacterEmotion.Celebrate, 5));

            foreach (var characterId in MeetLineup.Roster)
                for (int v = 0; v < CharacterVoiceSynth.VariantsPerEmotion; v++)
                {
                    var happy = CharacterVoiceSynth.GenerateSamples(characterId, CharacterEmotion.Happy, v, 5);
                    var cheer = CharacterVoiceSynth.GenerateSamples(characterId, CharacterEmotion.Celebrate, v, 5);
                    Assert.Greater(cheer.Length, happy.Length, $"{characterId} v{v}: celebrate is the longer, held whoop");
                }
        }

        [Test]
        public void AgentElo_UpdatesAndIgnoresByeAndPersists()
        {
            AgentElo.Reset();
            Assert.AreEqual(1000, AgentElo.GetRoundedElo("MATT"));
            Assert.AreEqual(1000, AgentElo.GetRoundedElo("KIM"));
            Assert.IsTrue(AgentElo.IsBye("BYE"));
            Assert.IsTrue(AgentElo.IsBye(""));

            var (wElo, lElo, delta) = AgentElo.RecordMatch("MATT", "KIM");
            Assert.Greater(delta, 0f);
            Assert.AreEqual(AgentElo.DefaultElo + delta, wElo, 0.01f);
            Assert.AreEqual(AgentElo.DefaultElo - delta, lElo, 0.01f);
            Assert.AreEqual(wElo, AgentElo.GetElo("MATT"), 0.01f);
            Assert.AreEqual(lElo, AgentElo.GetElo("KIM"), 0.01f);

            // BYE match must not change ELO
            var (_, _, byeDelta) = AgentElo.RecordMatch("MATT", "BYE");
            Assert.AreEqual(0f, byeDelta);
            Assert.AreEqual(wElo, AgentElo.GetElo("MATT"), 0.01f);

            AgentElo.RecordTournamentWin("MATT");
            Assert.AreEqual(1, AgentElo.GetEntry("MATT").tournamentsWon);
        }

        [Test]
        public void AgentElo_EventPlacingsRateEveryCharacterAgainstEveryOther()
        {
            AgentElo.Reset();
            // RecordEvent takes any field size (16 here, from before events ran 8): a character's mark is its best entrant
            var entrants = new[]
            {
                "KIM", "MATT", "ZOMBIE", "GRANDMA", "KIM", "MATT", "ZOMBIE", "GRANDMA",
                "GRANDMA", "ZOMBIE", "MATT", "KIM", "GRANDMA", "ZOMBIE", "MATT", "KIM",
            };
            var points = new[] { 10, 8, 6, 5, 4, 3, 2, 1, 8, 6, 5, 4, 3, 2, 1, 0 };   // best: KIM 10, MATT 8, GRANDMA 8, ZOMBIE 6

            var deltas = AgentElo.RecordEvent(entrants, points);
            Assert.AreEqual(4, deltas.Count);
            // equal ratings before: three games each at K/3, expectation ½ per game
            float k = AgentElo.KFactor / 3f;
            Assert.AreEqual(k * 1.5f, deltas["KIM"], 0.01f, "KIM beat all three");
            Assert.AreEqual(0f, deltas["MATT"], 0.01f, "MATT: lost to KIM, tied GRANDMA, beat ZOMBIE");
            Assert.AreEqual(0f, deltas["GRANDMA"], 0.01f);
            Assert.AreEqual(-k * 1.5f, deltas["ZOMBIE"], 0.01f, "ZOMBIE lost all three");
            Assert.AreEqual(0f, deltas.Values.Sum(), 0.01f, "ratings are zero-sum");
            Assert.AreEqual(AgentElo.DefaultElo + deltas["KIM"], AgentElo.GetElo("KIM"), 0.01f, "stored");
            Assert.AreEqual(3, AgentElo.GetEntry("KIM").wins);
            Assert.AreEqual(3, AgentElo.GetEntry("ZOMBIE").losses);

            // one character alone cannot be rated
            float before = AgentElo.GetElo("MATT");
            Assert.IsEmpty(AgentElo.RecordEvent(Enumerable.Repeat("MATT", 16).ToArray(), points));
            Assert.AreEqual(before, AgentElo.GetElo("MATT"), 0.001f);
        }

        /// <summary>Slot and lane labels (an empty slot reads BYE; a lane tag is the athlete's initial + lane, as on its
        /// chip) and the safe area the HUD lays out in (kept on screen: a stale one from another resolution is ignored).
        /// One test, not three: the EditMode suite is at its cap.</summary>
        [Test]
        public void MainMenu_EmptyEntrantSlotReadsBye_LaneTags_SafeAreaClamp()
        {
            Assert.AreEqual("BYE", MainMenuController.ShortName(null));
            Assert.AreEqual("BYE", MainMenuController.ShortName(""));
            Assert.AreEqual("BYE", MainMenuController.ShortName("bye"));
            Assert.AreEqual("GRA", MainMenuController.ShortName("GRANDMA"));

            Assert.AreEqual("G8", LaneNames.Tag("GRANDMA", 8));
            Assert.AreEqual("M3", LaneNames.Tag("MATT", 3));
            Assert.AreEqual("–2", LaneNames.Tag(null, 2), "an empty slot has no initial");
            Assert.AreEqual("S1", LaneNames.Relabel((PolicyRunner)null, "S1"), "no runner: the scene's name is kept");
            Assert.AreEqual("M4", LaneNames.Relabel("L4", "MATT"), "a record saved as L4 reads M4");
            Assert.AreEqual("Lane 4", LaneNames.Relabel("Lane 4", "MATT"), "not a letter + lane number: kept");
            Assert.AreEqual("L4", LaneNames.Relabel("L4", ""), "no body saved: kept");
            Assert.AreEqual("M4", Records.Holder(new Records.Entry { holder = "L4", body = "MATT" }));

            var full = new Rect(0, 0, 1, 1);
            Assert.AreEqual(full, HudAnchors.ClampSafe(new Rect(0, 0, 0.75f, 2.777f)), "1440x2999 on a 1920x1080 screen: stale, the whole screen");
            Assert.AreEqual(full, HudAnchors.ClampSafe(new Rect(float.NaN, 0, 1, 1)));
            var notch = new Rect(0, 0, 1, 0.95f);
            Assert.AreEqual(notch, HudAnchors.ClampSafe(notch), "a real cut-out is kept");
        }

        [Test]
        public void MeetSeries_OrdersEntrantsByPointsThenByNumber()
        {
            var points = new[] { 5, 20, 20, 0, 31, 5 };
            CollectionAssert.AreEqual(new[] { 4, 1, 2, 0, 5, 3 }, MeetSeries.Order(points).ToArray());
        }

        [Test]
        public void EventCompetition_Draws8ParticipantsWithReplacementFromCurrentAgents()
        {
            var participants = EventCompetition.DrawParticipants(MeetLineup.Roster, new System.Random(17));
            Assert.AreEqual(EventCompetition.EntrantCount, participants.Length);
            Assert.IsTrue(participants.All(MeetLineup.Roster.Contains));
            Assert.AreEqual(MeetLineup.Roster.Length,
                participants.Distinct().Count());

            var singleAgent = EventCompetition.DrawParticipants(new[] { "MATT" }, new System.Random(7));
            CollectionAssert.AreEqual(Enumerable.Repeat("MATT", EventCompetition.EntrantCount), singleAgent);
        }

        [Test]
        public void EventCompetition_RunsAll8EntrantsInOneHeat()
        {
            Assert.AreEqual(8, EventCompetition.EntrantCount, "every event has exactly 8 athletes");
            Assert.AreEqual(8, EventCompetition.HeatSize);
            Assert.AreEqual(1, EventCompetition.HeatCount);
            var participants = Enumerable.Range(0, EventCompetition.EntrantCount).Select(i => $"AGENT_{i:00}").ToArray();
            CollectionAssert.AreEqual(participants,
                EventCompetition.ParticipantsForHeat(participants, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => EventCompetition.ParticipantsForHeat(participants, 1));
        }

        [Test]
        public void PlayableEvents_AreBuiltFromEightLaneScenes()
        {
            // the scene sources of the 11 playable events (EventScenes.EventScenePaths): 8 lanes, every roster body in each
            var layouts = new[]
            {
                EventScenes.PedestalRosterLayout, EventScenes.ShakerLayout, EventScenes.CrawlLayout, EventScenes.InvertedLayout,
                EventScenes.CrabLayout, EventScenes.SlalomLayout, EventScenes.TurntableLayout, EventScenes.TrackLayout,
            };
            string root = Path.GetDirectoryName(Application.dataPath);
            foreach (var layout in layouts)
            {
                string json = File.ReadAllText(Path.Combine(root, layout));
                var lanes = System.Text.RegularExpressions.Regex.Matches(json, "\"lane\":\\s*(\\d+)")
                    .Cast<System.Text.RegularExpressions.Match>().Select(m => int.Parse(m.Groups[1].Value)).ToList();
                CollectionAssert.AreEquivalent(Enumerable.Range(0, EventCompetition.HeatSize), lanes.Distinct(), layout);
                // TONG (2026-12-07) has no crawl brain: the all-fours scene leaves it out (compose_mixed.py NO_CRAWL)
                foreach (var body in MeetLineup.Roster.Where(b => layout != EventScenes.CrawlLayout || b != "TONG"))
                    Assert.AreEqual(EventCompetition.HeatSize,
                        System.Text.RegularExpressions.Regex.Matches(json, $"\"body\":\\s*\"{body.ToLowerInvariant()}\"").Count,
                        $"{layout}: {body} in every lane");
            }
        }
    }
}
