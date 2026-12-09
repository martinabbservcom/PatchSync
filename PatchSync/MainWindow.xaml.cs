using System.Windows;

namespace PatchSync;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        var vm = new MainViewModel();
        DataContext = vm;
        Closing += (_, _) => vm.SaveIfChanged();
        vm.RowActivated += r => Dispatcher.BeginInvoke(() => { if (FindName("PackageGrid") is System.Windows.Controls.DataGrid g) g.ScrollIntoView(r); });
        if (Branding.Custom)
        {
            if (Branding.Logo is not null) HeaderLogo.Effect = null;   // no accent glow around a custom logo tile
            Title = $"{Branding.ProductName} - Offline Patch Repository";
            if (Branding.Logo is not null) Icon = Branding.Logo;
        }
        Title += $"  v{Updater.Current}";
    }

    async void DownloadRow_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is PatchRow row && DataContext is MainViewModel vm) await vm.DownloadRowAsync(row);
    }

    void Help_Click(object sender, RoutedEventArgs e) => new HelpWindow { Owner = this }.Show();

    void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    void Log_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
        ((System.Windows.Controls.TextBox)sender).ScrollToEnd();
}

