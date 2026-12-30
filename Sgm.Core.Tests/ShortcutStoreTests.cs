using System.Collections.Generic;
using Sgm.Core.Models;
using Sgm.Core.Vdf;

namespace Sgm.Core.Tests;

public class ShortcutStoreTests
{
    private static GameInfo Game(string name = "Demo", string exe = @"C:\demo.exe")
        => new() { Name = name, Exe = exe, StartDir = @"C:\", Source = GameSource.Epic };

    [Fact]
    public void MergeDedupesWithoutOverwriteThenUpdates()
    {
        var data = ShortcutStore.Empty();
        var g = Game();

        var s1 = ShortcutStore.MergeGames(data, new[] { g }, overwrite: false);
        Assert.Equal(1, s1.Added);

        var s2 = ShortcutStore.MergeGames(data, new[] { g }, overwrite: false);
        Assert.Equal(1, s2.Skipped);
        Assert.Single((Dictionary<string, object>)data["shortcuts"]);

        var s3 = ShortcutStore.MergeGames(data, new[] { g }, overwrite: true);
        Assert.Equal(1, s3.Updated);
    }

    private static Dictionary<string, object> With(Dictionary<string, object> entry)
        => new() { ["shortcuts"] = new Dictionary<string, object> { ["0"] = entry } };

    [Fact]
    public void FindIgnoresPathStyleAndKeepsTheStoredId()
    {
        var data = With(new Dictionary<string, object> { ["appid"] = -5, ["AppName"] = "Demo", ["Exe"] = "C:/DEMO.exe" });
        Assert.Equal(unchecked((uint)-5), ShortcutStore.AppIdOf(new ShortcutIndex(data).Find(Game())!));
    }

    [Fact]
    public void OverwriteKeepsEverythingButTheLaunchFields()
    {
        var entry = new Dictionary<string, object>
        {
            ["appid"] = -5, ["AppName"] = "Demo", ["Exe"] = @"""C:\demo.exe""", ["StartDir"] = @"""D:\old""",
            ["LaunchOptions"] = "-mine", ["icon"] = @"C:\my.ico", ["LastPlayTime"] = 123, ["IsHidden"] = 1,
        };
        var stats = ShortcutStore.MergeGames(With(entry), new[] { Game() }, overwrite: true);

        Assert.True(stats.Changed);
        Assert.Equal(@"""C:\""", entry["StartDir"]);
        Assert.Equal(-5, entry["appid"]);
        Assert.Equal("-mine", entry["LaunchOptions"]);
        Assert.Equal(@"C:\my.ico", entry["icon"]);
        Assert.Equal(123, entry["LastPlayTime"]);
        Assert.Equal(1, entry["IsHidden"]);
    }

    [Fact]
    public void MergeReportsNoChangeWhenShortcutsAreCurrent()
    {
        var data = ShortcutStore.Empty();
        Assert.True(ShortcutStore.MergeGames(data, new[] { Game() }, overwrite: true).Changed);
        Assert.False(ShortcutStore.MergeGames(data, new[] { Game() }, overwrite: true).Changed);
    }

    [Fact]
    public void MovedGameUpdatesItsOldShortcut()
    {
        var missing = $@"C:\gone-{Guid.NewGuid():N}\demo.exe";
        var entry = new Dictionary<string, object> { ["appid"] = -5, ["AppName"] = "Demo", ["Exe"] = $"\"{missing}\"" };
        var data = With(entry);
        var stats = ShortcutStore.MergeGames(data, new[] { Game() }, overwrite: false);

        Assert.Equal((0, 1), (stats.Added, stats.Updated));
        Assert.Equal(@"""C:\demo.exe""", entry["Exe"]);
        Assert.Equal(-5, entry["appid"]);
        Assert.Single((Dictionary<string, object>)data["shortcuts"]);
    }

    [Fact]
    public void SetIconsKeepsAnIconTheUserPicked()
    {
        var custom = Path.GetTempFileName();
        try
        {
            var entry = new Dictionary<string, object> { ["AppName"] = "Demo", ["Exe"] = @"""C:\demo.exe""", ["icon"] = custom };
            var icons = new[] { (Game(), @"C:\grid\1.ico") };
            Assert.False(ShortcutStore.SetIcons(With(entry), icons, @"C:\grid"));
            entry["icon"] = "";
            Assert.True(ShortcutStore.SetIcons(With(entry), icons, @"C:\grid"));
            Assert.Equal(@"C:\grid\1.ico", entry["icon"]);
        }
        finally
        {
            File.Delete(custom);
        }
    }

    [Fact]
    public void PruneRemovesOnlySystemEntries()
    {
        var data = new Dictionary<string, object>
        {
            ["shortcuts"] = new Dictionary<string, object>
            {
                ["0"] = new Dictionary<string, object> { ["AppName"] = "Dead Island 2", ["Exe"] = @"""C:\x.exe""" },
                ["1"] = new Dictionary<string, object> { ["AppName"] = "Microsoft.LockApp", ["Exe"] = @"""C:\Windows\explorer.exe""" },
                ["2"] = new Dictionary<string, object> { ["AppName"] = "1527c705-839a-4832-9118-54d4bd6a0c89", ["Exe"] = @"""C:\Windows\explorer.exe""" },
            },
        };

        var removed = ShortcutStore.PruneSystemEntries(data);
        Assert.Equal(2, removed);
        Assert.Equal(new[] { "0" }, ((Dictionary<string, object>)data["shortcuts"]).Keys.ToArray());
    }

    [Fact]
    public void RemoveGamesRemovesMatchingShortcuts()
    {
        var data = ShortcutStore.Empty();
        var g = Game();
        ShortcutStore.MergeGames(data, new[] { g }, overwrite: false);
        var other = Game("Other", @"C:\other.exe");
        ShortcutStore.MergeGames(data, new[] { other }, overwrite: false);

        var removed = ShortcutStore.RemoveGames(data, new[] { g });
        Assert.Equal(1, removed);
        var shortcuts = (Dictionary<string, object>)data["shortcuts"];
        Assert.Single(shortcuts);
        var entry = (Dictionary<string, object>)shortcuts["1"];
        Assert.Equal("Other", entry["AppName"]);
    }

    [Fact]
    public void WriteAndLoadRoundTripWithBackup()
    {
        var root = Path.Combine(Path.GetTempPath(), $"sgm-user-{Guid.NewGuid():N}");
        var userDir = Path.Combine(root, "userdata", "999");
        Directory.CreateDirectory(userDir);
        try
        {
            var path = Steam.SteamPaths.ShortcutsPath(userDir);
            var data = ShortcutStore.Empty();
            ShortcutStore.MergeGames(data, new[] { Game() }, overwrite: false);
            var firstBackup = ShortcutStore.Write(path, data);
            Assert.Null(firstBackup); // new file
            Assert.True(File.Exists(path));

            var loaded = ShortcutStore.Load(path);
            Assert.Single((Dictionary<string, object>)loaded["shortcuts"]);

            var secondBackup = ShortcutStore.Write(path, loaded);
            Assert.NotNull(secondBackup);
            Assert.True(File.Exists(secondBackup));

            var thirdBackup = ShortcutStore.Write(path, loaded);
            Assert.NotEqual(secondBackup, thirdBackup);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RenamedShortcutIsNotAddedTwice()
    {
        var game = Game("Halo Infinite", @"C:\Windows\explorer.exe");
        game.LaunchOptions = @"shell:AppsFolder\Halo!Game";
        var data = With(new Dictionary<string, object>
        {
            ["AppName"] = "HaloInfinite", ["Exe"] = @"""C:\Windows\explorer.exe""", ["LaunchOptions"] = @"shell:AppsFolder\Halo!Game -mine",
        });
        var stats = ShortcutStore.MergeGames(data, new[] { game }, overwrite: true);

        Assert.Equal((0, 1), (stats.Added, stats.Updated));
        Assert.Equal(@"shell:AppsFolder\Halo!Game -mine", ShortcutStore.Entries(data).Single()["LaunchOptions"]);
        Assert.Equal(1, ShortcutStore.RemoveGames(data, new[] { game }));
    }

    [Fact]
    public void GamesSharingALauncherStaySeparate()
    {
        const string launcher = @"C:\bnet\Battle.net.exe";
        var data = ShortcutStore.Empty();
        GameInfo Launcher(string name, string options) => new() { Name = name, Exe = launcher, LaunchOptions = options, IconExe = @"C:\g\" + name + ".exe" };
        var stats = ShortcutStore.MergeGames(data,
            new[] { Launcher("A", ""), Launcher("B", ""), Launcher("C", "--exec=1"), Launcher("D", "--exec=12") }, overwrite: false);
        Assert.Equal(4, stats.Added);
    }

    [Fact]
    public void MovedGameKeepsTheUsersLaunchOptions()
    {
        var entry = new Dictionary<string, object>
        {
            ["AppName"] = "Demo", ["Exe"] = $@"""C:\gone-{Guid.NewGuid():N}\demo.exe""", ["LaunchOptions"] = "-mine",
        };
        var game = Game();
        game.LaunchOptions = "-new";
        ShortcutStore.MergeGames(With(entry), new[] { game }, overwrite: false);
        Assert.Equal(@"""C:\demo.exe""", entry["Exe"]);
        Assert.Equal("-mine", entry["LaunchOptions"]);
    }
}
