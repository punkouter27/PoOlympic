"""Convert a phone dance video (.mp4), a GVHMR SMPL output (.pt/.npz), or a built-in synthetic
celebration groove into a cross-rig PoOlympic Victory Dance JSON clip (and optional Mixamo FBX via Blender 5.2).

Outputs:
  Assets/_Project/Data/Resources/VictoryDances/<name>.json
  Assets/_Project/Animations/VictoryDances/<name>.fbx  (when --export-fbx is passed)

Examples:
  # Built-in starter victory groove + FBX
  Training\\.venv\\Scripts\\python.exe Training\\tools\\video_to_dance.py --input synthetic --name victory_groove --backend synthetic --export-fbx

  # Any phone dance video (.mp4) via local MediaPipe 3D pose tracking
  Training\\.venv\\Scripts\\python.exe Training\\tools\\video_to_dance.py --input my_dance.mp4 --name my_dance --backend mediapipe --export-fbx

  # Precomputed GVHMR .pt/.npz output on GPU
  Training\\.venv\\Scripts\\python.exe Training\\tools\\video_to_dance.py --input hmr4d_results.pt --name gvhmr_dance --backend gvhmr --export-fbx
"""

from __future__ import annotations

import argparse
import json
import math
import subprocess
from pathlib import Path
from typing import Any

import numpy as np
from scipy.signal import savgol_filter

ROOT = Path(__file__).resolve().parents[2]
DEFAULT_JSON_DIR = ROOT / "Assets" / "_Project" / "Data" / "Resources" / "VictoryDances"
DEFAULT_FBX_DIR = ROOT / "Assets" / "_Project" / "Animations" / "VictoryDances"
BLENDER_EXE = Path(r"C:\Program Files\Blender Foundation\Blender 5.2\blender.exe")
BLENDER_SCRIPT = Path(__file__).resolve().parent / "retarget_dance_blender.py"

MIXAMO_BONES = [
    "Hips",
    "Spine",
    "Spine2",
    "Neck",
    "LeftArm",
    "LeftForeArm",
    "RightArm",
    "RightForeArm",
    "LeftUpLeg",
    "LeftLeg",
    "LeftFoot",
    "RightUpLeg",
    "RightLeg",
    "RightFoot",
]


def normalize_quat(q: np.ndarray) -> np.ndarray:
    """Normalize quaternion [x, y, z, w]. Returns identity on degenerate input."""
    q = np.asarray(q, dtype=np.float64)
    n = float(np.linalg.norm(q))
    if not math.isfinite(n) or n < 1e-8:
        return np.array([0.0, 0.0, 0.0, 1.0], dtype=np.float64)
    q = q / n
    if q[3] < 0.0:
        q = -q
    return q


def quat_from_two_vectors(v_from: np.ndarray, v_to: np.ndarray) -> np.ndarray:
    """Shortest-arc quaternion [x, y, z, w] rotating unit vector v_from to v_to."""
    a = np.asarray(v_from, dtype=np.float64)
    b = np.asarray(v_to, dtype=np.float64)
    na, nb = np.linalg.norm(a), np.linalg.norm(b)
    if na < 1e-7 or nb < 1e-7:
        return np.array([0.0, 0.0, 0.0, 1.0], dtype=np.float64)
    a, b = a / na, b / nb
    dot = float(np.clip(np.dot(a, b), -1.0, 1.0))
    if dot > 0.999999:
        return np.array([0.0, 0.0, 0.0, 1.0], dtype=np.float64)
    if dot < -0.999999:
        axis = np.cross(np.array([1.0, 0.0, 0.0]), a)
        if np.linalg.norm(axis) < 1e-5:
            axis = np.cross(np.array([0.0, 0.0, 1.0]), a)
        axis = axis / np.linalg.norm(axis)
        return np.array([axis[0], axis[1], axis[2], 0.0], dtype=np.float64)
    cross = np.cross(a, b)
    q = np.array([cross[0], cross[1], cross[2], 1.0 + dot], dtype=np.float64)
    return normalize_quat(q)


def quat_from_euler_unity(rx_deg: float, ry_deg: float, rz_deg: float) -> np.ndarray:
    """Unity-convention ZXY intrinsic Euler degrees -> [x, y, z, w] quaternion."""
    rx, ry, rz = math.radians(rx_deg) * 0.5, math.radians(ry_deg) * 0.5, math.radians(rz_deg) * 0.5
    cx, sx = math.cos(rx), math.sin(rx)
    cy, sy = math.cos(ry), math.sin(ry)
    cz, sz = math.cos(rz), math.sin(rz)

    def mul(a, b):
        ax, ay, az, aw = a
        bx, by, bz, bw = b
        return np.array(
            [
                aw * bx + ax * bw + ay * bz - az * by,
                aw * by - ax * bz + ay * bw + az * bx,
                aw * bz + ax * by - ay * bx + az * bw,
                aw * bw - ax * bx - ay * by - az * bz,
            ],
            dtype=np.float64,
        )

    qx = np.array([sx, 0.0, 0.0, cx])
    qy = np.array([0.0, sy, 0.0, cy])
    qz = np.array([0.0, 0.0, sz, cz])
    return normalize_quat(mul(mul(qy, qx), qz))


def quat_from_axis_angle(aa: np.ndarray) -> np.ndarray:
    """Axis-angle vector (3,) in radians -> [x, y, z, w] quaternion."""
    aa = np.asarray(aa, dtype=np.float64)
    angle = float(np.linalg.norm(aa))
    if angle < 1e-8:
        return np.array([0.0, 0.0, 0.0, 1.0], dtype=np.float64)
    axis = aa / angle
    half = angle * 0.5
    s = math.sin(half)
    return normalize_quat(np.array([axis[0] * s, axis[1] * s, axis[2] * s, math.cos(half)]))


def smooth_trajectories(arr: np.ndarray, window: int = 7, poly: int = 2) -> np.ndarray:
    """Apply Savitzky-Golay smoothing along axis 0 when enough frames exist."""
    arr = np.asarray(arr, dtype=np.float64)
    n = arr.shape[0]
    w = min(window, n if n % 2 == 1 else n - 1)
    if w < poly + 2 or w < 3:
        return arr
    return savgol_filter(arr, window_length=w, polyorder=poly, axis=0)


def _bone_entry(bone: str, q: np.ndarray) -> dict[str, Any]:
    qn = normalize_quat(q)
    return {
        "bone": bone,
        "x": round(float(qn[0]), 5),
        "y": round(float(qn[1]), 5),
        "z": round(float(qn[2]), 5),
        "w": round(float(qn[3]), 5),
    }


def solve_landmarks_to_clip(landmarks_seq: np.ndarray, name: str, fps: float = 30.0) -> dict[str, Any]:
    """Convert MediaPipe 33-landmark world sequence (T, 33, 3) into a PoOlympic VictoryDanceClip dict.

    Canonical character T-pose faces Unity +X, +Y up, +Z left (left arm -> +Z, right arm -> -Z, legs -> -Y).
    """
    pts = smooth_trajectories(landmarks_seq)
    T = pts.shape[0]

    # Map MediaPipe camera coords (x right, y down, z away) into canonical Unity frame (+X fwd, +Y up, +Z left)
    # Person facing camera -> forward = -z_mp, up = -y_mp, left = -x_mp
    up_rest = np.array([0.0, 1.0, 0.0])
    down_rest = np.array([0.0, -1.0, 0.0])
    left_rest = np.array([0.0, 0.0, 1.0])
    right_rest = np.array([0.0, 0.0, -1.0])

    def to_unity(p_mp: np.ndarray) -> np.ndarray:
        return np.array([-p_mp[2], -p_mp[1], -p_mp[0]], dtype=np.float64)

    hip_ys = []
    for t in range(T):
        hip_c = 0.5 * (to_unity(pts[t, 23]) + to_unity(pts[t, 24]))
        hip_ys.append(hip_c[1])
    hip_y_base = float(np.median(hip_ys))

    frames = []
    for t in range(T):
        p = np.array([to_unity(pts[t, i]) for i in range(33)], dtype=np.float64)
        l_sh, r_sh = p[11], p[12]
        l_el, r_el = p[13], p[14]
        l_wr, r_wr = p[15], p[16]
        l_hip, r_hip = p[23], p[24]
        l_kn, r_kn = p[25], p[26]
        l_an, r_an = p[27], p[28]
        l_ft, r_ft = p[31], p[32]
        nose = p[0]

        hip_c = 0.5 * (l_hip + r_hip)
        sh_c = 0.5 * (l_sh + r_sh)
        spine_mid = 0.5 * (hip_c + sh_c)

        hip_y = float(np.clip(hip_c[1] - hip_y_base, -0.06, 0.08))
        bones = [
            _bone_entry("Hips", quat_from_two_vectors(left_rest, l_hip - r_hip)),
            _bone_entry("Spine", quat_from_two_vectors(up_rest, spine_mid - hip_c)),
            _bone_entry("Spine2", quat_from_two_vectors(up_rest, sh_c - spine_mid)),
            _bone_entry("Neck", quat_from_two_vectors(up_rest, nose - sh_c)),
            _bone_entry("LeftArm", quat_from_two_vectors(left_rest, l_el - l_sh)),
            _bone_entry("LeftForeArm", quat_from_two_vectors(left_rest, l_wr - l_el)),
            _bone_entry("RightArm", quat_from_two_vectors(right_rest, r_el - r_sh)),
            _bone_entry("RightForeArm", quat_from_two_vectors(right_rest, r_wr - r_el)),
            _bone_entry("LeftUpLeg", quat_from_two_vectors(down_rest, l_kn - l_hip)),
            _bone_entry("LeftLeg", quat_from_two_vectors(down_rest, l_an - l_kn)),
            _bone_entry("LeftFoot", quat_from_two_vectors(np.array([1.0, 0.0, 0.0]), l_ft - l_an)),
            _bone_entry("RightUpLeg", quat_from_two_vectors(down_rest, r_kn - r_hip)),
            _bone_entry("RightLeg", quat_from_two_vectors(down_rest, r_an - r_kn)),
            _bone_entry("RightFoot", quat_from_two_vectors(np.array([1.0, 0.0, 0.0]), r_ft - r_an)),
        ]
        frames.append({"hipY": round(hip_y, 5), "bones": bones})

    return {"name": name, "fps": round(float(fps), 2), "loop": True, "frames": frames}


def generate_synthetic_victory_groove(
    name: str = "victory_groove", fps: float = 30.0, duration_s: float = 3.0
) -> dict[str, Any]:
    """Generate a lively looping 3-second victory dance (overhead fist pumps, shoulder sway, knee groove)."""
    n_frames = max(12, int(round(fps * duration_s)))
    up_rest = np.array([0.0, 1.0, 0.0])
    down_rest = np.array([0.0, -1.0, 0.0])
    left_rest = np.array([0.0, 0.0, 1.0])
    right_rest = np.array([0.0, 0.0, -1.0])

    frames = []
    for i in range(n_frames):
        phase = (2.0 * math.pi * i) / float(n_frames)
        beat = phase * 3.0
        s = math.sin(beat)
        c = math.cos(beat)
        sway = math.sin(phase)

        hip_y = -0.025 * (1.0 - abs(s))
        pump_l = 0.5 + 0.5 * s
        pump_r = 0.5 - 0.5 * s

        # Direct vector-to-vector arm & leg poses in Unity frame (+X fwd, +Y up, +Z left)
        # Guaranteed zero arm-twist and unmistakable overhead fist-pump vs relaxed groove!
        l_arm_dir = np.array([0.22 + 0.12 * pump_l, -0.35 + 1.25 * pump_l, 0.85 - 0.42 * pump_l])
        l_fore_dir = np.array([0.38 + 0.20 * pump_l, 0.30 + 0.65 * pump_l, 0.45 - 0.28 * pump_l])
        r_arm_dir = np.array([0.22 + 0.12 * pump_r, -0.35 + 1.25 * pump_r, -(0.85 - 0.42 * pump_r)])
        r_fore_dir = np.array([0.38 + 0.20 * pump_r, 0.30 + 0.65 * pump_r, -(0.45 - 0.28 * pump_r)])

        l_thigh_dir = np.array([0.16 * abs(s), -0.96, 0.10 + 0.06 * sway])
        l_shin_dir = np.array([-0.26 * abs(s), -0.95, 0.06])
        r_thigh_dir = np.array([0.16 * abs(c), -0.96, -(0.10 - 0.06 * sway)])
        r_shin_dir = np.array([-0.26 * abs(c), -0.95, -0.06])

        bones = [
            _bone_entry("Hips", quat_from_two_vectors(up_rest, np.array([0.04 * abs(s), 1.0, 0.08 * sway]))),
            _bone_entry("Spine", quat_from_two_vectors(up_rest, np.array([0.06 * abs(s), 1.0, -0.06 * sway]))),
            _bone_entry("Spine2", quat_from_two_vectors(up_rest, np.array([-0.04 + 0.06 * c, 1.0, 0.08 * sway]))),
            _bone_entry("Neck", quat_from_two_vectors(up_rest, np.array([0.02, 1.0, -0.06 * sway]))),
            _bone_entry("LeftArm", quat_from_two_vectors(left_rest, l_arm_dir)),
            _bone_entry("LeftForeArm", quat_from_two_vectors(left_rest, l_fore_dir)),
            _bone_entry("RightArm", quat_from_two_vectors(right_rest, r_arm_dir)),
            _bone_entry("RightForeArm", quat_from_two_vectors(right_rest, r_fore_dir)),
            _bone_entry("LeftUpLeg", quat_from_two_vectors(down_rest, l_thigh_dir)),
            _bone_entry("LeftLeg", quat_from_two_vectors(down_rest, l_shin_dir)),
            _bone_entry(
                "LeftFoot", quat_from_two_vectors(np.array([1.0, 0.0, 0.0]), np.array([1.0, 0.08 * abs(s), 0.0]))
            ),
            _bone_entry("RightUpLeg", quat_from_two_vectors(down_rest, r_thigh_dir)),
            _bone_entry("RightLeg", quat_from_two_vectors(down_rest, r_shin_dir)),
            _bone_entry(
                "RightFoot", quat_from_two_vectors(np.array([1.0, 0.0, 0.0]), np.array([1.0, 0.08 * abs(c), 0.0]))
            ),
        ]
        frames.append({"hipY": round(hip_y, 5), "bones": bones})

    return {"name": name, "fps": round(float(fps), 2), "loop": True, "frames": frames}


def smpl_body_pose_to_clip(body_pose: np.ndarray, name: str, fps: float = 30.0) -> dict[str, Any]:
    """Convert SMPL/SMPL-X body_pose axis-angles (T, 21, 3) from GVHMR into a PoOlympic VictoryDanceClip dict."""
    pose = smooth_trajectories(np.asarray(body_pose, dtype=np.float64).reshape(-1, 21, 3))
    # SMPL body_pose indices (offset by -1 from full SMPL 24-joint table where 0 = pelvis):
    smpl_to_mixamo = {
        0: "LeftUpLeg",
        1: "RightUpLeg",
        2: "Spine",
        3: "LeftLeg",
        4: "RightLeg",
        5: "Spine2",
        6: "LeftFoot",
        7: "RightFoot",
        11: "Neck",
        15: "LeftArm",
        16: "RightArm",
        17: "LeftForeArm",
        18: "RightForeArm",
    }
    frames = []
    for t in range(pose.shape[0]):
        bones = [_bone_entry("Hips", np.array([0.0, 0.0, 0.0, 1.0]))]
        for j_idx, bname in smpl_to_mixamo.items():
            aa = pose[t, j_idx]
            # Convert SMPL (X left, Y up, Z fwd) -> Unity (X fwd, Y up, Z left) axis swap
            u_aa = np.array([aa[2], aa[1], aa[0]], dtype=np.float64)
            bones.append(_bone_entry(bname, quat_from_axis_angle(u_aa)))
        frames.append({"hipY": 0.0, "bones": bones})
    return {"name": name, "fps": round(float(fps), 2), "loop": True, "frames": frames}


DEFAULT_POSE_MODEL = Path(__file__).resolve().parent / "models" / "pose_landmarker_lite.task"
POSE_MODEL_URL = "https://storage.googleapis.com/mediapipe-models/pose_landmarker/pose_landmarker_lite/float16/latest/pose_landmarker_lite.task"


def extract_mediapipe_landmarks(video_path: Path, pose_model: Path | None = None) -> tuple[np.ndarray, float]:
    """Extract (T, 33, 3) world landmarks from a local video file using OpenCV + MediaPipe (Solutions or Tasks API)."""
    import cv2
    import mediapipe as mp

    cap = cv2.VideoCapture(str(video_path))
    if not cap.isOpened():
        raise FileNotFoundError(f"Could not open video: {video_path}")
    fps = float(cap.get(cv2.CAP_PROP_FPS) or 30.0)
    seq: list[np.ndarray] = []

    if hasattr(mp, "solutions") and hasattr(mp.solutions, "pose"):
        with mp.solutions.pose.Pose(static_image_mode=False, model_complexity=1) as pose:
            while True:
                ok, frame = cap.read()
                if not ok:
                    break
                rgb = cv2.cvtColor(frame, cv2.COLOR_BGR2RGB)
                res = pose.process(rgb)
                if res.pose_world_landmarks:
                    lm = np.array([[p.x, p.y, p.z] for p in res.pose_world_landmarks.landmark], dtype=np.float64)
                    seq.append(lm)
                elif seq:
                    seq.append(seq[-1].copy())
    elif hasattr(mp, "tasks") and hasattr(mp.tasks, "vision"):
        model_path = Path(pose_model) if pose_model else DEFAULT_POSE_MODEL
        if not model_path.exists():
            cap.release()
            raise FileNotFoundError(
                f"MediaPipe Tasks model not found at {model_path}. Download it once:\n"
                f'  mkdir "{model_path.parent}"; curl.exe -L "{POSE_MODEL_URL}" -o "{model_path}"'
            )
        from mediapipe.tasks import python as mp_py
        from mediapipe.tasks.python import vision as mp_vis

        options = mp_vis.PoseLandmarkerOptions(
            base_options=mp_py.BaseOptions(model_asset_path=str(model_path)),
            running_mode=mp_vis.RunningMode.VIDEO,
        )
        frame_idx = 0
        with mp_vis.PoseLandmarker.create_from_options(options) as landmarker:
            while True:
                ok, frame = cap.read()
                if not ok:
                    break
                rgb = cv2.cvtColor(frame, cv2.COLOR_BGR2RGB)
                mp_img = mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb)
                ts_ms = int(round((frame_idx / max(fps, 1.0)) * 1000.0))
                res = landmarker.detect_for_video(mp_img, ts_ms)
                frame_idx += 1
                if res.pose_world_landmarks:
                    lm = np.array([[p.x, p.y, p.z] for p in res.pose_world_landmarks[0]], dtype=np.float64)
                    seq.append(lm)
                elif seq:
                    seq.append(seq[-1].copy())
    else:
        cap.release()
        raise RuntimeError("Installed MediaPipe has neither solutions.pose nor tasks.vision.")

    cap.release()
    if len(seq) < 3:
        raise RuntimeError(f"No person detected in enough frames of {video_path} (got {len(seq)} frames).")
    return np.stack(seq, axis=0), fps


def load_gvhmr_file(path: Path) -> tuple[np.ndarray, float]:
    if path.suffix.lower() == ".npz":
        data = np.load(str(path))
        key = "body_pose" if "body_pose" in data else list(data.keys())[0]
        return np.asarray(data[key]), float(data["fps"]) if "fps" in data else 30.0
    if path.suffix.lower() in (".pt", ".pth"):
        import torch

        obj = torch.load(str(path), map_location="cpu", weights_only=False)
        if isinstance(obj, dict):
            if "smpl_params_global" in obj and "body_pose" in obj["smpl_params_global"]:
                return np.asarray(obj["smpl_params_global"]["body_pose"]), 30.0
            if "body_pose" in obj:
                return np.asarray(obj["body_pose"]), 30.0
        raise ValueError(f"Unrecognized GVHMR .pt layout in {path}")
    raise ValueError(
        f"Unsupported GVHMR input '{path.suffix}'. Pass a GVHMR hmr4d_results.pt or .npz file "
        "(see Training/tools/README_DANCE_PIPELINE.md)."
    )


def export_fbx_via_blender(json_path: Path, fbx_path: Path) -> None:
    if not BLENDER_EXE.exists():
        raise FileNotFoundError(f"Blender 5.2 not found at {BLENDER_EXE}")
    cmd = [
        str(BLENDER_EXE),
        "--background",
        "--python-exit-code",
        "1",
        "--python",
        str(BLENDER_SCRIPT),
        "--",
        "--json",
        str(json_path),
        "--fbx",
        str(fbx_path),
    ]
    print("[video_to_dance] Running Blender:", " ".join(cmd))
    subprocess.run(cmd, check=True)


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description="Convert video / GVHMR / synthetic groove to PoOlympic VictoryDance clip.")
    ap.add_argument("--input", required=True, help="Video path (.mp4/.mov/.webm), GVHMR (.pt/.npz), or 'synthetic'")
    ap.add_argument("--name", required=True, help="Output clip name (e.g. victory_groove)")
    ap.add_argument("--backend", choices=["mediapipe", "gvhmr", "synthetic"], default="mediapipe")
    ap.add_argument("--fps", type=float, default=30.0, help="Output FPS (used for synthetic or fallback)")
    ap.add_argument("--out-dir", type=Path, default=DEFAULT_JSON_DIR)
    ap.add_argument("--fbx-dir", type=Path, default=DEFAULT_FBX_DIR)
    ap.add_argument("--export-fbx", action="store_true", help="Also bake Mixamo FBX via headless Blender 5.2")
    ap.add_argument("--pose-model", type=Path, default=None, help="Path to MediaPipe pose_landmarker_lite.task")
    args = ap.parse_args(argv)

    clip_name = args.name.strip().lower().replace(" ", "_")
    if args.backend == "synthetic" or args.input.lower() == "synthetic":
        clip = generate_synthetic_victory_groove(name=clip_name, fps=args.fps, duration_s=3.0)
    elif args.backend == "mediapipe":
        lms, vid_fps = extract_mediapipe_landmarks(Path(args.input), pose_model=args.pose_model)
        clip = solve_landmarks_to_clip(lms, name=clip_name, fps=vid_fps or args.fps)
    elif args.backend == "gvhmr":
        body_pose, g_fps = load_gvhmr_file(Path(args.input))
        clip = smpl_body_pose_to_clip(body_pose, name=clip_name, fps=g_fps or args.fps)
    else:
        raise ValueError(f"Unknown backend: {args.backend}")

    args.out_dir.mkdir(parents=True, exist_ok=True)
    json_path = args.out_dir / f"{clip_name}.json"
    json_path.write_text(json.dumps(clip, separators=(",", ":")), encoding="utf-8")
    print(f"[video_to_dance] Wrote {json_path} ({len(clip['frames'])} frames @ {clip['fps']} fps)")

    if args.export_fbx:
        args.fbx_dir.mkdir(parents=True, exist_ok=True)
        fbx_path = args.fbx_dir / f"{clip_name}.fbx"
        export_fbx_via_blender(json_path, fbx_path)
        print(f"[video_to_dance] Wrote {fbx_path} ({fbx_path.stat().st_size / 1024:.1f} KB)")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
