using System.Drawing;
using System.IO;
using Sgm.Core.Artwork;
using Sgm.Core.Configuration;
using Sgm.Core.Models;
using Sgm.Core.Steam;
using Sgm.Core.Vdf;

namespace Sgm.App.Services;

/// <summary>
/// Resolves a library cover for a game: an account's existing grid cover first,
/// otherwise store art cached under <c>.sgm_cache/cover_{appid}.jpg</c>.
/// </summary>
public static class ThumbnailService
{
    public static string CacheDir()
    {
        return AppPaths.CacheDirectory(".sgm_cache");
    }

    /// <summary>Best available cover path, or null. May download — call off the UI thread.</summary>
    public static string? Resolve(GameInfo game, IReadOnlyList<SteamAccount> accounts)
    {
        foreach (var account in accounts)
        {
            if (account.Grid.File(account.AppId(game), ArtKinds.Cover) is { } existing)
                return existing;
        }

        var dest = Path.Combine(CacheDir(), $"cover_{ShortcutStore.GridAppIdFor(game)}.jpg");
        if (File.Exists(dest) && new FileInfo(dest).Length > 0)
            return dest;

        using var source = AutoArtwork.Thumbnail(game);
        if (source == null)
            return null;

        const int height = 450;
        var width = Math.Max(1, (int)Math.Round((double)source.Width * height / source.Height));
        using var resized = ImageService.CoverResize(source, new Size(width, height));
        // A cancelled cover pass can still be writing the same file.
        var tmp = $"{dest}.{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(tmp, ImageService.EncodeJpg(resized, 85));
        File.Move(tmp, dest, overwrite: true);
        return dest;
    }
}
