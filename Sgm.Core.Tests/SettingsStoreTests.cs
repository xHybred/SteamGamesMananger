using Sgm.Core.Configuration;
using Sgm.Core.Models;

namespace Sgm.Core.Tests;

public class SettingsStoreTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), $"sgm-settings-{Guid.NewGuid():N}.json");

    [Fact]
    public void DefaultsAreExpected()
    {
        var d = new AppSettings();
        Assert.Equal(new Dictionary<string, bool>
        {
            [GameSource.Epic] = true,
            [GameSource.Gog] = true,
            [GameSource.Xbox] = false,
            [GameSource.Ubisoft] = true,
            [GameSource.Ea] = true,
            [GameSource.BattleNet] = true,
            [GameSource.Desktop] = true,
        }, d.Sources);
        Assert.True(d.Overwrite);
        Assert.True(d.CheckForUpdatesOnLaunch);
        Assert.Equal("grid", d.View);
        Assert.Equal("normal", d.Density);
        Assert.Equal("steam", d.Theme);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("{}", true)]
    [InlineData("{\"last_version\":\"1.3.0.0\"}", true)]
    [InlineData("{\"last_version\":\"1.3.1.0\"}", false)]
    [InlineData("{\"last_version\":\"1.4.0.0\"}", false)]
    public void UpdateIsReportedOnceAndNeverOnAFreshInstall(string? existing, bool expected)
    {
        var path = TempFile();
        try
        {
            if (existing is not null)
                File.WriteAllText(path, existing);
            var store = new SettingsStore(path);
            var current = new Version(1, 3, 1, 0);

            Assert.Equal(expected, store.RecordRunningVersion(store.Load(), current));
            Assert.Equal("1.3.1.0", store.Load().LastVersion);
            Assert.False(store.RecordRunningVersion(store.Load(), current));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ThemeRoundTripAndBadValueFallsBackToSteam()
    {
        var path = TempFile();
        try
        {
            var store = new SettingsStore(path);
            var state = new AppSettings { Theme = "gray" };
            store.Save(state);
            Assert.Equal("gray", store.Load().Theme);

            store.Save(new AppSettings { Theme = "neon" });
            Assert.Equal("steam", store.Load().Theme);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RoundTripAndHardening()
    {
        var path = TempFile();
        try
        {
            var store = new SettingsStore(path);
            var state = new AppSettings();
            state.Sources[GameSource.Epic] = false;
            state.Density = "normal";
            state.ApiKey = "abc";
            state.CheckForUpdatesOnLaunch = false;
            state.Hidden.Add(new[] { "xbox", "VP9", "exe" });
            store.Save(state);

            var back = store.Load();
            Assert.False(back.Sources[GameSource.Epic]);
            Assert.False(back.Sources[GameSource.Xbox]);
            Assert.Equal("normal", back.Density);
            Assert.Equal("abc", back.ApiKey);
            Assert.False(back.CheckForUpdatesOnLaunch);
            Assert.Single(back.Hidden);
            Assert.Equal(new[] { "xbox", "VP9", "exe" }, back.Hidden[0]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WindowBoundsRoundTrip()
    {
        var path = TempFile();
        try
        {
            var store = new SettingsStore(path);
            store.Save(new AppSettings
            {
                WindowWidth = 1280,
                WindowHeight = 800,
                WindowLeft = 120.5,
                WindowTop = 40,
                WindowMaximized = true,
            });

            var back = store.Load();
            Assert.Equal(1280, back.WindowWidth);
            Assert.Equal(800, back.WindowHeight);
            Assert.Equal(120.5, back.WindowLeft!.Value);
            Assert.Equal(40, back.WindowTop!.Value);
            Assert.True(back.WindowMaximized);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingAndCorruptFilesReturnDefaults()
    {
        var missing = TempFile();
        Assert.True(new SettingsStore(missing).Load().Sources[GameSource.Gog]);

        var bad = TempFile();
        try
        {
            File.WriteAllText(bad, "{not json");
            var loaded = new SettingsStore(bad).Load();
            Assert.Equal("grid", loaded.View);
            Assert.Empty(loaded.Hidden);

            File.WriteAllText(bad, "{\"view\": \"-coverflow-\", \"hidden\": [[\"a\"]]}");
            Assert.Equal("grid", new SettingsStore(bad).Load().View);
        }
        finally
        {
            File.Delete(bad);
        }
    }
}
