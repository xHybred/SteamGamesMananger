using System.Drawing;
using System.Drawing.Imaging;
using Sgm.Core.Artwork;
using Sgm.Core.Models;
using Sgm.Core.Steam;
using Sgm.Core.Vdf;

namespace Sgm.Core.Tests;

public class ArtworkFillTests
{
    private static byte[] Image(int w, int h, ImageFormat format)
    {
        using var bmp = new Bitmap(w, h);
        using (var g = Graphics.FromImage(bmp))
            g.Clear(Color.CornflowerBlue);
        using var ms = new MemoryStream();
        bmp.Save(ms, format);
        return ms.ToArray();
    }

    [Theory]
    [InlineData(ArtKinds.Cover, 600, 900)]
    [InlineData(ArtKinds.Wide, 920, 430)]
    [InlineData(ArtKinds.Hero, 1920, 620)]
    [InlineData(ArtKinds.Icon, 256, 256)]
    public void EncodeGivesSteamSizes(string kind, int width, int height)
    {
        using var result = ImageService.Decode(ImageService.Encode(kind, Image(500, 500, ImageFormat.Png))!);
        Assert.Equal(new Size(width, height), result!.Size);
    }

    [Fact]
    public void EncodeKeepsAJpegThatAlreadyFits()
    {
        var cover = Image(600, 900, ImageFormat.Jpeg);
        Assert.Same(cover, ImageService.Encode(ArtKinds.Cover, cover));
    }

    [Fact]
    public void EncodeRejectsJunk() => Assert.Null(ImageService.Encode(ArtKinds.Cover, "<html>"u8.ToArray()));

    [Fact]
    public void ExistingArtIsCopiedUnderEachAccountsAppId()
    {
        var root = Path.Combine(Path.GetTempPath(), $"sgm-fill-{Guid.NewGuid():N}");
        try
        {
            var game = new GameInfo { Name = "Demo", Exe = @"C:\demo.exe" };
            var computed = ShortcutStore.GridAppIdFor(game);
            string[] users = { Path.Combine(root, "11"), Path.Combine(root, "22") };
            foreach (var (user, id) in new[] { (users[0], computed), (users[1], 77u) })
            {
                var data = ShortcutStore.Empty();
                ((Dictionary<string, object>)data["shortcuts"])["0"] = new Dictionary<string, object>
                {
                    ["appid"] = unchecked((int)id), ["AppName"] = "Demo", ["Exe"] = @"""C:\demo.exe""", ["icon"] = "",
                };
                ShortcutStore.Write(SteamPaths.ShortcutsPath(user), data);
            }

            var grid = SteamPaths.GridDir(users[0]);
            Directory.CreateDirectory(grid);
            foreach (var kind in ArtKinds.All)
                File.WriteAllText(Path.Combine(grid, ArtKinds.FileName(kind, computed)), kind);

            Assert.Equal(new ArtworkResult(1, 0), ArtworkService.Fill(null, new[] { game }, users, force: true));

            Assert.Equal(ArtKinds.Cover, File.ReadAllText(Path.Combine(grid, ArtKinds.FileName(ArtKinds.Cover, computed))));
            Assert.Equal(ArtKinds.All, GridIndex.Load(users[1]).Kinds(77));
            var entries = (Dictionary<string, object>)ShortcutStore.Load(SteamPaths.ShortcutsPath(users[1]))["shortcuts"];
            Assert.Equal(Path.Combine(SteamPaths.GridDir(users[1]), "77.ico"), ((Dictionary<string, object>)entries["0"])["icon"]);

            var backups = Directory.GetFiles(Path.Combine(users[1], "config"), "*.bak-*").Length;
            ArtworkService.Fill(null, new[] { game }, users, force: true);
            Assert.Equal(backups, Directory.GetFiles(Path.Combine(users[1], "config"), "*.bak-*").Length);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
