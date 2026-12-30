using Sgm.Core.Scanners;
using Sgm.Core.Scanners.Xbox;

namespace Sgm.Core.Tests;

public class XboxClassifierTests
{
    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sgm-xb-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Theory]
    [InlineData("Microsoft.WindowsCalculator", "Calculator")]
    [InlineData("Microsoft.VCLibs.140.00", "Microsoft.VCLibs")]
    [InlineData("Microsoft.NET.Native.Framework", "Microsoft.NET")]
    [InlineData("Microsoft.XboxGameCallableUI", "Xbox")]
    [InlineData("Anything", "1527c705-839a-4832-9118-54d4bd6a0c89")]
    [InlineData("Anything", "")]
    public void ShouldSkipSystemAndGuidNames(string family, string name)
        => Assert.True(XboxRules.ShouldSkip(family, name));

    [Theory]
    [InlineData("Steam", "Steam")]
    [InlineData("PocketpairInc.Palworld", "Palworld")]
    [InlineData("BethesdaSoftworks.DOOMEternal", "DOOMEternal")]
    public void KeepsRealGames(string family, string name)
        => Assert.False(XboxRules.ShouldSkip(family, name));

    [Fact]
    public void ManifestArtUsesLargestScale()
    {
        var dir = TempDir();
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "Logo.scale-100.png"), new byte[4]);
            File.WriteAllBytes(Path.Combine(dir, "Logo.scale-200.png"), new byte[4]);
            File.WriteAllText(Path.Combine(dir, "AppxManifest.xml"),
                "<?xml version=\"1.0\"?><Package><Applications><Application Id=\"App\">" +
                "<VisualElements Square150x150Logo=\"Logo.png\" /></Application></Applications></Package>");

            var manifest = XboxScanner.ReadManifest(dir);
            var art = manifest.Art;
            Assert.True(art.ContainsKey("squares"));
            Assert.EndsWith("Logo.scale-200.png", art["squares"]);
            Assert.Equal(new[] { "App" }, manifest.AppIds);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ManifestLeavesOutHiddenApps()
    {
        var dir = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "AppxManifest.xml"),
                "<?xml version=\"1.0\"?><Package><Applications>" +
                "<Application Id=\"Helper\"><VisualElements DisplayName=\"Helper\" AppListEntry=\"none\" /></Application>" +
                "<Application Id=\"Game\"><VisualElements DisplayName=\"Palworld\" /></Application>" +
                "</Applications></Package>");

            var manifest = XboxScanner.ReadManifest(dir);
            Assert.Equal(new[] { "Game" }, manifest.AppIds);
            Assert.Equal("Palworld", manifest.DisplayName);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ManifestReadsDisplayNameAndSplashArt()
    {
        var dir = TempDir();
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "Splash.png"), new byte[4]);
            File.WriteAllText(Path.Combine(dir, "AppxManifest.xml"),
                "<?xml version=\"1.0\"?><Package><Properties><DisplayName>Ignored</DisplayName></Properties>" +
                "<Applications><Application Id=\"Game\"><VisualElements DisplayName=\"Palworld\" SplashScreenImage=\"Splash.png\" />" +
                "</Application></Applications></Package>");

            var manifest = XboxScanner.ReadManifest(dir);
            Assert.Equal("Palworld", manifest.DisplayName);
            Assert.Equal(new[] { "Game" }, manifest.AppIds);
            Assert.EndsWith("Splash.png", manifest.Art["heroes"]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ManifestSkipsMsResourceDisplayNames()
    {
        var dir = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "AppxManifest.xml"),
                "<?xml version=\"1.0\"?><Package><Applications><Application Id=\"Game\">" +
                "<VisualElements DisplayName=\"ms-resource://App/Resources/Name\" /></Application></Applications></Package>");

            Assert.Equal("", XboxScanner.ReadManifest(dir).DisplayName);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void FriendlyNamesExpandKnownIds()
    {
        Assert.Equal("Minecraft: Bedrock", XboxRules.FriendlyName("Microsoft.MinecraftUWP"));
        Assert.Equal("Palworld", XboxRules.FriendlyName("PocketpairInc.Palworld"));
    }
}
