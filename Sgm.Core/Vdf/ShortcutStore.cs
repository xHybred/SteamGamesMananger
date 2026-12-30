using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Sgm.Core.Artwork;
using Sgm.Core.Models;
using Sgm.Core.Scanners.Xbox;

namespace Sgm.Core.Vdf;

/// <summary>
/// Result of a merge. <paramref name="Changed"/> is false when every shortcut already had the right values.
/// </summary>
public sealed record MergeStats(int Added, int Updated, int Skipped, bool Changed);

/// <summary>Identity of a shortcut: its name plus its executable, ignoring quotes, slashes and path casing.</summary>
public readonly record struct ShortcutKey(string Name, string Exe)
{
    public static ShortcutKey For(GameInfo game) => Create(game.Name, game.Exe);

    public static ShortcutKey Create(string name, string exe)
        => new(name.Trim(), ShortcutStore.Unquoted(exe).Replace('/', '\\').ToLowerInvariant());
}

/// <summary>Safe load / merge / write for Steam's binary <c>shortcuts.vdf</c>.</summary>
public static partial class ShortcutStore
{
    [GeneratedRegex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial Regex GuidRegex();

    /// <summary>Deserialize shortcuts.vdf. Corrupt files throw; missing → empty.</summary>
    public static Dictionary<string, object> Load(string path)
    {
        if (!File.Exists(path))
            return Empty();
        var raw = File.ReadAllBytes(path);
        if (raw.Length == 0)
            return Empty();

        Dictionary<string, object> data;
        try
        {
            data = BinaryVdf.Loads(raw);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"Corrupted shortcuts.vdf at {path}: {ex.Message}", ex);
        }

        if (!data.TryGetValue("shortcuts", out var shortcutsObj) || shortcutsObj is not Dictionary<string, object>)
            throw new InvalidDataException($"Unexpected shortcuts.vdf structure at {path}: missing 'shortcuts'");

        return data;
    }

    public static byte[] Dump(Dictionary<string, object> data) => BinaryVdf.Dumps(data);

    public static Dictionary<string, object> Empty() => new() { ["shortcuts"] = new Dictionary<string, object>() };

    private static Dictionary<string, object> Shortcuts(Dictionary<string, object> data)
    {
        if (data.TryGetValue("shortcuts", out var s) && s is Dictionary<string, object> dict)
            return dict;
        var fresh = new Dictionary<string, object>();
        data["shortcuts"] = fresh;
        return fresh;
    }

    internal static string Unquoted(string value) => value.Trim().Trim('"');

    private static string Quoted(string path) => path.Length == 0 ? "" : $"\"{path}\"";

    private static string Text(Dictionary<string, object> entry, string field)
        => entry.TryGetValue(field, out var value) ? value?.ToString() ?? "" : "";

    public static IEnumerable<Dictionary<string, object>> Entries(Dictionary<string, object> data)
        => Shortcuts(data).Values.OfType<Dictionary<string, object>>();

    internal static bool HasOptions(Dictionary<string, object> entry, string options)
        => $" {Text(entry, "LaunchOptions")} ".Contains($" {options} ", StringComparison.OrdinalIgnoreCase);

    internal static ShortcutKey KeyOf(Dictionary<string, object> entry)
        => ShortcutKey.Create(Text(entry, "AppName"), Text(entry, "Exe"));

    public static uint AppIdOf(Dictionary<string, object> entry)
        => entry.TryGetValue("appid", out var value) && value is int id && id != 0
            ? unchecked((uint)id)
            : AppIdMath.Unsigned(Unquoted(Text(entry, "Exe")), Text(entry, "AppName"));

    /// <summary>Build one shortcuts.vdf entry for a game.</summary>
    public static Dictionary<string, object> ToEntry(GameInfo game, int lastPlaytime = 0)
    {
        var exe = Unquoted(game.Exe);

        var tags = new Dictionary<string, object>();
        var sourceTags = game.Tags.Count > 0 ? game.Tags : new List<string> { game.Source };
        for (var i = 0; i < sourceTags.Count; i++)
            tags[i.ToString()] = sourceTags[i];

        return new Dictionary<string, object>
        {
            ["appid"] = AppIdMath.Signed(exe, game.Name),
            ["AppName"] = game.Name,
            ["Exe"] = Quoted(exe),
            ["StartDir"] = Quoted(Unquoted(game.StartDir)),
            ["icon"] = game.Icon,
            ["ShortcutPath"] = "",
            ["LaunchOptions"] = game.LaunchOptions,
            ["IsHidden"] = 0,
            ["AllowDesktopConfig"] = 1,
            ["AllowOverlay"] = 1,
            ["OpenVR"] = 0,
            ["Devkit"] = 0,
            ["DevkitGameID"] = "",
            ["DevkitOverrideAppID"] = 0,
            ["LastPlayTime"] = lastPlaytime,
            ["tags"] = tags,
        };
    }

    public static int NextIndex(Dictionary<string, object> data)
    {
        var best = -1;
        foreach (var k in Shortcuts(data).Keys)
        {
            if (int.TryParse(k, out var i))
                best = Math.Max(best, i);
        }
        return best + 1;
    }

    /// <summary>
    /// Append or update shortcuts in memory. An update only touches the launch fields, so the
    /// app id, play time, collections, icon and other settings of the shortcut stay as they are.
    /// </summary>
    public static MergeStats MergeGames(Dictionary<string, object> data, IReadOnlyList<GameInfo> games, bool overwrite)
    {
        var updated = 0;
        var skipped = 0;
        var changed = false;
        var added = 0;
        var shortcuts = Shortcuts(data);
        var index = new ShortcutIndex(data);
        var idx = NextIndex(data);

        foreach (var g in games)
        {
            g.Normalized();
            if (index.Find(g) is { } existing)
            {
                if (overwrite)
                {
                    changed |= UpdateLaunch(existing, g, replaceOptions: true);
                    updated++;
                }
                else
                {
                    skipped++;
                }
                continue;
            }

            if (FindFormer(data, g) is { } former)
            {
                changed |= UpdateLaunch(former, g, replaceOptions: true);
                index.Add(former);
                updated++;
                continue;
            }

            if (Entries(data).FirstOrDefault(e => IsMovedGame(e, g)) is { } moved)
            {
                changed |= UpdateLaunch(moved, g, replaceOptions: false);
                index.Add(moved);
                updated++;
                continue;
            }

            var entry = ToEntry(g);
            shortcuts[idx.ToString()] = entry;
            index.Add(entry);
            idx++;
            added++;
        }

        return new MergeStats(added, updated, skipped, changed || added > 0);
    }

    private static Dictionary<string, object>? FindFormer(Dictionary<string, object> data, GameInfo game)
    {
        if (game.FormerExe.Length == 0)
            return null;
        var entries = Entries(data).Where(e => HasFileName(Unquoted(Text(e, "Exe")), game.FormerExe)).ToList();
        return entries.Find(e => Text(e, "AppName").Trim() == game.Name)
               ?? entries.Find(e => game.FormerLaunchOptions.Any(o => HasOptions(e, o)));
    }

    private static bool HasFileName(string path, string other)
        => Path.GetFileName(path).Equals(Path.GetFileName(other), StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the shortcut is this game at an install path that no longer exists.</summary>
    private static bool IsMovedGame(Dictionary<string, object> entry, GameInfo game)
    {
        if (Text(entry, "AppName").Trim() != game.Name)
            return false;
        var old = Unquoted(Text(entry, "Exe"));
        return Path.IsPathFullyQualified(old)
               && HasFileName(old, game.Exe)
               && !File.Exists(old);
    }

    private static bool UpdateLaunch(Dictionary<string, object> entry, GameInfo game, bool replaceOptions)
    {
        var changed = Set(entry, "Exe", Quoted(Unquoted(game.Exe)));
        changed |= Set(entry, "StartDir", Quoted(Unquoted(game.StartDir)));
        if (game.LaunchOptions.Length > 0 && !HasOptions(entry, game.LaunchOptions)
            && (replaceOptions || Text(entry, "LaunchOptions").Length == 0))
            changed |= Set(entry, "LaunchOptions", game.LaunchOptions);
        return changed;
    }

    private static bool Set(Dictionary<string, object> entry, string field, string value)
    {
        if (Text(entry, field) == value)
            return false;
        if (!entry.TryGetValue("appid", out var id) || id is not int and not uint || id is 0)
            entry["appid"] = unchecked((int)AppIdOf(entry));
        entry[field] = value;
        return true;
    }

    /// <summary>
    /// Set the icon of each game's shortcut, unless the user picked one.
    /// </summary>
    public static bool SetIcons(Dictionary<string, object> data, IEnumerable<(GameInfo Game, string Icon)> icons, string gridDir)
    {
        var changed = false;
        var index = new ShortcutIndex(data);
        foreach (var (game, icon) in icons)
        {
            if (index.Find(game) is not { } entry)
                continue;
            var current = Unquoted(Text(entry, "icon")).Replace('/', '\\');
            var isOurs = Path.GetDirectoryName(current)?.Equals(gridDir, StringComparison.OrdinalIgnoreCase) == true
                         && ArtKinds.Parse(Path.GetFileName(current))?.Kind == ArtKinds.Icon;
            if (isOurs || !File.Exists(current))
                changed |= Set(entry, "icon", icon);
        }
        return changed;
    }

    /// <summary>Atomic write with timestamped backup. Returns the backup path (or null if new).</summary>
    public static string? Write(string path, Dictionary<string, object> data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var backup = BackupFile(path);
        var raw = Dump(data);
        var tmp = Path.ChangeExtension(path, ".vdf.tmp");
        File.WriteAllBytes(tmp, raw);
        File.Move(tmp, path, overwrite: true);
        return backup;
    }

    public static string? BackupFile(string path)
    {
        if (!File.Exists(path))
            return null;
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var dest = $"{path}.bak-{stamp}";
        for (var n = 2; File.Exists(dest); n++)
            dest = $"{path}.bak-{stamp}-{n}";
        File.Copy(path, dest);
        return dest;
    }

    public static uint GridAppIdFor(GameInfo game)
    {
        return AppIdMath.Unsigned(Unquoted(game.Exe), game.Name);
    }

    /// <summary>True for UWP/OS junk the old Xbox scanner imported (GUID names, system families).</summary>
    public static bool IsSystemEntry(Dictionary<string, object> entry)
    {
        var name = Text(entry, "AppName").Trim();
        if (name.Length == 0 || GuidRegex().IsMatch(name))
            return true;
        return XboxRules.SystemPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal));
    }

    /// <summary>Remove system/UWP junk entries in memory. Returns the removed count.</summary>
    public static int PruneSystemEntries(Dictionary<string, object> data)
    {
        var shortcuts = Shortcuts(data);
        var doomed = shortcuts
            .Where(kv => kv.Value is Dictionary<string, object> e && IsSystemEntry(e))
            .Select(kv => kv.Key)
            .ToList();
        foreach (var k in doomed)
            shortcuts.Remove(k);
        return doomed.Count;
    }

    public static int RemoveGames(Dictionary<string, object> data, IReadOnlyList<GameInfo> games)
    {
        var shortcuts = Shortcuts(data);
        var index = new ShortcutIndex(data);
        var targets = games.Select(g => index.Find(g.Normalized())).OfType<Dictionary<string, object>>().ToHashSet();
        var keys = games.Select(ShortcutKey.For).ToHashSet();
        var doomed = shortcuts
            .Where(kv => kv.Value is Dictionary<string, object> e && (targets.Contains(e) || keys.Contains(KeyOf(e))))
            .Select(kv => kv.Key)
            .ToList();
        foreach (var k in doomed)
            shortcuts.Remove(k);
        return doomed.Count;
    }
}
