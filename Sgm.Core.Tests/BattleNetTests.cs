using System.Text;
using Sgm.Core.Models;
using Sgm.Core.Scanners;
using Sgm.Core.Steam;
using Sgm.Core.Vdf;
using Sgm.Launch;

namespace Sgm.Core.Tests;

public class BattleNetTests
{
    private static byte[] Varint(ulong value)
    {
        var bytes = new List<byte>();
        do
        {
            var b = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0)
                b |= 0x80;
            bytes.Add(b);
        } while (value != 0);
        return bytes.ToArray();
    }

    private static byte[] Key(int number, int wire) => Varint((ulong)((number << 3) | wire));

    private static byte[] LenField(int number, byte[] data)
        => Key(number, 2).Concat(Varint((ulong)data.Length)).Concat(data).ToArray();

    private static byte[] VarintField(int number, ulong value)
        => Key(number, 0).Concat(Varint(value)).ToArray();

    private static byte[] Installation(string uid, string productCode, string installPath, bool installed)
    {
        var settings = LenField(1, Encoding.UTF8.GetBytes(installPath));
        var baseState = VarintField(1, installed ? 1UL : 0UL);
        var state = LenField(1, baseState);
        return LenField(1, Encoding.UTF8.GetBytes(uid))
            .Concat(LenField(2, Encoding.UTF8.GetBytes(productCode)))
            .Concat(LenField(3, settings))
            .Concat(LenField(4, state))
            .ToArray();
    }

    [Fact]
    public void ParseInstallReadsUidPathAndInstalledFlag()
    {
        var blob = Installation("fenris", "fen", @"C:\Games\Diablo IV", installed: true);
        var parsed = BattleNetScanner.ParseInstall(blob);
        Assert.NotNull(parsed);
        Assert.Equal("fenris", parsed!.Value.Uid);
        Assert.Equal("fen", parsed.Value.ProductCode);
        Assert.True(parsed.Value.Installed);
        Assert.Equal(@"C:\Games\Diablo IV", parsed.Value.InstallPath);
    }

    [Fact]
    public void UninstalledFlagIsReported()
    {
        var blob = Installation("fenris", "fen", @"C:\Games\Diablo IV", installed: false);
        Assert.False(BattleNetScanner.ParseInstall(blob)!.Value.Installed);
    }

    [Fact]
    public void ProductDbTopLevelEnumeratesInstallations()
    {
        var db = Installation("fenris", "fen", @"C:\a", true)
            .Concat(Installation("w3", "w3", @"C:\b", true)).ToArray();
        var installs = BattleNetScanner.Fields(db).Where(f => f.Number == 1 && f.Wire == 2).ToList();
        Assert.Equal(2, installs.Count);
    }

    [Theory]
    [InlineData("agent")]
    [InlineData("agent_beta")]
    [InlineData("battle.net")]
    [InlineData("wow_beta")]
    [InlineData("wowt")]
    [InlineData("wow_classic_ptr")]
    public void IgnoredUidsAreDetected(string uid)
        => Assert.True(BattleNetScanner.IsIgnoredUid(uid));

    [Theory]
    [InlineData("wow")]
    [InlineData("wow_classic")]
    [InlineData("wow_classic_era")]
    [InlineData("fenris")]
    [InlineData("brand_new")]
    public void ShippableUidsAreNotIgnored(string uid)
        => Assert.False(BattleNetScanner.IsIgnoredUid(uid));

    [Theory]
    [InlineData("fenris", "battlenet fenris Fen")]
    [InlineData("wow_classic_era", "battlenet wow_classic_era")]
    [InlineData("brand_new", "battlenet brand_new")]
    public void EveryGameIsLaunchedByItsUid(string uid, string options)
        => Assert.Equal(options, BattleNetScanner.LaunchOptionsFor(uid));

    [Theory]
    [InlineData("Diablo IV", @"C:\bnet\Battle.net.exe", "--exec=\"launch Fen\"")]
    [InlineData("My Diablo", @"C:\bnet\Battle.net.exe", "--exec=\"launch Fen\"")]
    [InlineData("Diablo IV", @"D:\old\Battle.net.exe", "--uri=\"battlenet://game/fenris\"")]
    public void OldBattleNetShortcutIsReplacedInPlace(string oldName, string oldExe, string oldOptions)
    {
        var data = ShortcutStore.Empty();
        ShortcutStore.MergeGames(data, new[] { new GameInfo { Name = oldName, Exe = oldExe, LaunchOptions = oldOptions } }, overwrite: false);
        var id = ShortcutStore.AppIdOf(ShortcutStore.Entries(data).Single());

        var game = new GameInfo { Name = "Diablo IV", Exe = @"C:\sgm\SgmLaunch.exe", FormerExe = @"C:\bnet\Battle.net.exe", LaunchOptions = "battlenet fenris Fen" };
        game.FormerLaunchOptions.AddRange(BattleNetScanner.FormerLaunchOptionsFor("fenris", "fenris"));
        Assert.Null(new ShortcutIndex(data).Find(game));
        var stats = ShortcutStore.MergeGames(data, new[] { game }, overwrite: false);

        var entry = ShortcutStore.Entries(data).Single();
        Assert.Equal((0, 1), (stats.Added, stats.Updated));
        Assert.Equal("battlenet fenris Fen", entry["LaunchOptions"]);
        Assert.Equal(id, ShortcutStore.AppIdOf(entry));
        Assert.Same(entry, new ShortcutIndex(data).Find(game));
    }

    [Fact]
    public void ShortcutsToOtherBattleNetGamesAreLeftAlone()
    {
        var data = ShortcutStore.Empty();
        ShortcutStore.MergeGames(data, new[]
        {
            new GameInfo { Name = "Battle.net", Exe = @"C:\bnet\Battle.net.exe" },
            new GameInfo { Name = "Hearthstone", Exe = @"C:\bnet\Battle.net.exe", LaunchOptions = "--exec=\"launch WTCG\"" },
        }, overwrite: false);

        var game = new GameInfo { Name = "Diablo IV", Exe = @"C:\sgm\SgmLaunch.exe", FormerExe = @"C:\bnet\Battle.net.exe", LaunchOptions = "battlenet fenris Fen" };
        game.FormerLaunchOptions.AddRange(BattleNetScanner.FormerLaunchOptionsFor("fenris", "fenris"));

        Assert.Equal(1, ShortcutStore.MergeGames(data, new[] { game }, overwrite: false).Added);
    }

    [Fact]
    public void LauncherIsBuiltIntoTheAppAndReplacesAnOldCopy()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sgm-launch-{Guid.NewGuid():N}.exe");
        try
        {
            File.WriteAllText(path, "old");
            GameLauncher.Install(path);
            Assert.Equal("MZ"u8.ToArray(), File.ReadAllBytes(path)[..2]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private const string SignedIn = """
        I 05:43:49 [Main] {Main} Opening IPC shared memory. queueName=User:me:Battle.net IPC ShMem mode=server
        I 05:43:55 [BNLogin] {Main} Logged into Battle.net successfully. |bnet=1:0:0
        I 05:43:56 [GameController] {Main} GameController initialization complete
        """;

    [Fact]
    public void ClientIsReadyOnlyAfterSignIn()
    {
        var lines = SignedIn.Split('\n');
        Assert.True(BattleNetLog.IsMainClient(SignedIn));
        Assert.False(BattleNetLog.IsMainClient("IPC ShMem mode=client"));
        Assert.False(BattleNetLog.IsReady(lines[0]));
        Assert.False(BattleNetLog.IsReady(lines[0] + lines[1]));
        Assert.True(BattleNetLog.IsReady(SignedIn));
    }

    [Fact]
    public void LaunchIsRecognisedForTheRightGameOnly()
    {
        const string log = "D 20:31:34 [ProductState] {Main} InstallState (auks): GameLaunching=1\nD 20:31:35 [ProductState] {Main} InstallState (w3): playable=1";
        Assert.True(BattleNetLog.IsLaunching(log, "AUKS"));
        Assert.False(BattleNetLog.IsLaunching(log, "w3"));
    }

    [Fact]
    public void AggregateCatalogReadsNames()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sgm-bn-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "aggregate.json"),
                "{\"installed\":[{\"product_id\":\"brand_new\",\"name\":\"Brand New Game\"}]}");
            var catalog = BattleNetScanner.AggregateCatalog(dir);
            Assert.Equal("Brand New Game", catalog["brand_new"].Name);
            Assert.Empty(BattleNetScanner.AggregateLogos(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AggregateLogosReadsProductIds()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sgm-bn-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "aggregate.json"),
                "{\"installed\":[{\"product_id\":\"fenris\",\"logo_art_uri\":\"https://cdn/d4.png\"}]}");
            var logos = BattleNetScanner.AggregateLogos(dir);
            Assert.Equal("https://cdn/d4.png", logos["fenris"]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
