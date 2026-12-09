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
        if (row.IsUrl) { await CheckUrlAsync(row, ct); return; }
        try
        {
            var manifest = Manifest.Load(MonthDir(month));
            manifest.Entries.TryGetValue(row.Name, out var have);
            row.RepoKb = have?.KB ?? "";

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
            if (string.IsNullOrWhiteSpace(row.Url)) throw new InvalidOperationException("No URL set.");
            Manifest.Load(DirectDir).Entries.TryGetValue(row.Name, out var have);
            row.RepoKb = have?.KB ?? "";

            var info = await _direct.ProbeAsync(row.Url, ct);
            row.LatestTitle = info.FileName;
            row.LatestKb = info.Stamp;       // for URL packages the "KB" columns hold the version stamp
            row.Size = DirectClient.FormatSize(info.Length);
            row.CatalogId = "url";

            if (have is not null && have.KB == info.Stamp && File.Exists(Path.Combine(DirectDir, row.Name, info.FileName)))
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
            Log($"[{row.Name}] downloading from {row.Url} ...");
            var dir = Path.Combine(DirectDir, row.Name);
            var (info, path) = await _direct.DownloadAsync(row.Url, dir, ct);
            if (row.VerifySignature)
            {
                var (ok, detail) = await VerifySignatureAsync(path);
                if (!ok) { File.Delete(path); throw new InvalidOperationException($"Signature check failed for {info.FileName}: {detail}"); }
            }
            await using var fs = File.OpenRead(path);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));

            var manifest = Manifest.Load(DirectDir);
            manifest.Entries[row.Name] = new ManifestEntry
            {
                Title = info.FileName, KB = info.Stamp, Folder = row.Name, Downloaded = DateTime.Now.ToString("s"),
                Files = { new ManifestFile { File = info.FileName, SHA256 = hash, Bytes = new FileInfo(path).Length } },
            };
            manifest.Save(DirectDir);
            Log($"[{row.Name}] done: {info.FileName}");
            await CheckAsync(row, "", ct);
        }
        catch (Exception ex)
        {
            row.Status = PatchStatus.Error; row.StatusText = "Download failed";
            Log($"[{row.Name}] download failed: {ex.Message}");
        }
    }

    public async Task DownloadAsync(PatchRow row, string month, CancellationToken ct = default)
    {
        if (row.IsUrl) { await DownloadUrlAsync(row, ct); return; }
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
                    { Title = row.LatestTitle, KB = kb, Folder = dupe.Folder, Files = dupe.Files, Downloaded = dupe.Downloaded };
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
            manifest.Save(monthDir);
            Log($"[{row.Name}] done: {kb}");
            await CheckAsync(row, month, ct);
        }
        catch (Exception ex)
        {
            row.Status = PatchStatus.Error; row.StatusText = "Download failed";
            Log($"[{row.Name}] download failed: {ex.Message}");
        }
    }

    /// <summary>Full Authenticode validation via PowerShell; requires a valid Microsoft signature.</summary>
    static async Task<(bool ok, string detail)> VerifySignatureAsync(string path)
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
        var ok = output.StartsWith("Valid|") && output.Contains("Microsoft");
        return (ok, output);
    }
}
