using System.Windows;

namespace PatchSync;

public enum InstallChoice { RunFromHere, CurrentUser, AllUsers }

public partial class InstallWindow : Window
{
    public InstallChoice Choice { get; private set; } = InstallChoice.RunFromHere;
    public bool DontAskAgain => DontAsk.IsChecked == true;

    public InstallWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        Title = "Install " + Branding.ProductName;
        Heading.Text = "Install " + Branding.ProductName + "?";
        UserPath.Text = AppPaths.UserInstallDir;
        MachinePath.Text = AppPaths.MachineInstallDir;
    }

    void CurrentUser_Click(object sender, RoutedEventArgs e) { Choice = InstallChoice.CurrentUser; Close(); }
    void AllUsers_Click(object sender, RoutedEventArgs e) { Choice = InstallChoice.AllUsers; Close(); }
    void Here_Click(object sender, RoutedEventArgs e) { Choice = InstallChoice.RunFromHere; Close(); }
}
