using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Sgm.Core.Models;
using Sgm.Core.Text;

namespace Sgm.Core.Scanners;

/// <summary>
/// EA App games from their uninstall records and install folders, with covers and logos
/// from the bundled title list.
/// </summary>
public static class EaScanner
{
    private const double MinSimilarity = 0.85;

    private static readonly string[] LauncherNames = { "EA app", "EA Desktop", "Origin" };

    private sealed record CatalogEntry(string Title, string Cover, string Logo);

    private static readonly Lazy<List<CatalogEntry>> Catalog = new(LoadCatalog);

    private static List<CatalogEntry> LoadCatalog()
    {
        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("ea_app_titles.json", StringComparison.OrdinalIgnoreCase));
        if (name == null)
            return new List<CatalogEntry>();

        try
        {
            using var stream = asm.GetManifestResourceStream(name)!;
            using var doc = JsonDocument.Parse(stream);
            return doc.RootElement.EnumerateArray()
                .Select(e =>
                {
                    var pack = CatalogUrl(e, "packArtImage");
                    return new CatalogEntry(
                        TitleNormalizer.Normalize(e.TryGetProperty("title", out var t) ? t.GetString() ?? "" : ""),
                        pack.Length > 0 ? pack : CatalogUrl(e, "keyArtImage"),
                        CatalogUrl(e, "logoImage"));
                })
                .Where(e => e.Title.Length > 0)
                .ToList();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return new List<CatalogEntry>();
        }
    }

    private static string CatalogUrl(JsonElement entry, string key)
    {
        if (entry.TryGetProperty(key, out var obj) && obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty("path", out var pathEl) && pathEl.ValueKind == JsonValueKind.String)
        {
            var value = pathEl.GetString() ?? "";
            return value.StartsWith("http", StringComparison.Ordinal) ? value : "";
        }
        return "";
    }

    /// <summary>Cover and logo from the title list: the exact title, or a near spelling with the same numbers.</summary>
    public static Dictionary<string, string> Art(string name)
    {
        var art = new Dictionary<string, string>();
        var want = TitleNormalizer.Normalize(name);
        if (want.Length == 0)
            return art;

        var best = Catalog.Value.FirstOrDefault(e => e.Title == want);
        if (best == null)
        {
            var numbers = NumberTokens(want);
            best = Catalog.Value
                .Where(e => Math.Abs(e.Title.Length - want.Length) <= want.Length * (1 - MinSimilarity) + 1
                            && NumberTokens(e.Title).SequenceEqual(numbers))
                .Select(e => (Entry: e, Score: Similarity(want, e.Title)))
                .Where(m => m.Score >= MinSimilarity)
                .OrderByDescending(m => m.Score)
                .Select(m => m.Entry)
                .FirstOrDefault();
        }
        if (best == null)
            return art;

        if (best.Cover.Length > 0)
            art[best.Cover.Contains("9x16", StringComparison.OrdinalIgnoreCase) ? "grids" : "squares"] = best.Cover;
        if (best.Logo.Length > 0)
            art["logos"] = best.Logo;
        return art;
    }

    /// <summary>Digits and roman numerals in a title; "Battlefield 1" and "Battlefield 4" are different games.</summary>
    private static List<string> NumberTokens(string title)
        => title.Split(' ').Where(w => w.Any(char.IsDigit) || (w.Length > 0 && w.All("ivx".Contains))).ToList();

    private static double Similarity(string a, string b)
    {
        // Simple normalized Levenshtein ratio (difflib.SequenceMatcher equivalent enough for title matching).
        if (a.Length == 0 && b.Length == 0)
            return 1.0;
        var max = Math.Max(a.Length, b.Length);
        if (max == 0)
            return 1.0;
        return 1.0 - (double)Levenshtein(a, b) / max;
    }

    private static int Levenshtein(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
            prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[b.Length];
    }

    public static bool IsEaUninstall(string uninstallString)
        => !string.IsNullOrWhiteSpace(uninstallString)
           && uninstallString.Contains("EAInstaller", StringComparison.OrdinalIgnoreCase)
           && uninstallString.Contains("Cleanup.exe", StringComparison.OrdinalIgnoreCase);

    public static List<GameInfo> Scan()
    {
        var result = new List<GameInfo>();
        if (!OperatingSystem.IsWindows())
            return result;

        var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string name, string folder, string id)
        {
            folder = folder.Trim().Trim('"').TrimEnd('\\', '/');
            if (name.Length == 0 || folder.Length == 0 || !Directory.Exists(folder)
                || MainExe.IsInSteamLibrary(folder) || !seenFolders.Add(folder))
                return;
            var exe = FindExe(folder);
            if (exe == null)
                return;

            var game = new GameInfo
            {
                Name = name,
                Exe = exe,
                StartDir = folder,
                Source = GameSource.Ea,
                SourceId = id,
                IconExe = exe,
                Tags = { "EA" },
            };
            foreach (var (kind, url) in Art(name))
                game.ArtUrls[kind] = url;
            result.Add(game);
        }

        foreach (var row in RegistryReader.Values(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                     "DisplayName", "InstallLocation", "UninstallString"))
        {
            var name = row["DisplayName"].Trim();
            if (IsEaUninstall(row["UninstallString"]) && !LauncherNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                Add(name, row["InstallLocation"], row["_key"]);
        }

        // Games whose uninstall record is missing still have an install folder here.
        foreach (var row in RegistryReader.Values(@"SOFTWARE\EA Games", "Install Dir", "DisplayName"))
        {
            var folder = row["Install Dir"].Trim().Trim('"');
            if (folder.Length > 0 && File.Exists(InstallerData(folder)))
                Add(row["DisplayName"].Trim() is { Length: > 0 } title ? title : row["_key"], folder, row["_key"]);
        }

        return result;
    }

    private static string InstallerData(string folder) => Path.Combine(folder, "__Installer", "installerdata.xml");

    /// <summary>The folder's own executable, then the one its installer data names, then its subfolders.</summary>
    private static string? FindExe(string folder)
    {
        try
        {
            if (MainExe.FindTopLevel(folder) is { } top)
                return top;
            var path = InstallerData(folder);
            if (File.Exists(path))
            {
                var exe = XDocument.Load(path).Descendants()
                    .Where(el => el.Name.LocalName == "launcher"
                                 && !el.Elements().Any(c => c.Name.LocalName == "trial" && c.Value.Trim() == "1"))
                    .Select(el => el.Elements().FirstOrDefault(c => c.Name.LocalName == "filePath")?.Value ?? "")
                    .Select(value => value[(value.LastIndexOf(']') + 1)..].Trim().TrimStart('\\', '/'))
                    .Where(relative => relative.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    .Select(relative => Path.GetFullPath(Path.Combine(folder, relative)))
                    .FirstOrDefault(File.Exists);
                if (exe != null)
                    return exe;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException)
        {
            // Search the folder instead.
        }
        return MainExe.Find(folder);
    }
}
