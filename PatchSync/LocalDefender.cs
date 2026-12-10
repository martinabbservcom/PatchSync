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

    /// <summary>The scanner command-line tool that ships with Windows (the newest platform copy, else the one in Program Files).</summary>
    public static string? MpCmdRun()
    {
        try
        {
            var platform = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows Defender", "Platform");
            var cur = Path.Combine(platform, "CurrentVersion", "MpCmdRun.exe");
            if (File.Exists(cur)) return cur;
            if (Directory.Exists(platform))
            {
                var newest = Directory.GetDirectories(platform).Select(d => Path.Combine(d, "MpCmdRun.exe")).Where(File.Exists).OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (newest is not null) return newest;
            }
        }
        catch { }
        var pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
        return File.Exists(pf) ? pf : null;
    }

    /// <summary>
    /// Scans one file with Microsoft Defender (used for files too big for ClamAV on Windows). Detection only: nothing is removed or quarantined.
    /// Clean only when Defender says "found no threats"; anything it cannot do is NotChecked with the reason.
    /// </summary>
    public static async Task<LocalAv.FileScan> ScanFileAsync(string path, CancellationToken ct, string cleanNote = "Scanned by Microsoft Defender (too big for ClamAV)")
    {
        var exe = MpCmdRun();
        if (exe is null) return new LocalAv.FileScan("NotChecked", "Microsoft Defender's scanner (MpCmdRun.exe) was not found");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        // Defender rejects forward-slash paths, so the path is always given in Windows form
        foreach (var a in new[] { "-Scan", "-ScanType", "3", "-File", Path.GetFullPath(path), "-DisableRemediation" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Microsoft Defender's scanner could not be started");
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var errTask = p.StandardError.ReadToEndAsync(CancellationToken.None);
        var text = await p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        await p.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        text += "\n" + await errTask;
        if (Regex.IsMatch(text, @"found no threats", RegexOptions.IgnoreCase) && p.ExitCode == 0)
            return new LocalAv.FileScan("Clean", cleanNote);
        var m = Regex.Match(text, @"found (\d+) threats?", RegexOptions.IgnoreCase);
        if (m.Success && m.Groups[1].Value != "0")
        {
            var names = Regex.Matches(text, @"^\s*Threat\s*:\s*(.+?)\s*$", RegexOptions.Multiline).Select(x => x.Groups[1].Value).Distinct().ToList();
            return new LocalAv.FileScan("Infected", "Microsoft Defender: " + (names.Count > 0 ? string.Join(", ", names) : "threat found"));
        }
        var why = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("[Failed]", StringComparison.OrdinalIgnoreCase) || l.Contains("Failed with", StringComparison.OrdinalIgnoreCase))
                  ?? $"exit code {p.ExitCode}";
        return new LocalAv.FileScan("NotChecked", why.Replace(": ", " - "));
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
