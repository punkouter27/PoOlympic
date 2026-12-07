# Reference motions

Retargeted motion clips for motion-tracking training (mjlab `tasks/tracking`, BeyondMimic-style). Each `.npz` has the
keys mjlab's `MotionLoader` reads (`fps`, `joint_pos`, `joint_vel`, `body_pos_w`, `body_quat_w` [wxyz],
`body_lin_vel_w`, `body_ang_vel_w`), plus `qpos`, `joint_names`, `body_names` and `meta` (JSON: source, trim, quality).
Bodies and joints are in the athlete MJCF's order, world and free joint excluded, at the 50 Hz control rate.

Made by `tools/retarget_bvh.py` from a BVH clip (CMU joint names; RGB MoCap BVH exports use the same skeleton family).
**These are trial clips: no brain has been trained on them yet.** See "Before training" below.

| file | athlete | source | trim | style numbers |
|---|---|---|---|---|
| `grandma_cmu137_33_oldman_walk.npz` | GRANDMA | CMU 137_33 "Old Man Walk" | 2.5–22.5 s | 0.27 m/s, trunk lean 32°, knees bent |
| `grandma_cmu137_29_normal_walk.npz` | GRANDMA | CMU 137_29 "Normal Walk" (same actor) | 2.0–7.5 s | 0.89 m/s, trunk lean 9° |

Re-make them (the BVH files are not in the repo; get them from the CMU mirror below):

```powershell
uv run python tools/retarget_bvh.py 137_33.bvh --body grandma --start 2.5 --end 22.5 --ground frame --out assets/motions/grandma_cmu137_33_oldman_walk.npz --video old.gif
uv run python tools/retarget_bvh.py 137_29.bvh --body grandma --start 2.0 --end 7.5 --ground frame --out assets/motions/grandma_cmu137_29_normal_walk.npz --video normal.gif
```

## Known limits of these clips

- GRANDMA's ankle dorsiflexion tops out at +25°; the old-man crouch wants more, so `ankle_dorsi` sits at its limit in
  about half the frames and the foot tilts there. A tracker will have to do the same.
- Swing-foot clearance is low (median ~0.5 cm): expect toe scuffing unless a clearance term is added.
- The actor's gait is not symmetric; the retarget levels the two legs with one constant height per side.

## Before training

PoOlympic is a Unity app, so UNITE does not apply (owner rule of 2026-12-01 in `PoPunkouterSoftware/docs/unite/RULES.md`).
A tracking brain for these clips would be trained with this repo's own pipeline (mjlab + MuJoCo Warp, `Training/`).
None has been trained yet.

## Sources and licences

- CMU Graphics Lab Motion Capture Database, http://mocap.cs.cmu.edu. "The data used in this project was obtained from
  mocap.cs.cmu.edu. The database was created with funding from NSF EIA-0196217." Free for any use.
- BVH conversion by Bruce Hahne (cgspeed), via the mirror https://github.com/una-dinosauria/cmu-mocap.
- `tests/data/cmu_137_29_walk_0.6s.bvh` is 0.6 s of the same 137_29 take (test fixture).
