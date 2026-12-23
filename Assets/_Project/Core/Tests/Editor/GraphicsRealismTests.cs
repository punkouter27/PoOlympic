using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace PoOlympic.Tests
{
    /// <summary>Targeted tests verifying PoOlympics 20 graphics realism upgrades.</summary>
    public class GraphicsRealismTests
    {
        [Test]
        public void WeatherPreset_IncludesGoldenHourAndCyclesAllFour()
        {
            var orig = GameSettings.Weather;
            try
            {
                GameSettings.Weather = WeatherPreset.Clear;
                GameSettings.NextWeather();
                Assert.AreEqual(WeatherPreset.GoldenHour, GameSettings.Weather);
                Assert.AreEqual("Golden Hour", GameSettings.WeatherLabel);
                GameSettings.NextWeather();
                Assert.AreEqual(WeatherPreset.Overcast, GameSettings.Weather);
                GameSettings.NextWeather();
                Assert.AreEqual(WeatherPreset.Rain, GameSettings.Weather);
                GameSettings.NextWeather();
                Assert.AreEqual(WeatherPreset.Clear, GameSettings.Weather);
            }
            finally
            {
                GameSettings.Weather = orig;
            }

            var clear = StadiumWeatherLut.Build("Event_LowHurdleDash", WeatherPreset.Clear);
            var golden = StadiumWeatherLut.Build("Event_LowHurdleDash", WeatherPreset.GoldenHour);
            var overcast = StadiumWeatherLut.Build("Event_LowHurdleDash", WeatherPreset.Overcast);
            var rain = StadiumWeatherLut.Build("Event_LowHurdleDash", WeatherPreset.Rain);
            Assert.Greater(golden.SunIntensity, clear.SunIntensity);
            Assert.Greater(clear.SunIntensity, overcast.SunIntensity);
            Assert.Greater(overcast.SunIntensity, rain.SunIntensity);
            Assert.Less(rain.TrackRoughness, clear.TrackRoughness);
        }

        [Test]
        public void StadiumRealismRig_GeneratesMondoTrackMicroTextureAndIsPhysXFree()
        {
            Assert.IsFalse(StadiumRealismRig.UsesPhysX);
            var tex = StadiumRealismRig.BuildOrGetTrackMicroTexture();
            Assert.IsNotNull(tex);
            Assert.AreEqual(256, tex.width);
            Assert.AreEqual(256, tex.height);
        }

        [Test]
        public void UrpSettingsAndShaders_MeetRealismBudgets()
        {
            string rp = File.ReadAllText("Assets/_Project/Data/Settings/PC_RPAsset.asset");
            StringAssert.Contains("m_MainLightShadowmapResolution: 4096", rp);
            StringAssert.Contains("m_ShadowCascadeCount: 4", rp);

            string renderer = File.ReadAllText("Assets/_Project/Data/Settings/PC_Renderer.asset");
            StringAssert.Contains("Intensity: 0.55", renderer);
            StringAssert.Contains("Samples: 2", renderer);

            foreach (var shader in new[]
            {
                "Assets/_Project/Environments/Shaders/PoContactShadow.shader",
                "Assets/_Project/Environments/Shaders/Crowd.shader",
                "Assets/_Project/Environments/Shaders/PoRefractiveGlass.shader",
                "Assets/_Project/Environments/Shaders/PoFluidRipple.shader",
                "Assets/_Project/Environments/Shaders/PoVolumetricSmoke.shader",
                "Assets/_Project/Environments/Shaders/PoStadiumSurface.shader",
                "Assets/_Project/Environments/Shaders/PoLedRibbon.shader",
            })
            {
                Assert.IsTrue(File.Exists(shader), $"Missing shader: {shader}");
            }

            string vol = File.ReadAllText("Assets/_Project/Data/Settings/StadiumLook_Volume.asset");
            StringAssert.Contains("SplitToning", vol);
            StringAssert.Contains("Bloom", vol);
            StringAssert.Contains("Vignette", vol);
        }
    }
}
