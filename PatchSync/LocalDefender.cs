using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PatchSync;

/// <summary>Microsoft Defender's definitions on the air-gapped PC: what is installed, what the repository holds (mpam-fe.exe), and installing the newer one.</summary>
public static class LocalDefender
{
    const string Key = @"SOFTWARE\Microsoft\Windows Defender\Signature Updates";

    /// <summary>The definition version Windows reports, and when it was applied; null when Defender's record is not there.</summary>
    public static (Version Version, DateTime? Applied)? Installed()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(Key);
            if (k?.GetValue("AVSignatureVersion") is not string v || !Version.TryParse(v, out var ver)) return null;
            DateTime? when = k.GetValue("AVSignatureApplied") is byte[] b && b.Length >= 8 ? DateTime.FromFileTime(BitConverter.ToInt64(b, 0)) : null;
            return (ver, when);
        }
        catch { return null; }
    }

    public static string? RepoFile(string repo)
    {
        var dir = Path.Combine(RepoLayout.LatestDir(repo), "Defender-Definitions");
        return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.exe").OrderByDescending(File.GetLastWriteTime).FirstOrDefault() : null;
    }

    public static Version? RepoVersion(string repo)
    {
        var f = RepoFile(repo);
        if (f is null) return null;
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(f);
            var m = Regex.Match(vi.ProductVersion ?? vi.FileVersion ?? "", @"\d+(\.\d+)+");
            return m.Success && Version.TryParse(m.Value, out var v) ? v : null;
        }
        catch { return null; }
    }

    public static bool RepoIsNewer(string repo) => RepoVersion(repo) is { } r && (Installed() is not { } i || r > i.Version);

    /// <summary>Runs the definitions installer from the repository (mpam-fe.exe, silent) with a UAC prompt. Returns its exit code, or null if the prompt was declined.</summary>
    public static async Task<int?> InstallAsync(string repo)
    {
        var f = RepoFile(repo) ?? throw new InvalidOperationException("The repository has no Defender definitions file. Import a transfer bundle that contains Defender-Definitions.");
        try
        {
            using var p = Process.Start(new ProcessStartInfo(f) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(f)! })!;
            await p.WaitForExitAsync();
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }
}
