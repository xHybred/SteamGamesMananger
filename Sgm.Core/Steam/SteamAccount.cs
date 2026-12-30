using System.Collections.Generic;
using System.IO;
using Sgm.Core.Artwork;
using Sgm.Core.Logging;
using Sgm.Core.Models;
using Sgm.Core.Vdf;

namespace Sgm.Core.Steam;

public sealed class SteamAccount
{
    private readonly ShortcutIndex _shortcuts;

    public string UserDir { get; }
    public GridIndex Grid { get; }

    private SteamAccount(string userDir, ShortcutIndex shortcuts, GridIndex grid)
    {
        UserDir = userDir;
        _shortcuts = shortcuts;
        Grid = grid;
    }

    public static SteamAccount Load(string userDir)
    {
        var data = ShortcutStore.Empty();
        try
        {
            data = ShortcutStore.Load(SteamPaths.ShortcutsPath(userDir));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppLog.Warn($"[{Path.GetFileName(userDir)}] {ex.Message}");
        }
        return new SteamAccount(userDir, new ShortcutIndex(data), GridIndex.Load(userDir));
    }

    public bool Contains(GameInfo game) => _shortcuts.Find(game) != null;

    /// <summary>The app id Steam uses for the game's shortcut, or the one a new shortcut would get.</summary>
    public uint AppId(GameInfo game)
        => _shortcuts.Find(game) is { } entry ? ShortcutStore.AppIdOf(entry) : ShortcutStore.GridAppIdFor(game);
}
