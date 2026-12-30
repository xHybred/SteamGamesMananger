using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml.Linq;
using Sgm.Core.Models;

namespace Sgm.Core.Scanners;

/// <summary>
/// Xbox / Game Pass (GDK) titles installed into a drive's ".GamingRoot" folders,
/// each described by <c>Content\MicrosoftGame.config</c>.
/// </summary>
public static class GamingRoot
{
    public const string ConfigFile = "MicrosoftGame.config";

    public static bool TestOverrideEnabled
        => Environment.GetEnvironmentVariable("SGM_TEST_GAMING_ROOT") != null;

    /// <summary>For test injection; production walks every drive for a .GamingRoot marker.</summary>
    public static Func<IReadOnlyList<string>> TargetProvider { get; set; } = DefaultTargets;

    /// <summary>One game's MicrosoftGame.config. <see cref="Exe"/> is empty when the file is missing.</summary>
    public sealed record GameConfig(string Identity, string StoreId, string DisplayName, string Exe,
        Dictionary<string, string> Art);

    private static List<string> DefaultTargets()
    {
        var targets = new List<string>();
        if (!OperatingSystem.IsWindows())
            return targets;

        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
                continue;
            try
            {
                var marker = Path.Combine(drive.Name, ".GamingRoot");
                if (File.Exists(marker))
                    targets.AddRange(ParseMarker(File.ReadAllBytes(marker))
                        .Select(relative => Path.Combine(drive.Name, relative))
                        .Where(Directory.Exists));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }
        }

        return targets;
    }

    /// <summary>Folder names in a .GamingRoot file: "RGBX", a folder count, then null-terminated UTF-16 paths.</summary>
    public static List<string> ParseMarker(byte[] data)
    {
        if (data.Length < 10 || !data.AsSpan(0, 4).SequenceEqual("RGBX"u8))
            return new List<string>();
        return Encoding.Unicode.GetString(data, 8, (data.Length - 8) & ~1)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.TrimStart('\\', '/'))
            .Where(p => p.Length > 0)
            .ToList();
    }

    public static GameConfig? ReadConfig(string configPath)
    {
        XElement? root;
        try
        {
            root = XDocument.Load(configPath).Root;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return null;
        }
        if (root == null || root.Name.LocalName != "Game")
            return null;

        XElement? First(string name) => root.Descendants().FirstOrDefault(el => el.Name.LocalName == name);

        var baseDir = Path.GetDirectoryName(configPath)!;
        var shell = First("ShellVisuals");
        var exeName = root.Descendants()
            .Where(el => el.Name.LocalName == "Executable")
            .Where(el => el.Attribute("TargetDeviceFamily")?.Value is not { } family || family.Contains("PC", StringComparison.OrdinalIgnoreCase))
            .Where(el => el.Attribute("IsDevOnly")?.Value.Equals("true", StringComparison.OrdinalIgnoreCase) != true)
            .Select(el => el.Attribute("Name")?.Value.Trim() ?? "")
            .FirstOrDefault(name => name.Length > 0) ?? "";
        var exe = exeName.Length > 0 ? Path.GetFullPath(Path.Combine(baseDir, exeName)) : "";

        return new GameConfig(
            First("Identity")?.Attribute("Name")?.Value.Trim() ?? "",
            First("StoreId")?.Value.Trim() ?? "",
            CleanDisplayName(shell?.Attribute("DefaultDisplayName")?.Value),
            exe.Length > 0 && File.Exists(exe) ? exe : "",
            shell == null ? new Dictionary<string, string>() : ShellArt(baseDir, shell));
    }

    /// <summary>The name, or empty for "ms-resource:" references, which need the package's string table.</summary>
    public static string CleanDisplayName(string? value)
    {
        var trimmed = value?.Trim() ?? "";
        return trimmed.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ? "" : trimmed;
    }

    private static Dictionary<string, string> ShellArt(string baseDir, XElement shell)
    {
        string Existing(string key)
        {
            var rel = shell.Attribute(key)?.Value.Trim() ?? "";
            var full = rel.Length > 0 ? Path.GetFullPath(Path.Combine(baseDir, rel)) : "";
            return full.Length > 0 && File.Exists(full) ? full : "";
        }

        var square = Existing("Square480x480Logo");
        if (square.Length == 0)
            square = Existing("Square150x150Logo");
        var splash = Existing("SplashScreenImage");

        var art = new Dictionary<string, string>();
        if (square.Length > 0)
            art["squares"] = square;
        else if (splash.Length > 0)
            art["grids"] = splash;
        if (splash.Length > 0)
            art["heroes"] = splash;
        return art;
    }

    private static string NameOrFolder(GameConfig config, string configPath)
        => config.DisplayName.Length > 0
            ? config.DisplayName
            : Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(configPath)!)!);

    private static IEnumerable<(string Path, GameConfig Config)> Configs()
    {
        if (!OperatingSystem.IsWindows() && !TestOverrideEnabled)
            yield break;

        foreach (var root in TargetProvider())
        {
            string[] folders;
            try
            {
                folders = Directory.GetDirectories(root);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var folder in folders)
            {
                var path = Path.Combine(folder, "Content", ConfigFile);
                if (File.Exists(path) && ReadConfig(path) is { } config)
                    yield return (path, config);
            }
        }
    }

    /// <summary>Unpackaged GDK games; identities in <paramref name="skipNames"/> are left out.</summary>
    public static List<GameInfo> ScanGamingRoots(IReadOnlySet<string>? skipNames = null)
    {
        var skip = new HashSet<string>(skipNames ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);
        var result = new List<GameInfo>();
        foreach (var (path, config) in Configs())
        {
            if (config.Exe.Length == 0 || skip.Contains(config.Identity))
                continue;
            result.Add(new GameInfo
            {
                Name = NameOrFolder(config, path),
                Exe = config.Exe,
                StartDir = Path.GetDirectoryName(path)!,
                Source = GameSource.Xbox,
                SourceId = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!),
                IconExe = config.Exe,
                StoreId = config.StoreId,
                Tags = { "Xbox", "Game Pass" },
                ArtUrls = config.Art,
            });
        }
        return result;
    }
}
