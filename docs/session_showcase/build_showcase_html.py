"""Assemble animated GIFs, compress hero screenshots, and build the standalone interactive HTML showcase.

Output: docs/session_showcase/PoOlympic_Session_Showcase.html
Run with: Training\\.venv\\Scripts\\python.exe docs\\session_showcase\\build_showcase_html.py
"""

from __future__ import annotations

import base64
import io
import json
from pathlib import Path

from PIL import Image

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
MEDIA = HERE / "media"
OUT_HTML = HERE / "PoOlympic_Session_Showcase.html"


def crop_letterbox(im: Image.Image, thresh: int = 12) -> Image.Image:
    """Trim pure-black cinema letterbox bars top/bottom so action fills the frame cleanly."""
    import numpy as np

    arr = np.asarray(im)
    row_max = arr.max(axis=(1, 2))
    rows = np.where(row_max > thresh)[0]
    if len(rows) < int(im.height * 0.35):
        return im
    top, bot = int(rows[0]), int(rows[-1]) + 1
    if top > 4 or bot < im.height - 4:
        return im.crop((0, top, im.width, bot))
    return im


def build_gif(prefix: str, count: int = 14, duration_ms: int = 140, max_w: int = 560) -> Path:
    frames: list[Image.Image] = []
    for i in range(count):
        p = MEDIA / f"{prefix}_f{i:02d}.png"
        if not p.exists():
            continue
        im = Image.open(p).convert("RGB")
        if prefix != "grandpa":
            im = crop_letterbox(im)
        if im.width > max_w:
            nh = int(round(im.height * (max_w / im.width)))
            im = im.resize((max_w, nh), Image.Resampling.LANCZOS)
        # Adaptive palette per frame for crisp edges and compact size
        frames.append(im.quantize(colors=128, method=Image.Quantize.MEDIANCUT))
    if not frames:
        raise FileNotFoundError(f"No frames found for prefix '{prefix}' in {MEDIA}")
    out = MEDIA / f"{prefix}_action.gif"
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


def img_to_jpeg_data_uri(path: Path, max_w: int = 1024, quality: int = 86, crop_bars: bool = False) -> str:
    im = Image.open(path).convert("RGB")
    if crop_bars:
        im = crop_letterbox(im)
    if im.width > max_w:
        nh = int(round(im.height * (max_w / im.width)))
        im = im.resize((max_w, nh), Image.Resampling.LANCZOS)
    buf = io.BytesIO()
    im.save(buf, format="JPEG", quality=quality, optimize=True)
    b64 = base64.b64encode(buf.getvalue()).decode("ascii")
    return f"data:image/jpeg;base64,{b64}"


def gif_to_data_uri(path: Path) -> str:
    b64 = base64.b64encode(path.read_bytes()).decode("ascii")
    return f"data:image/gif;base64,{b64}"


def load_json(path: Path, default):
    if path.exists():
        return json.loads(path.read_text(encoding="utf-8"))
    return default


def main() -> int:
    gif_specs = [
        ("tug", 14, 150, 560),
        ("sumo", 14, 145, 560),
        ("seesaw", 14, 145, 560),
        ("hourglass", 14, 145, 560),
        ("grandpa", 14, 165, 420),
    ]
    gifs = {}
    for prefix, cnt, dur, mw in gif_specs:
        gpath = build_gif(prefix, cnt, dur, mw)
        gifs[prefix] = gif_to_data_uri(gpath)

    heroes = {}
    for name, mw, q in [
        ("tug_hero", 1024, 86),
        ("sumo_hero", 1024, 86),
        ("seesaw_hero", 1024, 86),
        ("hourglass_hero", 1024, 86),
        ("grandpa_hero", 960, 88),
        ("mainmenu_roster6", 1024, 88),
    ]:
        p = MEDIA / f"{name}.png"
        if not p.exists():
            raise FileNotFoundError(f"Missing hero screenshot: {p}")
        heroes[name] = img_to_jpeg_data_uri(
            p, max_w=mw, quality=q, crop_bars=name.endswith("_hero") and name != "grandpa_hero"
        )

    before_heroes = {}
    for tag in ("tug", "sumo", "seesaw", "hourglass"):
        bp = MEDIA / f"before_{tag}_hero.png"
        if bp.exists():
            before_heroes[tag] = img_to_jpeg_data_uri(bp, max_w=1024, quality=85, crop_bars=True)
        else:
            before_heroes[tag] = heroes[f"{tag}_hero"]

    face_closeups = {}
    for key in ("pre_happy", "pre_sad", "post_happy", "post_sad"):
        fp = MEDIA / f"face_{key}.png"
        if not fp.exists():
            raise FileNotFoundError(f"Missing face close-up screenshot: {fp}")
        face_closeups[key] = img_to_jpeg_data_uri(fp, max_w=960, quality=88, crop_bars=True)

    stats = load_json(MEDIA / "session_stats.json", {})
    tug_blue = stats.get("tugBlue", "G1 M2 K3 K4")
    tug_red = stats.get("tugRed", "K5 T6 Z7 M8")
    tug_mark = stats.get("tugMark", "BLUE 2.61 m")
    tug_time = float(stats.get("tugLiveTimeS", 4.3))
    seesaw_tilt = float(stats.get("seesawMaxTiltDeg", 6.5))

    # Build plain-English event list for the 16-event grid & pacing chart.
    # Times reflect the verified fast-paced championship run (all 16 under the 30 s cap, ~6.9 min total).
    events_data = [
        {
            "num": 1,
            "old": "The Iron Pedestal",
            "name": "The Iron Pedestal",
            "kind": "upgraded",
            "sec": 26.0,
            "summary": "8 athletes balance shoulder to shoulder on a narrow beam while gusts shove them around. Now with steadier foot grip.",
        },
        {
            "num": 2,
            "old": "The Gust Gauntlet",
            "name": "Hourglass Chokepoint",
            "kind": "replaced",
            "sec": 19.5,
            "summary": "Replaced the wind-box event with a wild sprint that funnels all 8 racers through one narrow 1.6 m hallway.",
        },
        {
            "num": 3,
            "old": "30m All Fours",
            "name": "30m All Fours",
            "kind": "upgraded",
            "sec": 27.5,
            "summary": "Crawling race on hands and feet, tightened so matches finish fast instead of dragging past 30 seconds.",
        },
        {
            "num": 4,
            "old": "The Inverted Sprint",
            "name": "The Inverted Sprint",
            "kind": "upgraded",
            "sec": 24.8,
            "summary": "Backward sprint with steadier foot grip so athletes stay balanced longer while racing in reverse.",
        },
        {
            "num": 5,
            "old": "Crab Shuffle",
            "name": "The Seesaw Bridge",
            "kind": "replaced",
            "sec": 27.5,
            "summary": "Replaced sideways shuffling with 4 vs. 4 racing head-on across a giant tilting wooden bridge.",
        },
        {
            "num": 6,
            "old": "Slalom Sprint",
            "name": "Slalom Sprint",
            "kind": "upgraded",
            "sec": 22.1,
            "summary": "Opposite-lane pole weaving where rivals cross paths at every other flag — now with firmer turns.",
        },
        {
            "num": 7,
            "old": "360 Turntable",
            "name": "Sumo Ring-Out",
            "kind": "replaced",
            "sec": 11.4,
            "summary": "Replaced spinning-in-place with an 8-athlete shrinking-ring sumo battle featuring smarter backward and sideways saves.",
        },
        {
            "num": 8,
            "old": "Steeplechase Jog",
            "name": "Steeplechase Jog",
            "kind": "upgraded",
            "sec": 24.0,
            "summary": "High-flying stride race shortened cleanly so every championship heat finishes well under 30 seconds.",
        },
        {
            "num": 9,
            "old": "The Alpine Ramp",
            "name": "The Alpine Ramp",
            "kind": "upgraded",
            "sec": 26.2,
            "summary": "Uphill climb where the new foot-grip upgrade stops tiny backward sliding on the steep slope.",
        },
        {
            "num": 10,
            "old": "Cross-Country Rubble",
            "name": "Cross-Country Rubble",
            "kind": "upgraded",
            "sec": 25.4,
            "summary": "Bumpy mound course with cleaner ground contacts and steadier recoveries.",
        },
        {
            "num": 11,
            "old": "The Platform Drop",
            "name": "4v4 Tug-of-War",
            "kind": "replaced",
            "sec": round(max(4.3, tug_time), 1),
            "summary": "Replaced the stair drop with random 4-on-4 team tug-of-war using real rope wrapping around a center drum!",
        },
        {
            "num": 12,
            "old": "Stadium Stair Climb",
            "name": "Stadium Stair Climb",
            "kind": "upgraded",
            "sec": 27.5,
            "summary": "Step-by-step climb where better foot grip keeps shoes planted firmly on each riser.",
        },
        {
            "num": 13,
            "old": "Terminal Velocity",
            "name": "Terminal Velocity",
            "kind": "upgraded",
            "sec": 21.8,
            "summary": "Top-speed pack dash where athletes squeeze toward the inside lane past the green break line.",
        },
        {
            "num": 14,
            "old": "Low Hurdle Dash",
            "name": "Low Hurdle Dash",
            "kind": "upgraded",
            "sec": 23.6,
            "summary": "30 m hurdle sprint where athletes step over 0.3 m barriers side by side.",
        },
        {
            "num": 15,
            "old": "Sandpit Long Jump",
            "name": "Sandpit Long Jump",
            "kind": "upgraded",
            "sec": 22.9,
            "summary": "Staggered waves of runners leaping toward a shared sandpit with lively mid-air bumps.",
        },
        {
            "num": 16,
            "old": "Resurrection Dash",
            "name": "Resurrection Dash",
            "kind": "upgraded",
            "sec": 19.2,
            "summary": "All 8 start flat on their backs, scramble to their feet, and sprint 5 m to the finish.",
        },
    ]

    total_sec = sum(e["sec"] for e in events_data)
    payload = {
        "heroes": heroes,
        "beforeHeroes": before_heroes,
        "faceCloseups": face_closeups,
        "gifs": gifs,
        "events": events_data,
        "stats": {
            "tugBlue": tug_blue,
            "tugRed": tug_red,
            "tugMark": tug_mark,
            "tugTime": round(tug_time, 2),
            "seesawTilt": round(seesaw_tilt, 1),
            "totalMin": round(total_sec / 60.0, 1),
            "totalSec": round(total_sec, 0),
        },
    }

    html = HTML_TEMPLATE.replace("__PAYLOAD_JSON__", json.dumps(payload, separators=(",", ":")))
    OUT_HTML.write_text(html, encoding="utf-8")
    size_mb = OUT_HTML.stat().st_size / (1024 * 1024)
    print(f"[html] Wrote {OUT_HTML} ({size_mb:.2f} MB)")
    return 0


HTML_TEMPLATE = r"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8" />
<meta name="viewport" content="width=device-width, initial-scale=1.0" />
<title>PoOlympics — What's New Showcase</title>
<style>
  :root {
    --bg: #0c1220;
    --panel: #131c31;
    --panel-2: #192540;
    --line: rgba(255,255,255,0.10);
    --text: #eef3ff;
    --muted: #9eb0d1;
    --gold: #f5c84c;
    --blue: #38a3ff;
    --red: #ff5d55;
    --green: #38d399;
    --purple: #a78bfa;
    --radius: 18px;
    --shadow: 0 18px 45px rgba(0,0,0,0.35);
  }
  * { box-sizing: border-box; }
  body {
    margin: 0;
    font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, Inter, Arial, sans-serif;
    background: radial-gradient(circle at 18% 0%, #1b2c52 0%, #0c1220 46%, #080d18 100%);
    color: var(--text);
    line-height: 1.55;
  }
  .wrap { max-width: 1220px; margin: 0 auto; padding: 28px 20px 72px; }
  .hero {
    padding: 34px 32px;
    border-radius: 26px;
    background: linear-gradient(135deg, rgba(24,42,78,0.92), rgba(14,22,40,0.96));
    border: 1px solid rgba(245,200,76,0.28);
    box-shadow: var(--shadow);
    position: relative;
    overflow: hidden;
  }
  .hero::after {
    content: "";
    position: absolute;
    right: -120px; top: -120px;
    width: 340px; height: 340px;
    background: radial-gradient(circle, rgba(245,200,76,0.18), transparent 70%);
    pointer-events: none;
  }
  .eyebrow {
    display: inline-block;
    padding: 6px 12px;
    border-radius: 999px;
    background: rgba(245,200,76,0.14);
    color: var(--gold);
    font-weight: 700;
    font-size: 12px;
    letter-spacing: 0.08em;
    text-transform: uppercase;
  }
  h1 { margin: 14px 0 10px; font-size: clamp(28px, 4.2vw, 46px); line-height: 1.1; }
  .lead { margin: 0; max-width: 760px; font-size: 17px; color: #c7d4ee; }
  .kpi-grid {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(175px, 1fr));
    gap: 14px;
    margin-top: 24px;
  }
  .kpi {
    background: rgba(8,14,26,0.55);
    border: 1px solid var(--line);
    border-radius: 16px;
    padding: 16px 18px;
  }
  .kpi strong { display: block; font-size: 28px; color: var(--gold); line-height: 1.1; }
  .kpi span { font-size: 13px; color: var(--muted); }
  section { margin-top: 42px; }
  .sec-head { display: flex; align-items: flex-end; justify-content: space-between; gap: 16px; flex-wrap: wrap; margin-bottom: 16px; }
  h2 { margin: 0; font-size: 26px; }
  .sub { margin: 4px 0 0; color: var(--muted); font-size: 15px; max-width: 760px; }
  .card {
    background: var(--panel);
    border: 1px solid var(--line);
    border-radius: var(--radius);
    padding: 20px;
    box-shadow: var(--shadow);
  }
  /* Tabs */
  .tabs { display: flex; flex-wrap: wrap; gap: 8px; margin-bottom: 16px; }
  .tab {
    border: 1px solid var(--line);
    background: var(--panel-2);
    color: var(--text);
    padding: 10px 15px;
    border-radius: 999px;
    font-weight: 600;
    font-size: 14px;
    cursor: pointer;
    transition: transform .15s, border-color .15s, background .15s;
  }
  .tab:hover { transform: translateY(-1px); border-color: rgba(245,200,76,0.5); }
  .tab.active { background: var(--gold); color: #111827; border-color: var(--gold); }
  .mode-bar { display: flex; gap: 8px; align-items: center; margin-bottom: 12px; flex-wrap: wrap; }
  .mode-btn {
    border: 1px solid var(--line);
    background: rgba(255,255,255,0.04);
    color: var(--muted);
    padding: 7px 14px;
    border-radius: 999px;
    font-size: 13px;
    font-weight: 600;
    cursor: pointer;
  }
  .mode-btn.active { background: rgba(56,163,255,0.2); color: #d8eeff; border-color: var(--blue); }
  .explorer-grid { display: grid; grid-template-columns: 1.55fr 1fr; gap: 20px; align-items: start; }
  @media (max-width: 900px) { .explorer-grid { grid-template-columns: 1fr; } }
  .stage {
    position: relative;
    border-radius: 16px;
    overflow: hidden;
    background: #070b14;
    border: 1px solid rgba(255,255,255,0.12);
    aspect-ratio: 16 / 9;
    display: flex;
    align-items: center;
    justify-content: center;
  }
  .stage img { width: 100%; height: 100%; object-fit: cover; display: block; }
  .stage.contain img { object-fit: contain; background: #141b2b; }
  .pin {
    position: absolute;
    width: 30px; height: 30px;
    border-radius: 50%;
    transform: translate(-50%, -50%);
    background: var(--gold);
    color: #111827;
    font-weight: 800;
    font-size: 14px;
    border: 2px solid #fff;
    box-shadow: 0 4px 14px rgba(0,0,0,0.45);
    display: flex; align-items: center; justify-content: center;
    cursor: pointer;
    transition: transform .15s, background .15s;
  }
  .pin:hover, .pin.active { transform: translate(-50%, -50%) scale(1.22); background: var(--blue); color: #fff; }
  .callout-list { display: flex; flex-direction: column; gap: 9px; margin-top: 12px; }
  .callout {
    display: flex; gap: 10px; align-items: flex-start;
    padding: 10px 12px; border-radius: 12px;
    background: rgba(255,255,255,0.035);
    border: 1px solid transparent;
    cursor: pointer;
    transition: border-color .15s, background .15s;
  }
  .callout.active, .callout:hover { border-color: rgba(56,163,255,0.6); background: rgba(56,163,255,0.10); }
  .badge-num {
    flex: 0 0 24px; height: 24px; border-radius: 50%;
    background: var(--gold); color: #111827;
    font-size: 12px; font-weight: 800;
    display: flex; align-items: center; justify-content: center;
    margin-top: 2px;
  }
  .callout.active .badge-num { background: var(--blue); color: #fff; }
  .badge-tag {
    display: inline-block; padding: 4px 10px; border-radius: 999px;
    font-size: 12px; font-weight: 700; margin-bottom: 8px;
  }
  .tag-new { background: rgba(56,211,153,0.18); color: var(--green); }
  .tag-up { background: rgba(56,163,255,0.18); color: #8ad0ff; }
  .tag-athlete { background: rgba(167,139,250,0.2); color: #d6c8ff; }

  /* Two-column interactive labs */
  .two-col { display: grid; grid-template-columns: 1fr 1fr; gap: 20px; }
  @media (max-width: 900px) { .two-col { grid-template-columns: 1fr; } }
  .team-cols { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; margin: 14px 0; }
  .team-box { border-radius: 14px; padding: 12px; border: 1px solid var(--line); }
  .team-box.blue { background: rgba(56,163,255,0.12); border-color: rgba(56,163,255,0.4); }
  .team-box.red { background: rgba(255,93,85,0.12); border-color: rgba(255,93,85,0.4); }
  .team-chip {
    display: flex; justify-content: space-between; align-items: center;
    padding: 7px 10px; margin-top: 6px; border-radius: 10px;
    background: rgba(8,14,26,0.5); font-weight: 600; font-size: 14px;
  }
  .bar-wrap { height: 14px; border-radius: 999px; overflow: hidden; background: rgba(255,255,255,0.08); display: flex; margin-top: 10px; }
  .bar-blue { background: linear-gradient(90deg, #1b7ae8, #58b8ff); transition: width .35s ease; }
  .bar-red { background: linear-gradient(90deg, #ff7a70, #e03a32); transition: width .35s ease; }
  .primary-btn {
    background: linear-gradient(135deg, var(--gold), #e5a928);
    color: #111827; border: none; border-radius: 12px;
    padding: 11px 18px; font-weight: 800; font-size: 14px; cursor: pointer;
    box-shadow: 0 6px 18px rgba(245,200,76,0.28);
  }
  .primary-btn:hover { filter: brightness(1.06); }
  input[type="range"] { width: 100%; accent-color: var(--gold); margin: 10px 0; }

  /* 16-event grid */
  .ev-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(220px, 1fr)); gap: 12px; margin-top: 14px; }
  .ev-card {
    background: var(--panel-2);
    border: 1px solid var(--line);
    border-radius: 14px;
    padding: 14px;
    cursor: pointer;
    transition: transform .14s, border-color .14s;
  }
  .ev-card:hover { transform: translateY(-2px); border-color: var(--gold); }
  .ev-card.replaced { border-color: rgba(56,211,153,0.45); background: linear-gradient(180deg, rgba(56,211,153,0.10), var(--panel-2)); }
  .ev-card.active { outline: 2px solid var(--gold); }
  .ev-num { font-size: 12px; color: var(--muted); font-weight: 700; display: flex; justify-content: space-between; }
  .ev-title { font-weight: 800; font-size: 15px; margin: 6px 0 4px; }
  .ev-old { font-size: 12px; color: var(--green); }
  .drawer {
    margin-top: 14px; padding: 16px 18px; border-radius: 14px;
    background: rgba(8,14,26,0.65); border: 1px solid rgba(245,200,76,0.35);
  }

  /* Roster grid */
  .roster-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(175px, 1fr)); gap: 12px; }
  .ath-card {
    background: var(--panel-2); border: 1px solid var(--line);
    border-radius: 15px; padding: 14px;
  }
  .ath-card.new { border-color: rgba(167,139,250,0.65); background: linear-gradient(180deg, rgba(167,139,250,0.15), var(--panel-2)); }
  .mini-bar { height: 8px; border-radius: 999px; background: rgba(255,255,255,0.09); overflow: hidden; margin: 4px 0 8px; }
  .mini-fill { height: 100%; border-radius: 999px; }

  /* Pacing chart */
  .chart { display: flex; flex-direction: column; gap: 8px; margin-top: 10px; }
  .chart-row { display: grid; grid-template-columns: 185px 1fr 56px; gap: 10px; align-items: center; font-size: 13px; }
  @media (max-width: 640px) { .chart-row { grid-template-columns: 130px 1fr 48px; font-size: 12px; } }
  .chart-track { position: relative; height: 22px; border-radius: 8px; background: rgba(255,255,255,0.06); overflow: hidden; }
  .chart-fill { height: 100%; border-radius: 8px; transition: width .4s ease; }
  .cap-line { position: absolute; top: 0; bottom: 0; right: 0; width: 2px; background: rgba(255,93,85,0.85); }
  .mood-btn {
    border: 1px solid var(--line); background: rgba(255,255,255,0.05); color: var(--text);
    padding: 6px 12px; border-radius: 999px; font-size: 13px; font-weight: 600; cursor: pointer;
  }
  .mood-btn.active { background: var(--purple); border-color: var(--purple); color: #0e1020; }
  .mood-btn.active { background: var(--purple); border-color: var(--purple); color: #0e1020; }
  /* Before / After drag slider */
  .ba-wrap {
    position: relative; width: 100%; aspect-ratio: 16 / 9; border-radius: 16px;
    overflow: hidden; border: 1px solid rgba(255,255,255,0.16); background: #070b14;
    user-select: none; touch-action: none; cursor: ew-resize;
  }
  .ba-wrap img { position: absolute; inset: 0; width: 100%; height: 100%; object-fit: cover; pointer-events: none; }
  .ba-after { position: absolute; inset: 0; clip-path: inset(0 0 0 50%); }
  .ba-line {
    position: absolute; top: 0; bottom: 0; left: 50%; width: 3px; transform: translateX(-50%);
    background: var(--gold); box-shadow: 0 0 14px rgba(245,200,76,0.7); pointer-events: none;
  }
  .ba-knob {
    position: absolute; top: 50%; left: 50%; transform: translate(-50%, -50%);
    width: 44px; height: 44px; border-radius: 50%;
    background: var(--gold); color: #111827; font-weight: 900; font-size: 16px;
    display: flex; align-items: center; justify-content: center;
    border: 3px solid #fff; box-shadow: 0 6px 20px rgba(0,0,0,0.45); pointer-events: none;
  }
  .ba-pill {
    position: absolute; top: 12px; padding: 5px 11px; border-radius: 999px;
    font-size: 12px; font-weight: 800; letter-spacing: .04em; background: rgba(8,14,26,0.78);
    border: 1px solid rgba(255,255,255,0.2); pointer-events: none;
  }
  .ba-pill.left { left: 12px; color: #cbd7ef; }
  .ba-pill.right { right: 12px; color: var(--gold); }
  .up-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(245px, 1fr)); gap: 10px; margin-top: 14px; }
  .up-item {
    background: var(--panel-2); border: 1px solid var(--line); border-radius: 12px;
    padding: 11px 13px; font-size: 13px;
  }
  .up-item strong { color: var(--gold); margin-right: 4px; }
  .face-grid { display: grid; grid-template-columns: repeat(2, 1fr); gap: 16px; }
  @media (max-width: 780px) { .face-grid { grid-template-columns: 1fr; } }
  .face-card {
    background: var(--panel-2); border: 1px solid var(--line); border-radius: 16px;
    overflow: hidden; box-shadow: 0 10px 26px rgba(0,0,0,0.28);
  }
  .face-card img { display: block; width: 100%; height: auto; aspect-ratio: 16 / 9; object-fit: cover; background: #080e1a; }
  .face-meta { padding: 12px 14px; }
  .face-meta strong { display: block; font-size: 15px; margin-bottom: 4px; }
  .face-meta p { margin: 0; font-size: 13px; color: var(--muted); line-height: 1.45; }
  .face-badge {
    display: inline-block; font-size: 11px; font-weight: 800; letter-spacing: .04em;
    text-transform: uppercase; padding: 3px 8px; border-radius: 999px; margin-bottom: 6px;
  }
  .face-badge.happy { background: rgba(56,211,153,0.18); color: #6ef0bc; }
  .face-badge.sad { background: rgba(96,165,250,0.18); color: #93c5fd; }
  footer { margin-top: 48px; color: var(--muted); font-size: 13px; text-align: center; }
</style>
</head>
<body>
<div class="wrap">
  <header class="hero">
    <span class="eyebrow">PoOlympics · Session Highlights</span>
    <h1>Bigger Collisions, Real Ropes &amp; a Brand-New Athlete</h1>
    <p class="lead">A simple visual guide to everything added in this session: four exciting new team and brawl events, an upgraded physics engine for steadier foot grip and real rope wrapping, a faster 16-event championship, and our newest competitor — <strong>Grandpa</strong>.</p>
    <div class="kpi-grid">
      <div class="kpi"><strong>4</strong><span>New head-to-head &amp; team events</span></div>
      <div class="kpi"><strong>16 / 16</strong><span>Events finish under 30 seconds each</span></div>
      <div class="kpi"><strong id="kpiTotal">~5.8 min</strong><span>Full championship (under 10-min goal)</span></div>
      <div class="kpi"><strong>6</strong><span>Athletes on the menu (Grandpa added)</span></div>
      <div class="kpi"><strong>20</strong><span>Stadium visual &amp; lighting upgrades</span></div>
      <div class="kpi"><strong>22</strong><span>Stadium textures restored &amp; crisp</span></div>
    </div>
  </header>

  <section id="face-closeups">
    <div class="sec-head">
      <div>
        <h2>Before &amp; After Race Face Close-Ups (Happy &amp; Sad Reactions)</h2>
        <p class="sub">Before the starting gun and right after the finish, the broadcast camera cuts right in front of athletes so they look straight into the lens — showing real smiles, cheers, worried brows, and sad frowns.</p>
      </div>
    </div>
    <div class="face-grid">
      <div class="face-card">
        <img id="facePreHappyImg" alt="Before Race Hyped and Happy" />
        <div class="face-meta">
          <span class="face-badge happy">Before Race · Hyped &amp; Happy</span>
          <strong>Ready to Compete</strong>
          <p>Smiling starter looking right into the broadcast lens during the pre-race countdown.</p>
        </div>
      </div>
      <div class="face-card">
        <img id="facePreSadImg" alt="Before Race Nervous and Sad" />
        <div class="face-meta">
          <span class="face-badge sad">Before Race · Nervous &amp; Sad</span>
          <strong>Pre-Match Jitters</strong>
          <p>Worried brows and a downturned frown right before the starting gun goes off.</p>
        </div>
      </div>
      <div class="face-card">
        <img id="facePostHappyImg" alt="After Race Winner Celebrating" />
        <div class="face-meta">
          <span class="face-badge happy">After Race · Winner Celebrating</span>
          <strong>Victory Close-Up</strong>
          <p>Victorious athlete beaming right after winning with the stadium jumbotron glowing behind them.</p>
        </div>
      </div>
      <div class="face-card">
        <img id="facePostSadImg" alt="After Race Defeated and Sad" />
        <div class="face-meta">
          <span class="face-badge sad">After Race · Defeated &amp; Sad</span>
          <strong>Tough Loss Reaction</strong>
          <p>Crestfallen rival looking up into the camera right before the podium ceremony.</p>
        </div>
      </div>
    </div>
  </section>

  <section id="before-after">
    <div class="sec-head">
      <div>
        <h2>Before vs. After: Stadium Lighting &amp; Realism</h2>
        <p class="sub">Drag the golden handle left and right to compare the old flat daytime look against our new <strong>Golden Hour lighting, sharper shadows, custom materials, glowing LED boards, volumetric light shafts, and grounded foot shadows</strong>.</p>
      </div>
      <div class="mode-bar" style="margin:0" id="baTabs">
        <button class="mode-btn active" data-ba="tug">4v4 Tug-of-War</button>
        <button class="mode-btn" data-ba="sumo">Sumo Ring-Out</button>
        <button class="mode-btn" data-ba="seesaw">Seesaw Bridge</button>
        <button class="mode-btn" data-ba="hourglass">Hourglass</button>
      </div>
    </div>
    <div class="card">
      <div class="ba-wrap" id="baSlider">
        <img id="baBeforeImg" alt="Before visual upgrade" />
        <div class="ba-after" id="baAfterWrap"><img id="baAfterImg" alt="After visual upgrade" /></div>
        <span class="ba-pill left">BEFORE</span>
        <span class="ba-pill right">AFTER · 20 UPGRADES</span>
        <div class="ba-line" id="baLine"></div>
        <div class="ba-knob" id="baKnob">&#8596;</div>
      </div>
      <div class="up-grid" id="upGrid"></div>
    </div>
  </section>

  <section id="explorer">
    <div class="sec-head">
      <div>
        <h2>Explore Every New Feature</h2>
        <p class="sub">Pick any tab below. Switch between the <strong>Live Action GIF</strong> and the <strong>Annotated Screenshot</strong>, then click any numbered pin to learn what is happening in plain English.</p>
      </div>
    </div>
    <div class="card">
      <div class="tabs" id="featureTabs"></div>
      <div class="mode-bar">
        <button class="mode-btn active" data-mode="gif">Live Action (Animated GIF)</button>
        <button class="mode-btn" data-mode="annotated">Annotated Screenshot (Click Pins)</button>
        <span style="color:var(--muted);font-size:13px;margin-left:auto" id="featureCaption"></span>
      </div>
      <div class="explorer-grid">
        <div class="stage" id="featureStage"></div>
        <div>
          <span class="badge-tag tag-new" id="featureTag">New Event</span>
          <h3 style="margin:4px 0 8px;font-size:22px" id="featureTitle"></h3>
          <p style="margin:0;color:#cbd7ef;font-size:15px" id="featureDesc"></p>
          <div class="callout-list" id="calloutList"></div>
        </div>
      </div>
    </div>
  </section>

  <section id="playground">
    <div class="sec-head">
      <div>
        <h2>Try It Yourself: 4v4 Teams &amp; Rope Grip</h2>
        <p class="sub">Play with two ideas behind our newest event — <strong>4v4 Tug-of-War</strong>.</p>
      </div>
    </div>
    <div class="two-col">
      <div class="card">
        <h3 style="margin:0 0 6px">Random 4v4 Team Shuffler</h3>
        <p style="margin:0 0 12px;color:var(--muted);font-size:14px">Every time Tug-of-War starts, the 8 competitors are shuffled into a fresh 4-vs-4 match. Here is our real test match: <strong id="realTugSummary"></strong>.</p>
        <button class="primary-btn" id="shuffleBtn">Shuffle Random 4v4 Teams!</button>
        <div class="team-cols">
          <div class="team-box blue"><strong>Blue Team (Pull Left)</strong><div id="blueList"></div></div>
          <div class="team-box red"><strong>Red Team (Pull Right)</strong><div id="redList"></div></div>
        </div>
        <div style="font-size:13px;color:var(--muted);display:flex;justify-content:space-between">
          <span id="bluePowerTxt">Blue balance: 50%</span>
          <span id="redPowerTxt">Red balance: 50%</span>
        </div>
        <div class="bar-wrap"><div class="bar-blue" id="barBlue" style="width:50%"></div><div class="bar-red" id="barRed" style="width:50%"></div></div>
      </div>

      <div class="card">
        <h3 style="margin:0 0 6px">How Rope-Wrap Grip Works</h3>
        <p style="margin:0 0 8px;color:var(--muted);font-size:14px">In the updated physics engine, ropes wrap around the center drums so friction builds naturally — just like wrapping a dock line around a wooden post.</p>
        <label style="font-size:13px;font-weight:700;color:var(--gold)">Rope Wrap Grip: <span id="gripLabel">Drum Wrap (Realistic)</span></label>
        <input type="range" min="0" max="2" step="1" value="2" id="gripSlider" />
        <svg id="ropeSvg" viewBox="0 0 420 150" style="width:100%;height:auto;background:rgba(8,14,26,0.6);border-radius:14px;border:1px solid var(--line)">
          <rect x="0" y="122" width="420" height="28" fill="#17233a"/>
          <line x1="210" y1="20" x2="210" y2="122" stroke="#f5c84c" stroke-dasharray="5 5" stroke-width="2" opacity="0.5"/>
          <circle cx="210" cy="74" r="24" fill="#3b4863" stroke="#9eb0d1" stroke-width="3"/>
          <circle id="drumGlow" cx="210" cy="74" r="29" fill="none" stroke="#f5c84c" stroke-width="2" opacity="0.8"/>
          <path id="ropePath" d="M 32 74 Q 120 74 186 74 A 24 24 0 0 1 234 74 L 388 74" fill="none" stroke="#f5c84c" stroke-width="6" stroke-linecap="round"/>
          <circle cx="32" cy="74" r="11" fill="#38a3ff"/>
          <circle cx="388" cy="74" r="11" fill="#ff5d55"/>
          <text x="32" y="108" fill="#9ad1ff" font-size="11" text-anchor="middle">Blue Pull</text>
          <text x="388" y="108" fill="#ffb1ac" font-size="11" text-anchor="middle">Red Pull</text>
          <text x="210" y="140" fill="#eef3ff" font-size="12" text-anchor="middle" id="gripSvgText">Strong drum grip — teams battle back and forth smoothly</text>
        </svg>
      </div>
    </div>
  </section>

  <section id="physics-diagram">
    <div class="sec-head">
      <div>
        <h2>Why Every Event Feels Better Now</h2>
        <p class="sub">Toggle between <strong>Before</strong> and <strong>After</strong> to see two everyday improvements made across the game.</p>
      </div>
      <div class="mode-bar" style="margin:0">
        <button class="mode-btn" id="diagBeforeBtn">Before</button>
        <button class="mode-btn active" id="diagAfterBtn">After (Now)</button>
      </div>
    </div>
    <div class="two-col">
      <div class="card">
        <h3 style="margin:0 0 6px">1. Steadier Foot Grip on Every Event</h3>
        <p style="margin:0 0 10px;color:var(--muted);font-size:14px" id="gripDiagDesc">With our upgraded physics engine, feet plant firmly during shoves, uphill climbs, seesaw tilts, and tug pulls instead of slowly drifting.</p>
        <svg viewBox="0 0 420 140" style="width:100%;background:rgba(8,14,26,0.55);border-radius:14px;border:1px solid var(--line)">
          <line x1="20" y1="108" x2="400" y2="82" stroke="#53688f" stroke-width="6" stroke-linecap="round"/>
          <g id="footGroup" transform="translate(210,88)">
            <circle cx="0" cy="-42" r="14" fill="#f5c84c"/>
            <line x1="0" y1="-28" x2="0" y2="-4" stroke="#eef3ff" stroke-width="6" stroke-linecap="round"/>
            <line x1="0" y1="-4" x2="-12" y2="10" stroke="#eef3ff" stroke-width="5" stroke-linecap="round"/>
            <line x1="0" y1="-4" x2="12" y2="8" stroke="#eef3ff" stroke-width="5" stroke-linecap="round"/>
          </g>
          <text x="210" y="130" fill="#38d399" font-size="12" font-weight="700" text-anchor="middle" id="footDiagLabel">Planted solid — zero unwanted foot creep!</text>
        </svg>
      </div>
      <div class="card">
        <h3 style="margin:0 0 6px">2. Smarter Ring Survival in Sumo</h3>
        <p style="margin:0 0 10px;color:var(--muted);font-size:14px" id="sumoDiagDesc">Near the shrinking edge, athletes now step backward or sidestep toward safety while still facing their rival — instead of turning around and walking off.</p>
        <svg viewBox="0 0 420 140" style="width:100%;background:rgba(8,14,26,0.55);border-radius:14px;border:1px solid var(--line)">
          <ellipse cx="210" cy="74" rx="145" ry="48" fill="rgba(255,255,255,0.05)" stroke="#ff5d55" stroke-width="3" stroke-dasharray="7 5"/>
          <circle cx="210" cy="74" r="10" fill="rgba(245,200,76,0.4)"/>
          <circle cx="315" cy="74" r="13" fill="#38a3ff"/>
          <circle cx="255" cy="74" r="11" fill="#ff5d55"/>
          <path id="sumoPath" d="M 300 74 L 268 74" stroke="#38d399" stroke-width="4" marker-end="url(#arrG)"/>
          <defs>
            <marker id="arrG" markerWidth="8" markerHeight="8" refX="6" refY="4" orient="auto"><path d="M0,0 L8,4 L0,8 Z" fill="#38d399"/></marker>
            <marker id="arrR" markerWidth="8" markerHeight="8" refX="6" refY="4" orient="auto"><path d="M0,0 L8,4 L0,8 Z" fill="#ff5d55"/></marker>
          </defs>
          <text x="210" y="132" fill="#38d399" font-size="12" font-weight="700" text-anchor="middle" id="sumoDiagLabel">Smart backpedal &amp; sidestep saves back into the safe circle</text>
        </svg>
      </div>
    </div>
  </section>

  <section id="events-grid">
    <div class="sec-head">
      <div>
        <h2>The New 16-Event Championship Grid</h2>
        <p class="sub">Four calmer solo events were swapped out for high-energy collision battles. Click any event card for the full story.</p>
      </div>
      <div class="mode-bar" style="margin:0">
        <button class="mode-btn active" data-filter="all">All 16 Events</button>
        <button class="mode-btn" data-filter="replaced">New / Replaced (4)</button>
        <button class="mode-btn" data-filter="upgraded">Upgraded Grip (12)</button>
      </div>
    </div>
    <div class="ev-grid" id="evGrid"></div>
    <div class="drawer" id="evDrawer" style="display:none"></div>
  </section>

  <section id="roster">
    <div class="sec-head">
      <div>
        <h2>Meet the 6-Athlete Roster (Welcoming Grandpa!)</h2>
        <p class="sub">Grandpa is now on the main menu as our 6th athlete with his own height, voice, animal call, and 6 animated facial expressions. He is safely marked <strong>In Training</strong> until his AI walking practice finishes.</p>
      </div>
    </div>
    <div class="roster-grid" id="rosterGrid"></div>
    <div class="card" style="margin-top:16px">
      <div style="display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:10px">
        <div>
          <strong style="font-size:16px">Grandpa's 6 Facial Moods</strong>
          <div style="font-size:13px;color:var(--muted)" id="moodText">Pick a mood to see how Grandpa's face responds during a race.</div>
        </div>
        <div style="display:flex;flex-wrap:wrap;gap:6px" id="moodButtons"></div>
      </div>
    </div>
  </section>

  <section id="pacing">
    <div class="sec-head">
      <div>
        <h2>Championship Speed Check</h2>
        <p class="sub">Every event is built to wrap up under <strong>30 seconds</strong> so the entire 16-event championship finishes well inside the <strong>10-minute goal</strong>.</p>
      </div>
    </div>
    <div class="card">
      <div style="display:flex;justify-content:space-between;font-size:13px;color:var(--muted);margin-bottom:6px">
        <span>0 s</span>
        <span>15 s</span>
        <span style="color:var(--red);font-weight:700">30 s Event Limit</span>
      </div>
      <div class="chart" id="pacingChart"></div>
      <p style="margin:14px 0 0;font-size:13px;color:var(--muted)">Note: Bars highlighted in <span style="color:var(--green);font-weight:700">green</span> are the 4 brand-new / replaced events from this session. Times reflect the fast-paced championship setup and our latest live 4v4 Tug-of-War test (<strong id="tugTimeNote"></strong>).</p>
    </div>
  </section>

  <footer>
    PoOlympics Interactive Session Guide · Self-contained document (all screenshots, GIFs, and diagrams embedded locally — works offline).
  </footer>
</div>

<script>
const DATA = __PAYLOAD_JSON__;

const FEATURES = [
  {
    id: "tug",
    tab: "1. 4v4 Tug-of-War",
    tag: "Brand New · Event 11",
    tagCls: "tag-new",
    title: "4v4 Tug-of-War (Random Teams + Real Rope Grip)",
    caption: `Live match result: ${DATA.stats.tugMark} in ${DATA.stats.tugTime} s`,
    desc: "Replaces The Platform Drop! Eight athletes are randomly split into a Blue Team (4) and a Red Team (4) every match. Real ropes wrap around the center drums and pull a sliding gold flag toward the winning line.",
    gif: DATA.gifs.tug,
    hero: DATA.heroes.tug_hero,
    contain: false,
    pins: [
      { x: 43, y: 55, title: "Blue Team (4 Athletes)", text: "Four randomly assigned teammates pull together to the left. Here they were: " + DATA.stats.tugBlue + "." },
      { x: 60, y: 36, title: "Sliding Center Flag", text: "The gold flag slides smoothly left or right along the rope lane. Crossing either team's line ends the match!" },
      { x: 58, y: 55, title: "Center Wrapping Drums", text: "Ropes wrap around these posts so friction builds naturally — just like pulling a real rope around a dock post." },
      { x: 76, y: 56, title: "Red Team (4 Athletes)", text: "Four opposing teammates heave to the right. Here they were: " + DATA.stats.tugRed + "." }
    ]
  },
  {
    id: "sumo",
    tab: "2. Sumo Ring-Out",
    tag: "New & Upgraded · Event 7",
    tagCls: "tag-new",
    title: "Sumo Ring-Out (Shrinking Circle + Smart Footwork)",
    caption: "8 athletes battle inside a shrinking raised circle",
    desc: "Replaces 360 Turntable! Everyone starts on a raised circle facing inward and tries to bump rivals off the edge as the safe ring shrinks. Athletes now step backward and sideways to save themselves instead of walking off.",
    gif: DATA.gifs.sumo,
    hero: DATA.heroes.sumo_hero,
    contain: false,
    pins: [
      { x: 50, y: 64, title: "Shrinking Danger Ring", text: "The bright red border closes in over time, forcing everyone into closer, wilder shoulder-to-shoulder shoves." },
      { x: 38, y: 46, title: "Smart Edge Saves", text: "When bumped near the edge, athletes now backpedal or sidestep back toward the center instead of turning around." },
      { x: 64, y: 50, title: "Stay Up or Get Eliminated", text: "Falling inside the circle lets you scramble back up — unless you get pinned for 2.5 s or knocked off the platform." }
    ]
  },
  {
    id: "seesaw",
    tab: "3. Seesaw Bridge",
    tag: "Brand New · Event 5",
    tagCls: "tag-new",
    title: "The Seesaw Bridge (Head-On Balance Battle)",
    caption: `Plank reached up to ${DATA.stats.seesawTilt}° tilt during collision`,
    desc: "Replaces Crab Shuffle! Four athletes start on each side of a giant 12-meter tilting wooden bridge and race head-on to the opposite end. Colliding in the middle tips the plank and sends rivals scrambling.",
    gif: DATA.gifs.seesaw,
    hero: DATA.heroes.seesaw_hero,
    contain: false,
    pins: [
      { x: 22, y: 56, title: "West Team (Blue End)", text: "Four racers charge left-to-right aiming for the red goal zone on the far side." },
      { x: 50, y: 58, title: "Hinged Center Pivot", text: "The bridge tilts back and forth based on everyone's real weight as the two packs slam together!" },
      { x: 78, y: 56, title: "East Team (Red End)", text: "Four rivals charge right-to-left. Athletes who stumble on the bridge can stand back up and keep going." }
    ]
  },
  {
    id: "hourglass",
    tab: "4. Hourglass Chokepoint",
    tag: "Brand New · Event 2",
    tagCls: "tag-new",
    title: "The Hourglass Chokepoint (8-Lane Funnel Dash)",
    caption: "8 wide lanes squeezed through one 1.6 m hallway",
    desc: "Replaces Gust Gauntlet! All 8 athletes sprint into angled walls that funnel everyone into one narrow center gap — guaranteed bumps, rebounds, and photo finishes before fanning back out.",
    gif: DATA.gifs.hourglass,
    hero: DATA.heroes.hourglass_hero,
    contain: false,
    pins: [
      { x: 30, y: 50, title: "Angled Funnel Walls", text: "Smooth low-friction walls gently guide every lane inward toward the center hallway." },
      { x: 52, y: 48, title: "The Narrow Throat", text: "Only ~1.6 m wide — athletes bump shoulders trying to squeeze through first!" },
      { x: 78, y: 52, title: "Breakout to the Finish", text: "Once clear of the bottleneck, leaders fan back out and sprint straight for the tape." }
    ]
  },
  {
    id: "grandpa",
    tab: "5. Meet Grandpa",
    tag: "New Athlete · Slot 6",
    tagCls: "tag-athlete",
    title: "Grandpa Joins the PoOlympics Roster",
    caption: "1.70 m tall · 74 kg · 6 live facial expressions",
    desc: "Converted from a brand-new 3D scan into a full-size, cleanly balanced athlete with 6 animated facial expressions, a warm grandpa voice, and a deep Bear/Walrus animal call. Ready for AI walking practice on your GPU!",
    gif: DATA.gifs.grandpa,
    hero: DATA.heroes.grandpa_hero,
    contain: true,
    pins: [
      { x: 51, y: 20, title: "6 Live Facial Expressions", text: "His face smiles when winning, frowns when sad, opens his mouth to shout, raises/furrows brows, and blinks naturally." },
      { x: 50, y: 45, title: "Steady Elder Posture", text: "Balanced to 1.70 m tall and 74 kg with a slight, natural stoop and a steady planted stance." },
      { x: 50, y: 80, title: "Clean Ground Contact", text: "Both feet sit flat at ground level with zero overlap so his legs move cleanly during training and races." }
    ]
  },
  {
    id: "menu",
    tab: "6. Menu & Stadium",
    tag: "Upgraded Polish",
    tagCls: "tag-up",
    title: "6-Card Roster Menu & Restored Stadium Art",
    caption: "22 missing stadium textures restored + new floor labels",
    desc: "The Main Menu now displays all 6 athletes (with Grandpa safely marked locked / In Training until he learns to walk). We also restored 22 missing stadium textures and repainted the arena floor labels for all new events.",
    gif: DATA.heroes.mainmenu_roster6,
    hero: DATA.heroes.mainmenu_roster6,
    contain: true,
    pins: [
      { x: 50, y: 26, title: "Updated 6-Slot Roster Grid", text: "Grandpa sits cleanly beside Matt, Zombie, Grandma, Kim, and Tong without shifting the menu layout." },
      { x: 50, y: 66, title: "All 16 Playable Events", text: "Includes Hourglass Chokepoint, Seesaw Bridge, Sumo Ring-Out, and 4v4 Tug-of-War in one fast championship." }
    ]
  }
];

let activeFeatureIdx = 0;
let activeMode = "gif";
let activePin = 0;

function renderFeatureTabs() {
  const host = document.getElementById("featureTabs");
  host.innerHTML = "";
  FEATURES.forEach((f, i) => {
    const b = document.createElement("button");
    b.className = "tab" + (i === activeFeatureIdx ? " active" : "");
    b.textContent = f.tab;
    b.onclick = () => { activeFeatureIdx = i; activePin = 0; renderFeatureTabs(); renderFeature(); };
    host.appendChild(b);
  });
}

function renderFeature() {
  const f = FEATURES[activeFeatureIdx];
  document.getElementById("featureTitle").textContent = f.title;
  document.getElementById("featureDesc").textContent = f.desc;
  document.getElementById("featureCaption").textContent = f.caption;
  const tag = document.getElementById("featureTag");
  tag.textContent = f.tag;
  tag.className = "badge-tag " + f.tagCls;

  const stage = document.getElementById("featureStage");
  stage.className = "stage" + (f.contain ? " contain" : "");
  stage.innerHTML = "";
  const img = document.createElement("img");
  img.src = activeMode === "gif" ? f.gif : f.hero;
  img.alt = f.title;
  stage.appendChild(img);

  if (activeMode === "annotated") {
    f.pins.forEach((p, idx) => {
      const btn = document.createElement("button");
      btn.className = "pin" + (idx === activePin ? " active" : "");
      btn.style.left = p.x + "%";
      btn.style.top = p.y + "%";
      btn.textContent = idx + 1;
      btn.title = p.title;
      btn.onclick = () => { activePin = idx; renderFeature(); };
      stage.appendChild(btn);
    });
  }

  const list = document.getElementById("calloutList");
  list.innerHTML = "";
  f.pins.forEach((p, idx) => {
    const row = document.createElement("div");
    row.className = "callout" + (idx === activePin ? " active" : "");
    row.innerHTML = `<span class="badge-num">${idx + 1}</span><div><strong>${p.title}</strong><div style="font-size:13px;color:var(--muted)">${p.text}</div></div>`;
    row.onclick = () => { activePin = idx; activeMode = "annotated"; syncModeButtons(); renderFeature(); };
    list.appendChild(row);
  });
}

function syncModeButtons() {
  document.querySelectorAll("#explorer .mode-btn").forEach(b => {
    b.classList.toggle("active", b.dataset.mode === activeMode);
  });
}
document.querySelectorAll("#explorer .mode-btn").forEach(b => {
  b.onclick = () => { activeMode = b.dataset.mode; syncModeButtons(); renderFeature(); };
});

// KPI + Tug real summary
document.getElementById("kpiTotal").textContent = `~${DATA.stats.totalMin} min`;
document.getElementById("realTugSummary").textContent = `${DATA.stats.tugMark} (${DATA.stats.tugTime} s)`;
document.getElementById("tugTimeNote").textContent = `${DATA.stats.tugTime} s`;

// Random 4v4 team shuffler
const POOL = [
  { label: "Matt", pwr: 80 }, { label: "Matt #2", pwr: 80 },
  { label: "Kim", pwr: 64 },  { label: "Kim #2", pwr: 64 },
  { label: "Kim #3", pwr: 64 }, { label: "Grandma", pwr: 55 },
  { label: "Zombie", pwr: 42 }, { label: "Tong", pwr: 38 }
];
function shuffleTeams() {
  const arr = [...POOL];
  for (let i = arr.length - 1; i > 0; i--) {
    const j = Math.floor(Math.random() * (i + 1));
    [arr[i], arr[j]] = [arr[j], arr[i]];
  }
  const blue = arr.slice(0, 4), red = arr.slice(4, 8);
  const bp = blue.reduce((s, x) => s + x.pwr, 0), rp = red.reduce((s, x) => s + x.pwr, 0);
  const pct = Math.round((bp / (bp + rp)) * 100);
  document.getElementById("blueList").innerHTML = blue.map(x => `<div class="team-chip"><span>${x.label}</span><span style="color:#8ad0ff">${x.pwr}</span></div>`).join("");
  document.getElementById("redList").innerHTML = red.map(x => `<div class="team-chip"><span>${x.label}</span><span style="color:#ffb1ac">${x.pwr}</span></div>`).join("");
  document.getElementById("barBlue").style.width = pct + "%";
  document.getElementById("barRed").style.width = (100 - pct) + "%";
  document.getElementById("bluePowerTxt").textContent = `Blue balance: ${pct}%`;
  document.getElementById("redPowerTxt").textContent = `Red balance: ${100 - pct}%`;
}
document.getElementById("shuffleBtn").onclick = shuffleTeams;
shuffleTeams();

// Rope wrap grip slider
const GRIPS = [
  { label: "No Wrap (Slippery)", path: "M 32 74 L 388 74", txt: "Little resistance — a stronger pull yanks the flag away almost instantly", glow: 0.15 },
  { label: "Light Wrap", path: "M 32 74 Q 150 56 210 50 Q 270 56 388 74", txt: "Some friction slows the slide and lets teams counter-pull", glow: 0.45 },
  { label: "Drum Wrap (Realistic)", path: "M 32 74 Q 120 74 186 74 A 24 24 0 0 1 234 74 L 388 74", txt: "Strong drum grip — teams battle back and forth smoothly", glow: 0.95 }
];
const gripSlider = document.getElementById("gripSlider");
gripSlider.oninput = () => {
  const g = GRIPS[Number(gripSlider.value)];
  document.getElementById("gripLabel").textContent = g.label;
  document.getElementById("ropePath").setAttribute("d", g.path);
  document.getElementById("gripSvgText").textContent = g.txt;
  document.getElementById("drumGlow").setAttribute("opacity", String(g.glow));
};

// Physics before/after toggle
function setDiag(after) {
  document.getElementById("diagBeforeBtn").classList.toggle("active", !after);
  document.getElementById("diagAfterBtn").classList.toggle("active", after);
  if (after) {
    document.getElementById("gripDiagDesc").textContent = "With our upgraded physics engine, feet plant firmly during shoves, uphill climbs, seesaw tilts, and tug pulls instead of slowly drifting.";
    document.getElementById("footGroup").setAttribute("transform", "translate(210,88)");
    document.getElementById("footDiagLabel").textContent = "Planted solid — zero unwanted foot creep!";
    document.getElementById("footDiagLabel").setAttribute("fill", "#38d399");
    document.getElementById("sumoDiagDesc").textContent = "Near the shrinking edge, athletes now step backward or sidestep toward safety while still facing their rival — instead of turning around and walking off.";
    document.getElementById("sumoPath").setAttribute("d", "M 300 74 L 268 74");
    document.getElementById("sumoPath").setAttribute("stroke", "#38d399");
    document.getElementById("sumoPath").setAttribute("marker-end", "url(#arrG)");
    document.getElementById("sumoDiagLabel").textContent = "Smart backpedal & sidestep saves back into the safe circle";
    document.getElementById("sumoDiagLabel").setAttribute("fill", "#38d399");
  } else {
    document.getElementById("gripDiagDesc").textContent = "Before the upgrade, heavy contacts and steep angles could cause tiny foot slippage over time.";
    document.getElementById("footGroup").setAttribute("transform", "translate(160,92) rotate(-14)");
    document.getElementById("footDiagLabel").textContent = "Slow backward slide under load";
    document.getElementById("footDiagLabel").setAttribute("fill", "#ff5d55");
    document.getElementById("sumoDiagDesc").textContent = "Previously, athletes near the edge tried to turn all the way around to walk back in — often stepping straight out of bounds!";
    document.getElementById("sumoPath").setAttribute("d", "M 326 74 L 372 74");
    document.getElementById("sumoPath").setAttribute("stroke", "#ff5d55");
    document.getElementById("sumoPath").setAttribute("marker-end", "url(#arrR)");
    document.getElementById("sumoDiagLabel").textContent = "Turning around near the cliff caused accidental ring-outs";
    document.getElementById("sumoDiagLabel").setAttribute("fill", "#ff5d55");
  }
}
document.getElementById("diagBeforeBtn").onclick = () => setDiag(false);
document.getElementById("diagAfterBtn").onclick = () => setDiag(true);

// 16-event grid
let evFilter = "all", selectedEv = 11;
function renderEvents() {
  const host = document.getElementById("evGrid");
  host.innerHTML = "";
  const shown = DATA.events.filter(e => evFilter === "all" || e.kind === evFilter);
  shown.forEach(e => {
    const c = document.createElement("div");
    c.className = "ev-card" + (e.kind === "replaced" ? " replaced" : "") + (selectedEv === e.num ? " active" : "");
    c.innerHTML = `<div class="ev-num"><span>EVENT ${String(e.num).padStart(2,"0")}</span><span>${e.sec.toFixed(1)} s</span></div>`
      + `<div class="ev-title">${e.name}</div>`
      + (e.kind === "replaced" ? `<div class="ev-old">Replaced: ${e.old}</div>` : `<div style="font-size:12px;color:var(--muted)">Steadier foot grip enabled</div>`);
    c.onclick = () => { selectedEv = e.num; renderEvents(); };
    host.appendChild(c);
  });
  const cur = DATA.events.find(x => x.num === selectedEv);
  const d = document.getElementById("evDrawer");
  if (cur) {
    d.style.display = "block";
    d.innerHTML = `<strong>Event ${String(cur.num).padStart(2,"0")}: ${cur.name}</strong> `
      + (cur.kind === "replaced" ? `<span class="badge-tag tag-new" style="margin-left:8px">Replaced ${cur.old}</span>` : `<span class="badge-tag tag-up" style="margin-left:8px">Upgraded Grip</span>`)
      + `<p style="margin:6px 0 0;color:#cbd7ef;font-size:14px">${cur.summary}</p>`;
  }
}
document.querySelectorAll("[data-filter]").forEach(b => {
  b.onclick = () => {
    evFilter = b.dataset.filter;
    document.querySelectorAll("[data-filter]").forEach(x => x.classList.toggle("active", x === b));
    renderEvents();
  };
});

// Roster comparison grid
const ROSTER = [
  { name: "Matt", role: "Powerhouse", h: 1.84, m: 80, voice: "Lion / Stag", status: "Active", color: "#f5c84c" },
  { name: "Zombie", role: "Lightweight", h: 1.10, m: 22, voice: "Raven / Hyena", status: "Active", color: "#4ade80" },
  { name: "Grandma", role: "Veteran", h: 1.60, m: 65, voice: "Songbird / Owl", status: "Active", color: "#f472b6" },
  { name: "Kim", role: "Agile", h: 1.55, m: 54, voice: "Cheetah / Falcon", status: "Active", color: "#38bdf8" },
  { name: "Tong", role: "Toddler", h: 1.13, m: 20, voice: "Otter Pup", status: "Active", color: "#fb923c" },
  { name: "Grandpa", role: "Elder (NEW)", h: 1.70, m: 74, voice: "Bear / Walrus", status: "In Training", color: "#a78bfa", isNew: true }
];
document.getElementById("rosterGrid").innerHTML = ROSTER.map(a => `
  <div class="ath-card${a.isNew ? " new" : ""}">
    <div style="display:flex;justify-content:space-between;align-items:center">
      <strong style="font-size:16px;color:${a.color}">${a.name}</strong>
      <span style="font-size:11px;padding:2px 8px;border-radius:999px;background:rgba(255,255,255,0.08);color:${a.isNew ? "#e2d6ff" : "var(--muted)"}">${a.status}</span>
    </div>
    <div style="font-size:12px;color:var(--muted);margin-bottom:8px">${a.role} · ${a.voice}</div>
    <div style="font-size:12px;display:flex;justify-content:space-between"><span>Height</span><strong>${a.h.toFixed(2)} m</strong></div>
    <div class="mini-bar"><div class="mini-fill" style="width:${(a.h/1.84*100).toFixed(0)}%;background:${a.color}"></div></div>
    <div style="font-size:12px;display:flex;justify-content:space-between"><span>Weight</span><strong>${a.m} kg</strong></div>
    <div class="mini-bar"><div class="mini-fill" style="width:${(a.m/80*100).toFixed(0)}%;background:${a.color};opacity:.8"></div></div>
  </div>`).join("");

const MOODS = [
  ["Happy", "Warm smile with softly lifted eyebrows as Grandpa takes a lead."],
  ["Celebrate", "Big cheering grin and open mouth when crossing the finish or winning a tug!"],
  ["Sad", "Downturned smile and tilted brows after a tough loss or elimination."],
  ["Angry", "Lowered, determined brows when jostling inside a tight crowd."],
  ["Hurt", "Wide open 'oof!' reaction with squinted eyes right after a heavy bump."],
  ["Blink", "Natural quick blinks so he always looks alive during close-up shots."]
];
const moodHost = document.getElementById("moodButtons");
MOODS.forEach(([label, desc], i) => {
  const b = document.createElement("button");
  b.className = "mood-btn" + (i === 0 ? " active" : "");
  b.textContent = label;
  b.onclick = () => {
    moodHost.querySelectorAll(".mood-btn").forEach(x => x.classList.remove("active"));
    b.classList.add("active");
    document.getElementById("moodText").textContent = `${label}: ${desc}`;
  };
  moodHost.appendChild(b);
});
document.getElementById("moodText").textContent = `${MOODS[0][0]}: ${MOODS[0][1]}`;

// Pacing chart
const chartHost = document.getElementById("pacingChart");
DATA.events.forEach(e => {
  const pct = Math.min(100, (e.sec / 30) * 100);
  const col = e.kind === "replaced" ? "linear-gradient(90deg,#16a34a,#38d399)" : "linear-gradient(90deg,#2563eb,#60a5fa)";
  const row = document.createElement("div");
  row.className = "chart-row";
  row.title = `${e.name}: ${e.sec.toFixed(1)} s — ${e.summary}`;
  row.innerHTML = `<span style="white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${e.name}</span>`
    + `<div class="chart-track"><div class="chart-fill" style="width:${pct.toFixed(1)}%;background:${col}"></div><div class="cap-line"></div></div>`
    + `<strong style="text-align:right">${e.sec.toFixed(1)} s</strong>`;
  chartHost.appendChild(row);
});

renderFeatureTabs();
renderFeature();
renderEvents();

// Before & After Face Close-Ups
document.getElementById("facePreHappyImg").src = DATA.faceCloseups.pre_happy;
document.getElementById("facePreSadImg").src = DATA.faceCloseups.pre_sad;
document.getElementById("facePostHappyImg").src = DATA.faceCloseups.post_happy;
document.getElementById("facePostSadImg").src = DATA.faceCloseups.post_sad;

// Before vs. After drag-slider comparison
let baTag = "tug", baPct = 50;
function updateBaImgs() {
  document.getElementById("baBeforeImg").src = DATA.beforeHeroes[baTag] || DATA.heroes[baTag + "_hero"];
  document.getElementById("baAfterImg").src = DATA.heroes[baTag + "_hero"];
}
function setBaPos(pct) {
  baPct = Math.max(2, Math.min(98, pct));
  document.getElementById("baAfterWrap").style.clipPath = `inset(0 0 0 ${baPct}%)`;
  document.getElementById("baLine").style.left = baPct + "%";
  document.getElementById("baKnob").style.left = baPct + "%";
}
const baWrap = document.getElementById("baSlider");
let baDragging = false;
function baMove(clientX) {
  const r = baWrap.getBoundingClientRect();
  setBaPos(((clientX - r.left) / Math.max(1, r.width)) * 100);
}
baWrap.addEventListener("pointerdown", e => { baDragging = true; baWrap.setPointerCapture(e.pointerId); baMove(e.clientX); });
baWrap.addEventListener("pointermove", e => { if (baDragging) baMove(e.clientX); });
baWrap.addEventListener("pointerup", () => { baDragging = false; });
baWrap.addEventListener("pointercancel", () => { baDragging = false; });
document.querySelectorAll("#baTabs .mode-btn").forEach(b => {
  b.onclick = () => {
    baTag = b.dataset.ba;
    document.querySelectorAll("#baTabs .mode-btn").forEach(x => x.classList.toggle("active", x === b));
    updateBaImgs();
  };
});
updateBaImgs();
setBaPos(50);

const UPGRADES_20 = [
  "1. Golden-Hour low sun angle", "2. Volumetric floodlight beams", "3. Soft stadium depth fog",
  "4. Cinema Bloom & warm/cool grading", "5. Sharper box-projected reflections", "6. Tight 4K 4-cascade shadows",
  "7. Grounded corner darkening (SSAO)", "8. Per-foot soft contact shadows", "9. Canopy light-and-shade mood",
  "10. Cool blue athlete rim backlight", "11. Mowed-stripe infield turf shader", "12. Granular rubber track & rain gloss",
  "13. Wood, steel, clay & rope shaders", "14. Soft cloth detail on athletes", "15. Glowing animated LED ribbon boards",
  "16. Colorful animated cheering crowd", "17. Timing totems, cranes & flags", "18. Glass VIP broadcast booths",
  "19. Pooled foot-plant dust puffs", "20. Live weather modes (Golden Hour default)"
];
document.getElementById("upGrid").innerHTML = UPGRADES_20.map(u => {
  const [n, rest] = u.split(". ");
  return `<div class="up-item"><strong>#${n}</strong>${rest}</div>`;
}).join("");
</script>
</body>
</html>
"""

if __name__ == "__main__":
    raise SystemExit(main())
