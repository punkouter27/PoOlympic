"""The UNITE R1 guest: golden parity (R12), refusal on a sidecar mismatch (R14), host physics asserted (R15).

Reads ``<workspace>/PoPunkouterSoftware/docs/unite`` in place; a checkout without it (CI) skips.
"""

import json

import numpy as np
import pytest

from poolympic import r1_guest as g

pytestmark = pytest.mark.skipif(
    not (g.CREATURE_DIR / "contract.json").is_file(), reason="PoPunkouterSoftware/docs/unite is not present"
)


@pytest.fixture(scope="module")
def contract():
    return g.load_contract()


def test_reproduces_the_golden(contract):
    if not (g.CREATURE_DIR / "golden_role_obs.npz").is_file():
        pytest.skip("no golden_role_obs.npz for the R1")
    assert g.golden_max_diff(contract) <= 1e-5


def test_masked_roles_are_zero_and_held(contract):
    names = [j["name"] for j in contract["morphology"]["joints"]]
    b, amap = g.RoleObs(contract, names), g.RoleActionMap(contract, names)
    s = g.RoleState(
        q=np.full(len(names), 0.4), dq=np.ones(len(names)), imu_quat=np.array([1.0, 0, 0, 0]), gyro=np.zeros(3)
    )
    obs = b.build(s, np.ones(28))
    masked = np.flatnonzero(np.asarray(contract["roles"]["mask"]) == 0)
    for slot in ("joint_pos_rel", "joint_vel", "prev_action"):
        start = b.slots[slot][0]
        assert np.all(obs[start + masked] == 0)
    assert np.allclose(amap.targets(np.zeros(28)), amap.default)
    assert np.all(amap.targets(np.full(28, 1e3)) <= amap.hi + 1e-12)


def test_refuses_a_sidecar_mismatch(contract, tmp_path):
    onnx = tmp_path / "policy.onnx"
    onnx.write_bytes(b"not a real brain")
    sc = {k: contract["hashes"][k] for k in ("interface_sha256", "morphology_sha256", "physics_sha256")}
    sc.update(creature=contract["creature"], n_obs=131, n_action=28, policy_sha256=g.sha256(onnx))
    (tmp_path / "policy.json").write_text(json.dumps(sc), encoding="utf-8")
    assert g.sidecar_problems(onnx, contract)[0] == []
    sc["morphology_sha256"] = "0" * 64
    (tmp_path / "policy.json").write_text(json.dumps(sc), encoding="utf-8")
    assert g.sidecar_problems(onnx, contract)[0]
    with pytest.raises(g.ContractMismatch):
        g.Brain(onnx, contract)


def test_host_scene_carries_the_contract_physics(contract):
    m, stripped = g.build_model(contract)
    g.assert_physics(m, contract)
    assert len(stripped["athletes"]) > 0 and m.nu == len(contract["morphology"]["joints"])
