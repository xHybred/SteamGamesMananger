using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Sgm.App.ViewModels;

/// <summary>A launcher filter chip with a live count and on/off state.</summary>
public sealed partial class LauncherChipViewModel : ObservableObject
{
    private readonly Action _onChanged;

    public string Source { get; }
    public string Label { get; }

    [ObservableProperty] private int _count;
    [ObservableProperty] private bool _isOn;

    public LauncherChipViewModel(string source, string label, bool isOn, Action onChanged)
    {
        Source = source;
        Label = label;
        _isOn = isOn;
        _onChanged = onChanged;
    }

    partial void OnIsOnChanged(bool value) => _onChanged();
}

/// <summary>One Steam account (userdata dir) with a write-target checkbox.</summary>
public sealed partial class AccountItemViewModel : ObservableObject
{
    public string UserDir { get; }
    public string Id { get; }
    public string Name { get; }
    public BitmapImage? Avatar { get; }
    public bool IsRecent { get; }

    [ObservableProperty] private bool _isChecked = true;

    public AccountItemViewModel(string userDir, string name, BitmapImage? avatar, bool isRecent)
    {
        UserDir = userDir;
        Id = Path.GetFileName(userDir);
        Name = name;
        Avatar = avatar;
        IsRecent = isRecent;
    }
}

/// <summary>A grid row of tiles, so the grid ListBox can virtualize rows.</summary>
public sealed partial class GameRowViewModel : ObservableObject
{
    [ObservableProperty] private IReadOnlyList<GameItemViewModel> _items;

    public GameRowViewModel(IReadOnlyList<GameItemViewModel> items) => _items = items;
}
