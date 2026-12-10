using System.Diagnostics;
using System.Windows;

namespace PatchSync;

public partial class App : Application
{
    /// <summary>Shows the install prompt. Returns true when the app was installed and this copy should close.</summary>
    /// <summary>What the elevated installer wrote about why it failed.</summary>
    static string InstallError()
    {
        try
        {
            var t = File.ReadAllText(Installer.InstallLogPath).Trim();
            var first = t.Split('\n')[0].Trim();
            return (first.Length > 500 ? first[..500] : first) + "\n\nFull details: " + Installer.InstallLogPath;
        }
        catch { return "No details were recorded. Check that PatchSync and its ClamAV scan are closed, then try again."; }
    }

    bool OfferInstall()
    {
        var dlg = new InstallWindow();
        dlg.ShowDialog();
        if (dlg.DontAskAgain || dlg.Choice == InstallChoice.RunFromHere) { if (dlg.DontAskAgain) Installer.RememberRunFromHere(); }
        try
        {
            string? installed = null;
            if (dlg.Choice == InstallChoice.CurrentUser) installed = Installer.InstallForUser(dlg.AirGapped);
            else if (dlg.Choice == InstallChoice.AllUsers)
            {
                try { File.Delete(Installer.InstallLogPath); } catch { }
                var code = Installer.RunElevated(dlg.AirGapped ? "--install-machine --airgap" : "--install-machine");
                if (code == 0) installed = Path.Combine(AppPaths.MachineInstallDir, "PatchSync.exe");
                else MessageBox.Show(code is null ? "The install was cancelled, so PatchSync will run from here." : "The all-users install failed, so PatchSync will run from here.\n\n" + InstallError(), "Install PatchSync");
            }
            if (installed is null) return false;
            Process.Start(new ProcessStartInfo(installed) { UseShellExecute = true });
            Shutdown(0);
            return true;
        }
        catch (Exception ex) { MessageBox.Show("Install failed, running from here instead.\n\n" + ex.Message, "Install PatchSync"); return false; }
    }

    /// <summary>This copy was opened from a download or a bundle on a PC that already has PatchSync installed:
    /// upgrade that install (if this copy is newer) without asking, then open it. Returns true when handled.</summary>
    bool UpgradeExisting()
    {
        var found = Installer.FindExisting();
        if (found is null) return false;
        var (exe, machine) = found.Value;
        try
        {
            Version? have = null;
            try { have = Version.Parse(System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).ProductVersion!.Split('+', '-')[0]); } catch { }
            if (have is null || have < Updater.Current)
            {
                if (machine)
                {
                    try { File.Delete(Installer.InstallLogPath); } catch { }
                    var code = Installer.RunElevated("--install-machine");
                    if (code != 0) MessageBox.Show(code is null
                        ? "The upgrade was cancelled, so the installed version will be opened as it is."
                        : "The upgrade failed, so the installed version will be opened as it is.\n\n" + InstallError(), "Upgrade PatchSync");
                }
                else exe = Installer.InstallForUser();
            }
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            Shutdown(0);
            return true;
        }
        catch (Exception ex) { MessageBox.Show("Could not upgrade the installed PatchSync, running from here instead.\n\n" + ex.Message, "Upgrade PatchSync"); return false; }
    }

    static void LogCrash(Exception? ex, string where)
    {
        try { File.AppendAllText(AppPaths.DataPath("PatchSync-error.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  [{where}] v{Updater.Current}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}"); } catch { }
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // An unexpected error should be reported and logged, not silently close the program.
        DispatcherUnhandledException += (_, ev) =>
        {
            LogCrash(ev.Exception, "window");
            if (e.Args.Length == 0)   // the normal window: stay open and say what happened
            {
                ev.Handled = true;
                MessageBox.Show("Something unexpected went wrong, but PatchSync is still open.\n\n" + ev.Exception.Message + "\n\nDetails are in " + AppPaths.DataPath("PatchSync-error.log"), "PatchSync");
            }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => LogCrash(ev.ExceptionObject as Exception, "fatal");
        TaskScheduler.UnobservedTaskException += (_, ev) => { LogCrash(ev.Exception, "background"); ev.SetObserved(); };
        var i = Array.IndexOf(e.Args, "--only");
        var only = i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null;
        ThemeManager.Initialize();
        Branding.Load();
        Updater.CleanupOld();
        if (e.Args.Contains("--install-machine")) { Shutdown(Installer.InstallForAllUsers(e.Args.Contains("--airgap"))); return; }
        if (e.Args.Contains("--uninstall")) { Shutdown(Installer.Uninstall()); return; }
        if (AppPaths.AirGapped && (e.Args.Contains("--update") || e.Args.Contains("--update-and-restart") || e.Args.Contains("--check") || e.Args.Contains("--auto")))
        { Shutdown(2); return; }   // air-gapped: nothing here may touch the network
        if (e.Args.Contains("--update-and-restart"))
        {
            await MainViewModel.RunUpdateAsync();
            Process.Start("explorer.exe", "\"" + AppPaths.ExePath + "\"");   // explorer starts it without the elevation
            Shutdown(0);
            return;
        }
        if (Installer.ShouldUpgradeExisting(e.Args) && UpgradeExisting()) return;
        if (Installer.ShouldOffer(e.Args) && OfferInstall()) return;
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
        Branding.RefreshShortcutIcons();
        try { new MainWindow().Show(); }
        catch (Exception ex)
        {
            // Make start-up failures visible instead of the app silently vanishing.
            File.WriteAllText(AppPaths.DataPath("PatchSync-crash.log"), ex.ToString());
            MessageBox.Show(ex.Message, "PatchSync could not start");
            Shutdown(1);
        }
    }
}



