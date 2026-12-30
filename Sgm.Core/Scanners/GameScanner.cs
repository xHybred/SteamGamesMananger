using System.Collections.Generic;
using Sgm.Core.Logging;
using Sgm.Core.Models;

namespace Sgm.Core.Scanners;

/// <summary>Runs the enabled launcher scanners and returns de-duplicated games.</summary>
public sealed class GameScanner
{
    private readonly string? _epicManifests;
    private readonly string? _gogDb;

    public GameScanner(string? epicManifests = null, string? gogDb = null)
    {
        _epicManifests = epicManifests;
        _gogDb = gogDb;
    }

    public IReadOnlyList<GameInfo> Scan(IReadOnlyCollection<string> launchers, CancellationToken cancellationToken = default)
    {
        var wanted = new HashSet<string>(launchers.Select(l => l.Trim().ToLowerInvariant()));

        var scanners = new (string Source, Func<IReadOnlyList<GameInfo>> Run)[]
        {
            (GameSource.Epic, () => new EpicScanner(_epicManifests).Scan()),
            (GameSource.Gog, () => new GogScanner(db: _gogDb).Scan()),
            (GameSource.Xbox, () => new XboxScanner().Scan()),
            (GameSource.Ubisoft, () => UbisoftScanner.Scan()),
            (GameSource.Ea, () => EaScanner.Scan()),
            (GameSource.BattleNet, () => BattleNetScanner.Scan()),
            (GameSource.Desktop, () => new DesktopScanner().Scan()),
        };

        // Results are read back in this order, which decides which store wins a duplicate title.
        var tasks = scanners
            .Where(s => wanted.Contains(s.Source))
            .Select(s => Task.Run(() => RunOne(s.Source, s.Run), cancellationToken))
            .ToArray();
        Task.WaitAll(tasks, cancellationToken);
        var outGames = tasks.SelectMany(t => t.Result);

        var unknown = wanted.Where(l => !GameSource.Known.Contains(l)).ToList();
        if (unknown.Count > 0)
            AppLog.Warn($"Unknown launchers ignored: {string.Join(", ", unknown.OrderBy(x => x))}");

        return Scanning.DedupeTitles(outGames.Select(g => g.Normalized()));
    }

    private static IReadOnlyList<GameInfo> RunOne(string source, Func<IReadOnlyList<GameInfo>> run)
    {
        try
        {
            var found = run();
            AppLog.Info($"{source}: {found.Count} game(s)");
            return found;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"{source} scan failed: {ex.Message}");
            return Array.Empty<GameInfo>();
        }
    }
}
