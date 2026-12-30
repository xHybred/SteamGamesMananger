using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sgm.App.ViewModels;

namespace Sgm.App.Views;

public partial class LibraryView : UserControl
{
    /// <summary>Left margin of a row, the scrollbar and the list's border.</summary>
    private const double ReservedWidth = 10 + 10 + 4;

    public LibraryView() => InitializeComponent();

    /// <summary>Focus and select the search box (Ctrl+F).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        Keyboard.Focus(SearchBox);
        SearchBox.SelectAll();
    }

    /// <summary>A focused tile or row shows its buttons, so a mouse click must not leave focus behind.</summary>
    private void OnButtonClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is Button && InputManager.Current.MostRecentInputDevice is MouseDevice)
            Focus();
    }

    private void OnGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && DataContext is LibraryViewModel vm)
            vm.SetGridWidth(e.NewSize.Width - ReservedWidth);
    }
}
