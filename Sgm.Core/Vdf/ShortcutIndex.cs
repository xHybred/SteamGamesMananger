using System.Collections.Generic;
using Sgm.Core.Models;

namespace Sgm.Core.Vdf;

/// <summary>Finds a game's shortcut, also when the shortcut has another name but starts the same thing.</summary>
public sealed class ShortcutIndex
{
    private readonly Dictionary<ShortcutKey, Dictionary<string, object>> _byKey = new();
    private readonly Dictionary<string, List<Dictionary<string, object>>> _byExe = new();

    public ShortcutIndex(Dictionary<string, object> data)
    {
        foreach (var entry in ShortcutStore.Entries(data))
            Add(entry);
    }

    public void Add(Dictionary<string, object> entry)
    {
        var key = ShortcutStore.KeyOf(entry);
        _byKey.TryAdd(key, entry);
        if (!_byExe.TryGetValue(key.Exe, out var sameExe))
            _byExe[key.Exe] = sameExe = new List<Dictionary<string, object>>();
        sameExe.Add(entry);
    }

    public Dictionary<string, object>? Find(GameInfo game)
    {
        var key = ShortcutKey.For(game);
        if (_byKey.TryGetValue(key, out var entry))
            return entry;
        return _byExe.GetValueOrDefault(key.Exe)?.Find(e => StartsSameGame(e, game));
    }

    private static bool StartsSameGame(Dictionary<string, object> entry, GameInfo game)
    {
        // Without launch options, a launcher's executable doesn't say which game it starts.
        if (game.LaunchOptions.Length == 0)
            return ShortcutKey.Create("", game.IconExe) == ShortcutKey.Create("", game.Exe);
        return ShortcutStore.HasOptions(entry, game.LaunchOptions);
    }
}
