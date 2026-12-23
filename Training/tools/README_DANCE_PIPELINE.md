# PoOlympics Dance Animation Pipeline (Free & Local)

Every PoOlympic athlete (`Matt`, `Kim`, `Grandma`, `Zombie`, `Tong`, `Grandpa`) uses standard **Mixamo bone names**, so one dance clip works across **all 6 athletes automatically** — and winners keep smiling & looking straight into the post-race close-up camera while they dance!

---

## Option A — Turn Any Phone Dance Video (`.mp4`) Into a Victory Dance (100% Free & Local)

No cloud uploads, logins, or subscriptions needed. Uses OpenCV + MediaPipe 3D pose tracking on your PC (and optionally Blender 5.2 to export an `.fbx` copy):

```powershell
# Convert a phone video directly into a live Unity victory dance
Training\.venv\Scripts\python.exe Training\tools\video_to_dance.py `
  --input path\to\my_dance.mp4 `
  --name my_dance `
  --backend mediapipe `
  --export-fbx
```

What it creates:
- `Assets\_Project\Data\Resources\VictoryDances\my_dance.json` *(loaded automatically by every winner after races!)*
- `Assets\_Project\Animations\VictoryDances\my_dance.fbx` *(ready to inspect in Unity or Blender!)*

**Quick filming tips for crisp results:**
- Keep your whole body (head to shoes) inside the frame.
- Use steady lighting and a tripod/prop for your phone.
- 5–12 seconds of dancing loops nicely after every race!

---

## Option B — Drop In Any Mixamo `.fbx` (Rokoko Video, DeepMotion, Mixamo Library, QuickMagic)

1. Download any dance `.fbx` mapped to the **Mixamo skeleton**.
2. In Unity, open the top menu:
   **`PoOlympic → Animations → Import Dance FBX to VictoryDances...`**
3. Pick your `.fbx` file — Unity configures it as a looping Humanoid clip and saves its cross-rig JSON into `Assets/_Project/Data/Resources/VictoryDances/`.
4. Use **`PoOlympic → Animations → Reimport All Dance FBXs`** any time you drop multiple `.fbx` files into `Assets/_Project/Animations/VictoryDances/`.

---

## Option C — Optional High-Quality Local GPU Capture (GVHMR on RTX 2060)

If you clone [GVHMR](https://github.com/zju3dv/GVHMR) locally (requires signing into the official SMPL-X website to download `SMPLX_NEUTRAL.npz`):

```powershell
# Convert a GVHMR output .pt / .npz directly into a Unity Victory Dance
Training\.venv\Scripts\python.exe Training\tools\video_to_dance.py `
  --input path\to\hmr4d_results.pt `
  --name gvhmr_dance `
  --backend gvhmr `
  --export-fbx
```

---

## Built-In Starter Clip

PoOlympics ships with **`victory_groove`** (generated via `--backend synthetic --export-fbx`) so every winning athlete dances immediately out of the box.
