using System.Security.Principal;

namespace PatchSync;

public enum InstallKind { Portable, User, Machine }

/// <summary>
/// Where the app lives and where its writable data (config.json, repository, logs, branding) goes.
/// Portable: run from wherever it was downloaded, data beside the exe.
/// User: %LOCALAPPDATA%\Programs\PatchSync, data beside the exe.
/// Machine: C:\Program Files\PatchSync for the exe, C:\ProgramData\PatchSync for the data (Program Files is not writable by normal users).
/// </summary>
public static class AppPaths
{
    static string Norm(string p) => Path.GetFullPath(p).TrimEnd('\\');

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "PatchSync.exe");
    public static string ExeDir => Norm(AppContext.BaseDirectory);

    public static string UserInstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "PatchSync");
    public static string MachineInstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PatchSync");
    public static string MachineDataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PatchSync");
    public static string UserSettingsDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PatchSync");

    public static InstallKind Kind
    {
        get
        {
            var here = ExeDir;
            if (string.Equals(here, Norm(MachineInstallDir), StringComparison.OrdinalIgnoreCase)) return InstallKind.Machine;
            if (string.Equals(here, Norm(UserInstallDir), StringComparison.OrdinalIgnoreCase)) return InstallKind.User;
            return InstallKind.Portable;
        }
    }

    /// <summary>
    /// Air-gapped mode: an empty airgap.txt in the data folder (or beside the exe) switches off everything that needs the internet and
    /// removes those buttons. The install window writes it when "air-gapped" is ticked; a transfer bundle carries one beside PatchSync.exe.
    /// </summary>
    public static bool AirGapped { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "airgap.txt"))
        || File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PatchSync", "airgap.txt"));

    /// <summary>A folder for scratch files that always exists: the user's Temp folder, or if that is missing and cannot be created, a Temp folder under the shared data folder.</summary>
    public static string TempDir
    {
        get
        {
            try { var t = Path.GetTempPath(); Directory.CreateDirectory(t); return t; }
            catch { var f = Path.Combine(MachineDataDir, "Temp"); try { Directory.CreateDirectory(f); } catch { } return f; }
        }
    }
    public static string DataDir => Kind == InstallKind.Machine ? MachineDataDir : ExeDir;

    public static string DataPath(string file)
    {
        var dir = DataDir;
        try { Directory.CreateDirectory(dir); } catch { /* reported when the file itself cannot be written */ }
        return Path.Combine(dir, file);
    }

    public static bool IsAdmin
    {
        get { using var id = WindowsIdentity.GetCurrent(); return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
    }
}
