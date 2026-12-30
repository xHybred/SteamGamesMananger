using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Sgm.Core.Models;

namespace Sgm.App.ViewModels;

/// <summary>Stable identity for a discovered game across rescans.</summary>
public readonly record struct GameKey(string Source, string Name, string Exe);

/// <summary>One detected game, with its Steam/artwork status and cover image.</summary>
public sealed partial class GameItemViewModel : ObservableObject
{
    public GameInfo Game { get; }
    public GameKey Key { get; }

    public string Name => Game.Name;
    public string Source => Game.Source;
    public string SourceLabel => GameSource.Label(Game.Source);
    public string Exe => Game.Exe;

    [ObservableProperty] private bool _inSteam;
    [ObservableProperty] private bool _ownedOnSteam;
    [ObservableProperty] private bool _isAdding;
    [ObservableProperty] private string _artStatus = "";
    [ObservableProperty] private BitmapImage? _coverImage;

    public GameItemViewModel(GameInfo game)
    {
        Game = game;
        Key = new GameKey(game.Source, game.Name, game.Exe);
    }

    public string Badge => OwnedOnSteam ? "OWNED" : "NEW";

    public string? Details => OwnedOnSteam && !InSteam ? "You own this on Steam"
        : ArtStatus.Length > 0 ? ArtStatus : null;

    partial void OnInSteamChanged(bool value) => OnPropertyChanged(nameof(Details));

    partial void OnOwnedOnSteamChanged(bool value)
    {
        OnPropertyChanged(nameof(Badge));
        OnPropertyChanged(nameof(Details));
    }

    partial void OnArtStatusChanged(string value) => OnPropertyChanged(nameof(Details));

    /// <summary>Decode a cover. The result is frozen, so this can run off the UI thread.</summary>
    public static BitmapImage? LoadImage(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bitmap.DecodePixelWidth = 480;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }
}
