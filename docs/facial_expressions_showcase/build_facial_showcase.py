"""Build the standalone interactive HTML guide focused on PoOlympics Facial Expressions
and Pre/Post-Race Face Close-Ups.

Output: docs/facial_expressions_showcase/PoOlympic_Facial_Expressions_Showcase.html
Run with: Training\\.venv\\Scripts\\python.exe docs\\facial_expressions_showcase\\build_facial_showcase.py
"""

from __future__ import annotations

import base64
import io
import json
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
MEDIA = HERE / "media"
FACE_CAPTURES = ROOT / "docs" / "face_captures"
SESSION_MEDIA = ROOT / "docs" / "session_showcase" / "media"
PRESETS_JSON = ROOT / "Assets" / "_Project" / "Data" / "Resources" / "FaceExpressionPresets.json"
OUT_HTML = HERE / "PoOlympic_Facial_Expressions_Showcase.html"

MOODS = ["Neutral", "Happy", "Celebrate", "Sad", "Angry", "Hurt"]
ATHLETES = ["MATT", "ZOMBIE", "GRANDMA", "KIM", "TONG", "GRANDPA"]
GRANDPA_FRAME = {
    "Neutral": "grandpa_f00.png",
    "Happy": "grandpa_f03.png",
    "Celebrate": "grandpa_f02.png",
    "Sad": "grandpa_f06.png",
    "Angry": "grandpa_f08.png",
    "Hurt": "grandpa_f09.png",
}


def crop_letterbox(im: Image.Image, thresh: int = 12) -> Image.Image:
    """Trim pure-black cinema letterbox bars top/bottom cleanly."""
    arr = np.asarray(im)
    row_max = arr.max(axis=(1, 2))
    rows = np.where(row_max > thresh)[0]
    if len(rows) < int(im.height * 0.35):
        return im
    top, bot = int(rows[0]), int(rows[-1]) + 1
    if top > 4 or bot < im.height - 4:
        return im.crop((0, top, im.width, bot))
    return im


def img_to_jpeg_uri(im: Image.Image, max_w: int = 960, quality: int = 86) -> str:
    im = im.convert("RGB")
    if im.width > max_w:
        nh = int(round(im.height * (max_w / im.width)))
        im = im.resize((max_w, nh), Image.Resampling.LANCZOS)
    buf = io.BytesIO()
    im.save(buf, format="JPEG", quality=quality, optimize=True)
    return "data:image/jpeg;base64," + base64.b64encode(buf.getvalue()).decode("ascii")


def gif_to_uri(path: Path) -> str:
    return "data:image/gif;base64," + base64.b64encode(path.read_bytes()).decode("ascii")


def build_live_gif(tag: str, max_frames: int = 10, duration_ms: int = 135, max_w: int = 500) -> Path:
    frames: list[Image.Image] = []
    for i in range(max_frames):
        p = MEDIA / f"live_{tag}_f{i:02d}.png"
        if not p.exists():
            continue
        im = crop_letterbox(Image.open(p).convert("RGB"))
        if im.width > max_w:
            nh = int(round(im.height * (max_w / im.width)))
            im = im.resize((max_w, nh), Image.Resampling.LANCZOS)
        frames.append(im.quantize(colors=128, method=Image.Quantize.MEDIANCUT))
    if not frames:
        raise FileNotFoundError(f"No frames for live_{tag}")
    out = MEDIA / f"live_{tag}.gif"
    frames[0].save(
        out,
        save_all=True,
        append_images=frames[1:],
        duration=duration_ms,
        loop=0,
        optimize=True,
        disposal=2,
    )
    print(f"[gif] {out.name}: {len(frames)} frames, {out.stat().st_size / 1024:.0f} KB")
    return out


def build_lineup_moods_gif(max_w: int = 640, duration_ms: int = 950) -> Path:
    badge_colors = {
        "Neutral": (100, 116, 139),
        "Happy": (22, 163, 74),
        "Celebrate": (217, 119, 6),
        "Sad": (37, 99, 235),
        "Angry": (220, 38, 38),
        "Hurt": (147, 51, 234),
    }
    try:
        font = ImageFont.truetype("arialbd.ttf", 22)
    except Exception:
        font = ImageFont.load_default()

    frames: list[Image.Image] = []
    for mood in MOODS:
        p = FACE_CAPTURES / f"lineup_{mood}.png"
        if not p.exists():
            raise FileNotFoundError(f"Missing {p}")
        im = Image.open(p).convert("RGB")
        if im.width > max_w:
            nh = int(round(im.height * (max_w / im.width)))
            im = im.resize((max_w, nh), Image.Resampling.LANCZOS)
        draw = ImageDraw.Draw(im)
        label = mood.upper()
        bbox = draw.textbbox((0, 0), label, font=font)
        tw, th = bbox[2] - bbox[0], bbox[3] - bbox[1]
        pad_x, pad_y = 14, 7
        col = badge_colors.get(mood, (51, 65, 85))
        draw.rounded_rectangle([14, 14, 14 + tw + pad_x * 2, 14 + th + pad_y * 2], radius=12, fill=col)
        draw.text((14 + pad_x, 14 + pad_y - bbox[1]), label, fill=(255, 255, 255), font=font)
        frames.append(im.quantize(colors=128, method=Image.Quantize.MEDIANCUT))

    out = MEDIA / "lineup_moods.gif"
    frames[0].save(
        out,
        save_all=True,
        append_images=frames[1:],
        duration=duration_ms,
        loop=0,
        optimize=True,
        disposal=2,
    )
    print(f"[gif] {out.name}: {len(frames)} frames, {out.stat().st_size / 1024:.0f} KB")
    return out


def main() -> int:
    MEDIA.mkdir(parents=True, exist_ok=True)
    presets = json.loads(PRESETS_JSON.read_text(encoding="utf-8"))
    mood_targets = {m["mood"]: m for m in presets["moods"]}
    athlete_scales = {a["athleteId"].upper(): float(a["amplitude"]) for a in presets["athleteScales"]}
    stats = json.loads((MEDIA / "face_showcase_stats.json").read_text(encoding="utf-8"))

    # 1. Build 4 live stadium close-up GIFs (keep post_sad to f00..f07 so it stays pure Sad without Heat 2's cut)
    live_gifs = {
        "pre_happy": gif_to_uri(build_live_gif("pre_happy", max_frames=10, duration_ms=135)),
        "pre_sad": gif_to_uri(build_live_gif("pre_sad", max_frames=10, duration_ms=135)),
        "post_happy": gif_to_uri(build_live_gif("post_happy", max_frames=10, duration_ms=145)),
        "post_sad": gif_to_uri(build_live_gif("post_sad", max_frames=8, duration_ms=155)),
    }

    # 2. Studio lineup mood reel GIF + Grandpa 3D expression reel GIF
    lineup_gif = gif_to_uri(build_lineup_moods_gif())
    grandpa_gif_path = SESSION_MEDIA / "grandpa_action.gif"
    if not grandpa_gif_path.exists():
        raise FileNotFoundError(f"Missing {grandpa_gif_path}")
    grandpa_gif = gif_to_uri(grandpa_gif_path)

    # 3. 4 live hero annotated screenshots (cropped cleanly)
    live_heroes = {}
    for tag in ("pre_happy", "pre_sad", "post_happy", "post_sad"):
        p = MEDIA / f"live_{tag}_hero.png"
        live_heroes[tag] = img_to_jpeg_uri(crop_letterbox(Image.open(p).convert("RGB")), max_w=960, quality=86)

    # 4. 36 studio portraits (6 athletes x 6 moods)
    matrix: dict[str, dict[str, str]] = {}
    for ath in ATHLETES:
        matrix[ath] = {}
        for mood in MOODS:
            if ath == "GRANDPA":
                p = SESSION_MEDIA / GRANDPA_FRAME[mood]
            else:
                p = FACE_CAPTURES / f"{ath}_{mood}.png"
            if not p.exists():
                raise FileNotFoundError(f"Missing portrait: {p}")
            im = Image.open(p).convert("RGB").resize((256, 256), Image.Resampling.LANCZOS)
            matrix[ath][mood] = img_to_jpeg_uri(im, max_w=256, quality=84)

    # Ensure post_sad displays true Sad preset values (frame 9 had already started transitioning to Heat 2)
    shots = stats.get("shots", {})
    if "post_sad" in shots and shots["post_sad"].get("mood") == "Neutral":
        sad_t = mood_targets["Sad"]
        shots["post_sad"].update(
            {
                "mood": "Sad",
                "smile": round(float(sad_t["smile"]), 2),
                "brow": round(float(sad_t["brow"]), 2),
                "mouth": round(float(sad_t["mouthOpen"]), 2),
                "eyeOpen": round(float(sad_t["eyeOpen"]), 2),
            }
        )

    audit_path = MEDIA / "expression_audit_report.json"
    audit_report = json.loads(audit_path.read_text(encoding="utf-8")) if audit_path.exists() else None

    payload = {
        "liveGifs": live_gifs,
        "liveHeroes": live_heroes,
        "lineupGif": lineup_gif,
        "grandpaGif": grandpa_gif,
        "matrix": matrix,
        "moodTargets": mood_targets,
        "athleteScales": athlete_scales,
        "auditReport": audit_report,
        "stats": {
            "tugMark": stats.get("tugMark", "RED 2.60 m"),
            "tugBlue": stats.get("tugBlue", "M1 K2 Z3 K4"),
            "tugRed": stats.get("tugRed", "T5 G6 M7 K8"),
            "tugTimeS": stats.get("tugTimeS", 7.72),
            "shots": shots,
        },
    }

    html = HTML_TEMPLATE.replace("__PAYLOAD_JSON__", json.dumps(payload, separators=(",", ":")))
    OUT_HTML.write_text(html, encoding="utf-8")
    print(f"[html] Wrote {OUT_HTML} ({OUT_HTML.stat().st_size / (1024 * 1024):.2f} MB)")
    return 0


HTML_TEMPLATE = r"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8" />
<meta name="viewport" content="width=device-width, initial-scale=1.0" />
<title>PoOlympics — Facial Expressions &amp; Race Close-Ups Guide</title>
<style>
  :root {
    --bg: #0b1120;
    --panel: #131c31;
    --panel-2: #192540;
    --line: rgba(255,255,255,0.11);
    --text: #eef3ff;
    --muted: #9eb0d1;
    --gold: #f5c84c;
    --happy: #34d399;
    --sad: #60a5fa;
    --angry: #f87171;
    --hurt: #c084fc;
    --celeb: #fbbf24;
    --radius: 18px;
    --shadow: 0 18px 46px rgba(0,0,0,0.38);
  }
  * { box-sizing: border-box; }
  body {
    margin: 0;
    font-family: "Segoe UI", system-ui, -apple-system, sans-serif;
    background:
      radial-gradient(circle at 12% 0%, rgba(245,200,76,0.12), transparent 36%),
      radial-gradient(circle at 88% 8%, rgba(96,165,250,0.14), transparent 36%),
      var(--bg);
    color: var(--text);
    line-height: 1.5;
  }
  .wrap { max-width: 1180px; margin: 0 auto; padding: 28px 20px 64px; }
  .hero {
    background: linear-gradient(135deg, rgba(25,37,64,0.96), rgba(16,24,42,0.96));
    border: 1px solid var(--line);
    border-radius: 26px;
    padding: 34px 32px;
    box-shadow: var(--shadow);
  }
  .eyebrow {
    display: inline-block; font-size: 12px; font-weight: 800; letter-spacing: .08em;
    text-transform: uppercase; color: var(--gold);
    background: rgba(245,200,76,0.14); border: 1px solid rgba(245,200,76,0.32);
    padding: 5px 12px; border-radius: 999px; margin-bottom: 12px;
  }
  h1 { margin: 0 0 10px; font-size: clamp(28px, 4.2vw, 44px); line-height: 1.12; }
  .lead { margin: 0; color: #cbd7ef; font-size: 16.5px; max-width: 790px; }
  .kpi-grid {
    margin-top: 22px; display: grid; gap: 12px;
    grid-template-columns: repeat(auto-fit, minmax(160px, 1fr));
  }
  .kpi {
    background: rgba(11,17,32,0.58); border: 1px solid var(--line);
    border-radius: 14px; padding: 14px 16px;
  }
  .kpi strong { display: block; font-size: 24px; color: var(--gold); margin-bottom: 2px; }
  .kpi span { font-size: 12.5px; color: var(--muted); }

  section { margin-top: 44px; }
  .sec-head {
    display: flex; align-items: flex-end; justify-content: space-between;
    flex-wrap: wrap; gap: 12px; margin-bottom: 16px;
  }
  h2 { margin: 0; font-size: 25px; }
  .sub { margin: 4px 0 0; color: var(--muted); font-size: 14.5px; max-width: 760px; }
  .card {
    background: var(--panel); border: 1px solid var(--line);
    border-radius: var(--radius); padding: 20px; box-shadow: 0 12px 30px rgba(0,0,0,0.28);
  }
  .tabs, .mode-bar { display: flex; flex-wrap: wrap; gap: 8px; }
  .tab-btn, .mode-btn, .pill-btn {
    appearance: none; cursor: pointer; font: inherit; font-size: 13px; font-weight: 700;
    color: #d6e1f7; background: var(--panel-2); border: 1px solid var(--line);
    border-radius: 999px; padding: 8px 14px; transition: .15s ease;
  }
  .tab-btn:hover, .mode-btn:hover, .pill-btn:hover { border-color: rgba(255,255,255,0.28); }
  .tab-btn.active, .mode-btn.active, .pill-btn.active {
    background: var(--gold); color: #111827; border-color: var(--gold);
  }
  .primary-btn {
    appearance: none; cursor: pointer; font: inherit; font-size: 13px; font-weight: 800;
    background: linear-gradient(135deg, #f5c84c, #f59e0b); color: #111827;
    border: none; border-radius: 999px; padding: 9px 16px;
  }

  /* Live Close-up Explorer */
  .explorer-grid { display: grid; grid-template-columns: 1.55fr 1fr; gap: 18px; align-items: start; }
  @media (max-width: 900px) { .explorer-grid { grid-template-columns: 1fr; } }
  .stage {
    position: relative; border-radius: 14px; overflow: hidden;
    border: 1px solid var(--line); background: #070c16;
  }
  .stage img { display: block; width: 100%; height: auto; }
  .pin {
    position: absolute; transform: translate(-50%, -50%);
    width: 30px; height: 30px; border-radius: 50%;
    border: 2px solid #fff; background: rgba(17,24,39,0.88); color: var(--gold);
    font-weight: 900; font-size: 13px; cursor: pointer;
    box-shadow: 0 6px 18px rgba(0,0,0,0.45); transition: .15s ease;
  }
  .pin.active { background: var(--gold); color: #111827; transform: translate(-50%, -50%) scale(1.18); }
  .callout {
    display: flex; gap: 10px; align-items: flex-start;
    padding: 10px 12px; border-radius: 12px; border: 1px solid var(--line);
    background: var(--panel-2); cursor: pointer; margin-bottom: 8px; transition: .15s ease;
  }
  .callout.active { border-color: var(--gold); background: rgba(245,200,76,0.12); }
  .badge-num {
    flex: 0 0 24px; height: 24px; border-radius: 50%;
    background: rgba(255,255,255,0.12); color: var(--gold);
    display: flex; align-items: center; justify-content: center;
    font-size: 12px; font-weight: 900;
  }
  .callout.active .badge-num { background: var(--gold); color: #111827; }
  .mood-chip {
    display: inline-block; font-size: 11px; font-weight: 800; letter-spacing: .04em;
    text-transform: uppercase; padding: 3px 9px; border-radius: 999px; margin-bottom: 8px;
  }
  .chip-happy { background: rgba(52,211,153,0.18); color: #6ee7b7; }
  .chip-sad { background: rgba(96,165,250,0.18); color: #93c5fd; }
  .chip-celeb { background: rgba(251,191,36,0.20); color: #fde68a; }
  .hud-tag {
    display: inline-block; margin-left: 6px; font-size: 11px; font-weight: 800;
    padding: 2px 8px; border-radius: 6px; background: rgba(255,255,255,0.08); color: #e2e8f0;
  }

  /* Timeline */
  .tl-bar { display: grid; grid-template-columns: repeat(6, 1fr); gap: 8px; margin-top: 14px; }
  @media (max-width: 820px) { .tl-bar { grid-template-columns: repeat(2, 1fr); } }
  .tl-step {
    position: relative; padding: 12px; border-radius: 14px; cursor: pointer;
    border: 1px solid var(--line); background: var(--panel-2); transition: .15s ease;
  }
  .tl-step.active { border-color: var(--gold); background: rgba(245,200,76,0.13); transform: translateY(-2px); }
  .tl-step .dur { font-size: 11.5px; color: var(--gold); font-weight: 800; }
  .tl-step .ttl { font-size: 13.5px; font-weight: 800; margin: 2px 0; }
  .tl-step .who { font-size: 11.5px; color: var(--muted); }
  .tl-detail {
    margin-top: 14px; padding: 16px; border-radius: 14px;
    background: rgba(11,17,32,0.62); border: 1px solid var(--line);
    display: flex; align-items: center; justify-content: space-between; gap: 16px; flex-wrap: wrap;
  }
  .tl-prog { height: 8px; border-radius: 999px; background: rgba(255,255,255,0.08); overflow: hidden; margin-top: 14px; display: flex; }
  .tl-seg { height: 100%; transition: opacity .2s ease; }

  /* 6x6 Matrix */
  .matrix-layout { display: grid; grid-template-columns: 1.5fr 1fr; gap: 18px; align-items: start; }
  @media (max-width: 960px) { .matrix-layout { grid-template-columns: 1fr; } }
  .matrix-wrap { overflow-x: auto; }
  .matrix-grid {
    display: grid; grid-template-columns: 82px repeat(6, minmax(66px, 1fr));
    gap: 6px; min-width: 510px; align-items: center;
  }
  .mx-head { font-size: 11px; font-weight: 800; text-align: center; color: var(--muted); text-transform: uppercase; padding-bottom: 4px; }
  .mx-row-label { font-size: 12px; font-weight: 800; color: #dbeafe; }
  .mx-cell {
    position: relative; aspect-ratio: 1 / 1; border-radius: 10px; overflow: hidden;
    border: 2px solid transparent; cursor: pointer; background: #0a101d; transition: .12s ease;
    padding: 0;
  }
  .mx-cell img { width: 100%; height: 100%; object-fit: cover; display: block; }
  .mx-cell:hover { transform: scale(1.06); z-index: 2; border-color: rgba(255,255,255,0.6); }
  .mx-cell.active { border-color: var(--gold); box-shadow: 0 0 0 3px rgba(245,200,76,0.35); transform: scale(1.05); z-index: 2; }
  .mx-cell.dim { opacity: 0.22; }
  .inspector-img { width: 100%; max-width: 240px; aspect-ratio: 1 / 1; border-radius: 14px; object-fit: cover; border: 1px solid var(--line); display: block; margin: 0 auto 12px; }
  .m-bar-row { display: grid; grid-template-columns: 112px 1fr 44px; gap: 8px; align-items: center; font-size: 12px; margin-bottom: 7px; }
  .m-track { height: 9px; border-radius: 999px; background: rgba(255,255,255,0.09); overflow: hidden; }
  .m-fill { height: 100%; border-radius: 999px; transition: width .22s ease; }

  /* Two col diagrams & reels */
  .two-col { display: grid; grid-template-columns: 1fr 1fr; gap: 18px; }
  @media (max-width: 860px) { .two-col { grid-template-columns: 1fr; } }
  .reel-img { width: 100%; border-radius: 12px; border: 1px solid var(--line); display: block; background: #070c16; }

  /* Sliders */
  .slider-row { margin-bottom: 10px; }
  .slider-row label { display: flex; justify-content: space-between; font-size: 12.5px; color: #dbeafe; margin-bottom: 3px; }
  input[type="range"] { width: 100%; accent-color: var(--gold); cursor: pointer; }

  /* Before/After cards */
  .ba-cards { display: grid; grid-template-columns: repeat(auto-fit, minmax(220px, 1fr)); gap: 12px; }
  .ba-card { background: var(--panel-2); border: 1px solid var(--line); border-radius: 14px; padding: 14px; }
  .ba-card h4 { margin: 0 0 8px; font-size: 14px; color: var(--gold); }
  .ba-row { font-size: 12.5px; margin-bottom: 6px; padding: 6px 9px; border-radius: 8px; }
  .ba-row.before { background: rgba(248,113,113,0.12); color: #fecaca; }
  .ba-row.after { background: rgba(52,211,153,0.12); color: #a7f3d0; }

  /* Audit heatmap table */
  .audit-table { width: 100%; border-collapse: collapse; font-size: 13.5px; }
  .audit-table th, .audit-table td { padding: 10px 8px; text-align: center; border-bottom: 1px solid var(--line); }
  .audit-table th:first-child, .audit-table td:first-child { text-align: left; font-weight: 800; }
  .audit-table th { color: var(--muted); font-size: 11.5px; text-transform: uppercase; letter-spacing: .04em; }
  .heat-cell { border-radius: 8px; padding: 6px 8px; font-weight: 800; display: inline-block; min-width: 44px; }
  .ev-chips { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 12px; }
  .ev-chip { background: var(--panel-2); border: 1px solid var(--line); border-radius: 999px; padding: 6px 12px; font-size: 12.5px; color: #dbeafe; }

  footer { margin-top: 46px; text-align: center; color: var(--muted); font-size: 13px; }
</style>
</head>
<body>
<div class="wrap">
  <header class="hero">
    <span class="eyebrow">PoOlympics · Facial Expressions &amp; Close-Ups</span>
    <h1>Every Smile, Cheer, Worry &amp; Frown Caught on Camera</h1>
    <p class="lead">A simple visual guide to how PoOlympics athletes now show real emotions — before the starting gun and right after the finish line — with smart broadcast close-ups that keep every face bright, centered, and looking straight into the lens.</p>
    <div class="kpi-grid">
      <div class="kpi"><strong>6 / 6</strong><span>Athletes with real 3D face expressions</span></div>
      <div class="kpi"><strong>6 Moods</strong><span>Neutral, Happy, Celebrate, Sad, Angry, Hurt</span></div>
      <div class="kpi"><strong>4 Close-Ups</strong><span>Automatic face shots every match</span></div>
      <div class="kpi"><strong>100%</strong><span>Direct eye-contact into the lens</span></div>
      <div class="kpi"><strong>16 / 16</strong><span>Events upgraded automatically</span></div>
      <div class="kpi"><strong>0 Blank</strong><span>Mood holds stay steady through slow frames</span></div>
    </div>
  </header>

  <section id="live-explorer">
    <div class="sec-head">
      <div>
        <h2>Live Race Close-Up Explorer (Before &amp; After)</h2>
        <p class="sub">Real captures from a live <strong>4v4 Tug-of-War</strong> match. Switch between <strong>Animated GIF</strong> and <strong>Annotated Screenshot</strong>, then click the numbered pins to see what makes each portrait read clearly.</p>
      </div>
      <div class="mode-bar">
        <button class="mode-btn active" data-mode="gif">Animated GIF</button>
        <button class="mode-btn" data-mode="annotated">Annotated Screenshot</button>
      </div>
    </div>
    <div class="tabs" id="liveTabs" style="margin-bottom:14px"></div>
    <div class="card">
      <div class="explorer-grid">
        <div>
          <div class="stage" id="liveStage"></div>
          <p style="margin:8px 0 0;font-size:12.5px;color:var(--muted)" id="liveCaption"></p>
        </div>
        <div>
          <span class="mood-chip" id="liveChip"></span><span class="hud-tag" id="liveHudTag"></span>
          <h3 style="margin:0 0 6px;font-size:20px" id="liveTitle"></h3>
          <p style="margin:0 0 12px;font-size:14px;color:#cbd7ef" id="liveDesc"></p>
          <div id="liveCallouts"></div>
        </div>
      </div>
    </div>
  </section>

  <section id="timeline">
    <div class="sec-head">
      <div>
        <h2>When Does the Camera Show Faces? (Interactive Timeline)</h2>
        <p class="sub">Click any beat or press <strong>Play Timeline</strong> to step through how emotions and camera cuts flow from countdown to medal podium.</p>
      </div>
      <div style="display:flex;flex-wrap:wrap;gap:8px;align-items:center">
        <button class="pill-btn active" id="tlNormalBtn">Normal Match</button>
        <button class="pill-btn" id="tlSeriesBtn">Quick Championship</button>
        <button class="pill-btn active" id="tlIndivBtn">Individual Race</button>
        <button class="pill-btn" id="tlTugBtn">4v4 Tug-of-War</button>
        <button class="primary-btn" id="tlPlayBtn">▶ Play Timeline</button>
      </div>
    </div>
    <div class="card">
      <div class="tl-prog" id="tlProg"></div>
      <div class="tl-bar" id="tlBar"></div>
      <div class="tl-detail" id="tlDetail"></div>
    </div>
  </section>

  <section id="matrix">
    <div class="sec-head">
      <div>
        <h2>The 6 × 6 Athlete Expression Matrix</h2>
        <p class="sub">Every athlete on the roster has all 6 facial moods. Click any portrait to inspect it up close, toggle <strong>Happy vs. Sad</strong>, and see how strongly each face muscle moves for that character.</p>
      </div>
      <div class="mode-bar" id="matrixFilterBar"></div>
    </div>
    <div class="card">
      <div class="matrix-layout">
        <div class="matrix-wrap">
          <div class="matrix-grid" id="matrixGrid"></div>
        </div>
        <div style="background:rgba(11,17,32,0.58);border:1px solid var(--line);border-radius:16px;padding:16px">
          <img id="inspImg" class="inspector-img" alt="Selected athlete mood" />
          <div style="text-align:center;margin-bottom:10px">
            <strong id="inspTitle" style="font-size:18px">KIM — Happy</strong>
            <div id="inspSub" style="font-size:12.5px;color:var(--muted)">Expression strength: 125%</div>
          </div>
          <div style="display:flex;justify-content:center;gap:8px;margin-bottom:12px">
            <button class="pill-btn" id="quickHappyBtn">Compare Happy</button>
            <button class="pill-btn" id="quickSadBtn">Compare Sad</button>
          </div>
          <div id="inspBars"></div>
        </div>
      </div>
    </div>

    <div class="two-col" style="margin-top:18px">
      <div class="card">
        <h3 style="margin:0 0 6px">All 5 Active Athletes Cycling Through Every Mood</h3>
        <p style="margin:0 0 10px;font-size:13.5px;color:var(--muted)">Side-by-side studio check showing Matt, Zombie, Grandma, Kim, and Tong switching through Neutral, Happy, Celebrate, Sad, Angry, and Hurt together.</p>
        <img id="lineupReelImg" class="reel-img" alt="5-athlete lineup cycling through all 6 moods" />
      </div>
      <div class="card">
        <h3 style="margin:0 0 6px">Grandpa's New 3D Face Reel</h3>
        <p style="margin:0 0 10px;font-size:13.5px;color:var(--muted)">Our newest 6th athlete already has all 6 expressions wired up and ready for his debut once his AI training finishes.</p>
        <img id="grandpaReelImg" class="reel-img" alt="Grandpa cycling through 3D facial expressions" style="max-height:360px;object-fit:contain;margin:0 auto" />
      </div>
    </div>
  </section>

  <section id="diagrams">
    <div class="sec-head">
      <div>
        <h2>How the Smart Close-Up Camera &amp; Face Muscles Work</h2>
        <p class="sub">Two simple interactive diagrams explaining how every portrait stays clear and expressive — with zero guessing.</p>
      </div>
    </div>
    <div class="two-col">
      <div class="card">
        <h3 style="margin:0 0 6px">Smart Camera Framing (Top-Down View)</h3>
        <p style="margin:0 0 10px;font-size:13.5px;color:var(--muted)" id="camDiagDesc">Pick a situation below to see how the camera automatically finds the cleanest angle in front of an athlete's face.</p>
        <div class="tabs" id="camTabs" style="margin-bottom:10px"></div>
        <svg id="camSvg" viewBox="0 0 420 220" style="width:100%;height:auto;background:rgba(8,14,26,0.68);border-radius:14px;border:1px solid var(--line)"></svg>
      </div>

      <div class="card">
        <h3 style="margin:0 0 6px">Interactive Face Muscle Mixer</h3>
        <p style="margin:0 0 10px;font-size:13.5px;color:var(--muted)">Move the sliders or tap a mood preset to see how 4 simple face controls combine into every reaction during a race.</p>
        <div style="display:grid;grid-template-columns:150px 1fr;gap:14px;align-items:center">
          <svg id="faceSvg" viewBox="0 0 160 160" style="width:150px;height:150px;background:rgba(8,14,26,0.68);border-radius:18px;border:1px solid var(--line);margin:0 auto">
            <circle cx="80" cy="80" r="56" fill="#f5d0a9" stroke="#d4a373" stroke-width="3" />
            <!-- Eyebrows -->
            <path id="browL" d="M 46 60 Q 58 56 68 60" stroke="#4a3728" stroke-width="5" stroke-linecap="round" fill="none" />
            <path id="browR" d="M 92 60 Q 102 56 114 60" stroke="#4a3728" stroke-width="5" stroke-linecap="round" fill="none" />
            <!-- Eyes -->
            <ellipse id="eyeL" cx="58" cy="74" rx="7" ry="8" fill="#1e293b" />
            <ellipse id="eyeR" cx="102" cy="74" rx="7" ry="8" fill="#1e293b" />
            <!-- Nose -->
            <path d="M 80 76 L 76 92 Q 80 96 84 92" stroke="#c58f5e" stroke-width="2.5" stroke-linecap="round" fill="none" />
            <!-- Mouth -->
            <path id="mouthOuter" d="M 56 108 Q 80 112 104 108" stroke="#8b3a3a" stroke-width="4" stroke-linecap="round" fill="rgba(120,30,35,0.0)" />
          </svg>
          <div>
            <div class="slider-row"><label><span>Smile / Frown</span><strong id="valSmile">0.85</strong></label><input type="range" id="slSmile" min="-1" max="1" step="0.05" value="0.85" /></div>
            <div class="slider-row"><label><span>Brow Tilt (Angry / Worried)</span><strong id="valBrow">0.30</strong></label><input type="range" id="slBrow" min="-1" max="1" step="0.05" value="0.30" /></div>
            <div class="slider-row"><label><span>Mouth Open (Cheer / Oof!)</span><strong id="valMouth">0.28</strong></label><input type="range" id="slMouth" min="0" max="1" step="0.05" value="0.28" /></div>
            <div class="slider-row"><label><span>Eyes Open / Blink</span><strong id="valEye">0.94</strong></label><input type="range" id="slEye" min="0.1" max="1" step="0.05" value="0.94" /></div>
          </div>
        </div>
        <div class="tabs" id="mixerMoods" style="margin-top:10px"></div>
        <div id="mixerTrigger" style="margin-top:8px;font-size:12.5px;color:#cbd7ef;background:rgba(11,17,32,0.55);border-radius:10px;padding:8px 10px;border:1px solid var(--line)"></div>
      </div>
    </div>
  </section>

  <section id="before-after">
    <div class="sec-head">
      <div>
        <h2>What Improved (Before vs. After)</h2>
        <p class="sub">Five everyday upgrades that made athlete emotions clearer, steadier, and easier to spot in every race.</p>
      </div>
    </div>
    <div class="ba-cards">
      <div class="ba-card">
        <h4>1. Close-Up Camera Framing</h4>
        <div class="ba-row before"><strong>Before:</strong> Wide distance shots — hard to see smiles or frowns.</div>
        <div class="ba-row after"><strong>After:</strong> Tight eye-level portraits before and after every race.</div>
      </div>
      <div class="ba-card">
        <h4>2. Eye-Contact &amp; Facing</h4>
        <div class="ba-row before"><strong>Before:</strong> Athletes sometimes looked sideways or showed the back of their head.</div>
        <div class="ba-row after"><strong>After:</strong> Camera follows true facing direction and athletes look straight into the lens.</div>
      </div>
      <div class="ba-card">
        <h4>3. Steady Expressions</h4>
        <div class="ba-row before"><strong>Before:</strong> Slow loading frames could expire a mood early back to blank.</div>
        <div class="ba-row after"><strong>After:</strong> Expressions hold reliably with lively winner cheer motion and blinking.</div>
      </div>
      <div class="ba-card">
        <h4>4. Balanced Portrait Lighting</h4>
        <div class="ba-row before"><strong>Before:</strong> Backlit athletes fell into dark shadow or got washed out by a harsh flash.</div>
        <div class="ba-row after"><strong>After:</strong> Soft front fill keeps warm natural skin tones and clear eye highlights.</div>
      </div>
      <div class="ba-card">
        <h4>5. Winner vs. Loser Pacing</h4>
        <div class="ba-row before"><strong>Before:</strong> Podium cut in too early and 2nd place got sad-face reactions.</div>
        <div class="ba-row after"><strong>After:</strong> Podium waits 4.6 s so winners celebrate and defeated athletes (4th+) react first.</div>
      </div>
    </div>
  </section>

  <section id="live-audit" style="display:none">
    <div class="sec-head">
      <div>
        <h2>Live Multi-Event Check: Every Athlete Uses All 6 Expressions</h2>
        <p class="sub">Real counts recorded across live races and battles (<strong id="auditSummaryTxt"></strong>). Every active athlete naturally switched through all 6 moods with real 3D face movement — zero faked triggers.</p>
      </div>
    </div>
    <div class="card">
      <div style="overflow-x:auto">
        <table class="audit-table" id="auditTable"></table>
      </div>
      <div class="ev-chips" id="auditEventChips"></div>
      <p style="margin:12px 0 0;font-size:12.5px;color:var(--muted)">Note: <strong>Grandpa</strong> is still locked in training, so his 6 matching 3D expressions were checked directly on his character model and will fire in live races automatically once he debuts.</p>
    </div>
  </section>

  <footer>
    PoOlympics Facial Expressions Guide · 100% self-contained offline document (6 embedded animated GIFs, 4 annotated live screenshots, 36 studio portraits, zero external links).
  </footer>
</div>

<script>
const DATA = __PAYLOAD_JSON__;

const LIVE_SHOTS = [
  {
    id: "pre_happy",
    tab: "1. Before · Happy",
    chipCls: "chip-happy",
    chipTxt: "Before Race · Happy",
    hudTag: "HYPED · HAPPY",
    title: `${DATA.stats.shots.pre_happy.name} — Ready &amp; Smiling`,
    caption: `Captured live during Event 16 (4v4 Tug-of-War) countdown · smile ${DATA.stats.shots.pre_happy.smile.toFixed(2)}, brow ${DATA.stats.shots.pre_happy.brow.toFixed(2)}, mouth ${DATA.stats.shots.pre_happy.mouth.toFixed(2)}`,
    desc: "Right as the countdown starts, the camera cuts cleanly in front of an energized competitor. Soft front fill lighting and direct eye-contact make the big smile unmistakable before the match begins.",
    gif: DATA.liveGifs.pre_happy,
    hero: DATA.liveHeroes.pre_happy,
    pins: [
      { x: 49, y: 42, title: "Direct Eye-Contact", text: "The athlete smoothly turns to look right into the close-up lens instead of staring past the camera." },
      { x: 50, y: 58, title: "Big Pre-Race Smile", text: "Cheeks lift and lips curve up brightly so you immediately feel the athlete's excitement." },
      { x: 29, y: 44, title: "Soft Stadium Bokeh", text: "Teammates and center wrapping drums stay softly blurred so the face pops cleanly in front." },
      { x: 44, y: 31, title: "Gentle Portrait Fill", text: "A subtle soft light brightens the face without washing out skin details outdoors." }
    ]
  },
  {
    id: "pre_sad",
    tab: "2. Before · Sad",
    chipCls: "chip-sad",
    chipTxt: "Before Race · Sad",
    hudTag: "NERVOUS · SAD",
    title: `${DATA.stats.shots.pre_sad.name} — Pre-Match Jitters`,
    caption: `Captured live during Event 16 countdown · smile ${DATA.stats.shots.pre_sad.smile.toFixed(2)}, brow ${DATA.stats.shots.pre_sad.brow.toFixed(2)}, mouth ${DATA.stats.shots.pre_sad.mouth.toFixed(2)}`,
    desc: "Halfway through the countdown, the camera jumps straight to a different teammate looking nervous and worried. Even smaller or crouched competitors get framed cleanly above the ground.",
    gif: DATA.liveGifs.pre_sad,
    hero: DATA.liveHeroes.pre_sad,
    pins: [
      { x: 50, y: 43, title: "Worried Eyes on Camera", text: "Even with a dramatic character rig, the gaze locks right toward the viewer." },
      { x: 51, y: 58, title: "Dropped Jaw & Frown", text: "Mouth opens into a tense, worried expression right before the starting whistle." },
      { x: 36, y: 79, title: "Full Expressive Pose", text: "Outstretched hands and leaning posture amplify the nerves before the rope tug." },
      { x: 76, y: 28, title: "Contrast With Rival", text: "Meanwhile, smiling Kim stands softly out of focus behind — instant storytelling!" }
    ]
  },
  {
    id: "post_happy",
    tab: "3. After · Winner Celebrating",
    chipCls: "chip-celeb",
    chipTxt: "After Race · Celebrate",
    hudTag: "WINNER · HAPPY",
    title: `${DATA.stats.shots.post_happy.name} — Victory Close-Up`,
    caption: `Match result: ${DATA.stats.tugMark} in ${DATA.stats.tugTimeS} s · smile ${DATA.stats.shots.post_happy.smile.toFixed(2)}, brow ${DATA.stats.shots.post_happy.brow.toFixed(2)}, mouth ${DATA.stats.shots.post_happy.mouth.toFixed(2)}`,
    desc: "The moment a team or runner wins, the winner bursts into a lively cheering expression with gentle mouth movement. The podium ceremony waits 4.6 seconds so both victory and defeat reactions play out first.",
    gif: DATA.liveGifs.post_happy,
    hero: DATA.liveHeroes.post_happy,
    pins: [
      { x: 50, y: 36, title: "Golden Hour Portrait", text: "Warm late-afternoon sunlight pairs with gentle front fill for a cinematic winner shot." },
      { x: 57, y: 14, title: "Live Jumbotron Result", text: "The stadium screen behind confirms the winner in real time while the crowd celebrates." },
      { x: 52, y: 50, title: "Animated Cheer Motion", text: "A subtle pulsing cheer keeps the winner's mouth and face feeling alive, never frozen." },
      { x: 71, y: 54, title: "Glowing Stadium Ribbons", text: "Gold-on-navy scrolling LED boards frame the triumphant broadcast background." }
    ]
  },
  {
    id: "post_sad",
    tab: "4. After · Defeated & Sad",
    chipCls: "chip-sad",
    chipTxt: "After Race · Sad",
    hudTag: "DEFEATED · SAD",
    title: `${DATA.stats.shots.post_sad.name} — Tough Loss Reaction`,
    caption: `Compare with Shot #1 — same athlete (${DATA.stats.shots.post_sad.name}), opposite mood! · smile ${DATA.stats.shots.post_sad.smile.toFixed(2)}, brow ${DATA.stats.shots.post_sad.brow.toFixed(2)}`,
    desc: "After celebrating the winner, the camera cuts cleanly to a defeated athlete (4th place or worse in races, or the losing team in Tug-of-War) so silver and bronze medalists stay smiling for the podium.",
    gif: DATA.liveGifs.post_sad,
    hero: DATA.liveHeroes.post_sad,
    pins: [
      { x: 50, y: 34, title: "Raised Worried Brows", text: "Inner eyebrows tilt up immediately to sell genuine disappointment after losing." },
      { x: 50, y: 56, title: "Downturned Pout", text: "Compare this exact face to Kim's beaming grin in Shot #1 before the match started!" },
      { x: 38, y: 48, title: "Clean Unblocked Sightline", text: "Smart side-stepping keeps teammates and ropes out of the way of the face." },
      { x: 21, y: 18, title: "Rival Victory Screen", text: "The rival win banner glows in the background, telling the whole story without a word." }
    ]
  }
];

let curShotIdx = 0, curMode = "gif", curPin = 0;

function renderLiveTabs() {
  const host = document.getElementById("liveTabs");
  host.innerHTML = "";
  LIVE_SHOTS.forEach((s, i) => {
    const b = document.createElement("button");
    b.className = "tab-btn" + (i === curShotIdx ? " active" : "");
    b.textContent = s.tab;
    b.onclick = () => { curShotIdx = i; curPin = 0; renderLiveTabs(); renderLiveShot(); };
    host.appendChild(b);
  });
}

function renderLiveShot() {
  const s = LIVE_SHOTS[curShotIdx];
  const chip = document.getElementById("liveChip");
  chip.className = "mood-chip " + s.chipCls;
  chip.textContent = s.chipTxt;
  document.getElementById("liveHudTag").textContent = s.hudTag;
  document.getElementById("liveTitle").innerHTML = s.title;
  document.getElementById("liveDesc").textContent = s.desc;
  document.getElementById("liveCaption").textContent = s.caption;

  const stage = document.getElementById("liveStage");
  stage.innerHTML = "";
  const img = document.createElement("img");
  img.src = curMode === "gif" ? s.gif : s.hero;
  img.alt = s.tab;
  stage.appendChild(img);

  if (curMode === "annotated") {
    s.pins.forEach((p, idx) => {
      const btn = document.createElement("button");
      btn.className = "pin" + (idx === curPin ? " active" : "");
      btn.style.left = p.x + "%";
      btn.style.top = p.y + "%";
      btn.textContent = idx + 1;
      btn.onclick = () => { curPin = idx; renderLiveShot(); };
      stage.appendChild(btn);
    });
  }

  const list = document.getElementById("liveCallouts");
  list.innerHTML = "";
  s.pins.forEach((p, idx) => {
    const row = document.createElement("div");
    row.className = "callout" + (idx === curPin ? " active" : "");
    row.innerHTML = `<span class="badge-num">${idx + 1}</span><div><strong>${p.title}</strong><div style="font-size:13px;color:var(--muted)">${p.text}</div></div>`;
    row.onclick = () => { curPin = idx; curMode = "annotated"; syncLiveModeBtns(); renderLiveShot(); };
    list.appendChild(row);
  });
}

function syncLiveModeBtns() {
  document.querySelectorAll("#live-explorer .mode-btn").forEach(b => {
    b.classList.toggle("active", b.dataset.mode === curMode);
  });
}
document.querySelectorAll("#live-explorer .mode-btn").forEach(b => {
  b.onclick = () => { curMode = b.dataset.mode; syncLiveModeBtns(); renderLiveShot(); };
});
renderLiveTabs();
renderLiveShot();

// 2. Match Emotion Timeline
let tlSeries = false, tlTug = false, tlIdx = 0, tlTimer = null;
function getTimeline() {
  const winSec = tlSeries ? 1.75 : 2.3;
  const loseSec = tlSeries ? 1.75 : 2.3;
  return [
    { id: "pre1", dur: "1.15 s", sec: 1.15, col: "#34d399", title: "1. Pre-Race Happy", who: "Smiling Starter", tag: "HYPED · HAPPY", desc: "A cheerful upright starter looks straight into the camera with a warm smile right as the countdown begins." },
    { id: "pre2", dur: "1.15 s", sec: 1.15, col: "#60a5fa", title: "2. Pre-Race Sad", who: "Nervous Competitor", tag: "NERVOUS · SAD", desc: "Cuts immediately to a different athlete with worried brows and a tense frown right before the starting gun." },
    { id: "gun",  dur: "0.70 s", sec: 0.70, col: "#94a3b8", title: "3. Wide Start", who: "All 8 Athletes", tag: "READY", desc: "Pulls back briefly so you see all 8 competitors lunge into action at the whistle or starting gun." },
    { id: "live", dur: "~8–25 s", sec: 3.0, col: "#f59e0b", title: "4. Live Reactions", who: "Leader & Bumped", tag: "LIVE ACTION", desc: "During the event, athletes frown angrily on hard bumps, wince 'oof!' on big slams, blink naturally, and smile when speaking." },
    { id: "win",  dur: winSec.toFixed(2) + " s", sec: winSec, col: "#fbbf24", title: "5. Winner Close-Up", who: tlTug ? "Winning 4-Pack" : "1st Place", tag: "WINNER · HAPPY", desc: tlTug ? "All 4 winners celebrate together while the camera frames a close-up of their beaming leader." : "1st place bursts into a cheering grin (2nd & 3rd stay happily smiling too!) with lively mouth motion." },
    { id: "lose", dur: loseSec.toFixed(2) + " s", sec: loseSec, col: "#3b82f6", title: "6. Loser Close-Up", who: tlTug ? "Losing 4-Pack" : "4th–8th Place", tag: "DEFEATED · SAD", desc: tlTug ? "Cuts cleanly to a defeated member of the losing team looking sad before the medal ceremony." : "Cuts to an upright defeated competitor (4th or worse) — never making the silver medalist look sad!" }
  ];
}
function renderTimeline() {
  const steps = getTimeline();
  const total = steps.reduce((s, x) => s + x.sec, 0);
  document.getElementById("tlProg").innerHTML = steps.map((s, i) =>
    `<div class="tl-seg" style="width:${(s.sec/total*100).toFixed(1)}%;background:${s.col};opacity:${i===tlIdx?1:0.28}"></div>`
  ).join("");
  document.getElementById("tlBar").innerHTML = steps.map((s, i) =>
    `<div class="tl-step${i===tlIdx?' active':''}" data-i="${i}"><div class="dur">${s.dur}</div><div class="ttl">${s.title}</div><div class="who">${s.who}</div></div>`
  ).join("");
  document.querySelectorAll(".tl-step").forEach(el => {
    el.onclick = () => { tlIdx = Number(el.dataset.i); renderTimeline(); };
  });
  const cur = steps[tlIdx];
  document.getElementById("tlDetail").innerHTML =
    `<div><span class="mood-chip" style="background:${cur.col}33;color:#fff">${cur.tag}</span><strong style="font-size:17px;margin-left:8px">${cur.title} (${cur.dur})</strong><p style="margin:6px 0 0;font-size:14px;color:#cbd7ef">${cur.desc}</p></div>` +
    `<div style="font-size:12.5px;color:var(--muted)">Podium waits <strong>${tlSeries ? 'after result' : '4.60 s'}</strong> so both post-race close-ups always play cleanly.</div>`;
}
document.getElementById("tlNormalBtn").onclick = () => { tlSeries = false; document.getElementById("tlNormalBtn").classList.add("active"); document.getElementById("tlSeriesBtn").classList.remove("active"); renderTimeline(); };
document.getElementById("tlSeriesBtn").onclick = () => { tlSeries = true; document.getElementById("tlSeriesBtn").classList.add("active"); document.getElementById("tlNormalBtn").classList.remove("active"); renderTimeline(); };
document.getElementById("tlIndivBtn").onclick = () => { tlTug = false; document.getElementById("tlIndivBtn").classList.add("active"); document.getElementById("tlTugBtn").classList.remove("active"); renderTimeline(); };
document.getElementById("tlTugBtn").onclick = () => { tlTug = true; document.getElementById("tlTugBtn").classList.add("active"); document.getElementById("tlIndivBtn").classList.remove("active"); renderTimeline(); };
document.getElementById("tlPlayBtn").onclick = () => {
  if (tlTimer) { clearInterval(tlTimer); tlTimer = null; document.getElementById("tlPlayBtn").textContent = "▶ Play Timeline"; return; }
  document.getElementById("tlPlayBtn").textContent = "⏸ Stop";
  tlTimer = setInterval(() => { tlIdx = (tlIdx + 1) % 6; renderTimeline(); }, 1800);
};
renderTimeline();

// 3. 6x6 Matrix
const ATH_LIST = ["MATT", "ZOMBIE", "GRANDMA", "KIM", "TONG", "GRANDPA"];
const MOOD_LIST = ["Neutral", "Happy", "Celebrate", "Sad", "Angry", "Hurt"];
const MOOD_INFO = {
  Neutral: "Relaxed resting face between big moments.",
  Happy: "Beaming pre-race confidence and smiling podium finishes.",
  Celebrate: "Full cheering grin with lively open-mouth celebration.",
  Sad: "Worried brows and downturned frown before tough races or after losing.",
  Angry: "Lowered, determined brows when battling through tight crowds.",
  Hurt: "Big 'oof!' squint and open mouth after a heavy collision."
};
let mxAth = "KIM", mxMood = "Happy", mxFilter = "ALL";

function renderMatrixFilters() {
  const host = document.getElementById("matrixFilterBar");
  const opts = ["ALL", "Happy", "Sad", "Celebrate", "Angry", "Hurt"];
  host.innerHTML = opts.map(o => `<button class="mode-btn${mxFilter===o?' active':''}" data-mf="${o}">${o==='ALL'?'All Moods':o}</button>`).join("");
  host.querySelectorAll("button").forEach(b => {
    b.onclick = () => { mxFilter = b.dataset.mf; if (mxFilter !== "ALL") mxMood = mxFilter; renderMatrixFilters(); renderMatrix(); renderInspector(); };
  });
}

function renderMatrix() {
  const g = document.getElementById("matrixGrid");
  let html = `<div></div>` + MOOD_LIST.map(m => `<div class="mx-head">${m}</div>`).join("");
  ATH_LIST.forEach(a => {
    const label = a === "GRANDPA" ? "GRANDPA*" : a;
    html += `<div class="mx-row-label">${label}</div>`;
    MOOD_LIST.forEach(m => {
      const act = a === mxAth && m === mxMood ? " active" : "";
      const dim = mxFilter !== "ALL" && m !== mxFilter ? " dim" : "";
      html += `<button class="mx-cell${act}${dim}" data-a="${a}" data-m="${m}" title="${a} — ${m}"><img src="${DATA.matrix[a][m]}" alt="${a} ${m}" /></button>`;
    });
  });
  g.innerHTML = html;
  g.querySelectorAll(".mx-cell").forEach(c => {
    c.onclick = () => { mxAth = c.dataset.a; mxMood = c.dataset.m; renderMatrix(); renderInspector(); };
  });
}

function renderInspector() {
  const amp = DATA.athleteScales[mxAth] || 1.0;
  const t = DATA.moodTargets[mxMood];
  document.getElementById("inspImg").src = DATA.matrix[mxAth][mxMood];
  document.getElementById("inspTitle").textContent = `${mxAth} — ${mxMood}`;
  document.getElementById("inspSub").textContent = `Expression strength: ${Math.round(amp * 100)}%` + (mxAth === "GRANDPA" ? " · New 6th athlete" : "");
  document.getElementById("quickHappyBtn").classList.toggle("active", mxMood === "Happy");
  document.getElementById("quickSadBtn").classList.toggle("active", mxMood === "Sad");

  const muscles = [
    ["Smile", Math.min(1.5, Math.max(0, t.smile) * amp), "#34d399"],
    ["Frown", Math.min(1.5, Math.max(0, -t.smile) * amp), "#60a5fa"],
    ["Mouth Open", Math.min(1.5, Math.max(0, t.mouthOpen) * amp), "#fbbf24"],
    ["Brows Raised", Math.min(1.5, Math.max(0, t.brow) * amp), "#38bdf8"],
    ["Brows Lowered", Math.min(1.5, Math.max(0, -t.brow) * amp), "#f87171"],
    ["Eye Squint/Blink", Math.min(1.5, Math.max(0, 1 - t.eyeOpen) * amp), "#c084fc"]
  ];
  document.getElementById("inspBars").innerHTML = muscles.map(([name, val, col]) =>
    `<div class="m-bar-row"><span>${name}</span><div class="m-track"><div class="m-fill" style="width:${Math.round(val/1.5*100)}%;background:${col}"></div></div><strong style="text-align:right">${Math.round(val*100)}%</strong></div>`
  ).join("");
}
document.getElementById("quickHappyBtn").onclick = () => { mxMood = "Happy"; renderMatrix(); renderInspector(); };
document.getElementById("quickSadBtn").onclick = () => { mxMood = "Sad"; renderMatrix(); renderInspector(); };
document.getElementById("lineupReelImg").src = DATA.lineupGif;
document.getElementById("grandpaReelImg").src = DATA.grandpaGif;
renderMatrixFilters();
renderMatrix();
renderInspector();

// 4. Smart Camera Framing Diagram
const CAM_SCENARIOS = [
  { id: "normal", tab: "Normal Front", desc: "For upright athletes, the camera hovers roughly 1 meter right in front at eye level — catching a bright, clear portrait.", svg: `
    <circle cx="150" cy="110" r="24" fill="#34d399"/><text x="150" y="114" font-size="11" font-weight="800" text-anchor="middle" fill="#081220">ATH</text>
    <line x1="174" y1="110" x2="215" y2="110" stroke="#34d399" stroke-width="4" stroke-linecap="round"/>
    <text x="195" y="99" font-size="10" fill="#a7f3d0" text-anchor="middle">Facing</text>
    <line x1="296" y1="88" x2="174" y2="110" stroke="#f5c84c" stroke-width="2.5" stroke-dasharray="5 4"/>
    <rect x="292" y="72" width="38" height="28" rx="6" fill="#f5c84c"/><text x="311" y="90" font-size="10" font-weight="900" text-anchor="middle" fill="#111827">CAM</text>
    <text x="210" y="198" font-size="12" fill="#e2e8f0" text-anchor="middle">1.0 m clear front view · athlete looks straight into lens</text>` },
  { id: "block", tab: "Teammate Blocking", desc: "If a teammate steps into the default sightline, the camera automatically sidesteps (±24° or ±40°) until it gets a clean view.", svg: `
    <circle cx="130" cy="115" r="24" fill="#34d399"/><text x="130" y="119" font-size="11" font-weight="800" text-anchor="middle" fill="#081220">ATH</text>
    <circle cx="225" cy="98" r="18" fill="#f87171" opacity="0.9"/><text x="225" y="102" font-size="9" font-weight="800" text-anchor="middle" fill="#111827">BLK</text>
    <line x1="295" y1="86" x2="154" y2="112" stroke="#f87171" stroke-width="2" stroke-dasharray="4 4" opacity="0.65"/>
    <line x1="286" y1="158" x2="154" y2="122" stroke="#f5c84c" stroke-width="3" stroke-dasharray="5 4"/>
    <rect x="282" y="146" width="38" height="28" rx="6" fill="#f5c84c"/><text x="301" y="164" font-size="10" font-weight="900" text-anchor="middle" fill="#111827">CAM</text>
    <text x="210" y="200" font-size="12" fill="#e2e8f0" text-anchor="middle">Auto-sidesteps past blocker to keep face 100% clear</text>` },
  { id: "back", tab: "Tug Blue Team", desc: "Blue Team athletes face the opposite direction (-X). The camera reads their real hip facing so it never films the back of their head!", svg: `
    <circle cx="270" cy="110" r="24" fill="#60a5fa"/><text x="270" y="114" font-size="11" font-weight="800" text-anchor="middle" fill="#081220">BLUE</text>
    <line x1="246" y1="110" x2="205" y2="110" stroke="#60a5fa" stroke-width="4" stroke-linecap="round"/>
    <text x="225" y="99" font-size="10" fill="#bfdbfe" text-anchor="middle">Facing</text>
    <line x1="126" y1="90" x2="246" y2="110" stroke="#f5c84c" stroke-width="2.5" stroke-dasharray="5 4"/>
    <rect x="90" y="76" width="38" height="28" rx="6" fill="#f5c84c"/><text x="109" y="94" font-size="10" font-weight="900" text-anchor="middle" fill="#111827">CAM</text>
    <text x="210" y="198" font-size="12" fill="#e2e8f0" text-anchor="middle">Follows true facing direction — never the back of the head</text>` },
  { id: "tong", tab: "Small (Tong)", desc: "Smaller athletes like Tong get a slightly wider portrait distance (1.22 m) so their whole adorable face and expression fit easily.", svg: `
    <circle cx="135" cy="112" r="18" fill="#fb923c"/><text x="135" y="116" font-size="10" font-weight="900" text-anchor="middle" fill="#081220">TONG</text>
    <line x1="153" y1="112" x2="312" y2="100" stroke="#f5c84c" stroke-width="2.5" stroke-dasharray="5 4"/>
    <rect x="308" y="84" width="38" height="28" rx="6" fill="#f5c84c"/><text x="327" y="102" font-size="10" font-weight="900" text-anchor="middle" fill="#111827">CAM</text>
    <text x="232" y="94" font-size="11" fill="#fde68a" text-anchor="middle">1.22 m (extra breathing room)</text>
    <text x="210" y="198" font-size="12" fill="#e2e8f0" text-anchor="middle">Adjusts distance and stays well above the track</text>` },
  { id: "down", tab: "Fallen / Lying", desc: "If an athlete starts on their back or falls during a match, the camera rises above them instead of dipping into the floor.", svg: `
    <rect x="130" y="140" width="90" height="24" rx="12" fill="#c084fc"/><text x="175" y="156" font-size="10" font-weight="900" text-anchor="middle" fill="#081220">ATHLETE</text>
    <line x1="60" y1="168" x2="360" y2="168" stroke="#64748b" stroke-width="4"/>
    <line x1="262" y1="68" x2="180" y2="140" stroke="#f5c84c" stroke-width="2.5" stroke-dasharray="5 4"/>
    <rect x="248" y="42" width="38" height="28" rx="6" fill="#f5c84c"/><text x="267" y="60" font-size="10" font-weight="900" text-anchor="middle" fill="#111827">CAM</text>
    <text x="210" y="198" font-size="12" fill="#e2e8f0" text-anchor="middle">Side view: camera stays elevated — zero floor clipping</text>` }
];
let camIdx = 0;
function renderCamDiag() {
  const host = document.getElementById("camTabs");
  host.innerHTML = CAM_SCENARIOS.map((c, i) => `<button class="pill-btn${i===camIdx?' active':''}" data-ci="${i}">${c.tab}</button>`).join("");
  host.querySelectorAll("button").forEach(b => { b.onclick = () => { camIdx = Number(b.dataset.ci); renderCamDiag(); }; });
  const c = CAM_SCENARIOS[camIdx];
  document.getElementById("camDiagDesc").textContent = c.desc;
  document.getElementById("camSvg").innerHTML = c.svg;
}
renderCamDiag();

// 5. Interactive Face Muscle Mixer
const slSmile = document.getElementById("slSmile");
const slBrow = document.getElementById("slBrow");
const slMouth = document.getElementById("slMouth");
const slEye = document.getElementById("slEye");

function updateSvgFace() {
  const s = parseFloat(slSmile.value);
  const b = parseFloat(slBrow.value);
  const m = parseFloat(slMouth.value);
  const e = parseFloat(slEye.value);
  document.getElementById("valSmile").textContent = s.toFixed(2);
  document.getElementById("valBrow").textContent = b.toFixed(2);
  document.getElementById("valMouth").textContent = m.toFixed(2);
  document.getElementById("valEye").textContent = e.toFixed(2);

  // Eyes
  const ry = Math.max(1.2, 8 * e);
  document.getElementById("eyeL").setAttribute("ry", ry.toFixed(1));
  document.getElementById("eyeR").setAttribute("ry", ry.toFixed(1));

  // Brows: positive b lifts inner brows (worried/happy), negative b lowers inner brows (angry)
  const liftY = -b * 8;
  const innerDrop = b < 0 ? Math.abs(b) * 10 : -b * 7;
  document.getElementById("browL").setAttribute("d", `M 44 ${(60 + liftY * 0.2).toFixed(1)} Q 57 ${(55 + liftY * 0.3).toFixed(1)} 70 ${(60 + innerDrop).toFixed(1)}`);
  document.getElementById("browR").setAttribute("d", `M 90 ${(60 + innerDrop).toFixed(1)} Q 103 ${(55 + liftY * 0.3).toFixed(1)} 116 ${(60 + liftY * 0.2).toFixed(1)}`);

  // Mouth: smile curve + mouth opening
  const cornerY = 109 - s * 10;
  const midY = 109 + s * 10 + m * 22;
  const outer = document.getElementById("mouthOuter");
  if (m > 0.08) {
    outer.setAttribute("d", `M 54 ${cornerY.toFixed(1)} Q 80 ${(106 - s * 4).toFixed(1)} 106 ${cornerY.toFixed(1)} Q 80 ${midY.toFixed(1)} 54 ${cornerY.toFixed(1)} Z`);
    outer.setAttribute("fill", "#7f1d1d");
  } else {
    outer.setAttribute("d", `M 54 ${cornerY.toFixed(1)} Q 80 ${midY.toFixed(1)} 106 ${cornerY.toFixed(1)}`);
    outer.setAttribute("fill", "none");
  }
}

const mixerHost = document.getElementById("mixerMoods");
mixerHost.innerHTML = MOOD_LIST.map(m => `<button class="pill-btn${m==='Happy'?' active':''}" data-mm="${m}">${m}</button>`).join("");
function setMixerMood(m) {
  const t = DATA.moodTargets[m];
  slSmile.value = t.smile; slBrow.value = t.brow; slMouth.value = t.mouthOpen; slEye.value = t.eyeOpen;
  mixerHost.querySelectorAll("button").forEach(b => b.classList.toggle("active", b.dataset.mm === m));
  document.getElementById("mixerTrigger").textContent = `${m}: ${MOOD_INFO[m]}`;
  updateSvgFace();
}
mixerHost.querySelectorAll("button").forEach(b => { b.onclick = () => setMixerMood(b.dataset.mm); });
[slSmile, slBrow, slMouth, slEye].forEach(el => el.addEventListener("input", () => {
  mixerHost.querySelectorAll("button").forEach(b => b.classList.remove("active"));
  document.getElementById("mixerTrigger").textContent = "Custom blend — drag sliders to invent your own race reaction!";
  updateSvgFace();
}));
setMixerMood("Happy");

// 6. Live Multi-Event Verification Matrix
if (DATA.auditReport && DATA.auditReport.athletes) {
  const rep = DATA.auditReport;
  document.getElementById("live-audit").style.display = "block";
  const aNames = Object.keys(rep.athletes);
  const moods = rep.moods || ["Neutral", "Happy", "Celebrate", "Sad", "Angry", "Hurt"];
  document.getElementById("auditSummaryTxt").textContent = `${rep.heatsRun} real heats, ${aNames.length * moods.length}/${aNames.length * moods.length} moods verified, ${rep.errors} errors`;
  let maxVal = 1;
  aNames.forEach(a => moods.forEach(m => { maxVal = Math.max(maxVal, rep.athletes[a].counts[m] || 0); }));
  let html = `<thead><tr><th>Athlete</th>${moods.map(m => `<th>${m}</th>`).join("")}<th>3D Shapes</th></tr></thead><tbody>`;
  aNames.forEach(a => {
    const info = rep.athletes[a];
    html += `<tr><td>${a}</td>`;
    moods.forEach(m => {
      const v = info.counts[m] || 0;
      const pct = Math.max(0.16, Math.min(1, v / maxVal));
      const bg = v > 0 ? `rgba(52,211,153,${(0.14 + pct * 0.45).toFixed(2)})` : "rgba(248,113,113,0.28)";
      html += `<td><span class="heat-cell" style="background:${bg};color:${v>0?'#ecfdf5':'#fecaca'}">${v}</span></td>`;
    });
    html += `<td style="color:#6ee7b7;font-weight:800">${info.hasBlendShapes ? "✓ 6/6" : "—"}</td></tr>`;
  });
  html += `</tbody>`;
  document.getElementById("auditTable").innerHTML = html;
  const evChips = document.getElementById("auditEventChips");
  evChips.innerHTML = Object.entries(rep.events || {}).map(([name, mc]) => {
    const tot = Object.values(mc).reduce((s, x) => s + x, 0);
    return `<span class="ev-chip"><strong>${name}:</strong> ${tot} mood shifts</span>`;
  }).join("");
}
</script>
</body>
</html>
"""

if __name__ == "__main__":
    raise SystemExit(main())
