using System.Windows;

namespace PatchSync;

/// <summary>Full-screen view of one import record: every file, whether it was checked, and why not if it was not.</summary>
public partial class ImportNotesWindow : Window
{
    sealed record Item(string Status, string StatusText, string Path, string SizeText, string Note, string SHA256);

    public ImportNotesWindow(ImportJob j)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        Title = $"Import record {j.Seq}";
        Heading.Text = $"Import {j.Seq}: {j.Result.ToUpperInvariant()} - {j.Summary}";
        Details.Text = $"{j.When}   |   imported by {j.ImportedBy} (Windows user {j.WindowsUser})\nPurpose: {j.Purpose}\nScanned with {j.Engine}\nBrought in: {string.Join("; ", j.Sources)}";
        FilesGrid.ItemsSource = j.Files.Select(f => new Item(f.Status,
            f.Status switch { "Clean" => "✔ Checked, clean", "Infected" => "✖ INFECTED", _ => "⚠ NOT CHECKED" },
            f.Path, f.Size < 1024 ? $"{f.Size} B" : DirectClient.FormatSize(f.Size), f.Note, f.SHA256)).ToList();
    }
}
