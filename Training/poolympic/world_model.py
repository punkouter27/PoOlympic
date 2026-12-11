"""SuperMimic differentiable world model + SHAC analytic BPTT for PoOlympic (Unity / mjlab, self-contained).

Learns one shared differentiable residual dynamics model (`AthleteWorldModel`) per PoOlympic athlete body
(`matt`, `grandma`, `kim`, `zombie`, `tong`) from MuJoCo 3.11.0 transitions in exact contract observation space
(`84 -> 23` v3 or `95 -> 23` v4), then optimizes an `rsl_rl`-compatible actor via Short-Horizon Actor-Critic (SHAC)
backpropagation-through-time with soft termination weights `c_{t+1} = c_t * (1 - sigmoid(fall_logit_t))` and direct
obs-only critic bootstrapping (no EMA target network).

Saved checkpoints match the `rsl_rl` `model_*.pt` schema (`actor_state_dict`, `critic_state_dict`,
`obs_normalizer._mean/_var/_std/count`, `mlp.*`, `distribution.std_param`) so they drop directly into
`tools/export_brain.py`, `tools/warm_start.py`, and `tools/train_queue.ps1` with zero Unity changes.
"""

from __future__ import annotations

import json
import math
from collections.abc import Callable
from pathlib import Path

import mujoco
import numpy as np
import torch
from torch import nn

from . import bodies
from . import contract as C
from .policy_export import HIDDEN, make_mlp

RSL_NORM_EPS = 1e-2  # matches tools/export_brain.py EmpiricalNormalization eps


class RunningMeanStd(nn.Module):
    """Online diagonal mean/variance normalizer stored in state_dict for per-body world-model reuse."""

    def __init__(self, shape: int, eps: float = 1e-4):
        super().__init__()
        self.register_buffer("mean", torch.zeros(shape, dtype=torch.float32))
        self.register_buffer("var", torch.ones(shape, dtype=torch.float32))
        self.register_buffer("count", torch.tensor(eps, dtype=torch.float64))

    @torch.no_grad()
    def update(self, x: torch.Tensor) -> None:
        if x.numel() == 0:
            return
        xf = x.detach().to(device=self.mean.device, dtype=torch.float64)
        if xf.ndim == 1:
            xf = xf.unsqueeze(0)
        b_cnt = float(xf.shape[0])
        b_mean = xf.mean(dim=0)
        b_var = xf.var(dim=0, unbiased=False)
        delta = b_mean - self.mean.to(torch.float64)
        tot = self.count + b_cnt
        new_mean = self.mean.to(torch.float64) + delta * (b_cnt / tot)
        m2 = self.var.to(torch.float64) * self.count + b_var * b_cnt + delta.pow(2) * (self.count * b_cnt / tot)
        self.mean.copy_(new_mean.to(torch.float32))
        self.var.copy_((m2 / tot).clamp(min=1e-6).to(torch.float32))
        self.count.copy_(tot)

    def normalize(self, x: torch.Tensor, clip: float = 10.0) -> torch.Tensor:
        out = (x - self.mean) / torch.sqrt(self.var + 1e-6)
        return out.clamp(-clip, clip) if clip > 0 else out


def _median_sample_weights(per_sample: torch.Tensor, mult: float) -> torch.Tensor:
    if mult <= 0.0 or per_sample.numel() < 4:
        return torch.ones_like(per_sample)
    med = torch.median(per_sample.detach()).clamp(min=1e-6)
    cap = float(mult) * med
    return torch.clamp(cap / per_sample.detach().clamp(min=1e-6), max=1.0)


class AthleteWorldModel(nn.Module):
    """Per-body differentiable residual dynamics model: (obs_t, act_t) -> (obs_{t+1}, rew_t, fall_logit_t)."""

    def __init__(self, obs_dim: int = C.OBS_DIM, act_dim: int = C.NUM_ACTIONS, hidden: tuple[int, ...] = (256, 256)):
        super().__init__()
        self.obs_dim = int(obs_dim)
        self.act_dim = int(act_dim)
        self.hidden = tuple(int(h) for h in hidden)
        self.in_rms = RunningMeanStd(self.obs_dim + self.act_dim)
        self.delta_rms = RunningMeanStd(self.obs_dim)
        layers: list[nn.Module] = []
        d = self.obs_dim + self.act_dim
        for h in self.hidden:
            layers += [nn.Linear(d, h), nn.ELU()]
            d = h
        self.trunk = nn.Sequential(*layers)
        self.delta_head = nn.Linear(d, self.obs_dim)
        self.reward_head = nn.Linear(d, 1)
        self.fall_head = nn.Linear(d, 1)

    def forward(self, obs: torch.Tensor, act: torch.Tensor) -> tuple[torch.Tensor, torch.Tensor, torch.Tensor]:
        x = self.in_rms.normalize(torch.cat([obs, act], dim=-1), clip=10.0)
        h = self.trunk(x)
        delta_n = self.delta_head(h)
        delta = delta_n * torch.sqrt(self.delta_rms.var + 1e-6) + self.delta_rms.mean
        rew = self.reward_head(h).squeeze(-1)
        fall_logit = self.fall_head(h).squeeze(-1)
        return obs + delta, rew, fall_logit


class AthleteImaginedCritic(nn.Module):
    """Direct obs-only critic V_img(obs) for SHAC terminal bootstrapping (no EMA target network)."""

    def __init__(self, obs_dim: int = C.OBS_DIM, hidden: tuple[int, ...] = (256, 128)):
        super().__init__()
        layers: list[nn.Module] = []
        d = int(obs_dim)
        for h in hidden:
            layers += [nn.Linear(d, h), nn.ELU()]
            d = h
        layers.append(nn.Linear(d, 1))
        self.net = nn.Sequential(*layers)

    def forward(self, obs: torch.Tensor) -> torch.Tensor:
        return self.net(obs).squeeze(-1)


class RslCompatibleActor(nn.Module):
    """Actor matching rsl_rl / tools/export_brain.py math: mlp((obs - mean) / (std + 1e-2))."""

    def __init__(
        self,
        obs_dim: int = C.OBS_DIM,
        act_dim: int = C.NUM_ACTIONS,
        hidden: tuple[int, ...] = HIDDEN,
        init_std: float = 0.5,
    ):
        super().__init__()
        self.obs_dim = int(obs_dim)
        self.act_dim = int(act_dim)
        self.hidden = tuple(int(h) for h in hidden)
        self.mlp = make_mlp(self.obs_dim, self.act_dim, hidden=self.hidden)
        with torch.no_grad():
            self.mlp[-1].weight.mul_(0.05)
            self.mlp[-1].bias.zero_()
        self.register_buffer("obs_mean", torch.zeros(1, self.obs_dim, dtype=torch.float32))
        self.register_buffer("obs_var", torch.ones(1, self.obs_dim, dtype=torch.float32))
        self.register_buffer("obs_std", torch.ones(1, self.obs_dim, dtype=torch.float32))
        self.register_buffer("obs_count", torch.tensor(1e4, dtype=torch.float32))
        self.std_param = nn.Parameter(torch.full((self.act_dim,), float(init_std), dtype=torch.float32))

    @torch.no_grad()
    def fit_normalizer(self, obs: torch.Tensor) -> None:
        if obs.numel() == 0:
            return
        o = obs.detach().to(device=self.obs_mean.device, dtype=torch.float32)
        m = o.mean(dim=0, keepdim=True)
        v = o.var(dim=0, unbiased=False, keepdim=True).clamp(min=1e-4)
        self.obs_mean.copy_(m)
        self.obs_var.copy_(v)
        self.obs_std.copy_(torch.sqrt(v))
        self.obs_count.fill_(float(max(1000, o.shape[0])))

    def forward(self, obs: torch.Tensor) -> torch.Tensor:
        x = (obs - self.obs_mean) / (self.obs_std + RSL_NORM_EPS)
        return self.mlp(x)

    def to_rsl_checkpoint(self, critic: AthleteImaginedCritic | None = None, iteration: int = 0) -> dict[str, object]:
        """Export an rsl_rl-compatible dict accepted by `tools/export_brain.py` and `tools/warm_start.py`."""
        actor_sd: dict[str, torch.Tensor] = {
            "obs_normalizer._mean": self.obs_mean.detach().cpu().clone(),
            "obs_normalizer._var": self.obs_var.detach().cpu().clone(),
            "obs_normalizer._std": self.obs_std.detach().cpu().clone(),
            "obs_normalizer.count": self.obs_count.detach().cpu().clone(),
            "distribution.std_param": self.std_param.detach().cpu().clamp(min=0.1).clone(),
        }
        for k, v in self.mlp.state_dict().items():
            actor_sd[f"mlp.{k}"] = v.detach().cpu().clone()

        critic_sd: dict[str, torch.Tensor] = {
            "obs_normalizer._mean": self.obs_mean.detach().cpu().clone(),
            "obs_normalizer._var": self.obs_var.detach().cpu().clone(),
            "obs_normalizer._std": self.obs_std.detach().cpu().clone(),
            "obs_normalizer.count": self.obs_count.detach().cpu().clone(),
        }
        if critic is not None:
            for k, v in critic.net.state_dict().items():
                critic_sd[f"mlp.{k}"] = v.detach().cpu().clone()

        return {
            "actor_state_dict": actor_sd,
            "critic_state_dict": critic_sd,
            "iter": int(iteration),
            "infos": None,
        }

    def load_rsl_checkpoint(self, ckpt: dict[str, object]) -> None:
        sd = ckpt["actor_state_dict"]
        assert isinstance(sd, dict)
        self.obs_mean.copy_(sd["obs_normalizer._mean"].to(self.obs_mean.device))
        self.obs_var.copy_(sd["obs_normalizer._var"].to(self.obs_var.device))
        self.obs_std.copy_(sd["obs_normalizer._std"].to(self.obs_std.device))
        if "obs_normalizer.count" in sd:
            self.obs_count.copy_(sd["obs_normalizer.count"].to(self.obs_count.device))
        if "distribution.std_param" in sd:
            with torch.no_grad():
                self.std_param.copy_(sd["distribution.std_param"].to(self.std_param.device))
        mlp_sd = {k[len("mlp.") :]: v for k, v in sd.items() if k.startswith("mlp.")}
        self.mlp.load_state_dict(mlp_sd)


def imagine_rollout_diff(
    world_model: AthleteWorldModel,
    policy_fn: Callable[[torch.Tensor, int], torch.Tensor],
    init_obs: torch.Tensor,
    horizon: int = 8,
    rew_clip: float = 10.0,
) -> dict[str, torch.Tensor]:
    """Differentiable H-step imagined rollout through AthleteWorldModel with soft survival weights."""
    B = init_obs.shape[0]
    obs = init_obs
    surv = torch.ones((B,), device=init_obs.device, dtype=init_obs.dtype)
    states_list: list[torch.Tensor] = []
    rewards_list: list[torch.Tensor] = []
    falls_list: list[torch.Tensor] = []
    surv_list: list[torch.Tensor] = []

    for t in range(max(1, int(horizon))):
        act = policy_fn(obs, t)
        nxt_obs, rew, fall_logit = world_model(obs, act)
        fall_p = torch.sigmoid(fall_logit)
        surv_list.append(surv)
        states_list.append(nxt_obs)
        rewards_list.append(rew.clamp(-rew_clip, rew_clip))
        falls_list.append(fall_p)
        surv = surv * (1.0 - fall_p).clamp(0.0, 1.0)
        obs = nxt_obs

    return {
        "states": torch.stack(states_list, dim=0),
        "rewards": torch.stack(rewards_list, dim=0),
        "fall_prob": torch.stack(falls_list, dim=0),
        "survival": torch.stack(surv_list, dim=0),
        "final_survival": surv,
        "final_obs": obs,
    }


def shac_imagined_return(
    rewards: torch.Tensor,
    survival: torch.Tensor,
    final_survival: torch.Tensor,
    final_value: torch.Tensor,
    gamma: float = 0.99,
) -> torch.Tensor:
    """SuperMimic SHAC objective: sum_{t=0}^{H-1} gamma^t c_t r_t + gamma^H c_H V_img(o_H)."""
    H = rewards.shape[0]
    gammas = torch.pow(
        torch.tensor(gamma, device=rewards.device, dtype=rewards.dtype),
        torch.arange(H, device=rewards.device, dtype=rewards.dtype),
    ).view(H, 1)
    return (gammas * survival * rewards).sum(dim=0) + (gamma**H) * final_survival * final_value


def collect_mujoco_transitions(
    body_name: str = "matt",
    episodes: int = 6,
    steps_per_ep: int = 50,
    policy_fn: Callable[[np.ndarray], np.ndarray] | None = None,
    seed: int = 0,
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """Collect real MuJoCo 3.11.0 transitions for `body_name` in exact PoOlympic contract v3 obs space (84 -> 23)."""
    b = bodies.BODIES[body_name]
    gait = C.body_gait(json.loads(b.contract_json.read_text())) if b.contract_json.exists() else None
    m = mujoco.MjModel.from_xml_path(str(b.scene_xml))
    d = mujoco.MjData(m)
    ath = C.Athlete.bind(m)
    rng = np.random.default_rng(seed)

    stand_h = float(m.key_qpos[m.key("default").id, ath.root_qposadr + 2])
    S, A, NS, R, F = [], [], [], [], []
    for _ in range(max(1, int(episodes))):
        mujoco.mj_resetDataKeyframe(m, d, m.key("default").id)
        d.qpos[ath.joint_qposadr] += rng.normal(0.0, 0.03, size=len(ath.joint_qposadr))
        mujoco.mj_forward(m, d)
        cmd = np.array([rng.uniform(-0.3, 1.0), rng.uniform(-0.3, 0.3), rng.uniform(-0.4, 0.4)], dtype=np.float64)
        phase = 0.0
        last_act = np.zeros(C.NUM_ACTIONS, dtype=np.float64)

        for _ in range(max(1, int(steps_per_ep))):
            phase = C.advance_phase(phase, cmd) if gait is None else C.advance_phase_clock(phase, cmd, gait)
            obs = C.build_obs(ath, d.qpos, d.qvel, cmd, phase, last_act).astype(np.float32)
            if policy_fn is not None:
                act = np.asarray(policy_fn(obs), dtype=np.float32)
            else:
                act = rng.uniform(-0.4, 0.4, size=C.NUM_ACTIONS).astype(np.float32)
            ctrl = C.action_to_ctrl(ath, act.astype(np.float64))
            d.ctrl[ath.actuator_ids] = ctrl
            for _ in range(C.DECIMATION):
                mujoco.mj_step(m, d)
            next_phase = C.advance_phase(phase, cmd) if gait is None else C.advance_phase_clock(phase, cmd, gait)
            nxt = C.build_obs(ath, d.qpos, d.qvel, cmd, next_phase, act.astype(np.float64)).astype(np.float32)
            pelvis_z = float(d.qpos[2])
            upright = float(-nxt[8])  # projected_gravity z is -1 when upright
            fell = 1.0 if (pelvis_z < 0.55 * stand_h or upright < 0.3) else 0.0
            vel_err = float(np.sum((nxt[0:2] - cmd[0:2]) ** 2))
            rew = math.exp(-vel_err) + 0.5 * max(0.0, upright) - 2.0 * fell
            S.append(obs)
            A.append(act)
            NS.append(nxt)
            R.append(rew)
            F.append(fell)
            last_act = act.astype(np.float64)
            if fell > 0.5:
                break

    return (
        np.asarray(S, dtype=np.float32),
        np.asarray(A, dtype=np.float32),
        np.asarray(NS, dtype=np.float32),
        np.asarray(R, dtype=np.float32),
        np.asarray(F, dtype=np.float32),
    )


def build_motion_tracking_windows(
    body_name: str,
    motion_npz: Path,
    horizon: int = 8,
    pd_vel_gain: float = 0.05,
) -> tuple[np.ndarray, np.ndarray]:
    """Convert an `assets/motions/*.npz` retargeted BVH clip into (obs_windows, act_target_windows) in contract space."""
    b = bodies.BODIES[body_name]
    gait = C.body_gait(json.loads(b.contract_json.read_text())) if b.contract_json.exists() else None
    m = mujoco.MjModel.from_xml_path(str(b.scene_xml))
    d = mujoco.MjData(m)
    ath = C.Athlete.bind(m)

    pack = np.load(str(motion_npz), allow_pickle=True)
    fps = float(np.asarray(pack["fps"]).reshape(-1)[0]) if "fps" in pack else 50.0
    dt = 1.0 / max(1.0, fps)
    qpos_seq = np.asarray(pack["qpos"], dtype=np.float64)
    T = len(qpos_seq)
    if T < 3:
        raise ValueError(f"motion clip {motion_npz} has only {T} frames (need >= 3)")

    obs_seq = np.zeros((T - 1, C.OBS_DIM), dtype=np.float32)
    act_seq = np.zeros((T - 1, C.NUM_ACTIONS), dtype=np.float32)
    q0 = m.qpos0.copy()
    q1 = m.qpos0.copy()
    vel = np.zeros(m.nv, dtype=np.float64)
    phase = 0.0
    last_act = np.zeros(C.NUM_ACTIONS, dtype=np.float64)
    nq_clip = min(qpos_seq.shape[1], m.nq)

    for i in range(T - 1):
        q0[:nq_clip] = qpos_seq[i, :nq_clip]
        q1[:nq_clip] = qpos_seq[i + 1, :nq_clip]
        mujoco.mj_differentiatePos(m, vel, dt, q0, q1)
        d.qpos[:] = q0
        d.qvel[:] = vel
        mujoco.mj_forward(m, d)
        # Derive commanded planar heading velocity directly from the clip's root motion.
        vx, vy, wz = float(vel[0]), float(vel[1]), float(vel[5])
        cmd = np.array([vx, vy, wz], dtype=np.float64)
        phase = C.advance_phase(phase, cmd) if gait is None else C.advance_phase_clock(phase, cmd, gait)
        obs_seq[i] = C.build_obs(ath, d.qpos, d.qvel, cmd, phase, last_act).astype(np.float32)

        q_next = q1[ath.joint_qposadr] + pd_vel_gain * vel[ath.joint_dofadr]
        q_next = np.clip(q_next, ath.range_lo, ath.range_hi)
        act = np.clip((q_next - ath.default_pos) / C.ACTION_SCALE, -4.0, 4.0)
        act_seq[i] = act.astype(np.float32)
        last_act = act

    K = max(2, min(int(horizon), len(obs_seq)))
    obs_wins = np.stack([obs_seq[s : s + K] for s in range(len(obs_seq) - K + 1)], axis=0)
    act_wins = np.stack([act_seq[s : s + K] for s in range(len(act_seq) - K + 1)], axis=0)
    return obs_wins, act_wins


class PoOlympicSHACTrainer:
    """SuperMimic world-model + SHAC BPTT trainer for any PoOlympic athlete body."""

    def __init__(
        self,
        body_name: str = "matt",
        obs_dim: int = C.OBS_DIM,
        act_dim: int = C.NUM_ACTIONS,
        device: str | torch.device = "cpu",
        hidden: tuple[int, ...] = (256, 256),
        horizon: int = 8,
        wm_lr: float = 1e-3,
        critic_lr: float = 1e-3,
        median_clip: float = 5.0,
    ):
        self.body_name = str(body_name)
        self.obs_dim = int(obs_dim)
        self.act_dim = int(act_dim)
        self.device = torch.device(device)
        self.horizon = max(1, int(horizon))
        self.median_clip = float(median_clip)

        self.world_model = AthleteWorldModel(self.obs_dim, self.act_dim, hidden=hidden).to(self.device)
        self.critic = AthleteImaginedCritic(self.obs_dim).to(self.device)
        self.opt_wm = torch.optim.Adam(self.world_model.parameters(), lr=wm_lr)
        self.opt_crit = torch.optim.Adam(self.critic.parameters(), lr=critic_lr)

    def fit_world_model(
        self,
        states: np.ndarray,
        actions: np.ndarray,
        next_states: np.ndarray,
        rewards: np.ndarray,
        falls: np.ndarray,
        epochs: int = 25,
        batch_size: int = 256,
        seed: int = 0,
    ) -> dict[str, float]:
        torch.manual_seed(seed)
        s_t = torch.from_numpy(states.astype(np.float32)).to(self.device)
        a_t = torch.from_numpy(actions.astype(np.float32)).to(self.device)
        ns_t = torch.from_numpy(next_states.astype(np.float32)).to(self.device)
        r_t = torch.from_numpy(rewards.astype(np.float32)).to(self.device)
        f_t = torch.from_numpy(falls.astype(np.float32)).to(self.device)

        self.world_model.in_rms.update(torch.cat([s_t, a_t], dim=-1))
        self.world_model.delta_rms.update(ns_t - s_t)
        N = int(s_t.shape[0])
        bs = min(int(batch_size), N)
        loss_start, loss_end = 0.0, 0.0

        for ep in range(max(1, int(epochs))):
            perm = torch.randperm(N, device=self.device)
            ep_loss, batches = 0.0, 0
            for start in range(0, N, bs):
                idx = perm[start : start + bs]
                pred_ns, pred_r, fall_logit = self.world_model(s_t[idx], a_t[idx])
                s_err = (pred_ns - ns_t[idx]).pow(2).mean(dim=-1)
                r_err = (pred_r - r_t[idx]).pow(2)
                f_err = nn.functional.binary_cross_entropy_with_logits(fall_logit, f_t[idx], reduction="none")
                per_sample = s_err + 0.25 * r_err + 0.1 * f_err
                per_sample = per_sample * _median_sample_weights(per_sample, self.median_clip)
                loss = per_sample.mean()
                if torch.isfinite(loss):
                    self.opt_wm.zero_grad(set_to_none=True)
                    loss.backward()
                    torch.nn.utils.clip_grad_norm_(self.world_model.parameters(), 1.0)
                    self.opt_wm.step()
                    ep_loss += float(loss.detach().item())
                    batches += 1
            mean_l = ep_loss / max(1, batches)
            if ep == 0:
                loss_start = mean_l
            loss_end = mean_l

        with torch.no_grad():
            pred_ns, _, _ = self.world_model(s_t, a_t)
            mse = float((pred_ns - ns_t).pow(2).mean().item())
        return {"wm_loss_start": loss_start, "wm_loss_end": loss_end, "wm_one_step_mse": mse, "transitions": float(N)}

    def train_actor_shac(
        self,
        actor: RslCompatibleActor,
        init_states: np.ndarray,
        *,
        ref_windows: np.ndarray | None = None,
        act_windows: np.ndarray | None = None,
        epochs: int = 20,
        batch_size: int = 128,
        actor_lr: float = 3e-4,
        gamma: float = 0.99,
        track_scale: float = 2.0,
        wm_rew_weight: float = 0.25,
        bc_weight: float = 0.25,
        seed: int = 1,
    ) -> dict[str, float]:
        """Optimize `actor` via SuperMimic SHAC BPTT through frozen `AthleteWorldModel` (+ optional BVH clip tracking)."""
        torch.manual_seed(seed)
        actor.to(self.device)
        opt_a = torch.optim.Adam(actor.mlp.parameters(), lr=actor_lr)

        if ref_windows is not None:
            ref_t = torch.from_numpy(ref_windows.astype(np.float32)).to(self.device)  # (N, K, D)
            N, K, _ = ref_t.shape
            H = max(1, K - 1)
            s0_all = ref_t[:, 0]
            act_t = (
                torch.from_numpy(act_windows.astype(np.float32)).to(self.device) if act_windows is not None else None
            )
        else:
            s0_all = torch.from_numpy(init_states.astype(np.float32)).to(self.device)
            N = int(s0_all.shape[0])
            H = self.horizon
            ref_t = None
            act_t = None

        wm_req = [p.requires_grad for p in self.world_model.parameters()]
        for p in self.world_model.parameters():
            p.requires_grad_(False)

        ret_start, ret_end, fall_end = 0.0, 0.0, 0.0
        bs = min(int(batch_size), N)
        try:
            for ep in range(max(1, int(epochs))):
                perm = torch.randperm(N, device=self.device)
                ep_ret, ep_fall, batches = 0.0, 0.0, 0
                for start in range(0, N, bs):
                    idx = perm[start : start + bs]
                    init_s = s0_all[idx]
                    for p in self.critic.parameters():
                        p.requires_grad_(False)

                    roll = imagine_rollout_diff(
                        self.world_model,
                        lambda s, _t: actor(s),
                        init_s,
                        horizon=H,
                    )
                    if ref_t is not None:
                        ref_future = ref_t[idx, 1:].transpose(0, 1)  # (H, B, D)
                        track_mse = (roll["states"] - ref_future).pow(2).mean(dim=-1)
                        step_rew = torch.exp(-float(track_scale) * track_mse) + float(wm_rew_weight) * roll["rewards"]
                    else:
                        step_rew = roll["rewards"]

                    final_v = self.critic(roll["final_obs"]).clamp(-100.0, 100.0)
                    shac_ret = shac_imagined_return(
                        step_rew,
                        roll["survival"],
                        roll["final_survival"],
                        final_v,
                        gamma=gamma,
                    )
                    actor_loss = -shac_ret.mean()
                    if act_t is not None and bc_weight > 0.0:
                        bc_pred = actor(init_s)
                        actor_loss = actor_loss + float(bc_weight) * (bc_pred - act_t[idx, 0]).pow(2).mean()

                    if torch.isfinite(actor_loss):
                        opt_a.zero_grad(set_to_none=True)
                        actor_loss.backward()
                        torch.nn.utils.clip_grad_norm_(actor.mlp.parameters(), 1.0)
                        opt_a.step()

                    # Direct critic regression on detached imagined returns (no EMA target network).
                    for p in self.critic.parameters():
                        p.requires_grad_(True)
                    v_pred = self.critic(init_s.detach())
                    c_loss = (v_pred - shac_ret.detach().clamp(-100.0, 100.0)).pow(2).mean()
                    if torch.isfinite(c_loss):
                        self.opt_crit.zero_grad(set_to_none=True)
                        c_loss.backward()
                        torch.nn.utils.clip_grad_norm_(self.critic.parameters(), 1.0)
                        self.opt_crit.step()

                    ep_ret += float(shac_ret.detach().mean().item())
                    ep_fall += float(roll["fall_prob"].detach().mean().item())
                    batches += 1

                mean_r = ep_ret / max(1, batches)
                if ep == 0:
                    ret_start = mean_r
                ret_end = mean_r
                fall_end = ep_fall / max(1, batches)
        finally:
            for p, req in zip(self.world_model.parameters(), wm_req, strict=True):
                p.requires_grad_(req)

        return {"shac_return_start": ret_start, "shac_return_end": ret_end, "shac_fall_end": fall_end}

    def save(self, path: Path) -> Path:
        path = Path(path)
        path.parent.mkdir(parents=True, exist_ok=True)
        torch.save(
            {
                "format": "poolympic_world_model_v1",
                "body": self.body_name,
                "obs_dim": self.obs_dim,
                "act_dim": self.act_dim,
                "hidden": list(self.world_model.hidden),
                "world_model": self.world_model.state_dict(),
                "critic": self.critic.state_dict(),
            },
            str(path),
        )
        return path

    def load(self, path: Path, *, load_critic: bool = False) -> None:
        sd = torch.load(str(path), map_location=self.device, weights_only=False)
        if sd.get("body") != self.body_name:
            raise ValueError(f"world model body {sd.get('body')!r} != {self.body_name!r}")
        if int(sd["obs_dim"]) != self.obs_dim or int(sd["act_dim"]) != self.act_dim:
            raise ValueError(f"world model dims ({sd['obs_dim']}, {sd['act_dim']}) != ({self.obs_dim}, {self.act_dim})")
        self.world_model.load_state_dict(sd["world_model"])
        if load_critic and "critic" in sd:
            self.critic.load_state_dict(sd["critic"])
