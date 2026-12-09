using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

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
        row.Integrity = e?.Integrity ?? "";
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
                var expected = text is not null ? Integrity.FindInText(text, p.name) : Integrity.FromCatalogFileName(p.name);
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

    // ---- Direct-URL packages: kept in <repo>\Direct\<Name>\ with a single manifest.json for all of them ----
    readonly DirectClient _direct = new();
    string DirectDir => Path.Combine(RepositoryPath, "Direct");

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
        catch (Exception ex)
        {
            row.Status = PatchStatus.Error; row.StatusText = "Check failed";
            Log($"[{row.Name}] check failed: {ex.Message}");
        }
    }

    async Task DownloadUrlAsync(PatchRow row, CancellationToken ct)
    {
        try
        {
            var (url, version) = await ResolveAsync(row, ct);
            Log($"[{row.Name}] downloading from {url} ...");
            var dir = Path.Combine(DirectDir, row.Name);
            var (info, path) = await _direct.DownloadAsync(url, dir, ct);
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

    // ---- ClamAV: mirrored with ClamAV's own cvdupdate tool (pip install cvdupdate) ----
    // Layout: <repo>\Direct\<Name>\db\ (the databases to copy across) and ...\cvdupdate\ (the tool's own config and logs).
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
            var cmd = string.IsNullOrWhiteSpace(row.Command) ? "cvdupdate" : row.Command;

            if (!File.Exists(cfg))   // keep all cvdupdate state in the repository, not in the user profile
                await RunToolAsync(cmd, new[] { "config", "set", "-c", cfg, "-d", db, "-l", Path.Combine(tool, "logs") }, ct);
            Log($"[{row.Name}] running cvdupdate update ...");
            await RunToolAsync(cmd, new[] { "update", "-c", cfg }, ct);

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
        Process p;
        try { p = Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException($"Could not run '{command}'. Install ClamAV's mirror tool with 'pip install cvdupdate', " +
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
            foreach (var url in urls)
            {
                var dest = Path.Combine(dir, Path.GetFileName(new Uri(url).LocalPath));
                if (!File.Exists(dest))
                {
                    Log($"[{row.Name}] downloading {Path.GetFileName(dest)} ...");
                    await _catalog.DownloadAsync(url, dest, ct);
                }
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
        var vm = Regex.Match(page, row.VersionRegex);
        if (!vm.Success || vm.Groups.Count < 2)
            throw new InvalidOperationException("Could not find a version on the vendor page (its layout may have changed).");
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
        return (url, version);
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
