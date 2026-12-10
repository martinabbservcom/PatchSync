using System.Diagnostics;
using System.Security.Cryptography;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PatchSync;

public sealed class PatchService
{
    readonly CatalogClient _catalog = new();
    public string RepositoryPath { get; set; }
    public Action<string> Log { get; set; } = _ => { };

    public PatchService(string repositoryPath) => RepositoryPath = repositoryPath;

    string MonthDir(string month) => Path.Combine(RepositoryPath, month);

    /// <summary>Looks the package up in the catalog for the month and sets the status light.</summary>
    public async Task CheckAsync(PatchRow row, string month, CancellationToken ct = default)
    {
        row.LastChecked = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        if (row.IsClam) { await CheckClamAsync(row); return; }
        if (row.IsOffice) { CheckOffice(row); return; }
        if (row.IsManual) { await CheckManualAsync(row, ct); return; }
        if (row.IsUrl || row.IsWeb) { await CheckUrlAsync(row, ct); return; }
        try
        {
            var manifest = Manifest.Load(MonthDir(month));
            manifest.Entries.TryGetValue(row.Name, out var have);
            row.RepoKb = have?.KB ?? "";
            ShowIntegrity(row, have);

            var hit = await FindAsync(row, month, ct);
            if (hit is null)
            {
                row.CatalogId = null; row.LatestTitle = ""; row.LatestKb = ""; row.Size = "";
                row.Status = PatchStatus.NotPublished;
                row.StatusText = have is null ? $"No {month} update published yet" : "Downloaded (no longer listed)";
                return;
            }
            row.CatalogId = hit.Id;
            row.LatestTitle = hit.Title;
            row.LatestKb = Regex.Match(hit.Title, @"KB\d+").Value;
            row.Size = hit.Size;

            if (have is not null && have.KB == row.LatestKb)
            { row.Status = PatchStatus.UpToDate; row.StatusText = "Up to date"; }
            else
            { row.Status = PatchStatus.UpdateAvailable; row.StatusText = have is null ? "New - not downloaded" : "Newer version available"; }
        }
        catch (OperationCanceledException)
        {
            row.Status = PatchStatus.Unchecked; row.StatusText = "Check stopped";
            Log($"[{row.Name}] stopped");
            throw;
        }
        catch (Exception ex)
        {
            row.Status = PatchStatus.Error; row.StatusText = "Check failed";
            Log($"[{row.Name}] check failed: {ex.Message}");
        }
    }

    // ---- Integrity: compare downloaded files with a hash the vendor published (or one the user pasted) ----
    static void ShowIntegrity(PatchRow row, ManifestEntry? e)
    {
        if (row.IsClam) { row.Integrity = ""; row.IntegrityText = "Not applicable to the ClamAV databases"; return; }
        row.Integrity = e is null ? "" : (e.Integrity.Length > 0 ? e.Integrity : "NoHash");
        row.IntegrityText = e is null ? "Not downloaded yet"
            : e.IntegrityNote.Length > 0 ? e.IntegrityNote
            : "No published hash found - paste one into the form to check this download";
    }

    /// <summary>Hashes every file of the entry and compares with the expected hash. Never deletes anything; the result is stored on the entry.</summary>
    async Task VerifyIntegrityAsync(PatchRow row, string root, ManifestEntry entry, CancellationToken ct)
    {
        entry.Integrity = ""; entry.IntegrityNote = "";
        var dir = Path.Combine(root, entry.Folder);
        var paths = entry.Files.Select(f => (name: f.File, path: Path.Combine(dir, f.File))).ToList();
        var missing = paths.FirstOrDefault(p => !File.Exists(p.path));
        if (missing.name is not null) { entry.Integrity = "Failed"; entry.IntegrityNote = $"{missing.name} is missing from the repository"; return; }

        try
        {
            var pasted = Integrity.Clean(row.ExpectedHash);
            if (!string.IsNullOrWhiteSpace(row.ExpectedHash) && pasted is null)
            { entry.IntegrityNote = "The pasted hash is not valid - it must be 32, 40, 64 or 128 hex characters (MD5, SHA-1, SHA-256, SHA-512)"; return; }

            if (pasted is not null)
            {
                var algo = Integrity.AlgorithmName(pasted.Length);
                foreach (var p in paths)
                    if (string.Equals(await Integrity.ComputeAsync(p.path, pasted.Length, ct), pasted, StringComparison.OrdinalIgnoreCase))
                    { entry.Integrity = "Verified"; entry.IntegrityNote = $"{algo} of {p.name} matches the hash you pasted"; return; }
                entry.Integrity = "Failed"; entry.IntegrityNote = $"{algo} does not match the hash you pasted - wrong hash for this version, or the file is not genuine";
                return;
            }

            string? text = null; string source;
            if (!string.IsNullOrWhiteSpace(row.HashUrl))
            {
                try { text = await _direct.GetStringAsync(row.HashUrl, ct); }
                catch (Exception ex) { entry.IntegrityNote = "Could not read the checksum page: " + ex.Message; return; }
                source = "the vendor's checksum page";
            }
            else if (row.IsCatalog) source = "the hash in the Microsoft Update Catalog file name";
            else return;

            int verified = 0, unknown = 0; string algoUsed = "";
            foreach (var p in paths)
            {
                var expected = text is not null ? Integrity.FindHash(text, p.name) : Integrity.FromCatalogFileName(p.name);
                if (expected is null) { unknown++; continue; }
                algoUsed = Integrity.AlgorithmName(expected.Length);
                var actual = await Integrity.ComputeAsync(p.path, expected.Length, ct);
                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                { entry.Integrity = "Failed"; entry.IntegrityNote = $"{algoUsed} of {p.name} does not match {source}"; return; }
                verified++;
            }
            if (verified > 0 && unknown == 0) { entry.Integrity = "Verified"; entry.IntegrityNote = $"{algoUsed} matches {source}"; }
            else if (verified > 0) entry.IntegrityNote = $"{verified} file(s) match {source}; {unknown} had no published hash";
            else entry.IntegrityNote = text is not null ? "No hash for this file was found on the checksum page" : "";
        }
        catch (Exception ex) { entry.IntegrityNote = "Integrity check could not run: " + ex.Message; }
    }

    // ---- Air-gapped side: no network, just what the imported bundle left in the repository ----
    /// <summary>The manifest folder and entry for a row: the newest month that has it (catalog rows), or Latest.</summary>
    public (string Dir, ManifestEntry Entry)? FindEntry(PatchRow row)
    {
        var dirs = new List<string>();
        if (row.IsCatalog && Directory.Exists(RepositoryPath))
            dirs.AddRange(Directory.GetDirectories(RepositoryPath).Where(d => Regex.IsMatch(Path.GetFileName(d), @"^\d{4}-\d{2}$")).OrderByDescending(d => d));
        else dirs.Add(DirectDir);
        foreach (var d in dirs)
            if (Manifest.Load(d).Entries.TryGetValue(row.Name, out var e)) return (d, e);
        return null;
    }

    /// <summary>Fills a row from the repository alone (hash result, scan result, size), for air-gapped mode.</summary>
    public void LoadOffline(PatchRow row)
    {
        var f = FindEntry(row);
        ShowIntegrity(row, f?.Entry);
        ShowScan(row, f?.Entry);
        if (f is null) { row.Status = PatchStatus.Unchecked; row.StatusText = "Not in the repository"; return; }
        var e = f.Value.Entry;
        row.RepoKb = e.KB; row.Size = DirectClient.FormatSize(e.Files.Sum(x => x.Bytes)); row.LatestTitle = e.Title;
        row.Status = PatchStatus.UpToDate;
        row.StatusText = DateTime.TryParse(e.Downloaded, out var when) ? $"In the repository (downloaded {when:yyyy-MM-dd})" : "In the repository";
    }

    static void ShowScan(PatchRow row, ManifestEntry? e)
    {
        if (row.IsClam) { row.Scan = "NA"; row.ScanText = "Virus databases are data files and are not scanned"; return; }
        if (e is null) { row.Scan = ""; row.ScanText = "Not in the repository"; return; }
        row.Scan = e.Scan;
        row.ScanText = e.Scan.Length == 0 ? "Not scanned yet"
            : $"{(e.Scan == "Clean" ? "Clean" : e.Scan == "Infected" ? "PROBLEM FOUND" : "Could not be scanned")}: {e.ScanNote}  ({e.ScannedAt} by {e.ScannedBy}; {e.ScanEngine})";
    }

    /// <summary>The folder a row's files are in (for scanning), or null if the row has nothing in the repository.</summary>
    public string? ScanFolder(PatchRow row)
    {
        var f = FindEntry(row);
        return f is null ? null : Path.Combine(f.Value.Dir, string.IsNullOrWhiteSpace(f.Value.Entry.Folder) ? row.Name : f.Value.Entry.Folder);
    }

    /// <summary>Records a scan result for one row: who did it, when, with what, and the result (in the manifest, the scan log and the light).</summary>
    public void RecordScan(PatchRow row, LocalAv.ScanResult res)
    {
        var f = FindEntry(row);
        if (f is null) return;
        var dir = f.Value.Dir;
        var m = Manifest.Load(dir);
        if (m.Entries.TryGetValue(row.Name, out var e))
        {
            e.Scan = res.Error ? "Error" : res.Clean ? "Clean" : "Infected"; e.ScanNote = res.Note;
            e.ScannedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"); e.ScannedBy = $"{Environment.UserDomainName}\\{Environment.UserName} on {Environment.MachineName}";
            e.ScanEngine = res.Engine == "Microsoft Defender" ? $"Microsoft Defender, definitions {LocalDefender.Installed()?.Version}"
                : $"ClamAV {LocalAv.InstalledVersion}, databases {LocalAv.DbDate(LocalAv.DbDir):yyyy-MM-dd}"
                + (res.Note.Contains("Microsoft Defender") ? $"; Microsoft Defender {LocalDefender.Installed()?.Version}" : "");
            m.Save(dir);
            ShowScan(row, e);
            try { File.AppendAllText(AppPaths.DataPath("ScanLog.txt"), $"{e.ScannedAt}\t{e.ScannedBy}\t{row.Name}\t{e.Scan}\t{e.ScanNote}\t{e.ScanEngine}{Environment.NewLine}"); } catch { }
        }
        Log($"[{row.Name}] scan: {(res.Error ? "ERROR" : res.Clean ? "clean" : "PROBLEM FOUND")} - {res.Note}");
    }

    /// <summary>Shows the stored integrity result on a row without any network access (used at startup).</summary>
    public void LoadIntegrity(PatchRow row, string month)
    {
        var root = row.IsCatalog ? MonthDir(month) : DirectDir;
        Manifest.Load(root).Entries.TryGetValue(row.Name, out var e);
        ShowIntegrity(row, e);
    }

    /// <summary>The form's "Verify now": re-hash the stored files against the pasted hash (or the published one).</summary>
    public async Task VerifyStoredAsync(PatchRow row, string month, CancellationToken ct = default)
    {
        if (row.IsClam) { Log($"[{row.Name}] hash checks do not apply to the ClamAV databases."); return; }
        var root = row.IsCatalog ? MonthDir(month) : DirectDir;
        var manifest = Manifest.Load(root);
        if (!manifest.Entries.TryGetValue(row.Name, out var entry))
        { row.Integrity = ""; row.IntegrityText = "Not downloaded yet - the hash is checked automatically after the download"; return; }
        await VerifyIntegrityAsync(row, root, entry, ct);
        manifest.Save(root);
        ShowIntegrity(row, entry);
        Log($"[{row.Name}] integrity: {(entry.Integrity.Length > 0 ? entry.Integrity : "not checked")} - {row.IntegrityText}");
    }

    async Task<CatalogHit?> FindAsync(PatchRow row, string month, CancellationToken ct)
    {
        var query = row.Query.Replace("{YYYY-MM}", month);
        var hits = await _catalog.SearchAsync(query, ct);
        return hits
            .Where(h => h.Title.StartsWith(month, StringComparison.Ordinal))
            .Where(h => row.Include.Length == 0 || Regex.IsMatch(h.Title, row.Include))
            .Where(h => row.Exclude.Length == 0 || !Regex.IsMatch(h.Title, row.Exclude))
            .OrderByDescending(h => h.Updated)
            .FirstOrDefault();
    }

    // ---- Direct-URL packages: kept in <repo>\Latest\<Name>\ with a single manifest.json for all of them ----
    readonly DirectClient _direct = new();
    string DirectDir => RepoLayout.LatestDir(RepositoryPath);

    async Task CheckUrlAsync(PatchRow row, CancellationToken ct)
    {
        try
        {
            Manifest.Load(DirectDir).Entries.TryGetValue(row.Name, out var have);
            row.RepoKb = have?.KB ?? "";
            ShowIntegrity(row, have);

            var (url, version) = await ResolveAsync(row, ct);
            var info = await _direct.ProbeAsync(url, ct);
            var stamp = version ?? info.Stamp;   // Web packages compare the vendor's version; plain URLs compare HTTP headers
            row.LatestTitle = info.FileName;
            row.LatestKb = stamp;                // for URL packages the "KB" columns hold the version stamp
            row.Size = DirectClient.FormatSize(info.Length);
            row.CatalogId = "url";

            if (have is not null && have.KB == stamp && File.Exists(Path.Combine(DirectDir, row.Name, info.FileName)))
            { row.Status = PatchStatus.UpToDate; row.StatusText = "Up to date"; }
            else
            { row.Status = PatchStatus.UpdateAvailable; row.StatusText = have is null ? "New - not downloaded" : "Newer version available"; }
        }
        catch (OperationCanceledException)
        {
            row.Status = PatchStatus.Unchecked; row.StatusText = "Check stopped";
            Log($"[{row.Name}] stopped");
            throw;
        }
        catch (Exception ex)
        {
            row.Status = PatchStatus.Error; row.StatusText = "Check failed";
            Log($"[{row.Name}] check failed: {ex.Message}");
        }
    }

    // What the last download of this package weighed (from its manifest): the basis for a percentage when the server gives no size.
    long PreviousBytes(PatchRow row)
    {
        try
        {
            if (Manifest.Load(DirectDir).Entries.TryGetValue(row.Name, out var e) && e.Files.Count > 0) return e.Files.Sum(f => f.Bytes);
            if (Directory.Exists(RepositoryPath))
                foreach (var d in Directory.GetDirectories(RepositoryPath).OrderByDescending(x => x))
                    if (Regex.IsMatch(Path.GetFileName(d), @"^\d{4}-\d{2}$") && Manifest.Load(d).Entries.TryGetValue(row.Name, out var m) && m.Files.Count > 0)
                        return m.Files.Sum(f => f.Bytes);
        }
        catch { }
        return 0;
    }

    async Task DownloadUrlAsync(PatchRow row, CancellationToken ct)
    {
        try
        {
            var (url, version) = await ResolveAsync(row, ct);
            Log($"[{row.Name}] downloading from {url} ...");
            var dir = Path.Combine(DirectDir, row.Name);
            var (info, path) = await _direct.DownloadAsync(url, dir, ct, (d, t) => row.ReportBytes("Downloading", d, t), PreviousBytes(row));
            if (row.VerifySignature)
            {
                var (ok, detail) = await VerifySignatureAsync(path, row.SignerName);
                if (!ok) { File.Delete(path); throw new InvalidOperationException($"Signature check failed for {info.FileName}: {detail}"); }
            }
            await using var fs = File.OpenRead(path);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));

            var manifest = Manifest.Load(DirectDir);
            manifest.Entries[row.Name] = new ManifestEntry
            {
                Title = info.FileName, KB = version ?? info.Stamp, Folder = row.Name, Downloaded = DateTime.Now.ToString("s"),
                Files = { new ManifestFile { File = info.FileName, SHA256 = hash, Bytes = new FileInfo(path).Length } },
            };
            await VerifyIntegrityAsync(row, DirectDir, manifest.Entries[row.Name], ct);
            manifest.Save(DirectDir);
            Log($"[{row.Name}] done: {info.FileName}");
            LogIntegrity(row, manifest.Entries[row.Name]);
            await CheckAsync(row, "", ct);
        }
        catch (OperationCanceledException)
        {
            row.Status = PatchStatus.UpdateAvailable; row.StatusText = "Stopped - download again";
            Log($"[{row.Name}] stopped");
            throw;
        }
        catch (Exception ex)
        {
            row.Status = PatchStatus.Error; row.StatusText = "Download failed";
            Log($"[{row.Name}] download failed: {ex.Message}");
        }
    }

    void LogIntegrity(PatchRow row, ManifestEntry e)
    {
        if (e.Integrity == "Failed") Log($"[{row.Name}] INTEGRITY CHECK FAILED: {e.IntegrityNote}. The file is kept but excluded from the PDQ export.");
        else if (e.Integrity == "Verified") Log($"[{row.Name}] integrity OK: {e.IntegrityNote}");
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct IoCounters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(IntPtr h, out IoCounters c);

    /// <summary>Bytes read so far by the Office Deployment Tool's processes (setup.exe and its worker) started since the given time.</summary>
    static long ReadBytesSince(DateTime since)
    {
        long sum = 0;
        foreach (var p in Process.GetProcessesByName("setup"))
        {
            try { if (p.StartTime >= since && GetProcessIoCounters(p.Handle, out var c)) sum += (long)c.ReadBytes; }
            catch { }
            finally { p.Dispose(); }
        }
        return sum;
    }

    // ---- Office: a customised installer built with the Office Deployment Tool (setup.exe /download config.xml) ----
    // Layout: <repo>\Latest\<Name>\setup.exe, config.xml, Install-Office.cmd and the downloaded Office\Data folder: carry that folder across.
    // A bare file name is looked for beside the exe first, then in the data folder (they differ for all-users installs).
    // An absolute path is used as is. If nothing is found, the data folder is where a default gets created.
    static string OfficeConfigPath(PatchRow row) => OfficeConfigPath(row.ConfigFile);

    internal static string OfficeConfigPath(string configFile)
    {
        var name = string.IsNullOrWhiteSpace(configFile) ? "office-config.xml" : configFile.Trim();
        if (Path.IsPathRooted(name)) return Path.GetFullPath(name);
        var besideExe = Path.GetFullPath(name, AppContext.BaseDirectory);
        return File.Exists(besideExe) ? besideExe : Path.GetFullPath(name, AppPaths.DataDir);
    }

    static string FileStamp(string path)
    {
        if (!File.Exists(path)) return "noconfig";
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs))[..8].ToLowerInvariant();
    }

    static long DirSize(string dir) =>
        Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;

    void CheckOffice(PatchRow row)
    {
        Manifest.Load(DirectDir).Entries.TryGetValue(row.Name, out var have);
        row.RepoKb = have?.KB ?? "";
        ShowIntegrity(row, have);
        row.CatalogId = "office";
        row.LatestTitle = "Office installer customised with your config.xml";
        var cfg = OfficeConfigPath(row);
        var stamp = DateTime.Now.ToString("yyyy-MM") + "-" + FileStamp(cfg);   // a new month or a changed config.xml means download again
        row.LatestKb = stamp;
        var dir = Path.Combine(DirectDir, row.Name);
        try { row.Size = have is null ? "" : DirectClient.FormatSize(DirSize(Path.Combine(dir, "Office"))); } catch { row.Size = ""; }

        if (have is null || !Directory.Exists(Path.Combine(dir, "Office", "Data")))
        { row.Status = PatchStatus.UpdateAvailable; row.StatusText = File.Exists(cfg) ? "New - not downloaded" : "Not downloaded (needs a config.xml)"; }
        else if (have.KB == stamp)
        { row.Status = PatchStatus.UpToDate; row.StatusText = "Up to date"; }
        else
        {
            var configChanged = have.KB.Length > 8 && !have.KB.EndsWith(FileStamp(cfg), StringComparison.Ordinal);
            row.Status = PatchStatus.UpdateAvailable;
            row.StatusText = configChanged ? "config.xml changed - download again" : "New month - download again";
        }
    }

    async Task DownloadOfficeAsync(PatchRow row, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(row.Url)) throw new InvalidOperationException("No download link set for the Office Deployment Tool.");
            var cfg = OfficeConfigPath(row);
            if (!File.Exists(cfg))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cfg)!);
                using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream("office/config.xml")!)
                using (var f = File.Create(cfg)) res.CopyTo(f);
                Log($"[{row.Name}] There was no Office config.xml, so a default was created at {cfg}");
                Log($"[{row.Name}] Edit it (edition, language, apps to leave out), then download again. Nothing was downloaded.");
                row.Status = PatchStatus.UpdateAvailable; row.StatusText = "Edit config.xml, then download again";
                return;
            }
            try { XDocument.Load(cfg); }
            catch (Exception ex) { throw new InvalidOperationException($"{cfg} is not valid XML: {ex.Message}"); }

            var dir = Path.Combine(DirectDir, row.Name);
            Log($"[{row.Name}] downloading the Office Deployment Tool from {row.Url} ...");
            var (info, path) = await _direct.DownloadAsync(row.Url, dir, ct);
            var (ok, detail) = await VerifySignatureAsync(path, string.IsNullOrWhiteSpace(row.SignerName) ? "Microsoft" : row.SignerName);
            if (!ok) { File.Delete(path); throw new InvalidOperationException($"Signature check failed for {info.FileName}: {detail}"); }

            var setup = path;
            if (!string.Equals(Path.GetFileName(path), "setup.exe", StringComparison.OrdinalIgnoreCase))
            {
                // the self-extracting officedeploymenttool_*.exe: unpack it to get setup.exe
                var tmp = Path.Combine(dir, "ODT"); Directory.CreateDirectory(tmp);
                Log($"[{row.Name}] unpacking {info.FileName} ...");
                await RunProcessAsync(path, $"/quiet /extract:\"{tmp}\"", dir, ct);
                setup = Path.Combine(tmp, "setup.exe");
                if (!File.Exists(setup)) throw new InvalidOperationException("The Office Deployment Tool did not contain setup.exe.");
            }
            var work = Path.GetDirectoryName(setup)!;
            // the config keeps its own name beside setup.exe, so several configs are easy to tell apart
            var cfgName = Path.GetFileName(cfg); var cfgArg = cfgName.Contains(' ') ? $"\"{cfgName}\"" : cfgName;
            var oldCopy = Path.Combine(work, "config.xml");
            if (!cfgName.Equals("config.xml", StringComparison.OrdinalIgnoreCase) && File.Exists(oldCopy)) File.Delete(oldCopy);   // from an earlier version of PatchSync
            File.Copy(cfg, Path.Combine(work, cfgName), true);
            Log($"[{row.Name}] using config {cfg}");
            Log($"[{row.Name}] running: setup.exe /download {cfgArg}   (several GB; this takes a while)");
            await RunProcessAsync(setup, $"/download {cfgArg}", work, ct, Path.Combine(work, "Office"), row, PreviousBytes(row));

            var data = Path.Combine(work, "Office", "Data");
            if (!Directory.Exists(data) || !Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories).Any())
                throw new InvalidOperationException("setup.exe finished but no Office files were downloaded. Check the product, channel and language in config.xml.");
            File.WriteAllText(Path.Combine(work, "Install-Office.cmd"), $"@echo off\r\ncd /d \"%~dp0\"\r\nsetup.exe /configure {cfgArg}\r\n");

            var files = new List<ManifestFile>();
            foreach (var f in new[] { setup, Path.Combine(work, cfgName), Path.Combine(work, "Install-Office.cmd") })
            {
                await using var fs = File.OpenRead(f);
                files.Add(new ManifestFile { File = Path.GetRelativePath(dir, f), SHA256 = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)), Bytes = new FileInfo(f).Length });
            }
            var manifest = Manifest.Load(DirectDir);
            manifest.Entries[row.Name] = new ManifestEntry
            {
                Title = $"Office installer customised with {cfgName}", Folder = row.Name, Files = files, Downloaded = DateTime.Now.ToString("s"),
                KB = DateTime.Now.ToString("yyyy-MM") + "-" + FileStamp(cfg),
            };
            await VerifyIntegrityAsync(row, DirectDir, manifest.Entries[row.Name], ct);
            manifest.Save(DirectDir);
            Log($"[{row.Name}] done: {DirectClient.FormatSize(DirSize(Path.Combine(work, "Office")))} of Office files.");
            Log($"[{row.Name}] Carry this folder across: {work}");
            Log($"[{row.Name}] On the target PC run setup.exe /configure {cfgArg} (or Install-Office.cmd) from that folder.");
            LogIntegrity(row, manifest.Entries[row.Name]);
            await CheckAsync(row, "", ct);
        }
        catch (OperationCanceledException)
        {
            row.Status = PatchStatus.UpdateAvailable; row.StatusText = "Stopped - download again";
            Log($"[{row.Name}] stopped");
            throw;
        }
        catch (Exception ex)
        {
            row.Status = PatchStatus.Error; row.StatusText = "Download failed";
            Log($"[{row.Name}] download failed: {ex.Message}");
        }
    }

    /// <summary>Runs a program with a raw argument string, logging its output; optionally reports the size of a folder while it runs.</summary>
    async Task RunProcessAsync(string file, string arguments, string workDir, CancellationToken ct, string? progressDir = null, PatchRow? progressRow = null, long expected = 0)
    {
        var psi = new ProcessStartInfo(file, arguments)
            { WorkingDirectory = workDir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {Path.GetFileName(file)}.");
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        var exited = p.WaitForExitAsync(ct);
        var clock = Stopwatch.StartNew(); var started = DateTime.Now.AddSeconds(-2); var nextLog = TimeSpan.FromSeconds(30);
        while (await Task.WhenAny(exited, Task.Delay(TimeSpan.FromSeconds(2), ct)) != exited)
        {
            if (progressDir is null) continue;
            // setup.exe shows no progress of its own, and the folder is pre-sized, so measure what its processes have read so far
            // and compare with what the last download weighed.
            if (progressRow is not null) progressRow.ReportBytes("Downloading", ReadBytesSince(started), expected, estimate: true);
            if (clock.Elapsed >= nextLog)
            { nextLog += TimeSpan.FromSeconds(30); Log($"    ... still downloading, {(int)clock.Elapsed.TotalMinutes} min {clock.Elapsed.Seconds} s elapsed"); }
        }
        await exited;
        foreach (var line in ((await stdout) + "\n" + (await stderr)).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            Log("    " + line.TrimEnd());
        if (p.ExitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(file)} exited with code {p.ExitCode}. Check config.xml and the Office log in %TEMP%.");
    }

    // ---- ClamAV: mirrored with ClamAV's own cvdupdate tool (pip install cvdupdate) ----
    // Layout: <repo>\Latest\<Name>\db\ (the databases to copy across) and ...\cvdupdate\ (the tool's own config and logs).
    static readonly TimeSpan ClamMaxAge = TimeSpan.FromHours(24);

    Task CheckClamAsync(PatchRow row)
    {
        Manifest.Load(DirectDir).Entries.TryGetValue(row.Name, out var have);
        row.CatalogId = "clam";
        row.LatestTitle = "ClamAV virus databases (cvdupdate)";
        row.LatestKb = "";
        if (have is null || !DateTime.TryParse(have.Downloaded, out var when))
        { row.RepoKb = ""; row.Status = PatchStatus.UpdateAvailable; row.StatusText = "Not downloaded"; return Task.CompletedTask; }

        row.RepoKb = when.ToString("yyyy-MM-dd HH:mm");
        row.Size = DirectClient.FormatSize(have.Files.Sum(f => f.Bytes));
        // cvdupdate is itself rate-limit aware, so "old" simply means it is worth running again.
        if (DateTime.Now - when > ClamMaxAge)
        { row.Status = PatchStatus.UpdateAvailable; row.StatusText = "Last updated over 24h ago"; }
        else
        { row.Status = PatchStatus.UpToDate; row.StatusText = "Up to date"; }
        return Task.CompletedTask;
    }

    async Task DownloadClamAsync(PatchRow row, CancellationToken ct)
    {
        try
        {
            var root = Path.Combine(DirectDir, row.Name);
            var db = Path.Combine(root, "db");
            var tool = Path.Combine(root, "cvdupdate");
            var cfg = Path.Combine(tool, "config.json");
            Directory.CreateDirectory(db); Directory.CreateDirectory(Path.Combine(tool, "logs"));
            // A Command set on the row wins; otherwise the Python built into PatchSync; otherwise cvdupdate on the PATH.
            var cmd = row.Command; string[] lead = Array.Empty<string>();
            if (string.IsNullOrWhiteSpace(cmd))
            {
                var py = EmbeddedTools.PythonExe();
                if (py is not null) { cmd = py; lead = new[] { "-m", "cvdupdate" }; Log($"[{row.Name}] using the built-in {EmbeddedTools.Description}"); }
                else cmd = "cvdupdate";
            }

            if (!File.Exists(cfg))   // keep all cvdupdate state in the repository, not in the user profile
                await RunToolAsync(cmd, lead.Concat(new[] { "config", "set", "-c", cfg, "-d", db, "-l", Path.Combine(tool, "logs") }).ToArray(), ct);
            Log($"[{row.Name}] running cvdupdate update ...");
            await RunToolAsync(cmd, lead.Concat(new[] { "update", "-c", cfg }).ToArray(), ct);

            var files = new List<ManifestFile>();
            foreach (var f in Directory.EnumerateFiles(db).Where(f => f.EndsWith(".cvd", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cld", StringComparison.OrdinalIgnoreCase)))
            {
                await using var fs = File.OpenRead(f);
                files.Add(new ManifestFile { File = Path.Combine("db", Path.GetFileName(f)), SHA256 = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)), Bytes = new FileInfo(f).Length });
            }
            if (files.Count == 0) throw new InvalidOperationException("cvdupdate finished but no .cvd/.cld databases were found.");

            var manifest = Manifest.Load(DirectDir);
            manifest.Entries[row.Name] = new ManifestEntry
                { Title = "ClamAV databases", KB = "", Folder = row.Name, Files = files, Downloaded = DateTime.Now.ToString("s") };
            manifest.Save(DirectDir);
            Log($"[{row.Name}] done: {files.Count} database files in {db}");
            await CheckAsync(row, "", ct);
        }
        catch (OperationCanceledException)
        {
            row.Status = PatchStatus.UpdateAvailable; row.StatusText = "Stopped - download again";
            Log($"[{row.Name}] stopped");
            throw;
        }
        catch (Exception ex)
        {
            row.Status = PatchStatus.Error; row.StatusText = "Update failed";
            Log($"[{row.Name}] failed: {ex.Message}");
        }
    }

    async Task RunToolAsync(string command, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(command)
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONUTF8"] = "1"; psi.Environment["PYTHONIOENCODING"] = "utf-8";
        Process p;
        try { p = Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException($"Could not run '{command}'. This build has no built-in Python, so install ClamAV's mirror tool with 'pip install cvdupdate', " +
                "or set this package's Command to the full path of cvdupdate.exe.");
        }
        using (p)
        {
            var stdout = p.StandardOutput.ReadToEndAsync(ct);
            var stderr = p.StandardError.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            foreach (var line in ((await stdout) + "\n" + (await stderr)).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                Log("    " + line.TrimEnd());
            if (p.ExitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(command)} exited with code {p.ExitCode}.");
        }
    }

    public async Task DownloadAsync(PatchRow row, string month, CancellationToken ct = default)
    {
        if (row.IsClam) { await DownloadClamAsync(row, ct); return; }
        if (row.IsOffice) { await DownloadOfficeAsync(row, ct); return; }
        if (row.IsManual)
        {
            Log($"[{row.Name}] is a manual download: get it from {(string.IsNullOrWhiteSpace(row.Url) ? "the vendor" : row.Url)} and save it in {ManualDir(row)}");
            await CheckManualAsync(row, ct); return;
        }
        if (row.IsUrl || row.IsWeb) { await DownloadUrlAsync(row, ct); return; }
        try
        {
            if (row.CatalogId is null) await CheckAsync(row, month, ct);
            if (row.CatalogId is null) { Log($"[{row.Name}] nothing to download."); return; }

            var monthDir = MonthDir(month);
            var manifest = Manifest.Load(monthDir);
            var kb = row.LatestKb;

            // Same KB already fetched for another target (e.g. Windows 11 24H2 / 25H2 share a package).
            var dupe = manifest.Entries.Values.FirstOrDefault(e => e.KB == kb);
            if (dupe is not null)
            {
                Log($"[{row.Name}] same package as {dupe.Folder} ({kb}), not downloading again.");
                manifest.Entries[row.Name] = new ManifestEntry
                    { Title = row.LatestTitle, KB = kb, Folder = dupe.Folder, Files = dupe.Files, Downloaded = dupe.Downloaded,
                      Integrity = dupe.Integrity, IntegrityNote = dupe.IntegrityNote };
                manifest.Save(monthDir);
                await CheckAsync(row, month, ct);
                return;
            }

            var dir = Path.Combine(monthDir, row.Name);
            Directory.CreateDirectory(dir);
            var urls = await _catalog.GetUrlsAsync(row.CatalogId, ct);
            if (urls.Count == 0) throw new InvalidOperationException("Catalog returned no download URLs.");

            var files = new List<ManifestFile>();
            var prev = PreviousBytes(row); long finished = 0; int index = 0;
            foreach (var url in urls)
            {
                index++;
                var dest = Path.Combine(dir, Path.GetFileName(new Uri(url).LocalPath));
                if (!File.Exists(dest))
                {
                    Log($"[{row.Name}] downloading {Path.GetFileName(dest)} ...");
                    var fileNo = index;
                    await _catalog.DownloadAsync(url, dest, ct, (d, t) =>
                    {
                        if (prev > 0) row.ReportBytes("Downloading", finished + d, prev, estimate: true);
                        else if (t > 0 && urls.Count > 1) { row.Progress = ((fileNo - 1) + (double)d / t) * 100.0 / urls.Count; row.StatusText = $"Downloading file {fileNo} of {urls.Count}  ({row.Progress:0}%)"; }
                        else row.ReportBytes("Downloading", d, t);
                    });
                }
                finished += new FileInfo(dest).Length;
                var (ok, detail) = await VerifySignatureAsync(dest);
                if (!ok) { File.Delete(dest); throw new InvalidOperationException($"Signature check failed for {Path.GetFileName(dest)}: {detail}"); }

                await using var fs = File.OpenRead(dest);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
                files.Add(new ManifestFile { File = Path.GetFileName(dest), SHA256 = hash, Bytes = new FileInfo(dest).Length });
            }

            manifest.Entries[row.Name] = new ManifestEntry
                { Title = row.LatestTitle, KB = kb, Folder = row.Name, Files = files, Downloaded = DateTime.Now.ToString("s") };
            await VerifyIntegrityAsync(row, monthDir, manifest.Entries[row.Name], ct);
            manifest.Save(monthDir);
            Log($"[{row.Name}] done: {kb}");
            LogIntegrity(row, manifest.Entries[row.Name]);
            await CheckAsync(row, month, ct);
        }
        catch (OperationCanceledException)
        {
            row.Status = PatchStatus.UpdateAvailable; row.StatusText = "Stopped - download again";
            Log($"[{row.Name}] stopped");
            throw;
        }
        catch (Exception ex)
        {
            row.Status = PatchStatus.Error; row.StatusText = "Download failed";
            Log($"[{row.Name}] download failed: {ex.Message}");
        }
    }

    /// <summary>The download URL and (for Type=Web) the vendor's latest version; version is null for plain URL packages.</summary>
    async Task<(string url, string? version)> ResolveAsync(PatchRow row, CancellationToken ct)
    {
        if (!row.IsWeb)
        {
            if (string.IsNullOrWhiteSpace(row.Url)) throw new InvalidOperationException("No URL set.");
            return (row.Url, null);
        }
        if (string.IsNullOrWhiteSpace(row.VersionUrl) || string.IsNullOrWhiteSpace(row.VersionRegex))
            throw new InvalidOperationException("Type=Web needs VersionUrl and VersionRegex.");

        var page = await _direct.GetStringAsync(row.VersionUrl, ct);
        // Several matches (a page listing old and new releases): the highest version wins.
        var all = Regex.Matches(page, row.VersionRegex).Where(m => m.Success && m.Groups.Count >= 2).ToList();
        if (all.Count == 0)
            throw new InvalidOperationException("Could not find a version on the vendor page (its layout may have changed).");
        var vm = all[0];
        foreach (var m in all.Skip(1))
            if (Version.TryParse(m.Groups[1].Value, out var a) && Version.TryParse(vm.Groups[1].Value, out var b) && a > b) vm = m;
        var version = vm.Groups[1].Value;

        string url;
        if (!string.IsNullOrWhiteSpace(row.DownloadRegex))
        {
            var dm = Regex.Match(page, row.DownloadRegex);
            if (!dm.Success) throw new InvalidOperationException("Could not find the download link on the vendor page (its layout may have changed).");
            var raw = System.Net.WebUtility.HtmlDecode(dm.Groups.Count > 1 ? dm.Groups[1].Value : dm.Value);
            url = new Uri(new Uri(row.VersionUrl), raw).AbsoluteUri;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(row.Url)) throw new InvalidOperationException("Type=Web needs Url (with {version}) or DownloadRegex.");
            url = row.Url.Replace("{version}", version).Replace("{version_}", version.Replace('.', '_'));
        }
        return (await FollowLinkPageAsync(row, url, ct), version);
    }

    // Some vendors link to a page that holds the real, short-lived file link (WinSCP): read the page and pick the link out of it.
    async Task<string> FollowLinkPageAsync(PatchRow row, string url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(row.LinkPageRegex)) return url;
        var page = await _direct.GetStringAsync(url, ct);
        var m = Regex.Match(page, row.LinkPageRegex);
        if (!m.Success) throw new InvalidOperationException("Could not find the file link on the download page (its layout may have changed).");
        var raw = System.Net.WebUtility.HtmlDecode(m.Groups.Count > 1 ? m.Groups[1].Value : m.Value);
        return new Uri(new Uri(url), raw).AbsoluteUri;
    }

    // ---- Deleting what a row has downloaded ----
    public sealed record RepoItem(string ManifestDir, string? Folder);

    bool InsideRepo(string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(RepositoryPath)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The folder a row's files live in: this month's folder for catalog rows, otherwise Latest\&lt;Name&gt;.</summary>
    public string RowFolder(PatchRow row, string month) => row.IsCatalog ? Path.Combine(MonthDir(month), row.Name) : Path.Combine(DirectDir, row.Name);

    /// <summary>Finds everything the row has downloaded, in every month and in Latest. A folder another row shares (the same update fetched once for two rows) is left alone.</summary>
    public (int Files, long Bytes, List<RepoItem> Items) FindRepoFiles(PatchRow row)
    {
        var items = new List<RepoItem>(); int count = 0; long bytes = 0;
        if (string.IsNullOrWhiteSpace(row.Name) || row.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !Directory.Exists(RepositoryPath)) return (0, 0, items);

        void Consider(string dir)
        {
            if (!Directory.Exists(dir)) return;
            var m = Manifest.Load(dir);
            var has = m.Entries.TryGetValue(row.Name, out var e);
            var folderName = has && !string.IsNullOrWhiteSpace(e!.Folder) ? e.Folder : row.Name;
            var full = Path.Combine(dir, folderName);
            var shared = has && m.Entries.Any(kv => kv.Key != row.Name && kv.Value.Folder == e!.Folder);
            var folder = Directory.Exists(full) && !shared && InsideRepo(full) ? full : null;
            if (!has && folder is null) return;
            if (folder is not null)
                foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) { count++; bytes += new FileInfo(f).Length; }
            items.Add(new RepoItem(dir, folder));
        }
        Consider(DirectDir);
        foreach (var d in Directory.GetDirectories(RepositoryPath).OrderBy(x => x))
            if (Regex.IsMatch(Path.GetFileName(d), @"^\d{4}-\d{2}$")) Consider(d);
        return (count, bytes, items);
    }

    /// <summary>Deletes the files found by FindRepoFiles and forgets them in the manifests. Returns how many folders could not be removed.</summary>
    public int DeleteRepoFiles(PatchRow row, List<RepoItem> items)
    {
        var failed = 0;
        foreach (var it in items)
        {
            if (it.Folder is not null)
            {
                try { Directory.Delete(it.Folder, true); Log($"[{row.Name}] deleted {it.Folder}"); }
                catch (Exception ex) { failed++; Log($"[{row.Name}] could not delete {it.Folder}: {ex.Message}"); }
            }
            var m = Manifest.Load(it.ManifestDir);
            if (m.Entries.Remove(row.Name)) m.Save(it.ManifestDir);
        }
        row.RepoKb = ""; row.Size = ""; ShowIntegrity(row, null);
        row.Status = PatchStatus.Unchecked; row.StatusText = "Files deleted";
        return failed;
    }

    // ---- Manual downloads: the file cannot be fetched automatically (login, form), so you save it into <repo>\Latest\<Name>\ yourself ----
    string ManualDir(PatchRow row) => Path.Combine(DirectDir, row.Name);
    public string FolderFor(PatchRow row) => ManualDir(row);

    /// <summary>The version of a manually saved file: the version stored inside an .exe/.dll/.msi-style file if it has one, otherwise a version number in its file name.</summary>
    static string DetectVersion(FileInfo f)
    {
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(f.FullName);
            foreach (var v in new[] { vi.ProductVersion, vi.FileVersion })
            {
                var m = System.Text.RegularExpressions.Regex.Match(v ?? "", @"\d+(\.\d+)+");
                if (m.Success && m.Value.Any(c => c is >= '1' and <= '9')) return m.Value;
            }
        }
        catch { }
        var n = System.Text.RegularExpressions.Regex.Match(Path.GetFileNameWithoutExtension(f.Name), @"\d+(\.\d+)+");
        return n.Success ? n.Value : "";
    }

    async Task CheckManualAsync(PatchRow row, CancellationToken ct)
    {
        try
        {
            var dir = ManualDir(row); row.ManualFolder = dir;
            var manifest = Manifest.Load(DirectDir);
            manifest.Entries.TryGetValue(row.Name, out var have);
            var want = (row.WantVersion ?? "").Trim();
            row.LatestKb = "Manual Check"; row.CatalogId = "manual";
            row.LatestTitle = string.IsNullOrWhiteSpace(row.Url) ? "Download the file yourself" : "Download the file yourself from the link in Package details";

            var files = Directory.Exists(dir)
                ? new DirectoryInfo(dir).GetFiles().Where(f => !f.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.LastWriteTime).ToList()
                : new List<FileInfo>();
            if (files.Count == 0)
            {
                if (have is not null) { manifest.Entries.Remove(row.Name); manifest.Save(DirectDir); }
                row.RepoKb = ""; row.Size = "";
                ShowIntegrity(row, null);
                row.Status = PatchStatus.UpdateAvailable; row.StatusText = "Download manually (see Package details)";
                return;
            }

            // keep each file's hash while the file is unchanged, so a big file is not read again at every check
            var list = new List<ManifestFile>(); var changed = have is null || have.Files.Count != files.Count;
            foreach (var f in files)
            {
                var old = have?.Files.FirstOrDefault(x => x.File == f.Name && x.Bytes == f.Length);
                if (old is null)
                {
                    changed = true;
                    await using var fs = f.OpenRead();
                    old = new ManifestFile { File = f.Name, SHA256 = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)), Bytes = f.Length };
                }
                list.Add(old);
            }
            row.LatestTitle = files[0].Name;
            var versions = files.Select(DetectVersion).ToList();
            var ver = versions[0];
            var found = want.Length == 0
                || files.Any(f => f.Name.Contains(want, StringComparison.OrdinalIgnoreCase))
                || versions.Any(v => v.Length > 0 && (v == want || v.StartsWith(want + ".", StringComparison.OrdinalIgnoreCase)));
            var entry = changed || have is null
                ? new ManifestEntry { Title = files[0].Name, Folder = row.Name, Files = list, Downloaded = files[0].LastWriteTime.ToString("s") }
                : have;
            entry.KB = ver.Length > 0 ? ver : found && want.Length > 0 ? want : files[0].Name;
            if (changed) { manifest.Entries[row.Name] = entry; await VerifyIntegrityAsync(row, DirectDir, entry, ct); }
            manifest.Save(DirectDir);

            ShowIntegrity(row, entry);
            row.RepoKb = entry.KB; row.Size = DirectClient.FormatSize(list.Sum(x => x.Bytes));
            if (found) { row.Status = PatchStatus.UpToDate; row.StatusText = $"In repo {(ver.Length > 0 ? ver : want.Length > 0 ? want : files[0].Name)}"; }
            else { row.Status = PatchStatus.UpdateAvailable; row.StatusText = $"In repo {(ver.Length > 0 ? ver : files[0].Name)}, need {want}"; }
        }
        catch (OperationCanceledException)
        {
            row.Status = PatchStatus.Unchecked; row.StatusText = "Check stopped"; throw;
        }
        catch (Exception ex)
        {
            row.Status = PatchStatus.Error; row.StatusText = "Check failed";
            Log($"[{row.Name}] check failed: {ex.Message}");
        }
    }

    /// <summary>Full Authenticode validation via PowerShell. <paramref name="signer"/> is text the signing certificate's
    /// subject must contain (default Microsoft, for catalog downloads); blank accepts any valid signature.</summary>
    static async Task<(bool ok, string detail)> VerifySignatureAsync(string path, string signer = "Microsoft")
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
        };
        // Path goes via an environment variable: no quoting or injection issues with odd file names.
        psi.Environment["PATCHSYNC_FILE"] = path;
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command",
            "$s = Get-AuthenticodeSignature -LiteralPath $env:PATCHSYNC_FILE; \"$($s.Status)|$($s.SignerCertificate.Subject)\"" })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = (await p.StandardOutput.ReadToEndAsync()).Trim();
        await p.WaitForExitAsync();
        var ok = output.StartsWith("Valid|") && (signer.Length == 0 || output.Contains(signer, StringComparison.OrdinalIgnoreCase));
        return (ok, output);
    }
}
