using System.IO;

namespace Sgm.Core.Scanners;

public static class MainExe
{
    private static readonly string[] ExcludedTokens =
    {
        "setup", "unins", "crash", "redist", "helper", "cleanup", "bootstrap", "updater",
        "launcher", "anticheat", "installer", "touchup", "activation",
    };

    private static readonly string[] ExcludedFolders =
    {
        "__installer", "_commonredist", "redist", "redistributables", "support", "easyanticheat",
        "battleye", "directx", "vcredist", "dotnet", "tools",
    };

    private static readonly EnumerationOptions Deep = new()
    {
        RecurseSubdirectories = true,
        MaxRecursionDepth = 4,
        IgnoreInaccessible = true,
    };

    /// <summary>
    /// Largest plausible game executable directly inside the folder, or in its
    /// subfolders when the top level has none.
    /// </summary>
    public static string? Find(string folder)
    {
        if (folder.Length == 0 || !Directory.Exists(folder))
            return null;
        try
        {
            var root = new DirectoryInfo(folder);
            return FindTopLevel(folder)
                   ?? Largest(root.EnumerateFiles("*.exe", Deep).Where(f => !InExcludedFolder(folder, f)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Largest plausible game executable directly inside the folder.</summary>
    public static string? FindTopLevel(string folder)
        => Largest(new DirectoryInfo(folder).EnumerateFiles("*.exe"));

    private static string? Largest(IEnumerable<FileInfo> files)
        => files.Where(f => !IsExcluded(f.Name)).MaxBy(f => f.Length)?.FullName;

    private static bool InExcludedFolder(string root, FileInfo file)
        => Path.GetRelativePath(root, file.DirectoryName!)
            .Split(Path.DirectorySeparatorChar)
            .Any(part => ExcludedFolders.Contains(part.ToLowerInvariant()));

    public static bool IsExcluded(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        return ExcludedTokens.Any(t => stem.Contains(t))
               || stem.EndsWith("_be", StringComparison.Ordinal)
               || stem.StartsWith("eac", StringComparison.Ordinal)
               || stem.EndsWith("_eac", StringComparison.Ordinal);
    }

    /// <summary>True for folders that belong to a Steam library, whose games Steam already lists.</summary>
    public static bool IsInSteamLibrary(string folder)
        => folder.Replace('/', '\\').Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase);
}
