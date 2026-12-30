using System.Collections.Generic;
using System.IO;
using Sgm.Core.Steam;

namespace Sgm.Core.Artwork;

public static class ArtKinds
{
    public const string Cover = "grids";
    public const string Wide = "headers";
    public const string Hero = "heroes";
    public const string Logo = "logos";
    public const string Icon = "icons";

    public static readonly IReadOnlyList<string> All = new[] { Cover, Wide, Hero, Logo, Icon };

    public static string FileName(string kind, uint appid) => kind switch
    {
        Cover => $"{appid}p.jpg",
        Wide => $"{appid}.jpg",
        Hero => $"{appid}_hero.jpg",
        Logo => $"{appid}_logo.png",
        Icon => $"{appid}.ico",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown artwork kind"),
    };

    internal static (uint AppId, string Kind)? Parse(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var digits = 0;
        while (digits < stem.Length && char.IsAsciiDigit(stem[digits]))
            digits++;
        if (!uint.TryParse(stem.AsSpan(0, digits), out var appid))
            return null;

        var icon = Path.GetExtension(fileName).Equals(".ico", StringComparison.OrdinalIgnoreCase);
        var image = Path.GetExtension(fileName).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp";
        return stem[digits..].ToLowerInvariant() switch
        {
            "" when icon => (appid, Icon),
            "" when image => (appid, Wide),
            "p" when image => (appid, Cover),
            "_hero" when image => (appid, Hero),
            "_logo" when image => (appid, Logo),
            _ => null,
        };
    }
}

public sealed class GridIndex
{
    private readonly Dictionary<(uint AppId, string Kind), string> _files = new();

    public static GridIndex Load(string userDir)
    {
        var index = new GridIndex();
        var grid = new DirectoryInfo(SteamPaths.GridDir(userDir));
        try
        {
            if (grid.Exists)
                foreach (var file in grid.EnumerateFiles())
                    if (file.Length > 0 && ArtKinds.Parse(file.Name) is { } key)
                        index._files.TryAdd(key, file.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable folder counts as having no artwork.
        }
        return index;
    }

    public string? File(uint appid, string kind) => _files.GetValueOrDefault((appid, kind));

    public List<string> Kinds(uint appid)
        => ArtKinds.All.Where(kind => _files.ContainsKey((appid, kind))).ToList();
}
