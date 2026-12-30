using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using Sgm.Core.Logging;
using Sgm.Core.Models;
using Sgm.Core.Steam;
using Sgm.Core.Utilities;
using Sgm.Core.Vdf;

namespace Sgm.Core.Artwork;

public sealed record ArtworkResult(int Ok, int Fail);

/// <summary>
/// Fills in missing artwork: SteamGridDB (keyed) first, then the stores. Each image is
/// downloaded once and copied to every account, then the shortcut icons are set.
/// </summary>
public static class ArtworkService
{
    private const int ParallelGames = 4;

    /// <param name="overrides">SteamGridDB ids picked by the user, keyed by game name. These replace existing artwork.</param>
    public static ArtworkResult Fill(
        SteamGridDbClient? client,
        IReadOnlyList<GameInfo> games,
        IReadOnlyList<string> userDirs,
        IReadOnlyDictionary<string, int>? overrides = null,
        bool refresh = false,
        bool force = false)
    {
        var accounts = userDirs.Select(SteamAccount.Load).ToList();
        foreach (var account in accounts)
            Directory.CreateDirectory(SteamPaths.GridDir(account.UserDir));

        var icons = accounts.ToDictionary(a => a, _ => new ConcurrentBag<(GameInfo, string)>());
        var ok = 0;
        Parallel.ForEach(games, new ParallelOptions { MaxDegreeOfParallelism = ParallelGames }, game =>
        {
            int? picked = overrides != null && overrides.TryGetValue(game.Name, out var id) ? id : null;
            try
            {
                var filled = FillGame(client, game, accounts, picked, refresh);
                foreach (var (account, files) in filled)
                    if (files.TryGetValue(ArtKinds.Icon, out var icon))
                        icons[account].Add((game, icon));
                if (filled.Any(f => f.Files.Count > 0))
                    Interlocked.Increment(ref ok);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"{game.Name}: {ex.Message}");
            }
        });

        // Downloads can take minutes, long enough for Steam to be started again.
        if (!force && SteamProcessGuard.IsSteamRunning())
            AppLog.Warn("Steam is running, so shortcut icons weren't set.");
        else
            foreach (var (account, found) in icons)
                WriteIcons(account.UserDir, found);
        return new ArtworkResult(ok, games.Count - ok);
    }

    private static List<(SteamAccount Account, Dictionary<string, string> Files)> FillGame(
        SteamGridDbClient? client, GameInfo game, List<SteamAccount> accounts, int? picked, bool refresh)
    {
        var result = new List<(SteamAccount Account, Dictionary<string, string> Files)>();
        var existing = new Dictionary<string, string>();
        foreach (var account in accounts)
        {
            var files = new Dictionary<string, string>();
            foreach (var kind in ArtKinds.All)
            {
                if (account.Grid.File(account.AppId(game), kind) is not { } file)
                    continue;
                files[kind] = file;
                existing.TryAdd(kind, file);
            }
            result.Add((account, files));
        }

        var missing = ArtKinds.All.Except(existing.Keys).ToHashSet();
        var fetched = new Dictionary<string, byte[]>();
        if (client != null && (picked != null || refresh || missing.Count > 0))
            fetched = SteamGridDbArtwork.Fetch(client, game.Name, picked != null || refresh ? ArtKinds.All.ToHashSet() : missing, picked);
        var remaining = (refresh ? ArtKinds.All.ToHashSet() : missing).Except(fetched.Keys).ToHashSet();
        if (remaining.Count > 0)
            foreach (var (kind, bytes) in AutoArtwork.Fetch(game, remaining))
                fetched[kind] = bytes;

        foreach (var (kind, source) in existing.Where(e => !fetched.ContainsKey(e.Key)))
        {
            foreach (var (account, files) in result.Where(r => !r.Files.ContainsKey(kind)))
            {
                var dest = Path.ChangeExtension(PathFor(account, game, kind), Path.GetExtension(source));
                File.Copy(source, dest, overwrite: true);
                files[kind] = dest;
            }
        }
        foreach (var (kind, bytes) in fetched)
            foreach (var (account, files) in result)
                files[kind] = Save(PathFor(account, game, kind), bytes, files.GetValueOrDefault(kind));
        return result;
    }

    private static string PathFor(SteamAccount account, GameInfo game, string kind)
        => Path.Combine(SteamPaths.GridDir(account.UserDir), ArtKinds.FileName(kind, account.AppId(game)));

    private static string Save(string dest, byte[] bytes, string? previous)
    {
        var tmp = dest + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, dest, overwrite: true);
        // Steam would keep showing a .png left beside the new .jpg.
        if (previous != null && !previous.Equals(dest, StringComparison.OrdinalIgnoreCase))
            File.Delete(previous);
        return dest;
    }

    private static void WriteIcons(string userDir, IReadOnlyCollection<(GameInfo, string)> icons)
    {
        if (icons.Count == 0)
            return;
        var path = SteamPaths.ShortcutsPath(userDir);
        try
        {
            var data = ShortcutStore.Load(path);
            if (ShortcutStore.SetIcons(data, icons, SteamPaths.GridDir(userDir)))
                ShortcutStore.Write(path, data);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppLog.Warn($"[{Path.GetFileName(userDir)}] couldn't set shortcut icons: {ex.Message}");
        }
    }
}
