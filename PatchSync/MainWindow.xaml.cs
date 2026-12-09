using System.Windows;

namespace PatchSync;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
        Title += $"  v{Updater.Current}";
    }

    void Help_Click(object sender, RoutedEventArgs e) => new HelpWindow { Owner = this }.Show();

    void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    void Log_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
        ((System.Windows.Controls.TextBox)sender).ScrollToEnd();
}

