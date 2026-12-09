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
        void SyncAllBox() { if (FindName("AllBox") is System.Windows.Controls.CheckBox b) b.IsChecked = vm.AllEnabledState; }
        vm.EnabledSummaryChanged += SyncAllBox;
        Loaded += (_, _) => SyncAllBox();
        vm.RowActivated += r => Dispatcher.BeginInvoke(() => { if (FindName("PackageGrid") is System.Windows.Controls.DataGrid g) g.ScrollIntoView(r); });
        if (Branding.Custom)
        {
            if (Branding.Logo is not null) HeaderLogo.Effect = null;   // no accent glow around a custom logo tile
            Title = $"{Branding.ProductName} - Offline Patch Repository";
            if (Branding.Logo is not null) Icon = Branding.Logo;
        }
        Title += $"  v{Updater.Current}";
    }

    void AllBox_Click(object sender, RoutedEventArgs e)
    { if (DataContext is MainViewModel vm) { vm.SetAllEnabled(vm.AllEnabledState != true); } }   // all ticked: untick all; none or some ticked: tick all

    // Right-click: select the row under the pointer, then the menu acts on the selected row.
    void Grid_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
            if (d is System.Windows.Controls.DataGridRow row) { row.IsSelected = true; return; }
    }

    void Grid_ContextMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
    { if (DataContext is not MainViewModel { SelectedRow: not null }) e.Handled = true; }

    void DeleteFiles_Click(object sender, RoutedEventArgs e)
    { if (DataContext is MainViewModel { SelectedRow: { } r } vm) vm.DeleteRepoFiles(r, fromUntick: false); }

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    { if (DataContext is MainViewModel { SelectedRow: { } r } vm) vm.OpenRowFolder(r); }

    async void DownloadRow_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is PatchRow row && DataContext is MainViewModel vm) await vm.DownloadRowAsync(row);
    }

    void Help_Click(object sender, RoutedEventArgs e) => new HelpWindow { Owner = this }.Show();

    void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    void Log_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
        ((System.Windows.Controls.TextBox)sender).ScrollToEnd();
}

