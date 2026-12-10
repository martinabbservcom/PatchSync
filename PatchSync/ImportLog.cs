using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Security.Cryptography;

namespace PatchSync;

/// <summary>One file that came in on a USB stick (or inside a compressed folder that was extracted) and what the scan found.</summary>
public sealed class ImportFile
{
    public string Path { get; set; } = "";      // as shown: "tools.zip > bin\a.dll"
    public long Size { get; set; }
    public string SHA256 { get; set; } = "";
    public string Status { get; set; } = "";    // "Clean", "Infected" or "NotChecked"
    public string Note { get; set; } = "";      // the signature found, or why it could not be checked
}

/// <summary>One import job: who brought what in, why, and the result of scanning it. Records are kept forever.</summary>
public sealed class ImportJob
{
    public int Seq { get; set; }
    public string When { get; set; } = "";          // local time
    public string ImportedBy { get; set; } = "";    // the name the importer typed
    public string WindowsUser { get; set; } = "";   // DOMAIN\user on MACHINE
    public string Purpose { get; set; } = "";
    public List<string> Sources { get; set; } = new();
    public List<ImportFile> Files { get; set; } = new();
    public string Result { get; set; } = "";        // "Clean", "Problem", "Warning" (some files not checked) or "Error"
    public string Engine { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Notes { get; set; } = "";         // every file, one line each
}

/// <summary>A row in the File imports list.</summary>
public sealed class ImportRow : Observable
{
    static Brush Frozen(string hex) { var b = (Brush)new BrushConverter().ConvertFromString(hex)!; b.Freeze(); return b; }
    static readonly Brush Green = Frozen("#2E9E5B"), Amber = Frozen("#E0A100"), Red = Frozen("#D14343"), Grey = Frozen("#8A8F98");

    string _live = "";
    public ImportJob Job { get; }
    public ImportRow(ImportJob job) => Job = job;
    /// <summary>Shown instead of the result while the job is still running.</summary>
    public string Live { get => _live; set { if (Set(ref _live, value)) { Raise(nameof(SummaryText)); Raise(nameof(Light)); } } }

    public string When => Job.When;
    public string ImportedBy => Job.ImportedBy;
    public string Purpose => Job.Purpose;
    public string What => string.Join("; ", Job.Sources.Select(System.IO.Path.GetFileName));
    public string SummaryText => Live.Length > 0 ? Live : Job.Summary;
    public string NotesPreview => Job.Notes;
    public Brush Light => Live.Length > 0 ? Grey : Job.Result switch { "Clean" => Green, "Warning" => Amber, _ => Red };
}

/// <summary>
/// The permanent import log. One encrypted file per month (ImportLog\yyyy-MM.implog) in the PatchSync data folder, which an upgrade never touches.
/// Every record is encrypted and authenticated (AES-GCM, with its month and line number bound in), and carries a hash of the record before it;
/// a month's first record continues from the previous month's last, so an edited, removed or reordered record, or a missing month, shows as a broken chain.
/// The key is random for this PC and protected with Windows data protection (machine scope). The app only appends; there is no delete.
/// Each month also has a short "seal" (the end of its chain) that can be written down somewhere off this PC.
/// </summary>
public static class ImportLog
{
    static string Dir => System.IO.Path.Combine(AppPaths.DataDir, "ImportLog");
    static string MonthFile(string month) => System.IO.Path.Combine(Dir, month + ".implog");
    static string KeyFile => System.IO.Path.Combine(Dir, "log.key");
    internal static Func<DateTime> Clock = () => DateTime.Now;   // replaced only by tests
    public static string CurrentMonth => Clock().ToString("yyyy-MM");
    sealed class Line { public int Seq { get; set; } public string Prev { get; set; } = ""; public string Hash { get; set; } = ""; public string JobJson { get; set; } = ""; }
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PatchSync import log v1");
    static readonly object Gate = new();
    static byte[]? _key;

    static string Chain(string prev, string json) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prev + "\n" + json)));

    static byte[] Key()
    {
        if (_key is not null) return _key;
        Directory.CreateDirectory(Dir);
        if (File.Exists(KeyFile)) return _key = ProtectedData.Unprotect(File.ReadAllBytes(KeyFile), Entropy, DataProtectionScope.LocalMachine);
        var k = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(KeyFile, ProtectedData.Protect(k, Entropy, DataProtectionScope.LocalMachine));
        return _key = k;
    }

    static string Encrypt(string plain, string month, int n)
    {
        var nonce = RandomNumberGenerator.GetBytes(12); var data = Encoding.UTF8.GetBytes(plain);
        var cipher = new byte[data.Length]; var tag = new byte[16];
        using var gcm = new AesGcm(Key(), 16);
        gcm.Encrypt(nonce, data, cipher, tag, Encoding.UTF8.GetBytes($"{month}|{n}"));
        return Convert.ToBase64String(nonce.Concat(tag).Concat(cipher).ToArray());
    }

    static string? Decrypt(string b64, string month, int n)
    {
        try
        {
            var all = Convert.FromBase64String(b64);
            var nonce = all[..12]; var tag = all[12..28]; var cipher = all[28..]; var plain = new byte[cipher.Length];
            using var gcm = new AesGcm(Key(), 16);
            gcm.Decrypt(nonce, cipher, tag, plain, Encoding.UTF8.GetBytes($"{month}|{n}"));
            return Encoding.UTF8.GetString(plain);
        }
        catch { return null; }
    }

    /// <summary>Months that have a log, newest first, always including the current month.</summary>
    public static List<string> Months()
    {
        var m = Directory.Exists(Dir) ? Directory.GetFiles(Dir, "*.implog").Select(System.IO.Path.GetFileNameWithoutExtension).Where(x => x is not null).Select(x => x!).ToList() : new List<string>();
        if (!m.Contains(CurrentMonth)) m.Add(CurrentMonth);
        return m.OrderByDescending(x => x, StringComparer.Ordinal).ToList();
    }

    sealed record Month(string Name, List<Line> Lines, bool Readable);

    static Month ReadMonth(string name)
    {
        var lines = new List<Line>(); var ok = true; var n = 0;
        if (File.Exists(MonthFile(name)))
            foreach (var raw in File.ReadAllLines(MonthFile(name)).Where(l => l.Trim().Length > 0))
            {
                n++;
                var plain = Decrypt(raw.Trim(), name, n);
                Line? l = null;
                if (plain is not null) try { l = JsonSerializer.Deserialize<Line>(plain, Opts); } catch { }
                if (l is null) { ok = false; break; }   // cannot be decrypted: edited, moved or damaged from here on
                lines.Add(l);
            }
        return new Month(name, lines, ok);
    }

    /// <summary>The records of one month, plus a one-line statement on whether the whole log (every month) is intact.</summary>
    public static (List<ImportJob> Jobs, string Integrity, bool Ok) Load(string month)
    {
        var jobs = new List<ImportJob>();
        try
        {
            var names = Months().OrderBy(x => x, StringComparer.Ordinal).Where(x => File.Exists(MonthFile(x))).ToList();
            var prev = ""; var seq = 0; var ok = true; var msg = ""; string seal = ""; var total = 0;
            foreach (var name in names)
            {
                var m = ReadMonth(name);
                foreach (var l in m.Lines)
                {
                    if (ok && (l.Seq != seq + 1 || l.Prev != prev || l.Hash != Chain(prev, l.JobJson))) { ok = false; msg = $"record {l.Seq} in {name} does not follow on from the one before it"; }
                    prev = l.Hash; seq = l.Seq; total++;
                    if (name == month) { var j = JsonSerializer.Deserialize<ImportJob>(l.JobJson, Opts); if (j is not null) jobs.Add(j); }
                }
                if (!m.Readable && ok) { ok = false; msg = $"{name} has a record that cannot be decrypted"; }
                if (name == month && m.Lines.Count > 0) seal = Seal(m.Lines[^1].Hash);
            }
            var tail = seal.Length > 0 ? $"  Seal for {month}: {seal}" : "";
            return (jobs, ok ? $"Import log: chain intact across {names.Count} month(s), {total} record(s).{tail}" : $"WARNING: the import log has been altered or damaged ({msg}).{tail}", ok);
        }
        catch (Exception ex) { return (jobs, "WARNING: the import log could not be read: " + ex.Message, false); }
    }

    /// <summary>The end of a month's chain in a short form to write down somewhere off this PC.</summary>
    public static string Seal(string hash) => hash.Length >= 16 ? string.Join("-", Enumerable.Range(0, 4).Select(i => hash.Substring(i * 4, 4))) : hash;

    /// <summary>Adds a finished job to this month's log (opening it, or starting it if it is a new month) and returns it with its record number.</summary>
    public static ImportJob Append(ImportJob job)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Dir);
            // continue from the last record of the newest month that has one
            string prev = ""; var seq = 0;
            foreach (var name in Months().OrderByDescending(x => x, StringComparer.Ordinal).Where(x => File.Exists(MonthFile(x))))
            {
                var m = ReadMonth(name);
                if (!m.Readable) throw new InvalidOperationException($"The import log for {name} is damaged or has been altered, so a new record cannot be added safely. Ask an administrator.");
                if (m.Lines.Count == 0) continue;
                prev = m.Lines[^1].Hash; seq = m.Lines[^1].Seq; break;
            }
            var month = CurrentMonth;
            var existing = File.Exists(MonthFile(month)) ? File.ReadAllLines(MonthFile(month)).Count(l => l.Trim().Length > 0) : 0;
            job.Seq = seq + 1;
            var json = JsonSerializer.Serialize(job, Opts);
            var plain = JsonSerializer.Serialize(new Line { Seq = job.Seq, Prev = prev, Hash = Chain(prev, json), JobJson = json }, Opts);
            var bytes = Encoding.UTF8.GetBytes(Encrypt(plain, month, existing + 1) + Environment.NewLine);
            using var fs = new FileStream(MonthFile(month), FileMode.Append, FileAccess.Write, FileShare.Read);
            fs.Write(bytes, 0, bytes.Length); fs.Flush(true);
            return job;
        }
    }
}
