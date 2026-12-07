using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace PoOlympic.Tests
{
    /// <summary>Speed control changes how much simulated time a frame shows, never the physics step.</summary>
    public class SimSpeedControllerTests
    {
        float _fixed, _maxDelta;

        [SetUp]
        public void Save()
        {
            _fixed = Time.fixedDeltaTime;
            _maxDelta = Time.maximumDeltaTime;
        }

        [TearDown]
        public void Restore()
        {
            SimSpeedController.SetFastForward(false);
            GameSettings.SimSpeed = 1f;
            Time.timeScale = 1f;
            Time.fixedDeltaTime = _fixed;
            Time.maximumDeltaTime = _maxDelta;
        }

        [Test]
        public void ViewingSpeeds_AreHalfOneTwoFour_AndTheCycleCoversThem()
        {
            CollectionAssert.AreEqual(new[] { 0.5f, 1f, 2f, 4f }, SimSpeedController.ViewingSpeeds);
            CollectionAssert.AreEquivalent(SimSpeedController.ViewingSpeeds, GameSettings.Speeds);
            Assert.AreEqual(1f, GameSettings.Speeds[0], "the cycle starts at real time");
        }

        [Test]
        public void EverySpeed_KeepsTheFixedStep_AndScalesTheCatchUpBudget()
        {
            float step = Time.fixedDeltaTime;
            Assert.AreEqual(0.005f, step, 1e-6f, "200 Hz physics (ProjectSettings/TimeManager)");
            foreach (var speed in SimSpeedController.ViewingSpeeds)
            {
                GameSettings.SimSpeed = speed;
                Assert.AreEqual(speed, Time.timeScale, $"{speed}×: timeScale");
                Assert.AreEqual(step, Time.fixedDeltaTime, $"{speed}×: the physics step must not change");
                Assert.AreEqual(SimSpeedController.BaseMaxDelta * Mathf.Max(1f, speed), Time.maximumDeltaTime, 1e-6f, $"{speed}×: frame budget");
                Assert.GreaterOrEqual(Time.maximumDeltaTime, Time.fixedDeltaTime);
            }
            // the same simulated span is the same number of physics steps at any speed
            Assert.AreEqual(2000, SimSpeedController.StepsFor(10.0, step));
        }

        [Test]
        public void FastForward_RunsFasterThanEveryViewingSpeed_AndRestores()
        {
            GameSettings.SimSpeed = 2f;
            float step = Time.fixedDeltaTime;
            SimSpeedController.SetFastForward(true);
            Assert.IsTrue(SimSpeedController.FastForward);
            Assert.AreEqual(SimSpeedController.FastForwardScale, Time.timeScale);
            Assert.Greater(SimSpeedController.FastForwardScale, SimSpeedController.ViewingSpeeds.Max());
            Assert.LessOrEqual(SimSpeedController.FastForwardScale, 100f, "Unity caps timeScale at 100");
            Assert.AreEqual(SimSpeedController.FastForwardMaxDelta, Time.maximumDeltaTime);
            Assert.AreEqual(step, Time.fixedDeltaTime);
            Assert.AreEqual("FF", GameSettings.SpeedLabel);

            GameSettings.SimSpeed = 4f;                                     // a viewing-speed change does not leave FF
            Assert.AreEqual(SimSpeedController.FastForwardScale, Time.timeScale);

            SimSpeedController.SetFastForward(false);
            Assert.AreEqual(4f, Time.timeScale, "back to the viewing speed");
            Assert.AreEqual("4×", GameSettings.SpeedLabel);
        }

        [Test]
        public void AFreeze_SurvivesSpeedAndFastForwardChanges()
        {
            Time.timeScale = 0f;                                            // hit-stop / replay / pause
            GameSettings.SimSpeed = 4f;
            SimSpeedController.SetFastForward(true);
            Assert.AreEqual(0f, Time.timeScale);
            Assert.AreEqual(SimSpeedController.FastForwardScale, SimSpeedController.EffectiveScale, "…and releases to FF");
        }
    }
}
