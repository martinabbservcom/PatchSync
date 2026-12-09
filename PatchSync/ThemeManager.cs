using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;

namespace PatchSync;

/// <summary>Light / dark theme: applied by swapping the first merged resource dictionary, remembered per user in
/// %APPDATA%\PatchSync\settings.json. With no saved choice it follows the Windows "app mode" setting.</summary>
public static class ThemeManager
{
    sealed class Settings { public string? Theme { get; set; } }   // "Light" or "Dark"

    static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PatchSync", "settings.json");

    public static bool IsDark { get; private set; }

    public static void Initialize()
    {
        var saved = Load().Theme;
        IsDark = saved is null ? SystemPrefersDark() : saved.Equals("Dark", StringComparison.OrdinalIgnoreCase);
        Apply();
    }

    public static void Toggle()
    {
        IsDark = !IsDark;
        Apply();
        Save();
    }

    static void Apply()
    {
        var dict = new ResourceDictionary
        {
            Source = new Uri($"/PatchSync;component/Themes/{(IsDark ? "Dark" : "Light")}.xaml", UriKind.Relative)
        };
        var merged = Application.Current.Resources.MergedDictionaries;
        if (merged.Count > 0) merged[0] = dict; else merged.Insert(0, dict);
        foreach (Window w in Application.Current.Windows) ApplyTitleBar(w);
    }

    /// <summary>Dark title bar to match the theme (Windows 10 1903+ / 11).</summary>
    public static void ApplyTitleBar(Window w)
    {
        var handle = new WindowInteropHelper(w).Handle;
        if (handle == IntPtr.Zero) return;
        var on = IsDark ? 1 : 0;
        DwmSetWindowAttribute(handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
    }

    static bool SystemPrefersDark()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch { return false; }
    }

    static Settings Load()
    {
        try { return File.Exists(SettingsPath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) ?? new() : new(); }
        catch { return new(); }
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new Settings { Theme = IsDark ? "Dark" : "Light" }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* a read-only profile just means the choice is not remembered */ }
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
