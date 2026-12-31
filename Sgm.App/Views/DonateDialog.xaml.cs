using Wpf.Ui.Controls;

namespace Sgm.App.Views;

/// <summary>Asks for a donation. Also shown once after an update, with the new version as its title.</summary>
public partial class DonateDialog : ContentDialog
{
    public DonateDialog(Version? updatedTo)
    {
        InitializeComponent();
        if (updatedTo is not null)
            Title = $"Steam Games Manager was updated to {updatedTo.ToString(3)}";
    }
}
