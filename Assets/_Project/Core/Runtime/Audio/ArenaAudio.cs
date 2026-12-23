using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Audio;

namespace PoOlympic
{
    /// <summary>
    /// Feature 10 + GFX/sound idea 8 — stadium audio that follows the action (clips: Kenney CC0, Gregor Quendel crowd
    /// recordings CC-BY 4.0, generated announcer / event SFX):
    ///   mixer            Audio/PoOlympicMix.mixer: Master › Crowd / Sfx / Ui / Announcer; a snapshot per phase (Ready
    ///                    hush, Live, Result swell) blended with "Announce" (crowd + SFX ducked) while the PA talks
    ///   crowd            2D bed + four 3D crowd sectors on the stands (AudioAnchor_Crowd_*): camera cuts change the mix;
    ///                    volume and pitch rise with TensionMeter.Tension, a rhythmic tension layer fades in
    ///   reactions        crowd reaction on a near fall / fall / save; a big cheer for the winner and a new record
    ///   impacts          3D body slams / cube hits at the contact (MuJoCo contact force), the hot athlete's footsteps;
    ///                    steel rings and glass knocks under them; scrapes per sliding athlete, a whoosh on a cube
    ///                    in flight, the most tired athlete's breathing
    ///   event cues       countdown ticks, starter's gun (races) or whistle (arenas) at GO, buzzer when an athlete is
    ///                    out, air horn at the result, fanfare for the medal ceremony, camera shutters with the flashes
    ///   announcer        PA voice (AudioAnchor_PA_Centre, slap-back echo + the arena reverb zone), chime before the big
    ///                    calls: to your marks / set, lead changes, "is out", what a save, photo finish, "Lane N wins!",
    ///                    new world record, next heat — one line at a time, queued, stale lines dropped
    ///   hit-stop         the listener's low-pass closes while ImpactFx freezes time (70 ms thump)
    ///   athlete voices   CharacterVoiceBank (5 emotions x 5 variants x 5 levels): hurt on falls / slams, angry when out,
    ///                    insult on a lead change, happy on a save, CELEBRATE for the event winner, each medallist at the
    ///                    ceremony (gold 5, silver 4, bronze 3) and the series champion (PlayDetachedCelebration)
    /// Sources are scene objects (built by the FX upgrade); 3D voices come from a small round-robin pool.
    /// </summary>
    [DefaultExecutionOrder(170)]
    public class ArenaAudio : MonoBehaviour
    {
        public MonoBehaviour board;                    // IBroadcastBoard
        public TensionMeter tension;
        public CrowdDirector crowd;
        public AudioSource bed, tensionLayer, stinger, ui;
        public AudioSource[] voices;                   // 3D pool
        public AudioSource[] crowdSectors;             // 3D crowd loops on the stands
        public AudioSource pa, eventSfx;
        [Tooltip("3D loops, one per sliding athlete, fastest first (AthleteTelemetry.SlideSpeed): scrape / foot drag.")]
        public AudioSource[] scrapes;
        [Tooltip("Slide speed (m/s) where the scrape starts and where it is at full volume.")]
        public float scrapeFrom = 1.2f, scrapeFull = 4.5f, scrapeMax = 0.45f;
        [Tooltip("3D loop on the fastest pool cube in flight (Doppler on): speed (m/s) where it starts / is at full volume.")]
        public AudioSource whoosh;
        public MjCubePool cubes;
        public float whooshFrom = 2f, whooshFull = 8f, whooshMax = 0.5f;
        [Tooltip("3D breathing loop on the most tired athlete (AthleteTelemetry.Fatigue from breathFrom up).")]
        public AudioSource breath;
        public float breathFrom = 0.35f, breathMax = 0.3f;
        public AudioLowPassFilter listenerLowPass;

        [Header("Clips")]
        public AudioClip[] cheers, reactions, bodySlams, cubeHits, thuds, footsteps;
        [Tooltip("Layered over a footstep / slam on that surface (AthleteTelemetry Surface): steel ring, glass knock.")]
        public AudioClip[] metalHits, glassHits;
        public AudioClip recordChime, goBong, countTick;
        public AudioClip starterGun, whistle, airHorn, buzzer, paChime, fanfare, cameraFlash;

        [Header("Announcer (index = lane - 1)")]
        public AudioClip[] winLines = new AudioClip[8];
        public AudioClip[] outLines = new AudioClip[8];
        public AudioClip[] leadLines = new AudioClip[8];
        public AudioClip recordLine, marksLine, setLine, saveLine, nextHeatLine, resultLine, photoFinishLine;

        [Header("Character Voices")]
        public CharacterVoiceBank characterVoices;
        public float characterVoiceCooldown = 1.6f;
        public float globalCharacterVoiceCooldown = 0.45f;
        [Range(0f, 1.5f)] public float characterVoiceVolume = 0.85f;
        [Tooltip("Layer procedural bioacoustic animal vocalizations per agent (MATT=Lion/Stag, ZOMBIE=Raven/Hyena, GRANDMA=Songbird/Owl, KIM=Cheetah/Falcon).")]
        public bool enableAnimalVoices = true;
        [Range(0f, 1f)] public float animalVoiceBlend = 0.65f;

        [Header("Mixer")]
        public AudioMixer mixer;
        public AudioMixerSnapshot snapReady, snapLive, snapResult, snapAnnounce;

        [Header("Mix")]
        [Range(0, 1)] public float master = 0.9f;
        public float bedMin = 0.28f, bedMax = 0.62f;
        public float tensionFrom = 0.4f, tensionFull = 0.85f, tensionMax = 0.55f;
        public float reactionCooldown = 2.5f;
        public float leadCallCooldown = 7f, saveCallCooldown = 8f;
        [Tooltip("Lead-gap (m) under which a race result is called a photo finish.")]
        public float photoFinishGap = 0.25f;

        /// <summary>Raised whenever an athlete speaks a voice line (used by FaceExpressionController for mood &amp; lip-sync).</summary>
        public static event System.Action<PolicyRunner, CharacterEmotion, float> VoiceSpoken;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetAudioStatics()
        {
            VoiceSpoken = null;
            s_detached = null;
        }

        IBroadcastBoard B => board as IBroadcastBoard;
        // the player's volume settings on top of the scene's mix (GameSettings; the mixer snapshots still duck per phase)
        float Master => master * GameSettings.VolMaster;
        float CrowdVol => Master;
        float SfxVol => Master;
        float PaVol => Master;
        int _voice, _heat = -1;
        string _banner = "";
        BoardPhase _phase = BoardPhase.Ready;
        float _lastReaction = -99f, _lastLead = -99f, _lastSave = -99f, _liveSince, _resultAt = -1f, _nextClick;
        float _lastAnyCharVoice = -99f;
        readonly System.Random _rng = new(7);
        readonly Dictionary<PolicyRunner, float> _lastStep = new();
        readonly Dictionary<PolicyRunner, float> _lastCharVoice = new();
        readonly HashSet<PolicyRunner> _out = new();
        PolicyRunner _leader;
        bool _marksCalled, _setCalled, _winCalled;
        readonly List<(AudioClip clip, bool chime, float until)> _queue = new();
        float _paBusyUntil, _duck;
        AudioMixerSnapshot _phaseSnap;

        void OnEnable()
        {
            AthleteTelemetry.Impact += OnImpact;
            if (tension != null)
            {
                tension.NearFall += OnNearFall;
                tension.Fall += OnFall;
                tension.Save += OnSave;
            }
            if (bed != null && !bed.isPlaying) bed.Play();
            if (tensionLayer != null && !tensionLayer.isPlaying) { tensionLayer.volume = 0f; tensionLayer.Play(); }
            if (crowdSectors != null)
                foreach (var s in crowdSectors)
                    if (s != null && s.clip != null && !s.isPlaying) { s.time = (float)_rng.NextDouble() * s.clip.length; s.Play(); }
            _phaseSnap = snapReady;
        }

        void OnDisable()
        {
            AthleteTelemetry.Impact -= OnImpact;
            if (tension != null)
            {
                tension.NearFall -= OnNearFall;
                tension.Fall -= OnFall;
                tension.Save -= OnSave;
            }
        }

        void Update()
        {
            float now = Time.unscaledTime;
            float t = tension != null ? tension.Tension : 0.3f;
            var acoustics = CrowdAcousticsCue.Compute(t, 22f, GameSettings.Weather);
            float k = 1f - Mathf.Exp(-3f * Time.unscaledDeltaTime);
            float bedTarget = CrowdVol * Mathf.Lerp(bedMin, bedMax, t) * (0.85f + 0.35f * acoustics.RoarGain);
            if (bed != null)
            {
                bed.volume = Mathf.Lerp(bed.volume, bedTarget * (crowdSectors != null && crowdSectors.Length > 0 ? 0.55f : 1f), k);
                bed.pitch = Mathf.Lerp(bed.pitch, Mathf.Lerp(0.97f, 1.06f, t), k);
            }
            if (crowdSectors != null)
                foreach (var s in crowdSectors)
                    if (s != null) { s.volume = Mathf.Lerp(s.volume, bedTarget * 0.9f, k); s.pitch = bed != null ? bed.pitch : 1f; }
            if (tensionLayer != null)
                tensionLayer.volume = Mathf.Lerp(tensionLayer.volume, CrowdVol * tensionMax * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(tensionFrom, tensionFull, t)), k);

            HitStopFilter();
            Shutters(now);
            Scrape();
            Whoosh();
            Breath();

            var b = B;
            if (b != null)
            {
                if (b.Heat != _heat) NewHeat(b);
                Countdown(b);
                if (b.BoardState != _phase) PhaseChange(b, now);
                if (b.BoardState == BoardPhase.Live) LiveCalls(b, now);
                if (b.BoardState == BoardPhase.Result && !_winCalled && _resultAt >= 0f && now - _resultAt > 0.7f) WinnerCall(b);
            }
            Announcer(now);
            Mix();
        }

        // ------------------------------------------------------------------------------------------ game flow
        void NewHeat(IBroadcastBoard b)
        {
            bool first = _heat < 0;
            _heat = b.Heat;
            _banner = "";
            _out.Clear();
            _leader = null;
            _marksCalled = _setCalled = _winCalled = false;
            _resultAt = -1f;
            _queue.Clear();
            if (!first) Say(nextHeatLine, chime: true, ttl: 4f);
        }

        void Countdown(IBroadcastBoard b)
        {
            // countdown ticks / GO from the banner text ("3", "2", "1", "GO")
            var banner = b.Banner ?? "";
            if (banner == _banner) return;
            if (banner.Length == 1 && char.IsDigit(banner[0]))
            {
                Ui(countTick, 0.6f);
                if (!_marksCalled) { _marksCalled = true; Say(marksLine, ttl: 2.5f); }
                if (banner == "1" && !_setCalled && Race) { _setCalled = true; Say(setLine, ttl: 1f); }
            }
            else if (b.BoardState == BoardPhase.Live && banner.Length > 0)
            {
                Ui(goBong, 0.45f);                                                 // GO! / HOLD! / SPIN!
                Event(Race ? starterGun : whistle, Race ? 1f : 0.8f);
            }
            _banner = banner;
        }

        bool Race => tension == null || tension.kind == BroadcastDirector.Kind.Race;

        void PhaseChange(IBroadcastBoard b, float now)
        {
            if (b.BoardState == BoardPhase.Live) _liveSince = now;
            if (b.BoardState == BoardPhase.Result)
            {
                Stinger(Pick(cheers), 0.9f);
                Event(airHorn, 0.75f);
                _resultAt = now;
            }
            _phase = b.BoardState;
            _phaseSnap = _phase switch { BoardPhase.Live => snapLive, BoardPhase.Result => snapResult, _ => snapReady };
        }

        void LiveCalls(IBroadcastBoard b, float now)
        {
            var rows = b.Rows.ToList();
            foreach (var r in rows)
                if (r.bad && r.runner != null && _out.Add(r.runner) && now - _liveSince > 0.5f)
                {
                    Event(buzzer, 0.35f);
                    Say(Line(outLines, r.name), ttl: 2.5f);
                    PlayCharacterVoice(r.runner, CharacterEmotion.Angry, 4);
                }
            if (!Race || rows.Count == 0) return;
            var lead = rows.FirstOrDefault(r => !r.bad).runner;
            if (lead != null && lead != _leader)
            {
                if (_leader != null && now - _liveSince > 2f && now - _lastLead > leadCallCooldown)
                {
                    _lastLead = now;
                    Say(Line(leadLines, rows.First(r => r.runner == lead).name), ttl: 1.5f);
                    PlayCharacterVoice(lead, CharacterEmotion.Insult, 3);
                    PlayCharacterVoice(_leader, CharacterEmotion.Angry, 3);
                }
                _leader = lead;
            }
            // Keep slow climbs (e.g., AlpineRamp) lively with periodic effort voice + facial expression
            if (lead != null && now - _liveSince > 4.0f && now - _lastAnyCharVoice > 6.0f)
                PlayCharacterVoice(lead, CharacterEmotion.Happy, 2);
        }

        void WinnerCall(IBroadcastBoard b)
        {
            _winCalled = true;
            var rows = b.Rows.ToList();
            var w = rows.FirstOrDefault(r => r.place == 1);
            if (w.name == null) { Say(resultLine, chime: true, ttl: 3f); return; }
            bool photo = Race && tension != null && !float.IsNaN(tension.LeadGapM) && tension.LeadGapM < photoFinishGap;
            if (photo) Say(photoFinishLine, chime: true, ttl: 3f);
            Say(Line(winLines, w.name), chime: !photo, ttl: 5f);
            PlayCharacterVoice(w.runner, CharacterEmotion.Celebrate, photo ? 5 : 4, ignoreGlobalCooldown: true);
            var runnerUp = rows.LastOrDefault(r => r.place >= 4 && r.runner != null && r.runner != w.runner);
            if (runnerUp.runner == null)
                runnerUp = rows.LastOrDefault(r => r.place >= 2 && r.runner != null && r.runner != w.runner);
            if (runnerUp.runner != null)
                PlayCharacterVoice(runnerUp.runner, CharacterEmotion.Sad, 3, ignoreGlobalCooldown: true);
            // procedural crowd chant for the winner
            if (w.runner != null && w.runner.Contract != null)
            {
                string winBody = w.runner.Contract.BodyName.ToUpperInvariant();
                var chant = CharacterVoiceSynth.GetCrowdChant(winBody, 3);
                if (chant != null) Stinger(chant, 0.35f);
            }
        }

        static AudioClip Line(AudioClip[] lines, string laneName)
        {
            if (lines == null || string.IsNullOrEmpty(laneName)) return null;
            var digits = new string(laneName.Where(char.IsDigit).ToArray());
            return int.TryParse(digits, out int lane) && lane >= 1 && lane <= lines.Length ? lines[lane - 1] : null;
        }

        /// <summary>BroadcastHud: a new world record was set.</summary>
        public void NewRecord()
        {
            Ui(recordChime, 0.9f);
            Stinger(Pick(cheers), 1f);
            _queue.Clear();
            Say(recordLine, chime: true, ttl: 4f);
            if (crowd != null) crowd.Record();
        }

        /// <summary>PodiumCeremony: the medal ceremony starts.</summary>
        public void Fanfare() => Event(fanfare, 0.8f);

        /// <summary>PodiumCeremony: a medallist (place 1..3) celebrates on the podium — gold 5, silver 4, bronze 3.</summary>
        public void MedalCelebration(PolicyRunner runner, int place)
        {
            if (place < 1 || place > 3) return;
            PlayCharacterVoice(runner, CharacterEmotion.Celebrate, 6 - place, ignoreGlobalCooldown: place == 1);
        }

        /// <summary>
        /// MeetSeries: the series champion's victory whoop (level 5). The series returns to the menu right after, so the
        /// clip plays on one shared, persistent 2D source that survives scene changes (created once, reused: no runtime
        /// Instantiate/Destroy churn).
        /// </summary>
        public static void PlayDetachedCelebration(string characterId, int expressiveness = 5)
        {
            if (!Application.isPlaying || string.IsNullOrWhiteSpace(characterId)) return;
            var bank = CharacterVoiceBank.Default;
            int variant = UnityEngine.Random.Range(0, CharacterVoiceSynth.VariantsPerEmotion);
            var clip = bank.GetClip(characterId, CharacterEmotion.Celebrate, variant, expressiveness);
            if (clip == null) return;
            if (s_detached == null)
            {
                var go = new GameObject("ChampionCelebration");
                DontDestroyOnLoad(go);
                s_detached = go.AddComponent<AudioSource>();
                s_detached.spatialBlend = 0f;
                s_detached.ignoreListenerPause = true;
            }
            s_detached.PlayOneShot(clip, 0.85f * GameSettings.VolMaster);
        }

        static AudioSource s_detached;

        void OnNearFall(PolicyRunner r)
        {
            React(0.55f);
            PlayCharacterVoice(r, CharacterEmotion.Hurt, 3);
        }

        void OnFall(PolicyRunner r)
        {
            React(0.75f);
            PlayCharacterVoice(r, CharacterEmotion.Hurt, 5, ignoreGlobalCooldown: true);
        }

        void OnSave(PolicyRunner r)
        {
            React(0.7f, cheer: true);
            PlayCharacterVoice(r, CharacterEmotion.Happy, 4);
            if (Time.unscaledTime - _lastSave > saveCallCooldown) { _lastSave = Time.unscaledTime; Say(saveLine, ttl: 1.5f); }
        }

        void React(float volume, bool cheer = false)
        {
            if (Time.unscaledTime - _lastReaction < reactionCooldown) return;
            _lastReaction = Time.unscaledTime;
            Stinger(Pick(cheer ? cheers : reactions), volume * (cheer ? 0.6f : 1f));
        }

        // ------------------------------------------------------------------------------------------ announcer
        void Say(AudioClip clip, bool chime = false, float ttl = 3f)
        {
            if (clip == null || pa == null) return;
            if (_queue.Count >= 3) _queue.RemoveAt(0);
            _queue.Add((clip, chime, Time.unscaledTime + ttl));
        }

        void Announcer(float now)
        {
            if (pa == null || now < _paBusyUntil) return;
            _queue.RemoveAll(q => q.until < now);                 // a lead change 5 s late is worse than none
            if (_queue.Count == 0) return;
            var (clip, chime, _) = _queue[0];
            _queue.RemoveAt(0);
            float lead = 0f;
            if (chime && paChime != null)
            {
                pa.PlayOneShot(paChime, 0.55f * PaVol);
                lead = 0.75f;
            }
            if (lead > 0f) { _delayed = clip; _delayedAt = now + lead; }
            else pa.PlayOneShot(clip, PaVol);
            _paBusyUntil = now + lead + clip.length + 0.25f;
        }

        AudioClip _delayed;
        float _delayedAt;

        void LateUpdate()
        {
            if (_delayed != null && Time.unscaledTime >= _delayedAt) { pa.PlayOneShot(_delayed, PaVol); _delayed = null; }
        }

        void Mix()
        {
            float target = Time.unscaledTime < _paBusyUntil ? 1f : 0f;
            _duck = Mathf.MoveTowards(_duck, target, Time.unscaledDeltaTime * (target > _duck ? 5f : 1.5f));
            if (mixer == null || _phaseSnap == null) return;
            if (snapAnnounce != null)
                mixer.TransitionToSnapshots(new[] { _phaseSnap, snapAnnounce }, new[] { 1f - _duck, _duck }, 0.05f);
            else _phaseSnap.TransitionTo(0.3f);
        }

        // ------------------------------------------------------------------------------------------ effects
        void HitStopFilter()
        {
            if (listenerLowPass == null) return;
            bool frozen = Time.timeScale < 0.01f;
            float want = frozen ? 700f : 22000f;
            listenerLowPass.cutoffFrequency = Mathf.Lerp(listenerLowPass.cutoffFrequency, want, frozen ? 1f : 1f - Mathf.Exp(-10f * Time.unscaledDeltaTime));
            listenerLowPass.enabled = listenerLowPass.cutoffFrequency < 21000f;
        }

        void Shutters(float now)
        {
            if (crowd == null || cameraFlash == null || eventSfx == null || crowd.FlashLevel <= 0f || now < _nextClick) return;
            eventSfx.pitch = Random(0.9f, 1.15f);
            eventSfx.PlayOneShot(cameraFlash, 0.18f * SfxVol * crowd.FlashLevel);
            _nextClick = now + Random(0.05f, 0.3f) / Mathf.Max(0.3f, crowd.FlashLevel);
        }

        /// <summary>A looping 3D voice whose volume follows `u` (0 = fade out and stop).</summary>
        void Loop(AudioSource s, float u, float max, Vector3 at, float pitch)
        {
            if (s == null || s.clip == null) return;
            if (Time.timeScale < 0.01f) u = 0f;
            s.volume = Mathf.Lerp(s.volume, u * max * SfxVol, 1f - Mathf.Exp(-12f * Time.unscaledDeltaTime));
            if (u > 0f)
            {
                s.transform.position = at;
                s.pitch = pitch;
                if (!s.isPlaying) s.Play();
            }
            else if (s.isPlaying && s.volume < 0.005f) s.Stop();
        }

        readonly List<AthleteTelemetry> _sliders = new();

        /// <summary>Surface drag: a looping 3D voice on each of the fastest-sliding athletes (crawlers' knees, a fall
        /// that skids, a braking foot); volume and pitch follow the slide speed, steel and glass sound higher.</summary>
        void Scrape()
        {
            if (scrapes == null || scrapes.Length == 0) return;
            _sliders.Clear();
            foreach (var t in AthleteTelemetry.All)
                if (t != null && t.Ready && t.Contacts > 0 && t.SlideSpeed > scrapeFrom) _sliders.Add(t);
            _sliders.Sort((a, b) => b.SlideSpeed.CompareTo(a.SlideSpeed));
            // ponytail: voices go by rank, so one can hop athletes when two swap places; pin voice to athlete if that is ever heard
            for (int i = 0; i < scrapes.Length; i++)
            {
                var t = i < _sliders.Count ? _sliders[i] : null;
                float u = t != null ? Mathf.InverseLerp(scrapeFrom, scrapeFull, t.SlideSpeed) : 0f;
                float loadMod = t != null ? Mathf.Clamp(0.75f + 0.25f * t.GroundWeights, 0.6f, 1.3f) : 1f;
                float surface = t == null || t.SlideSurface == Surface.Track ? 1f : t.SlideSurface == Surface.Metal ? 1.35f : 1.6f;
                Loop(scrapes[i], Mathf.Clamp01(u * loadMod), scrapeMax, t != null ? t.SlidePoint : default, Mathf.Lerp(0.7f, 1.35f, u) * surface);
            }
        }

        /// <summary>A thrown cube is heard coming: one loop on the fastest cube in flight.</summary>
        void Whoosh()
        {
            if (whoosh == null || cubes == null) return;
            float u = cubes.Fastest(out var at, out float speed) ? Mathf.InverseLerp(whooshFrom, whooshFull, speed) : 0f;
            float wind = GameSettings.Weather == WeatherPreset.Rain ? 4.5f : 1.0f;
            var aero = AeroDopplerCue.Compute(wind, 0f, speed);
            Loop(whoosh, u, whooshMax, at, Mathf.Clamp(Mathf.Lerp(0.8f, 1.3f, u) * aero.DopplerRatio, 0.7f, 1.6f));
        }

        /// <summary>The most tired athlete is heard breathing, harder and faster as the fatigue fills.</summary>
        void Breath()
        {
            if (breath == null) return;
            AthleteTelemetry worst = null;
            foreach (var t in AthleteTelemetry.All)
                if (t != null && t.Ready && (worst == null || t.Fatigue > worst.Fatigue)) worst = t;
            float u = worst != null ? Mathf.InverseLerp(breathFrom, 1f, worst.Fatigue) : 0f;
            Loop(breath, u, breathMax, worst != null ? worst.PelvisPosition + Vector3.up * 0.5f : default, Mathf.Lerp(0.9f, 1.3f, u));
        }

        /// <summary>What the surface adds to a hit on it: a steel ring, a glass knock; nothing on the track.</summary>
        void SurfaceLayer(ImpactEvent e, float volume) =>
            Voice(Pick(e.surface == Surface.Metal ? metalHits : e.surface == Surface.Glass ? glassHits : null), e.position, volume, Random(0.92f, 1.08f));

        /// <summary>How a hit of `ratio` body weights sounds: loudness grows with the log of the force (as hearing does),
        /// and big hits and heavy bodies sound lower (22 kg ZOMBIE ≈ +19 %, 80 kg MATT = 1).</summary>
        static (float volume, float pitch) HitSound(ImpactEvent e, float ratio, float floor)
        {
            float mass = e.weightRatio > 0f ? e.forceN / (e.weightRatio * 9.81f) : 80f;
            float size = Mathf.Pow(80f / Mathf.Clamp(mass, 15f, 120f), 0.14f);
            float ke = 1f + 0.03f * Mathf.Clamp(e.speedMps, 0f, 5f);
            return (Mathf.Clamp01((floor + 0.28f * Mathf.Log(1f + ratio, 2f)) * ke), size * Mathf.Lerp(1.1f, 0.82f, Mathf.InverseLerp(1f, 6f, ratio)));
        }

        void OnImpact(ImpactEvent e)
        {
            PoOlympicLiveHub.LatestGranularCue = GranularContactCue.Compute(e.forceN, e.speedMps, e.surface);
            switch (e.kind)
            {
                case ImpactEvent.Kind.FootStrike:
                    if (tension == null || tension.Hot != e.runner || e.speedMps < 0.4f) return;
                    if (_lastStep.TryGetValue(e.runner, out var last) && Time.time - last < 0.18f) return;
                    _lastStep[e.runner] = Time.time;
                    var (stepVol, stepPitch) = HitSound(e, e.weightRatio, 0f);
                    Voice(Pick(footsteps), e.position, Mathf.Clamp(stepVol, 0.2f, 0.7f), stepPitch * Random(0.95f, 1.05f));
                    SurfaceLayer(e, Mathf.Clamp(stepVol, 0.2f, 0.7f) * 0.5f);
                    break;
                case ImpactEvent.Kind.BodySlam:
                    float need = e.runner != null && e.runner.crawlSteering ? 2.5f : 1.0f;
                    if (e.weightRatio < need) return;
                    var (slamVol, slamPitch) = HitSound(e, e.weightRatio / need, 0.15f);
                    Voice(e.weightRatio > 3f * need ? Pick(bodySlams) : Pick(thuds), e.position, slamVol, slamPitch * Random(0.96f, 1.04f));
                    SurfaceLayer(e, slamVol * 0.8f);
                    if (e.weightRatio >= 1.5f * need)
                    {
                        PlayCharacterReaction(e.runner, CharacterEmotion.Hurt, Mathf.InverseLerp(1.5f * need, 5.5f * need, e.weightRatio));
                    }
                    break;
                case ImpactEvent.Kind.CubeHit:
                    if (e.weightRatio < 0.1f) return;
                    // a cube is 2 kg whoever it hits: its own pitch, louder with the force
                    Voice(Pick(cubeHits), e.position, Mathf.Clamp01(0.4f + 0.3f * Mathf.Log(1f + 4f * e.weightRatio, 2f)), Random(0.95f, 1.1f));
                    if (e.weightRatio >= 0.4f)
                    {
                        PlayCharacterReaction(e.runner, CharacterEmotion.Angry, Mathf.InverseLerp(0.4f, 3.0f, e.weightRatio));
                    }
                    break;
            }
        }

        /// <summary>A reaction to an event of normalized magnitude 0..1 (e.g. a hit's force between "felt" and "huge"):
        /// the 5×5 voice/SFX matrix picks the intensity tier (VoiceMatrix.Tier, equal fifths).</summary>
        public void PlayCharacterReaction(PolicyRunner runner, CharacterEmotion emotion, float magnitude, bool ignoreGlobalCooldown = false) =>
            PlayCharacterVoice(runner, emotion, VoiceMatrix.Tier(magnitude), ignoreGlobalCooldown);

        /// <summary>Play a character's emotional voice clip (HAPPY, ANGRY, HURT, INSULT, CELEBRATE) at intensity tier 1..5,
        /// with the cell's recorded non-vocal SFX layered on when there is one.</summary>
        public void PlayCharacterVoice(PolicyRunner runner, CharacterEmotion emotion, int expressiveness, bool ignoreGlobalCooldown = false)
        {
            if (runner == null) return;
            float now = Time.unscaledTime;
            if (!ignoreGlobalCooldown && now - _lastAnyCharVoice < globalCharacterVoiceCooldown) return;
            if (_lastCharVoice.TryGetValue(runner, out float last) && now - last < characterVoiceCooldown) return;

            var bank = characterVoices != null ? characterVoices : (characterVoices = CharacterVoiceBank.Default);
            string id = Odds.BodyOf(runner);
            int variant = _rng.Next(CharacterVoiceSynth.VariantsPerEmotion);
            int lvl = Mathf.Clamp(expressiveness, 1, CharacterVoiceSynth.ExpressivenessLevels);
            var clip = bank.GetClip(id, emotion, variant, lvl);
            if (clip == null) return;

            _lastAnyCharVoice = now;
            _lastCharVoice[runner] = now;
            Vector3 pos = runner.PelvisTransform != null ? runner.PelvisTransform.position : runner.transform.position;
            float vol = characterVoiceVolume * Mathf.Lerp(0.55f, 1f, (lvl - 1) / 4f);
            Voice(clip, pos, vol, Random(0.97f, 1.03f));
            VoiceSpoken?.Invoke(runner, emotion, Mathf.Clamp01(lvl / 5f));
            var sfx = bank.GetSfxClip(id, emotion, lvl);
            if (sfx != null) Voice(sfx, pos, vol, 1f);

            // procedural bioacoustic animal vocalization scaled by live simulation telemetry
            if (enableAnimalVoices && animalVoiceBlend > 0.01f)
            {
                var callKind = emotion switch
                {
                    CharacterEmotion.Celebrate => AnimalVoiceSynth.CallKind.VictoryCall,
                    CharacterEmotion.Insult => AnimalVoiceSynth.CallKind.LeadTaunt,
                    CharacterEmotion.Hurt => lvl >= 4 ? AnimalVoiceSynth.CallKind.ImpactYelp : AnimalVoiceSynth.CallKind.DangerAlarm,
                    CharacterEmotion.Angry => AnimalVoiceSynth.CallKind.DangerAlarm,
                    CharacterEmotion.Sad => AnimalVoiceSynth.CallKind.SadWhimper,
                    _ => AnimalVoiceSynth.CallKind.EffortGrunt,
                };
                float tVal = tension != null ? tension.Tension : 0.25f;
                var route = MascotVocalRoute.Resolve(id, tVal, PoOlympicLiveHub.CloudPolicy);
                PoOlympicLiveHub.LatestMascotRoute = route;
                var state = BuildAthleteAudioState(runner, (lvl - 1) / 4f, tVal);
                var animalClip = AnimalVoiceSynth.GetClip(id, callKind, state, variant);
                if (animalClip != null) Voice(animalClip, pos, vol * animalVoiceBlend, Random(0.98f, 1.02f));
            }
        }

        /// <summary>A continuous bioacoustic state snapshot of one athlete (fatigue, speed, danger) for its animal call.</summary>
        static AnimalVoiceSynth.SimAudioState BuildAthleteAudioState(PolicyRunner runner, float baseIntensity, float globalTension)
        {
            if (runner == null) return new AnimalVoiceSynth.SimAudioState(baseIntensity, 0f, 0f, globalTension);
            var tel = runner.GetComponent<AthleteTelemetry>();
            float fatigue = runner.BioLimits != null ? runner.BioLimits.PeakFatigue : (tel != null ? tel.Fatigue : 0f);
            float speed = tel != null ? tel.SpeedMps : 0f;
            float danger = tel != null && !float.IsNaN(tel.Confidence) ? Mathf.Clamp01(1f - tel.Confidence) : globalTension;
            return new AnimalVoiceSynth.SimAudioState(baseIntensity, fatigue, speed, Mathf.Max(danger, globalTension * 0.6f));
        }

        void Voice(AudioClip clip, Vector3 at, float volume, float pitch)
        {
            if (clip == null || voices == null || voices.Length == 0) return;
            var v = voices[_voice];
            _voice = (_voice + 1) % voices.Length;
            v.transform.position = at;
            v.pitch = pitch;
            v.PlayOneShot(clip, volume * SfxVol);
        }

        void Event(AudioClip clip, float volume)
        {
            if (clip == null) return;
            var s = eventSfx != null ? eventSfx : stinger;
            if (s == null) return;
            s.pitch = 1f;
            s.PlayOneShot(clip, volume * SfxVol);
        }

        void Stinger(AudioClip clip, float volume) { if (clip != null && stinger != null) stinger.PlayOneShot(clip, volume * CrowdVol); }
        void Ui(AudioClip clip, float volume) { if (clip != null && ui != null) ui.PlayOneShot(clip, volume * Master); }
        AudioClip Pick(AudioClip[] clips) => clips == null || clips.Length == 0 ? null : clips[_rng.Next(clips.Length)];
        float Random(float a, float b) => a + (float)_rng.NextDouble() * (b - a);
    }
}
