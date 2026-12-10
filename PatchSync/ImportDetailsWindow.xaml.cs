using System.Windows;
using System.Windows.Controls;

namespace PatchSync;

/// <summary>Asks the person importing for their name and what the files are for, before anything is scanned.</summary>
public partial class ImportDetailsWindow : Window
{
    public string ImportedBy => NameBox.Text.Trim();
    public string Purpose => PurposeBox.Text.Trim();

    public ImportDetailsWindow(IEnumerable<string> items)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        Items.Text = string.Join(Environment.NewLine, items);
        Loaded += (_, _) => NameBox.Focus();
    }

    void Changed(object sender, TextChangedEventArgs e) => Go.IsEnabled = NameBox.Text.Trim().Length >= 2 && PurposeBox.Text.Trim().Length >= 3;
    void Go_Click(object sender, RoutedEventArgs e) { DialogResult = true; }
}
