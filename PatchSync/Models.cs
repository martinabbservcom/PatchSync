using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace PatchSync;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

// ---- config.json (same schema the PowerShell prototype used) ----
public sealed class TargetConfig
{
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Query { get; set; } = "";     // {YYYY-MM} is replaced with the cycle month
    public string Include { get; set; } = "";   // regex a catalog title must match
    public string Exclude { get; set; } = "";   // regex a catalog title must NOT match
    public string Type { get; set; } = "Catalog"; // "Catalog" (Update Catalog search) or "Url" (direct download)
    public string Url { get; set; } = "";         // Type=Url: the download link (redirects are followed)
    public bool VerifySignature { get; set; }     // Type=Url: require a valid Microsoft Authenticode signature
    public string Command { get; set; } = "";     // Type=ClamAV: path to cvdupdate (default: "cvdupdate" on PATH)

    // Type=Web: read the latest version from a vendor page or API, then build or find the download link.
    public string VersionUrl { get; set; } = "";     // page or API to read
    public string VersionRegex { get; set; } = "";   // first capture group = the version
    public string DownloadRegex { get; set; } = "";  // optional: first capture group (or whole match) = the download URL; else Url with {version}

    public string SignerName { get; set; } = "";     // with VerifySignature: text the signing certificate's subject must contain (blank = any valid signature)
    public string InstallArgs { get; set; } = "";    // PDQ export: silent-install switches (blank = default for the file type)
    public bool PdqSkip { get; set; }                // PDQ export: leave this package out (for tools that are not installers)

    public string ExpectedHash { get; set; } = "";   // integrity: a hash pasted from the vendor (MD5/SHA-1/SHA-256/SHA-512, recognised by length)
    public string HashUrl { get; set; } = "";        // integrity: a vendor checksum page or file to read the hash from
    public string ConfigFile { get; set; } = "";     // Type=Office: the Office Deployment Tool config.xml to use (blank = office-config.xml in the data folder)
    public string Parent { get; set; } = "";         // list only: show this package indented under another one (for example .NET under its OS)
}

public sealed class AppConfig
{
    public string RepositoryPath { get; set; } = "";
    /// <summary>Where the repository will live as seen by PDQ Deploy on the air-gapped side (for example \\server\PatchRepo).
    /// Used only when exporting PDQ packages; empty means the repository path on this machine.</summary>
    public string PdqSourcePath { get; set; } = "";
    public List<TargetConfig> Targets { get; set; } = new();

    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static AppConfig Load(string path)
    {
        if (!File.Exists(path))
        {
            // First run: write the default package list that ships inside the exe.
            using var res = typeof(AppConfig).Assembly.GetManifestResourceStream("default-config.json");
            if (res is not null)
            {
                using var reader = new StreamReader(res);
                var text = reader.ReadToEnd();
                if (AppPaths.Kind == InstallKind.User)   // an installed copy keeps big downloads out of the program folder
                {
                    var docs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PatchSync Repository");
                    text = System.Text.RegularExpressions.Regex.Replace(text, "\"RepositoryPath\"\\s*:\\s*\"Repo\"", "\"RepositoryPath\":  " + JsonSerializer.Serialize(docs));
                }
                File.WriteAllText(path, text);
            }
        }
        var cfg = File.Exists(path) ? JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), Opts) ?? new() : new();
        // Relative repository paths (the default is "Repo") are resolved next to the exe.
        cfg.RepositoryPath = Path.GetFullPath(string.IsNullOrWhiteSpace(cfg.RepositoryPath) ? "Repo" : cfg.RepositoryPath, AppPaths.DataDir);
        if (cfg.FixTypes() > 0 && File.Exists(path)) { try { cfg.Save(path); } catch { } }
        return cfg;
    }

    /// <summary>What was corrected by FixTypes, for the log.</summary>
    [JsonIgnore] public List<string> Migrated { get; } = new();

    /// <summary>Makes sure every package has the right Type (an older list may predate the Office type, or have a blank/unknown one).</summary>
    int FixTypes()
    {
        string[] known = { "Catalog", "Url", "Web", "ClamAV", "Office" };
        foreach (var t in Targets)
        {
            var was = t.Type;
            var url = (t.Url ?? "").Trim();
            var odt = url.Contains("officecdn.microsoft.com", StringComparison.OrdinalIgnoreCase) && url.EndsWith("setup.exe", StringComparison.OrdinalIgnoreCase);
            var type = known.FirstOrDefault(k => k.Equals(was, StringComparison.OrdinalIgnoreCase));
            if (type is null)   // blank or unrecognised: work it out from what the row has
                type = !string.IsNullOrWhiteSpace(t.Query) ? "Catalog" : !string.IsNullOrWhiteSpace(t.VersionUrl) ? "Web" : url.Length > 0 ? "Url"
                     : !string.IsNullOrWhiteSpace(t.Command) ? "ClamAV" : "Catalog";
            if (odt && (type == "Url" || type == "Web")) type = "Office";                       // the Office Deployment Tool link is an Office row
            else if (type == "Catalog" && string.IsNullOrWhiteSpace(t.Query) && url.Length > 0) type = "Url";   // a link but no catalog search
            else if (type == "Url" && !string.IsNullOrWhiteSpace(t.VersionUrl)) type = "Web";    // a vendor page to read the link from
            if (type == "Office") t.PdqSkip = true;                                             // Office is not a PDQ package
            if (type != was) { t.Type = type; Migrated.Add($"{t.Name}: Type {(string.IsNullOrWhiteSpace(was) ? "(blank)" : was)} -> {type}"); }
        }
        return Migrated.Count;
    }

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Opts));
}

// ---- <repo>\<yyyy-MM>\manifest.json (same schema as the PowerShell prototype) ----
public sealed class ManifestFile
{
    public string File { get; set; } = "";
    public string SHA256 { get; set; } = "";
    public long Bytes { get; set; }
}

public sealed class ManifestEntry
{
    public string Title { get; set; } = "";
    public string KB { get; set; } = "";
    public string Folder { get; set; } = "";
    public List<ManifestFile> Files { get; set; } = new();
    public string Downloaded { get; set; } = "";
    public string Integrity { get; set; } = "";       // "Verified", "Failed", or empty when there was nothing to compare against
    public string IntegrityNote { get; set; } = "";   // what was compared, and against what
}

public sealed class Manifest
{
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    public Dictionary<string, ManifestEntry> Entries { get; private set; } = new();

    public static Manifest Load(string monthDir)
    {
        var m = new Manifest();
        var p = Path.Combine(monthDir, "manifest.json");
        if (File.Exists(p))
        {
            try { m.Entries = JsonSerializer.Deserialize<Dictionary<string, ManifestEntry>>(File.ReadAllText(p), Opts) ?? new(); }
            catch { /* unreadable manifest: treat as empty, it is rebuilt on next download */ }
        }
        return m;
    }

    public void Save(string monthDir)
    {
        Directory.CreateDirectory(monthDir);
        File.WriteAllText(Path.Combine(monthDir, "manifest.json"), JsonSerializer.Serialize(Entries, Opts));
    }
}

// ---- GUI row ----
public enum PatchStatus { Unchecked, UpToDate, UpdateAvailable, NotPublished, Error }

public sealed class PatchRow : Observable
{
    string _name = "", _query = "", _include = "", _exclude = "";
    bool _enabled = true;
    PatchStatus _status = PatchStatus.Unchecked;
    string _statusText = "Not checked", _latestTitle = "", _latestKb = "", _repoKb = "", _size = "", _lastChecked = "";

    public string Name { get => _name; set { if (Set(ref _name, value)) Raise(nameof(DisplayName)); } }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public string Query { get => _query; set => Set(ref _query, value); }
    public string Include { get => _include; set => Set(ref _include, value); }
    public string Exclude { get => _exclude; set => Set(ref _exclude, value); }

    public string LatestTitle { get => _latestTitle; set => Set(ref _latestTitle, value); }
    public string LatestKb { get => _latestKb; set => Set(ref _latestKb, value); }
    public string RepoKb { get => _repoKb; set => Set(ref _repoKb, value); }
    public string Size { get => _size; set => Set(ref _size, value); }
    public string LastChecked { get => _lastChecked; set => Set(ref _lastChecked, value); }
    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public string? CatalogId { get; set; }

    public PatchStatus Status
    {
        get => _status;
        set { if (Set(ref _status, value)) Raise(nameof(LightBrush)); }
    }

    static readonly Brush Green = Frozen("#2E9E5B"), Amber = Frozen("#E0A100"), Red = Frozen("#D14343"), Grey = Frozen("#8A8F98");
    static Brush Frozen(string hex) { var b = (Brush)new BrushConverter().ConvertFromString(hex)!; b.Freeze(); return b; }

    public Brush LightBrush => Status switch
    {
        PatchStatus.UpToDate => Green,
        PatchStatus.UpdateAvailable => Amber,
        PatchStatus.Error => Red,
        _ => Grey,
    };

    // Live work state: the row being checked or downloaded is highlighted, shows a spinner and a progress bar.
    bool _active; double _progress = -1;
    public bool IsActive
    {
        get => _active;
        set { if (Set(ref _active, value) && !value) { Progress = -1; } }
    }
    /// <summary>0-100, or -1 when the amount is not known (the bar then just animates).</summary>
    public double Progress { get => _progress; set { if (Set(ref _progress, value)) Raise(nameof(IsIndeterminate)); } }
    public bool IsIndeterminate => _progress < 0;

    /// <summary>Shows "Downloading 42%  (1.2 GB of 2.9 GB)". An estimated total (from the last download) never reaches 100 until finished.</summary>
    public void ReportBytes(string verb, long done, long total, bool estimate = false)
    {
        var size = DirectClient.FormatSize(done);
        if (total <= 0) { Progress = -1; StatusText = $"{verb} {size}"; return; }
        var pct = Math.Min(100.0, done * 100.0 / total);
        if (estimate) pct = Math.Min(pct, 99);
        Progress = pct;
        StatusText = $"{verb} {pct:0}%  ({size} of {(estimate ? "about " : "")}{DirectClient.FormatSize(total)})";
    }

    string _type = "Catalog", _url = "";
    bool _verify;
    public string Type
    {
        get => _type;
        set
        {
            if (!Set(ref _type, value)) return;
            // the details form shows different fields per type
            Raise(nameof(IsCatalog)); Raise(nameof(IsUrl)); Raise(nameof(IsWeb)); Raise(nameof(IsClam)); Raise(nameof(IsOffice)); Raise(nameof(IsDownloadType));
        }
    }
    public bool IsCatalog => !IsUrl && !IsWeb && !IsClam && !IsOffice;
    public bool IsOffice => Type.Equals("Office", StringComparison.OrdinalIgnoreCase);
    public string ConfigFile { get; set; } = "";
    public bool IsDownloadType => IsUrl || IsWeb;   // direct URL or vendor-page packages: signature options apply
    public string Url { get => _url; set => Set(ref _url, value); }
    public bool VerifySignature { get => _verify; set => Set(ref _verify, value); }
    public bool IsUrl => Type.Equals("Url", StringComparison.OrdinalIgnoreCase);
    public bool IsClam => Type.Equals("ClamAV", StringComparison.OrdinalIgnoreCase);
    public bool IsWeb => Type.Equals("Web", StringComparison.OrdinalIgnoreCase);
    public string Command { get; set; } = "";
    public string VersionUrl { get; set; } = "";
    public string VersionRegex { get; set; } = "";
    public string DownloadRegex { get; set; } = "";
    public string SignerName { get; set; } = "";
    public string InstallArgs { get; set; } = "";
    public bool PdqSkip { get; set; }
    public string ExpectedHash { get; set; } = "";
    public string HashUrl { get; set; } = "";
    string _parent = "";
    public string Parent { get => _parent; set { if (Set(ref _parent, value)) { Raise(nameof(IsChild)); Raise(nameof(ChildMargin)); Raise(nameof(DisplayName)); } } }
    public bool IsChild => !string.IsNullOrWhiteSpace(Parent);
    public System.Windows.Thickness ChildMargin => new(IsChild ? 26 : 0, 0, 0, 0);
    public string DisplayName => IsChild ? "\u2514 " + Name : Name;

    // Integrity light: green = hash matches, red = hash does not match, amber = downloaded but no hash available, grey = not downloaded.
    string _integrity = "", _integrityText = "No hash check yet";
    public string Integrity
    {
        get => _integrity;
        set { if (Set(ref _integrity, value)) Raise(nameof(IntegrityBrush)); }
    }
    public string IntegrityText { get => _integrityText; set => Set(ref _integrityText, value); }
    public Brush IntegrityBrush => Integrity switch { "Verified" => Green, "Failed" => Red, "NoHash" => Amber, _ => Grey };

    public static PatchRow From(TargetConfig t) => new()
        { Name = t.Name, Enabled = t.Enabled, Query = t.Query, Include = t.Include, Exclude = t.Exclude,
          Type = t.Type, Url = t.Url, VerifySignature = t.VerifySignature, Command = t.Command,
          VersionUrl = t.VersionUrl, VersionRegex = t.VersionRegex, DownloadRegex = t.DownloadRegex,
          SignerName = t.SignerName, InstallArgs = t.InstallArgs, PdqSkip = t.PdqSkip,
          ExpectedHash = t.ExpectedHash, HashUrl = t.HashUrl, Parent = t.Parent, ConfigFile = t.ConfigFile };

    public TargetConfig ToConfig() => new()
        { Name = Name, Enabled = Enabled, Query = Query, Include = Include, Exclude = Exclude,
          Type = Type, Url = Url, VerifySignature = VerifySignature, Command = Command,
          VersionUrl = VersionUrl, VersionRegex = VersionRegex, DownloadRegex = DownloadRegex,
          SignerName = SignerName, InstallArgs = InstallArgs, PdqSkip = PdqSkip,
          ExpectedHash = ExpectedHash, HashUrl = HashUrl, Parent = Parent, ConfigFile = ConfigFile };
}
