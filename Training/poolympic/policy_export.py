"""A11 — ONNX policy export (DESIGN.md §3).

Graph:  obs[1,84] (contract v4 brains: obs[1,95], the stance-skill block appended) --(obs - mean) / std, clip ±CLIP_OBS--> MLP 512-256-128 ELU --> action_raw[1,23]
        ctrl[1,23] = clip(default + ACTION_SCALE * action_raw, range_lo, range_hi)
Unity copies ctrl straight into mjData.ctrl and feeds action_raw back as the next `last_action` obs term.
Metadata carries the contract + fingerprint hash; Unity refuses to run on mismatch.
"""

from __future__ import annotations

import hashlib
import json
from pathlib import Path

import numpy as np
import onnx
import torch
from torch import nn

from . import contract as C

OPSET = 17
HIDDEN = (512, 256, 128)
COMPACT_HIDDEN = (256, 128, 64)
CLIP_OBS = 100.0


def make_mlp(obs_dim: int = C.OBS_DIM, act_dim: int = C.NUM_ACTIONS, hidden: tuple[int, ...] = HIDDEN) -> nn.Sequential:
    layers, d = [], obs_dim
    for h in hidden:
        layers += [nn.Linear(d, h), nn.ELU()]
        d = h
    layers.append(nn.Linear(d, act_dim))
    return nn.Sequential(*layers)


def distill_student(
    teacher: nn.Module,
    obs_samples: torch.Tensor,
    student_hidden: tuple[int, ...] = COMPACT_HIDDEN,
    steps: int = 120,
    lr: float = 3e-3,
) -> nn.Sequential:
    """Item #18: Lightweight behavioral-cloning distillation from a 512-256-128 teacher into a compact student MLP."""
    teacher = teacher.eval()
    obs_dim = int(obs_samples.shape[1])
    with torch.no_grad():
        target = teacher(obs_samples)
    act_dim = int(target.shape[1])
    student = make_mlp(obs_dim, act_dim, hidden=student_hidden).to(obs_samples.device)
    opt = torch.optim.Adam(student.parameters(), lr=lr)
    loss_fn = nn.MSELoss()
    for _ in range(max(1, steps)):
        opt.zero_grad(set_to_none=True)
        loss = loss_fn(student(obs_samples), target)
        loss.backward()
        opt.step()
    return student.eval()


class ExportedPolicy(nn.Module):
    def __init__(
        self, mlp: nn.Module, obs_mean, obs_std, default_pos, range_lo, range_hi, clip_obs: float | None = CLIP_OBS
    ):
        super().__init__()
        self.mlp = mlp
        self.clip_obs = clip_obs
        f = lambda x: torch.as_tensor(np.asarray(x), dtype=torch.float32).reshape(1, -1)  # noqa: E731
        self.register_buffer("obs_mean", f(obs_mean))
        self.register_buffer("obs_std", f(obs_std))
        self.register_buffer("default_pos", f(default_pos))
        self.register_buffer("range_lo", f(range_lo))
        self.register_buffer("range_hi", f(range_hi))

    def forward(self, obs: torch.Tensor):
        x = (obs - self.obs_mean) / self.obs_std
        if self.clip_obs is not None:
            x = torch.clamp(x, -self.clip_obs, self.clip_obs)
        action_raw = self.mlp(x)
        ctrl = torch.minimum(
            torch.maximum(self.default_pos + C.ACTION_SCALE * action_raw, self.range_lo), self.range_hi
        )
        return ctrl, action_raw


def export(policy: ExportedPolicy, path: Path, metadata: dict[str, str], dynamic_batch: bool = False) -> Path:
    policy = policy.eval().cpu()
    dummy = torch.zeros(1, policy.obs_mean.shape[1])  # 84 (v3), 95 (v4), or 90 (v5) inputs
    path.parent.mkdir(parents=True, exist_ok=True)
    dyn = {"obs": {0: "batch"}, "ctrl": {0: "batch"}, "action_raw": {0: "batch"}} if dynamic_batch else None
    torch.onnx.export(
        policy,
        (dummy,),
        str(path),
        input_names=["obs"],
        output_names=["ctrl", "action_raw"],
        opset_version=OPSET,
        dynamic_axes=dyn,
        dynamo=False,
    )
    model = onnx.load(str(path))
    for k, v in metadata.items():
        entry = model.metadata_props.add()
        entry.key, entry.value = k, v
    onnx.checker.check_model(model)
    onnx.save(model, str(path))
    # Sidecar for Unity: the Inference Engine does not expose ONNX metadata_props at runtime.
    sidecar = {k.replace("poolympic.", ""): v for k, v in metadata.items() if k != "poolympic.contract_json"}
    sidecar["onnx_sha256"] = hashlib.sha256(path.read_bytes()).hexdigest()
    Path(str(path) + ".json").write_text(json.dumps(sidecar, indent=1))
    return path


def standard_metadata(contract: dict, name: str, contract_version: int | None = None) -> dict[str, str]:
    """contract_version: 4 for stance-skill brains (95 obs); default = the contract's base version (3, 84 obs)."""
    return {
        "poolympic.name": name,
        "poolympic.contract_version": str(contract_version or contract["contract_version"]),
        "poolympic.fingerprint_sha256": contract["fingerprint_sha256"] or "",
        "poolympic.mujoco_version": contract["mujoco_version"],
        "poolympic.timestep": repr(contract["timestep"]),
        "poolympic.decimation": str(contract["decimation"]),
        "poolympic.actuators": json.dumps([a["name"] for a in contract["actuators"]]),
        "poolympic.contract_json": json.dumps(contract, separators=(",", ":")),
    }
