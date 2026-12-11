using System;
using System.Linq;
using NUnit.Framework;
using PoOlympic.Editor;

namespace PoOlympic.Tests
{
    /// <summary>The 5 × 5 voice/SFX matrix: magnitude → tier, asset naming, and the ingestion rules (format, 48 kHz,
    /// −16 LUFS, −1 dBTP) with the BS.1770 meter they rely on.</summary>
    public class VoiceMatrixIngestionTests
    {
        const string Root = CharacterVoiceManifest.Root;

        // ============================================================================================ matrix
        /// <summary>The 5 x 5 matrix: tiers, cells, file names (one test: the EditMode suite is capped at 100).</summary>
        [Test]
        public void Matrix_TiersCellsAndNames()
        {
            Magnitude_MapsToTiersByEqualFifths();
            Cells_AreTwentyFiveAndRoundTrip();
            Names_AreDeterministicAndStrict();
        }

        void Magnitude_MapsToTiersByEqualFifths()
        {
            Assert.AreEqual(1, VoiceMatrix.Tier(0f));
            Assert.AreEqual(1, VoiceMatrix.Tier(0.199f));
            Assert.AreEqual(2, VoiceMatrix.Tier(0.2f));
            Assert.AreEqual(3, VoiceMatrix.Tier(0.5f));
            Assert.AreEqual(4, VoiceMatrix.Tier(0.6f));
            Assert.AreEqual(5, VoiceMatrix.Tier(0.8f));
            Assert.AreEqual(5, VoiceMatrix.Tier(1f));
            Assert.AreEqual(1, VoiceMatrix.Tier(-3f), "clamped");
            Assert.AreEqual(5, VoiceMatrix.Tier(7f), "clamped");
            Assert.AreEqual(1, VoiceMatrix.Tier(float.NaN));
            for (int t = 1; t <= 5; t++)
            {
                var (min, max) = VoiceMatrix.TierRange(t);
                Assert.AreEqual(t, VoiceMatrix.Tier(min), $"tier {t} starts at {min}");
                Assert.AreEqual(t, VoiceMatrix.Tier((min + max) / 2f));
            }
            // monotonic over the whole range
            int last = 1;
            for (float m = 0f; m <= 1f; m += 0.001f) { int t = VoiceMatrix.Tier(m); Assert.GreaterOrEqual(t, last); last = t; }
        }

        void Cells_AreTwentyFiveAndRoundTrip()
        {
            Assert.AreEqual(25, VoiceMatrix.CellCount);
            CollectionAssert.AreEqual(new[] { "Angry", "Happy", "Hurt", "Insult", "Celebrate" }, VoiceMatrix.Emotions.Select(e => e.ToString()));
            var seen = new bool[25];
            foreach (var e in VoiceMatrix.Emotions)
                for (int t = 1; t <= 5; t++)
                {
                    int i = VoiceMatrix.CellIndex(e, t);
                    Assert.IsFalse(seen[i]);
                    seen[i] = true;
                    Assert.AreEqual((e, t), VoiceMatrix.CellOf(i));
                }
            Assert.IsTrue(seen.All(x => x));
        }

        void Names_AreDeterministicAndStrict()
        {
            Assert.AreEqual("VOX_Matt_Angry_03", VoiceMatrix.AssetName(VoiceMatrix.Prefix.VOX, "MATT", CharacterEmotion.Angry, 3));
            Assert.AreEqual("SFX_Grandma_Celebrate_05", VoiceMatrix.AssetName(VoiceMatrix.Prefix.SFX, "grandma", CharacterEmotion.Celebrate, 5));
            Assert.AreEqual("VOX_MattBio_Hurt_01", VoiceMatrix.AssetName(VoiceMatrix.Prefix.VOX, "MATT_BIO", CharacterEmotion.Hurt, 1));
            Assert.AreEqual("Zombie/SFX_Zombie_Insult_02.ogg", VoiceMatrix.RelativePath(VoiceMatrix.Prefix.SFX, "ZOMBIE", CharacterEmotion.Insult, 2, ".ogg"));
            Assert.Throws<ArgumentOutOfRangeException>(() => VoiceMatrix.AssetName(VoiceMatrix.Prefix.VOX, "MATT", CharacterEmotion.Angry, 6));
            Assert.Throws<ArgumentOutOfRangeException>(() => VoiceMatrix.AssetName(VoiceMatrix.Prefix.VOX, "MATT", CharacterEmotion.Angry, 0));
            Assert.Throws<ArgumentException>(() => VoiceMatrix.AssetName(VoiceMatrix.Prefix.VOX, "__", CharacterEmotion.Angry, 1));

            Assert.IsTrue(VoiceMatrix.TryParse("SFX_Kim_Hurt_04", out var p));
            Assert.AreEqual((VoiceMatrix.Prefix.SFX, "Kim", CharacterEmotion.Hurt, 4), (p.Prefix, p.Entity, p.Emotion, p.Tier));
            foreach (var bad in new[]
                     {
                         "vox_Matt_Angry_03", "VO_Matt_Angry_03", "VOX_MATT_Angry_03", "VOX_matt_Angry_03", "VOX_Matt_angry_03",
                         "VOX_Matt_Sad_03", "VOX_Matt_Angry_3", "VOX_Matt_Angry_06", "VOX_Matt_Angry_00", "VOX_Matt_Angry_03_take2",
                         "VOX_Matt-Bio_Angry_03", "VOX__Angry_03", "",
                     })
            {
                Assert.IsFalse(VoiceMatrix.TryParse(bad, out _, out var err), bad);
                Assert.IsNotEmpty(err, bad);
            }
            foreach (var good in new[] { "Matt", "MattBio", "Kim2", "Grandma" }) Assert.IsTrue(VoiceMatrix.IsUpperCamel(good), good);
            foreach (var bad in new[] { "MATT", "matt", "Matt_Bio", "MattB", "" }) Assert.IsFalse(VoiceMatrix.IsUpperCamel(bad), bad);
        }

        // ============================================================================================ loudness meter
        static float[] Sine(double hz, double amp, double seconds, int rate = 48000, double phase = 0)
        {
            var x = new float[(int)(seconds * rate)];
            for (int i = 0; i < x.Length; i++) x[i] = (float)(amp * Math.Sin(2 * Math.PI * hz * i / rate + phase));
            return x;
        }

        /// <summary>Loudness meter (one test: the EditMode suite is capped at 100).</summary>
        [Test]
        public void Meter_MatchesBs1770AndFindsTheTruePeak()
        {
            Meter_MatchesTheBs1770ReferenceTone();
            Meter_TruePeakFindsTheInterSamplePeak();
        }

        void Meter_MatchesTheBs1770ReferenceTone()
        {
            // BS.1770: a 0 dBFS 997 Hz sine in one channel reads −3.01 LKFS; −6 dB reads −9.03
            Assert.AreEqual(-3.01, LoudnessMeter.IntegratedLufs(new[] { Sine(997, 1.0, 3) }, 48000), 0.05);
            Assert.AreEqual(-9.03, LoudnessMeter.IntegratedLufs(new[] { Sine(997, 0.5, 3) }, 48000), 0.05);
            // both channels: +3 dB
            Assert.AreEqual(-0.0, LoudnessMeter.IntegratedLufs(new[] { Sine(997, 1.0, 3), Sine(997, 1.0, 3) }, 48000), 0.05);
            // the same tone at 44.1 kHz (coefficients derived per rate)
            Assert.AreEqual(-3.01, LoudnessMeter.IntegratedLufs(new[] { Sine(997, 1.0, 3, 44100) }, 44100), 0.05);
            // gating: 3 s of silence after the tone is gated out (only the 3 blocks straddling the edge count, −0.2 LU)
            var withSilence = Sine(997, 0.5, 3).Concat(new float[48000 * 3]).ToArray();
            Assert.AreEqual(-9.25, LoudnessMeter.IntegratedLufs(new[] { withSilence }, 48000), 0.1);
            Assert.AreEqual(LoudnessMeter.SilenceLufs, LoudnessMeter.IntegratedLufs(new[] { new float[48000] }, 48000));
            // shorter than one 400 ms block: measured whole
            Assert.AreEqual(-9.03, LoudnessMeter.IntegratedLufs(new[] { Sine(997, 0.5, 0.25) }, 48000), 0.2);
        }

        void Meter_TruePeakFindsTheInterSamplePeak()
        {
            // fs/4 sine at 45°: every sample is ±0.707 (−3 dBFS) but the waveform peaks at 1.0 (0 dBTP)
            var x = Sine(12000, 1.0, 0.5, 48000, Math.PI / 4);
            Assert.AreEqual(-3.01, LoudnessMeter.SamplePeakDb(new[] { x }), 0.05);
            Assert.AreEqual(0.0, LoudnessMeter.TruePeakDb(new[] { x }), 0.5);
            Assert.AreEqual(-6.02, LoudnessMeter.TruePeakDb(new[] { Sine(997, 0.5, 0.5) }), 0.1);
        }

        // ============================================================================================ ingestion rules
        static float[] AtLufs(double target, double seconds = 2.0)
        {
            var x = Sine(997, 0.5, seconds);
            double gain = Math.Pow(10, (target - LoudnessMeter.IntegratedLufs(new[] { x }, 48000)) / 20);
            return x.Select(v => (float)(v * gain)).ToArray();
        }

        static byte[] Wav(float[] mono, int rate = 48000, int bits = 16) => AudioIngestion.WriteWav(new[] { mono }, rate, bits);

        /// <summary>Ingestion rules (one test: the EditMode suite is capped at 100).</summary>
        [Test]
        public void Rules_AcceptACompliantFileAndRejectEachViolation()
        {
            Rules_AcceptACompliantFile();
            Rules_RejectEachViolationWithAReason();
        }

        void Rules_AcceptACompliantFile()
        {
            var r = AudioIngestion.Check($"{Root}/Matt/VOX_Matt_Angry_03.wav", Wav(AtLufs(-16)));
            Assert.IsTrue(r.Ok, r.ToString());
            Assert.AreEqual(-16.0, r.Lufs, 0.1);
            Assert.LessOrEqual(r.TruePeakDb, -1.0);
            Assert.AreEqual(48000, r.SampleRate);
            Assert.IsTrue(AudioIngestion.Check($"{Root}/Kim/SFX_Kim_Hurt_05.wav", Wav(AtLufs(-15.2), bits: 24)).Ok, "24-bit, within ±1 LU");
        }

        void Rules_RejectEachViolationWithAReason()
        {
            string ok = $"{Root}/Matt/VOX_Matt_Angry_03.wav";
            string Why(string path, byte[] bytes) => string.Join("; ", AudioIngestion.Check(path, bytes).Errors);

            StringAssert.Contains("sample rate 44100", Why(ok, Wav(AtLufs(-16), rate: 44100)));
            StringAssert.Contains("integrated loudness", Why(ok, Wav(AtLufs(-23))));
            StringAssert.Contains("true peak", Why(ok, Wav(Sine(997, 0.99, 2))));
            StringAssert.Contains("prefix", Why($"{Root}/Matt/VO_Matt_Angry_03.wav", Wav(AtLufs(-16))));
            StringAssert.Contains("folder 'Matt/'", Why($"{Root}/Kim/VOX_Matt_Angry_03.wav", Wav(AtLufs(-16))));
            StringAssert.Contains("not allowed", Why($"{Root}/Matt/VOX_Matt_Angry_03.mp3", new byte[16]));
            StringAssert.Contains("not a RIFF/WAVE", Why(ok, new byte[64]));

            // 32-bit float WAV: not PCM
            var floatWav = Wav(AtLufs(-16));
            BitConverter.GetBytes((ushort)3).CopyTo(floatWav, 20);
            StringAssert.Contains("integer PCM", Why(ok, floatWav));

            // OGG: Vorbis header parsed; Opus refused
            var vorbis = OggHeader("\u0001vorbis", 48000);
            var opus = OggHeader("OpusHead", 48000);
            Assert.AreEqual(("vorbis", 48000), (AudioIngestion.ReadOggHeader(vorbis).Codec, AudioIngestion.ReadOggHeader(vorbis).SampleRate));
            var good = AudioIngestion.Check($"{Root}/Matt/VOX_Matt_Angry_03.ogg", vorbis, new[] { AtLufs(-16) });
            Assert.IsTrue(good.Ok, good.ToString());
            StringAssert.Contains("must be Vorbis", Why($"{Root}/Matt/VOX_Matt_Angry_03.ogg", opus));
            StringAssert.Contains("sample rate 44100", string.Join(";", AudioIngestion.Check($"{Root}/Matt/VOX_Matt_Angry_03.ogg", OggHeader("\u0001vorbis", 44100), new[] { AtLufs(-16) }).Errors));

            // an unknown athlete is only a warning (files may arrive before the athlete does)
            var r = AudioIngestion.Check($"{Root}/Robot/VOX_Robot_Happy_01.wav", Wav(AtLufs(-16)));
            Assert.IsTrue(r.Ok);
            StringAssert.Contains("no roster athlete", r.Warnings.Single());
        }

        static byte[] OggHeader(string magic, int rate)
        {
            var b = new byte[28 + 30];
            System.Text.Encoding.ASCII.GetBytes("OggS").CopyTo(b, 0);
            b[26] = 1;                                                      // one segment
            b[27] = 30;
            int p = 28;
            var m = System.Text.Encoding.ASCII.GetBytes(magic);
            m.CopyTo(b, p);
            if (magic.StartsWith("\u0001")) { b[p + 11] = 1; BitConverter.GetBytes(rate).CopyTo(b, p + 12); }
            else { b[p + 9] = 1; BitConverter.GetBytes(rate).CopyTo(b, p + 12); }
            return b;
        }

        [Test]
        public void Normalize_ReachesTargetWithoutPassingTheCeiling()
        {
            Assert.AreEqual(7.0, AudioIngestion.NormalizationGainDb(-23, -10), 1e-9);
            Assert.AreEqual(-1.0 - (-4.0), AudioIngestion.NormalizationGainDb(-30, -4), 1e-9, "peak-limited: stops at −1 dBTP");
            Assert.AreEqual(0.0, AudioIngestion.NormalizationGainDb(LoudnessMeter.SilenceLufs, -120));

            var x = AtLufs(-28);
            double gain = AudioIngestion.NormalizationGainDb(LoudnessMeter.IntegratedLufs(new[] { x }, 48000), LoudnessMeter.TruePeakDb(new[] { x }));
            float k = (float)Math.Pow(10, gain / 20);
            var r = AudioIngestion.Check($"{Root}/Matt/VOX_Matt_Angry_03.wav", Wav(x.Select(v => v * k).ToArray(), bits: 24));
            Assert.IsTrue(r.Ok, r.ToString());
        }
    }
}
