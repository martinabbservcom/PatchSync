using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PatchSync;

/// <summary>
/// Optional local re-skin. If a branding.json sits next to the exe it can replace the product name, tagline, logo and colours.
/// Nothing is shipped in the app: the file and the logo image are supplied by whoever runs it. The About window always keeps
/// the original copyright and MIT licence notice. Set "Active": false in the file to switch back to the stock look.
/// </summary>
public static class Branding
{
    sealed class BrandingFile
    {
        public bool Active { get; set; } = true;
        public string ProductName { get; set; } = "";
        public string Tagline { get; set; } = "";
        public string LogoFile { get; set; } = "";       // png / jpg / ico, relative to the exe or absolute
        public string AccentColor { get; set; } = "";    // e.g. "#e4572e"
        public string AccentColor2 { get; set; } = "";   // optional second accent for gradients
        public string HeaderColor { get; set; } = "";    // optional header bar colour
        public string HeaderColor2 { get; set; } = "";   // optional: with HeaderColor, the header fades between the two. Use the same colour for a flat header (blends with a logo tile).
    }

    public static string ProductName { get; private set; } = "PatchSync";
    public static string Tagline { get; private set; } = "Offline patch repository for air-gapped systems  ·  Abbserv.com";
    public static ImageSource? Logo { get; private set; }
    public static bool Custom { get; private set; }

    public static void Load()
    {
        try
        {
            var path = Path.Combine(AppPaths.UserSettingsDir, "branding.json");      // per-user override
            if (!File.Exists(path)) path = AppPaths.DataPath("branding.json");              // beside the exe, or the shared ProgramData folder
            if (!File.Exists(path)) path = Path.Combine(AppPaths.ExeDir, "branding.json");   // all-users installs: also accept it next to the exe in Program Files
            if (!File.Exists(path)) return;
            var b = JsonSerializer.Deserialize<BrandingFile>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (b is null || !b.Active) return;

            Custom = true;
            if (b.ProductName.Length > 0) ProductName = b.ProductName;
            Tagline = b.Tagline;   // a custom build replaces the stock tagline, even with nothing

            if (b.LogoFile.Length > 0)
            {
                var file = Path.GetFullPath(b.LogoFile, Path.GetDirectoryName(path)!);
                if (File.Exists(file))
                {
                    var img = new BitmapImage();
                    img.BeginInit(); img.CacheOption = BitmapCacheOption.OnLoad; img.UriSource = new Uri(file); img.EndInit(); img.Freeze();
                    Logo = img;
                }
            }

            var res = Application.Current.Resources;
            if (TryColor(b.AccentColor, out var a))
            {
                var a2 = TryColor(b.AccentColor2, out var c2) ? c2 : Lerp(a, Colors.White, 0.30);
                res["AccentColor"] = a;
                res["AccentColor2"] = a2;
                res["AccentLightColor"] = Lerp(a, Colors.White, 0.35);
                res["AccentDeepColor"] = Lerp(a2, Colors.Black, 0.10);
                res["AccentBorderBrush"] = Frozen(Lerp(a, Colors.Black, 0.25));
                res["SkyBrush"] = Frozen(a);
                // dark accents need light text on the main buttons
                var lum = (0.2126 * a.R + 0.7152 * a.G + 0.0722 * a.B) / 255;
                if (lum < 0.5) res["PrimaryTextBrush"] = Frozen(Colors.White);
                res["AccentColor2Brush"] = Frozen(a2);
                res["AccentLine"] = Frozen(new LinearGradientBrush(a, a2, 0));
            }
            if (TryColor(b.HeaderColor, out var h) && TryColor(b.HeaderColor2, out var h2))
            {
                res["HeaderBackground"] = Frozen(new LinearGradientBrush(h, h2, 0));
            }
            else if (TryColor(b.HeaderColor, out h))
            {
                var accent = TryColor(b.AccentColor, out var ac) ? ac : h;
                res["HeaderBackground"] = Frozen(new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Lerp(h, Colors.Black, 0.45), 0),
                    new GradientStop(h, 0.6),
                    new GradientStop(Lerp(accent, Colors.Black, 0.55), 1),
                }, new Point(0, 0), new Point(1, 0)));
            }
        }
        catch { /* a broken branding file must never stop the app: fall back to the stock look */ Custom = false; Logo = null; }
    }

    static bool TryColor(string s, out Color c)
    {
        c = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        try { c = (Color)ColorConverter.ConvertFromString(s.Trim()); return true; } catch { return false; }
    }

    static Color Lerp(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    static Brush Frozen(LinearGradientBrush b) { b.Freeze(); return b; }
}
