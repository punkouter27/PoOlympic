# AGENTS.md — PoOlympic

Physics-driven Unity 6 (`6000.6.9f1`, URP, UI Toolkit) athletic stadium simulation driven by embedded MuJoCo `3.11.0` (`Packages/org.mujoco`) and local RL brains trained with MuJoCo Warp / mjlab under `Training/` (inferred via Unity Inference Engine; no PhysX). Shipped as WebGL (Azure Static Web App with `/diag`) and Android. See [README.md](README.md) and `docs/DESIGN.md`.

## Core Rules
- **Ownership & no UNITE:** This repo owns all its files; zero cross-repo code sharing. Unreal apps use UNITE; Unity apps do **not** — keep all RL training local in `Training/` and ONNX brains in `Assets/_Project/RL_Models/Brains/`. Never adopt UNITE contracts, sidecars, or `PoPunkouterSoftware` trainers.
- **Git & concurrency:** Work only on `master` (no feature branches or extra worktrees). Stage explicit paths only; never push unless asked. Run one Unity instance at a time; close Editor before batch runs or editing scenes.
- **Diagnostics & caps:** `/diag` (`scripts/webgl/diag.html`) probes configured web dependencies. Respect test caps (Python ≤ 100, Unit ≤ 100, Integration ≤ 50, E2E API ≤ 25, E2E UI ≤ 25). Never test against live Azure.
- **Agent rules:** Only run tests related to recently changed functionality — never run ALL tests. Always ask 3 follow-up questions on the work just done. Any answer over 100 words must include a simple TL;DR of 20 words or less.

## Quick Verification
```powershell
cd Training; uv run pytest tests/<changed> -q -m "not slow"
```
