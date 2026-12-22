using System.Collections.Generic;
using NUnit.Framework;
using PoOlympic.Editor;

namespace PoOlympic.Tests
{
    public class PlaySceneLauncherTests
    {
        [Test]
        public void ResolveScenePath_DefaultsToMainMenu_WhenFlagMissing()
        {
            Assert.AreEqual(PlaySceneLauncher.DefaultScenePath, PlaySceneLauncher.ResolveScenePath(null, _ => false));
            Assert.AreEqual(PlaySceneLauncher.DefaultScenePath, PlaySceneLauncher.ResolveScenePath(new string[0], _ => false));
            Assert.AreEqual(PlaySceneLauncher.DefaultScenePath,
                PlaySceneLauncher.ResolveScenePath(new[] { "-projectPath", ".", "-executeMethod", "Foo" }, _ => false));
        }

        [Test]
        public void ResolveScenePath_ResolvesBareNameAndFilenameInScenesFolder()
        {
            Assert.AreEqual(
                "Assets/_Project/Scenes/Event_LowHurdleDash.unity",
                PlaySceneLauncher.ResolveScenePath(new[] { "-scene", "Event_LowHurdleDash" }, _ => false));
            Assert.AreEqual(
                "Assets/_Project/Scenes/Event_LowHurdleDash.unity",
                PlaySceneLauncher.ResolveScenePath(new[] { "-scene", "Event_LowHurdleDash.unity" }, _ => false));
        }

        [Test]
        public void ResolveScenePath_SupportsEqualsSyntaxAndFullAssetPath()
        {
            var existing = new HashSet<string>
            {
                "Assets/_Project/Scenes/Event_AlpineRamp.unity",
                "Assets/_Project/Scenes/MainMenu.unity",
            };

            Assert.AreEqual(
                "Assets/_Project/Scenes/Event_AlpineRamp.unity",
                PlaySceneLauncher.ResolveScenePath(
                    new[] { @"-scene=Assets\_Project\Scenes\Event_AlpineRamp.unity" },
                    existing.Contains));

            Assert.AreEqual(
                "Assets/_Project/Scenes/MainMenu.unity",
                PlaySceneLauncher.ResolveScenePath(
                    new[] { "-scene", "Assets/_Project/Scenes/MainMenu" },
                    existing.Contains));
        }

        [Test]
        public void ResolveScenePath_ReturnsScenesFolderCandidate_WhenSceneDoesNotExist()
        {
            Assert.AreEqual(
                "Assets/_Project/Scenes/NonExistent.unity",
                PlaySceneLauncher.ResolveScenePath(new[] { "-scene", "NonExistent" }, _ => false));
        }
    }
}
