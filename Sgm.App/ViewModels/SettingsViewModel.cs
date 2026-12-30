using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sgm.Core.Artwork;
using Sgm.Core.Logging;

namespace Sgm.App.ViewModels;

/// <summary>Settings view: SteamGridDB key, write options, and hidden-game management.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _shell;

    [ObservableProperty] private string _apiKey = "";
    [ObservableProperty] private string? _keyState;
    [ObservableProperty] private bool _keyWorks;
    [ObservableProperty] private bool _downloadArtwork = true;
    [ObservableProperty] private bool _overwriteShortcuts = true;
    [ObservableProperty] private bool _writeWhileSteamRunning;
    [ObservableProperty] private bool _checkForUpdatesOnLaunch;
    [ObservableProperty] private string _hiddenCountText = "No hidden games";

    public string CurrentVersionText => _shell.CurrentVersionText;
    public string UpdateStatus => _shell.UpdateStatus;
    public bool UpdateBusy => _shell.UpdateBusy;
    public IAsyncRelayCommand CheckUpdatesCommand => _shell.CheckUpdatesCommand;

    public SettingsViewModel(MainViewModel shell)
    {
        _shell = shell;
        _apiKey = shell.Settings.ApiKey;
        _downloadArtwork = shell.Settings.Artwork;
        _overwriteShortcuts = shell.Settings.Overwrite;
        _writeWhileSteamRunning = shell.Settings.Force;
        _checkForUpdatesOnLaunch = shell.Settings.CheckForUpdatesOnLaunch;

        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.UpdateStatus))
                OnPropertyChanged(nameof(UpdateStatus));
            else if (e.PropertyName == nameof(MainViewModel.UpdateBusy))
                OnPropertyChanged(nameof(UpdateBusy));
        };
    }

    partial void OnApiKeyChanged(string value)
    {
        KeyState = null;
        _shell.Settings.ApiKey = value.Trim();
        _shell.SaveSettings();
    }

    partial void OnDownloadArtworkChanged(bool value)
    {
        _shell.Settings.Artwork = value;
        _shell.SaveSettings();
    }

    partial void OnOverwriteShortcutsChanged(bool value)
    {
        _shell.Settings.Overwrite = value;
        _shell.SaveSettings();
    }

    partial void OnWriteWhileSteamRunningChanged(bool value)
    {
        _shell.Settings.Force = value;
        _shell.SaveSettings();
    }

    partial void OnCheckForUpdatesOnLaunchChanged(bool value)
    {
        _shell.Settings.CheckForUpdatesOnLaunch = value;
        _shell.SaveSettings();
    }

    public void SetHiddenCount(int count)
    {
        HiddenCountText = count switch
        {
            0 => "No hidden games",
            1 => "1 hidden game",
            _ => $"{count} hidden games",
        };
        UnhideAllCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task ValidateAsync()
    {
        KeyState = null;
        KeyWorks = false;
        var key = _shell.ApiKey();
        if (string.IsNullOrWhiteSpace(key))
        {
            KeyState = "Paste a key first.";
            return;
        }

        try
        {
            await Task.Run(() =>
            {
                var client = new SteamGridDbClient(key);
                client.Validate();
            });
            KeyWorks = true;
            KeyState = "This key works.";
        }
        catch (Exception ex)
        {
            KeyState = "This key didn't work.";
            AppLog.Warn($"SteamGridDB key invalid: {ex.Message}");
        }
    }

    private bool HasHidden() => _shell.Settings.Hidden.Count > 0;

    [RelayCommand(CanExecute = nameof(HasHidden))]
    private void UnhideAll()
    {
        _shell.Settings.Hidden.Clear();
        _shell.SaveSettings();
        _shell.Library.ClearHidden();
        SetHiddenCount(0);
        AppLog.Info("All hidden games restored.");
    }
}
