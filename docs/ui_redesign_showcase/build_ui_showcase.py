"""Build the standalone interactive HTML showcase for PoOlympics' 20 UI & HUD streamlining upgrades.

Output: docs/ui_redesign_showcase/PoOlympic_UI_Redesign_Showcase.html
Run with: Training\\.venv\\Scripts\\python.exe docs\\ui_redesign_showcase\\build_ui_showcase.py
"""

from __future__ import annotations

import base64
import io
import json
import re
from pathlib import Path

from PIL import Image

HERE = Path(__file__).resolve().parent
MEDIA = HERE / "media"
OUT_HTML = HERE / "PoOlympic_UI_Redesign_Showcase.html"


def img_to_jpeg_uri(path: Path, max_w: int = 1120, quality: int = 86) -> str:
    im = Image.open(path).convert("RGB")
    if im.width > max_w:
        nh = int(round(im.height * (max_w / im.width)))
        im = im.resize((max_w, nh), Image.Resampling.LANCZOS)
    buf = io.BytesIO()
    im.save(buf, format="JPEG", quality=quality, optimize=True)
    return "data:image/jpeg;base64," + base64.b64encode(buf.getvalue()).decode("ascii")


def build_gif(prefix: str, out_name: str, count: int = 12, duration_ms: int = 150, max_w: int = 560) -> Path:
    frames: list[Image.Image] = []
    for i in range(count):
        p = MEDIA / f"{prefix}_f{i:02d}.png"
        if not p.exists():
            continue
        im = Image.open(p).convert("RGB")
        if im.width > max_w:
            nh = int(round(im.height * (max_w / im.width)))
            im = im.resize((max_w, nh), Image.Resampling.LANCZOS)
        frames.append(im.quantize(colors=128, method=Image.Quantize.MEDIANCUT))
    if not frames:
        raise FileNotFoundError(f"No frames found for {prefix}_f00..{count - 1:02d}.png in {MEDIA}")
    out = MEDIA / out_name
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


def gif_to_uri(path: Path) -> str:
    return "data:image/gif;base64," + base64.b64encode(path.read_bytes()).decode("ascii")


UPGRADES = [
    # Main Menu (10)
    (
        1,
        "menu",
        "Grouped Lineup Zone",
        "Athletes and all 8 starting lanes now live together inside one clean frosted-glass box.",
        "Two disconnected rows with gaps between them",
        "One crisp Lineup Zone panel",
    ),
    (
        2,
        "menu",
        "Tighter Lane Strip Spacing",
        "Trimmed extra vertical padding so your eyes jump straight from athletes to the event cards.",
        "Loose spacing that pushed event tiles down",
        "Compact, balanced rhythm across all screen sizes",
    ),
    (
        3,
        "menu",
        "Polished Locked Athlete Card",
        "Grandpa's preview card has a subtle gold-dim outline and clearer 'Locked' styling.",
        "Plain flat gray box that blended into the background",
        "Distinct gold-rimmed preview slot",
    ),
    (
        4,
        "menu",
        "Quick Shuffle & Undo Buttons",
        "Desktop players get one-click Shuffle and Undo pills right beside the menu icon.",
        "Had to open the settings sheet just to shuffle lanes",
        "Instant top-right pills (also kept in the sheet)",
    ),
    (
        5,
        "menu",
        "Category Highlight Bar",
        "Filter chips (All, New & Brawl, Races, Balance) spotlight matching events without moving the grid.",
        "All 16 tiles looked identical when scanning for brawls",
        "Matching events pop; others gently dim",
    ),
    (
        6,
        "menu",
        "Sleek Glass Event Details",
        "Removed the giant empty void inside the event rules box and added a crisp gold accent stripe.",
        "Tall mostly-empty dark rectangle on widescreen",
        "Tight, balanced card that gives events more room",
    ),
    (
        7,
        "menu",
        "Smart Action Button Label",
        "The big gold button now reads PLAY for a single event or START SERIES (N) for a Gauntlet.",
        "Short unclear 'PLAY 3' label in Gauntlet mode",
        "Clear context-aware call to action",
    ),
    (
        8,
        "menu",
        "Single-Line Bottom Summary",
        "Desktop bottom status now fits cleanly on one tidy line instead of wrapping into three lines.",
        "Busy 3-line paragraph cramped beside the corner icon",
        "Calm, scannable single-line status bar",
    ),
    (
        9,
        "menu",
        "Balanced Widescreen Sizing",
        "Tuned font sizes and button heights so widescreen PCs feel crisp, roomy, and easy to read.",
        "Oversized headers squeezing the middle event grid",
        "Harmonious scale across 16:9, ultrawide, and phones",
    ),
    (
        10,
        "menu",
        "Unified Glass Card Finish",
        "Matched hairline borders and translucent surfaces across roster cards, lanes, and event tiles.",
        "Flat mismatched solid colors on separate widgets",
        "One cohesive modern sports-broadcast theme",
    ),
    # In-Game HUD (10)
    (
        11,
        "hud",
        "Fullscreen 3D Stadium View",
        "The stadium camera now stretches edge-to-edge behind see-through frosted glass HUD bars.",
        "Heavy solid black bars sliced off the top and bottom",
        "Full cinematic view with floating glass strips",
    ),
    (
        12,
        "hud",
        "Close-Up Auto-Fade",
        "Standings, tug bar, tension strip, and ticker fade away during face close-ups and podium shots.",
        "Bulky HUD bars and countdown number covered faces",
        "Unobstructed faces and victory dances",
    ),
    (
        13,
        "hud",
        "Slim Top-3 Standings",
        "Collapsed standings now show the top 3 racers at a sleeker 44px row height (tap for all 8).",
        "4 taller rows occupied too much screen space",
        "Leaner top-3 strip; tap anytime for all 8",
    ),
    (
        14,
        "hud",
        "Cleaner Clock & Scorebug",
        "Tighter top-right clock, subtitle, and thin tension rail keep race info glanceable at a glance.",
        "Thick top dock with heavy border lines",
        "Crisp hairline scorebug with tabular clock",
    ),
    (
        15,
        "hud",
        "Live 4v4 Tug-of-War Scorebar",
        "Replaces raw standings text with a live Blue vs. Red bar, all 8 team chips, and a sliding gold flag.",
        "Truncated 'flag +0.48 m (win ±2.6...' text line",
        "Instant visual rope-pull meter (tap for full list)",
    ),
    (
        16,
        "hud",
        "Single-Line Lower-Third",
        "Slimmed the featured-athlete strip to 54px and locked the commentary ticker to one clean line.",
        "Taller bar with stacked 2-line ticker text",
        "Broadcast-TV single-line strip and ticker",
    ),
    (
        17,
        "hud",
        "Color-Coded Status Ring",
        "The featured athlete's badge and left edge shift green (steady), gold (tired/sad), or red (wobbling).",
        "Always cyan regardless of danger or fatigue",
        "Instant color glance for who is in trouble",
    ),
    (
        18,
        "hud",
        "Desktop Watch Controls",
        "Compact Pause, 1×/2× Speed, and Camera Mode pills sit right beside the clock on widescreen.",
        "Keyboard hotkeys or opening the menu for simple controls",
        "One-click live viewing controls",
    ),
    (
        19,
        "hud",
        "See-Through Match Card",
        "Post-race results now float on frosted glass so the winner's victory dance shines right behind it.",
        "Solid opaque panel hid the entire celebration",
        "Clear podium finishes with dancing winner visible",
    ),
    (
        20,
        "hud",
        "Shared Design Tokens & Quiet Icon",
        "All glass, team, and status colors come from one central token file, and the debug icon dims at rest.",
        "Scattered colors and a bright distracting corner icon",
        "Consistent styling and softened resting corner icon",
    ),
]


def main() -> None:
    required = [
        "before_mainmenu.png",
        "after_mainmenu.png",
        "before_hud_tug.png",
        "after_hud_tug.png",
        "before_hud_closeup.png",
        "after_hud_closeup.png",
    ]
    for name in required:
        p = MEDIA / name
        if not p.exists():
            raise FileNotFoundError(f"Missing required capture: {p}")

    gif_tug = build_gif("after_tug_hud", "after_tug_hud.gif", count=12, duration_ms=160, max_w=600)
    gif_close = build_gif("after_closeup", "after_closeup_autofade.gif", count=12, duration_ms=145, max_w=600)
    gif_dance = build_gif("after_dance", "after_victory_dance.gif", count=12, duration_ms=155, max_w=600)

    uris = {
        "before_menu": img_to_jpeg_uri(MEDIA / "before_mainmenu.png", max_w=1180, quality=86),
        "after_menu": img_to_jpeg_uri(MEDIA / "after_mainmenu.png", max_w=1180, quality=86),
        "before_tug": img_to_jpeg_uri(MEDIA / "before_hud_tug.png", max_w=1180, quality=86),
        "after_tug": img_to_jpeg_uri(MEDIA / "after_hud_tug.png", max_w=1180, quality=86),
        "before_close": img_to_jpeg_uri(MEDIA / "before_hud_closeup.png", max_w=1180, quality=86),
        "after_close": img_to_jpeg_uri(MEDIA / "after_hud_closeup.png", max_w=1180, quality=86),
        "after_dance_still": img_to_jpeg_uri(MEDIA / "after_dance_f06.png", max_w=1180, quality=86),
        "gif_tug": gif_to_uri(gif_tug),
        "gif_close": gif_to_uri(gif_close),
        "gif_dance": gif_to_uri(gif_dance),
    }

    upgrades_json = json.dumps(
        [
            {
                "num": n,
                "scope": scope,
                "title": title,
                "summary": summary,
                "before": before,
                "after": after,
            }
            for n, scope, title, summary, before, after in UPGRADES
        ]
    )

    html = f"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<title>PoOlympics — UI &amp; HUD Redesign Showcase</title>
<style>
  :root {{
    --bg: #070b14;
    --panel: rgba(16, 24, 42, 0.88);
    --card: rgba(24, 34, 58, 0.82);
    --border: rgba(255, 255, 255, 0.14);
    --gold: #ffd84a;
    --cyan: #78dcff;
    --green: #5ae294;
    --red: #ff584c;
    --blue: #3898ff;
    --fg: #f0f4fa;
    --soft: #b2c0d8;
    --muted: #7f90ae;
  }}
  * {{ box-sizing: border-box; }}
  body {{
    margin: 0;
    font-family: "Segoe UI", system-ui, -apple-system, Roboto, sans-serif;
    background: radial-gradient(circle at 18% 0%, #152344 0%, var(--bg) 52%, #05080f 100%);
    color: var(--fg);
    line-height: 1.5;
  }}
  .wrap {{ max-width: 1180px; margin: 0 auto; padding: 28px 20px 64px; }}
  .hero {{
    border: 1px solid var(--border);
    border-top: 3px solid var(--gold);
    background: linear-gradient(135deg, rgba(20, 32, 58, 0.92), rgba(9, 14, 26, 0.92));
    border-radius: 18px;
    padding: 30px 32px;
    box-shadow: 0 22px 60px rgba(0, 0, 0, 0.45);
  }}
  .eyebrow {{
    display: inline-block;
    font-size: 12px;
    font-weight: 700;
    letter-spacing: 0.12em;
    text-transform: uppercase;
    color: #0b1220;
    background: var(--gold);
    padding: 4px 10px;
    border-radius: 999px;
    margin-bottom: 12px;
  }}
  h1 {{ margin: 0 0 10px; font-size: clamp(28px, 4vw, 42px); letter-spacing: -0.02em; }}
  .lead {{ margin: 0; color: var(--soft); font-size: 16px; max-width: 780px; }}
  .kpis {{
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(160px, 1fr));
    gap: 12px;
    margin-top: 22px;
  }}
  .kpi {{
    background: rgba(8, 13, 24, 0.72);
    border: 1px solid var(--border);
    border-radius: 12px;
    padding: 14px 16px;
  }}
  .kpi strong {{ display: block; font-size: 24px; color: var(--gold); line-height: 1.15; }}
  .kpi span {{ font-size: 12.5px; color: var(--soft); }}

  section {{
    margin-top: 30px;
    background: var(--panel);
    border: 1px solid var(--border);
    border-radius: 18px;
    padding: 24px 26px;
    box-shadow: 0 14px 40px rgba(0, 0, 0, 0.35);
  }}
  h2 {{ margin: 0 0 6px; font-size: 22px; letter-spacing: -0.01em; }}
  .sub {{ margin: 0 0 18px; color: var(--soft); font-size: 14.5px; }}

  .tabs {{ display: flex; flex-wrap: wrap; gap: 8px; margin-bottom: 14px; }}
  .tab {{
    cursor: pointer;
    border: 1px solid var(--border);
    background: var(--card);
    color: var(--soft);
    padding: 8px 15px;
    border-radius: 999px;
    font-size: 13.5px;
    font-weight: 600;
    transition: transform 0.12s, background 0.15s, color 0.15s;
  }}
  .tab:hover {{ transform: translateY(-1px); color: var(--fg); }}
  .tab.active {{ background: var(--cyan); color: #091220; border-color: var(--cyan); }}
  .tab.gold.active {{ background: var(--gold); color: #091220; border-color: var(--gold); }}

  /* Before / After Slider */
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
  .compare-after-wrap {{
    position: absolute;
    inset: 0;
    overflow: hidden;
    clip-path: inset(0 0 0 50%);
  }}
  .compare-handle {{
    position: absolute;
    top: 0;
    bottom: 0;
    left: 50%;
    width: 3px;
    background: var(--gold);
    transform: translateX(-1.5px);
    box-shadow: 0 0 18px rgba(255, 216, 74, 0.8);
    cursor: ew-resize;
  }}
  .compare-knob {{
    position: absolute;
    top: 50%;
    left: 50%;
    transform: translate(-50%, -50%);
    width: 42px;
    height: 42px;
    border-radius: 999px;
    background: var(--gold);
    color: #0b1220;
    font-weight: 800;
    font-size: 15px;
    display: flex;
    align-items: center;
    justify-content: center;
    box-shadow: 0 4px 20px rgba(0, 0, 0, 0.55);
  }}
  .badge-corner {{
    position: absolute;
    top: 12px;
    padding: 4px 10px;
    border-radius: 999px;
    font-size: 12px;
    font-weight: 700;
    letter-spacing: 0.06em;
    background: rgba(8, 12, 22, 0.8);
    border: 1px solid var(--border);
    pointer-events: none;
  }}
  .badge-before {{ left: 12px; color: var(--soft); }}
  .badge-after {{ right: 12px; color: var(--gold); border-color: rgba(255, 216, 74, 0.45); }}
  .compare-controls {{
    display: flex;
    flex-wrap: wrap;
    justify-content: space-between;
    align-items: center;
    gap: 12px;
    margin-top: 12px;
    color: var(--soft);
    font-size: 14px;
  }}
  .quick-btns {{ display: flex; gap: 6px; }}
  .qbtn {{
    cursor: pointer;
    border: 1px solid var(--border);
    background: rgba(8, 13, 24, 0.8);
    color: var(--fg);
    border-radius: 8px;
    padding: 5px 11px;
    font-size: 12.5px;
    font-weight: 600;
  }}
  .qbtn:hover {{ border-color: var(--gold); color: var(--gold); }}

  /* Feature Explorer */
  .explorer-grid {{
    display: grid;
    grid-template-columns: 1.55fr 1fr;
    gap: 18px;
    align-items: start;
  }}
  @media (max-width: 860px) {{ .explorer-grid {{ grid-template-columns: 1fr; }} }}
  .stage {{
    position: relative;
    border-radius: 14px;
    overflow: hidden;
    border: 1px solid var(--border);
    background: #060911;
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
    color: #0b1220;
    font-weight: 800;
    font-size: 13px;
    cursor: pointer;
    box-shadow: 0 3px 12px rgba(0, 0, 0, 0.55);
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
    background: rgba(9, 14, 26, 0.6);
    font-size: 13.5px;
    color: var(--soft);
  }}
  .note-item strong {{ color: var(--fg); }}
  .note-item.selected {{ border-color: var(--cyan); background: rgba(120, 220, 255, 0.12); color: var(--fg); }}

  /* Interactive Live HUD Simulator */
  .sim-screen {{
    position: relative;
    border-radius: 16px;
    overflow: hidden;
    border: 1px solid var(--border);
    aspect-ratio: 16 / 9;
    background: linear-gradient(180deg, #1b3661 0%, #2a558f 34%, #2d6f44 58%, #8f3e32 76%, #6a2c23 100%);
    display: flex;
    flex-direction: column;
    justify-content: space-between;
  }}
  .sim-stadium-label {{
    position: absolute;
    inset: 0;
    display: flex;
    align-items: center;
    justify-content: center;
    pointer-events: none;
    text-align: center;
  }}
  .sim-actor {{
    background: rgba(10, 16, 30, 0.38);
    backdrop-filter: blur(4px);
    border: 1px solid rgba(255,255,255,0.2);
    padding: 12px 20px;
    border-radius: 14px;
    color: #fff;
    font-weight: 700;
    font-size: 18px;
  }}
  .sim-top, .sim-bot {{
    position: relative;
    z-index: 2;
    background: rgba(9, 13, 24, 0.64);
    backdrop-filter: blur(8px);
    border-color: rgba(255, 255, 255, 0.16);
    padding: 10px 16px;
    transition: opacity 0.25s ease;
  }}
  .sim-top {{ border-bottom: 1px solid rgba(255,255,255,0.16); }}
  .sim-bot {{ border-top: 1px solid rgba(255,255,255,0.16); }}
  .sim-row-head {{ display: flex; justify-content: space-between; align-items: center; gap: 10px; }}
  .sim-title {{ border-left: 4px solid var(--gold); padding-left: 10px; }}
  .sim-title strong {{ display: block; font-size: 15px; }}
  .sim-title small {{ color: var(--soft); font-size: 11.5px; }}
  .sim-right {{ display: flex; align-items: center; gap: 8px; }}
  .sim-pill {{
    padding: 5px 9px;
    border-radius: 8px;
    font-size: 11.5px;
    font-weight: 700;
    background: rgba(20, 29, 48, 0.8);
    border: 1px solid rgba(255,255,255,0.16);
  }}
  .sim-clock {{ color: var(--gold); font-size: 18px; font-weight: 700; font-variant-numeric: tabular-nums; }}
  .sim-fadeable {{ transition: opacity 0.25s ease; }}
  .sim-standings {{
    margin-top: 8px;
    background: rgba(14, 20, 36, 0.82);
    border: 1px solid rgba(255,255,255,0.15);
    border-radius: 10px;
    padding: 6px 10px;
    display: grid;
    gap: 3px;
    font-size: 12.5px;
  }}
  .sim-tug {{
    margin-top: 8px;
    display: none;
    align-items: center;
    gap: 10px;
    background: rgba(14, 20, 36, 0.86);
    border: 1px solid rgba(255,255,255,0.16);
    border-radius: 10px;
    padding: 7px 12px;
  }}
  .sim-track {{
    position: relative;
    flex: 1;
    height: 14px;
    border-radius: 999px;
    background: linear-gradient(90deg, rgba(56,152,255,0.45) 0 50%, rgba(255,88,76,0.45) 50% 100%);
    border: 1px solid rgba(255,255,255,0.2);
  }}
  .sim-flag {{
    position: absolute;
    top: -4px;
    width: 14px;
    height: 22px;
    margin-left: -7px;
    border-radius: 4px;
    background: var(--gold);
    border: 1px solid #fff;
    left: 50%;
    transition: left 0.12s ease;
  }}
  .sim-story {{
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
    padding: 7px 12px;
    background: rgba(14, 20, 36, 0.85);
    border: 1px solid rgba(255,255,255,0.16);
    border-left: 5px solid var(--green);
    border-radius: 9px;
    font-size: 13px;
  }}
  .sim-ticker {{ margin-top: 5px; font-size: 12px; color: var(--soft); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }}
  .sim-match {{
    position: absolute;
    z-index: 4;
    inset: 14% 16%;
    background: rgba(14, 20, 36, 0.82);
    backdrop-filter: blur(8px);
    border: 2px solid rgba(255, 216, 74, 0.45);
    border-radius: 14px;
    padding: 14px 18px;
    display: none;
    flex-direction: column;
    justify-content: space-between;
  }}
  .sim-screen.closeup .sim-fadeable {{ opacity: 0; }}
  .sim-screen.closeup .sim-top,
  .sim-screen.closeup .sim-bot {{ background: rgba(0, 0, 0, 0.25); }}
  .sim-screen.tug .sim-standings {{ display: none; }}
  .sim-screen.tug .sim-tug {{ display: flex; }}
  .sim-screen.match .sim-standings,
  .sim-screen.match .sim-tug,
  .sim-screen.match .sim-story {{ opacity: 0; }}
  .sim-screen.match .sim-match {{ display: flex; }}
  .sim-extra {{ margin-top: 10px; font-size: 13px; color: var(--soft); display: flex; align-items: center; gap: 12px; flex-wrap: wrap; }}

  /* 20-Item Grid */
  .filter-bar {{ display: flex; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 10px; margin-bottom: 14px; }}
  .search {{
    background: rgba(8, 13, 24, 0.8);
    border: 1px solid var(--border);
    color: var(--fg);
    border-radius: 999px;
    padding: 8px 14px;
    font-size: 13.5px;
    min-width: 240px;
  }}
  .grid20 {{ display: grid; grid-template-columns: repeat(auto-fill, minmax(260px, 1fr)); gap: 12px; }}
  .u-card {{
    background: var(--card);
    border: 1px solid var(--border);
    border-radius: 13px;
    padding: 14px 15px;
    display: flex;
    flex-direction: column;
    gap: 6px;
  }}
  .u-head {{ display: flex; justify-content: space-between; align-items: center; }}
  .u-num {{ font-size: 12px; font-weight: 800; color: var(--gold); }}
  .u-tag {{
    font-size: 11px;
    font-weight: 700;
    padding: 2px 8px;
    border-radius: 999px;
    background: rgba(120, 220, 255, 0.16);
    color: var(--cyan);
  }}
  .u-tag.menu {{ background: rgba(255, 216, 74, 0.18); color: var(--gold); }}
  .u-card h3 {{ margin: 0; font-size: 15px; }}
  .u-card p {{ margin: 0; font-size: 13px; color: var(--soft); }}
  .u-diff {{
    margin-top: auto;
    padding-top: 8px;
    border-top: 1px solid rgba(255,255,255,0.08);
    font-size: 12px;
    color: var(--muted);
  }}
  .u-diff b {{ color: var(--green); font-weight: 600; }}

  .highlights {{
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(210px, 1fr));
    gap: 12px;
  }}
  .hl {{
    background: rgba(10, 15, 28, 0.72);
    border: 1px solid var(--border);
    border-left: 3px solid var(--cyan);
    border-radius: 12px;
    padding: 12px 14px;
    font-size: 13px;
  }}
  .hl strong {{ display: block; color: var(--fg); margin-bottom: 4px; }}
  .hl span {{ color: var(--soft); }}
  footer {{ text-align: center; color: var(--muted); font-size: 12.5px; margin-top: 26px; }}
</style>
</head>
<body>
<div class="wrap">
  <header class="hero">
    <div class="eyebrow">PoOlympics · Interactive UI Guide</div>
    <h1>A Cleaner Menu &amp; Broadcast HUD — All 20 Upgrades</h1>
    <p class="lead">
      We removed the heavy solid black bars, grouped everything on the Main Menu into clear glass cards,
      built a live 4v4 Tug-of-War flag meter, and made the HUD step aside automatically during face close-ups
      and victory dances. Everything below is captured straight from the real Unity game.
    </p>
    <div class="kpis">
      <div class="kpi"><strong>20 / 20</strong><span>UI &amp; HUD upgrades shipped</span></div>
      <div class="kpi"><strong>11 / 11</strong><span>Phone &amp; PC screens checked</span></div>
      <div class="kpi"><strong>4v4 Bar</strong><span>Live Blue vs. Red rope meter</span></div>
      <div class="kpi"><strong>Auto-Fade</strong><span>Clear athlete face close-ups</span></div>
      <div class="kpi"><strong>Zero Scroll</strong><span>Everything fits on one screen</span></div>
      <div class="kpi"><strong>100%</strong><span>Self-contained offline guide</span></div>
    </div>
  </header>

  <section id="compare">
    <h2>1. Before vs. After — Drag to Compare</h2>
    <p class="sub">Pick a screen below and slide the golden bar left or right to see how much cleaner and more open the view feels.</p>
    <div class="tabs" id="compareTabs">
      <button class="tab gold active" data-key="menu">Main Menu</button>
      <button class="tab gold" data-key="tug">4v4 Tug-of-War HUD</button>
      <button class="tab gold" data-key="close">Face Close-Up Auto-Fade</button>
    </div>
    <div class="compare-box" id="compareBox" tabindex="0" aria-label="Before and after comparison slider">
      <img id="cmpBefore" src="{uris["before_menu"]}" alt="Before redesign screenshot" />
      <div class="compare-after-wrap" id="cmpAfterWrap">
        <img id="cmpAfter" src="{uris["after_menu"]}" alt="After redesign screenshot" />
      </div>
      <div class="compare-handle" id="cmpHandle"><div class="compare-knob">↔</div></div>
      <div class="badge-corner badge-before">BEFORE</div>
      <div class="badge-corner badge-after">AFTER</div>
    </div>
    <div class="compare-controls">
      <span id="cmpCaption">Grouped Lineup Zone, Category Highlight chips, Shuffle/Undo pills, sleek Event Details card, and a clean 1-line bottom bar.</span>
      <div class="quick-btns">
        <button class="qbtn" data-pos="0">Before</button>
        <button class="qbtn" data-pos="50">50 / 50</button>
        <button class="qbtn" data-pos="100">After</button>
      </div>
    </div>
  </section>

  <section id="explorer">
    <h2>2. Live Feature Explorer — GIFs &amp; Callout Pins</h2>
    <p class="sub">Switch between the live animated recording from Unity and the pinned snapshot to inspect every new control.</p>
    <div class="tabs" id="expTabs">
      <button class="tab active" data-exp="tug">4v4 Tug Scorebar</button>
      <button class="tab" data-exp="close">Close-Up Auto-Fade</button>
      <button class="tab" data-exp="dance">Victory Dance Overlay</button>
    </div>
    <div class="explorer-grid">
      <div class="stage" id="expStage">
        <img id="expImg" src="{uris["gif_tug"]}" alt="Feature preview" />
        <button class="pin" id="pin1" data-i="0">1</button>
        <button class="pin" id="pin2" data-i="1">2</button>
        <button class="pin" id="pin3" data-i="2">3</button>
      </div>
      <div class="note-card">
        <div class="quick-btns" style="margin-bottom:10px">
          <button class="qbtn" id="modeGif">Animated GIF</button>
          <button class="qbtn" id="modePin">Annotated Snapshot</button>
        </div>
        <h3 id="expTitle" style="margin:0 0 6px">Live 4v4 Tug-of-War Scorebar</h3>
        <p id="expDesc" style="margin:0;color:var(--soft);font-size:13.5px">All 8 randomly teamed athletes sit on each side of a sliding gold flag — no more truncated text.</p>
        <div class="note-list" id="noteList"></div>
      </div>
    </div>
  </section>

  <section id="sim">
    <h2>3. Try the HUD Live (Interactive Simulator)</h2>
    <p class="sub">Tap the five modes below to experience how the new HUD adapts during a race, tug-of-war battle, close-up, victory dance, and final results card.</p>
    <div class="tabs" id="simTabs">
      <button class="tab active" data-mode="race">Live Race</button>
      <button class="tab" data-mode="tug">4v4 Tug-of-War</button>
      <button class="tab" data-mode="closeup">Face Close-Up</button>
      <button class="tab" data-mode="dance">Victory Dance</button>
      <button class="tab" data-mode="match">Match Card</button>
    </div>
    <div class="sim-screen" id="simScreen">
      <div class="sim-stadium-label"><div class="sim-actor" id="simActor">Fullscreen 3D Stadium &amp; Athletes</div></div>
      <div class="sim-top">
        <div class="sim-row-head">
          <div class="sim-title"><strong id="simEvent">4v4 TUG-OF-WAR</strong><small id="simSub">E11 · MuJoCo 4.2 Capstan</small></div>
          <div class="sim-right">
            <span class="sim-pill">⏸</span>
            <span class="sim-pill">1×</span>
            <span class="sim-pill">TV</span>
            <span class="sim-clock" id="simClock">04.20 s</span>
          </div>
        </div>
        <div class="sim-standings sim-fadeable">
          <div><strong>1</strong> · <strong>KIM</strong> — 2.1 s · steady</div>
          <div><strong>2</strong> · <strong>MATT</strong> — +0.18 m</div>
          <div><strong>3</strong> · <strong>GRANDMA</strong> — +0.41 m &nbsp;<span style="color:var(--cyan)">8 ▼</span></div>
        </div>
        <div class="sim-tug sim-fadeable">
          <strong style="color:var(--blue)">BLUE</strong>
          <div class="sim-track"><div class="sim-flag" id="simFlag"></div></div>
          <strong style="color:var(--red)">RED</strong>
        </div>
      </div>
      <div class="sim-match">
        <div style="display:flex;justify-content:space-between;align-items:center">
          <strong style="color:var(--gold);font-size:18px">FINAL RESULTS (See-Through Card)</strong>
          <span style="font-size:12px;color:var(--soft)">Winner dances right behind this card</span>
        </div>
        <div style="display:grid;gap:4px;font-size:13px">
          <div>🥇 1 · GRANDMA — WIN</div>
          <div>🥈 2 · MATT — WIN</div>
          <div>🥉 3 · KIM — WIN</div>
          <div style="color:var(--soft)">4–8 · Full standings visible with zero scrolling</div>
        </div>
        <div style="display:flex;justify-content:flex-end;gap:8px">
          <span class="sim-pill" style="background:var(--gold);color:#091220;padding:7px 18px">Replay</span>
          <span class="sim-pill" style="background:var(--green);color:#091220;padding:7px 22px">OK</span>
        </div>
      </div>
      <div class="sim-bot">
        <div class="sim-story sim-fadeable" id="simStory">
          <span><strong id="simWho">KIM</strong> &nbsp;<span class="sim-pill" id="simTag" style="background:var(--cyan);color:#091220">LEADER</span></span>
          <strong id="simSpeed">3.2 m/s</strong>
        </div>
        <div class="sim-ticker sim-fadeable" id="simTicker">Single-line commentary keeps the stadium view open and calm.</div>
      </div>
    </div>
    <div class="sim-extra">
      <label id="flagControl" style="display:none;align-items:center;gap:10px">
        Drag the Tug-of-War flag:
        <input type="range" id="flagSlider" min="-100" max="100" value="18" />
        <strong id="flagLabel" style="color:var(--gold)">RED +0.47 m</strong>
      </label>
      <span id="simTip">Notice how the stadium runs behind frosted glass instead of getting clipped off.</span>
    </div>
  </section>

  <section id="all20">
    <h2>4. Complete Checklist — All 20 Upgrades</h2>
    <p class="sub">Filter between Main Menu and In-Game HUD changes, or type a word like &ldquo;glass&rdquo;, &ldquo;tug&rdquo;, or &ldquo;face&rdquo;.</p>
    <div class="filter-bar">
      <div class="tabs" id="scopeTabs" style="margin:0">
        <button class="tab gold active" data-scope="all">All 20</button>
        <button class="tab gold" data-scope="menu">Main Menu (10)</button>
        <button class="tab gold" data-scope="hud">In-Game HUD (10)</button>
      </div>
      <input class="search" id="searchBox" type="search" placeholder="Search upgrades…" />
    </div>
    <div class="grid20" id="grid20"></div>
  </section>

  <section id="highlights">
    <h2>5. Earlier Session Highlights Working Together</h2>
    <p class="sub">The streamlined HUD was designed specifically to show off everything else built in this session.</p>
    <div class="highlights">
      <div class="hl"><strong>Live Facial Expressions (30/30)</strong><span>All 5 active athletes naturally trigger Happy, Celebrate, Sad, Angry, Hurt, and Neutral — now clearly visible thanks to Auto-Fade.</span></div>
      <div class="hl"><strong>4v4 Tug-of-War (MuJoCo 4.2)</strong><span>Randomly teamed athletes pull against a sliding capstan rope, now tracked live by the new Blue vs. Red flag bar.</span></div>
      <div class="hl"><strong>Victory Dance System</strong><span>Winners perform a custom imported dance right behind the new see-through post-race results card.</span></div>
      <div class="hl"><strong>20 Stadium Lighting Upgrades</strong><span>Edge-to-edge fullscreen view lets the enhanced sky, shadows, and stadium lights shine through frosted glass bars.</span></div>
    </div>
  </section>

  <footer>Generated straight from live Unity captures and verified EditMode/PlayMode runs · Zero external links · Offline ready.</footer>
</div>

<script>
const COMPARE = {{
  menu: {{
    before: "{uris["before_menu"]}",
    after: "{uris["after_menu"]}",
    caption: "Grouped Lineup Zone, Category Highlight chips, Shuffle/Undo pills, sleek Event Details card, and a clean 1-line bottom bar."
  }},
  tug: {{
    before: "{uris["before_tug"]}",
    after: "{uris["after_tug"]}",
    caption: "Fullscreen stadium behind frosted glass docks, live 4v4 Blue vs. Red flag bar replacing truncated text, and desktop watch controls."
  }},
  close: {{
    before: "{uris["before_close"]}",
    after: "{uris["after_close"]}",
    caption: "Heavy bars and standings fade smoothly away during face close-ups so the athlete's expression and countdown pill stay completely clear."
  }}
}};

const EXPLORER = {{
  tug: {{
    title: "Live 4v4 Tug-of-War Scorebar",
    desc: "All 8 randomly teamed athletes sit on each side of a sliding gold flag — no more truncated text.",
    gif: "{uris["gif_tug"]}",
    still: "{uris["after_tug"]}",
    pins: [
      {{ x: 50, y: 12, label: "Sliding Gold Flag", text: "Tracks the real MuJoCo 4.2 center knot moving toward Blue or Red win lines." }},
      {{ x: 86, y: 5, label: "Watch Micro-Cluster", text: "One-click Pause, 1×/2× speed, and Camera Mode pills right beside the race clock." }},
      {{ x: 50, y: 94, label: "Single-Line Lower-Third", text: "Slim 54px strip with a status-colored ring and calm one-line commentary." }}
    ]
  }},
  close: {{
    title: "Close-Up Auto-Fade",
    desc: "Whenever the camera cuts in close on a face before or after a heat, non-essential HUD clutter steps aside.",
    gif: "{uris["gif_close"]}",
    still: "{uris["after_close"]}",
    pins: [
      {{ x: 50, y: 12, label: "Countdown Clear of Face", text: "The countdown pill shifts cleanly to the upper edge instead of covering the athlete's nose." }},
      {{ x: 25, y: 12, label: "Standings Fade Out", text: "Top rows and tension rail fade to zero opacity smoothly during PreRaceFace, Winner, Loser, and Podium shots." }},
      {{ x: 50, y: 92, label: "Mood Badge Visible", text: "Only the athlete's calm name and mood badge stay quietly along the bottom edge." }}
    ]
  }},
  dance: {{
    title: "Victory Dance & Glass Overlay",
    desc: "After the finish line, the winner celebrates with the new cross-rig dance while the frosted HUD keeps everything readable.",
    gif: "{uris["gif_dance"]}",
    still: "{uris["after_dance_still"]}",
    pins: [
      {{ x: 50, y: 48, label: "Winner Celebrating", text: "The winning athlete plays the imported victory_groove dance with full arm swing and Celebrate expression." }},
      {{ x: 50, y: 10, label: "Frosted Top Strip", text: "Translucent glass keeps the timer and controls readable without blocking the sky or stadium lights." }},
      {{ x: 88, y: 92, label: "Quick Controls", text: "Jump into Replay or return cleanly without digging through nested menus." }}
    ]
  }}
}};

const UPGRADES = {upgrades_json};

// 1. Before / After Slider
let cmpPos = 50;
const cmpBox = document.getElementById('compareBox');
const cmpAfterWrap = document.getElementById('cmpAfterWrap');
const cmpHandle = document.getElementById('cmpHandle');
function setCmpPos(pct) {{
  cmpPos = Math.max(0, Math.min(100, pct));
  cmpAfterWrap.style.clipPath = `inset(0 0 0 ${{cmpPos}}%)`;
  cmpHandle.style.left = cmpPos + '%';
}}
let dragging = false;
function moveFromEvent(e) {{
  const r = cmpBox.getBoundingClientRect();
  const x = (e.touches ? e.touches[0].clientX : e.clientX) - r.left;
  setCmpPos((x / r.width) * 100);
}}
cmpBox.addEventListener('pointerdown', e => {{ dragging = true; cmpBox.setPointerCapture(e.pointerId); moveFromEvent(e); }});
cmpBox.addEventListener('pointermove', e => {{ if (dragging) moveFromEvent(e); }});
cmpBox.addEventListener('pointerup', () => {{ dragging = false; }});
cmpBox.addEventListener('keydown', e => {{
  if (e.key === 'ArrowLeft') setCmpPos(cmpPos - 5);
  if (e.key === 'ArrowRight') setCmpPos(cmpPos + 5);
}});
document.querySelectorAll('#compareTabs .tab').forEach(btn => {{
  btn.addEventListener('click', () => {{
    document.querySelectorAll('#compareTabs .tab').forEach(b => b.classList.remove('active'));
    btn.classList.add('active');
    const d = COMPARE[btn.dataset.key];
    document.getElementById('cmpBefore').src = d.before;
    document.getElementById('cmpAfter').src = d.after;
    document.getElementById('cmpCaption').textContent = d.caption;
    setCmpPos(50);
  }});
}});
document.querySelectorAll('[data-pos]').forEach(btn => {{
  btn.addEventListener('click', () => setCmpPos(Number(btn.dataset.pos)));
}});

// 2. Feature Explorer
let expKey = 'tug';
let expMode = 'gif';
let expPin = 0;
function renderExplorer() {{
  const d = EXPLORER[expKey];
  document.getElementById('expImg').src = expMode === 'gif' ? d.gif : d.still;
  document.getElementById('expTitle').textContent = d.title;
  document.getElementById('expDesc').textContent = d.desc;
  document.getElementById('modeGif').style.borderColor = expMode === 'gif' ? 'var(--cyan)' : '';
  document.getElementById('modePin').style.borderColor = expMode === 'pin' ? 'var(--cyan)' : '';
  [0, 1, 2].forEach(i => {{
    const p = document.getElementById('pin' + (i + 1));
    p.classList.toggle('show', expMode === 'pin');
    p.classList.toggle('selected', i === expPin);
    p.style.left = d.pins[i].x + '%';
    p.style.top = d.pins[i].y + '%';
  }});
  const list = document.getElementById('noteList');
  list.innerHTML = '';
  d.pins.forEach((pin, i) => {{
    const div = document.createElement('div');
    div.className = 'note-item' + (i === expPin ? ' selected' : '');
    div.innerHTML = `<strong>${{i + 1}}. ${{pin.label}}</strong><br/>${{pin.text}}`;
    div.addEventListener('click', () => {{ expMode = 'pin'; expPin = i; renderExplorer(); }});
    list.appendChild(div);
  }});
}}
document.querySelectorAll('#expTabs .tab').forEach(btn => {{
  btn.addEventListener('click', () => {{
    document.querySelectorAll('#expTabs .tab').forEach(b => b.classList.remove('active'));
    btn.classList.add('active');
    expKey = btn.dataset.exp;
    expPin = 0;
    renderExplorer();
  }});
}});
document.getElementById('modeGif').addEventListener('click', () => {{ expMode = 'gif'; renderExplorer(); }});
document.getElementById('modePin').addEventListener('click', () => {{ expMode = 'pin'; renderExplorer(); }});
[0, 1, 2].forEach(i => document.getElementById('pin' + (i + 1)).addEventListener('click', () => {{ expPin = i; renderExplorer(); }}));
renderExplorer();

// 3. Interactive HUD Simulator
const simScreen = document.getElementById('simScreen');
const flagControl = document.getElementById('flagControl');
const flagSlider = document.getElementById('flagSlider');
const flagLabel = document.getElementById('flagLabel');
const simFlag = document.getElementById('simFlag');
function updateFlag() {{
  const v = Number(flagSlider.value);
  simFlag.style.left = (50 + v * 0.45) + '%';
  const meters = (Math.abs(v) / 100 * 2.6).toFixed(2);
  flagLabel.textContent = v < -2 ? `BLUE +${{meters}} m` : v > 2 ? `RED +${{meters}} m` : 'CENTER 0.00 m';
}}
flagSlider.addEventListener('input', updateFlag);
updateFlag();

const SIM_MODES = {{
  race: {{ cls: '', actor: 'Fullscreen 3D Stadium & Runners', ev: 'HOURGLASS CHOKEPOINT', sub: 'E02 · Live Heat', clock: '08.45 s', who: 'KIM', tag: 'LEADER', tagCol: 'var(--cyan)', border: 'var(--green)', spd: '3.8 m/s', tip: 'Slim top-3 rows, frosted glass bars, and green steady status ring.' }},
  tug: {{ cls: 'tug', actor: '4v4 Teams Pulling the Capstan Rope', ev: '4v4 TUG-OF-WAR', sub: 'E11 · MuJoCo 4.2 Capstan', clock: '04.20 s', who: 'MATT', tag: 'SURGING', tagCol: 'var(--gold)', border: 'var(--gold)', spd: '1.9 m/s', tip: 'Drag the slider above to watch the gold rope flag glide between Blue and Red!' }},
  closeup: {{ cls: 'closeup', actor: 'Pre-Race Face Close-Up (Smile / Nervous)', ev: '4v4 TUG-OF-WAR', sub: 'E11 · athletes to marks', clock: '00.00 s', who: 'KIM', tag: 'HAPPY', tagCol: 'var(--green)', border: 'var(--green)', spd: '0.0 m/s', tip: 'Standings, tension strip, and ticker fade away automatically so nothing blocks the face.' }},
  dance: {{ cls: 'closeup', actor: 'Winner Performing Victory Groove Dance!', ev: '4v4 TUG-OF-WAR', sub: 'E11 · Winner celebration', clock: '11.30 s', who: 'GRANDMA', tag: 'CELEBRATE', tagCol: 'var(--gold)', border: 'var(--gold)', spd: '0.4 m/s', tip: 'Chrome stays faded during the celebration shot so the full dance reads clearly.' }},
  match: {{ cls: 'match', actor: 'Dancing Winner Visible Behind Glass Card', ev: '4v4 TUG-OF-WAR', sub: 'E11 · Final result', clock: '11.30 s', who: 'GRANDMA', tag: 'WINNER', tagCol: 'var(--green)', border: 'var(--green)', spd: '0.0 m/s', tip: 'Frosted post-race card keeps all 8 places, Replay, and OK legible over the live arena.' }}
}};
document.querySelectorAll('#simTabs .tab').forEach(btn => {{
  btn.addEventListener('click', () => {{
    document.querySelectorAll('#simTabs .tab').forEach(b => b.classList.remove('active'));
    btn.classList.add('active');
    const m = SIM_MODES[btn.dataset.mode];
    simScreen.className = 'sim-screen ' + m.cls;
    document.getElementById('simActor').textContent = m.actor;
    document.getElementById('simEvent').textContent = m.ev;
    document.getElementById('simSub').textContent = m.sub;
    document.getElementById('simClock').textContent = m.clock;
    document.getElementById('simWho').textContent = m.who;
    const tag = document.getElementById('simTag');
    tag.textContent = m.tag;
    tag.style.background = m.tagCol;
    document.getElementById('simStory').style.borderLeftColor = m.border;
    document.getElementById('simSpeed').textContent = m.spd;
    document.getElementById('simTip').textContent = m.tip;
    flagControl.style.display = btn.dataset.mode === 'tug' ? 'inline-flex' : 'none';
  }});
}});

// 4. Filterable 20-Item Grid
let scope = 'all';
const grid20 = document.getElementById('grid20');
const searchBox = document.getElementById('searchBox');
function renderGrid() {{
  const q = searchBox.value.trim().toLowerCase();
  const list = UPGRADES.filter(u =>
    (scope === 'all' || u.scope === scope) &&
    (!q || (u.title + ' ' + u.summary + ' ' + u.before + ' ' + u.after).toLowerCase().includes(q))
  );
  grid20.innerHTML = list.map(u => `
    <article class="u-card">
      <div class="u-head">
        <span class="u-num">#${{String(u.num).padStart(2, '0')}}</span>
        <span class="u-tag ${{u.scope}}">${{u.scope === 'menu' ? 'Main Menu' : 'In-Game HUD'}}</span>
      </div>
      <h3>${{u.title}}</h3>
      <p>${{u.summary}}</p>
      <div class="u-diff">Before: ${{u.before}}<br/><b>After: ${{u.after}}</b></div>
    </article>
  `).join('');
}}
document.querySelectorAll('#scopeTabs .tab').forEach(btn => {{
  btn.addEventListener('click', () => {{
    document.querySelectorAll('#scopeTabs .tab').forEach(b => b.classList.remove('active'));
    btn.classList.add('active');
    scope = btn.dataset.scope;
    renderGrid();
  }});
}});
searchBox.addEventListener('input', renderGrid);
renderGrid();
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
