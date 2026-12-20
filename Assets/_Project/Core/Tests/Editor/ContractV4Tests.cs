using NUnit.Framework;
using PoOlympic.Editor;
using UnityEngine;

namespace PoOlympic.Tests
{
    /// <summary>Contract v4 (stance-skill block): mirrors Training/tests/test_contract.py (layout, clock, block order).</summary>
    public class ContractV4Tests
    {
        [OneTimeSetUp]
        public void Sync() => ParityHarness.SyncArtifacts();    // parity/contract.json → Models (as ParityGateTests)

        static Contract Load() => ParityHarness.LoadContract();

        [Test]
        public void SkillBlockFollowsTheV3Obs()
        {
            var c = Load();
            Assert.IsTrue(c.SupportsSkills, "contract.json has no v4 skill_block");
            Assert.AreEqual(84, c.ObsDimFor(3));
            Assert.AreEqual(95, c.ObsDimFor(4));
            Assert.AreEqual(c.obs_dim, c.skill_block.offset);
            // v6 next-hurdle block (contract.py hurdle_obs cases): +2 inputs, nearest hurdle ahead or < 0.4 m behind
            Assert.AreEqual(86, c.ObsDimFor(Contract.HurdleVersion));
            double[] hx = { 3.0, 6.0, 1.6 }, ht = { 0.30, 0.30, 0.25 };
            Contract.HurdleObs(0.0, hx, ht, out var d, out var h);
            Assert.AreEqual((1.6, 0.25), (d, h));
            Contract.HurdleObs(1.9, hx, ht, out d, out h);
            Assert.AreEqual(-0.3, d, 1e-12);
            Contract.HurdleObs(10.0, hx, ht, out d, out h);
            Assert.AreEqual((Contract.HurdleRange, 0.0), (d, h));
            // v7 terrain height-scan block (contract.py terrain_obs cases): +27 inputs (9x3 heading-frame grid)
            Assert.AreEqual(111, c.ObsDimFor(Contract.TerrainVersion));
            Assert.IsTrue(Contract.IsTerrainGeomName("rubble_01") && Contract.IsTerrainGeomName("step_03") && !Contract.IsTerrainGeomName("ground"));
            var dst = new float[111];
            Contract.TerrainObs(0.0, 0.0, 0.95, 0.0, new[] { 1.2 }, new[] { 0.30 }, new[] { 0.25 }, new[] { 0.15 }, new[] { 0.40 }, dst, 84);
            Assert.AreEqual(0.40f - 0.95f, dst[84 + 4 * 3 + 2], 1e-6f);
            Assert.AreEqual(-0.95f, dst[84 + 4 * 3 + 0], 1e-6f);
            Contract.TerrainObs(0.0, 0.0, 0.95, System.Math.PI * 0.5, new[] { 0.0 }, new[] { 1.2 }, new[] { 0.2 }, new[] { 0.2 }, new[] { 0.30 }, dst, 84);
            Assert.AreEqual(0.30f - 0.95f, dst[84 + 4 * 3 + 1], 1e-6f);
        }

        [Test]
        public void MarchCadenceDrivesTheClock()
        {
            var c = Load();
            Assert.AreEqual(1.5 * c.decimation * c.timestep, c.AdvancePhase(0.0, Vector3.zero, 1.5), 1e-12);
            Assert.AreEqual(0.0, c.AdvancePhase(0.3, Vector3.zero, 0.0));                        // v3: frozen at zero command
            Assert.AreEqual(c.AdvancePhase(0.1, Vector3.right), c.AdvancePhase(0.1, Vector3.right, 0.0));
        }

        [Test]
        public void SkillCommandOrderMatchesPython()
        {
            // contract.py SkillCommand(pelvis_height=-0.3, lift_foot="r", march_hz=1.5, knee_lift=0.2, torso_yaw=0.4,
            //                          torso_pitch=-0.1, hand=(0.5, -0.2, 0.3), arm=1).to_array()
            var s = new SkillCommand
            {
                pelvisHeight = -0.3f, liftFoot = SkillCommand.Foot.Right, marchHz = 1.5f, kneeLift = 0.2f,
                torsoYaw = 0.4f, torsoPitch = -0.1f, handTarget = new Vector3(0.5f, -0.2f, 0.3f), arm = 1,
            };
            var a = new float[ObservationBuilder.SkillDim];
            s.ToArray(a);
            CollectionAssert.AreEqual(new[] { -0.3f, 0f, 1f, 1.5f, 0.2f, 0.4f, -0.1f, 0.5f, -0.2f, 0.3f, 1f }, a);
            Assert.AreEqual(s, SkillCommand.FromArray(System.Array.ConvertAll(a, x => (double)x)));
        }
    }
}
