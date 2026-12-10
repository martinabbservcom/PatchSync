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
        if (AppPaths.AirGapped) ApplyAirGap(vm); else ScanCol.Visibility = Visibility.Collapsed;
    }

    /// <summary>Air-gapped PC: take out everything that needs the internet or edits the package list, and show the Scanned light.</summary>
    void ApplyAirGap(MainViewModel vm)
    {
        OnCol.Visibility = UpToDateCol.Visibility = DownloadCol.Visibility = LatestCol.Visibility = Visibility.Collapsed;
        ScanCol.Visibility = Visibility.Visible;
        DetailsTab.Visibility = Visibility.Collapsed;
        ImportsTab.Visibility = Visibility.Visible;   // the file-import log lives here
        BodyGrid.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);
        BodyGrid.RowDefinitions[4].Height = new GridLength(1.2, GridUnitType.Star);   // more room for the import list
        vm.BottomTab = 1;
        Title += "  (air-gapped)";
    }

    // The Go button next to a link: opens it in the default browser (web addresses only).
    void GoUrl_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not PatchRow r) return;
        if (!Uri.TryCreate((r.Url ?? "").Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        { MessageBox.Show("There is no web address (starting http:// or https://) in this field yet.", "Go"); return; }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Go"); }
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
    {
        if (DataContext is not MainViewModel { SelectedRow: not null } vm) { e.Handled = true; return; }
        // the scan choices only exist on the air-gapped PC, and not while something else is running
        foreach (var item in PackageGrid.ContextMenu.Items.OfType<FrameworkElement>().Where(i => Equals(i.Tag, "scan")))
        { item.Visibility = vm.IsAirGapped ? Visibility.Visible : Visibility.Collapsed; if (item is System.Windows.Controls.MenuItem mi) mi.IsEnabled = !vm.IsBusy; }
    }

    async void RescanClam_Click(object sender, RoutedEventArgs e)
    { if (DataContext is MainViewModel { SelectedRow: { } r } vm) await vm.RescanRowWithClamAv(r); }

    async void ScanDefender_Click(object sender, RoutedEventArgs e)
    { if (DataContext is MainViewModel { SelectedRow: { } r } vm) await vm.ScanRowWithDefender(r); }

    void DeleteFiles_Click(object sender, RoutedEventArgs e)
    { if (DataContext is MainViewModel { SelectedRow: { } r } vm) vm.DeleteRepoFiles(r, fromUntick: false); }

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    { if (DataContext is MainViewModel { SelectedRow: { } r } vm) vm.OpenRowFolder(r); }

    async void DownloadRow_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is PatchRow row && DataContext is MainViewModel vm) await vm.DownloadRowAsync(row);
    }

    void OpenNotes_Click(object sender, RoutedEventArgs e)
    { if (DataContext is MainViewModel vm && ImportGrid.SelectedItem is ImportRow r) vm.OpenImportNotes(r); }

    void ImportGrid_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    { if (DataContext is MainViewModel vm && ImportGrid.SelectedItem is ImportRow r) vm.OpenImportNotes(r); }

    void Help_Click(object sender, RoutedEventArgs e) => new HelpWindow { Owner = this }.Show();

    void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    void Log_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
        ((System.Windows.Controls.TextBox)sender).ScrollToEnd();
}

