using System.Reflection;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace PatchSync;

public partial class HelpWindow : Window
{
    const string Prefix = "sheepdip/";      // the sheep-dip kit files
    const string KitPage = "sheepdip/Instructions.md";

    sealed record HelpPage(string Key, string Title, string Resource)
    {
        public bool IsKit => Resource == KitPage;
    }

    public HelpWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);

        var asm = Assembly.GetExecutingAssembly();
        var pages = asm.GetManifestResourceNames().Where(n => n.StartsWith("help/") && n.EndsWith(".md"))
            .Select(n => new HelpPage(n, TitleOf(ReadResource(n)), n)).ToList();
        // The ClamAV guide is the sheep-dip kit's own Instructions.md; it slots in as page 5.
        pages.Add(new HelpPage("help/05-ClamAV", "ClamAV and Sheep Dip", KitPage));
        PageList.ItemsSource = pages.OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
        PageList.SelectedIndex = 0;
    }

    static string TitleOf(string md) =>
        md.Replace("\r", "").Split('\n').FirstOrDefault(l => l.StartsWith("# "))?[2..].Trim() ?? "Help";

    void PageList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (PageList.SelectedItem is not HelpPage p) return;
        Viewer.Document = Render(ReadResource(p.Resource));
        SaveKitButton.Visibility = p.IsKit ? Visibility.Visible : Visibility.Collapsed;
        SaveOfficeButton.Visibility = p.Resource.EndsWith("Office-installer.md") ? Visibility.Visible : Visibility.Collapsed;
        Title = "PatchSync Help - " + p.Title;
    }

    static string ReadResource(string fullName)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(fullName)
            ?? throw new FileNotFoundException("Missing embedded resource " + fullName);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }
    /// <summary>Renders the small markdown subset used by Instructions.md: # / ## headings, bullets and numbered
    /// steps, and 4+-space-indented lines as code blocks.</summary>
    static FlowDocument Render(string md)
    {
        var doc = new FlowDocument { FontFamily = new FontFamily("Segoe UI"), FontSize = 13, PagePadding = new Thickness(8), ColumnWidth = 9999 };
        var mono = new FontFamily("Consolas");
        Paragraph? code = null;

        void FlushCode() { if (code is not null) { doc.Blocks.Add(code); code = null; } }

        foreach (var raw in md.Replace("\r", "").Split('\n'))
        {
            var indent = raw.Length - raw.TrimStart(' ').Length;
            if (raw.Trim().Length > 0 && indent >= 4)
            {
                code ??= new Paragraph { FontFamily = mono, FontSize = 12, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(18, 2, 0, 6) };
                code.SetResourceReference(TextElement.BackgroundProperty, "CodeBackground");   // follows the theme
                if (code.Inlines.Count > 0) code.Inlines.Add(new LineBreak());
                code.Inlines.Add(new Run(raw.Substring(Math.Min(indent, indent >= 8 ? 8 : 4))));
                continue;
            }
            FlushCode();
            var t = raw.TrimEnd();
            if (t.Length == 0) continue;

            if (t.StartsWith("# ")) doc.Blocks.Add(new Paragraph(new Run(t[2..])) { FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6) });
            else if (t.StartsWith("## ")) doc.Blocks.Add(new Paragraph(new Run(t[3..])) { FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) });
            else doc.Blocks.Add(new Paragraph(new Run(t.TrimStart())) { Margin = new Thickness(indent >= 3 ? 36 : (t.StartsWith("- ") || char.IsDigit(t[0]) ? 14 : 0), 0, 0, 4) });
        }
        FlushCode();
        return doc;
    }

    void SaveKit_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose where to create the SheepDipKit folder" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var dir = Path.Combine(dlg.FolderName, "SheepDipKit");
            Directory.CreateDirectory(dir);
            var count = 0;
            foreach (var res in Assembly.GetExecutingAssembly().GetManifestResourceNames().Where(n => n.StartsWith(Prefix)))
            {
                using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(res)!;
                using var f = File.Create(Path.Combine(dir, res[Prefix.Length..]));
                s.CopyTo(f); count++;
            }
            MessageBox.Show(this, $"Wrote {count} files to:\n{dir}", "Sheep-dip kit");
            System.Diagnostics.Process.Start("explorer.exe", dir);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not save the kit"); }
    }

    void SaveOffice_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Save the default Office config.xml", FileName = "office-config.xml", Filter = "XML files|*.xml" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("office/config.xml")!;
            using var f = File.Create(dlg.FileName);
            s.CopyTo(f);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not save the file"); }
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}

