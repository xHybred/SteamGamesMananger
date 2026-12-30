using System.Buffers;
using System.Buffers.Text;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Sgm.Core.Models;
using Sgm.Core.Steam;

namespace Sgm.Core.Scanners;

/// <summary>
/// Epic Games Store scanner: reads <c>%PROGRAMDATA%\Epic\...\Manifests\*.item</c>
/// plus the launcher's base64 <c>catcache.bin</c> catalog art.
/// </summary>
public sealed class EpicScanner : IScanner
{
    private static readonly HashSet<string> SkipNamespaces = new(StringComparer.Ordinal) { "ue", "unrealengine" };
    private static readonly string[] SkipAppSuffixes = { "_dedicatedserver" };

    private readonly string? _manifests;
    private readonly string? _launcher;

    public string Name => GameSource.Epic;

    public EpicScanner(string? manifests = null, string? launcher = null)
    {
        _manifests = manifests;
        _launcher = launcher;
    }

    public static string ManifestsDir(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return SteamPaths.ExpandPath(explicitPath);
        var baseDir = Environment.GetEnvironmentVariable("PROGRAMDATA") ?? @"C:\ProgramData";
        var standard = Path.Combine(baseDir, "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (Directory.Exists(standard) || !OperatingSystem.IsWindows())
            return standard;
        var custom = RegistryReader.Value(@"SOFTWARE\Epic Games\EpicGamesLauncher", "AppDataPath");
        return custom.Length > 0 ? Path.Combine(custom, "Manifests") : standard;
    }

    public static string LauncherExe(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return explicitPath;
        var pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? @"C:\Program Files (x86)";
        foreach (var rel in new[]
                 {
                     new[] { "Epic Games", "Launcher", "Portal", "Binaries", "Win64", "EpicGamesLauncher.exe" },
                     new[] { "Epic Games", "Launcher", "Portal", "Binaries", "Win32", "EpicGamesLauncher.exe" },
                 })
        {
            var cand = Path.Combine(new[] { pf86 }.Concat(rel).ToArray());
            if (File.Exists(cand))
                return cand;
        }
        var registered = OperatingSystem.IsWindows() ? RegistryReader.ProtocolHandler("com.epicgames.launcher") : "";
        return registered.Length > 0
            ? registered
            : Path.Combine(pf86, "Epic Games", "Launcher", "Portal", "Binaries", "Win64", "EpicGamesLauncher.exe");
    }

    public static string CatalogPath(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return SteamPaths.ExpandPath(explicitPath);
        var baseDir = Environment.GetEnvironmentVariable("PROGRAMDATA") ?? @"C:\ProgramData";
        return Path.Combine(baseDir, "Epic", "EpicGamesLauncher", "Data", "Catalog", "catcache.bin");
    }

    private static readonly (string Kind, string[] Types)[] CatalogArt =
    {
        ("grids", new[] { "DieselGameBoxTall", "OfferImageTall", "DieselGameBox" }),
        ("headers", new[] { "DieselGameBox", "OfferImageWide", "DieselGameBoxWide" }),
        ("heroes", new[] { "DieselGameBoxWide", "DieselGameBox", "OfferImageWide" }),
        ("logos", new[] { "DieselGameBoxLogo" }),
    };

    /// <summary>
    /// Map CatalogItemId to artwork by kind from the launcher's base64 JSON cache,
    /// limited to <paramref name="wanted"/> ids when given.
    /// </summary>
    public static Dictionary<string, Dictionary<string, string>> LoadCatalogArt(string path, IReadOnlySet<string>? wanted = null)
    {
        var result = new Dictionary<string, Dictionary<string, string>>();
        if (!File.Exists(path))
            return result;

        JsonDocument doc;
        try
        {
            var data = File.ReadAllBytes(path);
            if (Base64.DecodeFromUtf8InPlace(data, out var written) != OperationStatus.Done)
                return result;
            doc = JsonDocument.Parse(data.AsMemory(0, written));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return result;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return result;

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                var id = GetString(item, "id");
                if (id.Length == 0 || (wanted != null && !wanted.Contains(id)))
                    continue;
                if (!item.TryGetProperty("keyImages", out var keyImages) || keyImages.ValueKind != JsonValueKind.Array)
                    continue;

                var images = new Dictionary<string, string>();
                foreach (var ki in keyImages.EnumerateArray())
                {
                    if (ki.ValueKind != JsonValueKind.Object)
                        continue;
                    var type = GetString(ki, "type");
                    var url = GetString(ki, "url");
                    if (type.Length > 0 && url.Length > 0)
                        images[type] = url;
                }

                var art = new Dictionary<string, string>();
                foreach (var (kind, types) in CatalogArt)
                {
                    var type = types.FirstOrDefault(images.ContainsKey);
                    if (type != null)
                        art[kind] = images[type];
                }
                if (art.Count > 0)
                    result[id] = art;
            }
        }

        return result;
    }

    private static bool IsGameManifest(JsonElement data)
    {
        var app = GetString(data, "AppName");
        if (app.Length == 0 || SkipAppSuffixes.Any(s => app.ToLowerInvariant().EndsWith(s, StringComparison.Ordinal)))
            return false;

        if (data.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array && cats.GetArrayLength() > 0)
        {
            if (!HasCategory(data, "games"))
                return false;
        }

        // Add-ons install their own manifest; only the ones Epic can start on their own are games.
        var mainApp = GetString(data, "MainGameAppName");
        if (mainApp.Length > 0 && mainApp != app && !HasCategory(data, "addons/launchable"))
            return false;

        if (data.TryGetProperty("bIsIncompleteInstall", out var partial) && partial.ValueKind == JsonValueKind.True)
            return false;

        var ns = GetString(data, "CatalogNamespace").ToLowerInvariant();
        if (SkipNamespaces.Contains(ns))
            return false;

        if (data.TryGetProperty("bIsApplication", out var isApp) && isApp.ValueKind == JsonValueKind.False)
            return false;

        if (GetString(data, "DisplayName").Length == 0 || GetString(data, "InstallLocation").Length == 0)
            return false;

        return true;
    }

    private static bool HasCategory(JsonElement data, string category)
        => data.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array
           && cats.EnumerateArray().Any(c => c.ValueKind == JsonValueKind.String && c.GetString() == category);

    public static GameInfo? ParseManifest(string path, string launcher,
        Dictionary<string, Dictionary<string, string>>? catalog = null)
        => ParseManifest(path, launcher, catalog, out _);

    private static GameInfo? ParseManifest(string path, string launcher,
        Dictionary<string, Dictionary<string, string>>? catalog, out string catalogItemId)
    {
        catalogItemId = "";
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(File.ReadAllText(path));
        }
        catch (Exception)
        {
            return null;
        }

        using (doc)
        {
            var data = doc.RootElement;
            if (data.ValueKind != JsonValueKind.Object || !IsGameManifest(data))
                return null;

            var name = GetString(data, "DisplayName").Trim();
            var app = GetString(data, "AppName").Trim();
            var install = GetString(data, "InstallLocation").Trim();
            if (name.Length == 0 || app.Length == 0)
                return null;

            var launchExe = GetString(data, "LaunchExecutable").Trim();
            var game = new GameInfo
            {
                Name = name,
                Exe = launcher,
                StartDir = install,
                LaunchOptions = $"com.epicgames.launcher://apps/{app}?action=launch&silent=true",
                Source = GameSource.Epic,
                SourceId = app,
                IconExe = launchExe.Length > 0 ? Path.GetFullPath(Path.Combine(install, launchExe)) : "",
                Tags = { "Epic" },
            };
            var catalogId = GetString(data, "CatalogItemId");
            if (catalog != null && catalog.TryGetValue(catalogId, out var art))
                foreach (var (k, v) in art)
                    game.ArtUrls[k] = v;
            catalogItemId = catalogId;
            return game;
        }
    }

    private static string GetString(JsonElement obj, string key)
        => obj.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? "" : "";

    public IReadOnlyList<GameInfo> Scan()
    {
        var mdir = ManifestsDir(_manifests);
        if (!Directory.Exists(mdir))
            return Array.Empty<GameInfo>();

        var launcher = LauncherExe(_launcher);
        var found = new List<(GameInfo Game, string CatalogId)>();
        foreach (var file in Directory.EnumerateFiles(mdir, "*.item").OrderBy(f => f, StringComparer.Ordinal))
        {
            var game = ParseManifest(file, launcher, null, out var catalogId);
            if (game != null && Directory.Exists(game.StartDir))
                found.Add((game, catalogId));
        }
        if (found.Count == 0)
            return Array.Empty<GameInfo>();

        var catalog = LoadCatalogArt(CatalogPath(), found.Select(f => f.CatalogId).ToHashSet());
        foreach (var (game, catalogId) in found)
        {
            if (catalog.TryGetValue(catalogId, out var art))
                foreach (var (k, v) in art)
                    game.ArtUrls[k] = v;
        }
        return found.Select(f => f.Game).ToList();
    }
}
