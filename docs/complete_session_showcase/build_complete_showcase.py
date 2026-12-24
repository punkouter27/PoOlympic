"""Build the standalone, plain-English interactive master showcase covering everything achieved
across the PoOlympics session:
  1. 4 New/Rebuilt Events + MuJoCo 4.2 + 20 Stadium Lighting Upgrades
  2. Live Facial Expressions & Pre/Post-Race Close-Ups (30/30 Audit Heatmap)
  3. Cross-Rig Victory Dance & Home Video-to-Dance Pipeline
  4. 20 Main Menu & Broadcast HUD Upgrades + Interactive HUD Simulator
  5. Grandpa Onboarding & 10-Hour Overnight Training Dashboard (real parsed logs)
  6. Filterable & Searchable "What Was Achieved" Feature Grid

Output: docs/complete_session_showcase/PoOlympic_Complete_Session_Showcase.html
Run with: Training\\.venv\\Scripts\\python.exe docs\\complete_session_showcase\\build_complete_showcase.py
"""

from __future__ import annotations

import base64
import io
import json
import re
from pathlib import Path

from PIL import Image

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
SESSION_MEDIA = ROOT / "docs" / "session_showcase" / "media"
FACE_MEDIA = ROOT / "docs" / "facial_expressions_showcase" / "media"
UI_MEDIA = ROOT / "docs" / "ui_redesign_showcase" / "media"
RUNS_DIR = ROOT / "Training" / "runs"
OUT_HTML = HERE / "PoOlympic_Complete_Session_Showcase.html"

MOODS = ["Neutral", "Happy", "Celebrate", "Sad", "Angry", "Hurt"]
ATHLETES = ["MATT", "ZOMBIE", "GRANDMA", "KIM", "TONG"]

MOOD_HELP = {
    "Neutral": "Calm focus between bursts — natural blinking and relaxed brows.",
    "Happy": "Big smile and raised cheeks when taking the lead, recovering from a wobble, or hyped before the gun.",
    "Celebrate": "Huge cheering grin with pulsing jaw movement right after winning a heat.",
    "Sad": "Dropped mouth corners and worried brows when nervous pre-race, falling behind, or losing.",
    "Angry": "Fierce brows pulled down during heavy pushing, sprinting, or tight head-to-head battles.",
    "Hurt": "Tight wince and squinting eyes during big body slams, steep tilts, or hard falls.",
}


def img_to_jpeg_uri(path: Path, max_w: int = 1040, quality: int = 82) -> str:
    if not path.exists():
        raise FileNotFoundError(f"Missing image: {path}")
    im = Image.open(path).convert("RGB")
    if im.width > max_w:
        nh = int(round(im.height * (max_w / im.width)))
        im = im.resize((max_w, nh), Image.Resampling.LANCZOS)
    buf = io.BytesIO()
    im.save(buf, format="JPEG", quality=quality, optimize=True)
    return "data:image/jpeg;base64," + base64.b64encode(buf.getvalue()).decode("ascii")


def gif_to_uri(path: Path) -> str:
    if not path.exists():
        raise FileNotFoundError(f"Missing GIF: {path}")
    return "data:image/gif;base64," + base64.b64encode(path.read_bytes()).decode("ascii")


def parse_training_log(log_path: Path, max_points: int = 38) -> dict:
    if not log_path.exists():
        raise FileNotFoundError(f"Missing training log: {log_path}")
    text = log_path.read_text(encoding="utf-8", errors="replace")
    blocks = re.split(r"#{10,}", text)
    raw = []
    for blk in blocks:
        m_it = re.search(r"Learning iteration\s+(\d+)/(\d+)", blk)
        if not m_it:
            continue
        it = int(m_it.group(1))
        total = int(m_it.group(2))
        m_rw = re.search(r"Mean reward:\s*(-?\d+(?:\.\d+)?)", blk)
        m_ep = re.search(r"Mean episode length:\s*(-?\d+(?:\.\d+)?)", blk)
        m_sp = re.search(r"Steps per second:\s*(\d+)", blk)
        if m_rw and m_ep:
            raw.append(
                {
                    "it": it,
                    "total": total,
                    "rw": float(m_rw.group(1)),
                    "ep": float(m_ep.group(1)),
                    "sps": int(m_sp.group(1)) if m_sp else 0,
                }
            )
    if not raw:
        raise ValueError(f"No training iterations parsed from {log_path}")
    raw.sort(key=lambda x: x["it"])
    # Deduplicate by iteration keeping last occurrence
    by_it = {p["it"]: p for p in raw}
    pts = [by_it[k] for k in sorted(by_it)]
    if len(pts) > max_points:
        idxs = sorted({round(i * (len(pts) - 1) / (max_points - 1)) for i in range(max_points)})
        sampled = [pts[i] for i in idxs]
    else:
        sampled = pts
    return {
        "count": len(pts),
        "first": pts[0],
        "last": pts[-1],
        "points": sampled,
    }


def main() -> None:
    # 1. Load live expression audit JSON
    expr_report_path = FACE_MEDIA / "expression_audit_report.json"
    if not expr_report_path.exists():
        raise FileNotFoundError(f"Missing {expr_report_path}")
    expr_report = json.loads(expr_report_path.read_text(encoding="utf-8"))

    # 2. Parse real Grandpa overnight training logs
    stage_specs = [
        (
            "p0_v1",
            "Stage 1 · Stand",
            "Learn to stand upright calmly without falling over.",
            1500,
            "done",
            "model_1499.pt",
        ),
        (
            "p0a_v1",
            "Stage 2 · Anchor",
            "Hold steady inside the starting box even when shoved.",
            600,
            "done",
            "model_599.pt",
        ),
        ("p1_v1", "Stage 3 · Run", "Build a smooth, steady elder running stride.", 2500, "done", "model_2499.pt"),
        (
            "p2_v1",
            "Stage 4 · Omni-Base",
            "Move forward, sideways, backward, and turn cleanly.",
            1800,
            "done",
            "model_1799.pt",
        ),
        (
            "p2_v2",
            "Stage 5 · Omni-Bands",
            "Handle wide speed ranges and sharper turns (paused at 10 h).",
            1200,
            "paused",
            "model_700.pt",
        ),
    ]
    grandpa_stages = []
    for key, label, desc, target_its, status, ckpt in stage_specs:
        parsed = parse_training_log(RUNS_DIR / f"{key}.log", max_points=38)
        grandpa_stages.append(
            {
                "key": key,
                "label": label,
                "desc": desc,
                "target": target_its,
                "status": status,
                "ckpt": ckpt,
                **parsed,
            }
        )

    curriculum_14 = [
        ("p0_v1", "Stand", "1,500", "done", "Done (1499/1500)"),
        ("p0a_v1", "Anchor", "600", "done", "Done (599/600)"),
        ("p1_v1", "Run", "2,500", "done", "Done (2499/2500)"),
        ("p2_v1", "Omni-Base", "1,800", "done", "Done (1799/1800)"),
        ("p2_v2", "Omni-Bands", "1,200", "paused", "62% (740/1200 · model_700.pt)"),
        ("p2_v3", "Omni-Bands2", "1,000", "queued", "Queued next"),
        ("p2_v4", "Omni-Turn2", "800", "queued", "Queued next"),
        ("pfl_v1", "Flight / Jump", "600", "queued", "Queued next"),
        ("pc2_v1", "Crawl2", "1,200", "queued", "Queued next"),
        ("pc3_v1", "Crawl3", "1,000", "queued", "Queued next"),
        ("pgu_v1", "Getup", "1,800", "queued", "Queued next"),
        ("pgup_v1", "Getup-Prone", "600", "queued", "Queued next"),
        ("ps15_v1", "Slope 15°", "800", "queued", "Queued next"),
        ("psumo_v1", "Sumo Ring-Out", "600", "queued", "Queued next"),
    ]

    # 3. Embed media (zero external URLs)
    uris = {
        # Events & Stadium
        "gif_tug": gif_to_uri(SESSION_MEDIA / "tug_action.gif"),
        "gif_sumo": gif_to_uri(SESSION_MEDIA / "sumo_action.gif"),
        "gif_seesaw": gif_to_uri(SESSION_MEDIA / "seesaw_action.gif"),
        "gif_hourglass": gif_to_uri(SESSION_MEDIA / "hourglass_action.gif"),
        "gif_grandpa": gif_to_uri(SESSION_MEDIA / "grandpa_action.gif"),
        "before_tug": img_to_jpeg_uri(SESSION_MEDIA / "before_tug_hero.png", max_w=1040, quality=82),
        "after_tug": img_to_jpeg_uri(SESSION_MEDIA / "tug_hero.png", max_w=1040, quality=82),
        "before_sumo": img_to_jpeg_uri(SESSION_MEDIA / "before_sumo_hero.png", max_w=1040, quality=82),
        "after_sumo": img_to_jpeg_uri(SESSION_MEDIA / "sumo_hero.png", max_w=1040, quality=82),
        "before_seesaw": img_to_jpeg_uri(SESSION_MEDIA / "before_seesaw_hero.png", max_w=1040, quality=82),
        "after_seesaw": img_to_jpeg_uri(SESSION_MEDIA / "seesaw_hero.png", max_w=1040, quality=82),
        "before_hourglass": img_to_jpeg_uri(SESSION_MEDIA / "before_hourglass_hero.png", max_w=1040, quality=82),
        "after_hourglass": img_to_jpeg_uri(SESSION_MEDIA / "hourglass_hero.png", max_w=1040, quality=82),
        "face_dance_still": img_to_jpeg_uri(SESSION_MEDIA / "face_post_happy.png", max_w=1040, quality=84),
        "grandpa_hero": img_to_jpeg_uri(SESSION_MEDIA / "grandpa_hero.png", max_w=960, quality=82),
        # Facial expressions
        "gif_lineup_moods": gif_to_uri(FACE_MEDIA / "lineup_moods.gif"),
        "gif_pre_happy": gif_to_uri(FACE_MEDIA / "live_pre_happy.gif"),
        "gif_pre_sad": gif_to_uri(FACE_MEDIA / "live_pre_sad.gif"),
        "gif_post_happy": gif_to_uri(FACE_MEDIA / "live_post_happy.gif"),
        "gif_post_sad": gif_to_uri(FACE_MEDIA / "live_post_sad.gif"),
        "still_pre_happy": img_to_jpeg_uri(FACE_MEDIA / "live_pre_happy_hero.png", max_w=960, quality=84),
        "still_pre_sad": img_to_jpeg_uri(FACE_MEDIA / "live_pre_sad_hero.png", max_w=960, quality=84),
        "still_post_happy": img_to_jpeg_uri(FACE_MEDIA / "live_post_happy_hero.png", max_w=960, quality=84),
        "still_post_sad": img_to_jpeg_uri(FACE_MEDIA / "live_post_sad_hero.png", max_w=960, quality=84),
        # UI & Victory Dance
        "gif_ui_tug": gif_to_uri(UI_MEDIA / "after_tug_hud.gif"),
        "gif_ui_close": gif_to_uri(UI_MEDIA / "after_closeup_autofade.gif"),
        "gif_ui_dance": gif_to_uri(UI_MEDIA / "after_victory_dance.gif"),
        "ui_before_menu": img_to_jpeg_uri(UI_MEDIA / "before_mainmenu.png", max_w=1040, quality=84),
        "ui_after_menu": img_to_jpeg_uri(UI_MEDIA / "after_mainmenu.png", max_w=1040, quality=84),
        "ui_before_tug": img_to_jpeg_uri(UI_MEDIA / "before_hud_tug.png", max_w=1040, quality=84),
        "ui_after_tug": img_to_jpeg_uri(UI_MEDIA / "after_hud_tug.png", max_w=1040, quality=84),
        "ui_before_close": img_to_jpeg_uri(UI_MEDIA / "before_hud_closeup.png", max_w=1040, quality=84),
        "ui_after_close": img_to_jpeg_uri(UI_MEDIA / "after_hud_closeup.png", max_w=1040, quality=84),
        "ui_dance_still": img_to_jpeg_uri(UI_MEDIA / "after_dance_f06.png", max_w=1040, quality=84),
    }

    achievements = [
        (
            "events",
            "4v4 Tug-of-War (MuJoCo 4.2)",
            "Replaced Platform Drop with random 4v4 teams pulling a sliding rope wrapped around capstan posts with realistic rope grip.",
        ),
        (
            "events",
            "Sumo Ring-Out",
            "Replaced 360 Turntable with an 8-athlete shrinking ring battle where bodies bump and shove until one champion remains.",
        ),
        (
            "events",
            "The Seesaw Bridge",
            "Replaced Crab Shuffle with a tilting balance plank that tips live as runners sprint and collide across it.",
        ),
        (
            "events",
            "The Hourglass Chokepoint",
            "Replaced Gust Gauntlet with a funnel track that squeezes all 8 athletes together through a tight middle gap.",
        ),
        (
            "events",
            "Faster Under-10-Min Full Meet",
            "Fixed all 16 events to run unattended with chained ELO ratings, each finishing under 30 seconds (under 10 min total).",
        ),
        (
            "stadium",
            "20 Stadium Realism Upgrades",
            "Added richer sunlight, deeper shadows, brighter sky atmosphere, upgraded turf/track materials, and clearer arena depth.",
        ),
        (
            "stadium",
            "Before/After Arena Comparison",
            "Every rebuilt arena gained visibly stronger contrast, cleaner markings, and more cinematic lighting.",
        ),
        (
            "faces",
            "Pre- & Post-Race Face Close-Ups",
            "Cameras automatically zoom in on hyped/nervous faces before heats and celebrating/disappointed faces afterward.",
        ),
        (
            "faces",
            "30/30 Live Mood Verification",
            "All 5 active athletes naturally triggered Neutral, Happy, Celebrate, Sad, Angry, and Hurt across 6 live heats with zero errors.",
        ),
        (
            "faces",
            "Dynamic Reaction Rules",
            "Close calls trigger Hurt, wobbles saved into leads trigger Happy, heavy shoves trigger Angry, and winners pulse Celebrate.",
        ),
        (
            "dance",
            "Cross-Rig Victory Dance System",
            "Winners celebrate automatically with full-body arm swings and chest bounce while keeping their Celebrate face.",
        ),
        (
            "dance",
            "Home Video-to-Dance Pipeline",
            "Turn any short phone dance clip into a smoothed 3D animation ready to drop into Unity for every athlete body.",
        ),
        (
            "dance",
            "Starter 'victory_groove' Clip",
            "Built and verified a 90-frame dance clip and baked Blender 5.2 FBX already dancing in live Tug-of-War heats.",
        ),
        (
            "hud",
            "Fullscreen Glass HUD Docks",
            "Replaced heavy solid black bars with see-through frosted glass so the stadium runs edge-to-edge.",
        ),
        (
            "hud",
            "Close-Up Auto-Fade",
            "HUD bars and countdown numbers step out of the way automatically whenever a camera zooms into an athlete's face.",
        ),
        (
            "hud",
            "Live 4v4 Tug-of-War Flag Bar",
            "Replaced truncated text with a real Blue vs. Red team bar, all 8 chips, and a sliding gold flag.",
        ),
        (
            "hud",
            "Streamlined Main Menu (10 Upgrades)",
            "Grouped athletes and lanes in one glass box, added Shuffle/Undo pills, category highlight chips, and a sleek Event Details card.",
        ),
        (
            "hud",
            "100% Layout & Zero-Scroll Verified",
            "Passed all 22 EditMode layout/token/safety checks across 11 phone and PC screen sizes.",
        ),
        (
            "grandpa",
            "Grandpa Character & Physics Ready",
            "Imported Grandpa (1.70 m, 74 kg 'Steady Elder'), built his physics body, contract, and 14-stage training plan.",
        ),
        (
            "grandpa",
            "10-Hour Overnight Training Done",
            "Upgraded Warp to 1.20.1, ran 7,140 iterations cleanly on RTX 2060, finishing Stand, Anchor, Run, and Omni-Base + 62% of Omni-Bands.",
        ),
    ]

    html = f"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<title>PoOlympics — Complete Session Showcase</title>
<style>
  :root {{
    --bg: #070b14;
    --panel: rgba(15, 22, 40, 0.90);
    --card: rgba(23, 33, 56, 0.84);
    --border: rgba(255, 255, 255, 0.14);
    --gold: #ffd84a;
    --cyan: #78dcff;
    --green: #5ae294;
    --orange: #f59e0b;
    --red: #ff584c;
    --blue: #3898ff;
    --pink: #ce60a0;
    --fg: #f0f4fa;
    --soft: #b2c0d8;
    --muted: #7f90ae;
  }}
  * {{ box-sizing: border-box; }}
  html {{ scroll-behavior: smooth; }}
  body {{
    margin: 0;
    font-family: "Segoe UI", system-ui, -apple-system, Roboto, sans-serif;
    background: radial-gradient(circle at 12% 0%, #192b54 0%, var(--bg) 48%, #04070d 100%);
    color: var(--fg);
    line-height: 1.52;
  }}
  .wrap {{ max-width: 1200px; margin: 0 auto; padding: 24px 18px 72px; }}

  /* Sticky chapter nav */
  .nav {{
    position: sticky;
    top: 10px;
    z-index: 50;
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
    align-items: center;
    padding: 10px 14px;
    margin-bottom: 18px;
    background: rgba(9, 14, 26, 0.88);
    backdrop-filter: blur(10px);
    border: 1px solid var(--border);
    border-radius: 999px;
    box-shadow: 0 12px 32px rgba(0, 0, 0, 0.45);
  }}
  .nav-brand {{ font-weight: 800; color: var(--gold); margin-right: 6px; font-size: 13.5px; letter-spacing: 0.04em; }}
  .nav a {{
    text-decoration: none;
    color: var(--soft);
    font-size: 12.5px;
    font-weight: 600;
    padding: 5px 11px;
    border-radius: 999px;
    transition: background 0.15s, color 0.15s;
  }}
  .nav a:hover {{ background: rgba(120, 220, 255, 0.18); color: #fff; }}

  .hero {{
    border: 1px solid var(--border);
    border-top: 3px solid var(--gold);
    background: linear-gradient(135deg, rgba(22, 36, 66, 0.94), rgba(8, 13, 24, 0.94));
    border-radius: 20px;
    padding: 32px 34px;
    box-shadow: 0 24px 64px rgba(0, 0, 0, 0.48);
  }}
  .eyebrow {{
    display: inline-block;
    font-size: 11.5px;
    font-weight: 800;
    letter-spacing: 0.12em;
    text-transform: uppercase;
    color: #091220;
    background: var(--gold);
    padding: 4px 11px;
    border-radius: 999px;
    margin-bottom: 12px;
  }}
  h1 {{ margin: 0 0 10px; font-size: clamp(28px, 4.2vw, 44px); letter-spacing: -0.02em; line-height: 1.12; }}
  .lead {{ margin: 0; color: var(--soft); font-size: 16px; max-width: 820px; }}
  .kpis {{
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(165px, 1fr));
    gap: 12px;
    margin-top: 22px;
  }}
  .kpi {{
    background: rgba(7, 12, 22, 0.72);
    border: 1px solid var(--border);
    border-radius: 13px;
    padding: 14px 15px;
  }}
  .kpi strong {{ display: block; font-size: 24px; color: var(--gold); line-height: 1.15; }}
  .kpi span {{ font-size: 12.5px; color: var(--soft); }}

  section {{
    margin-top: 28px;
    background: var(--panel);
    border: 1px solid var(--border);
    border-radius: 20px;
    padding: 26px 26px;
    box-shadow: 0 14px 40px rgba(0, 0, 0, 0.36);
    scroll-margin-top: 72px;
  }}
  .chap-tag {{
    display: inline-block;
    font-size: 11px;
    font-weight: 800;
    letter-spacing: 0.1em;
    text-transform: uppercase;
    color: var(--cyan);
    margin-bottom: 6px;
  }}
  h2 {{ margin: 0 0 6px; font-size: 24px; letter-spacing: -0.015em; }}
  h3 {{ margin: 0 0 6px; font-size: 17px; }}
  .sub {{ margin: 0 0 16px; color: var(--soft); font-size: 14.5px; max-width: 860px; }}

  .tabs {{ display: flex; flex-wrap: wrap; gap: 8px; margin-bottom: 14px; }}
  .tab {{
    cursor: pointer;
    border: 1px solid var(--border);
    background: var(--card);
    color: var(--soft);
    padding: 8px 14px;
    border-radius: 999px;
    font-size: 13px;
    font-weight: 600;
    transition: transform 0.12s, background 0.15s, color 0.15s;
  }}
  .tab:hover {{ transform: translateY(-1px); color: var(--fg); }}
  .tab.active {{ background: var(--cyan); color: #081220; border-color: var(--cyan); }}
  .tab.gold.active {{ background: var(--gold); color: #081220; border-color: var(--gold); }}

  .qbtn {{
    cursor: pointer;
    border: 1px solid var(--border);
    background: rgba(8, 13, 24, 0.85);
    color: var(--fg);
    border-radius: 8px;
    padding: 6px 11px;
    font-size: 12.5px;
    font-weight: 600;
  }}
  .qbtn:hover, .qbtn.active {{ border-color: var(--gold); color: var(--gold); }}

  .explorer-grid {{
    display: grid;
    grid-template-columns: 1.55fr 1fr;
    gap: 18px;
    align-items: start;
  }}
  @media (max-width: 880px) {{ .explorer-grid {{ grid-template-columns: 1fr; }} }}
  .stage {{
    position: relative;
    border-radius: 14px;
    overflow: hidden;
    border: 1px solid var(--border);
    background: #050810;
    aspect-ratio: 16 / 9;
  }}
  .stage img {{ width: 100%; height: 100%; object-fit: cover; display: block; }}
  .pin {{
    position: absolute;
    width: 28px;
    height: 28px;
    margin: -14px 0 0 -14px;
    border-radius: 999px;
    border: 2px solid #fff;
    background: var(--gold);
    color: #091220;
    font-weight: 800;
    font-size: 13px;
    cursor: pointer;
    box-shadow: 0 3px 12px rgba(0, 0, 0, 0.6);
    display: none;
    align-items: center;
    justify-content: center;
  }}
  .pin.show {{ display: flex; }}
  .pin.selected {{ background: var(--cyan); transform: scale(1.18); }}
  .note-card {{
    background: var(--card);
    border: 1px solid var(--border);
    border-radius: 14px;
    padding: 16px 18px;
  }}
  .note-list {{ display: grid; gap: 8px; margin-top: 12px; }}
  .note-item {{
    cursor: pointer;
    padding: 10px 12px;
    border-radius: 10px;
    border: 1px solid transparent;
    background: rgba(8, 13, 24, 0.62);
    font-size: 13px;
    color: var(--soft);
  }}
  .note-item strong {{ color: var(--fg); }}
  .note-item.selected {{ border-color: var(--cyan); background: rgba(120, 220, 255, 0.12); color: var(--fg); }}

  /* Before / After drag slider (reusable) */
  .compare-box {{
    position: relative;
    width: 100%;
    aspect-ratio: 16 / 9;
    overflow: hidden;
    border-radius: 14px;
    border: 1px solid var(--border);
    background: #060911;
    user-select: none;
    touch-action: none;
  }}
  .compare-box img {{
    position: absolute;
    inset: 0;
    width: 100%;
    height: 100%;
    object-fit: cover;
    pointer-events: none;
  }}
  .compare-after-wrap {{ position: absolute; inset: 0; overflow: hidden; clip-path: inset(0 0 0 50%); }}
  .compare-handle {{
    position: absolute; top: 0; bottom: 0; left: 50%; width: 3px;
    background: var(--gold); transform: translateX(-1.5px);
    box-shadow: 0 0 18px rgba(255, 216, 74, 0.85); cursor: ew-resize;
  }}
  .compare-knob {{
    position: absolute; top: 50%; left: 50%; transform: translate(-50%, -50%);
    width: 40px; height: 40px; border-radius: 999px;
    background: var(--gold); color: #0b1220; font-weight: 800; font-size: 15px;
    display: flex; align-items: center; justify-content: center;
    box-shadow: 0 4px 20px rgba(0, 0, 0, 0.55);
  }}
  .badge-corner {{
    position: absolute; top: 12px; padding: 4px 10px; border-radius: 999px;
    font-size: 11.5px; font-weight: 800; letter-spacing: 0.06em;
    background: rgba(8, 12, 22, 0.82); border: 1px solid var(--border); pointer-events: none;
  }}
  .badge-before {{ left: 12px; color: var(--soft); }}
  .badge-after {{ right: 12px; color: var(--gold); border-color: rgba(255, 216, 74, 0.45); }}
  .compare-controls {{
    display: flex; flex-wrap: wrap; justify-content: space-between; align-items: center;
    gap: 10px; margin-top: 10px; color: var(--soft); font-size: 13.5px;
  }}

  .divider {{ height: 1px; background: rgba(255,255,255,0.1); margin: 24px 0; }}

  /* Heatmap table */
  .table-wrap {{ overflow-x: auto; }}
  table.heat {{ width: 100%; border-collapse: separate; border-spacing: 6px; font-size: 13px; }}
  table.heat th {{ color: var(--soft); font-weight: 700; padding: 6px 8px; text-align: center; }}
  table.heat th.rowh {{ text-align: left; color: var(--fg); }}
  td.cell {{
    cursor: pointer;
    text-align: center;
    border-radius: 10px;
    padding: 10px 8px;
    font-weight: 700;
    border: 1px solid rgba(255,255,255,0.1);
    transition: transform 0.1s, border-color 0.12s;
  }}
  td.cell:hover, td.cell.selected {{ transform: scale(1.04); border-color: var(--gold); }}
  .heat-detail {{
    margin-top: 10px;
    padding: 12px 14px;
    border-radius: 12px;
    background: var(--card);
    border: 1px solid var(--border);
    border-left: 4px solid var(--green);
    font-size: 13.5px;
    color: var(--soft);
  }}
  .heat-detail strong {{ color: var(--fg); }}

  /* Pipeline diagram */
  .pipeline {{
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(210px, 1fr));
    gap: 12px;
    margin-top: 18px;
  }}
  .pipe-step {{
    cursor: pointer;
    background: var(--card);
    border: 1px solid var(--border);
    border-top: 3px solid var(--cyan);
    border-radius: 14px;
    padding: 14px 15px;
    transition: transform 0.12s, border-color 0.15s;
  }}
  .pipe-step:hover, .pipe-step.selected {{ transform: translateY(-2px); border-color: var(--gold); }}
  .pipe-num {{ font-size: 11px; font-weight: 800; color: var(--gold); letter-spacing: 0.08em; }}
  .pipe-step h4 {{ margin: 4px 0 6px; font-size: 15px; }}
  .pipe-step p {{ margin: 0; font-size: 13px; color: var(--soft); }}

  /* Live HUD simulator */
  .sim-screen {{
    position: relative;
    border-radius: 16px;
    overflow: hidden;
    border: 1px solid var(--border);
    aspect-ratio: 16 / 9;
    background: linear-gradient(180deg, #1b3661 0%, #2a558f 34%, #2d6f44 58%, #8f3e32 76%, #6a2c23 100%);
    display: flex; flex-direction: column; justify-content: space-between;
  }}
  .sim-center {{ position: absolute; inset: 0; display: flex; align-items: center; justify-content: center; pointer-events: none; }}
  .sim-actor {{
    background: rgba(10, 16, 30, 0.42); backdrop-filter: blur(4px);
    border: 1px solid rgba(255,255,255,0.22); padding: 12px 20px; border-radius: 14px;
    font-weight: 700; font-size: 17px;
  }}
  .sim-top, .sim-bot {{
    position: relative; z-index: 2; background: rgba(9, 13, 24, 0.64);
    backdrop-filter: blur(8px); padding: 10px 16px; transition: opacity 0.25s;
  }}
  .sim-top {{ border-bottom: 1px solid rgba(255,255,255,0.16); }}
  .sim-bot {{ border-top: 1px solid rgba(255,255,255,0.16); }}
  .sim-row {{ display: flex; justify-content: space-between; align-items: center; gap: 8px; }}
  .sim-pill {{ padding: 4px 9px; border-radius: 8px; font-size: 11.5px; font-weight: 700; background: rgba(20,29,48,0.82); border: 1px solid rgba(255,255,255,0.16); }}
  .sim-standings {{ margin-top: 7px; background: rgba(14,20,36,0.82); border: 1px solid rgba(255,255,255,0.14); border-radius: 9px; padding: 6px 10px; font-size: 12.5px; }}
  .sim-tug {{ margin-top: 7px; display: none; align-items: center; gap: 10px; background: rgba(14,20,36,0.86); border: 1px solid rgba(255,255,255,0.16); border-radius: 9px; padding: 7px 12px; }}
  .sim-track {{ position: relative; flex: 1; height: 14px; border-radius: 999px; background: linear-gradient(90deg, rgba(56,152,255,0.45) 0 50%, rgba(255,88,76,0.45) 50% 100%); border: 1px solid rgba(255,255,255,0.2); }}
  .sim-flag {{ position: absolute; top: -4px; width: 14px; height: 22px; margin-left: -7px; border-radius: 4px; background: var(--gold); border: 1px solid #fff; left: 50%; transition: left 0.1s; }}
  .sim-story {{ display: flex; justify-content: space-between; align-items: center; padding: 7px 12px; background: rgba(14,20,36,0.86); border: 1px solid rgba(255,255,255,0.16); border-left: 5px solid var(--green); border-radius: 9px; font-size: 13px; }}
  .sim-match {{
    position: absolute; z-index: 4; inset: 15% 16%; background: rgba(14,20,36,0.82);
    backdrop-filter: blur(8px); border: 2px solid rgba(255,216,74,0.45); border-radius: 14px;
    padding: 14px 18px; display: none; flex-direction: column; justify-content: space-between;
  }}
  .sim-fade {{ transition: opacity 0.25s; }}
  .sim-screen.closeup .sim-fade {{ opacity: 0; }}
  .sim-screen.tug .sim-standings {{ display: none; }}
  .sim-screen.tug .sim-tug {{ display: flex; }}
  .sim-screen.match .sim-fade {{ opacity: 0; }}
  .sim-screen.match .sim-match {{ display: flex; }}

  /* Two-col helper & Grandpa chart */
  .two-col {{ display: grid; grid-template-columns: 1fr 1.6fr; gap: 18px; align-items: start; }}
  @media (max-width: 880px) {{ .two-col {{ grid-template-columns: 1fr; }} }}
  .profile-card {{
    background: var(--card); border: 1px solid var(--border); border-radius: 14px; overflow: hidden;
  }}
  .profile-card img {{ width: 100%; aspect-ratio: 16 / 10; object-fit: cover; display: block; }}
  .profile-body {{ padding: 14px 16px; font-size: 13.5px; color: var(--soft); }}
  .stat-row {{ display: flex; justify-content: space-between; padding: 5px 0; border-bottom: 1px solid rgba(255,255,255,0.07); }}
  .stat-row strong {{ color: var(--fg); }}

  .chart-card {{
    background: var(--card); border: 1px solid var(--border); border-radius: 14px; padding: 16px 18px;
  }}
  svg.curve {{ width: 100%; height: 250px; display: block; background: rgba(7, 12, 22, 0.72); border-radius: 10px; border: 1px solid rgba(255,255,255,0.08); }}
  .curr-grid {{
    display: grid; grid-template-columns: repeat(auto-fill, minmax(170px, 1fr)); gap: 9px; margin-top: 14px;
  }}
  .curr-tile {{
    background: rgba(8, 13, 24, 0.78); border: 1px solid var(--border); border-radius: 11px; padding: 10px 12px; font-size: 12.5px;
  }}
  .curr-tile.done {{ border-left: 4px solid var(--green); }}
  .curr-tile.paused {{ border-left: 4px solid var(--gold); }}
  .curr-tile.queued {{ border-left: 4px solid var(--muted); opacity: 0.76; }}
  .curr-tile strong {{ display: block; color: var(--fg); font-size: 13.5px; }}
  .curr-tile span {{ color: var(--soft); }}

  /* Mini GIF pair */
  .gif-pair {{ display: grid; grid-template-columns: repeat(auto-fit, minmax(280px, 1fr)); gap: 14px; margin-top: 16px; }}
  .gif-tile {{ background: var(--card); border: 1px solid var(--border); border-radius: 13px; overflow: hidden; }}
  .gif-tile img {{ width: 100%; aspect-ratio: 16 / 9; object-fit: cover; display: block; }}
  .gif-tile div {{ padding: 10px 13px; font-size: 13px; color: var(--soft); }}
  .gif-tile strong {{ color: var(--fg); display: block; margin-bottom: 2px; }}

  /* Feature Grid */
  .filter-bar {{ display: flex; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 10px; margin-bottom: 14px; }}
  .search {{
    background: rgba(8, 13, 24, 0.85); border: 1px solid var(--border); color: var(--fg);
    border-radius: 999px; padding: 8px 14px; font-size: 13.5px; min-width: 240px;
  }}
  .feat-grid {{ display: grid; grid-template-columns: repeat(auto-fill, minmax(270px, 1fr)); gap: 12px; }}
  .feat-card {{
    background: var(--card); border: 1px solid var(--border); border-radius: 13px; padding: 14px 15px;
    display: flex; flex-direction: column; gap: 6px;
  }}
  .feat-badge {{
    align-self: flex-start; font-size: 11px; font-weight: 800; padding: 2px 8px; border-radius: 999px;
    background: rgba(120, 220, 255, 0.16); color: var(--cyan); text-transform: uppercase; letter-spacing: 0.05em;
  }}
  .feat-card p {{ margin: 0; font-size: 13px; color: var(--soft); }}

  footer {{ text-align: center; color: var(--muted); font-size: 12.5px; margin-top: 28px; }}
</style>
</head>
<body>
<div class="wrap">
  <nav class="nav" aria-label="Chapter navigation">
    <span class="nav-brand">PoOlympics Guide</span>
    <a href="#events">1. Events &amp; Stadium</a>
    <a href="#faces">2. Faces (30/30)</a>
    <a href="#dance">3. Victory Dance</a>
    <a href="#hud">4. Menu &amp; HUD</a>
    <a href="#grandpa">5. Grandpa Training</a>
    <a href="#grid">6. Full Checklist</a>
  </nav>

  <header class="hero">
    <div class="eyebrow">PoOlympics · Complete Session Interactive Guide</div>
    <h1>Everything Built &amp; Upgraded — Explained Simply</h1>
    <p class="lead">
      From four exciting head-to-head events and a brighter stadium, to expressive faces before and after every race,
      home-video victory dances, a sleek glass HUD, and Grandpa's 10-hour overnight training run — explore every single
      upgrade below using live Unity recordings, drag sliders, and real training charts.
    </p>
    <div class="kpis">
      <div class="kpi"><strong>4 Events</strong><span>New &amp; rebuilt contact arenas</span></div>
      <div class="kpi"><strong>20 Visual</strong><span>Stadium lighting &amp; sky upgrades</span></div>
      <div class="kpi"><strong>30 / 30</strong><span>Live mood triggers verified</span></div>
      <div class="kpi"><strong>1 Dance</strong><span>Cross-rig winner celebration live</span></div>
      <div class="kpi"><strong>20 UI / HUD</strong><span>Streamlined glass menu &amp; bars</span></div>
      <div class="kpi"><strong>7,140 Its</strong><span>Grandpa overnight training run</span></div>
    </div>
  </header>

  <!-- CHAPTER 1: EVENTS & STADIUM -->
  <section id="events">
    <span class="chap-tag">Chapter 1</span>
    <h2>4 New Colliding Events &amp; 20 Stadium Lighting Upgrades</h2>
    <p class="sub">
      We swapped out older solo/passive events for four lively, bump-and-shove competitions powered by MuJoCo 4.2 —
      then brightened the entire stadium with richer skies, crisper shadows, and sharper arena contrast.
    </p>

    <div class="tabs" id="eventTabs">
      <button class="tab active" data-ev="tug">4v4 Tug-of-War</button>
      <button class="tab" data-ev="sumo">Sumo Ring-Out</button>
      <button class="tab" data-ev="seesaw">The Seesaw Bridge</button>
      <button class="tab" data-ev="hourglass">Hourglass Chokepoint</button>
    </div>
    <div class="explorer-grid">
      <div class="stage">
        <img id="evImg" src="{uris["gif_tug"]}" alt="Event action" />
        <button class="pin" id="evPin1">1</button>
        <button class="pin" id="evPin2">2</button>
        <button class="pin" id="evPin3">3</button>
      </div>
      <div class="note-card">
        <div class="tabs" style="margin-bottom:10px">
          <button class="qbtn active" id="evModeGif">Animated GIF</button>
          <button class="qbtn" id="evModePin">Annotated Snapshot</button>
        </div>
        <h3 id="evTitle">4v4 Tug-of-War</h3>
        <p id="evDesc" style="margin:0;color:var(--soft);font-size:13.5px">Randomly teamed Blue vs. Red squads pull a sliding flag across the center line using realistic rope wrap friction.</p>
        <div class="note-list" id="evNotes"></div>
      </div>
    </div>

    <div class="divider"></div>
    <h3>Stadium Lighting — Before vs. After (Drag to Compare)</h3>
    <p class="sub" style="margin-bottom:12px">Slide the gold handle across any of the four rebuilt arenas to see the lighting, shadow, and material upgrades side by side.</p>
    <div class="tabs" id="stadTabs">
      <button class="tab gold active" data-st="tug">4v4 Tug-of-War</button>
      <button class="tab gold" data-st="sumo">Sumo Ring-Out</button>
      <button class="tab gold" data-st="seesaw">Seesaw Bridge</button>
      <button class="tab gold" data-st="hourglass">Hourglass Chokepoint</button>
    </div>
    <div class="compare-box" id="stadBox" tabindex="0">
      <img id="stadBefore" src="{uris["before_tug"]}" alt="Before lighting upgrades" />
      <div class="compare-after-wrap" id="stadAfterWrap">
        <img id="stadAfter" src="{uris["after_tug"]}" alt="After lighting upgrades" />
      </div>
      <div class="compare-handle" id="stadHandle"><div class="compare-knob">↔</div></div>
      <div class="badge-corner badge-before">BEFORE</div>
      <div class="badge-corner badge-after">AFTER</div>
    </div>
    <div class="compare-controls">
      <span id="stadCap">Brighter directional sunlight, deeper contact shadows, and richer track/team pad colors.</span>
      <div class="tabs" style="margin:0">
        <button class="qbtn" data-spos="0">Before</button>
        <button class="qbtn" data-spos="50">50 / 50</button>
        <button class="qbtn" data-spos="100">After</button>
      </div>
    </div>
  </section>

  <!-- CHAPTER 2: FACIAL EXPRESSIONS -->
  <section id="faces">
    <span class="chap-tag">Chapter 2</span>
    <h2>Live Facial Expressions &amp; Race Close-Ups (30 / 30 Verified)</h2>
    <p class="sub">
      Before every race the camera peeks at who feels hyped or nervous — and during the action every athlete reacts
      naturally to shoves, wobbles, saves, wins, and losses. All 5 active athletes hit all 6 moods across 6 live heats.
    </p>

    <div class="tabs" id="faceTabs">
      <button class="tab active" data-fc="lineup">All 6 Moods Lineup</button>
      <button class="tab" data-fc="pre_happy">Pre-Race Happy</button>
      <button class="tab" data-fc="pre_sad">Pre-Race Nervous</button>
      <button class="tab" data-fc="post_happy">Post-Race Happy</button>
      <button class="tab" data-fc="post_sad">Post-Race Sad</button>
    </div>
    <div class="explorer-grid">
      <div class="stage">
        <img id="faceImg" src="{uris["gif_lineup_moods"]}" alt="Facial expression preview" />
        <button class="pin" id="facePin1">1</button>
        <button class="pin" id="facePin2">2</button>
      </div>
      <div class="note-card">
        <div class="tabs" style="margin-bottom:10px">
          <button class="qbtn active" id="faceModeGif">Animated GIF</button>
          <button class="qbtn" id="faceModePin">Close-Up Still</button>
        </div>
        <h3 id="faceTitle">All 6 Moods Lineup</h3>
        <p id="faceDesc" style="margin:0;color:var(--soft);font-size:13.5px">Neutral, Happy, Celebrate, Sad, Angry, and Hurt — cycling live on the full athlete roster.</p>
        <div class="note-list" id="faceNotes"></div>
      </div>
    </div>

    <div class="divider"></div>
    <h3>Live Audit Heatmap — 5 Athletes × 6 Moods (Zero Zeros!)</h3>
    <p class="sub" style="margin-bottom:10px">Numbers show how many times each athlete naturally displayed each mood during 6 real event heats. Click any square to read how it triggers.</p>
    <div class="table-wrap"><table class="heat" id="heatTable"></table></div>
    <div class="heat-detail" id="heatDetail">Click any colored cell above to inspect how that athlete's expression triggered during real gameplay.</div>
  </section>

  <!-- CHAPTER 3: VICTORY DANCE -->
  <section id="dance">
    <span class="chap-tag">Chapter 3</span>
    <h2>Victory Dance &amp; Home Video-to-Dance Pipeline</h2>
    <p class="sub">
      Winners now celebrate automatically with a full-body victory dance right after crossing the finish line —
      and we built a free, local Python + Blender tool that turns a 5-second phone video into a dance any athlete can perform.
    </p>
    <div class="explorer-grid">
      <div class="stage">
        <img id="danceImg" src="{uris["gif_ui_dance"]}" alt="Winner performing victory dance" />
      </div>
      <div class="note-card">
        <div class="tabs" style="margin-bottom:10px">
          <button class="qbtn active" id="dModeGif">Live Winner GIF</button>
          <button class="qbtn" id="dModeStill">Grandma &amp; Matt Photo</button>
          <button class="qbtn" id="dModeHud">HUD Result Frame</button>
        </div>
        <h3>Built &amp; Verified in Live Heats</h3>
        <p style="margin:0 0 10px;color:var(--soft);font-size:13.5px">
          In real Tug-of-War verification, the winner automatically blended smoothly into <strong>victory_groove</strong>
          (14 animated bones, ~62° arm swing) while keeping their cheering <strong>Celebrate</strong> face — and losers never dance.
        </p>
        <div class="note-item selected"><strong>Starter Clip Ready:</strong> 90-frame groove loop baked into both Unity JSON and Blender 5.2 FBX so new dances drop straight in.</div>
      </div>
    </div>

    <div class="pipeline" id="pipeGrid">
      <div class="pipe-step selected" data-pipe="0"><div class="pipe-num">STEP 1</div><h4>Film a Short Clip</h4><p>Record 5 seconds of a fun celebration dance on any phone in good lighting.</p></div>
      <div class="pipe-step" data-pipe="1"><div class="pipe-num">STEP 2</div><h4>Track Body Points</h4><p>Our free local Python tool maps shoulders, elbows, hips, and knees into 3D angles.</p></div>
      <div class="pipe-step" data-pipe="2"><div class="pipe-num">STEP 3</div><h4>Smooth &amp; Fit</h4><p>Filters jitter and maps limb directions so tall, short, or toddler bodies never twist weirdly.</p></div>
      <div class="pipe-step" data-pipe="3"><div class="pipe-num">STEP 4</div><h4>Drop Into Unity</h4><p>The new editor importer saves it under VictoryDances so heat winners celebrate automatically.</p></div>
    </div>
    <div class="heat-detail" id="pipeDetail" style="border-left-color:var(--cyan);margin-top:12px">
      <strong>Step 1 — Film a Short Clip:</strong> Keep your full body in frame for 3–8 seconds against a calm background. Zero paid software or cloud uploads required.
    </div>
  </section>

  <!-- CHAPTER 4: UI & HUD -->
  <section id="hud">
    <span class="chap-tag">Chapter 4</span>
    <h2>20 Main Menu &amp; Broadcast HUD Upgrades</h2>
    <p class="sub">
      Heavy black bars are gone. The stadium fills the entire screen behind see-through frosted glass strips, the Main Menu
      groups athletes and lanes neatly, and close-ups automatically fade out clutter so faces shine.
    </p>

    <div class="tabs" id="uiTabs">
      <button class="tab gold active" data-ui="menu">Main Menu</button>
      <button class="tab gold" data-ui="tug">4v4 Tug-of-War HUD</button>
      <button class="tab gold" data-ui="close">Close-Up Auto-Fade</button>
    </div>
    <div class="compare-box" id="uiBox" tabindex="0">
      <img id="uiBefore" src="{uris["ui_before_menu"]}" alt="UI Before" />
      <div class="compare-after-wrap" id="uiAfterWrap">
        <img id="uiAfter" src="{uris["ui_after_menu"]}" alt="UI After" />
      </div>
      <div class="compare-handle" id="uiHandle"><div class="compare-knob">↔</div></div>
      <div class="badge-corner badge-before">BEFORE</div>
      <div class="badge-corner badge-after">AFTER</div>
    </div>
    <div class="compare-controls">
      <span id="uiCap">Grouped Lineup Zone, Category Highlight chips, Shuffle/Undo pills, sleek Event Details card, and a clean 1-line bottom bar.</span>
      <div class="tabs" style="margin:0">
        <button class="qbtn" data-upos="0">Before</button>
        <button class="qbtn" data-upos="50">50 / 50</button>
        <button class="qbtn" data-upos="100">After</button>
      </div>
    </div>

    <div class="gif-pair">
      <div class="gif-tile"><img src="{uris["gif_ui_tug"]}" alt="Live Tug-of-War HUD GIF" /><div><strong>Live 4v4 Tug-of-War Scorebar</strong>All 8 athletes and a sliding gold flag replace truncated text.</div></div>
      <div class="gif-tile"><img src="{uris["gif_ui_close"]}" alt="Close-up auto-fade GIF" /><div><strong>Smooth Close-Up Auto-Fade</strong>Standings fade away and countdown pills move off athletes' faces.</div></div>
    </div>

    <div class="divider"></div>
    <h3>Interactive HUD Mode Simulator</h3>
    <div class="tabs" id="simTabs">
      <button class="tab active" data-mode="race">Live Race</button>
      <button class="tab" data-mode="tug">4v4 Tug-of-War</button>
      <button class="tab" data-mode="closeup">Face Close-Up</button>
      <button class="tab" data-mode="match">See-Through Match Card</button>
    </div>
    <div class="sim-screen" id="simScreen">
      <div class="sim-center"><div class="sim-actor" id="simActor">Fullscreen 3D Stadium &amp; Athletes</div></div>
      <div class="sim-top">
        <div class="sim-row">
          <div><strong id="simEv">HOURGLASS CHOKEPOINT</strong><br/><small id="simSub" style="color:var(--soft)">E02 · Live Heat</small></div>
          <div style="display:flex;gap:6px;align-items:center">
            <span class="sim-pill">⏸</span><span class="sim-pill">1×</span><span class="sim-pill">TV</span>
            <strong style="color:var(--gold);font-size:17px" id="simClock">08.45 s</strong>
          </div>
        </div>
        <div class="sim-standings sim-fade">1 · KIM (steady) &nbsp;|&nbsp; 2 · MATT (+0.18 m) &nbsp;|&nbsp; 3 · GRANDMA (+0.41 m) &nbsp;<span style="color:var(--cyan)">8 ▼</span></div>
        <div class="sim-tug sim-fade">
          <strong style="color:var(--blue)">BLUE</strong>
          <div class="sim-track"><div class="sim-flag" id="simFlag"></div></div>
          <strong style="color:var(--red)">RED</strong>
        </div>
      </div>
      <div class="sim-match">
        <strong style="color:var(--gold)">FINAL RESULTS — See-Through Glass Card</strong>
        <div style="font-size:13px">🥇 1 · GRANDMA (WIN) &nbsp;·&nbsp; 🥈 2 · MATT (WIN) &nbsp;·&nbsp; 🥉 3 · KIM (WIN)</div>
        <div style="display:flex;justify-content:flex-end;gap:8px">
          <span class="sim-pill" style="background:var(--gold);color:#091220">Replay</span>
          <span class="sim-pill" style="background:var(--green);color:#091220">OK</span>
        </div>
      </div>
      <div class="sim-bot">
        <div class="sim-story sim-fade" id="simStory">
          <span><strong id="simWho">KIM</strong> &nbsp;<span class="sim-pill" id="simTag" style="background:var(--cyan);color:#091220">LEADER</span></span>
          <strong id="simSpeed">3.8 m/s</strong>
        </div>
      </div>
    </div>
    <div id="flagCtrl" style="display:none;margin-top:10px;font-size:13.5px;color:var(--soft);align-items:center;gap:10px">
      Drag rope flag: <input type="range" id="flagSlider" min="-100" max="100" value="18" /> <strong id="flagLbl" style="color:var(--gold)">RED +0.47 m</strong>
    </div>
  </section>

  <!-- CHAPTER 5: GRANDPA TRAINING -->
  <section id="grandpa">
    <span class="chap-tag">Chapter 5</span>
    <h2>Grandpa Onboarding &amp; 10-Hour Overnight Training Results</h2>
    <p class="sub">
      We imported Grandpa, built his custom &ldquo;Steady Elder&rdquo; physics profile, upgraded Warp to 1.20.1,
      and ran a 10-hour unattended training session on the RTX 2060 (<strong>7,140 total iterations</strong>, zero crashes).
      Every number on the chart below comes straight from his real overnight logs.
    </p>
    <div class="two-col">
      <div class="profile-card">
        <img src="{uris["gif_grandpa"]}" alt="Grandpa character preview GIF" />
        <div class="profile-body">
          <h3 style="color:var(--gold);margin-bottom:8px">GRANDPA — Steady Elder</h3>
          <div class="stat-row"><span>Height / Weight</span><strong>1.70 m · 74 kg</strong></div>
          <div class="stat-row"><span>Running Style</span><strong>8° gentle stoop, wide base</strong></div>
          <div class="stat-row"><span>Overnight Run</span><strong>22:39 → 08:39 (10 h exact)</strong></div>
          <div class="stat-row"><span>Stages Completed</span><strong>4 done + 62% of Stage 5</strong></div>
          <div class="stat-row"><span>Unity Status</span><strong>Ready to export &amp; unlock</strong></div>
        </div>
      </div>
      <div class="chart-card">
        <div style="display:flex;flex-wrap:wrap;justify-content:space-between;align-items:center;gap:8px;margin-bottom:10px">
          <h3 style="margin:0">Real Overnight Learning Curves</h3>
          <div class="tabs" style="margin:0">
            <button class="qbtn active" id="metricRw">Skill Score (Reward)</button>
            <button class="qbtn" id="metricEp">Balance Time (max 1000)</button>
          </div>
        </div>
        <div class="tabs" id="stageTabs" style="margin-bottom:10px"></div>
        <svg class="curve" id="curveSvg" viewBox="0 0 640 250" role="img" aria-label="Grandpa training learning curve"></svg>
        <div class="heat-detail" id="stageDetail" style="margin-top:10px;border-left-color:var(--gold)"></div>
      </div>
    </div>
    <h3 style="margin-top:18px">14-Stage Training Roadmap</h3>
    <div class="curr-grid" id="currGrid"></div>
  </section>

  <!-- CHAPTER 6: FULL CHECKLIST -->
  <section id="grid">
    <span class="chap-tag">Chapter 6</span>
    <h2>Complete Session Checklist — What Was Achieved</h2>
    <p class="sub">Filter by area or search any keyword to review every improvement achieved across the session.</p>
    <div class="filter-bar">
      <div class="tabs" id="featTabs" style="margin:0">
        <button class="tab gold active" data-f="all">All ({len(achievements)})</button>
        <button class="tab gold" data-f="events">Events</button>
        <button class="tab gold" data-f="stadium">Stadium</button>
        <button class="tab gold" data-f="faces">Faces</button>
        <button class="tab gold" data-f="dance">Dance</button>
        <button class="tab gold" data-f="hud">Menu &amp; HUD</button>
        <button class="tab gold" data-f="grandpa">Grandpa</button>
      </div>
      <input class="search" id="featSearch" type="search" placeholder="Search achievements…" />
    </div>
    <div class="feat-grid" id="featGrid"></div>
  </section>

  <footer>Built from real Unity screenshots, live audit JSON, and Grandpa's overnight RTX 2060 training logs · Zero external links · 100% offline.</footer>
</div>

<script>
const EVENTS = {{
  tug: {{
    title: "4v4 Tug-of-War (MuJoCo 4.2)",
    desc: "Randomly teamed Blue vs. Red squads pull a sliding center flag using realistic capstan rope wrap friction.",
    gif: "{uris["gif_tug"]}",
    still: "{uris["after_tug"]}",
    pins: [
      {{ x: 50, y: 50, title: "Sliding Center Flag", text: "Pull the knot past your team's win line to take the heat." }},
      {{ x: 30, y: 58, title: "Blue Squad (West)", text: "Four randomly assigned athletes dig in using improved foot grip." }},
      {{ x: 70, y: 58, title: "Red Squad (East)", text: "Opposing squad pulls back through wrapped rope tension posts." }}
    ]
  }},
  sumo: {{
    title: "Sumo Ring-Out",
    desc: "All 8 athletes jostle inside a shrinking circular ring — bump rivals off the edge to survive until the end.",
    gif: "{uris["gif_sumo"]}",
    still: "{uris["after_sumo"]}",
    pins: [
      {{ x: 50, y: 52, title: "Shrinking Arena", text: "The ring tightens steadily so nobody can hide from collisions." }},
      {{ x: 36, y: 46, title: "Body-to-Body Shoves", text: "Real contact physics let heavyweights and toddlers trade wild bumps." }},
      {{ x: 76, y: 66, title: "Ring-Out Edge", text: "Cross the outer boundary and you're immediately eliminated." }}
    ]
  }},
  seesaw: {{
    title: "The Seesaw Bridge",
    desc: "A giant balancing plank tips back and forth live under the weight of all 8 racing athletes.",
    gif: "{uris["gif_seesaw"]}",
    still: "{uris["after_seesaw"]}",
    pins: [
      {{ x: 50, y: 56, title: "Live Center Pivot", text: "Too many runners on one side tilts the whole bridge steeply." }},
      {{ x: 32, y: 48, title: "Pack Collisions", text: "Athletes bump shoulders trying to keep their balance uphill." }},
      {{ x: 74, y: 44, title: "Finish Sprint", text: "Reach the far platform fast without sliding off the plank." }}
    ]
  }},
  hourglass: {{
    title: "The Hourglass Chokepoint",
    desc: "A wide sprint lane funnels all 8 runners into one tight gap, guaranteeing hilarious shoulder-to-shoulder traffic jams.",
    gif: "{uris["gif_hourglass"]}",
    still: "{uris["after_hourglass"]}",
    pins: [
      {{ x: 50, y: 52, title: "Narrow Middle Squeeze", text: "Funnel walls force everyone through the same tight doorway." }},
      {{ x: 24, y: 60, title: "Wide Sprint Start", text: "Clean launch straight into the converging crowd." }},
      {{ x: 78, y: 50, title: "Breakout Straight", text: "Survivors burst back out to race to the finish line." }}
    ]
  }}
}};

const STADIUM = {{
  tug: {{ before: "{uris["before_tug"]}", after: "{uris["after_tug"]}", cap: "Brighter sunlight, crisp team pad colors, and stronger contact shadows on the track." }},
  sumo: {{ before: "{uris["before_sumo"]}", after: "{uris["after_sumo"]}", cap: "Sharper ring markings and stronger depth separation around the shrinking arena." }},
  seesaw: {{ before: "{uris["before_seesaw"]}", after: "{uris["after_seesaw"]}", cap: "Clearer plank highlights and richer sky/shadow contrast under the tilting bridge." }},
  hourglass: {{ before: "{uris["before_hourglass"]}", after: "{uris["after_hourglass"]}", cap: "Higher-contrast funnel walls and vivid turf lighting for easier crowd reading." }}
}};

const FACES = {{
  lineup: {{
    title: "All 6 Moods Lineup",
    desc: "Every athlete swaps smoothly between Neutral, Happy, Celebrate, Sad, Angry, and Hurt.",
    gif: "{uris["gif_lineup_moods"]}",
    still: "{uris["still_pre_happy"]}",
    pins: [
      {{ x: 50, y: 42, title: "Readable 3D Faces", text: "Smiles, frowns, brow angles, and jaw motion combine for expressive silhouettes." }},
      {{ x: 50, y: 82, title: "Works on Every Body", text: "Same mood presets drive Matt, Zombie, Grandma, Kim, Tong, and Grandpa." }}
    ]
  }},
  pre_happy: {{
    title: "Pre-Race Happy Close-Up",
    desc: "Before the countdown hits zero, hyped athletes grin right into the camera.",
    gif: "{uris["gif_pre_happy"]}",
    still: "{uris["still_pre_happy"]}",
    pins: [
      {{ x: 50, y: 45, title: "Direct Eye Contact", text: "The camera lines up cleanly in front of the athlete with soft key lighting." }},
      {{ x: 50, y: 88, title: "Clear Mood Tag", text: "HUD shows HYPED · HAPPY calmly along the bottom bar." }}
    ]
  }},
  pre_sad: {{
    title: "Pre-Race Nervous / Sad",
    desc: "Other runners feel the pressure before the start gun and glance nervously at the track.",
    gif: "{uris["gif_pre_sad"]}",
    still: "{uris["still_pre_sad"]}",
    pins: [
      {{ x: 50, y: 48, title: "Worried Brows & Frown", text: "Dropped mouth corners and raised inner brows read clearly from close range." }},
      {{ x: 50, y: 88, title: "Story Contrast", text: "Gives every heat personality before the action even starts." }}
    ]
  }},
  post_happy: {{
    title: "Post-Race Happy / Celebrate",
    desc: "Winners cheer with wide grins, pulsing jaw motion, and their new victory dance.",
    gif: "{uris["gif_post_happy"]}",
    still: "{uris["still_post_happy"]}",
    pins: [
      {{ x: 50, y: 44, title: "Peak Joy Expression", text: "Smile and jaw shapes drive an unmistakable winning cheer." }},
      {{ x: 50, y: 80, title: "Dance + Face Together", text: "Pairs naturally with arms raised overhead during Result." }}
    ]
  }},
  post_sad: {{
    title: "Post-Race Disappointed / Sad",
    desc: "Runners who fall short react with honest disappointment after the finish line.",
    gif: "{uris["gif_post_sad"]}",
    still: "{uris["still_post_sad"]}",
    pins: [
      {{ x: 50, y: 46, title: "Honest Defeat Reaction", text: "Frown and tired posture tell the story without needing text clutter." }},
      {{ x: 50, y: 88, title: "Auto-Faded Chrome", text: "Clean framing lets viewers enjoy the post-race reaction." }}
    ]
  }}
}};

const UI_CMP = {{
  menu: {{ before: "{uris["ui_before_menu"]}", after: "{uris["ui_after_menu"]}", cap: "Grouped Lineup Zone, Category Highlight chips, Shuffle/Undo pills, sleek Event Details card, and a clean 1-line bottom bar." }},
  tug: {{ before: "{uris["ui_before_tug"]}", after: "{uris["ui_after_tug"]}", cap: "Fullscreen stadium behind frosted glass docks, live 4v4 Blue vs. Red flag bar replacing truncated text, and desktop watch controls." }},
  close: {{ before: "{uris["ui_before_close"]}", after: "{uris["ui_after_close"]}", cap: "Heavy bars and standings fade smoothly away during face close-ups so the athlete's expression and countdown stay completely clear." }}
}};

const PIPE_TEXT = [
  "<strong>Step 1 — Film a Short Clip:</strong> Keep your full body in frame for 3–8 seconds against a calm background. Zero paid software or cloud uploads required.",
  "<strong>Step 2 — Track Body Points:</strong> Our free local Python script reads key joint positions frame by frame using MediaPipe Tasks pose tracking.",
  "<strong>Step 3 — Smooth &amp; Fit:</strong> Applies Savitzky-Golay smoothing to remove jitter and matches limb directions so short, tall, or toddler bodies never twist awkwardly.",
  "<strong>Step 4 — Drop Into Unity:</strong> The new VictoryDanceImporter menu converts dance FBX/JSON files into VictoryDances so winners celebrate automatically."
];

const EXPR_REPORT = {json.dumps(expr_report)};
const MOODS = {json.dumps(MOODS)};
const ATHLETES = {json.dumps(ATHLETES)};
const MOOD_HELP = {json.dumps(MOOD_HELP)};
const GRANDPA_STAGES = {json.dumps(grandpa_stages)};
const CURRICULUM = {json.dumps(curriculum_14)};
const ACHIEVEMENTS = {json.dumps([{"cat": c, "title": t, "desc": d} for c, t, d in achievements])};

// Reusable compare slider wiring
function setupSlider(boxId, afterId, handleId, beforeImgId, afterImgId, capId, data, tabSel, attr, posAttr) {{
  let pos = 50, drag = false;
  const box = document.getElementById(boxId);
  const aw = document.getElementById(afterId);
  const hd = document.getElementById(handleId);
  function setPos(p) {{
    pos = Math.max(0, Math.min(100, p));
    aw.style.clipPath = `inset(0 0 0 ${{pos}}%)`;
    hd.style.left = pos + '%';
  }}
  function move(e) {{
    const r = box.getBoundingClientRect();
    const cx = e.touches ? e.touches[0].clientX : e.clientX;
    setPos(((cx - r.left) / r.width) * 100);
  }}
  box.addEventListener('pointerdown', e => {{ drag = true; box.setPointerCapture(e.pointerId); move(e); }});
  box.addEventListener('pointermove', e => {{ if (drag) move(e); }});
  box.addEventListener('pointerup', () => {{ drag = false; }});
  box.addEventListener('keydown', e => {{
    if (e.key === 'ArrowLeft') setPos(pos - 5);
    if (e.key === 'ArrowRight') setPos(pos + 5);
  }});
  document.querySelectorAll(tabSel).forEach(btn => {{
    btn.addEventListener('click', () => {{
      document.querySelectorAll(tabSel).forEach(b => b.classList.remove('active'));
      btn.classList.add('active');
      const d = data[btn.dataset[attr]];
      document.getElementById(beforeImgId).src = d.before;
      document.getElementById(afterImgId).src = d.after;
      document.getElementById(capId).textContent = d.cap;
      setPos(50);
    }});
  }});
  document.querySelectorAll(`[${{posAttr}}]`).forEach(btn => {{
    btn.addEventListener('click', () => setPos(Number(btn.getAttribute(posAttr))));
  }});
}}
setupSlider('stadBox','stadAfterWrap','stadHandle','stadBefore','stadAfter','stadCap',STADIUM,'#stadTabs .tab','st','data-spos');
setupSlider('uiBox','uiAfterWrap','uiHandle','uiBefore','uiAfter','uiCap',UI_CMP,'#uiTabs .tab','ui','data-upos');

// Chapter 1: Event Explorer
let evKey = 'tug', evMode = 'gif', evPin = 0;
function renderEv() {{
  const d = EVENTS[evKey];
  document.getElementById('evImg').src = evMode === 'gif' ? d.gif : d.still;
  document.getElementById('evTitle').textContent = d.title;
  document.getElementById('evDesc').textContent = d.desc;
  document.getElementById('evModeGif').classList.toggle('active', evMode === 'gif');
  document.getElementById('evModePin').classList.toggle('active', evMode === 'pin');
  [0,1,2].forEach(i => {{
    const p = document.getElementById('evPin' + (i+1));
    p.classList.toggle('show', evMode === 'pin');
    p.classList.toggle('selected', i === evPin);
    p.style.left = d.pins[i].x + '%';
    p.style.top = d.pins[i].y + '%';
    p.onclick = () => {{ evPin = i; renderEv(); }};
  }});
  const nl = document.getElementById('evNotes');
  nl.innerHTML = d.pins.map((p,i) => `<div class="note-item ${{i===evPin?'selected':''}}" data-i="${{i}}"><strong>${{i+1}}. ${{p.title}}</strong><br/>${{p.text}}</div>`).join('');
  nl.querySelectorAll('.note-item').forEach(el => el.onclick = () => {{ evMode = 'pin'; evPin = Number(el.dataset.i); renderEv(); }});
}}
document.querySelectorAll('#eventTabs .tab').forEach(b => b.onclick = () => {{
  document.querySelectorAll('#eventTabs .tab').forEach(x => x.classList.remove('active'));
  b.classList.add('active'); evKey = b.dataset.ev; evPin = 0; renderEv();
}});
document.getElementById('evModeGif').onclick = () => {{ evMode = 'gif'; renderEv(); }};
document.getElementById('evModePin').onclick = () => {{ evMode = 'pin'; renderEv(); }};
renderEv();

// Chapter 2: Face Explorer & Heatmap
let fcKey = 'lineup', fcMode = 'gif', fcPin = 0;
function renderFace() {{
  const d = FACES[fcKey];
  document.getElementById('faceImg').src = fcMode === 'gif' ? d.gif : d.still;
  document.getElementById('faceTitle').textContent = d.title;
  document.getElementById('faceDesc').textContent = d.desc;
  document.getElementById('faceModeGif').classList.toggle('active', fcMode === 'gif');
  document.getElementById('faceModePin').classList.toggle('active', fcMode === 'pin');
  [0,1].forEach(i => {{
    const p = document.getElementById('facePin' + (i+1));
    p.classList.toggle('show', fcMode === 'pin');
    p.classList.toggle('selected', i === fcPin);
    p.style.left = d.pins[i].x + '%';
    p.style.top = d.pins[i].y + '%';
    p.onclick = () => {{ fcPin = i; renderFace(); }};
  }});
  const nl = document.getElementById('faceNotes');
  nl.innerHTML = d.pins.map((p,i) => `<div class="note-item ${{i===fcPin?'selected':''}}" data-i="${{i}}"><strong>${{i+1}}. ${{p.title}}</strong><br/>${{p.text}}</div>`).join('');
  nl.querySelectorAll('.note-item').forEach(el => el.onclick = () => {{ fcMode = 'pin'; fcPin = Number(el.dataset.i); renderFace(); }});
}}
document.querySelectorAll('#faceTabs .tab').forEach(b => b.onclick = () => {{
  document.querySelectorAll('#faceTabs .tab').forEach(x => x.classList.remove('active'));
  b.classList.add('active'); fcKey = b.dataset.fc; fcPin = 0; renderFace();
}});
document.getElementById('faceModeGif').onclick = () => {{ fcMode = 'gif'; renderFace(); }};
document.getElementById('faceModePin').onclick = () => {{ fcMode = 'pin'; renderFace(); }};
renderFace();

const ht = document.getElementById('heatTable');
ht.innerHTML = '<tr><th class="rowh">Athlete</th>' + MOODS.map(m => `<th>${{m}}</th>`).join('') + '</tr>' +
  ATHLETES.map(a => {{
    const counts = EXPR_REPORT.athletes[a].counts;
    return `<tr><th class="rowh">${{a}}</th>` + MOODS.map(m => {{
      const v = counts[m];
      const alpha = Math.min(0.85, 0.16 + Math.log1p(v) * 0.18).toFixed(2);
      return `<td class="cell" data-a="${{a}}" data-m="${{m}}" data-v="${{v}}" style="background:rgba(90,226,148,${{alpha}});color:#fff">${{v}}</td>`;
    }}).join('') + '</tr>';
  }}).join('');
ht.querySelectorAll('td.cell').forEach(td => td.onclick = () => {{
  ht.querySelectorAll('td.cell').forEach(x => x.classList.remove('selected'));
  td.classList.add('selected');
  const {{a,m,v}} = td.dataset;
  document.getElementById('heatDetail').innerHTML = `<strong>${{a}} · ${{m}} (${{v}} live triggers across 6 heats):</strong> ${{MOOD_HELP[m]}}`;
}});

// Chapter 3: Dance media & pipeline
document.getElementById('dModeGif').onclick = e => {{
  document.getElementById('danceImg').src = "{uris["gif_ui_dance"]}";
  document.querySelectorAll('#dance .qbtn').forEach(x => x.classList.remove('active')); e.target.classList.add('active');
}};
document.getElementById('dModeStill').onclick = e => {{
  document.getElementById('danceImg').src = "{uris["face_dance_still"]}";
  document.querySelectorAll('#dance .qbtn').forEach(x => x.classList.remove('active')); e.target.classList.add('active');
}};
document.getElementById('dModeHud').onclick = e => {{
  document.getElementById('danceImg').src = "{uris["ui_dance_still"]}";
  document.querySelectorAll('#dance .qbtn').forEach(x => x.classList.remove('active')); e.target.classList.add('active');
}};
document.querySelectorAll('.pipe-step').forEach(card => card.onclick = () => {{
  document.querySelectorAll('.pipe-step').forEach(x => x.classList.remove('selected'));
  card.classList.add('selected');
  document.getElementById('pipeDetail').innerHTML = PIPE_TEXT[Number(card.dataset.pipe)];
}});

// Chapter 4: HUD Simulator
const SIM = {{
  race: {{ cls: '', actor: 'Fullscreen 3D Stadium & Runners', ev: 'HOURGLASS CHOKEPOINT', sub: 'E02 · Live Heat', clock: '08.45 s', who: 'KIM', tag: 'LEADER', col: 'var(--cyan)', brd: 'var(--green)', spd: '3.8 m/s' }},
  tug: {{ cls: 'tug', actor: '4v4 Teams Pulling the Capstan Rope', ev: '4v4 TUG-OF-WAR', sub: 'E11 · MuJoCo 4.2 Capstan', clock: '04.20 s', who: 'MATT', tag: 'SURGING', col: 'var(--gold)', brd: 'var(--gold)', spd: '1.9 m/s' }},
  closeup: {{ cls: 'closeup', actor: 'Unobstructed Face Close-Up (Smile / Nervous)', ev: '4v4 TUG-OF-WAR', sub: 'E11 · Pre-Race Close-Up', clock: '00.00 s', who: 'KIM', tag: 'HAPPY', col: 'var(--green)', brd: 'var(--green)', spd: '0.0 m/s' }},
  match: {{ cls: 'match', actor: 'Dancing Winner Visible Behind Card', ev: '4v4 TUG-OF-WAR', sub: 'E11 · Final Result', clock: '11.30 s', who: 'GRANDMA', tag: 'WINNER', col: 'var(--green)', brd: 'var(--green)', spd: '0.0 m/s' }}
}};
document.querySelectorAll('#simTabs .tab').forEach(b => b.onclick = () => {{
  document.querySelectorAll('#simTabs .tab').forEach(x => x.classList.remove('active'));
  b.classList.add('active');
  const m = SIM[b.dataset.mode];
  document.getElementById('simScreen').className = 'sim-screen ' + m.cls;
  document.getElementById('simActor').textContent = m.actor;
  document.getElementById('simEv').textContent = m.ev;
  document.getElementById('simSub').textContent = m.sub;
  document.getElementById('simClock').textContent = m.clock;
  document.getElementById('simWho').textContent = m.who;
  const tg = document.getElementById('simTag'); tg.textContent = m.tag; tg.style.background = m.col;
  document.getElementById('simStory').style.borderLeftColor = m.brd;
  document.getElementById('simSpeed').textContent = m.spd;
  document.getElementById('flagCtrl').style.display = b.dataset.mode === 'tug' ? 'inline-flex' : 'none';
}});
const fs = document.getElementById('flagSlider');
function updFlag() {{
  const v = Number(fs.value);
  document.getElementById('simFlag').style.left = (50 + v * 0.45) + '%';
  const m = (Math.abs(v) / 100 * 2.6).toFixed(2);
  document.getElementById('flagLbl').textContent = v < -2 ? `BLUE +${{m}} m` : v > 2 ? `RED +${{m}} m` : 'CENTER 0.00 m';
}}
fs.oninput = updFlag; updFlag();

// Chapter 5: Grandpa SVG Learning Curve Chart
let stIdx = 0, metric = 'rw';
const stTabs = document.getElementById('stageTabs');
stTabs.innerHTML = GRANDPA_STAGES.map((s,i) => `<button class="tab ${{i===0?'active':''}}" data-si="${{i}}">${{s.label}}</button>`).join('');
stTabs.querySelectorAll('.tab').forEach(b => b.onclick = () => {{
  stTabs.querySelectorAll('.tab').forEach(x => x.classList.remove('active'));
  b.classList.add('active'); stIdx = Number(b.dataset.si); renderCurve();
}});
document.getElementById('metricRw').onclick = () => {{ metric = 'rw'; document.getElementById('metricRw').classList.add('active'); document.getElementById('metricEp').classList.remove('active'); renderCurve(); }};
document.getElementById('metricEp').onclick = () => {{ metric = 'ep'; document.getElementById('metricEp').classList.add('active'); document.getElementById('metricRw').classList.remove('active'); renderCurve(); }};

function renderCurve() {{
  const s = GRANDPA_STAGES[stIdx];
  const pts = s.points;
  const W = 640, H = 250, pl = 52, pr = 20, pt = 22, pb = 34;
  const vals = pts.map(p => p[metric]);
  let mn = Math.min(...vals), mx = Math.max(...vals);
  if (metric === 'ep') {{ mn = Math.max(0, Math.min(mn, 0)); mx = Math.max(mx, 1000); }}
  const pad = Math.max(1, (mx - mn) * 0.08);
  mn -= metric === 'ep' ? 0 : pad; mx += pad;
  const xMax = Math.max(s.target, s.last.it);
  const X = it => pl + (it / Math.max(1, xMax)) * (W - pl - pr);
  const Y = v => pt + (1 - (v - mn) / Math.max(1e-6, mx - mn)) * (H - pt - pb);
  const path = pts.map((p,i) => `${{i===0?'M':'L'}}${{X(p.it).toFixed(1)}},${{Y(p[metric]).toFixed(1)}}`).join(' ');
  const area = `${{path}} L${{X(pts[pts.length-1].it).toFixed(1)}},${{H-pb}} L${{X(pts[0].it).toFixed(1)}},${{H-pb}} Z`;
  const col = metric === 'rw' ? '#ffd84a' : '#5ae294';
  const fillCol = metric === 'rw' ? 'rgba(255,216,74,0.16)' : 'rgba(90,226,148,0.16)';
  const yTicks = [0, 0.5, 1].map(t => {{
    const v = mn + t * (mx - mn);
    const y = Y(v).toFixed(1);
    return `<line x1="${{pl}}" y1="${{y}}" x2="${{W-pr}}" y2="${{y}}" stroke="rgba(255,255,255,0.08)" />
            <text x="${{pl-8}}" y="${{Number(y)+4}}" fill="#9db0ce" font-size="11" text-anchor="end">${{v.toFixed(0)}}</text>`;
  }}).join('');
  const dots = pts.filter((_,i) => i % 4 === 0 || i === pts.length - 1)
    .map(p => `<circle cx="${{X(p.it).toFixed(1)}}" cy="${{Y(p[metric]).toFixed(1)}}" r="3.5" fill="${{col}}"><title>Iter ${{p.it}}: ${{p[metric].toFixed(2)}}</title></circle>`).join('');
  document.getElementById('curveSvg').innerHTML = `
    ${{yTicks}}
    <path d="${{area}}" fill="${{fillCol}}" />
    <path d="${{path}}" fill="none" stroke="${{col}}" stroke-width="2.8" stroke-linejoin="round" stroke-linecap="round" />
    ${{dots}}
    <text x="${{pl}}" y="${{H-10}}" fill="#9db0ce" font-size="11">Iter 0</text>
    <text x="${{W-pr}}" y="${{H-10}}" fill="#9db0ce" font-size="11" text-anchor="end">Target ${{xMax}}</text>
    <text x="${{W/2}}" y="15" fill="#e8eef8" font-size="12" font-weight="700" text-anchor="middle">${{s.label}} — ${{metric==='rw'?'Skill Score (Mean Reward)':'Time Staying Upright (Mean Episode Length)'}}</text>
  `;
  document.getElementById('stageDetail').innerHTML = `
    <strong>${{s.label}} (${{s.key}}):</strong> ${{s.desc}}<br/>
    Start: <strong>${{s.first.rw.toFixed(1)}} reward / ${{s.first.ep.toFixed(0)}} ep len</strong> →
    Latest (iter ${{s.last.it}}/${{s.target}}): <strong>${{s.last.rw.toFixed(2)}} reward / ${{s.last.ep.toFixed(1)}} ep len</strong> ·
    Saved checkpoint: <code>${{s.ckpt}}</code> · Speed: <strong>${{s.last.sps.toLocaleString()}} steps/s</strong>
  `;
}}
renderCurve();

document.getElementById('currGrid').innerHTML = CURRICULUM.map(([k,n,its,st,lbl]) =>
  `<div class="curr-tile ${{st}}"><strong>${{n}}</strong><span>${{its}} its · ${{lbl}}</span></div>`
).join('');

// Chapter 6: Filterable Feature Grid
let fScope = 'all';
const fg = document.getElementById('featGrid');
const fSearch = document.getElementById('featSearch');
function renderFeats() {{
  const q = fSearch.value.trim().toLowerCase();
  const list = ACHIEVEMENTS.filter(a => (fScope === 'all' || a.cat === fScope) && (!q || (a.title + ' ' + a.desc).toLowerCase().includes(q)));
  fg.innerHTML = list.map(a => `<article class="feat-card"><span class="feat-badge">${{a.cat}}</span><h3>${{a.title}}</h3><p>${{a.desc}}</p></article>`).join('');
}}
document.querySelectorAll('#featTabs .tab').forEach(b => b.onclick = () => {{
  document.querySelectorAll('#featTabs .tab').forEach(x => x.classList.remove('active'));
  b.classList.add('active'); fScope = b.dataset.f; renderFeats();
}});
fSearch.oninput = renderFeats;
renderFeats();
</script>
</body>
</html>
"""
    OUT_HTML.write_text(html, encoding="utf-8")
    ext_urls = re.findall(r"https?://", html)
    data_uris = re.findall(r"data:image/(?:jpeg|gif|png);base64,", html)
    print(f"[done] Wrote {OUT_HTML} ({OUT_HTML.stat().st_size / (1024 * 1024):.2f} MB)")
    print(f"[check] external_urls={len(ext_urls)}, embedded_data_uris={len(data_uris)}")
    for s in grandpa_stages:
        print(
            f"[grandpa] {s['key']}: parsed={s['count']} pts (sampled={len(s['points'])}), "
            f"last=it {s['last']['it']}/{s['target']}, rw={s['last']['rw']:.2f}, ep={s['last']['ep']:.2f}"
        )


if __name__ == "__main__":
    main()
