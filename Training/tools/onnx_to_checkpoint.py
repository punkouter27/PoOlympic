"""Rebuild an rsl_rl checkpoint from a DEPLOYED brain when its run directory is gone (Training/runs is git-ignored).

A contract brain carries everything the actor needs (observation mean / std and the MLP, tools/export_brain.py) and its
critic file carries the value net (tools/export_critic.py). This writes <dst>/model_0.pt with those weights in the
layout of a template checkpoint of the same architecture (any run of the same body: 84 obs, 512-256-128, 23 actions):
  * actor / critic MLP and normalisers from the ONNX files (std = exported std - 0.01, the epsilon export_brain adds)
  * normaliser count set to --norm-count (default 1e12 = pinned). The statistics are the brain's own; a low count lets
    them re-fit to the first rollouts (reset poses), which moves every input of the policy. 2026-11-19: the template's
    count (1,536 for a 1-iteration template, 1e6 after expand_obs) broke a 100/100 brain to 0/30 within 75 iterations
    with the actor weights frozen — and is the likely cause of the six 2026-11-13 zombie runs that fell to 0/30
  * action std set to --std (not stored in a brain; 0.15-0.2 = a careful fine-tune)
  * optimiser moments cleared, iter = 0, infos dropped
Verifies: the rebuilt actor reproduces the brain's pre-clip action on random observations.

Usage: uv run python tools/onnx_to_checkpoint.py <brain.onnx> <template model_XXXX.pt> <dst run dir> [--std 0.15]
       (the critic is read from <brain>.critic.onnx next to the brain)
       [--critic-from <other>.critic.onnx]  for a brain shipped without a critic (the hurdle brains): another brain's
       critic; if it has fewer inputs than the template's, the missing trailing inputs get zero-weight columns
       (tools/expand_obs.py's rule: mean 0, std 1), e.g. <body>_rung2.critic.onnx under a v6 hurdle actor
"""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np
import onnx
import torch
from onnx import numpy_helper

EPS = 0.01


def _init(path: Path) -> dict[str, np.ndarray]:
    return {i.name: numpy_helper.to_array(i).copy() for i in onnx.load(str(path)).graph.initializer}


def _fill(sd: dict, w: dict[str, np.ndarray], mean: np.ndarray, std_plus_eps: np.ndarray) -> None:
    for k in [k for k in sd if k.startswith("mlp.")]:
        assert tuple(sd[k].shape) == w[k].shape, f"{k}: template {tuple(sd[k].shape)} vs brain {w[k].shape}"
        sd[k] = torch.from_numpy(w[k]).to(sd[k].dtype)
    std = torch.from_numpy(std_plus_eps - EPS).clamp(min=0.0)
    sd["obs_normalizer._mean"] = torch.from_numpy(mean).to(sd["obs_normalizer._mean"].dtype)
    sd["obs_normalizer._std"] = std.to(sd["obs_normalizer._std"].dtype)
    sd["obs_normalizer._var"] = (std**2).to(sd["obs_normalizer._var"].dtype)


def _grow(w: dict[str, np.ndarray], n: int) -> dict[str, np.ndarray]:
    """Append zero-weight trailing inputs to a critic up to n inputs (normaliser mean 0, std 1)."""
    extra = n - w["mlp.0.weight"].shape[1]
    assert extra >= 0, f"critic has {w['mlp.0.weight'].shape[1]} inputs, template {n}"
    if extra:
        w = dict(w)
        w["mlp.0.weight"] = np.pad(w["mlp.0.weight"], ((0, 0), (0, extra)))
        w["mean"] = np.pad(w["mean"], ((0, 0), (0, extra)))
        w["std"] = np.pad(w["std"], ((0, 0), (0, extra)), constant_values=1.0 + EPS)
    return w


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("brain", type=Path)
    ap.add_argument("template", type=Path)
    ap.add_argument("dst", type=Path)
    ap.add_argument("--std", type=float, default=0.15)
    ap.add_argument(
        "--lr",
        type=float,
        default=3e-4,
        help="optimiser learning rate (the template's adaptive lr is not "
        "this brain's; rsl_rl restores lr from the checkpoint). 2026-11-19: a 1-iteration template carried 1e-5",
    )
    ap.add_argument(
        "--norm-count", type=float, default=1e12, help="observation-normaliser sample count (high = pinned)"
    )
    ap.add_argument("--critic-from", type=Path, default=None, help="critic ONNX to use instead of <brain>.critic.onnx")
    a = ap.parse_args()
    actor = _init(a.brain)
    critic = _init(a.critic_from or a.brain.with_suffix("").with_suffix(".critic.onnx"))
    sd = torch.load(a.template, map_location="cpu", weights_only=False)
    critic = _grow(critic, sd["critic_state_dict"]["mlp.0.weight"].shape[1])
    _fill(sd["actor_state_dict"], actor, actor["obs_mean"], actor["obs_std"])
    _fill(sd["critic_state_dict"], critic, critic["mean"], critic["std"])
    sd["actor_state_dict"]["distribution.std_param"].fill_(a.std)
    for g in ("actor_state_dict", "critic_state_dict"):
        sd[g]["obs_normalizer.count"].fill_(a.norm_count)
    if "optimizer_state_dict" in sd:
        sd["optimizer_state_dict"]["state"] = {}  # Adam moments belong to the template's weights
        for g in sd["optimizer_state_dict"]["param_groups"]:
            g["lr"] = a.lr
    sd["iter"] = 0
    sd["infos"] = None

    # check: rebuilt actor == the brain's graph up to the action mapping (ctrl = default + 0.25 * action, clipped)
    import onnxruntime as ort

    sess = ort.InferenceSession(str(a.brain), providers=["CPUExecutionProvider"])
    A = sd["actor_state_dict"]
    rng = np.random.default_rng(0)
    worst = 0.0
    for o in (actor["obs_mean"] + rng.normal(0, 1, (200, actor["obs_mean"].shape[1])) * actor["obs_std"]).astype(
        np.float32
    ):
        x = (o - A["obs_normalizer._mean"][0].numpy()) / (A["obs_normalizer._std"][0].numpy() + EPS)
        for i in (0, 2, 4, 6):
            x = x @ A[f"mlp.{i}.weight"].numpy().T + A[f"mlp.{i}.bias"].numpy()
            if i < 6:
                x = np.where(x > 0, x, np.expm1(x))
        ctrl = np.clip(actor["default_pos"][0] + 0.25 * x, actor["range_lo"][0], actor["range_hi"][0])
        worst = max(worst, float(np.abs(sess.run(None, {sess.get_inputs()[0].name: o[None]})[0][0] - ctrl).max()))
    a.dst.mkdir(parents=True, exist_ok=True)
    torch.save(sd, a.dst / "model_0.pt")
    print(
        f"{a.brain.name} -> {a.dst / 'model_0.pt'} (template {a.template.name}, action std {a.std}): ctrl vs brain {worst:.2e}"
    )
    return 0 if worst < 1e-4 else 1


if __name__ == "__main__":
    raise SystemExit(main())
