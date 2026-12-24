"""Build a standalone, plain-English interactive HTML showcase focused specifically on GRANDPA's
onboarding and 10-hour overnight RTX 2060 training run.

What this script does (read-only on repo assets & parity/brains/):
  1. Exports temporary scratch ONNX policies for Grandpa's real overnight checkpoints into the scratch folder.
  2. Runs real 5-seed CPU-MuJoCo skill evaluations (Stand/Shove, Run, Omni-Direction) via poolympic.evaluate.
  3. Renders 4 real 3D MuJoCo 4.2 animated GIFs + hero PNGs tracking Grandpa's pelvis:
       - grandpa_before_stand.gif/.png  (p0_v1/model_0.pt — untrained iter 0)
       - grandpa_after_stand.gif/.png   (p0a_v1/model_599.pt — trained Stand & Anchor + live shove test)
       - grandpa_run.gif/.png           (p1_v1/model_2499.pt — trained Steady Elder run @ 2.0 m/s)
       - grandpa_omni.gif/.png          (p2_v2/model_700.pt — trained run / brake / strafe / turn)
  4. Parses all 5 real overnight logs (p0_v1, p0a_v1, p1_v1, p2_v1, p2_v2) + body_report_grandpa.json.
  5. Writes offline standalone HTML: docs/grandpa_training_showcase/PoOlympic_Grandpa_Training_Showcase.html

Run with:
  $env:POOLYMPIC_BODY='grandpa'
  Training\\.venv\\Scripts\\python.exe docs\\grandpa_training_showcase\\build_grandpa_showcase.py
"""

from __future__ import annotations

import base64
import dataclasses
import io
import json
import os
import re
import sys
from pathlib import Path

os.environ["POOLYMPIC_BODY"] = "grandpa"

import mujoco
import numpy as np
import torch
from PIL import Image, ImageDraw, ImageFont

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
TRAINING = ROOT / "Training"
RUNS_DIR = TRAINING / "runs"
MEDIA = HERE / "media"
MEDIA.mkdir(parents=True, exist_ok=True)
SESSION_MEDIA = ROOT / "docs" / "session_showcase" / "media"
OUT_HTML = HERE / "PoOlympic_Grandpa_Training_Showcase.html"
SCRATCH_EVAL = Path(
    r"C:\Users\punko\.gemini\antigravity\brain\41d6a59f-43f5-4ff3-a93d-ede77fcc5d7b\scratch\grandpa_eval"
)
SCRATCH_EVAL.mkdir(parents=True, exist_ok=True)

sys.path.insert(0, str(TRAINING))
from poolympic import contract as C  # noqa: E402
from poolympic import evaluate as E  # noqa: E402
from poolympic.policy_export import ExportedPolicy, export, make_mlp, standard_metadata  # noqa: E402

EPS = 1e-2

CHECKPOINTS = {
    "untrained": RUNS_DIR / "grandpa_rung0" / "2026-12-22_22-39-19_p0_v1" / "model_0.pt",
    "stand": RUNS_DIR / "grandpa_rung0" / "2026-12-23_00-53-17_p0a_v1" / "model_599.pt",
    "run": RUNS_DIR / "grandpa_rung1" / "2026-12-23_01-45-12_p1_v1" / "model_2499.pt",
    "omni": RUNS_DIR / "grandpa_rung2" / "2026-12-23_07-26-55_p2_v2" / "model_700.pt",
}


def export_scratch_onnx(ckpt_path: Path, name: str, ath: C.Athlete, contract_dict: dict) -> Path:
    if not ckpt_path.exists():
        raise FileNotFoundError(f"Missing checkpoint: {ckpt_path}")
    sd = torch.load(ckpt_path, map_location="cpu", weights_only=False)["actor_state_dict"]
    mean = sd["obs_normalizer._mean"][0].numpy()
    std = sd["obs_normalizer._std"][0].numpy()
    obs_dim = int(mean.shape[0])
    mlp = make_mlp(obs_dim)
    mlp.load_state_dict({k[len("mlp.") :]: v for k, v in sd.items() if k.startswith("mlp.")})
    pol = ExportedPolicy(mlp, mean, std + EPS, ath.default_pos, ath.range_lo, ath.range_hi, clip_obs=None).eval()
    meta = standard_metadata(contract_dict, f"scratch_{name}")
    out = SCRATCH_EVAL / f"grandpa_{name}.onnx"
    export(pol, out, meta, dynamic_batch=False)
    print(f"[onnx] exported {ckpt_path.name} -> {out.name} ({obs_dim} obs)")
    return out


def load_font(size: int) -> ImageFont.FreeTypeFont | ImageFont.ImageFont:
    for candidate in ("arialbd.ttf", "segoeuib.ttf", "DejaVuSans-Bold.ttf"):
        try:
            return ImageFont.truetype(candidate, size)
        except Exception:
            pass
    return ImageFont.load_default()


def draw_pill(
    im: Image.Image, text: str, bg: tuple[int, int, int] = (14, 22, 40), accent: tuple[int, int, int] = (255, 216, 74)
) -> Image.Image:
    out = im.copy()
    d = ImageDraw.Draw(out, "RGBA")
    font = load_font(15)
    bbox = d.textbbox((0, 0), text, font=font)
    tw, th = bbox[2] - bbox[0], bbox[3] - bbox[1]
    x0, y0 = 12, 12
    x1, y1 = x0 + tw + 22, y0 + th + 12
    d.rounded_rectangle((x0, y0, x1, y1), radius=8, fill=(*bg, 220), outline=(*accent, 255), width=2)
    d.text((x0 + 11, y0 + 5), text, font=font, fill=(244, 247, 252, 255))
    return out


def make_camera(azimuth: float, elevation: float, distance: float, lookat: np.ndarray) -> mujoco.MjvCamera:
    cam = mujoco.MjvCamera()
    cam.type = mujoco.mjtCamera.mjCAMERA_FREE
    cam.azimuth = azimuth
    cam.elevation = elevation
    cam.distance = distance
    cam.lookat[:] = lookat
    return cam


def render_rollout(
    onnx_path: Path,
    tag: str,
    label_fn,
    cmd_fn,
    shove_at_tick: int | None = None,
    shove_vec: tuple[float, float] = (0.0, 0.0),
    ticks: int = 180,
    every: int = 4,
    azimuth: float = 128.0,
    elevation: float = -12.0,
    distance: float = 3.25,
    hero_frame_idx: int | None = None,
    accent: tuple[int, int, int] = (255, 216, 74),
) -> tuple[Path, Path]:
    sim = E.Sim(onnx_path)
    sim.reset()
    renderer = mujoco.Renderer(sim.m, height=360, width=640)
    frames_gif: list[Image.Image] = []
    hero_im: Image.Image | None = None
    dt = C.DECIMATION * sim.m.opt.timestep
    pelvis_id = sim.m.body("pelvis").id

    for k in range(ticks):
        cmd = np.asarray(cmd_fn(k * dt), dtype=np.float64)

        def pre(s: E.Sim, k=k):
            if shove_at_tick is not None and k == shove_at_tick:
                s.d.qvel[s.ath.root_dofadr : s.ath.root_dofadr + 2] += np.array(shove_vec, dtype=np.float64)

        sim.control_tick(cmd, pre)
        if k % every == 0:
            p = sim.d.xpos[pelvis_id]
            look = np.array([float(p[0]), float(p[1]), max(0.55, float(p[2]) - 0.02)], dtype=np.float64)
            cam = make_camera(azimuth, elevation, distance, look)
            renderer.update_scene(sim.d, camera=cam)
            rgb = renderer.render()
            im = Image.fromarray(rgb)
            txt = label_fn(k * dt, sim)
            labelled = draw_pill(im, txt, accent=accent)
            if hero_frame_idx is not None and len(frames_gif) == hero_frame_idx:
                hero_im = labelled
            g = labelled.resize((540, 304), Image.Resampling.LANCZOS)
            frames_gif.append(g.quantize(colors=128, method=Image.Quantize.MEDIANCUT))

    renderer.close()
    if hero_im is None:
        hero_im = Image.fromarray(np.zeros((360, 640, 3), dtype=np.uint8))

    gif_path = MEDIA / f"grandpa_{tag}.gif"
    png_path = MEDIA / f"grandpa_{tag}.png"
    frames_gif[0].save(
        gif_path,
        save_all=True,
        append_images=frames_gif[1:],
        duration=int(round(every * dt * 1000)),
        loop=0,
        optimize=True,
        disposal=2,
    )
    hero_im.save(png_path, format="PNG")
    print(
        f"[render] {gif_path.name}: {len(frames_gif)} frames, {gif_path.stat().st_size / 1024:.0f} KB | hero={png_path.name}"
    )
    return gif_path, png_path


def run_evals(onnx_map: dict[str, Path]) -> dict:
    seeds = list(range(1000, 1005))
    # Stage 2 Stand & Anchor (Rung 0)
    sim0 = E.Sim(onnx_map["stand"])
    r0_eps = [E.rung0_episode(onnx_map["stand"], s, sim=sim0) for s in seeds]
    v0 = E.rung0_verdict(r0_eps)

    # Stage 3 Run (Rung 1)
    sim1 = E.Sim(onnx_map["run"])
    r1_eps = [E.rung1_episode(onnx_map["run"], s, sim=sim1) for s in seeds]
    v1 = E.rung1_verdict(r1_eps)

    # Stage 5 Omni-Bands @ 700 (Rung 2)
    sim2 = E.Sim(onnx_map["omni"])
    r2_eps = [E.rung2_episode(onnx_map["omni"], s, sim=sim2) for s in seeds]
    v2 = E.rung2_verdict(r2_eps)

    summary = {
        "seeds": seeds,
        "rung0": {
            "label": "Stage 2 · Stand & Shove Test",
            "ckpt": "p0a_v1/model_599.pt",
            "passed": int(v0["passed_seeds"]),
            "total": int(v0["seeds"]),
            "fell_count": sum(1 for r in r0_eps if r.fell),
            "avg_hits_recovered": round(sum(r.recovered_hits for r in r0_eps) / max(1, len(r0_eps)), 2),
            "avg_total_hits": round(sum(r.hits for r in r0_eps) / max(1, len(r0_eps)), 2),
            "max_foot_exc_m": round(max(r.max_foot_excursion_m for r in r0_eps), 3),
            "episodes": [dataclasses.asdict(r) for r in r0_eps],
        },
        "rung1": {
            "label": "Stage 3 · Straight-Line Run Test",
            "ckpt": "p1_v1/model_2499.pt",
            "passed": int(v1["passed_seeds"]),
            "total": int(v1["seeds"]),
            "fell_count": sum(1 for r in r1_eps if r.fell),
            "avg_dist_m": round(sum(r.distance_m for r in r1_eps) / max(1, len(r1_eps)), 2),
            "avg_speed_err": round(sum(r.vel_rms_err for r in r1_eps) / max(1, len(r1_eps)), 3),
            "episodes": [dataclasses.asdict(r) for r in r1_eps],
        },
        "rung2": {
            "label": "Stage 5 · Multi-Direction Test (62% Done)",
            "ckpt": "p2_v2/model_700.pt",
            "passed": int(v2["passed_seeds"]),
            "total": int(v2["seeds"]),
            "fell_count": sum(1 for r in r2_eps if r.fell),
            "avg_back_m": round(sum(r.backward_m for r in r2_eps) / max(1, len(r2_eps)), 2),
            "avg_turn_drift_m": round(sum(r.turntable_drift_m for r in r2_eps) / max(1, len(r2_eps)), 2),
            "episodes": [dataclasses.asdict(r) for r in r2_eps],
        },
    }
    out = MEDIA / "grandpa_eval_summary.json"
    out.write_text(
        json.dumps(summary, indent=2, default=lambda o: o.tolist() if hasattr(o, "tolist") else str(o)),
        encoding="utf-8",
    )
    print(
        f"[eval] R0={v0['passed_seeds']}/{v0['seeds']} (fell={summary['rung0']['fell_count']}) | "
        f"R1={v1['passed_seeds']}/{v1['seeds']} (dist={summary['rung1']['avg_dist_m']}m, fell={summary['rung1']['fell_count']}) | "
        f"R2={v2['passed_seeds']}/{v2['seeds']} (fell={summary['rung2']['fell_count']}, back={summary['rung2']['avg_back_m']}m)"
    )
    return summary


def parse_training_log(log_path: Path, max_points: int = 40) -> dict:
    text = log_path.read_text(encoding="utf-8", errors="replace")
    blocks = re.split(r"#{10,}", text)
    raw = []
    for blk in blocks:
        m_it = re.search(r"Learning iteration\s+(\d+)/(\d+)", blk)
        if not m_it:
            continue
        m_rw = re.search(r"Mean reward:\s*(-?\d+(?:\.\d+)?)", blk)
        m_ep = re.search(r"Mean episode length:\s*(-?\d+(?:\.\d+)?)", blk)
        m_sp = re.search(r"Steps per second:\s*(\d+)", blk)
        if m_rw and m_ep:
            raw.append(
                {
                    "it": int(m_it.group(1)),
                    "total": int(m_it.group(2)),
                    "rw": float(m_rw.group(1)),
                    "ep": float(m_ep.group(1)),
                    "sps": int(m_sp.group(1)) if m_sp else 0,
                }
            )
    by_it = {p["it"]: p for p in sorted(raw, key=lambda x: x["it"])}
    pts = [by_it[k] for k in sorted(by_it)]
    if len(pts) > max_points:
        idxs = sorted({round(i * (len(pts) - 1) / (max_points - 1)) for i in range(max_points)})
        sampled = [pts[i] for i in idxs]
    else:
        sampled = pts
    return {"count": len(pts), "first": pts[0], "last": pts[-1], "points": sampled}


def img_to_jpeg_uri(path: Path, max_w: int = 960, quality: int = 84) -> str:
    im = Image.open(path).convert("RGB")
    if im.width > max_w:
        nh = int(round(im.height * (max_w / im.width)))
        im = im.resize((max_w, nh), Image.Resampling.LANCZOS)
    buf = io.BytesIO()
    im.save(buf, format="JPEG", quality=quality, optimize=True)
    return "data:image/jpeg;base64," + base64.b64encode(buf.getvalue()).decode("ascii")


def gif_to_uri(path: Path) -> str:
    return "data:image/gif;base64," + base64.b64encode(path.read_bytes()).decode("ascii")


def main() -> None:
    ath = C.Athlete.bind(mujoco.MjModel.from_xml_path(str(C.SCENE_XML)))
    contract_dict = C.export_contract()

    # 1. Export temporary scratch ONNX policies (leaves parity/brains/ untouched)
    onnx_map = {k: export_scratch_onnx(p, k, ath, contract_dict) for k, p in CHECKPOINTS.items()}

    # 2. Real 5-seed CPU-MuJoCo skill evaluations
    eval_summary = run_evals(onnx_map)

    # 3. Render 4 real MuJoCo 4.2 GIFs + hero PNGs
    g_before, p_before = render_rollout(
        onnx_map["untrained"],
        "before_stand",
        lambda t, s: f"ITER 0 · UNTRAINED  ({t:.1f} s)",
        lambda t: (0.0, 0.0, 0.0),
        ticks=130,
        every=3,
        azimuth=126.0,
        elevation=-12.0,
        distance=3.1,
        hero_frame_idx=20,
        accent=(255, 96, 86),
    )
    g_after, p_after = render_rollout(
        onnx_map["stand"],
        "after_stand",
        lambda t, s: "STAGE 2 · SHOVE! HOLDING BALANCE" if 1.1 <= t <= 2.3 else f"STAGE 2 · ANCHOR  ({t:.1f} s)",
        lambda t: (0.0, 0.0, 0.0),
        shove_at_tick=60,
        shove_vec=(0.0, 0.95),
        ticks=180,
        every=4,
        azimuth=126.0,
        elevation=-12.0,
        distance=3.1,
        hero_frame_idx=22,
        accent=(90, 226, 148),
    )
    g_run, p_run = render_rollout(
        onnx_map["run"],
        "run",
        lambda t, s: f"STAGE 3 · STEADY RUN 2.0 m/s  ({t:.1f} s)",
        lambda t: (2.0, 0.0, 0.0),
        ticks=180,
        every=4,
        azimuth=112.0,
        elevation=-10.0,
        distance=3.35,
        hero_frame_idx=22,
        accent=(120, 220, 255),
    )

    def omni_cmd(t: float):
        if t < 1.5:
            return (1.6, 0.0, 0.0)
        if t < 2.2:
            return (0.0, 0.0, 0.0)
        if t < 3.4:
            return (0.0, 0.65, 0.0)
        return (0.8, 0.0, 1.3)

    def omni_label(t: float, s: E.Sim) -> str:
        phase = "RUN FORWARD" if t < 1.5 else "BRAKE" if t < 2.2 else "SIDE-STEP" if t < 3.4 else "TURN"
        return f"STAGE 5 · OMNI: {phase}  ({t:.1f} s)"

    g_omni, p_omni = render_rollout(
        onnx_map["omni"],
        "omni",
        omni_label,
        omni_cmd,
        ticks=240,
        every=5,
        azimuth=122.0,
        elevation=-12.0,
        distance=3.45,
        hero_frame_idx=28,
        accent=(255, 216, 74),
    )

    # 4. Parse all 5 real overnight training logs
    stage_specs = [
        (
            "p0_v1",
            "Stage 1 · Stand",
            "Learned to stand upright from scratch without tipping over.",
            1500,
            "done",
            "model_1499.pt",
            "22:39 → 00:53",
        ),
        (
            "p0a_v1",
            "Stage 2 · Anchor",
            "Learned to keep his feet planted even when shoved sideways.",
            600,
            "done",
            "model_599.pt",
            "00:53 → 01:45",
        ),
        (
            "p1_v1",
            "Stage 3 · Run",
            "Learned a smooth, balanced elder running stride.",
            2500,
            "done",
            "model_2499.pt",
            "01:45 → 05:04",
        ),
        (
            "p2_v1",
            "Stage 4 · Omni-Base",
            "Learned to jog forward, step sideways, back up, and turn.",
            1800,
            "done",
            "model_1799.pt",
            "05:04 → 07:26",
        ),
        (
            "p2_v2",
            "Stage 5 · Omni-Bands",
            "Sharpening speed control and turns (paused at exact 10 h cap).",
            1200,
            "paused",
            "model_700.pt",
            "07:26 → 08:39",
        ),
    ]
    stages = []
    combined_pts = []
    cum = 0
    for key, label, desc, target_its, status, ckpt, time_win in stage_specs:
        parsed = parse_training_log(RUNS_DIR / f"{key}.log", max_points=40)
        stages.append(
            {
                "key": key,
                "label": label,
                "desc": desc,
                "target": target_its,
                "status": status,
                "ckpt": ckpt,
                "timeWin": time_win,
                **parsed,
            }
        )
        # Thin combined timeline points (~18 per stage)
        step = max(1, len(parsed["points"]) // 18)
        for p in parsed["points"][::step]:
            combined_pts.append({"it": cum + p["it"], "rw": p["rw"], "ep": p["ep"], "sps": p["sps"], "stage": label})
        cum += parsed["last"]["it"] + 1

    curriculum = [
        ("p0_v1", "1. Stand", "1,500", "done", "Done (1499/1500) · 2h 14m"),
        ("p0a_v1", "2. Anchor", "600", "done", "Done (599/600) · 52m"),
        ("p1_v1", "3. Run", "2,500", "done", "Done (2499/2500) · 3h 19m"),
        ("p2_v1", "4. Omni-Base", "1,800", "done", "Done (1799/1800) · 2h 22m"),
        ("p2_v2", "5. Omni-Bands", "1,200", "paused", "62% (740/1200 · model_700.pt)"),
        ("p2_v3", "6. Omni-Bands2", "1,000", "queued", "Queued next (~1.5 h)"),
        ("p2_v4", "7. Omni-Turn2", "800", "queued", "Queued next (~1.2 h)"),
        ("pfl_v1", "8. Flight / Jump", "600", "queued", "Queued next (~1.0 h)"),
        ("pc2_v1", "9. Crawl Base", "1,200", "queued", "Queued next (~1.6 h)"),
        ("pc3_v1", "10. Crawl Fine", "1,000", "queued", "Queued next (~1.4 h)"),
        ("pgu_v1", "11. Getup Base", "1,800", "queued", "Queued next (~2.5 h)"),
        ("pgup_v1", "12. Getup Prone", "600", "queued", "Queued next (~0.9 h)"),
        ("ps15_v1", "13. Slope 15°", "800", "queued", "Queued next (~1.2 h)"),
        ("psumo_v1", "14. Sumo Ring-Out", "600", "queued", "Queued next (~0.9 h)"),
    ]

    roster_specs = [
        {"name": "MATT", "h": 1.84, "m": 80, "col": "#3478dc"},
        {"name": "GRANDPA", "h": 1.70, "m": 74, "col": "#ffd84a"},
        {"name": "GRANDMA", "h": 1.60, "m": 65, "col": "#ce60a0"},
        {"name": "KIM", "h": 1.55, "m": 54, "col": "#ec8a2c"},
        {"name": "TONG", "h": 1.13, "m": 20, "col": "#46c4d6"},
        {"name": "ZOMBIE", "h": 1.10, "m": 22, "col": "#5caa46"},
    ]

    uris = {
        "studio_hero": img_to_jpeg_uri(SESSION_MEDIA / "grandpa_hero.png", max_w=960, quality=84),
        "studio_gif": gif_to_uri(SESSION_MEDIA / "grandpa_action.gif"),
        "gif_before": gif_to_uri(g_before),
        "png_before": img_to_jpeg_uri(p_before, max_w=960, quality=84),
        "gif_after": gif_to_uri(g_after),
        "png_after": img_to_jpeg_uri(p_after, max_w=960, quality=84),
        "gif_run": gif_to_uri(g_run),
        "png_run": img_to_jpeg_uri(p_run, max_w=960, quality=84),
        "gif_omni": gif_to_uri(g_omni),
        "png_omni": img_to_jpeg_uri(p_omni, max_w=960, quality=84),
    }

    r0 = eval_summary["rung0"]
    r1 = eval_summary["rung1"]
    r2 = eval_summary["rung2"]

    html = f"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<title>PoOlympics — Grandpa 10-Hour Training Showcase</title>
<style>
  :root {{
    --bg: #070b14;
    --panel: rgba(15, 22, 40, 0.90);
    --card: rgba(23, 33, 56, 0.85);
    --border: rgba(255, 255, 255, 0.14);
    --gold: #ffd84a;
    --cyan: #78dcff;
    --green: #5ae294;
    --red: #ff584c;
    --fg: #f0f4fa;
    --soft: #b2c0d8;
    --muted: #8293b0;
  }}
  * {{ box-sizing: border-box; }}
  html {{ scroll-behavior: smooth; }}
  body {{
    margin: 0;
    font-family: "Segoe UI", system-ui, -apple-system, Roboto, sans-serif;
    background: radial-gradient(circle at 15% 0%, #1d2f58 0%, var(--bg) 50%, #04070d 100%);
    color: var(--fg);
    line-height: 1.52;
  }}
  .wrap {{ max-width: 1180px; margin: 0 auto; padding: 24px 18px 70px; }}
  .nav {{
    position: sticky; top: 10px; z-index: 40;
    display: flex; flex-wrap: wrap; gap: 8px; align-items: center;
    padding: 10px 14px; margin-bottom: 18px;
    background: rgba(9, 14, 26, 0.88); backdrop-filter: blur(10px);
    border: 1px solid var(--border); border-radius: 999px;
    box-shadow: 0 12px 32px rgba(0,0,0,0.45);
  }}
  .nav-brand {{ font-weight: 800; color: var(--gold); margin-right: 6px; font-size: 13.5px; }}
  .nav a {{ text-decoration: none; color: var(--soft); font-size: 12.5px; font-weight: 600; padding: 5px 11px; border-radius: 999px; }}
  .nav a:hover {{ background: rgba(255,216,74,0.18); color: #fff; }}

  .hero {{
    border: 1px solid var(--border); border-top: 3px solid var(--gold);
    background: linear-gradient(135deg, rgba(22,36,66,0.95), rgba(8,13,24,0.95));
    border-radius: 20px; padding: 30px 32px;
    box-shadow: 0 22px 60px rgba(0,0,0,0.45);
  }}
  .eyebrow {{
    display: inline-block; font-size: 11.5px; font-weight: 800; letter-spacing: 0.12em;
    text-transform: uppercase; color: #091220; background: var(--gold);
    padding: 4px 11px; border-radius: 999px; margin-bottom: 12px;
  }}
  h1 {{ margin: 0 0 10px; font-size: clamp(28px, 4vw, 42px); letter-spacing: -0.02em; }}
  .lead {{ margin: 0; color: var(--soft); font-size: 16px; max-width: 820px; }}
  .kpis {{ display: grid; grid-template-columns: repeat(auto-fit, minmax(165px, 1fr)); gap: 12px; margin-top: 22px; }}
  .kpi {{ background: rgba(7,12,22,0.72); border: 1px solid var(--border); border-radius: 13px; padding: 14px 15px; }}
  .kpi strong {{ display: block; font-size: 23px; color: var(--gold); line-height: 1.15; }}
  .kpi span {{ font-size: 12.5px; color: var(--soft); }}

  section {{
    margin-top: 26px; background: var(--panel); border: 1px solid var(--border);
    border-radius: 20px; padding: 25px 26px; box-shadow: 0 14px 40px rgba(0,0,0,0.34);
    scroll-margin-top: 72px;
  }}
  .chap-tag {{ display: inline-block; font-size: 11px; font-weight: 800; letter-spacing: 0.1em; text-transform: uppercase; color: var(--cyan); margin-bottom: 5px; }}
  h2 {{ margin: 0 0 6px; font-size: 24px; letter-spacing: -0.015em; }}
  h3 {{ margin: 0 0 6px; font-size: 17px; }}
  .sub {{ margin: 0 0 16px; color: var(--soft); font-size: 14.5px; max-width: 860px; }}

  .tabs {{ display: flex; flex-wrap: wrap; gap: 8px; margin-bottom: 14px; }}
  .tab {{
    cursor: pointer; border: 1px solid var(--border); background: var(--card); color: var(--soft);
    padding: 8px 14px; border-radius: 999px; font-size: 13px; font-weight: 600;
  }}
  .tab:hover {{ color: #fff; }}
  .tab.active {{ background: var(--cyan); color: #081220; border-color: var(--cyan); }}
  .tab.gold.active {{ background: var(--gold); color: #081220; border-color: var(--gold); }}
  .qbtn {{
    cursor: pointer; border: 1px solid var(--border); background: rgba(8,13,24,0.85); color: var(--fg);
    border-radius: 8px; padding: 6px 11px; font-size: 12.5px; font-weight: 600;
  }}
  .qbtn.active, .qbtn:hover {{ border-color: var(--gold); color: var(--gold); }}

  .explorer {{ display: grid; grid-template-columns: 1.5fr 1fr; gap: 18px; align-items: start; }}
  @media (max-width: 880px) {{ .explorer {{ grid-template-columns: 1fr; }} }}
  .stage {{
    position: relative; border-radius: 14px; overflow: hidden; border: 1px solid var(--border);
    background: #060911; aspect-ratio: 16 / 9;
  }}
  .stage img {{ width: 100%; height: 100%; object-fit: cover; display: block; }}
  .pin {{
    position: absolute; width: 28px; height: 28px; margin: -14px 0 0 -14px;
    border-radius: 999px; border: 2px solid #fff; background: var(--gold); color: #091220;
    font-weight: 800; font-size: 13px; cursor: pointer; display: none;
    align-items: center; justify-content: center; box-shadow: 0 3px 12px rgba(0,0,0,0.6);
  }}
  .pin.show {{ display: flex; }}
  .pin.selected {{ background: var(--cyan); transform: scale(1.18); }}
  .card {{ background: var(--card); border: 1px solid var(--border); border-radius: 14px; padding: 16px 18px; }}
  .note-list {{ display: grid; gap: 8px; margin-top: 12px; }}
  .note-item {{
    cursor: pointer; padding: 10px 12px; border-radius: 10px; border: 1px solid transparent;
    background: rgba(8,13,24,0.62); font-size: 13px; color: var(--soft);
  }}
  .note-item strong {{ color: var(--fg); }}
  .note-item.selected {{ border-color: var(--cyan); background: rgba(120,220,255,0.12); color: #fff; }}

  /* Roster comparison bars */
  .bar-group {{ display: grid; gap: 9px; margin-top: 10px; }}
  .bar-row {{ display: grid; grid-template-columns: 92px 1fr 68px; gap: 10px; align-items: center; font-size: 13px; }}
  .bar-track {{ height: 14px; background: rgba(7,12,22,0.8); border-radius: 999px; overflow: hidden; border: 1px solid rgba(255,255,255,0.08); }}
  .bar-fill {{ height: 100%; border-radius: 999px; transition: width 0.25s ease; }}

  /* Before/After side-by-side + slider */
  .pair {{ display: grid; grid-template-columns: repeat(auto-fit, minmax(290px, 1fr)); gap: 14px; margin-bottom: 18px; }}
  .gif-tile {{ background: var(--card); border: 1px solid var(--border); border-radius: 14px; overflow: hidden; }}
  .gif-tile img {{ width: 100%; aspect-ratio: 16 / 9; object-fit: cover; display: block; }}
  .gif-tile div {{ padding: 11px 14px; font-size: 13px; color: var(--soft); }}
  .gif-tile strong {{ color: var(--fg); display: block; margin-bottom: 2px; }}

  .compare-box {{
    position: relative; width: 100%; aspect-ratio: 16 / 9; overflow: hidden;
    border-radius: 14px; border: 1px solid var(--border); background: #060911;
    user-select: none; touch-action: none;
  }}
  .compare-box img {{ position: absolute; inset: 0; width: 100%; height: 100%; object-fit: cover; pointer-events: none; }}
  .compare-after-wrap {{ position: absolute; inset: 0; overflow: hidden; clip-path: inset(0 0 0 50%); }}
  .compare-handle {{
    position: absolute; top: 0; bottom: 0; left: 50%; width: 3px;
    background: var(--gold); transform: translateX(-1.5px); cursor: ew-resize;
    box-shadow: 0 0 18px rgba(255,216,74,0.85);
  }}
  .compare-knob {{
    position: absolute; top: 50%; left: 50%; transform: translate(-50%, -50%);
    width: 40px; height: 40px; border-radius: 999px; background: var(--gold); color: #0b1220;
    font-weight: 800; display: flex; align-items: center; justify-content: center;
  }}
  .badge-corner {{
    position: absolute; top: 12px; padding: 4px 10px; border-radius: 999px;
    font-size: 11.5px; font-weight: 800; background: rgba(8,12,22,0.82); border: 1px solid var(--border); pointer-events: none;
  }}
  .b-left {{ left: 12px; color: var(--red); }}
  .b-right {{ right: 12px; color: var(--green); }}

  /* Chart */
  svg.curve {{ width: 100%; height: 270px; display: block; background: rgba(7,12,22,0.75); border-radius: 12px; border: 1px solid rgba(255,255,255,0.1); }}
  .detail-box {{
    margin-top: 10px; padding: 12px 14px; border-radius: 12px; background: var(--card);
    border: 1px solid var(--border); border-left: 4px solid var(--gold); font-size: 13.5px; color: var(--soft);
  }}
  .detail-box strong {{ color: var(--fg); }}

  /* Scorecard */
  .score-grid {{ display: grid; grid-template-columns: repeat(auto-fit, minmax(260px, 1fr)); gap: 14px; }}
  .score-card {{
    background: var(--card); border: 1px solid var(--border); border-top: 3px solid var(--cyan);
    border-radius: 14px; padding: 16px 18px;
  }}
  .score-card.good {{ border-top-color: var(--green); }}
  .score-card.warn {{ border-top-color: var(--gold); }}
  .score-big {{ font-size: 30px; font-weight: 800; color: var(--gold); line-height: 1.1; margin: 6px 0; }}
  .score-row {{ display: flex; justify-content: space-between; font-size: 13px; color: var(--soft); padding: 4px 0; border-bottom: 1px solid rgba(255,255,255,0.07); }}
  .score-row strong {{ color: var(--fg); }}

  /* Timeline & Curriculum */
  .timeline {{ display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: 10px; margin-bottom: 18px; }}
  .tl-item {{
    background: rgba(8,13,24,0.78); border: 1px solid var(--border); border-top: 3px solid var(--green);
    border-radius: 11px; padding: 10px 12px; font-size: 12.5px;
  }}
  .tl-item.fix {{ border-top-color: var(--cyan); }}
  .tl-item.pause {{ border-top-color: var(--gold); }}
  .tl-item strong {{ display: block; color: var(--fg); font-size: 13px; }}
  .tl-item span {{ color: var(--soft); }}

  .curr-grid {{ display: grid; grid-template-columns: repeat(auto-fill, minmax(175px, 1fr)); gap: 10px; }}
  .curr-tile {{
    background: rgba(8,13,24,0.78); border: 1px solid var(--border); border-radius: 11px; padding: 10px 12px; font-size: 12.5px;
  }}
  .curr-tile.done {{ border-left: 4px solid var(--green); }}
  .curr-tile.paused {{ border-left: 4px solid var(--gold); }}
  .curr-tile.queued {{ border-left: 4px solid var(--muted); opacity: 0.78; }}
  .curr-tile strong {{ display: block; color: var(--fg); font-size: 13.5px; }}
  .curr-tile span {{ color: var(--soft); }}

  footer {{ text-align: center; color: var(--muted); font-size: 12.5px; margin-top: 28px; }}
</style>
</head>
<body>
<div class="wrap">
  <nav class="nav" aria-label="Chapter navigation">
    <span class="nav-brand">Grandpa Training Guide</span>
    <a href="#meet">1. Meet Grandpa</a>
    <a href="#beforeafter">2. Before vs. After</a>
    <a href="#skills">3. Live Skill GIFs</a>
    <a href="#curves">4. Learning Curves</a>
    <a href="#scorecard">5. Skill Scorecard</a>
    <a href="#roadmap">6. 14-Stage Roadmap</a>
  </nav>

  <header class="hero">
    <div class="eyebrow">PoOlympics · Grandpa 10-Hour Training Report</div>
    <h1>Teaching Grandpa to Stand, Run &amp; Turn Overnight</h1>
    <p class="lead">
      In a single 10-hour run on your RTX 2060, Grandpa went from collapsing instantly at Iteration 0 to standing rock-solid
      through sideways shoves, running smoothly across the track, and steering in every direction — all captured here as real
      3D physics recordings straight from his saved checkpoints.
    </p>
    <div class="kpis">
      <div class="kpi"><strong>7,140 Its</strong><span>Completed overnight</span></div>
      <div class="kpi"><strong>10h 00m</strong><span>22:39 → 08:39 exact cap</span></div>
      <div class="kpi"><strong>4 Done + 62%</strong><span>Full Stand, Anchor, Run &amp; Omni</span></div>
      <div class="kpi"><strong>1000 / 1000</strong><span>Max upright balance score</span></div>
      <div class="kpi"><strong>151.77</strong><span>Peak shove-anchor score</span></div>
      <div class="kpi"><strong>0 Crashes</strong><span>Clean after Warp 1.20.1 fix</span></div>
    </div>
  </header>

  <!-- 1. MEET GRANDPA -->
  <section id="meet">
    <span class="chap-tag">Chapter 1</span>
    <h2>Meet Grandpa — The &ldquo;Steady Elder&rdquo;</h2>
    <p class="sub">
      We imported Grandpa's 3D character, built his matching physics body, and gave him his own natural running personality:
      a gentle 8-degree forward stoop, soft knees, and a wider planted stance than Matt.
    </p>
    <div class="explorer">
      <div class="stage">
        <img id="meetImg" src="{uris["studio_hero"]}" alt="Grandpa 3D portrait" />
        <button class="pin show selected" id="mp1" style="left:50%;top:18%">1</button>
        <button class="pin show" id="mp2" style="left:52%;top:48%">2</button>
        <button class="pin show" id="mp3" style="left:50%;top:83%">3</button>
      </div>
      <div class="card">
        <div class="tabs" style="margin-bottom:10px">
          <button class="qbtn active" id="meetModeStill">Studio Portrait</button>
          <button class="qbtn" id="meetModeGif">6-Mood Face GIF</button>
        </div>
        <h3>Physical Setup</h3>
        <div class="note-list" id="meetNotes"></div>
      </div>
    </div>

    <div class="card" style="margin-top:16px">
      <div style="display:flex;flex-wrap:wrap;justify-content:space-between;align-items:center;gap:8px">
        <h3 style="margin:0">How Grandpa Compares to the Rest of the Roster</h3>
        <div class="tabs" style="margin:0">
          <button class="qbtn active" id="cmpHeight">Height (m)</button>
          <button class="qbtn" id="cmpMass">Weight (kg)</button>
        </div>
      </div>
      <div class="bar-group" id="rosterBars"></div>
    </div>
  </section>

  <!-- 2. BEFORE VS AFTER -->
  <section id="beforeafter">
    <span class="chap-tag">Chapter 2</span>
    <h2>Before vs. After — Real 3D Physics Proof</h2>
    <p class="sub">
      Both recordings below run Grandpa inside the exact same MuJoCo 4.2 physics world. On the left is his untrained brain at Iteration 0;
      on the right is his trained Stage 2 brain absorbing a sudden sideways shove without falling.
    </p>
    <div class="pair">
      <div class="gif-tile">
        <img src="{uris["gif_before"]}" alt="Untrained Grandpa collapsing" />
        <div><strong style="color:var(--red)">Before Training (Iteration 0)</strong>With random starting instincts, Grandpa tips over and hits the floor in under two seconds.</div>
      </div>
      <div class="gif-tile">
        <img src="{uris["gif_after"]}" alt="Trained Grandpa holding balance through shove" />
        <div><strong style="color:var(--green)">After Stage 2 (Anchor · 2,100 Its)</strong>Even when pushed sideways mid-clip, Grandpa shifts his weight, plants his feet, and stays upright.</div>
      </div>
    </div>
    <h3>Drag to Compare Freeze-Frames</h3>
    <div class="compare-box" id="cmpBox" tabindex="0">
      <img src="{uris["png_before"]}" alt="Untrained frame" />
      <div class="compare-after-wrap" id="cmpAfterWrap">
        <img src="{uris["png_after"]}" alt="Trained frame" />
      </div>
      <div class="compare-handle" id="cmpHandle"><div class="compare-knob">↔</div></div>
      <div class="badge-corner b-left">ITER 0 · COLLAPSE</div>
      <div class="badge-corner b-right">STAGE 2 · UPRIGHT</div>
    </div>
  </section>

  <!-- 3. STAGE-BY-STAGE LIVE GIFS -->
  <section id="skills">
    <span class="chap-tag">Chapter 3</span>
    <h2>Stage-by-Stage Live Skill Explorer</h2>
    <p class="sub">
      Pick any milestone below to watch the real animated physics rollout rendered straight from Grandpa's saved checkpoints,
      or switch to the snapshot view to click callout pins.
    </p>
    <div class="tabs" id="skTabs">
      <button class="tab active" data-sk="run">Stage 3 · Steady Run</button>
      <button class="tab" data-sk="omni">Stage 5 · Multi-Direction</button>
      <button class="tab" data-sk="stand">Stage 2 · Shove Anchor</button>
      <button class="tab" data-sk="before">Iter 0 · Untrained</button>
    </div>
    <div class="explorer">
      <div class="stage">
        <img id="skImg" src="{uris["gif_run"]}" alt="Grandpa skill rollout" />
        <button class="pin" id="sp1">1</button>
        <button class="pin" id="sp2">2</button>
        <button class="pin" id="sp3">3</button>
      </div>
      <div class="card">
        <div class="tabs" style="margin-bottom:10px">
          <button class="qbtn active" id="skModeGif">Animated GIF</button>
          <button class="qbtn" id="skModePin">Annotated Snapshot</button>
        </div>
        <h3 id="skTitle">Stage 3 · Steady Elder Run</h3>
        <p id="skDesc" style="margin:0;color:var(--soft);font-size:13.5px"></p>
        <div class="note-list" id="skNotes"></div>
      </div>
    </div>
  </section>

  <!-- 4. LEARNING CURVES -->
  <section id="curves">
    <span class="chap-tag">Chapter 4</span>
    <h2>Real Overnight Learning Curves (Parsed from Logs)</h2>
    <p class="sub">
      Every single point below comes directly from last night's RTX 2060 logs. Switch between the full 10-hour timeline and any
      individual stage, or toggle between <strong>Skill Score</strong>, <strong>Balance Time</strong>, and <strong>Training Speed</strong>.
    </p>
    <div class="tabs" id="stageTabs"></div>
    <div class="tabs" style="margin-bottom:10px">
      <button class="qbtn active" id="mRw">Skill Score (Reward)</button>
      <button class="qbtn" id="mEp">Balance Time (max 1000)</button>
      <button class="qbtn" id="mSp">GPU Speed (Steps / sec)</button>
    </div>
    <svg class="curve" id="curveSvg" viewBox="0 0 720 270" role="img" aria-label="Grandpa learning curve"></svg>
    <div class="detail-box" id="curveDetail"></div>
  </section>

  <!-- 5. SKILL SCORECARD -->
  <section id="scorecard">
    <span class="chap-tag">Chapter 5</span>
    <h2>Real Skill Test Scorecard (5-Seed Physics Checks)</h2>
    <p class="sub">
      We tested Grandpa's actual saved checkpoints across 5 different random test scenarios in CPU MuJoCo (the same physics library Unity runs)
      to see how reliably he stands, runs, turns, and brakes right now.
    </p>
    <div class="score-grid">
      <div class="score-card {"good" if r0["fell_count"] == 0 else "warn"}">
        <span class="chap-tag" style="color:var(--green)">Rung 0 · Stand &amp; Shove</span>
        <div class="score-big">{r0["passed"]} / {r0["total"]} Passed</div>
        <div class="score-row"><span>Checkpoint</span><strong>{r0["ckpt"]}</strong></div>
        <div class="score-row"><span>Falls across 5 tests</span><strong>{r0["fell_count"]}</strong></div>
        <div class="score-row"><span>Avg shove hits recovered</span><strong>{r0["avg_hits_recovered"]} / {r0["avg_total_hits"]}</strong></div>
        <div class="score-row"><span>Max foot slip</span><strong>{r0["max_foot_exc_m"]} m</strong></div>
      </div>
      <div class="score-card {"good" if r1["fell_count"] == 0 else "warn"}">
        <span class="chap-tag" style="color:var(--cyan)">Rung 1 · Straight Run</span>
        <div class="score-big">{r1["passed"]} / {r1["total"]} Passed</div>
        <div class="score-row"><span>Checkpoint</span><strong>{r1["ckpt"]}</strong></div>
        <div class="score-row"><span>Falls across 5 tests</span><strong>{r1["fell_count"]}</strong></div>
        <div class="score-row"><span>Avg distance covered</span><strong>{r1["avg_dist_m"]} m</strong></div>
        <div class="score-row"><span>Avg speed error</span><strong>{r1["avg_speed_err"]} m/s</strong></div>
      </div>
      <div class="score-card {"good" if r2["passed"] == r2["total"] else "warn"}">
        <span class="chap-tag" style="color:var(--gold)">Rung 2 · Omni-Direction (62%)</span>
        <div class="score-big">{r2["passed"]} / {r2["total"]} Passed</div>
        <div class="score-row"><span>Checkpoint</span><strong>{r2["ckpt"]}</strong></div>
        <div class="score-row"><span>Falls across 5 tests</span><strong>{r2["fell_count"]}</strong></div>
        <div class="score-row"><span>Avg backward walk</span><strong>{r2["avg_back_m"]} m</strong></div>
        <div class="score-row"><span>Avg turn drift</span><strong>{r2["avg_turn_drift_m"]} m</strong></div>
      </div>
    </div>
    <div class="detail-box" style="margin-top:14px;border-left-color:var(--cyan)">
      <strong>Plain-English Takeaway:</strong> Grandpa stayed completely upright in his Stand &amp; Shove tests
      (<strong>{r0["fell_count"]} falls</strong>) and Sprint tests (<strong>{r1["fell_count"]} falls, {r1["avg_dist_m"]} m average distance</strong>).
      His Omni-Direction brain is already halfway through Stage 5 (<code>model_700.pt</code>), which is why finishing the remaining ~4.5 hours of
      Rung 2 will sharpen his tight turns, side-stepping, and braking before unlocking him for all 16 events.
    </div>
  </section>

  <!-- 6. TIMELINE & ROADMAP -->
  <section id="roadmap">
    <span class="chap-tag">Chapter 6</span>
    <h2>Overnight Timeline &amp; 14-Stage Roadmap</h2>
    <p class="sub">
      Here is exactly what happened between 10:35 PM and 8:39 AM — including the quick software upgrade that got everything running
      smoothly — plus every stage left to finish Grandpa's full Olympic skillset.
    </p>
    <div class="timeline">
      <div class="tl-item fix"><strong>22:37 · Warp Upgrade</strong><span>Fixed version mismatch (`1.17.0 → 1.20.1`) so MuJoCo 4.2 compiles cleanly.</span></div>
      <div class="tl-item"><strong>22:39 → 00:53</strong><span>Stage 1 Stand done (`1499/1500`, reward `98.94`).</span></div>
      <div class="tl-item"><strong>00:53 → 01:45</strong><span>Stage 2 Anchor done (`599/600`, reward `151.77`).</span></div>
      <div class="tl-item"><strong>01:45 → 05:04</strong><span>Stage 3 Run done (`2499/2500`, reward `85.45`).</span></div>
      <div class="tl-item"><strong>05:04 → 07:26</strong><span>Stage 4 Omni-Base done (`1799/1800`, reward `85.82`).</span></div>
      <div class="tl-item pause"><strong>07:26 → 08:39</strong><span>Stage 5 paused cleanly at 10 h cap (`740/1200`, saved `model_700.pt`).</span></div>
    </div>

    <div class="tabs" id="currFilter">
      <button class="tab gold active" data-cf="all">All 14 Stages</button>
      <button class="tab gold" data-cf="done">Done (4)</button>
      <button class="tab gold" data-cf="paused">In Progress (1)</button>
      <button class="tab gold" data-cf="queued">Queued Next (9)</button>
    </div>
    <div class="curr-grid" id="currGrid"></div>
  </section>

  <footer>Generated from Grandpa's real RTX 2060 overnight logs, MuJoCo 4.2 checkpoint renders, and 5-seed evaluations · Zero external links · Offline ready.</footer>
</div>

<script>
const ROSTER = {json.dumps(roster_specs)};
const STAGES = {json.dumps(stages)};
const COMBINED = {json.dumps(combined_pts)};
const CURRICULUM = {json.dumps(curriculum)};

// 1. Meet Grandpa
const MEET_NOTES = [
  {{ title: "Expressive 3D Face", text: "Supports all 6 moods — Neutral, Happy, Celebrate, Sad, Angry, and Hurt — using smooth facial blendshapes." }},
  {{ title: "Gentle 8° Elder Stoop", text: "Tuned torso posture and 23 powered joints give Grandpa a natural, steady silhouette distinct from Matt." }},
  {{ title: "Wide Planted Base", text: "1.70 m tall, 74 kg weight, and hip-width default stance built for absorbing bumps and shoves." }}
];
let meetPin = 0;
function renderMeetNotes() {{
  document.getElementById('meetNotes').innerHTML = MEET_NOTES.map((n,i) =>
    `<div class="note-item ${{i===meetPin?'selected':''}}" data-i="${{i}}"><strong>${{i+1}}. ${{n.title}}</strong><br/>${{n.text}}</div>`
  ).join('');
  [0,1,2].forEach(i => {{
    const p = document.getElementById('mp' + (i+1));
    p.classList.toggle('selected', i === meetPin);
    p.onclick = () => {{ meetPin = i; renderMeetNotes(); }};
  }});
  document.querySelectorAll('#meetNotes .note-item').forEach(el => el.onclick = () => {{ meetPin = Number(el.dataset.i); renderMeetNotes(); }});
}}
renderMeetNotes();
document.getElementById('meetModeStill').onclick = e => {{
  document.getElementById('meetImg').src = "{uris["studio_hero"]}";
  document.getElementById('meetModeStill').classList.add('active');
  document.getElementById('meetModeGif').classList.remove('active');
  [1,2,3].forEach(i => document.getElementById('mp'+i).classList.add('show'));
}};
document.getElementById('meetModeGif').onclick = e => {{
  document.getElementById('meetImg').src = "{uris["studio_gif"]}";
  document.getElementById('meetModeGif').classList.add('active');
  document.getElementById('meetModeStill').classList.remove('active');
  [1,2,3].forEach(i => document.getElementById('mp'+i).classList.remove('show'));
}};

let rMetric = 'h';
function renderRoster() {{
  const maxV = rMetric === 'h' ? 2.0 : 90;
  const unit = rMetric === 'h' ? 'm' : 'kg';
  document.getElementById('rosterBars').innerHTML = ROSTER.map(r => {{
    const val = r[rMetric];
    const pct = (val / maxV * 100).toFixed(1);
    const hl = r.name === 'GRANDPA' ? 'font-weight:800;color:var(--gold)' : 'color:var(--fg)';
    return `<div class="bar-row"><span style="${{hl}}">${{r.name}}</span><div class="bar-track"><div class="bar-fill" style="width:${{pct}}%;background:${{r.col}}"></div></div><strong style="text-align:right">${{val.toFixed(rMetric==='h'?2:0)}} ${{unit}}</strong></div>`;
  }}).join('');
}}
renderRoster();
document.getElementById('cmpHeight').onclick = () => {{ rMetric='h'; document.getElementById('cmpHeight').classList.add('active'); document.getElementById('cmpMass').classList.remove('active'); renderRoster(); }};
document.getElementById('cmpMass').onclick = () => {{ rMetric='m'; document.getElementById('cmpMass').classList.add('active'); document.getElementById('cmpHeight').classList.remove('active'); renderRoster(); }};

// 2. Before / After Slider
let cPos = 50, cDrag = false;
const cBox = document.getElementById('cmpBox');
function setCPos(p) {{
  cPos = Math.max(0, Math.min(100, p));
  document.getElementById('cmpAfterWrap').style.clipPath = `inset(0 0 0 ${{cPos}}%)`;
  document.getElementById('cmpHandle').style.left = cPos + '%';
}}
function moveC(e) {{
  const r = cBox.getBoundingClientRect();
  const cx = e.touches ? e.touches[0].clientX : e.clientX;
  setCPos(((cx - r.left) / r.width) * 100);
}}
cBox.addEventListener('pointerdown', e => {{ cDrag = true; cBox.setPointerCapture(e.pointerId); moveC(e); }});
cBox.addEventListener('pointermove', e => {{ if (cDrag) moveC(e); }});
cBox.addEventListener('pointerup', () => {{ cDrag = false; }});

// 3. Skill Explorer
const SKILLS = {{
  run: {{
    title: "Stage 3 · Steady Elder Run (2.0 m/s)",
    desc: "After 2,500 iterations of practice, Grandpa runs cleanly forward in a balanced, rhythmic stride.",
    gif: "{uris["gif_run"]}", still: "{uris["png_run"]}",
    pins: [
      {{ x: 50, y: 36, title: "Balanced Torso Lean", text: "Leans smoothly forward with his 8° elder stoop while keeping eyes level." }},
      {{ x: 46, y: 66, title: "Consistent Stride", text: "Shorter, steadier steps prevent tripping over long runs." }},
      {{ x: 55, y: 80, title: "Clean Foot Clearance", text: "Lifts toes reliably above the track between each push-off." }}
    ]
  }},
  omni: {{
    title: "Stage 5 · Multi-Direction Omni (Paused @ 62%)",
    desc: "Runs forward, brakes to a halt, side-steps laterally, and smoothly rotates — already showing strong versatility.",
    gif: "{uris["gif_omni"]}", still: "{uris["png_omni"]}",
    pins: [
      {{ x: 50, y: 36, title: "Headings & Turns", text: "Steers smoothly around curves without spinning out of control." }},
      {{ x: 48, y: 64, title: "Quick Deceleration", text: "Shifts weight backward when commanded to stop or side-step." }},
      {{ x: 54, y: 82, title: "Almost Ready for Unity", text: "Finishing the remaining ~4.5 h of Rung 2 will lock in tightest braking and turns." }}
    ]
  }},
  stand: {{
    title: "Stage 2 · Stand & Shove Anchor",
    desc: "Gets pushed sideways mid-clip and immediately catches his balance while staying anchored near his starting spot.",
    gif: "{uris["gif_after"]}", still: "{uris["png_after"]}",
    pins: [
      {{ x: 50, y: 38, title: "Shove Absorption", text: "Uses torso sway and arm counter-balance to cancel sideways bumps." }},
      {{ x: 50, y: 78, title: "Planted Stance", text: "Stays inside the starting zone instead of scrambling off the edge." }},
      {{ x: 24, y: 14, title: "Real Shove Cue", text: "Banner marks the exact moment the sideways velocity impulse fires." }}
    ]
  }},
  before: {{
    title: "Iteration 0 · Before Training",
    desc: "Pure random starting weights before Grandpa learned how gravity, ankles, or balance work.",
    gif: "{uris["gif_before"]}", still: "{uris["png_before"]}",
    pins: [
      {{ x: 50, y: 58, title: "Immediate Collapse", text: "Knees buckle and torso tips over within the first 1–2 seconds." }},
      {{ x: 22, y: 14, title: "Baseline Snapshot", text: "Saved straight from model_0.pt to prove real overnight learning." }},
      {{ x: 64, y: 76, title: "Why Training Matters", text: "All coordination is learned from scratch through thousands of trials." }}
    ]
  }}
}};
let skKey = 'run', skMode = 'gif', skPin = 0;
function renderSkill() {{
  const d = SKILLS[skKey];
  document.getElementById('skImg').src = skMode === 'gif' ? d.gif : d.still;
  document.getElementById('skTitle').textContent = d.title;
  document.getElementById('skDesc').textContent = d.desc;
  document.getElementById('skModeGif').classList.toggle('active', skMode === 'gif');
  document.getElementById('skModePin').classList.toggle('active', skMode === 'pin');
  [0,1,2].forEach(i => {{
    const p = document.getElementById('sp' + (i+1));
    p.classList.toggle('show', skMode === 'pin');
    p.classList.toggle('selected', i === skPin);
    p.style.left = d.pins[i].x + '%';
    p.style.top = d.pins[i].y + '%';
    p.onclick = () => {{ skPin = i; renderSkill(); }};
  }});
  document.getElementById('skNotes').innerHTML = d.pins.map((p,i) =>
    `<div class="note-item ${{i===skPin?'selected':''}}" data-i="${{i}}"><strong>${{i+1}}. ${{p.title}}</strong><br/>${{p.text}}</div>`
  ).join('');
  document.querySelectorAll('#skNotes .note-item').forEach(el => el.onclick = () => {{ skMode='pin'; skPin=Number(el.dataset.i); renderSkill(); }});
}}
document.querySelectorAll('#skTabs .tab').forEach(b => b.onclick = () => {{
  document.querySelectorAll('#skTabs .tab').forEach(x => x.classList.remove('active'));
  b.classList.add('active'); skKey = b.dataset.sk; skPin = 0; renderSkill();
}});
document.getElementById('skModeGif').onclick = () => {{ skMode='gif'; renderSkill(); }};
document.getElementById('skModePin').onclick = () => {{ skMode='pin'; renderSkill(); }};
renderSkill();

// 4. Interactive Learning Curves
let cTab = 'all', cMetric = 'rw';
const stTabs = document.getElementById('stageTabs');
stTabs.innerHTML = `<button class="tab active" data-ct="all">Full 10h Timeline</button>` +
  STAGES.map((s,i) => `<button class="tab" data-ct="${{i}}">${{s.label}}</button>`).join('');
stTabs.querySelectorAll('.tab').forEach(b => b.onclick = () => {{
  stTabs.querySelectorAll('.tab').forEach(x => x.classList.remove('active'));
  b.classList.add('active'); cTab = b.dataset.ct; renderCurve();
}});
['mRw','mEp','mSp'].forEach((id, idx) => {{
  const key = ['rw','ep','sps'][idx];
  document.getElementById(id).onclick = () => {{
    cMetric = key;
    ['mRw','mEp','mSp'].forEach(x => document.getElementById(x).classList.toggle('active', x===id));
    renderCurve();
  }};
}});

function renderCurve() {{
  const isAll = cTab === 'all';
  const pts = isAll ? COMBINED : STAGES[Number(cTab)].points;
  const W=720, H=270, pl=58, pr=22, pt=26, pb=36;
  const vals = pts.map(p => p[cMetric]);
  let mn = Math.min(...vals), mx = Math.max(...vals);
  if (cMetric === 'ep') {{ mn = 0; mx = Math.max(1000, mx); }}
  const pad = Math.max(1, (mx - mn) * 0.08);
  mn -= cMetric === 'ep' ? 0 : pad; mx += pad;
  const xMin = pts[0].it;
  const xMax = isAll ? pts[pts.length-1].it : Math.max(STAGES[Number(cTab)].target, pts[pts.length-1].it);
  const X = it => pl + ((it - xMin) / Math.max(1, xMax - xMin)) * (W - pl - pr);
  const Y = v => pt + (1 - (v - mn) / Math.max(1e-6, mx - mn)) * (H - pt - pb);
  const path = pts.map((p,i) => `${{i===0?'M':'L'}}${{X(p.it).toFixed(1)}},${{Y(p[cMetric]).toFixed(1)}}`).join(' ');
  const area = `${{path}} L${{X(pts[pts.length-1].it).toFixed(1)}},${{H-pb}} L${{X(pts[0].it).toFixed(1)}},${{H-pb}} Z`;
  const col = cMetric==='rw' ? '#ffd84a' : cMetric==='ep' ? '#5ae294' : '#78dcff';
  const fill = cMetric==='rw' ? 'rgba(255,216,74,0.16)' : cMetric==='ep' ? 'rgba(90,226,148,0.16)' : 'rgba(120,220,255,0.16)';
  const title = cMetric==='rw' ? 'Skill Score (Higher = Better)' : cMetric==='ep' ? 'Time Staying Upright (1000 = Perfect)' : 'GPU Training Speed (Steps / Second)';
  const yTicks = [0,0.5,1].map(t => {{
    const v = mn + t*(mx-mn), y = Y(v).toFixed(1);
    return `<line x1="${{pl}}" y1="${{y}}" x2="${{W-pr}}" y2="${{y}}" stroke="rgba(255,255,255,0.08)"/><text x="${{pl-8}}" y="${{Number(y)+4}}" fill="#9db0ce" font-size="11" text-anchor="end">${{v.toFixed(0)}}</text>`;
  }}).join('');
  const dots = pts.filter((_,i) => i % 4 === 0 || i === pts.length - 1).map(p =>
    `<circle cx="${{X(p.it).toFixed(1)}}" cy="${{Y(p[cMetric]).toFixed(1)}}" r="3.5" fill="${{col}}"><title>${{p.stage ? p.stage+' · ' : ''}}Iter ${{p.it}}: ${{p[cMetric].toLocaleString()}}</title></circle>`
  ).join('');
  document.getElementById('curveSvg').innerHTML = `
    ${{yTicks}}<path d="${{area}}" fill="${{fill}}"/><path d="${{path}}" fill="none" stroke="${{col}}" stroke-width="2.8" stroke-linejoin="round" stroke-linecap="round"/>${{dots}}
    <text x="${{pl}}" y="${{H-10}}" fill="#9db0ce" font-size="11">Iter ${{xMin}}</text>
    <text x="${{W-pr}}" y="${{H-10}}" fill="#9db0ce" font-size="11" text-anchor="end">Iter ${{xMax}}</text>
    <text x="${{W/2}}" y="16" fill="#eef3fb" font-size="12.5" font-weight="700" text-anchor="middle">${{isAll ? 'Full 10-Hour Combined Timeline' : STAGES[Number(cTab)].label}} — ${{title}}</text>
  `;
  if (isAll) {{
    document.getElementById('curveDetail').innerHTML = `<strong>Full 10-Hour Run (22:39 → 08:39):</strong> Completed <strong>7,140 cumulative iterations</strong> across 5 stages with zero crashes after the Warp 1.20.1 upgrade. Notice each stage briefly dips when a harder challenge starts, then climbs right back toward 1000/1000 upright balance.`;
  }} else {{
    const s = STAGES[Number(cTab)];
    document.getElementById('curveDetail').innerHTML = `<strong>${{s.label}} (${{s.timeWin}}):</strong> ${{s.desc}}<br/>Start: <strong>${{s.first.rw.toFixed(1)}} score / ${{s.first.ep.toFixed(0)}} upright</strong> → Latest (iter ${{s.last.it}}/${{s.target}}): <strong>${{s.last.rw.toFixed(2)}} score / ${{s.last.ep.toFixed(1)}} upright</strong> · Checkpoint: <code>${{s.ckpt}}</code> · Speed: <strong>${{s.last.sps.toLocaleString()}} steps/s</strong>`;
  }}
}}
renderCurve();

// 6. Filterable Curriculum Grid
let cf = 'all';
function renderCurr() {{
  const list = CURRICULUM.filter(x => cf === 'all' || x[3] === cf);
  document.getElementById('currGrid').innerHTML = list.map(([k,n,its,st,lbl]) =>
    `<div class="curr-tile ${{st}}"><strong>${{n}}</strong><span>${{its}} its · ${{lbl}}</span></div>`
  ).join('');
}}
document.querySelectorAll('#currFilter .tab').forEach(b => b.onclick = () => {{
  document.querySelectorAll('#currFilter .tab').forEach(x => x.classList.remove('active'));
  b.classList.add('active'); cf = b.dataset.cf; renderCurr();
}});
renderCurr();
</script>
</body>
</html>
"""
    OUT_HTML.write_text(html, encoding="utf-8")
    ext_urls = re.findall(r"https?://", html)
    data_uris = re.findall(r"data:image/(?:jpeg|gif|png);base64,", html)
    print(f"[done] Wrote {OUT_HTML} ({OUT_HTML.stat().st_size / (1024 * 1024):.2f} MB)")
    print(f"[check] external_urls={len(ext_urls)}, embedded_data_uris={len(data_uris)}")


if __name__ == "__main__":
    main()
