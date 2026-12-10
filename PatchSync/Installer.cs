using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace PatchSync;

/// <summary>Copies PatchSync into a sensible app folder, for the current user or for all users, and removes it again.</summary>
public static class Installer
{
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PatchSync";
    static string DeclinedFile => Path.Combine(AppPaths.UserSettingsDir, "install.json");

    /// <summary>Offer to install when a downloaded (portable) copy is opened normally.</summary>
    public static bool ShouldOffer(string[] args)
    {
        if (args.Length > 0 || AppPaths.Kind != InstallKind.Portable) return false;
        if (File.Exists(Path.Combine(AppPaths.ExeDir, "portable.txt"))) return false;   // marker: keep running from here
        return !File.Exists(DeclinedFile);
    }

    public static void RememberRunFromHere()
    {
        try { Directory.CreateDirectory(AppPaths.UserSettingsDir); File.WriteAllText(DeclinedFile, "{ \"RunFromHere\": true }"); } catch { }
    }

    /// <summary>Installs for the current user; returns the path of the installed exe.</summary>
    public static string InstallForUser(bool airGap = false) =>
        CopyPayload(AppPaths.UserInstallDir, AppPaths.UserInstallDir, machine: false, airGap);

    /// <summary>Runs in an elevated copy of the app (--install-machine). Returns 0 on success.</summary>
    public static int InstallForAllUsers(bool airGap = false)
    {
        try { CopyPayload(AppPaths.MachineInstallDir, AppPaths.MachineDataDir, machine: true, airGap); return 0; }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "PatchSync-install.log"), ex.ToString()); } catch { }
            return 1;
        }
    }

    /// <summary>Starts this exe again with a UAC prompt. Returns the exit code, or null if the prompt was declined.</summary>
    public static int? RunElevated(string argument) => RunElevatedExe(AppPaths.ExePath, argument);

    /// <summary>Starts the given PatchSync.exe (for example the newer one from a bundle) with a UAC prompt.</summary>
    public static int? RunElevatedExe(string exe, string argument)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, argument) { UseShellExecute = true, Verb = "runas" });
            p!.WaitForExit();
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }   // user said No at the UAC prompt
    }

    static string CopyPayload(string installDir, string dataDir, bool machine, bool airGap)
    {
        var source = AppPaths.ExePath;
        var sourceDir = AppPaths.ExeDir;
        Directory.CreateDirectory(installDir);
        var target = Path.Combine(installDir, "PatchSync.exe");

        if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(target))   // an older copy may be running: Windows lets us rename it out of the way
            {
                var old = target + ".old";
                if (File.Exists(old)) File.Delete(old);
                File.Move(target, old);
            }
            File.Copy(source, target, true);
        }

        // Bring the user's existing settings along, without overwriting settings already in the install.
        Directory.CreateDirectory(dataDir);
        foreach (var name in new[] { "config.json", "branding.json" })
        {
            var from = Path.Combine(sourceDir, name); var to = Path.Combine(dataDir, name);
            if (File.Exists(from) && !File.Exists(to) && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) File.Copy(from, to);
        }
        CopyBrandingLogo(sourceDir, dataDir);
        // A transfer bundle unzipped beside this exe carries branding and Office config files in a Settings folder: take the newer ones.
        var settings = Path.Combine(sourceDir, "Settings");
        if (Directory.Exists(settings))
            foreach (var f in Directory.GetFiles(settings))
            {
                try { BundleService.ApplySettingsFile(Path.GetFileName(f), File.ReadAllBytes(f), File.GetLastWriteTime(f), dataDir); } catch { }
            }
        // Air-gapped PC: the marker lives in the data folder, so every user of this PC gets the stripped-down program.
        if (airGap || File.Exists(Path.Combine(sourceDir, "airgap.txt")))
            File.WriteAllText(Path.Combine(dataDir, "airgap.txt"), "Air-gapped PC: this file switches PatchSync to air-gapped mode. Delete it to switch the download features back on.\r\n");

        if (machine)   // all users may change the shared config and repository
            Run("icacls.exe", $"\"{dataDir}\" /grant *S-1-5-32-545:(OI)(CI)M /T /Q");

        CreateShortcut(target, installDir, machine);
        WriteUninstallEntry(target, installDir, machine);
        return target;
    }

    static void CopyBrandingLogo(string fromDir, string toDir)
    {
        try
        {
            var b = Path.Combine(fromDir, "branding.json");
            if (!File.Exists(b)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(b));
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!prop.Name.Equals("LogoFile", StringComparison.OrdinalIgnoreCase)) continue;
                var rel = prop.Value.GetString();
                if (string.IsNullOrWhiteSpace(rel) || Path.IsPathRooted(rel)) continue;
                var from = Path.Combine(fromDir, rel); var to = Path.Combine(toDir, rel);
                if (File.Exists(from) && !File.Exists(to)) { Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(from, to); }
            }
        }
        catch { /* branding is optional */ }
    }

    static string ShortcutPath(bool machine) => Path.Combine(
        Environment.GetFolderPath(machine ? Environment.SpecialFolder.CommonPrograms : Environment.SpecialFolder.Programs), "PatchSync.lnk");

    static void CreateShortcut(string exe, string dir, bool machine)
    {
        try
        {
            var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic sc = ((dynamic)shell).CreateShortcut(ShortcutPath(machine));
            sc.TargetPath = exe; sc.WorkingDirectory = dir; sc.IconLocation = exe; sc.Description = "Offline patch repository builder";
            sc.Save();
        }
        catch { /* a missing Start menu entry is not worth failing the install for */ }
    }

    static void WriteUninstallEntry(string exe, string dir, bool machine)
    {
        try
        {
            using var key = (machine ? Registry.LocalMachine : Registry.CurrentUser).CreateSubKey(UninstallKey);
            key.SetValue("DisplayName", "PatchSync");
            key.SetValue("DisplayVersion", Updater.Current.ToString());
            key.SetValue("Publisher", "Abbserv.com");
            key.SetValue("InstallLocation", dir);
            key.SetValue("DisplayIcon", exe);
            key.SetValue("UninstallString", $"\"{exe}\" --uninstall");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        catch { }
    }

    static void Run(string file, string args)
    {
        try { using var p = Process.Start(new ProcessStartInfo(file, args) { CreateNoWindow = true, UseShellExecute = false }); p?.WaitForExit(30000); } catch { }
    }

    /// <summary>Removes the program, Start menu entry and uninstall entry. The config, repository and branding are left in place.</summary>
    public static int Uninstall()
    {
        var machine = AppPaths.Kind == InstallKind.Machine;
        if (AppPaths.Kind == InstallKind.Portable) { System.Windows.MessageBox.Show("This copy of PatchSync is not installed, so there is nothing to uninstall. Just delete the file."); return 0; }
        if (machine && !AppPaths.IsAdmin) return RunElevated("--uninstall") ?? 1;

        var data = AppPaths.DataDir;
        var answer = System.Windows.MessageBox.Show(
            $"Remove PatchSync?\n\nYour settings, branding and downloaded repository in\n{data}\nare left where they are. Delete that folder yourself if you no longer need it.",
            "Uninstall PatchSync", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question);
        if (answer != System.Windows.MessageBoxResult.Yes) return 0;

        try { File.Delete(ShortcutPath(machine)); } catch { }
        try { (machine ? Registry.LocalMachine : Registry.CurrentUser).DeleteSubKeyTree(UninstallKey, false); } catch { }
        // The running exe cannot delete itself: a hidden helper removes it a moment after we exit.
        var exe = AppPaths.ExePath;
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 >nul & del /f /q \"{exe}\" \"{exe}.old\"") { CreateNoWindow = true, UseShellExecute = false });
        return 0;
    }
}
