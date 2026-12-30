using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sgm.App.Services;
using Sgm.App.Views;
using Sgm.Core.Artwork;
using Sgm.Core.Logging;
using Sgm.Core.Models;
using Sgm.Core.Scanners;
using Sgm.Core.Services;
using Sgm.Core.Steam;
using Sgm.Core.Text;

namespace Sgm.App.ViewModels;

/// <summary>The game library: scanning, filtering, status, and add/artwork actions.</summary>
public sealed partial class LibraryViewModel : ObservableObject
{
    private readonly MainViewModel _shell;
    private readonly DialogService _dialogs = new();

    private readonly List<GameItemViewModel> _all = new();
    private readonly Dictionary<GameKey, (int Id, string Name)> _overrides = new();
    private readonly Dictionary<GameKey, string> _artStatus = new();
    private readonly Dictionary<string, int> _sourceCounts = new();
    private readonly HashSet<GameKey> _hidden = new();
    private HashSet<GameKey> _steamState = new();
    private HashSet<string> _steamTitles = new();
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _coverCts;

    public ObservableCollection<GameItemViewModel> Games { get; } = new();
    public ObservableCollection<GameRowViewModel> GameRows { get; } = new();
    public ObservableCollection<LauncherChipViewModel> Chips { get; } = new();

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _isListView = true;
    [ObservableProperty] private bool _isGridView;
    [ObservableProperty] private bool _isCompactView = true;
    [ObservableProperty] private bool _isNormalView;
    [ObservableProperty] private bool _isLargeView;
    [ObservableProperty] private double _rowHeight;
    [ObservableProperty] private double _rowThumbWidth;
    [ObservableProperty] private double _rowFontSize;
    [ObservableProperty] private double _tileWidth;
    [ObservableProperty] private double _tileHeight;
    [ObservableProperty] private string _activityText = "Looking for games\u2026";
    [ObservableProperty] private bool _showAll = true;
    [ObservableProperty] private bool _showNew;
    [ObservableProperty] private bool _showInSteam;
    [ObservableProperty] private int _allCount;
    [ObservableProperty] private int _inSteamCount;
    [ObservableProperty] private string _emptyHint = "";
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private bool _steamRunning;
    [ObservableProperty] private string _steamStatusText = "";
    [ObservableProperty] private int _newCount;
    [ObservableProperty] private int _addableCount;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isInitializing;

    private double _gridWidth = 860;
    private int _gridColumns = 4;

    public string AddAllText => AddableCount > 0 ? $"Add all ({AddableCount})" : "Add all";

    /// <summary>True while a scan or the initial library load is running.</summary>
    public bool ShowBusy => IsBusy || IsInitializing;

    /// <summary>The empty-state card should stay hidden behind the initial progress ring.</summary>
    public bool ShowEmptyState => IsEmpty && !ShowBusy;

    public LibraryViewModel(MainViewModel shell)
    {
        _shell = shell;

        foreach (var source in GameSource.Order)
        {
            var source1 = source;
            Chips.Add(new LauncherChipViewModel(
                source,
                GameSource.Label(source),
                _shell.Settings.Sources.TryGetValue(source, out var on) && on,
                () => OnChipChanged(source1)));
        }

        foreach (var entry in _shell.Settings.Hidden)
        {
            if (entry.Length != 3)
                continue;
            // Games hidden before SgmLaunch.exe existed were saved with the Battle.net client's path.
            var exe = entry[0] == GameSource.BattleNet ? GameLauncher.ExePath : entry[2];
            _hidden.Add(new GameKey(entry[0], entry[1], exe));
        }

        IsListView = _shell.Settings.View != "grid";
        IsGridView = !IsListView;
        IsCompactView = _shell.Settings.Density == "compact";
        IsNormalView = _shell.Settings.Density == "normal";
        IsLargeView = _shell.Settings.Density == "large";
        if (!IsCompactView && !IsNormalView && !IsLargeView)
            IsCompactView = true;
        ApplyDensity();
    }

    /// <summary>The shell view model, for header status/flash bindings.</summary>
    public MainViewModel Shell => _shell;

    private void ApplyDensity()
    {
        var density = _shell.Settings.Density;
        (RowHeight, RowFontSize) = density == "large" ? (84, 15) : density == "normal" ? (62, 14) : (46, 13);
        RowThumbWidth = Math.Round((RowHeight - 8) * 2 / 3);
        LayOutGrid();
    }

    public void SetGridWidth(double width)
    {
        _gridWidth = width;
        LayOutGrid();
    }

    private void LayOutGrid()
    {
        const double gap = 18;
        var smallest = _shell.Settings.Density switch { "large" => 216.0, "normal" => 164, _ => 128 };
        _gridColumns = Math.Max(1, (int)((_gridWidth + gap) / (smallest + gap)));
        TileWidth = Math.Floor((_gridWidth + gap) / _gridColumns - gap);
        TileHeight = Math.Round(TileWidth * 1.5);
        RebuildRows();
    }

    /// <summary>Re-chunk the grid into rows of <see cref="_gridColumns"/> items without rebuilding untouched rows.</summary>
    private void RebuildRows()
    {
        var columns = _gridColumns;
        var rowCount = (Games.Count + columns - 1) / columns;

        while (GameRows.Count > rowCount)
            GameRows.RemoveAt(GameRows.Count - 1);
        while (GameRows.Count < rowCount)
            GameRows.Add(new GameRowViewModel(Array.Empty<GameItemViewModel>()));

        for (var r = 0; r < rowCount; r++)
        {
            var items = Games.Skip(r * columns).Take(columns).ToList();
            if (!GameRows[r].Items.SequenceEqual(items))
                GameRows[r].Items = items;
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        ApplyFilter();
        ClearSearchCommand.NotifyCanExecuteChanged();
    }

    // WPF checks the new radio button before it unchecks the old one, so only the last change has the right state.
    partial void OnShowAllChanged(bool value) => ApplyFilter();

    partial void OnShowNewChanged(bool value) => ApplyFilter();

    partial void OnShowInSteamChanged(bool value) => ApplyFilter();

    partial void OnAddableCountChanged(int value) => OnPropertyChanged(nameof(AddAllText));

    partial void OnIsBusyChanged(bool value) => NotifyBusyState();

    partial void OnIsInitializingChanged(bool value) => NotifyBusyState();

    partial void OnIsEmptyChanged(bool value) => OnPropertyChanged(nameof(ShowEmptyState));

    private void NotifyBusyState()
    {
        OnPropertyChanged(nameof(ShowBusy));
        OnPropertyChanged(nameof(ShowEmptyState));
    }

    private void OnChipChanged(string source)
    {
        var chip = Chips.First(c => c.Source == source);
        _shell.Settings.Sources[source] = chip.IsOn;
        _shell.SaveSettings();
        ApplyFilter();
    }

    partial void OnIsListViewChanged(bool value) => SaveView(value, "list");

    partial void OnIsGridViewChanged(bool value) => SaveView(value, "grid");

    private void SaveView(bool selected, string view)
    {
        if (!selected || _shell.Settings.View == view)
            return;
        _shell.Settings.View = view;
        _shell.SaveSettings();
    }

    partial void OnIsCompactViewChanged(bool value) => SaveDensity(value, "compact");

    partial void OnIsNormalViewChanged(bool value) => SaveDensity(value, "normal");

    partial void OnIsLargeViewChanged(bool value) => SaveDensity(value, "large");

    private void SaveDensity(bool selected, string density)
    {
        if (!selected || _shell.Settings.Density == density)
            return;
        _shell.Settings.Density = density;
        _shell.SaveSettings();
        ApplyDensity();
    }

    // ------------------------------------------------------------------ scanning

    public async Task ScanAsync()
    {
        if (IsBusy)
            return;

        ActivityText = "Looking for games\u2026";
        IsBusy = IsScanning = true;
        _scanCts = new CancellationTokenSource();
        var token = _scanCts.Token;
        try
        {
            var scanner = new GameScanner();
            var games = await Task.Run(() => scanner.Scan(GameSource.Order, token), token);

            var covers = _all.Where(g => g.CoverImage != null).ToDictionary(g => g.Key, g => g.CoverImage);
            _all.Clear();
            foreach (var game in games)
            {
                var item = new GameItemViewModel(game);
                item.CoverImage = covers.GetValueOrDefault(item.Key);
                _all.Add(item);
            }

            _sourceCounts.Clear();
            foreach (var game in _all)
                _sourceCounts[game.Source] = _sourceCounts.GetValueOrDefault(game.Source) + 1;

            await RefreshStatesAsync();
            ApplyFilter();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            AppLog.Error($"Scan failed: {ex}");
        }
        finally
        {
            IsBusy = IsScanning = false;
            _scanCts?.Dispose();
            _scanCts = null;
        }

        _ = LoadCoversAsync(_all.Where(g => g.CoverImage == null).ToList());
    }

    [RelayCommand]
    private void CancelScan() => _scanCts?.Cancel();

    /// <summary>Re-apply the current filters (used after external status changes).</summary>
    public void ApplyFilterPublic() => ApplyFilter();

    /// <summary>Forget all hidden games (Settings → Unhide All).</summary>
    public void ClearHidden()
    {
        _hidden.Clear();
        _shell.Settings.Hidden.Clear();
        ApplyFilter();
    }

    /// <summary>Recompute in-Steam / owned / artwork status for every game.</summary>
    public async Task RefreshStatesAsync()
    {
        var steamDir = _shell.SteamDir;
        var accountDirs = _shell.CheckedAccountDirs();
        if (accountDirs.Count == 0)
            AppLog.Warn("No accounts checked \u2014 'In Steam' status will be empty.");

        var games = _all.ToList();
        var (state, titles, artStatus) = await Task.Run(() =>
        {
            var accounts = accountDirs.Select(SteamAccount.Load).ToList();
            var inSteam = new HashSet<GameKey>();
            var art = new Dictionary<GameKey, string>();
            foreach (var game in games)
            {
                if (accounts.Any(a => a.Contains(game.Game)))
                    inSteam.Add(game.Key);

                var kinds = accounts.Select(a => a.Grid.Kinds(a.AppId(game.Game))).FirstOrDefault(k => k.Count > 0);
                if (kinds != null)
                    art[game.Key] = PrettyArt(kinds);
            }

            var owned = SteamLibrary.InstalledTitles(steamDir);
            return (inSteam, owned, art);
        });

        _steamState = state;
        _steamTitles = titles;
        _artStatus.Clear();
        foreach (var (key, value) in artStatus)
            _artStatus[key] = value;

        foreach (var game in _all)
        {
            game.InSteam = _steamState.Contains(game.Key);
            game.OwnedOnSteam = _steamTitles.Contains(TitleNormalizer.Normalize(game.Name));
            game.ArtStatus = _artStatus.TryGetValue(game.Key, out var s) ? s : "";
        }
    }

    private static string PrettyArt(IReadOnlyList<string> kinds)
    {
        string Pretty(string kind) => kind switch
        {
            ArtKinds.Cover => "Cover",
            ArtKinds.Wide => "Wide cover",
            ArtKinds.Hero => "Banner",
            ArtKinds.Logo => "Logo",
            ArtKinds.Icon => "Icon",
            _ => kind,
        };
        return string.Join(", ", kinds.Select(Pretty));
    }

    private async Task LoadCoversAsync(IReadOnlyList<GameItemViewModel> games)
    {
        _coverCts?.Cancel();
        var cts = _coverCts = new CancellationTokenSource();
        var accountDirs = _shell.AllAccountDirs();
        try
        {
            var accounts = await Task.Run(() => accountDirs.Select(SteamAccount.Load).ToList(), cts.Token);
            using var slots = new SemaphoreSlim(6);
            await Task.WhenAll(games.Select(async game =>
            {
                await slots.WaitAsync(cts.Token);
                try
                {
                    var image = await Task.Run(() => GameItemViewModel.LoadImage(ThumbnailService.Resolve(game.Game, accounts)), cts.Token);
                    if (image != null && !cts.IsCancellationRequested)
                        game.CoverImage = image;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    AppLog.Warn($"Cover failed for {game.Name}: {ex.Message}");
                }
                finally
                {
                    slots.Release();
                }
            }));
            AppLog.Info($"Cover pass: {_all.Count(g => g.CoverImage != null)}/{_all.Count} cover(s) resolved.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLog.Error($"Cover pass failed: {ex}");
        }
    }

    // ------------------------------------------------------------------ filtering

    private void ApplyFilter()
    {
        var needle = SearchText.Trim().ToLowerInvariant();
        var sources = Chips.ToDictionary(c => c.Source, c => c.IsOn);

        var visible = new List<GameItemViewModel>();
        var newCount = 0;
        var inSteamCount = 0;
        foreach (var game in _all)
        {
            if (!sources.GetValueOrDefault(game.Source, false))
                continue;
            if (_hidden.Contains(game.Key))
                continue;
            if (needle.Length > 0 && !game.Name.ToLowerInvariant().Contains(needle))
                continue;
            if (game.InSteam)
                inSteamCount++;
            else
                newCount++;
            if (ShowAll || ShowNew == !game.InSteam)
                visible.Add(game);
        }

        // Merge every enabled storefront into one alphabetical library.
        visible.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

        Synchronize(Games, visible);

        NewCount = newCount;
        AddableCount = Games.Count(g => !g.InSteam);
        InSteamCount = inSteamCount;
        AllCount = newCount + inSteamCount;
        EmptyHint = needle.Length > 0 ? $"Nothing matches \u201C{SearchText.Trim()}\u201D."
            : ShowNew && inSteamCount > 0 ? "Every game found is already in Steam."
            : ShowInSteam && newCount > 0 ? "None of these games are in Steam yet."
            : "Turn on more launchers on the left, or scan again after installing a game.";
        IsEmpty = Games.Count == 0;
        AddAllNewCommand.NotifyCanExecuteChanged();

        RebuildRows();

        foreach (var chip in Chips)
            chip.Count = _sourceCounts.GetValueOrDefault(chip.Source, 0);
    }

    /// <summary>
    /// Mirror <paramref name="desired"/> into <paramref name="target"/> with minimal collection
    /// notifications, so a state refresh does not clear and rebuild every visible row.
    /// </summary>
    private static void Synchronize(ObservableCollection<GameItemViewModel> target, IReadOnlyList<GameItemViewModel> desired)
    {
        var wanted = new HashSet<GameItemViewModel>(desired);

        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(target[i]))
                target.RemoveAt(i);
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var item = desired[i];
            var current = target.IndexOf(item);
            if (current < 0)
                target.Insert(i, item);
            else if (current != i)
                target.Move(current, i);
        }
    }

    public void SetSteamRunning(bool running)
    {
        SteamRunning = running;
        SteamStatusText = !running ? "Steam is closed"
            : _shell.Settings.Force ? "Steam is running"
            : "Steam is running. Close it to add games.";
    }

    // ------------------------------------------------------------------ actions

    private bool CanAddAllNew() => AddableCount > 0;

    [RelayCommand(CanExecute = nameof(CanAddAllNew), AllowConcurrentExecutions = true)]
    private async Task AddAllNewAsync()
    {
        var fresh = Games.Where(g => !g.InSteam).ToList();
        if (fresh.Count > 0)
            await AddGamesAsync(fresh);
    }

    private bool CanClearSearch() => SearchText.Length > 0;

    [RelayCommand(CanExecute = nameof(CanClearSearch))]
    private void ClearSearch() => SearchText = "";

    private readonly Stack<GameKey> _hiddenUndo = new();

    /// <summary>Restore the most recently hidden game (Ctrl+Z).</summary>
    [RelayCommand]
    private void UndoHide()
    {
        if (_hiddenUndo.Count == 0)
        {
            _shell.Flash("Nothing to undo.");
            return;
        }

        var key = _hiddenUndo.Pop();
        _hidden.Remove(key);
        PersistHidden();
        _shell.Flash($"{key.Name} restored.");
    }

    private void PersistHidden()
    {
        _shell.Settings.Hidden = _hidden.Select(k => new[] { k.Source, k.Name, k.Exe }).ToList();
        _shell.SaveSettings();
        _shell.NotifyHiddenChanged(_hidden.Count);
        ApplyFilter();
    }

    // One shared command instance backs every row's Add button. Without concurrent execution,
    // the async command reports CanExecute=false while a write runs, so every Add button in the
    // list renders its disabled (dark) state. AddGamesAsync already serializes with IsBusy.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task AddSingleAsync(GameItemViewModel? game)
    {
        if (game == null)
            return;
        if (game.InSteam)
            await RemoveGamesAsync(new List<GameItemViewModel> { game });
        else
            await AddGamesAsync(new List<GameItemViewModel> { game });
    }

    private static string CountText(IReadOnlyList<GameItemViewModel> games)
        => games.Count == 1 ? games[0].Name : $"{games.Count} games";

    private async Task AddGamesAsync(IReadOnlyList<GameItemViewModel> games)
    {
        if (IsBusy)
            return;

        var steamDir = _shell.SteamDir;
        if (steamDir == null)
        {
            _shell.Flash("Steam was not found.", isError: true);
            return;
        }

        var accounts = _shell.CheckedAccountDirs();
        if (accounts.Count == 0)
        {
            _shell.Flash("Select at least one Steam account.", isError: true);
            return;
        }

        ActivityText = $"Adding {CountText(games)}\u2026";
        IsBusy = true;
        try
        {
            _shell.RefreshSteamRunning();
            SetSteamRunning(_shell.SteamRunning);
            if (_shell.SteamRunning && !_shell.Settings.Force)
            {
                _shell.Flash("Close Steam first.", isError: true);
                return;
            }

            foreach (var game in games)
                game.IsAdding = true;

            var gameModels = games.Select(g => g.Game).ToList();
            var overwrite = _shell.Settings.Overwrite;
            var results = await Task.Run(() => accounts
                .Select(dir => SteamWriter.WriteAccount(dir, gameModels, overwrite))
                .ToList());
            var failed = results.Where(r => r.Error != null).ToList();
            foreach (var result in failed)
                AppLog.Error($"[{Path.GetFileName(result.UserDir)}] write failed: {result.Error}");

            if (_shell.Settings.Artwork && failed.Count < results.Count)
            {
                var client = _shell.CreateArtClient();
                var overrides = games
                    .Where(g => _overrides.ContainsKey(g.Key))
                    .ToDictionary(g => g.Name, g => _overrides[g.Key].Id);
                var written = results.Where(r => r.Error == null).Select(r => r.UserDir).ToList();
                var force = _shell.Settings.Force;
                await Task.Run(() => ArtworkService.Fill(client, gameModels, written, overrides, force: force));
                _ = LoadCoversAsync(_all.Where(g => g.CoverImage == null || games.Contains(g)).ToList());
            }

            await RefreshStatesAsync();
            ApplyFilter();
            if (failed.Count > 0)
                _shell.Flash("Couldn't write shortcuts. See the log for details.", isError: true);
            else
                _shell.Flash("Added. Restart Steam to see changes.");
        }
        catch (Exception ex)
        {
            AppLog.Error($"Add failed: {ex}");
        }
        finally
        {
            foreach (var game in games)
                game.IsAdding = false;
            IsBusy = false;
            AddAllNewCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task RemoveGamesAsync(IReadOnlyList<GameItemViewModel> games)
    {
        if (IsBusy)
            return;

        var steamDir = _shell.SteamDir;
        if (steamDir == null)
        {
            _shell.Flash("Steam was not found.", isError: true);
            return;
        }

        var accounts = _shell.CheckedAccountDirs();
        if (accounts.Count == 0)
        {
            _shell.Flash("Select at least one Steam account.", isError: true);
            return;
        }

        ActivityText = $"Removing {CountText(games)}\u2026";
        IsBusy = true;
        try
        {
            _shell.RefreshSteamRunning();
            SetSteamRunning(_shell.SteamRunning);
            if (_shell.SteamRunning && !_shell.Settings.Force)
            {
                _shell.Flash("Close Steam first.", isError: true);
                return;
            }

            foreach (var game in games)
                game.IsAdding = true;

            var gameModels = games.Select(g => g.Game).ToList();
            var failed = false;
            foreach (var dir in accounts)
            {
                var (_, _, error) = await Task.Run(() =>
                    SteamWriter.RemoveAccount(dir, gameModels));
                if (error == null)
                    continue;
                failed = true;
                AppLog.Error($"[{Path.GetFileName(dir)}] remove failed: {error}");
            }

            await RefreshStatesAsync();
            ApplyFilter();
            if (failed)
                _shell.Flash("Couldn't write shortcuts. See the log for details.", isError: true);
            else
                _shell.Flash("Removed. Restart Steam to see changes.");
        }
        catch (Exception ex)
        {
            AppLog.Error($"Remove failed: {ex}");
        }
        finally
        {
            foreach (var game in games)
                game.IsAdding = false;
            IsBusy = false;
            AddAllNewCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private async Task MatchArtworkAsync(GameItemViewModel? game)
    {
        if (game == null)
            return;

        var key = _shell.ApiKey();

        List<MatchArtworkDialog.Candidate> candidates = new();
        if (!string.IsNullOrEmpty(key))
        {
            try
            {
                candidates = await Task.Run(() =>
                {
                    var client = new SteamGridDbClient(key);
                    return client.SearchGame(game.Name)
                        .Select(ToCandidate)
                        .Where(c => c != null)
                        .Select(c => c!)
                        .ToList();
                });
            }
            catch (SteamGridDbException ex)
            {
                AppLog.Warn($"Art search failed for {game.Name}: {ex.Message}");
                _shell.Flash("Couldn't search SteamGridDB.", isError: true);
                return;
            }
        }

        string autoInfo;
        try
        {
            autoInfo = await Task.Run(() => AutoArtwork.MatchLabel(game.Game));
        }
        catch
        {
            autoInfo = "";
        }

        var chosen = await _dialogs.ShowMatchDialogAsync(game.Name, candidates, autoInfo);
        if (chosen is int id)
        {
            var name = candidates.FirstOrDefault(c => c.Id == id)?.Name ?? $"id {id}";
            _overrides[game.Key] = (id, name);
            _shell.Flash($"{game.Name}: artwork locked.", isError: false);
        }
    }

    private static MatchArtworkDialog.Candidate? ToCandidate(JsonElement element)
    {
        if (!element.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out var id))
            return null;
        var name = element.TryGetProperty("name", out var n) ? n.GetString() ?? "?" : "?";
        var release = element.TryGetProperty("release_date", out var r) && r.ValueKind == JsonValueKind.String
            ? r.GetString() ?? ""
            : "";
        return new MatchArtworkDialog.Candidate { Id = id, Name = name, ReleaseDate = release };
    }

    [RelayCommand]
    private void Hide(GameItemViewModel? game)
    {
        if (game == null)
            return;
        _hidden.Add(game.Key);
        _hiddenUndo.Push(game.Key);
        PersistHidden();
        _shell.Flash($"{game.Name} hidden. Press Ctrl+Z to undo.");
    }

    [RelayCommand]
    private async Task RescanAsync() => await ScanAsync();
}
