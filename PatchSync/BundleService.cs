using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace PatchSync;

/// <summary>
/// The transfer bundle: one .zip holding the repository, the package list, a copy of PatchSync.exe (so the air-gapped PC can be
/// set up from it) and bundle.json listing every file with its SHA256. The air-gapped side checks each file against that list as it imports.
/// </summary>
public static class BundleService
{
    const string RepoPrefix = "Repo/";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public sealed class BundleFile { public string Path { get; set; } = ""; public string SHA256 { get; set; } = ""; public long Bytes { get; set; } }
    public sealed class BundleInfo
    {
        public string Created { get; set; } = "";
        public string CreatedBy { get; set; } = "";
        public string PatchSyncVersion { get; set; } = "";
        public string ClamAvDatabases { get; set; } = "";
        public List<BundleFile> Files { get; set; } = new();
        public List<BundleFile> Settings { get; set; } = new();   // branding and Office config files that travel with the repository
    }

    const string SettingsPrefix = "Settings/";

    /// <summary>
    /// Branding (branding.json and its logo) and the Office config.xml files that exist where PatchSync runs (beside the exe, or in the data folder).
    /// Returned as (file name in the bundle, full path).
    /// </summary>
    public static List<(string Name, string Path)> CollectSettings(IEnumerable<TargetConfig> targets)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dirs = new[] { AppPaths.ExeDir, AppPaths.DataDir }.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        void Add(string name, string? path) { if (path is not null && File.Exists(path) && !found.ContainsKey(name)) found[name] = path; }

        foreach (var d in dirs)
        {
            var b = System.IO.Path.Combine(d, "branding.json");
            if (!File.Exists(b) || found.ContainsKey("branding.json")) continue;
            Add("branding.json", b);
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(b));
                foreach (var prop in doc.RootElement.EnumerateObject())
                    if (prop.Name.Equals("LogoFile", StringComparison.OrdinalIgnoreCase) && prop.Value.GetString() is { Length: > 0 } logo)
                        Add(System.IO.Path.GetFileName(logo), System.IO.Path.GetFullPath(logo, d));   // relative to branding.json, or absolute
            }
            catch { }
        }
        foreach (var t in targets.Where(t => t.Type.Equals("Office", StringComparison.OrdinalIgnoreCase)))
        {
            var p = PatchService.OfficeConfigPath(t.ConfigFile);
            Add(System.IO.Path.GetFileName(p), p);
        }
        return found.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    /// <summary>
    /// Puts one settings file into <paramref name="destDir"/> when it is missing there, differs, and is newer than the copy already there.
    /// Returns true if the file was written.
    /// </summary>
    public static bool ApplySettingsFile(string name, byte[] content, DateTime written, string destDir)
    {
        var dest = System.IO.Path.Combine(destDir, System.IO.Path.GetFileName(name));
        if (File.Exists(dest))
        {
            if (SHA256.HashData(File.ReadAllBytes(dest)).AsSpan().SequenceEqual(SHA256.HashData(content))) return false;   // same content
            if (File.GetLastWriteTime(dest) >= written) return false;                                                     // the local copy is newer
        }
        Directory.CreateDirectory(destDir);
        File.WriteAllBytes(dest, content);
        File.SetLastWriteTime(dest, written);
        return true;
    }

    /// <summary>A branding.json whose logo is an absolute path would point nowhere on the other PC: returns a copy that names just the logo file (shipped beside it), or null if nothing needs changing.</summary>
    static byte[]? FixLogoPath(string brandingPath)
    {
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(brandingPath)) as System.Text.Json.Nodes.JsonObject;
            var key = node?.Select(kv => kv.Key).FirstOrDefault(k => k.Equals("LogoFile", StringComparison.OrdinalIgnoreCase));
            if (node is null || key is null || node[key]?.GetValue<string>() is not { } logo || !System.IO.Path.IsPathRooted(logo)) return null;
            node[key] = System.IO.Path.GetFileName(logo);
            return System.Text.Encoding.UTF8.GetBytes(node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { return null; }
    }

    /// <summary>Where a branding or config file has to go on this PC so it is picked up (branding.json can also be a per-user override that wins over the shared one).</summary>
    public static IEnumerable<string> SettingsTargets(string name)
    {
        yield return AppPaths.DataDir;
        if (name.Equals("branding.json", StringComparison.OrdinalIgnoreCase) && File.Exists(System.IO.Path.Combine(AppPaths.UserSettingsDir, "branding.json")))
            yield return AppPaths.UserSettingsDir;
    }

    static bool Skip(string rel) => rel.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
        || rel.StartsWith("PDQ" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);   // PDQ files point at the connected PC's paths

    /// <summary>Copies a stream while hashing it; reports progress through <paramref name="step"/>.</summary>
    static async Task<string> CopyHashAsync(Stream from, Stream to, Action<long> step, CancellationToken ct)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[1 << 20]; int n;
        while ((n = await from.ReadAsync(buf, ct)) > 0)
        {
            h.AppendData(buf, 0, n);
            await to.WriteAsync(buf.AsMemory(0, n), ct);
            step(n);
        }
        return Convert.ToHexString(h.GetHashAndReset());
    }

    public static async Task<(int Files, long Bytes)> ExportAsync(string repo, string zipPath, IEnumerable<TargetConfig> targets, Action<string> log, CancellationToken ct)
    {
        repo = Path.GetFullPath(repo);
        if (Path.GetFullPath(zipPath).StartsWith(repo + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Save the bundle outside the repository folder, otherwise it would contain itself.");
        var files = Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories).Select(f => (Full: f, Rel: Path.GetRelativePath(repo, f))).Where(x => !Skip(x.Rel)).ToList();
        var total = files.Sum(x => new FileInfo(x.Full).Length);
        var info = new BundleInfo
        {
            Created = DateTime.Now.ToString("s"), CreatedBy = $"{Environment.UserDomainName}\\{Environment.UserName} on {Environment.MachineName}",
            PatchSyncVersion = Updater.Current.ToString(),
            ClamAvDatabases = LocalAv.DbDate(LocalAv.RepoDbDir(repo))?.ToString("s") ?? "",
        };
        log($"Bundling {files.Count} files ({DirectClient.FormatSize(total)}) from {repo} ...");

        long done = 0; var last = DateTime.MinValue;
        try
        {
            await using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, useAsync: true);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

            async Task AddAsync(string full, string entryName, List<BundleFile>? listed)
            {
                var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
                entry.LastWriteTime = File.GetLastWriteTime(full);
                await using var src = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
                await using var dst = entry.Open();
                var sha = await CopyHashAsync(src, dst, n =>
                {
                    done += n;
                    if (DateTime.Now - last > TimeSpan.FromSeconds(3)) { last = DateTime.Now; log($"  {done * 100 / Math.Max(1, total)}%  {DirectClient.FormatSize(done)} of {DirectClient.FormatSize(total)}  ({Path.GetFileName(full)})"); }
                }, ct);
                listed?.Add(new BundleFile { Path = entryName, SHA256 = sha, Bytes = src.Length });
            }

            foreach (var (full, rel) in files) await AddAsync(full, RepoPrefix + rel.Replace('\\', '/'), info.Files);

            // The program and settings that travel with the repository (not listed in bundle.json's repository files).
            var self = AppPaths.ExePath;
            if (File.Exists(self)) await AddAsync(self, "PatchSync.exe", null);
            var cfg = AppPaths.DataPath("config.json");
            if (File.Exists(cfg)) await AddAsync(cfg, "config.json", null);
            // branding and Office config.xml files found where PatchSync runs, so both sides look the same
            foreach (var (name, path) in CollectSettings(targets))
            {
                var bytes = name.Equals("branding.json", StringComparison.OrdinalIgnoreCase) ? FixLogoPath(path) : null;
                if (bytes is null) await AddAsync(path, SettingsPrefix + name, info.Settings);
                else
                {
                    var e = zip.CreateEntry(SettingsPrefix + name); e.LastWriteTime = File.GetLastWriteTime(path);
                    await using (var w = e.Open()) await w.WriteAsync(bytes, ct);
                    info.Settings.Add(new BundleFile { Path = SettingsPrefix + name, SHA256 = Convert.ToHexString(SHA256.HashData(bytes)), Bytes = bytes.Length });
                }
                log($"Including {name} (branding / Office settings found beside PatchSync).");
            }
            var marker = zip.CreateEntry("airgap.txt");
            await using (var w = new StreamWriter(marker.Open())) await w.WriteAsync("Air-gapped PC: this file switches PatchSync to air-gapped mode.\r\n");

            var bj = zip.CreateEntry("bundle.json", CompressionLevel.Optimal);
            await using (var w = bj.Open()) await JsonSerializer.SerializeAsync(w, info, Json, ct);
        }
        catch { try { File.Delete(zipPath); } catch { } throw; }
        return (files.Count, total);
    }

    public sealed record ImportResult(BundleInfo Info, int Files, long Bytes, List<string> Problems, bool HasConfig, bool HasExe, List<string> SettingsUpdated);

    public static async Task<ImportResult> ImportAsync(string zipPath, string repo, Action<string> log, CancellationToken ct)
    {
        repo = Path.GetFullPath(repo);
        using var zip = ZipFile.OpenRead(zipPath);
        var bj = zip.GetEntry("bundle.json") ?? throw new InvalidOperationException("This is not a PatchSync transfer bundle (bundle.json is missing).");
        BundleInfo info;
        await using (var s = bj.Open()) info = await JsonSerializer.DeserializeAsync<BundleInfo>(s, Json, ct) ?? throw new InvalidOperationException("bundle.json could not be read.");
        var listed = info.Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var total = info.Files.Sum(f => f.Bytes);
        var problems = new List<string>(); long done = 0; var last = DateTime.MinValue; var count = 0;
        log($"Importing {info.Files.Count} files ({DirectClient.FormatSize(total)}) from a bundle made {info.Created} by {info.CreatedBy} ...");

        foreach (var f in info.Files)
        {
            ct.ThrowIfCancellationRequested();
            var entry = zip.GetEntry(f.Path);
            if (entry is null) { problems.Add($"{f.Path}: listed in the bundle but missing from it"); continue; }
            var rel = f.Path[RepoPrefix.Length..].Replace('/', Path.DirectorySeparatorChar);
            var dest = Path.GetFullPath(Path.Combine(repo, rel));
            if (!f.Path.StartsWith(RepoPrefix) || !dest.StartsWith(repo + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) { problems.Add($"{f.Path}: outside the repository, skipped"); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var part = dest + ".part";
            string sha;
            await using (var src = entry.Open())
            await using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                sha = await CopyHashAsync(src, dst, n =>
                {
                    done += n;
                    if (DateTime.Now - last > TimeSpan.FromSeconds(3)) { last = DateTime.Now; log($"  {done * 100 / Math.Max(1, total)}%  {DirectClient.FormatSize(done)} of {DirectClient.FormatSize(total)}  ({Path.GetFileName(dest)})"); }
                }, ct);
            if (!string.Equals(sha, f.SHA256, StringComparison.OrdinalIgnoreCase))
            { File.Delete(part); problems.Add($"{f.Path}: SHA256 does not match the bundle's list (damaged or altered in transit), not imported"); continue; }
            File.Move(part, dest, true);
            File.SetLastWriteTime(dest, entry.LastWriteTime.LocalDateTime);
            count++;
        }
        foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith(RepoPrefix) && e.Length > 0 && !listed.ContainsKey(e.FullName)))
            problems.Add($"{e.FullName}: in the bundle but not in its list, ignored");

        // The new bundle replaces the old install files: in each package folder the bundle covers, files from an older version that the
        // bundle does not list are removed, so the repository only holds the files that came in (and only those get scanned or exported).
        var keep = new HashSet<string>(info.Files.Select(f => Path.GetFullPath(Path.Combine(repo, f.Path[RepoPrefix.Length..].Replace('/', Path.DirectorySeparatorChar)))), StringComparer.OrdinalIgnoreCase);
        var folders = info.Files.Select(f => f.Path[RepoPrefix.Length..].Split('/')).Where(p => p.Length >= 3).Select(p => Path.Combine(repo, p[0], p[1])).Distinct(StringComparer.OrdinalIgnoreCase);
        var removed = 0;
        if (problems.Count == 0)   // only tidy up after a complete, verified import
            foreach (var folder in folders.Where(Directory.Exists))
                foreach (var old in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => !keep.Contains(Path.GetFullPath(f))).ToList())
                { try { File.Delete(old); removed++; } catch { } }
        if (removed > 0) log($"Removed {removed} older file(s) that the new bundle replaces.");

        ClearScanResults(repo);   // nothing imported has been scanned on this PC yet

        // Branding and Office config files: bring this PC in line with the connected PC when the bundle's copy is newer.
        var updated = new List<string>();
        foreach (var s in info.Settings)
        {
            var entry = zip.GetEntry(s.Path);
            if (entry is null || !s.Path.StartsWith(SettingsPrefix)) { problems.Add($"{s.Path}: listed in the bundle but missing from it"); continue; }
            byte[] data;
            await using (var es = entry.Open()) { using var ms = new MemoryStream(); await es.CopyToAsync(ms, ct); data = ms.ToArray(); }
            if (!Convert.ToHexString(SHA256.HashData(data)).Equals(s.SHA256, StringComparison.OrdinalIgnoreCase)) { problems.Add($"{s.Path}: SHA256 does not match the bundle's list, not applied"); continue; }
            var name = s.Path[SettingsPrefix.Length..];
            var changed = false;
            foreach (var dir in SettingsTargets(name)) changed |= ApplySettingsFile(name, data, entry.LastWriteTime.LocalDateTime, dir);
            if (changed) { updated.Add(name); log($"Updated {name} from the bundle."); }
        }
        return new ImportResult(info, count, done, problems, zip.GetEntry("config.json") is not null, zip.GetEntry("PatchSync.exe") is not null, updated);
    }

    /// <summary>Switches every Scanned light off (the files just arrived and have not been scanned here).</summary>
    public static void ClearScanResults(string repo)
    {
        var dirs = new List<string> { RepoLayout.LatestDir(repo) };
        dirs.AddRange(Directory.GetDirectories(repo).Where(d => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(d), @"^\d{4}-\d{2}$")));
        foreach (var d in dirs)
        {
            if (!File.Exists(Path.Combine(d, "manifest.json"))) continue;
            var m = Manifest.Load(d);
            foreach (var e in m.Entries.Values) { e.Scan = ""; e.ScanNote = ""; e.ScannedAt = ""; e.ScannedBy = ""; e.ScanEngine = ""; }
            m.Save(d);
        }
    }

    public static async Task ExtractAsync(string zipPath, string entryName, string dest)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var e = zip.GetEntry(entryName) ?? throw new FileNotFoundException(entryName + " is not in the bundle");
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        await using var s = e.Open(); await using var d = File.Create(dest);
        await s.CopyToAsync(d);
    }
}
