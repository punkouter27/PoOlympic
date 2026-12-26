"""PoOlympics mjlab tasks. Loaded through the `mjlab.tasks` entry point (pyproject.toml).
A process registers the tasks of its body only ($POOLYMPIC_BODY, default matt — contract/mdp load that body)."""

from mjlab.rl import MjlabOnPolicyRunner
from mjlab.tasks.registry import register_mjlab_task

from .. import bodies


def _patch_rsl_code_state() -> None:
    """rsl_rl stores `git diff` in every run with strict UTF-8; parallel sessions' uncommitted files (non-UTF-8 bytes)
    made that crash the launch (2026-09-30). Same file, invalid bytes replaced."""
    import builtins

    import rsl_rl.utils.logger as L

    orig = L.Logger._store_code_state
    if getattr(orig, "_poolympic", False):
        return

    def store(self):
        real_open = builtins.open

        def lenient(file, mode="r", *a, **kw):
            if "b" not in mode and str(file).endswith(".diff"):
                kw["errors"] = "replace"
            return real_open(file, mode, *a, **kw)

        builtins.open = lenient
        try:
            return orig(self)
        finally:
            builtins.open = real_open

    store._poolympic = True
    L.Logger._store_code_state = store


_patch_rsl_code_state()


def _low_entropy(rl, coef: float = 0.001):
    rl.algorithm.entropy_coef = coef
    return rl


def _register_fast(task_id: str, fn, exp: str, its: int, runner, entropy: float | None = None) -> None:
    """`<task_id>-Fast` (STAGED 2026-10-11, not trained): the same recipe on the fast training sim (matt_env.fast_sim:
    8192 envs, one pool cube, nconmax 64 / njmax 256) with the 8-mini-batch PPO cfg; `its` = half the 4096-env run's
    (twice the samples per iteration), checkpoints every 50. The buffers hold for the self-colliding bodies too: CPU
    MuJoCo peaks of the deployed Rung 0 / Rung 2 brains in the G1 drills, 4-cube scene, are 30-34 contacts / 120-136
    rows per world on MATT, zombie, GRANDMA and KIM alike (12 contacts / 48 rows of that are the 3 parked cubes)."""
    from .matt_env import fast_sim, matt_ppo_v5_cfg

    rl = matt_ppo_v5_cfg(exp, max_iterations=its)
    if entropy is not None:
        rl.algorithm.entropy_coef = entropy
    register_mjlab_task(
        task_id=task_id + "-Fast", env_cfg=fast_sim(fn()), play_env_cfg=fn(play=True), rl_cfg=rl, runner_cls=runner
    )


if bodies.current().name == "matt":
    from .matt_env import (
        matt_getup2_env_cfg,
        matt_getup3_env_cfg,
        matt_getup4_env_cfg,
        matt_getup5_env_cfg,
        matt_getup_env_cfg,
        matt_pedestal2_env_cfg,
        matt_pedestal_env_cfg,
        matt_ppo_cfg,
        matt_rung0_env_cfg,
        matt_rung1_env_cfg,
        matt_rung2_env_cfg,
        matt_rung2_flight2_env_cfg,
        matt_rung2_flight3_env_cfg,
        matt_rung2_flight_env_cfg,
        matt_rung2_sym2_env_cfg,
        matt_rung2_sym3_env_cfg,
        matt_rung2_sym4_env_cfg,
        matt_rung2_sym5_env_cfg,
        matt_rung2_sym_env_cfg,
    )
    from .symmetry import SymmetricRunner

    register_mjlab_task(
        task_id="PoOlympic-Matt-Getup",
        env_cfg=matt_getup_env_cfg(),
        play_env_cfg=matt_getup_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_getup", max_iterations=3000),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Getup2",
        env_cfg=matt_getup2_env_cfg(),
        play_env_cfg=matt_getup2_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_getup", max_iterations=3000),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Getup3",
        env_cfg=matt_getup3_env_cfg(),
        play_env_cfg=matt_getup3_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_getup", max_iterations=3000),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Getup4",
        env_cfg=matt_getup4_env_cfg(),
        play_env_cfg=matt_getup4_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_getup", max_iterations=2500),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Getup5",
        env_cfg=matt_getup5_env_cfg(),
        play_env_cfg=matt_getup5_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_getup", max_iterations=2500),
        runner_cls=MjlabOnPolicyRunner,
    )

    from .matt_env import matt_ppo_v5_cfg, matt_rung2_v5_env_cfg

    # recipe v5 on the current MATT body (staged): r2_v8 + fast sim + bio rewards; warm start r2_v8 it 600
    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung2-V5",
        env_cfg=matt_rung2_v5_env_cfg(),
        play_env_cfg=matt_rung2_v5_env_cfg(play=True),
        rl_cfg=matt_ppo_v5_cfg("matt_rung2", max_iterations=600),
        runner_cls=SymmetricRunner,
    )

    from .crawl_env import matt_crawl2_env_cfg, matt_crawl3_env_cfg, matt_crawl_env_cfg

    register_mjlab_task(
        task_id="PoOlympic-Matt-Crawl3",
        env_cfg=matt_crawl3_env_cfg(),
        play_env_cfg=matt_crawl3_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_crawl", max_iterations=2500),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Crawl2",
        env_cfg=matt_crawl2_env_cfg(),
        play_env_cfg=matt_crawl2_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_crawl", max_iterations=2500),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Crawl",
        env_cfg=matt_crawl_env_cfg(),
        play_env_cfg=matt_crawl_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_crawl", max_iterations=2500),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung0-Stand",
        env_cfg=matt_rung0_env_cfg(),
        play_env_cfg=matt_rung0_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_rung0", max_iterations=3000),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung1-Run",
        env_cfg=matt_rung1_env_cfg(),
        play_env_cfg=matt_rung1_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_rung1", max_iterations=3000),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung2-Omni",
        env_cfg=matt_rung2_env_cfg(),
        play_env_cfg=matt_rung2_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_rung2", max_iterations=2000),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Pedestal",
        env_cfg=matt_pedestal_env_cfg(),
        play_env_cfg=matt_pedestal_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_pedestal", max_iterations=1000),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung2-Omni-Sym",
        env_cfg=matt_rung2_sym_env_cfg(),
        play_env_cfg=matt_rung2_sym_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_rung2", max_iterations=1500),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Pedestal2",
        env_cfg=matt_pedestal2_env_cfg(),
        play_env_cfg=matt_pedestal2_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_pedestal", max_iterations=1200),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung2-Omni-Sym2",
        env_cfg=matt_rung2_sym2_env_cfg(),
        play_env_cfg=matt_rung2_sym2_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_rung2", max_iterations=2000),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung2-Omni-Sym3",
        env_cfg=matt_rung2_sym3_env_cfg(),
        play_env_cfg=matt_rung2_sym3_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_rung2", max_iterations=2000),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung2-Omni-Sym4",
        env_cfg=matt_rung2_sym4_env_cfg(),
        play_env_cfg=matt_rung2_sym4_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_rung2", max_iterations=2000),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung2-Omni-Sym5",
        env_cfg=matt_rung2_sym5_env_cfg(),
        play_env_cfg=matt_rung2_sym5_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_rung2", max_iterations=1500),
        runner_cls=SymmetricRunner,
    )

    from .sumo_env import matt_sumo_env_cfg

    register_mjlab_task(
        task_id="PoOlympic-Matt-Sumo",
        env_cfg=matt_sumo_env_cfg(),
        play_env_cfg=matt_sumo_env_cfg(play=True),
        rl_cfg=_low_entropy(matt_ppo_cfg("matt_sumo", max_iterations=1200)),
        runner_cls=SymmetricRunner,
    )
    _register_fast("PoOlympic-Matt-Sumo", matt_sumo_env_cfg, "matt_sumo", 600, SymmetricRunner)

    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung2-Flight",
        env_cfg=matt_rung2_flight_env_cfg(),
        play_env_cfg=matt_rung2_flight_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_rung2", max_iterations=1000),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung2-Flight2",
        env_cfg=matt_rung2_flight2_env_cfg(),
        play_env_cfg=matt_rung2_flight2_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_rung2", max_iterations=800),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung2-Flight3",
        env_cfg=matt_rung2_flight3_env_cfg(),
        play_env_cfg=matt_rung2_flight3_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_rung2", max_iterations=800),
        runner_cls=SymmetricRunner,
    )

    # 2026-10-11 audit (opt-in variants; nothing above changed): Rung 0 with the foot-slip / CoM terms, Rung 2
    # with the success-driven shove ramp + contact solref DR + privileged critic
    from .matt_env import matt_rung0_full_env_cfg, matt_rung2_ramp_env_cfg

    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung0-Full",
        env_cfg=matt_rung0_full_env_cfg(),
        play_env_cfg=matt_rung0_full_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_rung0", max_iterations=400),
        runner_cls=MjlabOnPolicyRunner,
    )
    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung2-Ramp",
        env_cfg=matt_rung2_ramp_env_cfg(),
        play_env_cfg=matt_rung2_ramp_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_rung2", max_iterations=600),
        runner_cls=SymmetricRunner,
    )

    def matt_rung2_ramp_4096_env_cfg(play: bool = False):
        cfg = matt_rung2_ramp_env_cfg(play=play)
        if not play:
            cfg.scene.num_envs = 4096
        return cfg

    register_mjlab_task(
        task_id="PoOlympic-Matt-Rung2-Ramp-4096",
        env_cfg=matt_rung2_ramp_4096_env_cfg(),
        play_env_cfg=matt_rung2_ramp_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("matt_rung2", max_iterations=600),
        runner_cls=SymmetricRunner,
    )
    _register_fast("PoOlympic-Matt-Rung0-Full", matt_rung0_full_env_cfg, "matt_rung0", 200, MjlabOnPolicyRunner)
    _register_fast("PoOlympic-Matt-Rung2-Ramp", matt_rung2_ramp_env_cfg, "matt_rung2", 300, SymmetricRunner)

if bodies.current().name == "matt":
    # Get-up for the roster MATT (2026-10-11: fall recovery + Event 27 need it; the 2026-09-29 Matt-Getup..5 tasks never
    # stood up). The ladder recipe that solved mattbio / GRANDMA / KIM, on MATT's own model and contract v3.
    from .getup_env import matt_getup_ladder_e_env_cfg, matt_getup_prone_env_cfg

    for _tid, _fn, _its in (
        ("PoOlympic-Matt-Getup-Ladder", matt_getup_ladder_e_env_cfg, 1500),
        ("PoOlympic-Matt-Getup-Prone", matt_getup_prone_env_cfg, 800),
    ):
        register_mjlab_task(
            task_id=_tid,
            env_cfg=_fn(),
            play_env_cfg=_fn(play=True),
            rl_cfg=matt_ppo_cfg("matt_getup", max_iterations=_its),
            runner_cls=MjlabOnPolicyRunner,
        )

if bodies.current().name == "mattbio":
    # STAGED (not trained; needs the user's OK — a physics-body change): MATT with full self-collision + bio torque caps
    # (bodies.BIO_TORQUE_CAPS). Same contract, so every MATT checkpoint warm-starts directly. POOLYMPIC_BODY=mattbio.
    from .crawl_env import matt_crawl_v5_env_cfg
    from .getup_env import (
        matt_getup_ladder_b_env_cfg,
        matt_getup_ladder_c_env_cfg,
        matt_getup_ladder_d_env_cfg,
        matt_getup_ladder_e_env_cfg,
        matt_getup_ladder_env_cfg,
        matt_getup_prone_env_cfg,
        matt_getup_rev_env_cfg,
    )
    from .matt_env import matt_ppo_v5_cfg, matt_rung0_v5_env_cfg, matt_rung2_flight_v5_env_cfg, matt_rung2_v5_env_cfg
    from .symmetry import SymmetricRunner

    for task_id, fn, exp, its, runner in (
        ("PoOlympic-MattBio-Rung0-Stand", matt_rung0_v5_env_cfg, "mattbio_rung0", 400, MjlabOnPolicyRunner),
        ("PoOlympic-MattBio-Rung2-Omni", matt_rung2_v5_env_cfg, "mattbio_rung2", 800, SymmetricRunner),
        ("PoOlympic-MattBio-Rung2-Flight", matt_rung2_flight_v5_env_cfg, "mattbio_rung2", 400, SymmetricRunner),
        ("PoOlympic-MattBio-Getup-Rev", matt_getup_rev_env_cfg, "mattbio_getup", 1500, MjlabOnPolicyRunner),
        ("PoOlympic-MattBio-Getup-Ladder", matt_getup_ladder_env_cfg, "mattbio_getup", 1500, MjlabOnPolicyRunner),
        ("PoOlympic-MattBio-Getup-Ladder-b", matt_getup_ladder_b_env_cfg, "mattbio_getup", 1500, MjlabOnPolicyRunner),
        ("PoOlympic-MattBio-Getup-Ladder-c", matt_getup_ladder_c_env_cfg, "mattbio_getup", 1500, MjlabOnPolicyRunner),
        ("PoOlympic-MattBio-Getup-Ladder-d", matt_getup_ladder_d_env_cfg, "mattbio_getup", 1500, MjlabOnPolicyRunner),
        ("PoOlympic-MattBio-Getup-Ladder-e", matt_getup_ladder_e_env_cfg, "mattbio_getup", 1500, MjlabOnPolicyRunner),
        ("PoOlympic-MattBio-Getup-Prone", matt_getup_prone_env_cfg, "mattbio_getup", 1000, MjlabOnPolicyRunner),
        ("PoOlympic-MattBio-Crawl", matt_crawl_v5_env_cfg, "mattbio_crawl", 600, MjlabOnPolicyRunner),
    ):
        rl = matt_ppo_v5_cfg(exp, max_iterations=its)
        register_mjlab_task(task_id=task_id, env_cfg=fn(), play_env_cfg=fn(play=True), rl_cfg=rl, runner_cls=runner)

if bodies.current().name == "kim":
    # KIM (2026-10-10): the GRANDMA chain on her body — Rung 0 / 1, Rung 2 (base -> cap -> bands), crawl, get-up ladder
    # (supine, then face down: prone = press-up recipe, roll = the roll ladder if her arms cannot press her up)
    from .crawl_env import grandma_crawl2_env_cfg, grandma_crawl3_env_cfg
    from .getup_env import body_getup_ladder_env_cfg, body_getup_prone_env_cfg, body_getup_roll_env_cfg
    from .kim_env import (
        kim_rung0_env_cfg,
        kim_rung0_tight_env_cfg,
        kim_rung1_env_cfg,
        kim_rung2_bands2_env_cfg,
        kim_rung2_bands3_env_cfg,
        kim_rung2_bands_env_cfg,
        kim_rung2_base_env_cfg,
        kim_rung2_cap_env_cfg,
    )
    from .matt_env import matt_ppo_cfg
    from .symmetry import SymmetricRunner

    for _tid, _fn, _exp, _its, _runner, _ent in (
        ("PoOlympic-Kim-Rung0-Stand", kim_rung0_env_cfg, "kim_rung0", 1500, MjlabOnPolicyRunner, None),
        ("PoOlympic-Kim-Rung1-Run", kim_rung1_env_cfg, "kim_rung1", 3000, MjlabOnPolicyRunner, None),
        ("PoOlympic-Kim-Rung2-Omni-Base", kim_rung2_base_env_cfg, "kim_rung2", 2000, MjlabOnPolicyRunner, None),
        ("PoOlympic-Kim-Rung2-Omni-Cap", kim_rung2_cap_env_cfg, "kim_rung2", 1200, MjlabOnPolicyRunner, 0.001),
        ("PoOlympic-Kim-Rung2-Omni-Bands", kim_rung2_bands_env_cfg, "kim_rung2", 1200, SymmetricRunner, 0.001),
        ("PoOlympic-Kim-Rung2-Omni-Bands2", kim_rung2_bands2_env_cfg, "kim_rung2", 1000, SymmetricRunner, 0.001),
        ("PoOlympic-Kim-Rung2-Omni-Bands3", kim_rung2_bands3_env_cfg, "kim_rung2", 600, SymmetricRunner, 0.001),
        ("PoOlympic-Kim-Rung0-Tight", kim_rung0_tight_env_cfg, "kim_rung0", 500, MjlabOnPolicyRunner, 0.001),
        ("PoOlympic-Kim-Crawl2", grandma_crawl2_env_cfg, "kim_crawl", 1500, MjlabOnPolicyRunner, None),
        ("PoOlympic-Kim-Crawl3", grandma_crawl3_env_cfg, "kim_crawl", 1000, MjlabOnPolicyRunner, None),
        ("PoOlympic-Kim-Getup", body_getup_ladder_env_cfg, "kim_getup", 2000, MjlabOnPolicyRunner, None),
        ("PoOlympic-Kim-Getup-Prone", body_getup_prone_env_cfg, "kim_getup", 600, MjlabOnPolicyRunner, None),
        ("PoOlympic-Kim-Getup-Roll", body_getup_roll_env_cfg, "kim_getup", 800, MjlabOnPolicyRunner, None),
    ):
        _rl = matt_ppo_cfg(_exp, max_iterations=_its)
        if _ent is not None:
            _rl.algorithm.entropy_coef = _ent  # GRANDMA's Rung 2 finding (g2_v2b): 0.005 out-pulls the task
        register_mjlab_task(task_id=_tid, env_cfg=_fn(), play_env_cfg=_fn(play=True), rl_cfg=_rl, runner_cls=_runner)

    # MATT's extra skills on her body (2026-10-11): Rung S stance skills (squat / flamingo / march / torso / reach: the
    # rs_v7 recipe on her Rung 2 base, contract v4, 8192 envs) and the Event 13 flight brain
    from .kim_env import kim_rung2_flight_env_cfg

    register_mjlab_task(
        task_id="PoOlympic-Kim-Rung2-Flight",
        env_cfg=kim_rung2_flight_env_cfg(),
        play_env_cfg=kim_rung2_flight_env_cfg(play=True),
        rl_cfg=_low_entropy(matt_ppo_cfg("kim_rung2", max_iterations=400)),
        runner_cls=SymmetricRunner,
    )

    # 2026-10-11 audit (opt-in variants; nothing above changed). Rung2-Bio = the contract v5 proposal (fatigue block)
    from .kim_env import kim_rung0_full_env_cfg, kim_rung2_bio_env_cfg, kim_rung2_ramp_env_cfg

    register_mjlab_task(
        task_id="PoOlympic-Kim-Rung0-Full",
        env_cfg=kim_rung0_full_env_cfg(),
        play_env_cfg=kim_rung0_full_env_cfg(play=True),
        rl_cfg=_low_entropy(matt_ppo_cfg("kim_rung0", max_iterations=400)),
        runner_cls=MjlabOnPolicyRunner,
    )
    register_mjlab_task(
        task_id="PoOlympic-Kim-Rung2-Ramp",
        env_cfg=kim_rung2_ramp_env_cfg(),
        play_env_cfg=kim_rung2_ramp_env_cfg(play=True),
        rl_cfg=_low_entropy(matt_ppo_cfg("kim_rung2", max_iterations=600)),
        runner_cls=SymmetricRunner,
    )
    register_mjlab_task(
        task_id="PoOlympic-Kim-Rung2-Bio",
        env_cfg=kim_rung2_bio_env_cfg(),
        play_env_cfg=kim_rung2_bio_env_cfg(play=True),
        rl_cfg=_low_entropy(matt_ppo_cfg("kim_rung2", max_iterations=800)),
        runner_cls=SymmetricRunner,
    )
    _register_fast("PoOlympic-Kim-Rung0-Full", kim_rung0_full_env_cfg, "kim_rung0", 200, MjlabOnPolicyRunner, 0.001)
    _register_fast("PoOlympic-Kim-Rung2-Ramp", kim_rung2_ramp_env_cfg, "kim_rung2", 300, SymmetricRunner, 0.001)
    _register_fast("PoOlympic-Kim-Rung2-Bio", kim_rung2_bio_env_cfg, "kim_rung2", 400, SymmetricRunner, 0.001)

if bodies.current().name == "grandma":
    from .grandma_env import (
        grandma_rung0_env_cfg,
        grandma_rung1_env_cfg,
        grandma_rung2_bands_env_cfg,
        grandma_rung2_base_env_cfg,
        grandma_rung2_cap28_env_cfg,
        grandma_rung2_cap_env_cfg,
        grandma_rung2_env_cfg,
        grandma_rung2_sharp_env_cfg,
    )
    from .matt_env import matt_ppo_cfg
    from .symmetry import SymmetricRunner

    for _tid, _fn, _exp, _its, _runner in (
        ("PoOlympic-Grandma-Rung1-Run", grandma_rung1_env_cfg, "grandma_rung1", 3000, MjlabOnPolicyRunner),
        ("PoOlympic-Grandma-Rung2-Omni-Base", grandma_rung2_base_env_cfg, "grandma_rung2", 2000, MjlabOnPolicyRunner),
        ("PoOlympic-Grandma-Rung2-Omni-Cap", grandma_rung2_cap_env_cfg, "grandma_rung2", 1200, MjlabOnPolicyRunner),
        ("PoOlympic-Grandma-Rung2-Omni-Cap28", grandma_rung2_cap28_env_cfg, "grandma_rung2", 1200, MjlabOnPolicyRunner),
        (
            "PoOlympic-Grandma-Rung2-Omni-Cap28-Sharp",
            grandma_rung2_sharp_env_cfg,
            "grandma_rung2",
            1200,
            MjlabOnPolicyRunner,
        ),
        (
            "PoOlympic-Grandma-Rung2-Omni-Cap28-Bands",
            grandma_rung2_bands_env_cfg,
            "grandma_rung2",
            1200,
            SymmetricRunner,
        ),
        ("PoOlympic-Grandma-Rung2-Omni", grandma_rung2_env_cfg, "grandma_rung2", 2000, SymmetricRunner),
    ):
        _rl = matt_ppo_cfg(_exp, max_iterations=_its)
        if _tid in (
            "PoOlympic-Grandma-Rung2-Omni",
            "PoOlympic-Grandma-Rung2-Omni-Cap",
            "PoOlympic-Grandma-Rung2-Omni-Cap28",
            "PoOlympic-Grandma-Rung2-Omni-Cap28-Sharp",
            "PoOlympic-Grandma-Rung2-Omni-Cap28-Bands",
        ):
            # g2_v2b (entropy 0.005): action std 0.51 -> 0.57 and mean reward 112 -> 102 in 400 its, speed at a 2.5 m/s
            # command 2.36 -> 1.25: the entropy bonus out-pulled the task. g2_v3 onwards: 0.001.
            _rl.algorithm.entropy_coef = 0.001
        register_mjlab_task(task_id=_tid, env_cfg=_fn(), play_env_cfg=_fn(play=True), rl_cfg=_rl, runner_cls=_runner)

    from .crawl_env import grandma_crawl2_env_cfg, grandma_crawl3_env_cfg, grandma_crawl_env_cfg
    from .getup_env import body_getup_ladder_env_cfg, body_getup_prone_env_cfg, body_getup_roll_env_cfg

    register_mjlab_task(
        task_id="PoOlympic-Grandma-Getup-Roll",
        env_cfg=body_getup_roll_env_cfg(),
        play_env_cfg=body_getup_roll_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("grandma_getup", max_iterations=800),
        runner_cls=MjlabOnPolicyRunner,
    )

    from .getup_env import body_getup_roll2_env_cfg

    register_mjlab_task(
        task_id="PoOlympic-Grandma-Getup-Roll2",
        env_cfg=body_getup_roll2_env_cfg(),
        play_env_cfg=body_getup_roll2_env_cfg(play=True),
        # entropy 0.005 -> 0.001: ggetup_roll_v1's action std rose 0.44 -> 0.93 in 620 its while the 120 deg stage sat at 45-48 %
        rl_cfg=_low_entropy(matt_ppo_cfg("grandma_getup", max_iterations=1000)),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Grandma-Getup-Prone",
        env_cfg=body_getup_prone_env_cfg(),
        play_env_cfg=body_getup_prone_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("grandma_getup", max_iterations=600),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Grandma-Crawl3",
        env_cfg=grandma_crawl3_env_cfg(),
        play_env_cfg=grandma_crawl3_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("grandma_crawl", max_iterations=1000),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Grandma-Crawl2",
        env_cfg=grandma_crawl2_env_cfg(),
        play_env_cfg=grandma_crawl2_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("grandma_crawl", max_iterations=1500),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Grandma-Crawl",
        env_cfg=grandma_crawl_env_cfg(),
        play_env_cfg=grandma_crawl_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("grandma_crawl", max_iterations=1500),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Grandma-Getup",
        env_cfg=body_getup_ladder_env_cfg(),
        play_env_cfg=body_getup_ladder_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("grandma_getup", max_iterations=2000),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Grandma-Rung0-Stand",
        env_cfg=grandma_rung0_env_cfg(),
        play_env_cfg=grandma_rung0_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("grandma_rung0", max_iterations=1500),
        runner_cls=MjlabOnPolicyRunner,
    )

    # 2026-10-11 audit (opt-in variants; nothing above changed)
    from .grandma_env import grandma_rung0_full_env_cfg, grandma_rung2_flight_env_cfg, grandma_rung2_ramp_env_cfg

    _gflight_rl = _low_entropy(matt_ppo_cfg("grandma_rung2", max_iterations=600))
    _gflight_rl.save_interval = 50
    register_mjlab_task(
        task_id="PoOlympic-Grandma-Rung2-Flight",
        env_cfg=grandma_rung2_flight_env_cfg(),
        play_env_cfg=grandma_rung2_flight_env_cfg(play=True),
        rl_cfg=_gflight_rl,
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Grandma-Rung0-Full",
        env_cfg=grandma_rung0_full_env_cfg(),
        play_env_cfg=grandma_rung0_full_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("grandma_rung0", max_iterations=400),
        runner_cls=MjlabOnPolicyRunner,
    )
    register_mjlab_task(
        task_id="PoOlympic-Grandma-Rung2-Ramp",
        env_cfg=grandma_rung2_ramp_env_cfg(),
        play_env_cfg=grandma_rung2_ramp_env_cfg(play=True),
        rl_cfg=_low_entropy(matt_ppo_cfg("grandma_rung2", max_iterations=600)),
        runner_cls=SymmetricRunner,
    )
    _register_fast(
        "PoOlympic-Grandma-Rung0-Full", grandma_rung0_full_env_cfg, "grandma_rung0", 200, MjlabOnPolicyRunner
    )
    _register_fast(
        "PoOlympic-Grandma-Rung2-Ramp", grandma_rung2_ramp_env_cfg, "grandma_rung2", 300, SymmetricRunner, 0.001
    )

if bodies.current().name == "zombie":
    from .matt_env import matt_ppo_cfg
    from .symmetry import SymmetricRunner

    # 2026-10-12: GRANDMA's / KIM's Bands recipe on the zombie (z2_v16; see zombie_rung2_bands_env_cfg)
    from .zombie_env import (
        zombie_rung0_env_cfg,
        zombie_rung1_env_cfg,
        zombie_rung2_bands_env_cfg,
        zombie_rung2_base_env_cfg,
        zombie_rung2_env_cfg,
        zombie_rung2_sym3_env_cfg,
        zombie_rung2_sym3yaw_env_cfg,
        zombie_rung2_wobble_env_cfg,
        zombie_rung2_wobble_sharp_env_cfg,
        zombie_rung2_wobble_sprint_env_cfg,
        zombie_rung2_yawfilt_cap3_env_cfg,
        zombie_rung2_yawfilt_cap3_lin3_env_cfg,
        zombie_rung2_yawfilt_env_cfg,
        zombie_rung2_yawgrad_env_cfg,
    )

    _zb = matt_ppo_cfg("zombie_rung2", max_iterations=1200)
    _zb.algorithm.entropy_coef = 0.001
    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni-Bands",
        env_cfg=zombie_rung2_bands_env_cfg(),
        play_env_cfg=zombie_rung2_bands_env_cfg(play=True),
        rl_cfg=_zb,
        runner_cls=SymmetricRunner,
    )
    from .zombie_env import zombie_rung2_bands2_env_cfg, zombie_rung2_polish_env_cfg

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni-Bands2",
        env_cfg=zombie_rung2_bands2_env_cfg(),
        play_env_cfg=zombie_rung2_bands2_env_cfg(play=True),
        rl_cfg=_zb,
        runner_cls=SymmetricRunner,
    )
    from .zombie_env import zombie_rung2_capbands_env_cfg

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni-CapBands",
        env_cfg=zombie_rung2_capbands_env_cfg(),
        play_env_cfg=zombie_rung2_capbands_env_cfg(play=True),
        rl_cfg=_zb,
        runner_cls=SymmetricRunner,
    )
    _zp = matt_ppo_cfg("zombie_rung2", max_iterations=400)
    _zp.algorithm.entropy_coef, _zp.algorithm.desired_kl, _zp.save_interval = 0.001, 0.004, 50
    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni-Wobble-Polish",
        env_cfg=zombie_rung2_polish_env_cfg(),
        play_env_cfg=zombie_rung2_polish_env_cfg(play=True),
        rl_cfg=_zp,
        runner_cls=SymmetricRunner,
    )

    # The zombie's September tasks below build ONE environment unless the CLI passes --env.scene.num-envs, and the
    # queue has no train-args field: z2_v15, z1_v2 and z0_v2 (2026-10-12) each trained a single env through it.
    # "-4096" = the same task with the env count in the config, for the queue.
    def _envs4096(fn):
        def make(play: bool = False):
            cfg = fn(play=play)
            cfg.scene.num_envs = 4096
            return cfg

        return make

    for _tid, _fn, _exp, _its, _runner in (
        ("PoOlympic-Zombie-Rung0-Stand-4096", zombie_rung0_env_cfg, "zombie_rung0", 1500, MjlabOnPolicyRunner),
        ("PoOlympic-Zombie-Rung1-Run-4096", zombie_rung1_env_cfg, "zombie_rung1", 3000, MjlabOnPolicyRunner),
        ("PoOlympic-Zombie-Rung2-Omni-Base-4096", zombie_rung2_base_env_cfg, "zombie_rung2", 2000, MjlabOnPolicyRunner),
        ("PoOlympic-Zombie-Rung2-Omni-Wobble-4096", zombie_rung2_wobble_env_cfg, "zombie_rung2", 1000, SymmetricRunner),
    ):
        _fn = _envs4096(_fn)
        register_mjlab_task(
            task_id=_tid,
            env_cfg=_fn(),
            play_env_cfg=_fn(play=True),
            rl_cfg=matt_ppo_cfg(_exp, max_iterations=_its),
            runner_cls=_runner,
        )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung0-Stand",
        env_cfg=zombie_rung0_env_cfg(),
        play_env_cfg=zombie_rung0_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung0", max_iterations=1500),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung1-Run",
        env_cfg=zombie_rung1_env_cfg(),
        play_env_cfg=zombie_rung1_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung1", max_iterations=3000),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni-Base",
        env_cfg=zombie_rung2_base_env_cfg(),
        play_env_cfg=zombie_rung2_base_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung2", max_iterations=2000),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni",
        env_cfg=zombie_rung2_env_cfg(),
        play_env_cfg=zombie_rung2_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung2", max_iterations=3000),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni-Sym3",
        env_cfg=zombie_rung2_sym3_env_cfg(),
        play_env_cfg=zombie_rung2_sym3_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung2", max_iterations=2000),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni-Sym3Yaw",
        env_cfg=zombie_rung2_sym3yaw_env_cfg(),
        play_env_cfg=zombie_rung2_sym3yaw_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung2", max_iterations=1500),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni-YawGrad",
        env_cfg=zombie_rung2_yawgrad_env_cfg(),
        play_env_cfg=zombie_rung2_yawgrad_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung2", max_iterations=1500),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni-YawFilt",
        env_cfg=zombie_rung2_yawfilt_env_cfg(),
        play_env_cfg=zombie_rung2_yawfilt_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung2", max_iterations=1500),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni-YawFiltCap3",
        env_cfg=zombie_rung2_yawfilt_cap3_env_cfg(),
        play_env_cfg=zombie_rung2_yawfilt_cap3_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung2", max_iterations=1500),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni-YawFiltCap3Lin3",
        env_cfg=zombie_rung2_yawfilt_cap3_lin3_env_cfg(),
        play_env_cfg=zombie_rung2_yawfilt_cap3_lin3_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung2", max_iterations=1000),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni-Wobble",
        env_cfg=zombie_rung2_wobble_env_cfg(),
        play_env_cfg=zombie_rung2_wobble_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung2", max_iterations=1000),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni-WobbleSharp",
        env_cfg=zombie_rung2_wobble_sharp_env_cfg(),
        play_env_cfg=zombie_rung2_wobble_sharp_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung2", max_iterations=600),
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Omni-WobbleSprint",
        env_cfg=zombie_rung2_wobble_sprint_env_cfg(),
        play_env_cfg=zombie_rung2_wobble_sprint_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung2", max_iterations=600),
        runner_cls=SymmetricRunner,
    )

    from .crawl_env import (
        zombie_crawl2_env_cfg,
        zombie_crawl3_env_cfg,
        zombie_crawl4_env_cfg,
        zombie_crawl5_env_cfg,
        zombie_crawl_env_cfg,
    )
    from .getup_env import body_getup_ladder_env_cfg, body_getup_prone_env_cfg, zombie_getup2_env_cfg

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Getup2",
        env_cfg=zombie_getup2_env_cfg(),
        play_env_cfg=zombie_getup2_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_getup", max_iterations=1500),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Getup-Prone",
        env_cfg=body_getup_prone_env_cfg(),
        play_env_cfg=body_getup_prone_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_getup", max_iterations=600),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Getup",
        env_cfg=body_getup_ladder_env_cfg(),
        play_env_cfg=body_getup_ladder_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_getup", max_iterations=2000),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Crawl5",
        env_cfg=zombie_crawl5_env_cfg(),
        play_env_cfg=zombie_crawl5_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_crawl", max_iterations=1500),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Crawl4",
        env_cfg=zombie_crawl4_env_cfg(),
        play_env_cfg=zombie_crawl4_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_crawl", max_iterations=2500),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Crawl3",
        env_cfg=zombie_crawl3_env_cfg(),
        play_env_cfg=zombie_crawl3_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_crawl", max_iterations=2500),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Crawl2",
        env_cfg=zombie_crawl2_env_cfg(),
        play_env_cfg=zombie_crawl2_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_crawl", max_iterations=2500),
        runner_cls=MjlabOnPolicyRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Crawl",
        env_cfg=zombie_crawl_env_cfg(),
        play_env_cfg=zombie_crawl_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_crawl", max_iterations=2500),
        runner_cls=MjlabOnPolicyRunner,
    )

    # 2026-10-11 audit (opt-in variants; nothing above changed)
    from .zombie_env import zombie_rung0_full_env_cfg, zombie_rung2_flight_env_cfg, zombie_rung2_ramp_env_cfg

    _zflight_rl = _low_entropy(matt_ppo_cfg("zombie_rung2", max_iterations=600))
    _zflight_rl.save_interval = 50
    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Flight",
        env_cfg=zombie_rung2_flight_env_cfg(),
        play_env_cfg=zombie_rung2_flight_env_cfg(play=True),
        rl_cfg=_zflight_rl,
        runner_cls=SymmetricRunner,
    )

    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung0-Full",
        env_cfg=zombie_rung0_full_env_cfg(),
        play_env_cfg=zombie_rung0_full_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung0", max_iterations=400),
        runner_cls=MjlabOnPolicyRunner,
    )
    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Ramp",
        env_cfg=zombie_rung2_ramp_env_cfg(),
        play_env_cfg=zombie_rung2_ramp_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung2", max_iterations=600),
        runner_cls=SymmetricRunner,
    )
    register_mjlab_task(
        task_id="PoOlympic-Zombie-Rung2-Ramp-4096",
        env_cfg=_envs4096(zombie_rung2_ramp_env_cfg)(),
        play_env_cfg=zombie_rung2_ramp_env_cfg(play=True),
        rl_cfg=matt_ppo_cfg("zombie_rung2", max_iterations=600),
        runner_cls=SymmetricRunner,
    )
    _register_fast("PoOlympic-Zombie-Rung0-Full", zombie_rung0_full_env_cfg, "zombie_rung0", 200, MjlabOnPolicyRunner)
    _register_fast("PoOlympic-Zombie-Rung2-Ramp", zombie_rung2_ramp_env_cfg, "zombie_rung2", 300, SymmetricRunner)


if bodies.current().name in ("matt", "zombie", "grandma", "kim", "maya"):
    # 2026-10-12 crowd fine-tune: each roster body's DEPLOYED Rung 2 recipe + the bumps of a race in a pack
    # (matt_env.add_crowd_bumps). Small steps as the zombie polish (KL 0.004, entropy 0.001), a checkpoint every 50.
    def _crowd():
        from .matt_env import add_crowd_bumps, matt_ppo_cfg
        from .symmetry import SymmetricRunner

        body = bodies.current()
        if body.name == "matt":
            from .matt_env import matt_rung2_sym5_env_cfg as base
        elif body.name == "zombie":
            from .zombie_env import zombie_rung2_polish_env_cfg as base
        elif body.name == "grandma":
            from .grandma_env import grandma_rung2_bands_env_cfg as base
        elif body.name == "maya":
            from .maya_env import maya_rung2_turn2_env_cfg as base
        else:
            from .kim_env import kim_rung2_bands2_env_cfg as base
        rl = matt_ppo_cfg(f"{body.name}_rung2", max_iterations=400)
        rl.algorithm.entropy_coef, rl.algorithm.desired_kl, rl.save_interval = 0.001, 0.004, 50
        cfg = add_crowd_bumps(base(), body.mass_scale)
        cfg.scene.num_envs = 4096  # MATT's September recipe builds one env unless the CLI says otherwise
        # Crowd2 (2026-10-13): r2c_v1 made MATT robust (sprint falls 3.2 -> 0.7 per heat) but ~4 % slower, and KIM's /
        # GRANDMA's G1 fell from 10/10 to 3-4/10 after 100 its: a bump on one of three sites every ~1 s is far more than
        # a race gives (a runner is bumped a few times per heat). Same recipe, 2/3 of the force, each site every 4-10 s.
        cfg2 = add_crowd_bumps(base(), body.mass_scale, force=200.0, cooldown_s=(4.0, 10.0))
        cfg2.scene.num_envs = 4096
        register_mjlab_task(
            task_id=f"PoOlympic-{body.name.capitalize()}-Rung2-Crowd2",
            env_cfg=cfg2,
            play_env_cfg=base(play=True),
            rl_cfg=rl,
            runner_cls=SymmetricRunner,
        )
        register_mjlab_task(
            task_id=f"PoOlympic-{body.name.capitalize()}-Rung2-Crowd",
            env_cfg=cfg,
            play_env_cfg=base(play=True),
            rl_cfg=rl,
            runner_cls=SymmetricRunner,
        )

    _crowd()

if bodies.current().name in ("matt", "zombie", "grandma", "kim", "tong"):
    # 2026-10-13 Rung 4 slope (event 14 The Alpine Ramp, 15 deg): each roster body's deployed Rung 2 recipe on a tilted-
    # gravity ramp (matt_env.add_slope). Two steps from the walking brain: Slope8 (8 deg), then Slope15 from it.
    # 2026-12-11 TONG (parked from the Alpine Ramp since 2026-12-07: no slope brain): its deployed Rung 2 = Turn2 (t2_v5).
    def _slope():
        from .matt_env import add_slope, matt_ppo_cfg
        from .symmetry import SymmetricRunner

        body = bodies.current()
        if body.name == "matt":
            from .matt_env import matt_rung2_sym5_env_cfg as base
        elif body.name == "zombie":
            from .zombie_env import zombie_rung2_polish_env_cfg as base
        elif body.name == "grandma":
            from .grandma_env import grandma_rung2_bands_env_cfg as base
        elif body.name == "tong":
            from .tong_env import tong_rung2_turn2_env_cfg as turn2

            # TONG's Turn2 draws 75 % of its commands from flat-ground bands (sprints 1.6-2.5 m/s, backward runs, side
            # steps, hard running turns) that add_slope does not scale: on the ramp ts11c_v1 learned to stand still
            # (it 100: 0/8 up 11.5 deg, peak 0.01 m/s; flat 4/4). The slope tasks drop the bands.
            # Without the bands ts11c_v2 still stood still at it 100 (0/8 at 11.5 and 15 deg; track_lin 0.14 of 2 vs
            # upright 0.94 of 1): Turn2's yaw weight 3 > speed weight 2 pays for turning on the spot. On the ramp the
            # speed counts most: track_lin 4, yaw 1 (coarse 0.5), and almost no stand-still commands (2 %).
            def base(play: bool = False):
                cfg = turn2(play=play)
                cmd = cfg.commands["athlete"]
                cmd.bands = ()
                cmd.rel_standing_envs = 0.02
                cfg.rewards["track_lin"].weight = 4.0
                cfg.rewards["track_ang"].weight = 1.0
                cfg.rewards["track_ang_coarse"].weight = 0.5
                return cfg
        else:
            from .kim_env import kim_rung2_bands2_env_cfg as base
        for deg, its in ((8, 400), (15, 1000)):
            rl = matt_ppo_cfg(f"{body.name}_slope", max_iterations=its)
            rl.algorithm.entropy_coef, rl.save_interval = 0.001, 25 if body.name == "tong" else 100
            cfg = add_slope(base(), deg)
            cfg.scene.num_envs = 4096
            register_mjlab_task(
                task_id=f"PoOlympic-{body.name.capitalize()}-Rung4-Slope{deg}",
                env_cfg=cfg,
                play_env_cfg=add_slope(base(play=True), deg),
                rl_cfg=rl,
                runner_cls=SymmetricRunner,
            )
        # 2026-10-14 climb ladder (KIM's Slope15 learned to stand still): 11.5 deg between, climb commands
        # 2026-12-11 TONG's walking brain climbs 3 deg (4/4) but stalls at 5 (peak 0.25 m/s, 0/4) and stands at 8;
        # Slope11c straight from it learned to stand still (ts11c_v1-v3). TONG gets 5 and 8 deg rungs first.
        gentle = (("Slope5c", 5, 300, 0.3), ("Slope8c", 8, 300, 0.3)) if body.name == "tong" else ()
        for name, deg, its, top in (
            *gentle,
            ("Slope11c", 11.5, 400, 0.3),
            ("Slope15c", 15, 800, 0.3),
            ("Slope15s", 15, 800, 0.15),
        ):
            rl = matt_ppo_cfg(f"{body.name}_slope", max_iterations=its)
            rl.algorithm.entropy_coef, rl.save_interval = 0.001, 25 if body.name == "tong" else 100
            cfg = add_slope(base(), deg, climb=True, top=top)
            cfg.scene.num_envs = 4096
            register_mjlab_task(
                task_id=f"PoOlympic-{body.name.capitalize()}-Rung4-{name}",
                env_cfg=cfg,
                play_env_cfg=add_slope(base(play=True), deg, climb=True, top=top),
                rl_cfg=rl,
                runner_cls=SymmetricRunner,
            )

    _slope()

if bodies.current().name in ("matt", "kim", "grandma", "zombie", "tong", "maya"):
    # 2026-12-11 Event 20 Low Hurdle Dash: every deployed brain falls at the first 0.30 m hurdle (CPU heats: 16 / 16 fell,
    # the Steeplechase flight brain too) — none had seen an obstacle or could sense one. The deployed Rung 2 recipe on an
    # endless hurdle track + the contract v6 next-hurdle block (matt_env.add_hurdles). Warm start: rung2.onnx
    # (onnx_to_checkpoint) grown by 2 zero inputs (expand_obs --actor-zeros 2 --critic-zeros 2).
    def _hurdles():
        from .matt_env import add_hurdles, matt_ppo_cfg, matt_rung2_sym5_env_cfg
        from .symmetry import SymmetricRunner

        body = bodies.current().name
        if body == "matt":
            base = matt_rung2_sym5_env_cfg
        elif body == "grandma":  # g2ramp_v2 = grandma_rung2
            from .grandma_env import grandma_rung2_ramp_env_cfg as base
        elif body == "zombie":  # z2_v11 = zombie_rung2
            from .zombie_env import zombie_rung2_wobble_env_cfg as base
        elif body == "tong":  # t2_v5 = tong_rung2
            from .tong_env import tong_rung2_turn2_env_cfg as base
        elif body == "maya":
            from .maya_env import maya_rung2_turn2_env_cfg as base
        else:  # KIM's deployed recipe (k2ramp_ss_v1 = Kim-Rung2-Ramp-SprintSharp: ramp recipe + sharp linear tracking)
            from .kim_env import kim_rung2_bands3_env_cfg
            from .matt_env import add_ramp_recipe

            def base(play: bool = False):
                cfg = add_ramp_recipe(kim_rung2_bands3_env_cfg(play=play))
                cfg.rewards["track_lin"].weight, cfg.rewards["track_lin_coarse"].weight = 5.0, 2.0
                return cfg

        rl = matt_ppo_cfg(f"{body}_hurdles", max_iterations=800)
        rl.algorithm.entropy_coef, rl.save_interval = 0.001, 50
        cfg = add_hurdles(base())
        cfg.scene.num_envs = 4096
        register_mjlab_task(
            task_id=f"PoOlympic-{body.capitalize()}-Hurdles",
            env_cfg=cfg,
            play_env_cfg=add_hurdles(base(play=True), play=True),
            rl_cfg=rl,
            runner_cls=SymmetricRunner,
        )
        # 2026-12-13 resume from the deployed hurdle brain (Training/runs was lost; tools/onnx_to_checkpoint.py
        # --critic-from <body>_rung2.critic.onnx): start just under the level the brain reached (2026-12-12 night queue)
        from .hurdle_mdp import EVENT_TOP as H_EVENT_TOP

        resume_level = {"kim": 0.28, "grandma": 0.16, "zombie": 0.15}.get(body)  # kim 0.28: kh_v4 resumes kh_v3 (0.293)
        if resume_level is not None:
            cfg = add_hurdles(base())
            cfg.scene.num_envs = 4096
            cfg.commands["hurdles"].level_init = resume_level
            register_mjlab_task(
                task_id=f"PoOlympic-{body.capitalize()}-Hurdles-Resume",
                env_cfg=cfg,
                play_env_cfg=add_hurdles(base(play=True), play=True),
                rl_cfg=rl,
                runner_cls=SymmetricRunner,
            )
        # race band (2026-12-13): kh_v4 at level 0.311 finished only 20/64 CPU heats over the event's fixed 0.30 m
        # hurdles; with tops = level x U(0.75, 1) only ~14 % of its training hurdles were >= 0.30 m. Tops in the top
        # 10 % of the level, starting at the event height, train where the race is.
        # race band start per body (2026-12-13): KIM at the event height; grandma / zombie just under where their
        # Resume runs plateaued (gh_v2 0.19, zh_v2 0.193) - the band then climbs from there; tong starts at 0.18 after stage 1
        race_level = {
            "matt": H_EVENT_TOP + 0.01,
            "kim": H_EVENT_TOP + 0.01,
            "maya": H_EVENT_TOP + 0.01,
            "grandma": 0.17,
            "zombie": 0.19,
            "tong": 0.18,
        }.get(body)
        if race_level is not None:
            for suffix, crowd in (("Race", False), ("RaceCrowd", True)):
                cfg = add_hurdles(base())
                cfg.scene.num_envs = 4096
                cfg.commands["hurdles"].level_init = race_level
                cfg.commands["hurdles"].top_fraction = (0.9, 1.0)
                if crowd:
                    # Unity races brawl (CrowdContact.Aggression, 2026-12-13): in-editor 8 / 16 KIM hurdlers stalled in
                    # the pack (0 / 128 in solo CPU heats) - train with gentle shoulder bumps (2026-12-18: full 300 N /
                    # 1.5-4 s bumps knocked zh_crowd_v3 & kh_crowd_v2 mid-air, cratering hurdle level; 150 N / 4-9 s
                    # hardens pack resilience without destroying 0.30 m clearance)
                    from .matt_env import add_crowd_bumps

                    cfg = add_crowd_bumps(
                        cfg, bodies.current().mass_scale, force=150.0, cooldown_s=(4.0, 9.0), play=False
                    )
                register_mjlab_task(
                    task_id=f"PoOlympic-{body.capitalize()}-Hurdles-{suffix}",
                    env_cfg=cfg,
                    play_env_cfg=add_hurdles(base(play=True), play=True),
                    rl_cfg=rl,
                    runner_cls=SymmetricRunner,
                )
        if body == "tong":
            # Power retry (2026-12-22): th_v3 stalled at 0.1857 m vs 0.30 m game hurdles; start higher and push forward speed
            cfg_p = add_hurdles(base())
            cfg_p.scene.num_envs = 4096
            cfg_p.commands["hurdles"].level_start = 0.16
            cfg_p.commands["hurdles"].level_init = 0.22
            cfg_p.commands["hurdles"].level_max = 0.32
            cfg_p.commands["hurdles"].top_fraction = (0.85, 1.0)
            cfg_p.rewards["track_lin"].weight = 5.0
            if "track_lin_coarse" in cfg_p.rewards:
                cfg_p.rewards["track_lin_coarse"].weight = 2.0
            rl_p = matt_ppo_cfg("tong_hurdles", max_iterations=600)
            rl_p.algorithm.entropy_coef, rl_p.save_interval = 0.001, 50
            register_mjlab_task(
                task_id="PoOlympic-Tong-Hurdles-Power",
                env_cfg=cfg_p,
                play_env_cfg=add_hurdles(base(play=True), play=True),
                rl_cfg=rl_p,
                runner_cls=SymmetricRunner,
            )

    _hurdles()

    # 2026-12-20 Contract v7 terrain-scan perception (Events 15 Rubble, 16 Platform Drop, 17 Stair Climb, 21 Sandpit):
    # each body's deployed Rung 2 recipe on the multi-terrain mocap course + 9x3 heading-frame height scan (27 floats).
    def _terrain():
        from .matt_env import add_crowd_bumps, add_terrain_scan, matt_ppo_cfg, matt_rung2_sym5_env_cfg
        from .symmetry import SymmetricRunner

        body = bodies.current().name
        if body == "matt":
            base = matt_rung2_sym5_env_cfg
        elif body == "grandma":
            from .grandma_env import grandma_rung2_ramp_env_cfg as base
        elif body == "zombie":
            from .zombie_env import zombie_rung2_wobble_env_cfg as base
        elif body == "tong":
            from .tong_env import tong_rung2_turn2_env_cfg as base
        elif body == "maya":
            from .maya_env import maya_rung2_turn2_env_cfg as base
        else:
            from .kim_env import kim_rung2_bands3_env_cfg
            from .matt_env import add_ramp_recipe

            def base(play: bool = False):
                cfg = add_ramp_recipe(kim_rung2_bands3_env_cfg(play=play))
                cfg.rewards["track_lin"].weight, cfg.rewards["track_lin_coarse"].weight = 5.0, 2.0
                return cfg

        rl = matt_ppo_cfg(f"{body}_terrain", max_iterations=1000)
        rl.algorithm.entropy_coef, rl.save_interval = 0.001, 50
        cfg = add_terrain_scan(base())
        cfg.scene.num_envs = 4096
        register_mjlab_task(
            task_id=f"PoOlympic-{body.capitalize()}-Terrain",
            env_cfg=cfg,
            play_env_cfg=add_terrain_scan(base(play=True), play=True),
            rl_cfg=rl,
            runner_cls=SymmetricRunner,
        )
        cfg_c = add_crowd_bumps(add_terrain_scan(base()), bodies.current().mass_scale, play=False)
        cfg_c.scene.num_envs = 4096
        register_mjlab_task(
            task_id=f"PoOlympic-{body.capitalize()}-Terrain-Crowd",
            env_cfg=cfg_c,
            play_env_cfg=add_terrain_scan(base(play=True), play=True),
            rl_cfg=rl,
            runner_cls=SymmetricRunner,
        )
        if body == "tong":
            # Power retry (2026-12-22): tt_v1 stalled at level 0.1585; start higher and push forward speed
            cfg_p = add_terrain_scan(base())
            cfg_p.scene.num_envs = 4096
            cfg_p.commands["terrain"].level_start = 0.15
            cfg_p.commands["terrain"].level_init = 0.20
            cfg_p.commands["terrain"].level_max = 0.30
            cfg_p.commands["terrain"].top_fraction = (0.8, 1.0)
            cfg_p.rewards["track_lin"].weight = 5.0
            if "track_lin_coarse" in cfg_p.rewards:
                cfg_p.rewards["track_lin_coarse"].weight = 2.0
            rl_p = matt_ppo_cfg("tong_terrain", max_iterations=600)
            rl_p.algorithm.entropy_coef, rl_p.save_interval = 0.001, 50
            register_mjlab_task(
                task_id="PoOlympic-Tong-Terrain-Power",
                env_cfg=cfg_p,
                play_env_cfg=add_terrain_scan(base(play=True), play=True),
                rl_cfg=rl_p,
                runner_cls=SymmetricRunner,
            )

    _terrain()

if bodies.current().name in ("matt", "grandma"):
    # 2026-10-13 crawl in a pack. Events 8 / 23 (12 heats each, mixed lineups): MATT does not finish 11 of 72 crawls and
    # GRANDMA 3 of 20 trench crawls — they tumble against the neighbour (lanes 1.1 m) and do not come back; with
    # athlete-athlete contact off everyone finishes. The crawl recipes have no disturbance at all. The deployed Crawl3
    # recipe + the pack bumps at half the running force (crawlers meet at ~1 m/s), small steps, 4096 envs.
    def _crawl_crowd():
        from .matt_env import add_crowd_bumps, matt_ppo_cfg

        body = bodies.current()
        if body.name == "matt":
            from .crawl_env import matt_crawl3_env_cfg as base
        else:
            from .crawl_env import grandma_crawl3_env_cfg as base
        cfg = add_crowd_bumps(base(), body.mass_scale, force=150.0, play=False)
        cfg.scene.num_envs = 4096
        rl = matt_ppo_cfg(f"{body.name}_crawl", max_iterations=400)
        rl.algorithm.entropy_coef, rl.algorithm.desired_kl, rl.save_interval = 0.001, 0.004, 50
        register_mjlab_task(
            task_id=f"PoOlympic-{body.name.capitalize()}-Crawl-Crowd",
            env_cfg=cfg,
            play_env_cfg=base(play=True),
            rl_cfg=rl,
            runner_cls=MjlabOnPolicyRunner,
        )

    _crawl_crowd()

if bodies.current().name in ("matt", "grandma", "kim", "tong", "grandpa", "maya"):
    # 2026-10-13 straight crawl. The bump fine-tune above changed nothing (10 heats x 2 lineups x 2 events: 7.1 -> 7.2
    # of 8 finish): the tangles are not bumps. MATT, GRANDMA and KIM crawl SIDEWAYS — the spine 100 / 65 / 100 deg off
    # the direction of travel (mdp.crawl_square) — so each fills 1.5 m of a 1.1 m lane and swings 0.8-1.7 m into the
    # neighbours when it sets off. Crawl3 + a reward for the spine along the travel direction (w 2), 4096 envs.
    def _crawl_square():
        from mjlab.managers.reward_manager import RewardTermCfg

        from . import mdp
        from .matt_env import matt_ppo_cfg

        body = bodies.current()
        if body.name == "matt":
            from .crawl_env import matt_crawl3_env_cfg as base
        else:
            from .crawl_env import grandma_crawl3_env_cfg as base  # KIM trains GRANDMA's crawl recipe on her body

        def make(play: bool = False):
            cfg = base(play=play)
            cfg.rewards["crawl_square"] = RewardTermCfg(func=mdp.crawl_square, weight=2.0)
            cfg.scene.num_envs = 4096 if not play else cfg.scene.num_envs
            return cfg

        register_mjlab_task(
            task_id=f"PoOlympic-{body.name.capitalize()}-Crawl-Square",
            env_cfg=make(),
            play_env_cfg=make(play=True),
            rl_cfg=matt_ppo_cfg(f"{body.name}_crawl", max_iterations=800),
            runner_cls=MjlabOnPolicyRunner,
        )

        # Square2: started from the zombie's straight crawl (cross-body), MATT's mcs_v2 crawls with the spine 19 deg off
        # the travel direction (own-brain starts stayed at 70-80 deg) and finishes 30 m in 26.5 s — but it no longer
        # steers: a +-0.4 rad/s command turns it +-0.03 rad/s (deployed MATT +0.25 / -0.37, zombie +-0.46), lane error
        # 10 m. The yaw-rate reward is 1 of ~12 reward points with a 0.5 rad/s kernel: here weight 3, kernel halved.
        def make2(play: bool = False):
            cfg = make(play)
            cfg.rewards["track_yaw"].weight = 3.0
            cfg.rewards["track_yaw"].params["std"] *= 0.5
            return cfg

        register_mjlab_task(
            task_id=f"PoOlympic-{body.name.capitalize()}-Crawl-Square2",
            env_cfg=make2(),
            play_env_cfg=make2(play=True),
            rl_cfg=matt_ppo_cfg(f"{body.name}_crawl", max_iterations=1500),
            runner_cls=MjlabOnPolicyRunner,
        )

    _crawl_square()


# 2026-11-12 extended run: low-entropy/low-KL Rung 2 polish & targeted follow-ups (opt-in; existing tasks untouched)
if bodies.current().name == "matt":

    def _matt_ramp_polish():
        from .matt_env import matt_ppo_cfg, matt_rung2_ramp_env_cfg

        cfg = matt_rung2_ramp_env_cfg()
        cfg.scene.num_envs = 4096
        rl = matt_ppo_cfg("matt_rung2", max_iterations=600)
        rl.algorithm.entropy_coef, rl.algorithm.desired_kl, rl.save_interval = 0.001, 0.004, 50
        register_mjlab_task(
            task_id="PoOlympic-Matt-Rung2-Ramp-Polish",
            env_cfg=cfg,
            play_env_cfg=matt_rung2_ramp_env_cfg(play=True),
            rl_cfg=rl,
            runner_cls=SymmetricRunner,
        )
        rl_s = matt_ppo_cfg("matt_rung2", max_iterations=300)
        rl_s.algorithm.entropy_coef, rl_s.algorithm.desired_kl, rl_s.save_interval = 0.0002, 0.003, 25
        register_mjlab_task(
            task_id="PoOlympic-Matt-Rung2-Ramp-Sharp",
            env_cfg=cfg,
            play_env_cfg=matt_rung2_ramp_env_cfg(play=True),
            rl_cfg=rl_s,
            runner_cls=SymmetricRunner,
        )
        cfg_ss = matt_rung2_ramp_env_cfg()
        cfg_ss.scene.num_envs = 4096
        cfg_ss.commands["athlete"].sprint_fraction = 0.45
        cfg_ss.rewards["track_lin"].weight = 3.0
        cfg_ss.rewards["track_ang"].weight = 2.5
        rl_ss = matt_ppo_cfg("matt_rung2", max_iterations=300)
        rl_ss.algorithm.entropy_coef, rl_ss.algorithm.desired_kl, rl_ss.save_interval = 0.0002, 0.003, 25
        register_mjlab_task(
            task_id="PoOlympic-Matt-Rung2-Ramp-SprintSharp",
            env_cfg=cfg_ss,
            play_env_cfg=matt_rung2_ramp_env_cfg(play=True),
            rl_cfg=rl_ss,
            runner_cls=SymmetricRunner,
        )

    _matt_ramp_polish()

if bodies.current().name == "kim":

    def _kim_ramp_bands3():
        from .kim_env import kim_rung2_bands3_env_cfg
        from .matt_env import add_ramp_recipe, matt_ppo_cfg

        cfg = add_ramp_recipe(kim_rung2_bands3_env_cfg())
        cfg.scene.num_envs = 4096
        rl = matt_ppo_cfg("kim_rung2", max_iterations=600)
        rl.algorithm.entropy_coef, rl.algorithm.desired_kl, rl.save_interval = 0.001, 0.004, 50
        register_mjlab_task(
            task_id="PoOlympic-Kim-Rung2-Ramp-Bands3",
            env_cfg=cfg,
            play_env_cfg=add_ramp_recipe(kim_rung2_bands3_env_cfg(play=True)),
            rl_cfg=rl,
            runner_cls=SymmetricRunner,
        )
        rl_s = matt_ppo_cfg("kim_rung2", max_iterations=300)
        rl_s.algorithm.entropy_coef, rl_s.algorithm.desired_kl, rl_s.save_interval = 0.0002, 0.003, 25
        register_mjlab_task(
            task_id="PoOlympic-Kim-Rung2-Ramp-Sharp",
            env_cfg=cfg,
            play_env_cfg=add_ramp_recipe(kim_rung2_bands3_env_cfg(play=True)),
            rl_cfg=rl_s,
            runner_cls=SymmetricRunner,
        )
        cfg_l4 = add_ramp_recipe(kim_rung2_bands3_env_cfg())
        cfg_l4.scene.num_envs = 4096
        cfg_l4.rewards["track_lin"].weight = 3.5
        cfg_l4.rewards["track_lin_coarse"].weight = 1.5
        rl_l4 = matt_ppo_cfg("kim_rung2", max_iterations=400)
        rl_l4.algorithm.entropy_coef, rl_l4.algorithm.desired_kl, rl_l4.save_interval = 0.0003, 0.003, 50
        register_mjlab_task(
            task_id="PoOlympic-Kim-Rung2-Ramp-Bands3-Lin4",
            env_cfg=cfg_l4,
            play_env_cfg=add_ramp_recipe(kim_rung2_bands3_env_cfg(play=True)),
            rl_cfg=rl_l4,
            runner_cls=SymmetricRunner,
        )
        from . import grandma_env as GE

        cfg_kss = add_ramp_recipe(kim_rung2_bands3_env_cfg())
        cfg_kss.scene.num_envs = 4096
        ss, ws = GE.SS, GE.WS
        cfg_kss.commands["athlete"].bands = (
            (0.35, (3.2 * ss, GE.GRANDMA_VX_TOP * ss), (0.0, 0.0), 0.6 * ws),
            (0.10, (-1.5 * ss, -0.8 * ss), (0.0, 0.0), 0.5 * ws),
            (0.15, (-0.5 * ss, 0.5 * ss), (0.7 * ss, 1.1 * ss), 0.0),
        )
        cfg_kss.rewards["track_lin"].weight = 5.0
        cfg_kss.rewards["track_lin_coarse"].weight = 2.0
        rl_kss = matt_ppo_cfg("kim_rung2", max_iterations=300)
        rl_kss.algorithm.entropy_coef, rl_kss.algorithm.desired_kl, rl_kss.save_interval = 0.00015, 0.0025, 25
        register_mjlab_task(
            task_id="PoOlympic-Kim-Rung2-Ramp-SprintSharp",
            env_cfg=cfg_kss,
            play_env_cfg=add_ramp_recipe(kim_rung2_bands3_env_cfg(play=True)),
            rl_cfg=rl_kss,
            runner_cls=SymmetricRunner,
        )

    _kim_ramp_bands3()

if bodies.current().name == "zombie":

    def _zombie_rung2_opts():
        from .matt_env import matt_ppo_cfg
        from .zombie_env import (
            zombie_rung2_polish_env_cfg,
            zombie_rung2_ramp_env_cfg,
            zombie_rung2_wobble_sprint_env_cfg,
        )

        cfg_ws = zombie_rung2_wobble_sprint_env_cfg()
        cfg_ws.scene.num_envs = 4096
        rl_ws = matt_ppo_cfg("zombie_rung2", max_iterations=400)
        rl_ws.algorithm.entropy_coef, rl_ws.algorithm.desired_kl, rl_ws.save_interval = 0.001, 0.004, 50
        register_mjlab_task(
            task_id="PoOlympic-Zombie-Rung2-WobbleSprint-4096",
            env_cfg=cfg_ws,
            play_env_cfg=zombie_rung2_wobble_sprint_env_cfg(play=True),
            rl_cfg=rl_ws,
            runner_cls=SymmetricRunner,
        )
        cfg_r = zombie_rung2_ramp_env_cfg()
        cfg_r.scene.num_envs = 4096
        rl_r = matt_ppo_cfg("zombie_rung2", max_iterations=600)
        rl_r.algorithm.entropy_coef, rl_r.algorithm.desired_kl, rl_r.save_interval = 0.001, 0.004, 50
        register_mjlab_task(
            task_id="PoOlympic-Zombie-Rung2-Ramp-LowEnt",
            env_cfg=cfg_r,
            play_env_cfg=zombie_rung2_ramp_env_cfg(play=True),
            rl_cfg=rl_r,
            runner_cls=SymmetricRunner,
        )
        cfg_p = zombie_rung2_polish_env_cfg()
        cfg_p.scene.num_envs = 4096
        rl_ps = matt_ppo_cfg("zombie_rung2", max_iterations=300)
        rl_ps.algorithm.entropy_coef, rl_ps.algorithm.desired_kl, rl_ps.save_interval = 0.0002, 0.003, 25
        register_mjlab_task(
            task_id="PoOlympic-Zombie-Rung2-Polish-Sharp",
            env_cfg=cfg_p,
            play_env_cfg=zombie_rung2_polish_env_cfg(play=True),
            rl_cfg=rl_ps,
            runner_cls=SymmetricRunner,
        )
        from .zombie_env import SS, WS, zombie_rung2_wobble_env_cfg

        cfg_ab = zombie_rung2_wobble_env_cfg()
        cfg_ab.scene.num_envs = 4096
        cfg_ab.commands["athlete"].bands = (
            (0.25, (2.0 * SS, 3.8 * SS), (0.0, 0.0), 0.6 * WS),
            (0.20, (-1.8 * SS, -0.7 * SS), (0.0, 0.0), 0.5 * WS),
            (0.15, (-0.5 * SS, 0.5 * SS), (0.1 * SS, 1.1 * SS), 0.0),
        )
        cfg_ab.rewards["track_lin"].weight = 3.5
        rl_ab = matt_ppo_cfg("zombie_rung2", max_iterations=400)
        rl_ab.algorithm.entropy_coef, rl_ab.algorithm.desired_kl, rl_ab.save_interval = 0.0005, 0.004, 50
        register_mjlab_task(
            task_id="PoOlympic-Zombie-Rung2-Wobble-AllBands",
            env_cfg=cfg_ab,
            play_env_cfg=zombie_rung2_wobble_env_cfg(play=True),
            rl_cfg=rl_ab,
            runner_cls=SymmetricRunner,
        )
        rl_g = matt_ppo_cfg("zombie_rung2", max_iterations=400)
        rl_g.algorithm.learning_rate = 1.0e-4
        rl_g.algorithm.clip_param = 0.08
        rl_g.algorithm.desired_kl = 0.0015
        rl_g.algorithm.entropy_coef = 0.0002
        rl_g.save_interval = 50
        register_mjlab_task(
            task_id="PoOlympic-Zombie-Rung2-Wobble-Gentle",
            env_cfg=cfg_ab,
            play_env_cfg=zombie_rung2_wobble_env_cfg(play=True),
            rl_cfg=rl_g,
            runner_cls=SymmetricRunner,
        )
        cfg_ex = zombie_rung2_wobble_env_cfg()
        cfg_ex.scene.num_envs = 4096
        cfg_ex.commands["athlete"].bands = (
            (0.25, (2.2 * SS, 3.8 * SS), (0.0, 0.0), 0.6 * WS),
            (0.25, (-2.2 * SS, -1.0 * SS), (0.0, 0.0), 0.5 * WS),
            (0.15, (-0.5 * SS, 0.5 * SS), (0.3 * SS, 1.1 * SS), 0.0),
        )
        cfg_ex.rewards["track_lin"].weight = 4.5
        rl_ex = matt_ppo_cfg("zombie_rung2", max_iterations=400)
        rl_ex.algorithm.entropy_coef, rl_ex.algorithm.desired_kl, rl_ex.save_interval = 0.002, 0.006, 50
        register_mjlab_task(
            task_id="PoOlympic-Zombie-Rung2-Wobble-Explore",
            env_cfg=cfg_ex,
            play_env_cfg=zombie_rung2_wobble_env_cfg(play=True),
            rl_cfg=rl_ex,
            runner_cls=SymmetricRunner,
        )

    _zombie_rung2_opts()


# 2026-11-19 overnight (opt-in; existing tasks untouched). Warm starts are rebuilt from deployed / candidate ONNX files
# (this machine has no checkpoints), so every run freezes the actor for its first 50 iterations while the rebuilt critic
# fits the returns (symmetry.critic_warmup_runner) and starts at a low learning rate.
if bodies.current().name == "matt":

    def _matt_ramp_spin():
        from .matt_env import matt_ppo_cfg, matt_rung2_ramp_env_cfg
        from .symmetry import critic_warmup_runner

        # m2ramp_ss_v1 it 200 (G1 100/100, E19 crowd falls -33 %) failed the Event 12 heat: 3.5 of 8 finish 3 turns at
        # 3 rad/s inside the 0.75 m ring (r2_v8: 7.3). SprintSharp draws 45 % sprints, so long in-place spins were rare.
        # Same recipe + 15 % of resamples spinning in place (|wz| 2.0-3.3, |v| <= 0.1).
        cfg = matt_rung2_ramp_env_cfg()
        cfg.scene.num_envs = 4096
        cfg.commands["athlete"].sprint_fraction = 0.45
        cfg.rewards["track_lin"].weight = 3.0
        cfg.rewards["track_ang"].weight = 2.5
        from . import mdp

        cfg.commands["athlete"] = mdp.with_spin(cfg.commands["athlete"], 0.15)
        rl = matt_ppo_cfg("matt_rung2", max_iterations=400)
        rl.algorithm.learning_rate, rl.algorithm.entropy_coef, rl.algorithm.desired_kl = 3.0e-4, 0.0002, 0.003
        rl.save_interval = 25
        register_mjlab_task(
            task_id="PoOlympic-Matt-Rung2-Ramp-Spin",
            env_cfg=cfg,
            play_env_cfg=matt_rung2_ramp_env_cfg(play=True),
            rl_cfg=rl,
            runner_cls=critic_warmup_runner(50),
        )
        # m2spin_v1 kept G1 30/30 but the heat stayed at 4.0-4.3 of 8: every miss is drift past the 0.75 m ring (r2_v8
        # drifts 0.2-0.6 m, these 0.6-0.76). + spin_drift (distance from the spot the spin began, w -3), spins 20 %.
        # Warm start = a m2spin_v1 checkpoint via plain_init.py (real Adam state: plain SymmetricRunner).
        from .matt_env import RewardTermCfg
        from .symmetry import SymmetricRunner

        cfg_h = matt_rung2_ramp_env_cfg()
        cfg_h.scene.num_envs = 4096
        cfg_h.commands["athlete"].sprint_fraction = 0.45
        cfg_h.rewards["track_lin"].weight = 3.0
        cfg_h.rewards["track_ang"].weight = 2.5
        cfg_h.commands["athlete"] = mdp.with_spin(cfg_h.commands["athlete"], 0.20)
        cfg_h.rewards["spin_drift"] = RewardTermCfg(
            func=mdp.spin_drift, weight=-3.0, params={"command_name": "athlete"}
        )
        rl_h = matt_ppo_cfg("matt_rung2", max_iterations=400)
        rl_h.algorithm.learning_rate, rl_h.algorithm.entropy_coef, rl_h.algorithm.desired_kl = 3.0e-4, 0.0002, 0.003
        rl_h.save_interval = 25
        register_mjlab_task(
            task_id="PoOlympic-Matt-Rung2-Ramp-SpinHold",
            env_cfg=cfg_h,
            play_env_cfg=matt_rung2_ramp_env_cfg(play=True),
            rl_cfg=rl_h,
            runner_cls=SymmetricRunner,
        )
        # Diagnosis 23:10: with athlete-athlete contact off every brain finishes the heat 8/8 with 5-9 cm drift; ALL the
        # drift is neighbours knocking each other off the spot (24 seeds with contact: r2_v8 7.1/8, the SprintSharp line
        # 4.0-5.0). SpinHold's drift term alone has nothing to act on. + the crowd bumps (forearms / chest, +-300 N,
        # 0.03-0.25 s every 1.5-4 s): under bumps the drift term pays for holding the spot. Warm start m2spin_v1 it 350.
        import copy

        from .matt_env import add_crowd_bumps

        cfg_b = add_crowd_bumps(copy.deepcopy(cfg_h), 1.0)
        register_mjlab_task(
            task_id="PoOlympic-Matt-Rung2-Ramp-SpinBump",
            env_cfg=cfg_b,
            play_env_cfg=matt_rung2_ramp_env_cfg(play=True),
            rl_cfg=copy.deepcopy(rl_h),
            runner_cls=SymmetricRunner,
        )

    _matt_ramp_spin()

if bodies.current().name == "zombie":

    def _zombie_rung2_warm():
        from .matt_env import matt_ppo_cfg
        from .symmetry import critic_warmup_runner
        from .zombie_env import SS, WS, ZOMBIE_VX_TOP, zombie_rung2_wobble_env_cfg

        # The deployed brain (z2_v11, 23/30: 4 sprints 2.75-2.95 m/s, 3 slow creeps) rebuilt from zombie_rung2.onnx + its
        # critic. The six 2026-11-13 runs from the same rebuild fell to 0/30 at once (critic / Adam reset at lr 1e-3).
        # Here: its own Wobble recipe, the Polish bands (fast runs with a turn, side-steps) + the backward band Polish
        # lacked, the actor frozen for 50 iterations, lr 3e-4.
        cfg = zombie_rung2_wobble_env_cfg()
        cfg.scene.num_envs = 4096
        cfg.commands["athlete"].bands = (
            (0.20, (2.0 * SS, ZOMBIE_VX_TOP * SS), (0.0, 0.0), 0.6 * WS),
            (0.10, (-1.5 * SS, -0.8 * SS), (0.0, 0.0), 0.5 * WS),
            (0.20, (-0.5 * SS, 0.5 * SS), (0.1 * SS, 1.1 * SS), 0.0),
        )
        rl = matt_ppo_cfg("zombie_rung2", max_iterations=400)
        rl.algorithm.learning_rate, rl.algorithm.entropy_coef, rl.algorithm.desired_kl = 3.0e-4, 0.0002, 0.003
        rl.save_interval = 25
        register_mjlab_task(
            task_id="PoOlympic-Zombie-Rung2-Wobble-Warm",
            env_cfg=cfg,
            play_env_cfg=zombie_rung2_wobble_env_cfg(play=True),
            rl_cfg=rl,
            runner_cls=critic_warmup_runner(50),
        )
        # Round 2 (z2warm_v1: 22 -> 25/30 by it 100, 0 falls). What is left: fast runs with a turn at 2.75-2.95 m/s
        # (G1's sprint segments; the forward band stopped at 3.6 x SS = 2.83 m/s) and slow diagonal side-steps
        # (|v| 0.2-0.4 m/s, 2-18 mm/s over the 0.157 bar). Forward band to 3.8 x SS = 2.99 m/s (the zombie's envelope,
        # not past it: z2_v18's 4.0 x SS taught "fast command = do not run"), + 10 % slow diagonal side-steps.
        # Warm start = a z2warm_v1 checkpoint via plain_init.py (real Adam state): plain SymmetricRunner.
        from .symmetry import SymmetricRunner

        cfg2 = zombie_rung2_wobble_env_cfg()
        cfg2.scene.num_envs = 4096
        cfg2.commands["athlete"].bands = (
            (0.25, (2.0 * SS, 3.8 * SS), (0.0, 0.0), 0.6 * WS),
            (0.10, (-1.5 * SS, -0.8 * SS), (0.0, 0.0), 0.5 * WS),
            (0.15, (-0.5 * SS, 0.5 * SS), (0.1 * SS, 1.1 * SS), 0.0),
            (0.10, (-0.4 * SS, 0.4 * SS), (0.15 * SS, 0.5 * SS), 0.0),
        )
        # z2warm_v1 it 150 missed the G1 turntable (360 deg < 2.358 s) on every even seed by one tick (2.36 s): 10 % spins
        # in place around the drill's 2.5 x WS so one turning direction does not slow down
        from . import mdp

        cfg2.commands["athlete"] = mdp.with_spin(
            cfg2.commands["athlete"], 0.10, spin_wz=(2.4 * WS, 3.0 * WS), spin_v=0.1 * SS
        )
        rl2 = matt_ppo_cfg("zombie_rung2", max_iterations=400)
        rl2.algorithm.learning_rate, rl2.algorithm.entropy_coef, rl2.algorithm.desired_kl = 3.0e-4, 0.0002, 0.003
        rl2.save_interval = 25
        register_mjlab_task(
            task_id="PoOlympic-Zombie-Rung2-Wobble-Warm2",
            env_cfg=cfg2,
            play_env_cfg=zombie_rung2_wobble_env_cfg(play=True),
            rl_cfg=rl2,
            runner_cls=SymmetricRunner,
        )

    _zombie_rung2_warm()


if bodies.current().name == "tong":
    # TONG (2026-12-06, toddler): KIM's one-night chain on his body (tasks/tong_env.py) — Rung 0 (KIM's tightened recipe),
    # Rung 1, Rung 2 base -> bands -> bands2, crawl (2026-12-15), and the body-generic get-up ladder (supine, then face down)
    from .crawl_env import grandma_crawl2_env_cfg, grandma_crawl3_env_cfg
    from .getup_env import body_getup_ladder_env_cfg, body_getup_prone_env_cfg
    from .matt_env import matt_ppo_cfg
    from .symmetry import SymmetricRunner
    from .tong_env import (
        tong_rung0_anchor2_env_cfg,
        tong_rung0_anchor3_env_cfg,
        tong_rung0_anchor_env_cfg,
        tong_rung0_env_cfg,
        tong_rung1_env_cfg,
        tong_rung2_bands2_env_cfg,
        tong_rung2_bands2_spin_env_cfg,
        tong_rung2_bands_env_cfg,
        tong_rung2_base_env_cfg,
        tong_rung2_flight_env_cfg,
        tong_rung2_spinturn_env_cfg,
        tong_rung2_turn2_env_cfg,
    )

    for _tid, _fn, _exp, _its, _runner, _ent in (
        ("PoOlympic-Tong-Rung0-Stand", tong_rung0_env_cfg, "tong_rung0", 1500, MjlabOnPolicyRunner, None),
        ("PoOlympic-Tong-Rung1-Run", tong_rung1_env_cfg, "tong_rung1", 2000, MjlabOnPolicyRunner, None),
        ("PoOlympic-Tong-Rung2-Omni-Base", tong_rung2_base_env_cfg, "tong_rung2", 2000, MjlabOnPolicyRunner, None),
        ("PoOlympic-Tong-Rung2-Omni-Bands", tong_rung2_bands_env_cfg, "tong_rung2", 1200, SymmetricRunner, 0.001),
        ("PoOlympic-Tong-Rung2-Omni-Bands2", tong_rung2_bands2_env_cfg, "tong_rung2", 1000, SymmetricRunner, 0.001),
        (
            "PoOlympic-Tong-Rung2-Omni-Bands2-Spin",
            tong_rung2_bands2_spin_env_cfg,
            "tong_rung2",
            1000,
            SymmetricRunner,
            0.001,
        ),
        ("PoOlympic-Tong-Rung2-Omni-SpinTurn", tong_rung2_spinturn_env_cfg, "tong_rung2", 400, SymmetricRunner, 0.001),
        ("PoOlympic-Tong-Rung2-Omni-Turn2", tong_rung2_turn2_env_cfg, "tong_rung2", 600, SymmetricRunner, 0.001),
        ("PoOlympic-Tong-Rung2-Flight", tong_rung2_flight_env_cfg, "tong_rung2", 600, SymmetricRunner, 0.001),
        ("PoOlympic-Tong-Rung0-Anchor3", tong_rung0_anchor3_env_cfg, "tong_rung0", 300, MjlabOnPolicyRunner, 0.001),
        ("PoOlympic-Tong-Rung0-Anchor", tong_rung0_anchor_env_cfg, "tong_rung0", 500, MjlabOnPolicyRunner, 0.001),
        ("PoOlympic-Tong-Rung0-Anchor2", tong_rung0_anchor2_env_cfg, "tong_rung0", 500, MjlabOnPolicyRunner, 0.001),
        ("PoOlympic-Tong-Crawl2", grandma_crawl2_env_cfg, "tong_crawl", 1500, MjlabOnPolicyRunner, None),
        ("PoOlympic-Tong-Crawl3", grandma_crawl3_env_cfg, "tong_crawl", 1000, MjlabOnPolicyRunner, None),
        ("PoOlympic-Tong-Getup", body_getup_ladder_env_cfg, "tong_getup", 2000, MjlabOnPolicyRunner, None),
        ("PoOlympic-Tong-Getup-Prone", body_getup_prone_env_cfg, "tong_getup", 600, MjlabOnPolicyRunner, None),
    ):
        _rl = matt_ppo_cfg(_exp, max_iterations=_its)
        if _ent is not None:
            _rl.algorithm.entropy_coef = _ent  # GRANDMA's Rung 2 finding (g2_v2b): 0.005 out-pulls the task
        register_mjlab_task(task_id=_tid, env_cfg=_fn(), play_env_cfg=_fn(play=True), rl_cfg=_rl, runner_cls=_runner)


if bodies.current().name == "grandpa":
    # GRANDPA (2026-12-22, elder): steady-elder chain (tasks/grandpa_env.py) — Rung 0/1/2, Flight, Crawl, Getup, Slope15, Sumo
    from .crawl_env import grandma_crawl2_env_cfg, grandma_crawl3_env_cfg
    from .getup_env import body_getup_ladder_env_cfg, body_getup_prone_env_cfg
    from .grandpa_env import (
        grandpa_rung0_anchor_env_cfg,
        grandpa_rung0_env_cfg,
        grandpa_rung1_env_cfg,
        grandpa_rung2_bands2_env_cfg,
        grandpa_rung2_bands_env_cfg,
        grandpa_rung2_base_env_cfg,
        grandpa_rung2_flight_env_cfg,
        grandpa_rung2_turn2_env_cfg,
        grandpa_slope15_env_cfg,
        grandpa_sumo_env_cfg,
    )
    from .matt_env import matt_ppo_cfg
    from .symmetry import SymmetricRunner

    for _tid, _fn, _exp, _its, _runner, _ent in (
        ("PoOlympic-Grandpa-Rung0-Stand", grandpa_rung0_env_cfg, "grandpa_rung0", 1500, MjlabOnPolicyRunner, None),
        (
            "PoOlympic-Grandpa-Rung0-Anchor",
            grandpa_rung0_anchor_env_cfg,
            "grandpa_rung0",
            600,
            MjlabOnPolicyRunner,
            0.001,
        ),
        ("PoOlympic-Grandpa-Rung1-Run", grandpa_rung1_env_cfg, "grandpa_rung1", 2500, MjlabOnPolicyRunner, None),
        (
            "PoOlympic-Grandpa-Rung2-Omni-Base",
            grandpa_rung2_base_env_cfg,
            "grandpa_rung2",
            1800,
            MjlabOnPolicyRunner,
            None,
        ),
        (
            "PoOlympic-Grandpa-Rung2-Omni-Bands",
            grandpa_rung2_bands_env_cfg,
            "grandpa_rung2",
            1200,
            SymmetricRunner,
            0.001,
        ),
        (
            "PoOlympic-Grandpa-Rung2-Omni-Bands2",
            grandpa_rung2_bands2_env_cfg,
            "grandpa_rung2",
            1000,
            SymmetricRunner,
            0.001,
        ),
        (
            "PoOlympic-Grandpa-Rung2-Omni-Turn2",
            grandpa_rung2_turn2_env_cfg,
            "grandpa_rung2",
            800,
            SymmetricRunner,
            0.001,
        ),
        ("PoOlympic-Grandpa-Rung2-Flight", grandpa_rung2_flight_env_cfg, "grandpa_rung2", 600, SymmetricRunner, 0.001),
        ("PoOlympic-Grandpa-Crawl2", grandma_crawl2_env_cfg, "grandpa_crawl", 1200, MjlabOnPolicyRunner, None),
        ("PoOlympic-Grandpa-Crawl3", grandma_crawl3_env_cfg, "grandpa_crawl", 1000, MjlabOnPolicyRunner, None),
        ("PoOlympic-Grandpa-Getup", body_getup_ladder_env_cfg, "grandpa_getup", 1800, MjlabOnPolicyRunner, None),
        ("PoOlympic-Grandpa-Getup-Prone", body_getup_prone_env_cfg, "grandpa_getup", 600, MjlabOnPolicyRunner, None),
        ("PoOlympic-Grandpa-Rung4-Slope15", grandpa_slope15_env_cfg, "grandpa_slope", 800, SymmetricRunner, 0.001),
        ("PoOlympic-Grandpa-Sumo", grandpa_sumo_env_cfg, "grandpa_sumo", 600, SymmetricRunner, 0.001),
    ):
        _rl = matt_ppo_cfg(_exp, max_iterations=_its)
        if _ent is not None:
            _rl.algorithm.entropy_coef = _ent
        register_mjlab_task(task_id=_tid, env_cfg=_fn(), play_env_cfg=_fn(play=True), rl_cfg=_rl, runner_cls=_runner)


if bodies.current().name == "maya":
    # MAYA (2026-12-23, athlete): quick-upright chain (tasks/maya_env.py) — Rung 0/1/2, Flight, Crawl, Getup, Slope15, Sumo
    from .crawl_env import grandma_crawl2_env_cfg, grandma_crawl3_env_cfg
    from .getup_env import body_getup_ladder_env_cfg, body_getup_prone_env_cfg
    from .matt_env import matt_ppo_cfg
    from .maya_env import (
        maya_rung0_anchor_env_cfg,
        maya_rung0_env_cfg,
        maya_rung1_env_cfg,
        maya_rung2_bands2_env_cfg,
        maya_rung2_bands_env_cfg,
        maya_rung2_base_env_cfg,
        maya_rung2_flight_env_cfg,
        maya_rung2_turn2_env_cfg,
        maya_slope15_env_cfg,
        maya_sumo_env_cfg,
    )
    from .symmetry import SymmetricRunner

    for _tid, _fn, _exp, _its, _runner, _ent in (
        ("PoOlympic-Maya-Rung0-Stand", maya_rung0_env_cfg, "maya_rung0", 1500, MjlabOnPolicyRunner, None),
        ("PoOlympic-Maya-Rung0-Anchor", maya_rung0_anchor_env_cfg, "maya_rung0", 600, MjlabOnPolicyRunner, 0.001),
        ("PoOlympic-Maya-Rung1-Run", maya_rung1_env_cfg, "maya_rung1", 2500, MjlabOnPolicyRunner, None),
        ("PoOlympic-Maya-Rung2-Omni-Base", maya_rung2_base_env_cfg, "maya_rung2", 1800, MjlabOnPolicyRunner, None),
        ("PoOlympic-Maya-Rung2-Omni-Bands", maya_rung2_bands_env_cfg, "maya_rung2", 1200, SymmetricRunner, 0.001),
        ("PoOlympic-Maya-Rung2-Omni-Bands2", maya_rung2_bands2_env_cfg, "maya_rung2", 1000, SymmetricRunner, 0.001),
        ("PoOlympic-Maya-Rung2-Omni-Turn2", maya_rung2_turn2_env_cfg, "maya_rung2", 800, SymmetricRunner, 0.001),
        ("PoOlympic-Maya-Rung2-Flight", maya_rung2_flight_env_cfg, "maya_rung2", 600, SymmetricRunner, 0.001),
        ("PoOlympic-Maya-Crawl2", grandma_crawl2_env_cfg, "maya_crawl", 1200, MjlabOnPolicyRunner, None),
        ("PoOlympic-Maya-Crawl3", grandma_crawl3_env_cfg, "maya_crawl", 1000, MjlabOnPolicyRunner, None),
        ("PoOlympic-Maya-Getup", body_getup_ladder_env_cfg, "maya_getup", 1800, MjlabOnPolicyRunner, None),
        ("PoOlympic-Maya-Getup-Prone", body_getup_prone_env_cfg, "maya_getup", 600, MjlabOnPolicyRunner, None),
        ("PoOlympic-Maya-Rung4-Slope15", maya_slope15_env_cfg, "maya_slope", 800, SymmetricRunner, 0.001),
        ("PoOlympic-Maya-Sumo", maya_sumo_env_cfg, "maya_sumo", 600, SymmetricRunner, 0.001),
    ):
        _rl = matt_ppo_cfg(_exp, max_iterations=_its)
        if _ent is not None:
            _rl.algorithm.entropy_coef = _ent
        register_mjlab_task(task_id=_tid, env_cfg=_fn(), play_env_cfg=_fn(play=True), rl_cfg=_rl, runner_cls=_runner)


# ---- registry hygiene -------------------------------------------------------------------------------------------------
# Task IDs whose recipe a later ID of the same body and skill replaced, or that were tried and dropped. They stay
# registered (old runs, the queue and the log refer to them) and build exactly what they always built; do not start new
# runs on them. Not listed = current: the recipe behind a deployed brain, a stage of a warm-start chain (Rung 0 -> 1 ->
# Rung2-Omni-Base ...), or still open work. `uv run python tools/dump_task_cfgs.py --list` prints both groups.
SUPERSEDED = frozenset(
    "PoOlympic-" + t
    for t in (
        # MATT: get-up v1-v4 (-> Getup5, then the mattbio ladder), crawl v1-v2 (-> Crawl3 = crawl_matt), Rung 2 r2_v3-v7
        # (-> Sym5 = rung2), pedestal v1 (-> Pedestal2), flight v1-v2 (-> Flight3 = r2f_v3)
        "Matt-Getup",
        "Matt-Getup2",
        "Matt-Getup3",
        "Matt-Getup4",
        "Matt-Crawl",
        "Matt-Crawl2",
        "Matt-Rung2-Omni-Sym",
        "Matt-Rung2-Omni-Sym2",
        "Matt-Rung2-Omni-Sym3",
        "Matt-Rung2-Omni-Sym4",
        "Matt-Pedestal",
        "Matt-Rung2-Flight",
        "Matt-Rung2-Flight2",
        # mattbio: get-up reverse curriculum and ladder v2-v2d (-> Getup-Ladder-e)
        "MattBio-Getup-Rev",
        "MattBio-Getup-Ladder",
        "MattBio-Getup-Ladder-b",
        "MattBio-Getup-Ladder-c",
        "MattBio-Getup-Ladder-d",
        # zombie: Rung 2 z2_v1-v10 (-> Wobble = z2_v11 = zombie_rung2), z2_v13 / v14 (no gain), crawl v1-v2
        "Zombie-Rung2-Omni",
        "Zombie-Rung2-Omni-Sym3",
        "Zombie-Rung2-Omni-Sym3Yaw",
        "Zombie-Rung2-Omni-YawGrad",
        "Zombie-Rung2-Omni-YawFilt",
        "Zombie-Rung2-Omni-YawFiltCap3",
        "Zombie-Rung2-Omni-YawFiltCap3Lin3",
        "Zombie-Rung2-Omni-WobbleSharp",
        "Zombie-Rung2-Omni-WobbleSprint",
        "Zombie-Crawl",
        "Zombie-Crawl2",
        # GRANDMA: Rung 2 g2_v2b-v6 (-> Cap28-Bands = g2_v7 / v8 = grandma_rung2), crawl v1, the press-up get-up (-> Getup-Roll)
        "Grandma-Rung2-Omni",
        "Grandma-Rung2-Omni-Cap",
        "Grandma-Rung2-Omni-Cap28",
        "Grandma-Rung2-Omni-Cap28-Sharp",
        "Grandma-Crawl",
        "Grandma-Getup-Prone",
        # KIM: Rung 2 Cap (skipped), Bands (-> Bands2 = k2_v3 = kim_rung2), Bands3 (k2_v4: no gain)
        "Kim-Rung2-Omni-Cap",
        "Kim-Rung2-Omni-Bands",
        "Kim-Rung2-Omni-Bands3",
    )
)
