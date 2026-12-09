using System.Windows.Controls;

namespace PatchSync;

public partial class LogoMark : UserControl
{
    public LogoMark()
    {
        InitializeComponent();
        // A custom logo (branding.json) replaces the drawn mark.
        if (Branding.Logo is not null)
            Content = new Image { Source = Branding.Logo, Stretch = System.Windows.Media.Stretch.Uniform };
    }
}
