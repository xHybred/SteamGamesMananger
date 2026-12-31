using System.Diagnostics;
using System.Windows;
using Sgm.App.Views;
using Sgm.Core.Logging;
using Wpf.Ui.Controls;

namespace Sgm.App.Services;

/// <summary>Shows modal dialogs and returns their results (kept out of the view models).</summary>
public sealed class DialogService
{
    public async Task<int?> ShowMatchDialogAsync(string gameName, IReadOnlyList<MatchArtworkDialog.Candidate> candidates, string autoInfo)
    {
        if (Application.Current?.MainWindow is not MainWindow main || main.RootDialogHost is null)
            return null;

        var dialog = new MatchArtworkDialog(gameName, candidates, autoInfo)
        {
            DialogHostEx = main.RootDialogHost,
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
            return null;
        return (dialog.CandidateList.SelectedItem as MatchArtworkDialog.Candidate)?.Id;
    }

    /// <summary>Prompts for an update, let the user download it, and returns the installer path.</summary>
    public async Task<string?> ShowUpdateDialogAsync(
        Version version, Func<IProgress<double>, CancellationToken, Task<string>> download)
    {
        if (Application.Current?.MainWindow is not MainWindow main || main.RootDialogHost is null)
            return null;

        var dialog = new UpdateDialog(version, download)
        {
            DialogHostEx = main.RootDialogHost,
        };

        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary ? dialog.InstallerPath : null;
    }

    /// <summary>Shows the donation message and opens the page the user picks.</summary>
    public async Task ShowDonateDialogAsync(Version? updatedTo = null)
    {
        if (Application.Current?.MainWindow is not MainWindow main || main.RootDialogHost is null)
            return;

        var dialog = new DonateDialog(updatedTo) { DialogHostEx = main.RootDialogHost };
        var url = await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary => "https://ko-fi.com/hybred",
            ContentDialogResult.Secondary => "https://www.patreon.com/c/Hybred",
            _ => null,
        };
        if (url is null)
            return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not open {url}: {ex.Message}");
        }
    }
}
