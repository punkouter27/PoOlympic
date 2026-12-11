"""SuperMimic differentiable world-model + SHAC warm-start trainer for PoOlympic (Unity / mjlab).

Trains a per-body differentiable dynamics model (`world_model.pt`) and optimizes an rsl_rl-compatible
`model_0.pt` checkpoint via SHAC BPTT (with optional retargeted BVH clip tracking from `assets/motions/*.npz`).
The resulting `model_0.pt` can be exported directly with `tools/export_brain.py` or fed into `tools/train_queue.ps1`.

Usage:
    uv run python tools/train_shac.py --body grandma --motion assets/motions/grandma_cmu137_29_normal_walk.npz \
        --out runs/grandma_shac_v1 --wm-epochs 25 --shac-epochs 30
"""

from __future__ import annotations

import argparse
import sys
import time
from pathlib import Path

import torch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from poolympic import world_model as WM  # noqa: E402


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description="PoOlympic SuperMimic world-model + SHAC trainer (rsl_rl checkpoint).")
    ap.add_argument("--body", default="matt", help="PoOlympic athlete body (matt, grandma, kim, zombie, tong)")
    ap.add_argument("--motion", type=Path, default=None, help="optional retargeted BVH .npz clip for motion tracking")
    ap.add_argument("--wm-load", type=Path, default=None, help="optional existing per-body world_model.pt to reuse")
    ap.add_argument("--resume", type=Path, default=None, help="optional rsl_rl model_*.pt checkpoint to refine")
    ap.add_argument("--episodes", type=int, default=8, help="MuJoCo episodes to collect for world-model fitting")
    ap.add_argument("--steps", type=int, default=50, help="control steps per MuJoCo episode")
    ap.add_argument("--horizon", type=int, default=8, help="SHAC imagined rollout horizon H")
    ap.add_argument("--wm-epochs", type=int, default=25)
    ap.add_argument("--shac-epochs", type=int, default=30)
    ap.add_argument("--batch-size", type=int, default=128)
    ap.add_argument("--actor-lr", type=float, default=3e-4)
    ap.add_argument("--device", default="cuda" if torch.cuda.is_available() else "cpu")
    ap.add_argument("--seed", type=int, default=0)
    ap.add_argument("--out", type=Path, required=True, help="output run directory (writes world_model.pt + model_0.pt)")
    a = ap.parse_args(argv)

    t0 = time.time()
    trainer = WM.PoOlympicSHACTrainer(body_name=a.body, device=a.device, horizon=a.horizon)
    if a.wm_load:
        trainer.load(a.wm_load, load_critic=False)
        print(f"[poolympic-shac] loaded shared world model for {a.body} from {a.wm_load}")

    S, A, NS, R, F = WM.collect_mujoco_transitions(a.body, episodes=a.episodes, steps_per_ep=a.steps, seed=a.seed)
    wm_stats = trainer.fit_world_model(S, A, NS, R, F, epochs=a.wm_epochs, batch_size=a.batch_size, seed=a.seed)

    actor = WM.RslCompatibleActor().to(a.device)
    if a.resume:
        actor.load_rsl_checkpoint(torch.load(str(a.resume), map_location=a.device, weights_only=False))
    else:
        actor.fit_normalizer(torch.from_numpy(S).to(a.device))

    ref_wins, act_wins = None, None
    if a.motion:
        ref_wins, act_wins = WM.build_motion_tracking_windows(a.body, a.motion, horizon=a.horizon)
        if not a.resume:
            actor.fit_normalizer(torch.from_numpy(ref_wins.reshape(-1, ref_wins.shape[-1])).to(a.device))

    shac_stats = trainer.train_actor_shac(
        actor,
        S,
        ref_windows=ref_wins,
        act_windows=act_wins,
        epochs=a.shac_epochs,
        batch_size=a.batch_size,
        actor_lr=a.actor_lr,
        seed=a.seed + 1,
    )

    a.out.mkdir(parents=True, exist_ok=True)
    wm_path = trainer.save(a.out / "world_model.pt")
    ckpt_path = a.out / "model_0.pt"
    torch.save(actor.to_rsl_checkpoint(trainer.critic, iteration=0), str(ckpt_path))
    elapsed = time.time() - t0
    print(
        f"[poolympic-shac] body={a.body} | wm MSE={wm_stats['wm_one_step_mse']:.5f} | "
        f"SHAC ret {shac_stats['shac_return_start']:.3f}->{shac_stats['shac_return_end']:.3f} "
        f"(fall={shac_stats['shac_fall_end']:.3f}) | wrote {wm_path.name} & {ckpt_path.name} in {elapsed:.1f}s"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
