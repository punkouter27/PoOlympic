# PoOlympics

Physics-driven humanoids (MATT, ZOMBIE, GRANDMA, KIM, TONG) compete in stadium events. Every body is simulated in MuJoCo
and driven by its own reinforcement-learning brain (PPO on MuJoCo Warp via mjlab, run in Unity through the Inference
Engine). No animation and no PhysX.

- Play: https://icy-field-055e0430f.6.azurestaticapps.net · status: https://icy-field-055e0430f.6.azurestaticapps.net/diag
- Unity 6000.6.9f1 (exact), URP, UI Toolkit, MuJoCo 3.11.0 (`Packages/org.mujoco`, embedded), WebGL + Android.
- Training: `Training/` (uv project, Python 3.11, MuJoCo Warp + mjlab), see `docs/DESIGN.md` and `docs/tasks.md`.

## Run locally
- Fresh clone: `git lfs pull`, open the folder in Unity 6000.6.9f1, scene `Assets/_Project/Scenes/MainMenu.unity`.
- Python: `cd Training; uv sync; uv run pytest tests -q -m "not slow"`.
- `Tab` (or the bottom-left debug button) shows FPS, episode reward, inference latency, curriculum stage and a training-speed benchmark button; after
  30 s without input the game runs itself (demo mode).

## Ratings, statistics and match history
- Elo (`Core/Runtime/AgentElo.cs` on `Competition/EloMath.cs`): K = 32, new athletes start at **1000** (owner rule
  2026-11-22, kept), floor 100, every rating rounded to 4 decimals so the same history saves the same text everywhere.
- Saved by `Competition/StatsStore.cs` as versioned JSON (`schema_version` 1, FNV-1a checksum): per-athlete stats (Elo and
  peak, pairwise wins/losses/draws, matches and outright match wins, signed streak and best/worst streaks, points and
  points-vs-field totals) and the last 250 matches (per character: best lane, place, points, Elo before/after).
  File `persistentDataPath/poolympic_stats.json` (PlayerPrefs `PoOlympic.Stats.*` on WebGL). Every save writes a temp
  copy, verifies it, rotates the current file into `.bak1` → `.bak2` → `.bak3` and swaps the temp in with one rename; a
  corrupt or missing save falls back to the newest valid backup (the broken file is kept as `.corrupt`), a save from a
  newer build is read but never overwritten. The old PlayerPrefs table `PoOlympic.AgentElo` (schema 0) is migrated once
  on first launch, then deleted. `GameSettings.ResetSave` wipes all of it. Tests use `AgentElo.UseMemoryStore()`.
- Demo mode rates too: every completed demo event updates the same ratings with the series' rule
  (`AgentElo.RecordEvent`: an athlete's best placing among its lanes, every pair of different athletes one game at
  K / (athletes − 1), ties ½, an athlete never plays its own copies). A demo event left or skipped records nothing.
- Main menu: an empty entrant slot reads "BYE". Heats (`MeetSeries`) are unchanged.

## Brackets, match hooks and speed
- `Competition/BracketScheduler.cs`: single elimination, double elimination (losers' side, grand final with optional
  reset) and free-for-all heats (balanced, serpentine, top 4 of each 8 advance). Seeding by rating, as given, or a
  seeded SplitMix64 shuffle; byes go to the top seeds as walkovers. Engine and tests only: not wired into the menu.
- `Competition/MatchLifecycle.cs`: `OnMatchStart`, `OnRoundEnd`, `OnMatchComplete`, plain C# events raised by
  `EventCompetition` and the bracket, independent of rendering and audio (listener errors isolated, nested hooks queued).
- Speed (`SimSpeedController.cs`, settings sheet): 0.5×, 1×, 2×, 4×, plus a headless fast-forward (20×, cameras off,
  audio paused; `SetFastForward` or the `-poolympic-fastforward` command-line flag). The 5 ms physics step never
  changes; only timeScale and the per-frame catch-up budget do. Event referees still time phases per rendered frame.

## Roster grid
`Data/Resources/RosterManifest.json` (schema `po-roster/1`) drives the menu's roster grid (`Roster/RosterGridView.cs`):
fixed-size slots in rows of 4 (8 wide), each with name, lanes held (×n), Elo badge, archetype and a validation dot
(Valid / Warning / Invalid, Invalid also in words). Empty slots read Unassigned, Locked (`"locked": true`, an
announced athlete) or Loading… while the manifest loads; every state has the same element tree and size, so nothing
moves when the grid fills in. Validation checks ids, names, sizes and that each unlocked athlete is in this build's
roster (`MeetLineup.Roster`).

## Athlete voices and SFX: the 5 × 5 matrix
- 5 emotions (Angry, Happy, Hurt, Insult, Celebrate) × 5 intensity tiers 01–05 per athlete (`Audio/VoiceMatrix.cs`).
  A normalized event magnitude in [0, 1] picks the tier by equal fifths (ArenaAudio's hit reactions use it).
- Files: `Assets/_Project/Environments/Audio/Characters/<EntityID>/<Prefix>_<EntityID>_<Emotion>_<01-05>.wav|.ogg`,
  Prefix `VOX` (voice line) or `SFX` (non-vocal effect), EntityID UpperCamelCase (`Matt`, `Zombie`, `Grandma`, `Kim`, `Tong`),
  e.g. `Matt/VOX_Matt_Angry_03.wav`. One recording per cell (the old 5-take layout was dropped on 2026-12-06).
- Ingestion rules (`Core/Editor/Audio/AudioIngestion.cs`, checked on import and by the manifest generator): `.wav`
  integer PCM or `.ogg` Vorbis, 48 kHz, −16 LUFS integrated (±1 LU), true peak ≤ −1.0 dBTP (BS.1770-4 meter,
  `LoudnessMeter.cs`). A file that breaks a rule is logged and not used. PoOlympic › Audio › Normalize Selected
  VOX-SFX WAVs applies the gain to reach −16 LUFS without passing −1 dBTP (48 kHz PCM only; it does not resample).
- `voices.json` (schema `po-voice-manifest/2`) lists every athlete × 25 cells with the VOX and SFX file names, their
  `exists` flags and the athlete's procedural `voice` profile. Drop a file at its path and the editor rewrites
  voices.json and rebinds `Data/Resources/CharacterVoiceBank.asset` (or run PoOlympic › Audio › Rebuild Voice Manifest).
- What plays: a recorded VOX when voices.json says it exists, else the procedural imitation (`CharacterVoiceSynth`,
  which still varies 5 takes per cell); a recorded SFX is layered on when there is one (SFX are never synthesized).
  No recordings exist today, so every voice is procedural. Synth-baked WAVs carry a placeholder marker and never count.
- Celebrate plays on an event win, for each medallist at the podium, and for the series champion.

## Eight athletes per event
Every event runs exactly 8 athletes, one per lane, in one heat (`EventCompetition.EntrantCount` = 8; it was 16 in
two rows of 8 from 2026-11-12). The menu's 8 entrant slots are filled from the roster; with only 4 roster athletes
the lanes repeat athletes, and each keeps its lane label (MATT `L<n>`, ZOMBIE `Z<n>`, GRANDMA `G<n>`, KIM `K<n>`, TONG `T<n>`), so
two MATTs read e.g. `L2` and `L6`. All 16 catalogue events are playable, built from the 8-lane roster scenes
(`Training/assets/*8_roster*`); the `*16_roster` assets stay in the repo, unused by Unity.
**Rebuild the scenes:** PoOlympic › Events › Build All 16 Playable 8-Athlete Events + Menu, then
PoOlympic › Events › Bake Missing Lightmaps (a rebuilt scene has no bake; ~1 min per scene, blocks the editor).

## Stadium lighting: outdoor daylight
Open-air look since 2026-12-06 (the closed-roof arena of 2026-09-28 is gone): the roof, ceiling, rigging, spot
fixtures, beam cones and video cube are hidden; one sun (45° up, soft shadows at full strength, Mixed) is the only
direct light, and the sky does the fill (skybox ambient, baked into lightmaps and probes with the sun's bounce). No
fill lights, no post-exposure lift. Code: `StadiumLook.StadiumLighting`; relight built scenes without a rebuild with
PoOlympic › Stadium › Apply outdoor daylight to all scenes, then bake.
Solo scenes stay solo: `Event_IronPedestal.unity` (practice, not in the menu) and the `Testbed_*` dev scenes.

## Deploy
`pwsh -File scripts/publish_webgl.ps1` (Unity closed, HEAD pushed): EditMode tests, WebGL build, GitHub release
`webgl-*`, which `.github/workflows/webgl.yml` deploys to Azure Static Web Apps. Details: `AGENTS.md`.

## Docs
`AGENTS.md` (conventions and repo notes), `docs/` (design, task log, training log), `SCREENSHOTS/` (UI before/after
reports).
