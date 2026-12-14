"""Warm start for a grown observation: append zero-weight input columns to a checkpoint's actor / critic first layer.

  * --actor-zeros N / --critic-zeros M: N / M zero columns -> the network computes EXACTLY the source function at
    iteration 0, whatever the new inputs (they have no effect until PPO moves those weights); any source input size
  * observation normaliser: the source stats are kept; the new dims get mean 0, variance 1, count lowered so all adapt
  * action std floored (fresh exploration), iter = 0, infos dropped (the curriculum restarts)

Verifies: expanded actor(obs + N) == source actor(obs) for random obs + random new inputs.
Usage: uv run python tools/expand_obs.py <src model_XXXX.pt> <dst run dir> --actor-zeros N --critic-zeros M
       [--count 1e6] [--min-std 0.25]
  privileged critic (Rung2-Ramp tasks)            --critic-zeros 8
  fatigue block + privileged critic (Rung2-Bio)   --actor-zeros 6 --critic-zeros 14
  next-hurdle block (Event 20 hurdles)            --actor-zeros 2 --critic-zeros 2
"""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np
import torch


def mlp_forward(sd: dict, x: torch.Tensor) -> torch.Tensor:
    x = (x - sd["obs_normalizer._mean"]) / (sd["obs_normalizer._std"] + 1e-2)
    for i in (0, 2, 4):
        x = torch.nn.functional.elu(x @ sd[f"mlp.{i}.weight"].T + sd[f"mlp.{i}.bias"])
    return x @ sd["mlp.6.weight"].T + sd["mlp.6.bias"]


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("src", type=Path)
    ap.add_argument("dst", type=Path)
    ap.add_argument("--count", type=float, default=1e6)
    ap.add_argument("--min-std", type=float, default=0.25)
    ap.add_argument("--actor-zeros", type=int, default=0, help="append N zero-weight actor inputs")
    ap.add_argument("--critic-zeros", type=int, default=0, help="append M zero-weight critic inputs")
    a = ap.parse_args()
    sd = torch.load(a.src, map_location="cpu", weights_only=False)
    src = {g: {k: v.clone() for k, v in sd[g].items()} for g in ("actor_state_dict", "critic_state_dict")}
    if a.actor_zeros <= 0 and a.critic_zeros <= 0:
        ap.error("nothing to append: pass --actor-zeros N and/or --critic-zeros M")
    n_in = sd["actor_state_dict"]["mlp.0.weight"].shape[1]
    extra = {"actor_state_dict": a.actor_zeros, "critic_state_dict": a.critic_zeros}
    sk = np.random.default_rng(0).uniform(0.0, 1.0, (512, extra["actor_state_dict"]))
    for group in ("actor_state_dict", "critic_state_dict"):
        g = sd[group]
        w = g["mlp.0.weight"]
        mean, var = torch.zeros(1, extra[group]), torch.ones(1, extra[group])
        g["mlp.0.weight"] = torch.cat([w, torch.zeros(w.shape[0], mean.shape[1], dtype=w.dtype)], dim=1)
        g["obs_normalizer._mean"] = torch.cat([g["obs_normalizer._mean"], mean], dim=1)
        g["obs_normalizer._var"] = torch.cat([g["obs_normalizer._var"], var], dim=1)
        g["obs_normalizer._std"] = torch.cat([g["obs_normalizer._std"], var.sqrt()], dim=1)
        g["obs_normalizer.count"].fill_(a.count)
        print(f"{group}: first layer {tuple(w.shape)} -> {tuple(g['mlp.0.weight'].shape)}")
    std = sd["actor_state_dict"]["distribution.std_param"]
    std.clamp_(min=a.min_std)
    sd["iter"] = 0
    sd["infos"] = None
    # first-layer shapes changed: keep the parameter groups (lr, betas, ...), drop the Adam moments
    sd["optimizer_state_dict"] = {"state": {}, "param_groups": sd["optimizer_state_dict"]["param_groups"]}

    # the expanded actor is the source function at iteration 0
    x_src = torch.randn(512, n_in)
    x_new = torch.cat([x_src, torch.as_tensor(sk, dtype=torch.float32)], dim=1)
    worst = float(
        (mlp_forward(sd["actor_state_dict"], x_new) - mlp_forward(src["actor_state_dict"], x_src)).abs().max()
    )
    print(f"expanded actor(obs{x_new.shape[1]}) vs source actor(obs{n_in}): max |diff| {worst:.2e}")
    assert worst < 1e-4, worst
    a.dst.mkdir(parents=True, exist_ok=True)
    out = a.dst / "model_0.pt"
    torch.save(sd, out)
    print(f"action std floor {a.min_std}; wrote {out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
