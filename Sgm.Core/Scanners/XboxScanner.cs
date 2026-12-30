using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Xml.Linq;
using Microsoft.Win32;
using Sgm.Core.Models;
using Sgm.Core.Scanners.Xbox;

namespace Sgm.Core.Scanners;

/// <summary>
/// Installed Xbox / Game Pass packages, started through explorer.exe with
/// shell:AppsFolder\&lt;Family&gt;!&lt;AppId&gt;. Only packages with a MicrosoftGame.config
/// count as games, which leaves ordinary Microsoft Store apps out.
/// </summary>
public sealed class XboxScanner : IScanner
{
    private const string Explorer = @"C:\Windows\explorer.exe";

    private const string PackageRepository =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    public string Name => GameSource.Xbox;

    private sealed record Package(string Name, string Family, string FullName, string Folder);

    [SupportedOSPlatform("windows")]
    private static List<Package> InstalledPackages()
    {
        var result = new List<Package>();
        using var repository = Registry.CurrentUser.OpenSubKey(PackageRepository);
        if (repository == null)
            return result;

        foreach (var fullName in repository.GetSubKeyNames())
        {
            // name_version_architecture_resourceId_publisherId
            var parts = fullName.Split('_');
            if (parts.Length != 5 || parts[3].Length > 0)
                continue;
            try
            {
                using var key = repository.OpenSubKey(fullName);
                if (key?.GetValue("PackageRootFolder") is string { Length: > 0 } folder)
                    result.Add(new Package(parts[0], $"{parts[0]}_{parts[4]}", fullName, folder));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
            }
        }
        return result;
    }

    /// <summary>Everything the scanner needs from one <c>AppxManifest.xml</c>.</summary>
    public sealed record XboxManifest(
        List<string> AppIds,
        string DisplayName,
        Dictionary<string, string> Art);

    public static XboxManifest ReadManifest(string install)
    {
        var empty = new XboxManifest(new List<string>(), "", new Dictionary<string, string>());
        XDocument doc;
        try
        {
            doc = XDocument.Load(Path.Combine(install, "AppxManifest.xml"));
        }
        catch
        {
            return empty;
        }

        var appIds = new List<string>();
        var art = new Dictionary<string, string>();
        var display = "";

        foreach (var app in doc.Descendants().Where(el => el.Name.LocalName == "Application"))
        {
            var id = app.Attribute("Id")?.Value.Trim() ?? "";
            var visual = app.Descendants().FirstOrDefault(el => el.Name.LocalName == "VisualElements");
            var hidden = visual?.Attribute("AppListEntry")?.Value.Trim().Equals("none", StringComparison.OrdinalIgnoreCase) == true;
            if (hidden)
                continue;
            if (id.Length > 0 && !appIds.Contains(id))
                appIds.Add(id);

            if (visual != null)
            {
                if (display.Length == 0)
                    display = GamingRoot.CleanDisplayName(visual.Attribute("DisplayName")?.Value);
                if (art.Count == 0)
                    art = ManifestVisualArt(install, visual);
            }
        }

        if (display.Length == 0)
        {
            display = GamingRoot.CleanDisplayName(doc.Descendants()
                .FirstOrDefault(el => el.Name.LocalName == "DisplayName" && el.Parent?.Name.LocalName == "Properties")?.Value);
        }

        return new XboxManifest(appIds, display, art);
    }

    private static Dictionary<string, string> ManifestVisualArt(string install, XElement visual)
    {
        var art = new Dictionary<string, string>();

        var square = "";
        foreach (var key in new[] { "Square480x480Logo", "Square310x310Logo", "Square150x150Logo", "StoreLogo" })
        {
            square = ResolveAsset(install, visual.Attribute(key)?.Value);
            if (square.Length > 0)
                break;
        }
        if (square.Length > 0)
            art["squares"] = square;

        var splash = ResolveAsset(install, visual.Attribute("SplashScreenImage")?.Value
            ?? visual.Elements().FirstOrDefault(el => el.Name.LocalName == "SplashScreen")?.Attribute("Image")?.Value);
        if (splash.Length > 0)
        {
            art["grids"] = splash;
            art["heroes"] = splash;
        }

        return art;
    }

    /// <summary>Resolve a manifest asset path, preferring the exact file then the highest scale variant.</summary>
    private static string ResolveAsset(string install, string? relative)
    {
        var rel = relative?.Trim() ?? "";
        if (rel.Length == 0)
            return "";
        var exact = Path.GetFullPath(Path.Combine(install, rel));
        if (File.Exists(exact))
            return exact;

        var dir = Path.GetDirectoryName(exact);
        if (dir == null || !Directory.Exists(dir))
            return "";
        var stem = Path.GetFileNameWithoutExtension(exact);
        var ext = Path.GetExtension(exact);
        try
        {
            // High-contrast variants look like "Logo.scale-200_contrast-black.png".
            return Directory.EnumerateFiles(dir, $"{stem}.scale-*{ext}")
                .Select(file => (File: file, Scale: Path.GetFileNameWithoutExtension(file)[(stem.Length + ".scale-".Length)..]))
                .OrderByDescending(v => int.TryParse(v.Scale, out var scale) ? scale : 0)
                .Select(v => v.File)
                .FirstOrDefault() ?? "";
        }
        catch
        {
            return "";
        }
    }

    public IReadOnlyList<GameInfo> Scan()
    {
        if (!OperatingSystem.IsWindows())
            return Array.Empty<GameInfo>();
        if (Environment.GetEnvironmentVariable("SGM_SKIP_XBOX") == "1")
            return Array.Empty<GameInfo>();

        var result = new List<GameInfo>();
        var packageNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var package in InstalledPackages())
        {
            if (XboxRules.ShouldSkip(package.Family, package.Name))
                continue;
            var configPath = Path.Combine(package.Folder, GamingRoot.ConfigFile);
            if (!File.Exists(configPath) || GamingRoot.ReadConfig(configPath) is not { } config)
                continue;

            var manifest = ReadManifest(package.Folder);
            if (manifest.AppIds.Count == 0 || !packageNames.Add(package.Name))
                continue;

            var display = new[] { manifest.DisplayName, config.DisplayName, XboxRules.FriendlyName(package.Name) }
                .First(name => name.Length > 0);
            foreach (var appId in manifest.AppIds)
            {
                var game = new GameInfo
                {
                    Name = manifest.AppIds.Count > 1 ? $"{display} ({appId})" : display,
                    Exe = Explorer,
                    StartDir = @"C:\Windows",
                    LaunchOptions = $@"shell:AppsFolder\{package.Family}!{appId}",
                    Source = GameSource.Xbox,
                    SourceId = package.FullName,
                    IconExe = config.Exe,
                    StoreId = config.StoreId.Length > 0 ? config.StoreId : package.Family,
                    Tags = { "Xbox", "UWP" },
                };
                foreach (var (kind, path) in config.Art.Count > 0 ? config.Art : manifest.Art)
                    game.ArtUrls[kind] = path;
                result.Add(game);
            }
        }

        var seen = result.Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        result.AddRange(GamingRoot.ScanGamingRoots(packageNames).Where(game => seen.Add(game.Name)));
        return result;
    }
}
