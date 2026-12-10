using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace PatchSync;

/// <summary>
/// Scans files brought in on a USB stick: compressed folders (.zip) are extracted and each file inside is checked,
/// everything is hashed, and the outcome is returned as one job whose notes list every file.
/// </summary>
public static class ImportService
{
    const long MaxExtractBytes = 20L * 1024 * 1024 * 1024;   // refuse to unpack more than 20 GB from compressed folders
    static readonly string[] OtherArchives = { ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".cab", ".iso" };

    sealed class Leaf { public string Display = ""; public string FullPath = ""; public long Size; public string Sha = ""; public string Status = ""; public string Note = ""; public bool Scan = true; public string ExtractFailure = ""; }

    public static async Task<ImportJob> RunAsync(IReadOnlyList<string> inputs, string who, string purpose, Action<string> log, Action<string>? live, CancellationToken ct)
    {
        var staging = Path.Combine(Path.GetTempPath(), "PatchSync-import-" + Guid.NewGuid().ToString("N")[..8]);
        var leaves = new List<Leaf>();
        var containers = new List<(string Display, List<Leaf> Children)>();   // compressed folders and the files taken out of them
        try
        {
            // 1. gather: files as they are, folders walked, .zip files extracted
            live?.Invoke("Looking at what was chosen ...");
            foreach (var input in inputs)
            {
                if (Directory.Exists(input))
                    foreach (var f in Directory.EnumerateFiles(input, "*", SearchOption.AllDirectories))
                        await AddAsync(f, Path.Combine(Path.GetFileName(input.TrimEnd('\\')), Path.GetRelativePath(input, f)), leaves, containers, staging, ct);
                else if (File.Exists(input)) await AddAsync(input, Path.GetFileName(input), leaves, containers, staging, ct);
                else leaves.Add(new Leaf { Display = input, Status = "NotChecked", Note = "Not found: it was removed before it could be scanned", Scan = false });
            }

            // 2. hash everything (a record of exactly what was brought in)
            var n = 0;
            foreach (var l in leaves.Where(l => File.Exists(l.FullPath)))
            {
                ct.ThrowIfCancellationRequested();
                live?.Invoke($"Hashing {++n} of {leaves.Count}: {Path.GetFileName(l.FullPath)}");
                try { await using var fs = File.OpenRead(l.FullPath); l.Size = fs.Length; l.Sha = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { l.Status = "NotChecked"; l.Note = "Could not be read: " + ex.Message; l.Scan = false; }
            }

            // 3. scan
            var toScan = leaves.Where(l => l.Scan && File.Exists(l.FullPath)).ToList();
            log($"Scanning {toScan.Count} file(s). Loading the virus databases takes a minute or two first.");
            live?.Invoke("Waiting for ClamAV to load ...");
            var results = toScan.Count == 0 ? new() : await LocalAv.ScanFilesAsync(toScan.Select(l => l.FullPath).ToList(),
                (d, t, f) => live?.Invoke($"Scanning: {d} of {t} files  ({f})"), ct);
            foreach (var l in toScan)
            {
                if (results.TryGetValue(l.FullPath, out var r))
                {
                    l.Status = r.Status; l.Note = r.Note;
                    if (r.Status == "Clean" && OtherArchives.Contains(Path.GetExtension(l.FullPath).ToLowerInvariant()))
                        l.Note = "ClamAV scanned inside this archive; its contents are not listed individually";
                }
                else { l.Status = "NotChecked"; l.Note = "ClamAV did not report a result for this file"; }
                // a compressed folder that could not be opened: ClamAV looking at it as a whole is not a check of what is inside it
                if (l.ExtractFailure.Length > 0 && l.Status == "Clean")
                { l.Status = "NotChecked"; l.Note = l.ExtractFailure + ". ClamAV found nothing in the file as a whole, but its contents could not be listed or checked individually (for example it is password-protected or damaged)"; }
            }

            // 4. the record
            return BuildJob(inputs, who, purpose, leaves, containers);
        }
        finally { try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { } }
    }

    static async Task AddAsync(string full, string display, List<Leaf> leaves, List<(string, List<Leaf>)> containers, string staging, CancellationToken ct)
    {
        if (!full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { leaves.Add(new Leaf { Display = display, FullPath = full }); return; }

        // a compressed folder: take it apart and check each file inside, not just the zip
        var children = new List<Leaf>();
        try
        {
            using var zip = ZipFile.OpenRead(full);
            var dest = Path.Combine(staging, Guid.NewGuid().ToString("N")[..6]);
            var root = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
            if (zip.Entries.Sum(e => e.Length) > MaxExtractBytes) throw new InvalidDataException("it would unpack to more than 20 GB");
            foreach (var e in zip.Entries.Where(e => e.FullName.Length > 0 && !e.FullName.EndsWith('/')))
            {
                ct.ThrowIfCancellationRequested();
                var shown = display + " > " + e.FullName.Replace('/', '\\');
                var target = Path.GetFullPath(Path.Combine(dest, e.FullName));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                { children.Add(new Leaf { Display = shown, Status = "NotChecked", Note = "Unsafe path inside the archive (tries to write outside its folder): not extracted", Scan = false }); continue; }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await using (var src = e.Open()) await using (var dst = File.Create(target)) await src.CopyToAsync(dst, ct);
                    children.Add(new Leaf { Display = shown, FullPath = target });
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException)
                { children.Add(new Leaf { Display = shown, Status = "NotChecked", Note = "Could not be extracted (password-protected, damaged or unsupported compression): " + ex.Message, Scan = false }); }
            }
            if (children.Count == 0) children.Add(new Leaf { Display = display + " (empty)", Status = "Clean", Note = "The compressed folder contains no files", Scan = false });
            leaves.AddRange(children);
            containers.Add((display, children));
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException)
        {
            // could not be taken apart: scan the zip as a whole and say it could not be itemised
            var whole = new Leaf { Display = display, FullPath = full };
            leaves.Add(whole);
            containers.Add((display, new List<Leaf> { whole }));
            whole.ExtractFailure = "Could not be extracted (" + ex.Message + ")";
        }
    }

    static string Size(long b) => b < 1024 ? $"{b} B" : DirectClient.FormatSize(b);

    static ImportJob BuildJob(IReadOnlyList<string> inputs, string who, string purpose, List<Leaf> leaves, List<(string Display, List<Leaf> Children)> containers)
    {
        var files = leaves.Select(l => new ImportFile { Path = l.Display, Size = l.Size, SHA256 = l.Sha, Status = l.Status, Note = l.Note }).ToList();
        int clean = files.Count(f => f.Status == "Clean"), bad = files.Count(f => f.Status == "Infected"), warn = files.Count(f => f.Status == "NotChecked");
        var result = bad > 0 ? "Problem" : warn > 0 ? "Warning" : "Clean";
        var summary = $"{files.Count} file(s): {clean} clean" + (warn > 0 ? $", {warn} NOT CHECKED" : "") + (bad > 0 ? $", {bad} INFECTED" : "");

        var sb = new StringBuilder();
        foreach (var f in files)
        {
            var tag = f.Status switch { "Clean" => "OK       ", "Infected" => "INFECTED ", _ => "WARNING  " };
            sb.AppendLine($"{tag}{f.Path}  ({Size(f.Size)}){(f.Note.Length > 0 ? "  - " + f.Note : "")}");
        }
        foreach (var (display, children) in containers.Where(c => c.Children.Count > 1 || c.Children[0].Display != c.Display))
            sb.Insert(0, $"{display}: compressed folder extracted, {children.Count} file(s) checked individually\r\n");

        return new ImportJob
        {
            When = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), ImportedBy = who, WindowsUser = $"{Environment.UserDomainName}\\{Environment.UserName} on {Environment.MachineName}",
            Purpose = purpose, Sources = inputs.ToList(), Files = files, Result = result, Summary = summary, Notes = sb.ToString().TrimEnd(),
            Engine = $"ClamAV {LocalAv.InstalledVersion}, databases {LocalAv.DbDate(LocalAv.DbDir):yyyy-MM-dd HH:mm}",
        };
    }
}
