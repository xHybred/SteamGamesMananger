using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sgm.Core.Logging;
using Sgm.Core.Services;
using Sgm.Core.Steam;

namespace Sgm.App.ViewModels;

/// <summary>Accounts view: pick which userdata accounts to write, and prune system junk.</summary>
public sealed partial class AccountsViewModel : ObservableObject
{
    private readonly MainViewModel _shell;

    public ObservableCollection<AccountItemViewModel> Accounts => _shell.Accounts;

    public AccountsViewModel(MainViewModel shell) => _shell = shell;

    public async Task LoadAsync()
    {
        var steamDir = _shell.SteamDir;
        if (steamDir == null)
            return;

        var list = await Task.Run(() =>
        {
            var recent = SteamUsers.MostRecentAccountId(steamDir);
            var users = SteamUsers.ReadLoginUsers(steamDir);
            var result = new List<AccountItemViewModel>();
            foreach (var dir in SteamPaths.ResolveAllUserDirs(steamDir))
            {
                var id = Path.GetFileName(dir);
                var user = users.FirstOrDefault(u => u.AccountId == id);
                var name = user == null ? id : user.Persona.Length > 0 ? user.Persona : user.Account;
                result.Add(new AccountItemViewModel(dir, name, LoadAvatar(steamDir, id), id == recent));
            }
            return result;
        });

        // Default the write/detect scope to the active account; fall back to all
        // when no active account could be determined.
        var defaultToRecent = list.Any(a => a.IsRecent);
        foreach (var account in list)
        {
            account.IsChecked = defaultToRecent ? account.IsRecent : true;
            account.PropertyChanged += OnAccountPropertyChanged;
        }

        _shell.SetAccounts(list);
    }

    /// <summary>Steam names cached avatars after the 64-bit id, which is the account id plus a fixed offset.</summary>
    private static BitmapImage? LoadAvatar(string steamDir, string accountId)
        => ulong.TryParse(accountId, out var id)
            ? GameItemViewModel.LoadImage(Path.Combine(steamDir, "config", "avatarcache", $"{id + 76561197960265728}.png"))
            : null;

    private void OnAccountPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AccountItemViewModel.IsChecked))
            return;
        _ = RefreshLibraryScopeAsync();
    }

    private async Task RefreshLibraryScopeAsync()
    {
        try
        {
            await _shell.Library.RefreshStatesAsync();
            _shell.Library.ApplyFilterPublic();
        }
        catch (Exception ex)
        {
            AppLog.Error($"Account scope refresh failed: {ex}");
        }
    }

    [RelayCommand]
    private async Task PruneAsync()
    {
        var steamDir = _shell.SteamDir;
        if (steamDir == null)
            return;

        _shell.RefreshSteamRunning();
        if (_shell.SteamRunning && !_shell.Settings.Force)
        {
            _shell.Flash("Close Steam first.", isError: true);
            return;
        }

        var accounts = _shell.CheckedAccountDirs();
        if (accounts.Count == 0)
            return;

        try
        {
            var total = 0;
            var failed = false;
            foreach (var dir in accounts)
            {
                var dir1 = dir;
                var (removed, _, error) = await Task.Run(() => SteamWriter.PruneAccount(dir1));
                total += removed;
                if (error == null)
                    continue;
                failed = true;
                AppLog.Error($"[{Path.GetFileName(dir)}] prune failed: {error}");
            }
            _shell.Flash(failed ? "Some shortcuts couldn't be removed. See the log for details."
                : total == 0 ? "Nothing to remove."
                : total == 1 ? "Removed 1 shortcut." : $"Removed {total} shortcuts.", isError: failed);

            await _shell.Library.RefreshStatesAsync();
            _shell.Library.ApplyFilterPublic();
        }
        catch (Exception ex)
        {
            AppLog.Error($"Prune failed: {ex}");
        }
    }
}
