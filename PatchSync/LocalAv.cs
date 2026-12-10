using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PatchSync;

/// <summary>
/// PatchSync's own private ClamAV on the air-gapped machine: installed from the repository (the transfer bundle) into the PatchSync data
/// folder, with the virus databases checked and installed alongside. It is used only by PatchSync's Scan button (no service, no right-click
/// entry, nothing else on the PC uses it); the sheep-dip kit remains the way to get ClamAV as a general scanner.
/// </summary>
public static class LocalAv
{
    /// <summary>How much older than the newest file the databases may be before scanning is refused (upgrading the AV is a Monday-morning job).</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromDays(7);

    /// <summary>The PatchSync data folder's ClamAV folder. (PATCHSYNC_CLAMDIR overrides it, for testing.)</summary>
    public static string Dir => Environment.GetEnvironmentVariable("PATCHSYNC_CLAMDIR") is { Length: > 0 } d ? d : Path.Combine(AppPaths.DataDir, "ClamAV");
    public static string ProgramDir => Path.Combine(Dir, "program");
    public static string DbDir => Path.Combine(Dir, "db");
    static string ScanExe => Path.Combine(ProgramDir, "clamscan.exe");

    sealed class State { public string Version { get; set; } = ""; public string InstalledAt { get; set; } = ""; public string InstalledBy { get; set; } = ""; }

    public static bool Installed => File.Exists(ScanExe) && DbDate(DbDir) is not null;

    static string? _version;
    /// <summary>The installed ClamAV program version, read from clamscan --version ("ClamAV 1.5.5/28206/...").</summary>
    public static string InstalledVersion
    {
        get
        {
            if (_version is not null) return _version;
            try
            {
                var psi = new ProcessStartInfo(ScanExe, "--version") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, WorkingDirectory = ProgramDir };
                using var p = Process.Start(psi)!;
                var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(15000);
                var m = Regex.Match(o, @"ClamAV\s+(\d+(\.\d+)+)");
                return _version = m.Success ? m.Groups[1].Value : "";
            }
            catch { return ""; }
        }
    }

    // ---- What the repository (the imported bundle) holds ----
    public static string? RepoZip(string repo)
    {
        var dir = Path.Combine(RepoLayout.LatestDir(repo), "ClamAV-Windows");
        if (!Directory.Exists(dir)) return null;
        return Directory.GetFiles(dir, "*.zip").OrderByDescending(f => VersionOf(f)).ThenByDescending(File.GetLastWriteTime).FirstOrDefault();
    }

    public static string RepoDbDir(string repo) => Path.Combine(RepoLayout.LatestDir(repo), "ClamAV-Databases", "db");

    public static Version VersionOf(string zipName)
    {
        var m = Regex.Match(Path.GetFileName(zipName), @"clamav-(\d+(\.\d+)+)", RegexOptions.IgnoreCase);
        return m.Success && Version.TryParse(m.Groups[1].Value, out var v) ? v : new Version(0, 0);
    }

    /// <summary>The build date of the newest database in a folder (read from the header of each .cvd/.cld file), or null if there are none.</summary>
    public static DateTime? DbDate(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        DateTime? best = null;
        foreach (var f in Directory.EnumerateFiles(dir).Where(f => f.EndsWith(".cvd", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cld", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var buf = new byte[512];
                using var fs = File.OpenRead(f);
                var n = fs.Read(buf, 0, buf.Length);
                var head = Encoding.ASCII.GetString(buf, 0, n);
                if (!head.StartsWith("ClamAV-VDB:")) continue;
                var stamp = head.Split(':')[1];                      // "08 Dec 2026 10-23 +0000"
                if (DateTimeOffset.TryParseExact(stamp, "dd MMM yyyy HH-mm zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto)
                    || DateTimeOffset.TryParseExact(stamp, "d MMM yyyy HH-mm zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out dto))
                {
                    var local = dto.LocalDateTime;
                    if (best is null || local > best) best = local;
                }
            }
            catch { }
        }
        return best;
    }

    public static string Describe()
    {
        if (!Installed) return "ClamAV is not installed on this PC yet";
        var d = DbDate(DbDir);
        return $"ClamAV {InstalledVersion}, databases dated {d:yyyy-MM-dd HH:mm}";
    }

    /// <summary>True when the repository has a newer ClamAV program or newer databases than the installed ones.</summary>
    public static bool RepoIsNewer(string repo)
    {
        var zip = RepoZip(repo); var db = DbDate(RepoDbDir(repo));
        if (zip is null && db is null) return false;
        if (!Installed) return true;
        if (zip is not null && Version.TryParse(InstalledVersion, out var have) && VersionOf(zip) > have) return true;
        return db is not null && db > DbDate(DbDir);
    }

    // ---- Install / upgrade ----
    static async Task<(int Code, string Out)> RunAsync(string exe, string args)
    {
        var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, ((await o) + (await e)).Trim());
    }

    /// <summary>Installs or upgrades PatchSync's ClamAV from the repository: the program (when the zip is newer) and the verified virus databases.</summary>
    public static async Task InstallFromRepoAsync(string repo, Action<string> log)
    {
        var zip = RepoZip(repo);
        var db = RepoDbDir(repo);
        var repoDb = DbDate(db);
        var haveProgram = File.Exists(ScanExe);
        if (zip is null && !haveProgram) throw new InvalidOperationException("The repository has no ClamAV for Windows zip. Import a transfer bundle that contains ClamAV-Windows first.");
        if (repoDb is null && DbDate(DbDir) is null) throw new InvalidOperationException("The repository has no ClamAV virus databases. Import a transfer bundle that contains ClamAV-Databases first.");
        Directory.CreateDirectory(Dir); Directory.CreateDirectory(DbDir);

        if (zip is not null && (!haveProgram || !Version.TryParse(InstalledVersion, out var have) || VersionOf(zip) > have))
        {
            log($"Installing ClamAV {VersionOf(zip)} from {Path.GetFileName(zip)} ...");
            var tmp = Path.Combine(Dir, "unpack-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                ZipFile.ExtractToDirectory(zip, tmp);
                var exe = Directory.EnumerateFiles(tmp, "clamscan.exe", SearchOption.AllDirectories).FirstOrDefault()
                    ?? throw new InvalidOperationException("clamscan.exe was not found inside " + Path.GetFileName(zip));
                if (Directory.Exists(ProgramDir)) Directory.Delete(ProgramDir, true);
                Directory.Move(Path.GetDirectoryName(exe)!, ProgramDir);
            }
            finally { try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { } }
            _version = null;
        }

        if (repoDb is not null && (DbDate(DbDir) is not { } cur || repoDb > cur))
        {
            log($"Verifying and installing the virus databases dated {repoDb:yyyy-MM-dd HH:mm} ...");
            await InstallDatabasesAsync(repo, db, log);
        }
        _version = null;
        log("ClamAV is ready: " + Describe());
    }

    static async Task InstallDatabasesAsync(string repo, string srcDir, Action<string> log)
    {
        var sigtool = Path.Combine(ProgramDir, "sigtool.exe");
        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Manifest.Load(RepoLayout.LatestDir(repo)).Entries.TryGetValue("ClamAV-Databases", out var me))
            foreach (var f in me.Files) expected[Path.GetFileName(f.File)] = f.SHA256;

        async Task<(bool Ok, int Version)> Info(string file)
        {
            var r = await RunAsync(sigtool, $"--info \"{file}\"");
            var m = Regex.Match(r.Out, @"Version:\s*(\d+)");
            return (r.Out.Contains("Verification OK"), m.Success ? int.Parse(m.Groups[1].Value) : -1);
        }
        bool IsDb(string f, string n) => Path.GetFileName(f).Equals(n + ".cvd", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f).Equals(n + ".cld", StringComparison.OrdinalIgnoreCase);

        var plan = new List<(string Name, string Src, int NewV, int OldV)>();
        foreach (var n in new[] { "main", "daily", "bytecode" })
        {
            var src = Directory.GetFiles(srcDir).Where(f => IsDb(f, n)).OrderBy(f => f).FirstOrDefault()
                ?? throw new InvalidOperationException($"Missing {n}.cvd / {n}.cld in the repository's ClamAV-Databases.");
            var nw = await Info(src);   // ClamAV's own signature check
            if (!nw.Ok) throw new InvalidOperationException($"{Path.GetFileName(src)} failed ClamAV's own signature verification; it was not installed.");
            if (expected.TryGetValue(Path.GetFileName(src), out var want))
            {
                await using var fs = File.OpenRead(src);
                if (!Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(fs)).Equals(want, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"{Path.GetFileName(src)} does not match the SHA256 in the repository's manifest; it was not installed.");
            }
            var curV = -1;
            foreach (var c in Directory.GetFiles(DbDir).Where(f => IsDb(f, n))) curV = Math.Max(curV, (await Info(c)).Version);
            if (nw.Version < curV) throw new InvalidOperationException($"{Path.GetFileName(src)} is version {nw.Version} but version {curV} is installed; not downgrading.");
            plan.Add((n, src, nw.Version, curV));
        }
        foreach (var p in plan)
        {
            if (p.NewV == p.OldV) { log($"{p.Name}: already at version {p.NewV}"); continue; }
            var dest = Path.Combine(DbDir, Path.GetFileName(p.Src));
            File.Copy(p.Src, dest + ".new", true);
            foreach (var old in Directory.GetFiles(DbDir).Where(f => IsDb(f, p.Name))) File.Delete(old);
            File.Move(dest + ".new", dest, true);
            log($"{p.Name}: {p.OldV} -> {p.NewV}");
        }
    }

    public sealed record ScanResult(bool Clean, bool Error, string Note, string? Engine = null);

    /// <summary>
    /// Scans several folders in one clamscan run (loading the signature databases takes a minute, so once is much quicker than per package)
    /// and sorts what it reports back to the folder each file was in.
    /// </summary>
    /// <summary>Files bigger than this are not given to ClamAV: on Windows it cannot read the properties of files over about 4 GB ("Can't fstat descriptor"),
    /// which makes clamscan fail for the whole run, and it will not scan past 2 GB anyway. They are reported as "not fully checked" instead.</summary>
    const long MaxClamBytes = 2047L * 1024 * 1024;

    // POSIX extended regex escaping for clamscan's --exclude
    static string ExcludeRegex(string path) => "^" + Regex.Replace(path, @"([\\.^$*+?()\[\]{}|])", @"\$1") + "$";

    public sealed record ScanProgress(string Folder, int FolderDone, int FolderTotal, int Done, int Total, long BytesDone, long BytesTotal, string Current);

    public static async Task<Dictionary<string, ScanResult>> ScanAsync(IReadOnlyList<string> folders, Action<string> log, Action<ScanProgress>? progress, CancellationToken ct)
    {
        // what is on disk, so progress can be shown as files and bytes done (clamscan lists one line per top-level file)
        // one spelling of each folder (full path, backslashes) is used for enumerating, for clamscan and for matching what it prints
        var roots = folders.ToDictionary(f => f, f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f)), StringComparer.OrdinalIgnoreCase);
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var folderTotal = folders.ToDictionary(f => f, f => 0, StringComparer.OrdinalIgnoreCase);
        var folderDone = folders.ToDictionary(f => f, f => 0, StringComparer.OrdinalIgnoreCase);
        foreach (var f in folders.Where(Directory.Exists))
            foreach (var file in Directory.EnumerateFiles(roots[f], "*", SearchOption.AllDirectories)) { sizes[file] = new FileInfo(file).Length; folderTotal[f]++; }
        long bytesTotal = sizes.Values.Sum(), bytesDone = 0; int total = sizes.Count, done = 0;

        var psi = new ProcessStartInfo(ScanExe)
        {
            WorkingDirectory = ProgramDir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in new[]
        {
            "--database=" + DbDir, "--recursive",
            // the defaults silently skip files over 100 MB; allow the largest clamscan accepts and report anything it still cannot scan
            "--max-filesize=2047M", "--max-scansize=4000M", "--max-scantime=3600000", "--alert-exceeds-max=yes",
        }) psi.ArgumentList.Add(a);
        var tooBig = sizes.Where(kv => kv.Value > MaxClamBytes).Select(kv => kv.Key).ToList();
        foreach (var b in tooBig) { psi.ArgumentList.Add("--exclude=" + ExcludeRegex(b)); total--; bytesTotal -= sizes[b]; foreach (var f in folders) if (b.StartsWith(roots[f] + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) folderTotal[f]--; }
        foreach (var f in folders) psi.ArgumentList.Add(roots[f]);
        if (tooBig.Count > 0) log($"Over 2 GB, which ClamAV cannot scan on Windows, so Microsoft Defender will scan these afterwards: {string.Join(", ", tooBig.Select(Path.GetFileName))}");

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("clamscan could not be started");
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var errTask = p.StandardError.ReadToEndAsync(CancellationToken.None);

        string? Owner(string line)
        {
            var path = line.Contains(": ") ? line[..line.LastIndexOf(": ", StringComparison.Ordinal)] : line;
            foreach (var f in folders)
            {
                var root = roots[f];
                if (path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || path.Equals(root, StringComparison.OrdinalIgnoreCase)) return f;
            }
            return null;
        }

        // clamscan prints "<file>: OK" (or "<signature> FOUND" / ERROR) as each file finishes: that is the progress
        var lines = new List<string>();
        string? ln;
        while ((ln = await p.StandardOutput.ReadLineAsync(CancellationToken.None)) is not null)
        {
            ln = ln.Trim();
            if (ln.Length == 0) continue;
            lines.Add(ln);
            var sep = ln.LastIndexOf(": ", StringComparison.Ordinal);
            if (sep <= 0 || !(ln.EndsWith(": OK") || ln.EndsWith("FOUND") || ln.EndsWith("ERROR") || ln.EndsWith("Empty file"))) continue;
            var path = ln[..sep];
            done++;
            if (sizes.TryGetValue(path, out var sz)) bytesDone += sz;
            var owner = Owner(ln);
            if (owner is not null) folderDone[owner]++;
            progress?.Invoke(new ScanProgress(owner ?? "", owner is null ? 0 : folderDone[owner], owner is null ? 0 : folderTotal[owner], done, total, bytesDone, bytesTotal, Path.GetFileName(path)));
        }
        await p.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        var stderr = (await errTask).Trim();
        var stdout = string.Join("\n", lines);

        // "Heuristics.Limits.Exceeded.*" and "Heuristics.Encrypted.*" are ClamAV saying it could not look at everything (too deep, too big, locked),
        // not that it found something: they are reported as "not fully checked", never as an infection.
        static bool Incomplete(string l) => l.Contains("Heuristics.Limits.Exceeded", StringComparison.OrdinalIgnoreCase) || l.Contains("Heuristics.Encrypted", StringComparison.OrdinalIgnoreCase) || l.Contains(": DefenderFailed:");
        var found = lines.Where(l => l.EndsWith("FOUND") && !Incomplete(l)).ToList();
        var incomplete = lines.Where(l => l.EndsWith("FOUND") && Incomplete(l)).ToList();
        var errors = lines.Where(l => l.EndsWith("ERROR") || l.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase)).ToList();
        var summaryErrors = lines.Select(l => Regex.Match(l, @"Total errors:\s*(\d+)")).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).FirstOrDefault();
        var result = new Dictionary<string, ScanResult>(StringComparer.OrdinalIgnoreCase);

        if (p.ExitCode is not (0 or 1))   // clamscan itself failed: nothing can be trusted
        {
            var why = stderr.Length > 0 ? stderr : string.Join(" ", lines.Take(3));
            var note = "The scan could not finish: " + (why.Length > 300 ? why[..300] : why);
            foreach (var f in folders) result[f] = new ScanResult(false, true, note);
            return result;
        }

        // files too big for ClamAV on Windows: Microsoft Defender scans them instead
        var defenderOk = new List<string>();
        var shownDone = 0;
        foreach (var b in tooBig)
        {
            ct.ThrowIfCancellationRequested();
            log($"Scanning {Path.GetFileName(b)} ({DirectClient.FormatSize(sizes[b])}) with Microsoft Defender, as it is too big for ClamAV ...");
            var owner = Owner(b);
            progress?.Invoke(new ScanProgress(owner ?? "", 0, 0, ++shownDone, tooBig.Count, 0, 0, "Microsoft Defender: " + Path.GetFileName(b)));
            var r = await LocalDefender.ScanFileAsync(b, ct);
            if (r.Status == "Clean") defenderOk.Add(b);
            else if (r.Status == "Infected") found.Add($"{b}: {r.Note} FOUND");
            else incomplete.Add($"{b}: DefenderFailed:{r.Note.Replace(": ", " - ")} FOUND");
        }

        foreach (var f in folders)
        {
            var mine = found.Where(l => Owner(l) == f).ToList();
            var myErr = errors.Where(l => Owner(l) == f).ToList();
            if (mine.Count > 0) result[f] = new ScanResult(false, false, string.Join("; ", mine.Take(5).Select(l => l.Replace(roots[f], "").TrimStart('\\'))) + (mine.Count > 5 ? $" (+{mine.Count - 5} more)" : ""));
            else if (incomplete.Any(l => Owner(l) == f))
            {
                var l = incomplete.First(l => Owner(l) == f);
                var sig = l[(l.LastIndexOf(": ", StringComparison.Ordinal) + 2)..].Replace(" FOUND", "");
                var why = sig.StartsWith("DefenderFailed:") ? $"it is over the 2 GB ClamAV can scan on Windows, and Microsoft Defender could not scan it ({sig["DefenderFailed:".Length..]})"
                    : sig.Contains("MaxRecursion") ? "archives inside it are nested deeper than ClamAV's limit"
                    : sig.Contains("MaxFileSize") || sig.Contains("MaxScanSize") ? "it is bigger than the 2 GB ClamAV can scan on Windows"
                    : sig.Contains("MaxScanTime") ? "ClamAV ran out of time on it"
                    : sig.Contains("MaxFiles") ? "it holds more files than ClamAV's limit"
                    : sig.Contains("Encrypted") ? "it is encrypted or password-protected" : "it hit a ClamAV limit";
                var shown = l[..l.LastIndexOf(": ", StringComparison.Ordinal)].Replace(roots[f], "").TrimStart('\\');
                result[f] = new ScanResult(false, true, $"Not fully checked: {shown}: {why} ({sig}). ClamAV found no threat in what it could scan; this is not a virus detection.");
            }
            else if (myErr.Count > 0) result[f] = new ScanResult(false, true, "Some files could not be scanned: " + myErr[0]);
            else
            {
                var viaDefender = defenderOk.Where(b => Owner(b) == f).Select(Path.GetFileName).ToList();
                result[f] = new ScanResult(true, false, "No threats found" + (viaDefender.Count > 0 ? $" (over 2 GB, so scanned by Microsoft Defender instead of ClamAV: {string.Join(", ", viaDefender)})" : ""));
            }
        }
        // errors clamscan did not tie to a folder (or only a count): do not call anything clean on that basis
        if (summaryErrors > 0 && errors.Count(l => Owner(l) is not null) < summaryErrors)
            foreach (var f in folders.Where(f => result[f].Clean)) result[f] = new ScanResult(false, true, $"clamscan reported {summaryErrors} error(s) it could not tie to a package; see its log");
        if (stderr.Length > 0) log("clamscan: " + (stderr.Length > 400 ? stderr[..400] : stderr));
        return result;
    }

    /// <summary>The scan result for one file: "Clean", "Infected" (with the signature) or "NotChecked" (with the reason).</summary>
    public sealed record FileScan(string Status, string Note);

    /// <summary>
    /// Scans individual files and reports each one. A file only counts as clean when clamscan printed "OK" for it; anything it
    /// could not open, could not decrypt, or stopped scanning because of a limit is NotChecked, with the reason.
    /// </summary>
    public static async Task<Dictionary<string, FileScan>> ScanFilesAsync(IReadOnlyList<string> files, Action<int, int, string>? progress, CancellationToken ct)
    {
        var result = new Dictionary<string, FileScan>(StringComparer.OrdinalIgnoreCase);
        var done = 0;
        // files too big for ClamAV on Windows go to Microsoft Defender instead (below)
        var big = files.Where(f => { try { return new FileInfo(f).Length > MaxClamBytes; } catch { return false; } }).ToList();
        var forClam = files.Where(f => !big.Contains(f)).ToList();
        // clamscan takes the files on its command line, which Windows limits to about 32,000 characters: split very long lists
        var chunks = new List<List<string>>(); var cur = new List<string>(); var len = 0;
        foreach (var f in forClam) { if (len + f.Length + 3 > 24000 && cur.Count > 0) { chunks.Add(cur); cur = new(); len = 0; } cur.Add(f); len += f.Length + 3; }
        if (cur.Count > 0) chunks.Add(cur);

        foreach (var chunk in chunks)
        {
            var psi = new ProcessStartInfo(ScanExe)
            {
                WorkingDirectory = ProgramDir, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (var a in new[]
            {
                "--database=" + DbDir, "--max-filesize=2047M", "--max-scansize=4000M", "--max-scantime=3600000",
                "--alert-exceeds-max=yes", "--alert-encrypted=yes",
            }) psi.ArgumentList.Add(a);
            foreach (var f in chunk) psi.ArgumentList.Add(f);

            using var p = Process.Start(psi) ?? throw new InvalidOperationException("clamscan could not be started");
            using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
            var errTask = p.StandardError.ReadToEndAsync(CancellationToken.None);
            string? ln;
            while ((ln = await p.StandardOutput.ReadLineAsync(CancellationToken.None)) is not null)
            {
                ln = ln.Trim();
                var sep = ln.LastIndexOf(": ", StringComparison.Ordinal);
                if (sep <= 0) continue;
                var path = ln[..sep]; var what = ln[(sep + 2)..];
                FileScan? r = null;
                if (what == "OK" || what == "Empty file") r = new FileScan("Clean", what == "OK" ? "" : "Empty file");
                else if (what.EndsWith(" FOUND"))
                {
                    var sig = what[..^6];
                    if (sig.Contains("Encrypted", StringComparison.OrdinalIgnoreCase)) r = new FileScan("NotChecked", "Encrypted or password-protected: its contents could not be checked (" + sig + ")");
                    else if (sig.Contains("Limits.Exceeded", StringComparison.OrdinalIgnoreCase)) r = new FileScan("NotChecked", "Too large or too complex to scan completely (" + sig + ")");
                    else r = new FileScan("Infected", sig);
                }
                else if (what.EndsWith(" ERROR") || what.EndsWith("ERROR")) r = new FileScan("NotChecked", "ClamAV could not scan it: " + what.Replace(" ERROR", "").Trim());
                if (r is null) continue;
                result[path] = r; done++;
                progress?.Invoke(done, files.Count, Path.GetFileName(path));
            }
            await p.WaitForExitAsync(CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            if (p.ExitCode is not (0 or 1))
            {
                var why = (await errTask).Trim();
                foreach (var f in chunk.Where(f => !result.ContainsKey(f))) result[f] = new FileScan("NotChecked", "The scan could not finish: " + (why.Length > 200 ? why[..200] : why));
            }
        }
        foreach (var b in big)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(done, files.Count, "Microsoft Defender: " + Path.GetFileName(b));
            result[b] = await LocalDefender.ScanFileAsync(b, ct);
            done++;
            progress?.Invoke(done, files.Count, Path.GetFileName(b));
        }
        return result;
    }
}
