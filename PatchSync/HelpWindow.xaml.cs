using System.Reflection;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace PatchSync;

public partial class HelpWindow : Window
{
    const string Prefix = "sheepdip/";

    public HelpWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        Viewer.Document = Render(ReadResource("Instructions.md"));
    }

    static string ReadResource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(Prefix + name)
            ?? throw new FileNotFoundException("Missing embedded resource " + name);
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

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}

