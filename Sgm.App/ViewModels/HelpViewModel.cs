using Sgm.Core.Configuration;
using Wpf.Ui.Controls;

namespace Sgm.App.ViewModels;

public sealed record HelpTopic(SymbolRegular Icon, string Title, string Text);

/// <summary>Static help content shown on the Help page.</summary>
public sealed class HelpViewModel
{
    public IReadOnlyList<HelpTopic> Topics { get; } =
    [
        new(SymbolRegular.Add24, "Add games to Steam",
            "Close Steam from the bar at the bottom, then add the games you want."),
        new(SymbolRegular.Image24, "Fix the wrong artwork",
            "Point at a game and pick Match artwork. This needs a SteamGridDB key in Settings."),
        new(SymbolRegular.EyeOff24, "Bring back a hidden game",
            "Ctrl+Z undoes the last one you hid. Unhide all in Settings brings back every game."),
        new(SymbolRegular.Games24, "Battle.net games",
            "They start through the Battle.net app. Turn on Keep me logged in there so games open right away."),
        new(SymbolRegular.History24, "Undo changes to your shortcuts",
            "Every change saves a backup next to shortcuts.vdf."),
        new(SymbolRegular.DocumentText24, "Log file", AppPaths.DataFile("SteamGamesManager.log")),
    ];
}
