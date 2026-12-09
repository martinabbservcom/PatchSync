using System.Windows;

namespace PatchSync;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var i = Array.IndexOf(e.Args, "--only");
        var only = i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null;
        ThemeManager.Initialize();
        Branding.Load();
        Updater.CleanupOld();
        if (e.Args.Contains("--help"))
        {
            new HelpWindow { WindowStartupLocation = WindowStartupLocation.CenterScreen }.Show();
            return;
        }
        if (e.Args.Contains("--update"))
        {
            Shutdown(await MainViewModel.RunUpdateAsync());
            return;
        }
        if (e.Args.Contains("--export-pdq"))
        {
            Shutdown(await MainViewModel.RunExportPdqAsync());
            return;
        }
        if (e.Args.Contains("--check"))
        {
            Shutdown(await MainViewModel.RunCheckOnlyAsync(only));
            return;
        }
        if (e.Args.Contains("--auto"))
        {
            // Headless run for the scheduled task: no window.
            var code = await MainViewModel.RunAutoAsync(only);
            Shutdown(code);
            return;
        }
        try { new MainWindow().Show(); }
        catch (Exception ex)
        {
            // Make start-up failures visible instead of the app silently vanishing.
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "PatchSync-crash.log"), ex.ToString());
            MessageBox.Show(ex.Message, "PatchSync could not start");
            Shutdown(1);
        }
    }
}



