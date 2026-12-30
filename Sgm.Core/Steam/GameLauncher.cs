using System.IO;
using Sgm.Core.Configuration;
using Sgm.Core.Logging;
using Sgm.Core.Models;

namespace Sgm.Core.Steam;

/// <summary>
/// Lives in the user's profile, so shortcuts keep working when this app moves.
/// </summary>
public static class GameLauncher
{
    private const string FileName = "SgmLaunch.exe";

    public static string ExePath => Path.Combine(AppPaths.LocalDataDir(), FileName);

    public static void InstallFor(IEnumerable<GameInfo> games)
    {
        if (games.Any(g => g.Exe.Equals(ExePath, StringComparison.OrdinalIgnoreCase)))
            Install(ExePath);
    }

    public static void Update()
    {
        try
        {
            if (File.Exists(ExePath))
                Install(ExePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error($"Couldn't update {FileName}: {ex.Message}");
        }
    }

    internal static void Install(string path)
    {
        using var source = typeof(GameLauncher).Assembly.GetManifestResourceStream(FileName)
            ?? throw new InvalidOperationException($"{FileName} is missing.");
        using var buffer = new MemoryStream();
        source.CopyTo(buffer);
        var bytes = buffer.ToArray();
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            File.WriteAllBytes(path, bytes);
    }
}
