using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;

namespace PatchSync;

public sealed class AsyncCommand : ICommand
{
    readonly Func<Task> _run; readonly Func<bool> _can;
    public AsyncCommand(Func<Task> run, Func<bool> can) { _run = run; _can = can; }
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? p) => _can();
    public async void Execute(object? p) => await _run();
    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class MainViewModel : Observable
{
    public static string ConfigPath => AppPaths.DataPath("config.json");

    readonly AppConfig _config;
    readonly PatchService _service;
    readonly List<AsyncCommand> _commands = new();
    bool _busy; string _log = ""; string _nextText = "";

    public ObservableCollection<PatchRow> Rows { get; } = new();
    public string Month { get; }
    public string RepositoryPath
    {
        get => _config.RepositoryPath;
        set { if (_config.RepositoryPath != value) { _config.RepositoryPath = value; _service.RepositoryPath = value; Raise(); } }
    }
    public string NextText { get => _nextText; private set => Set(ref _nextText, value); }
    /// <summary>Air-gapped mode (airgap.txt present): no internet features, so their buttons are removed rather than disabled.</summary>
    public bool IsAirGapped => AppPaths.AirGapped;
    public bool IsNotAirGapped => !AppPaths.AirGapped;
    public string LogText { get => _log; private set => Set(ref _log, value); }
    public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) _commands.ForEach(c => c.Refresh()); } }

    ReleaseInfo? _release; string _updateText = ""; bool _updateAvailable;
    public string UpdateText { get => _updateText; private set => Set(ref _updateText, value); }
    public bool UpdateAvailable { get => _updateAvailable; private set => Set(ref _updateAvailable, value); }
    public string ThemeButtonText => ThemeManager.IsDark ? "Light mode" : "Dark mode";
    public ICommand ToggleThemeCommand { get; }
    public ICommand CheckAppUpdateCommand { get; }
    public ICommand InstallUpdateCommand { get; }

    async Task CheckAppUpdate(bool silent)
    {
        try
        {
            var rel = await Updater.GetLatestAsync();
            if (rel is not null && Updater.IsNewer(rel))
            { _release = rel; UpdateAvailable = true; UpdateText = $"Update available: {rel.Tag} (you have v{Updater.Current})"; }
            else
            { UpdateAvailable = false; UpdateText = silent ? "" : $"PatchSync v{Updater.Current} is up to date"; }
        }
        catch (Exception ex)
        {
            UpdateText = silent ? "" : "App update check failed";
            if (!silent) Append("App update check failed: " + ex.Message);
        }
    }

    async Task InstallUpdate()
    {
        if (_release is null) return;
        var notes = _release.Notes.Length > 600 ? _release.Notes[..600] + "..." : _release.Notes;
        if (MessageBox.Show($"Install PatchSync {_release.Tag} and restart?\n\n{notes}", "Update PatchSync",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (AppPaths.Kind == InstallKind.Machine && !AppPaths.IsAdmin)
        {
            // Program Files is not writable by normal users: let an elevated copy do the update, then reopen unelevated.
            try { Process.Start(new ProcessStartInfo(AppPaths.ExePath, "--update-and-restart") { UseShellExecute = true, Verb = "runas" }); }
            catch (System.ComponentModel.Win32Exception)   // the permission prompt was cancelled or timed out: stay open
            { Append("Update cancelled: Windows did not give permission to update PatchSync."); return; }
            Application.Current.Shutdown();
            return;
        }
        IsBusy = true;
        try
        {
            Append($"Downloading {_release.Tag} ...");
            await Updater.ApplyAsync(_release);
            Append("Update installed, restarting.");
            Updater.Relaunch();
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Append("Update failed: " + ex.Message);
            MessageBox.Show(ex.Message, "Update failed");
        }
        finally { IsBusy = false; }
    }

    /// <summary>Headless: check and install the latest release without prompting (used for testing / scripting).</summary>
    public static async Task<int> RunUpdateAsync()
    {
        var logPath = AppPaths.DataPath("PatchSync-update.log");
        void Log(string l) => File.AppendAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {l}{Environment.NewLine}");
        try
        {
            Log($"running v{Updater.Current}");
            var rel = await Updater.GetLatestAsync();
            if (rel is null) { Log("no release found"); return 0; }
            if (!Updater.IsNewer(rel)) { Log($"up to date (latest {rel.Tag})"); return 0; }
            Log($"installing {rel.Tag} ...");
            await Updater.ApplyAsync(rel);
            Log("installed; restart to use the new version");
            return 0;
        }
        catch (Exception ex) { Log("failed: " + ex.Message); return 1; }
    }

    public ObservableCollection<ImportRow> ImportJobs { get; } = new();
    string _importIntegrity = "";
    public string ImportIntegrity { get => _importIntegrity; private set => Set(ref _importIntegrity, value); }
    public ICommand ImportFilesCommand { get; private set; } = null!;
    public ICommand ImportFolderCommand { get; private set; } = null!;
    public ICommand ExportBundleCommand { get; }
    public ICommand ImportBundleCommand { get; }
    public ICommand InstallAvCommand { get; }
    AsyncCommand? _installAv;
    public ICommand ScanCommand { get; }
    public ICommand CheckCommand { get; }
    public ICommand DownloadOutdatedCommand { get; }
    public ICommand ExportPdqCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand AddCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand OpenRepoCommand { get; }
    public ICommand VerifyHashCommand { get; }

    PatchRow? _selectedRow; int _bottomTab;
    public PatchRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (_selectedRow != value) SaveIfChanged();      // leaving a row saves whatever was edited on it
            if (!Set(ref _selectedRow, value)) return;
            Raise(nameof(HasSelection));
            if (value is not null && !IsAirGapped) BottomTab = 0;      // show the details form when a package is picked
        }
    }
    public bool HasSelection => _selectedRow is not null;
    /// <summary>0 = Package details, 1 = Log.</summary>
    public int BottomTab { get => _bottomTab; set => Set(ref _bottomTab, value); }

    AsyncCommand Cmd(Func<Task> run, bool needsIdle = true)
    {
        var c = new AsyncCommand(run, () => !needsIdle || !IsBusy);
        _commands.Add(c);
        return c;
    }

    public MainViewModel()
    {
        _config = AppConfig.Load(ConfigPath);
        _service = new PatchService(_config.RepositoryPath) { Log = Append };
        foreach (var t in _config.Targets) { var row = PatchRow.From(t); Rows.Add(row); WatchEnabled(row); }
        if (IsAirGapped) { foreach (var r in Rows.ToList()) { _service.LoadOffline(r); if (_service.FindEntry(r) is null) Rows.Remove(r); } }

        foreach (var m in _config.Migrated) Append("List fixed: " + m);
        _savedJson = Snapshot();
        var today = DateTime.Today;
        Month = IsAirGapped ? NewestMonth(_config.RepositoryPath) ?? PatchTuesday.CycleMonth(today) : PatchTuesday.CycleMonth(today);
        SortRows();
        if (!IsAirGapped) foreach (var r in Rows) { _service.LoadIntegrity(r, Month); if (r.IsManual) r.ManualFolder = _service.FolderFor(r); }
        var next = PatchTuesday.Next(today);
        NextText = IsAirGapped ? AirGapSummary() : $"Cycle {Month}   |   Next Patch Tuesday: {next:dddd d MMMM yyyy} ({(next - today).Days} days)";

        ToggleThemeCommand = Cmd(() => { ThemeManager.Toggle(); Raise(nameof(ThemeButtonText)); return Task.CompletedTask; }, needsIdle: false);
        CheckAppUpdateCommand = Cmd(() => CheckAppUpdate(false));
        InstallUpdateCommand = Cmd(InstallUpdate);
        if (!IsAirGapped) _ = CheckAppUpdate(silent: true);
        ExportBundleCommand = Cmd(() => Run(ExportBundle));
        ImportBundleCommand = Cmd(() => Run(ImportBundle));
        _installAv = new AsyncCommand(() => Run(ct => InstallAvAsync()), () => !IsBusy && !LocalAv.Installed);   // greyed out once ClamAV is installed
        _commands.Add(_installAv); InstallAvCommand = _installAv;
        _installDef = new AsyncCommand(() => Run(InstallDefender), () => !IsBusy && LocalDefender.RepoIsNewer(RepositoryPath));
        _commands.Add(_installDef); InstallDefenderCommand = _installDef;
        if (IsAirGapped) { RefreshAvStatus(); LoadImportLog(); }
        ImportFilesCommand = Cmd(() => Run(ct => ImportFlow(PickFiles(), ct), showLog: false));
        ImportFolderCommand = Cmd(() => Run(ct => ImportFlow(PickFolder(), ct), showLog: false));
        ScanCommand = Cmd(() => Run(ScanAll));
        CheckCommand = Cmd(() => Run(CheckAll));
        DownloadOutdatedCommand = Cmd(DownloadOrStop, needsIdle: false);
        ExportPdqCommand = Cmd(() => { ExportPdq(); return Task.CompletedTask; });
        SaveCommand = Cmd(() => { Save(); return Task.CompletedTask; });
        AddCommand = Cmd(() => { var nr = new PatchRow { Name = "New-Package", Query = "{YYYY-MM} ", Exclude = "Preview|Dynamic" }; Rows.Add(nr); WatchEnabled(nr); EnabledSummaryChanged?.Invoke(); return Task.CompletedTask; });
        RemoveCommand = Cmd(() => { if (SelectedRow is not null) { Rows.Remove(SelectedRow); EnabledSummaryChanged?.Invoke(); } return Task.CompletedTask; });
        VerifyHashCommand = Cmd(async () =>
        {
            if (SelectedRow is null) return;
            IsBusy = true;
            try { await _service.VerifyStoredAsync(SelectedRow, Month); }
            catch (Exception ex) { Append("Verify failed: " + ex.Message); }
            finally { IsBusy = false; }
        });
        OpenRepoCommand = Cmd(() => { Directory.CreateDirectory(RepositoryPath); Process.Start("explorer.exe", RepositoryPath); return Task.CompletedTask; }, needsIdle: false);
    }

    // While a bundle import or a bundle scan runs, every log line is also kept so the whole history can go into the permanent record.
    List<string>? _capture;
    readonly object _captureLock = new();
    List<string> TakeCapture() { lock (_captureLock) return _capture is null ? new List<string>() : new List<string>(_capture); }

    public void Append(string line)
    {
        var stamped = $"{DateTime.Now:HH:mm:ss}  {line}";
        lock (_captureLock) _capture?.Add(stamped);
        Application.Current.Dispatcher.Invoke(() => LogText += stamped + Environment.NewLine);
    }

    CancellationTokenSource? _cts;
    /// <summary>True while a check or download is running and can be stopped.</summary>
    public bool CanStop { get => _canStop; private set { if (Set(ref _canStop, value)) Raise(nameof(DownloadButtonText)); } }
    bool _canStop;
    // Guide for the connected PC: highlight only the next step (check, then download what is outdated, then export).
    IEnumerable<PatchRow> Active => Rows.Where(r => r.Enabled);
    bool NeedsCheck => !Active.Any() || Active.Any(r => r.Status == PatchStatus.Unchecked);
    bool NeedsDownload => Active.Any(r => r.Status == PatchStatus.UpdateAvailable);
    public bool HighlightCheck => NeedsCheck;
    public bool HighlightDownload => !NeedsCheck && NeedsDownload;
    public bool HighlightExport => !NeedsCheck && !NeedsDownload;
    void RaiseSteps() { Raise(nameof(HighlightCheck)); Raise(nameof(HighlightDownload)); Raise(nameof(HighlightExport)); }
    public string DownloadButtonText => CanStop ? "Stop" : "Download all outdated";

    async Task Run(Func<CancellationToken, Task> work, bool showLog = true)
    {
        if (showLog) BottomTab = 1;      // show the log while something is running
        IsBusy = true;
        using var cts = _cts = new CancellationTokenSource();
        CanStop = true;
        try { await work(cts.Token); }
        catch (OperationCanceledException) { Append("Stopped. Anything half-finished was left for the next run."); }
        catch (Exception ex) { Append("Error: " + ex.Message); }
        finally { CanStop = false; _cts = null; IsBusy = false; SaveIfChanged(); }
    }

    /// <summary>The Download all outdated button doubles as Stop while a run is in progress.</summary>
    Task DownloadOrStop()
    {
        if (CanStop) { Append("Stopping ..."); _cts?.Cancel(); return Task.CompletedTask; }
        if (IsBusy) return Task.CompletedTask;
        return Run(ct => Download(r => r.Enabled && r.Status == PatchStatus.UpdateAvailable, ct));
    }

    /// <summary>Raised when a row starts being worked on, so the list can scroll to it.</summary>
    public event Action<PatchRow>? RowActivated;
    void Activate(PatchRow r, string text) { r.StatusText = text; r.IsActive = true; RowActivated?.Invoke(r); }

    async Task CheckAll(CancellationToken ct)
    {
        if (IsAirGapped) return;
        Append($"Checking {Month} against the Update Catalog ...");
        foreach (var r in Rows.Where(r => r.Enabled))
        {
            Activate(r, "Checking ...");
            try { await _service.CheckAsync(r, Month, ct); } finally { r.IsActive = false; }
        }
        Append("Check complete.");
    }

    async Task Download(Func<PatchRow, bool> pick, CancellationToken ct)
    {
        if (IsAirGapped) return;
        var list = Rows.Where(pick).ToList();
        if (list.Count == 0) { Append("Nothing to download. Run Check first, or tick rows."); return; }
        foreach (var r in list)
        {
            Activate(r, "Starting download ...");
            try { await _service.DownloadAsync(r, Month, ct); } finally { r.IsActive = false; }
        }
    }

    /// <summary>The per-row download button: asks first, then downloads just that package.</summary>
    public async Task DownloadRowAsync(PatchRow row)
    {
        if (IsBusy) { MessageBox.Show("Something is already running. Wait for it to finish first.", "Download"); return; }
        if (row.IsManual)
        {
            var folder = _service.FolderFor(row);
            var note = string.IsNullOrWhiteSpace(row.Notes) ? "" : "\n\n" + row.Notes;
            if (MessageBox.Show($"{row.Name} cannot be downloaded automatically.\n\nOpen its download page{(string.IsNullOrWhiteSpace(row.WantVersion) ? "" : $" (you need {row.WantVersion})")} and the folder to save the file in?\n\n{folder}{note}",
                    "Download manually", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;
            try
            {
                Directory.CreateDirectory(folder);
                if (!string.IsNullOrWhiteSpace(row.Url)) Process.Start(new ProcessStartInfo(row.Url) { UseShellExecute = true });
                Process.Start("explorer.exe", folder);
            }
            catch (Exception ex) { Append("Could not open it: " + ex.Message); }
            return;
        }
        var what = row.IsClam ? "update the ClamAV virus databases"
            : row.IsOffice ? "download the customised Office installer (this is several GB and can take a long while)"
            : $"download the latest {row.Name}";
        if (MessageBox.Show($"Do you want to {what} now?\n\nIt will be saved to the repository folder:\n{RepositoryPath}",
                "Download Now", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await Run(ct => Download(r => r == row, ct));
    }

    void ExportPdq()
    {
        try
        {
            var src = string.IsNullOrWhiteSpace(_config.PdqSourcePath) ? RepositoryPath : _config.PdqSourcePath;
            var r = PdqExporter.Export(RepositoryPath, src, Month, Rows.GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First().ToConfig()));
            Append($"PDQ export: {r.Written} package file(s) written to {r.OutputDir} (installer paths point at {src}).");
            if (string.IsNullOrWhiteSpace(_config.PdqSourcePath))
                Append("Tip: set PdqSourcePath in config.json to the repository location as PDQ Deploy sees it, e.g. \\\\server\\PatchRepo.");
            Process.Start("explorer.exe", r.OutputDir);
        }
        catch (Exception ex) { Append("PDQ export failed: " + ex.Message); MessageBox.Show(ex.Message, "Export to PDQ"); }
    }

    // ---- Transfer bundle, and the air-gapped side: import, ClamAV, scan ----
    static string? NewestMonth(string repo) =>
        Directory.Exists(repo) ? Directory.GetDirectories(repo).Select(Path.GetFileName).Where(n => System.Text.RegularExpressions.Regex.IsMatch(n!, @"^\d{4}-\d{2}$")).OrderByDescending(n => n).FirstOrDefault() : null;

    string AirGapSummary() => $"AIR-GAPPED   |   {LocalAv.Describe()}";

    async Task ExportBundle(CancellationToken ct)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save the transfer bundle (choose where it goes, for example a USB drive)", Filter = "Transfer bundle (*.zip)|*.zip", FileName = $"PatchSync-Transfer-{DateTime.Now:yyyyMMdd}.zip",
            InitialDirectory = DriveInfo.GetDrives().FirstOrDefault(d => d.DriveType == DriveType.Removable && d.IsReady)?.RootDirectory.FullName ?? "",
        };
        if (dlg.ShowDialog() != true) return;
        var (files, bytes) = await BundleService.ExportAsync(RepositoryPath, dlg.FileName, _config.Targets, Append, ct);
        Append($"Bundle written: {dlg.FileName} ({files} repository files, {DirectClient.FormatSize(bytes)} before compression). Copy it to the air-gapped PC; it carries PatchSync.exe too.");
        Process.Start("explorer.exe", $"/select,\"{dlg.FileName}\"");
    }

    async Task ImportBundle(CancellationToken ct)
    {
        var usb = DriveInfo.GetDrives().FirstOrDefault(d => d.DriveType == DriveType.Removable && d.IsReady)?.RootDirectory.FullName;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose the transfer bundle (it is unzipped into this PC's repository, replacing older files)",
            Filter = "Transfer bundle (*.zip)|*.zip", InitialDirectory = usb ?? "",
        };
        if (dlg.ShowDialog() != true) return;
        // who is bringing this in, and why: the same questions as any other import
        var ask = new ImportDetailsWindow(
            new[] { "Bundle: " + dlg.FileName, "Into the repository: " + RepositoryPath },
            "Import the transfer bundle", "This bundle will be unzipped into this PC's repository (replacing older files) and every file checked against the bundle's list:",
            "What is this bundle for?", "Import the bundle", $"Transfer bundle {Path.GetFileNameWithoutExtension(dlg.FileName)}", _lastImporter?.Who ?? "") { Owner = Application.Current.MainWindow };
        if (ask.ShowDialog() != true) return;
        var by = (Who: ask.ImportedBy, Purpose: ask.Purpose);
        _lastImporter = by;

        // the import itself goes on the permanent record straight away, whatever happens next
        lock (_captureLock) _capture = new List<string>();
        Append($"Bundle import started by {by.Who}: {by.Purpose}");
        Append($"Importing the transfer bundle {dlg.FileName} ...");
        BundleService.ImportResult? r = null; string? failure = null;
        try { r = await ImportBundleCore(dlg.FileName, ct); }
        catch (Exception ex) { failure = ex is OperationCanceledException ? "Stopped before the import finished" : "The import failed: " + ex.Message; Append(failure); }
        RecordBundleImport(dlg.FileName, by, r, failure);
        lock (_captureLock) _capture = null;
        if (r is null) { if (failure!.StartsWith("Stopped")) throw new OperationCanceledException(); return; }

        if (await ImportBundleAfter(r, dlg.FileName, ct)) return;   // the program is restarting
        if (r.Problems.Count == 0
            && MessageBox.Show("The bundle is imported. Scan it now?\n\nNothing in it should be used until it has been scanned.", "Import bundle", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            await ScanAll(ct);
    }

    (string Who, string Purpose)? _lastImporter;
    int _lastBundleEntry;

    async Task<BundleService.ImportResult> ImportBundleCore(string bundleFile, CancellationToken ct)
    {
        var r = await BundleService.ImportAsync(bundleFile, RepositoryPath, Append, ct);
        Append($"Imported {r.Files} of {r.Info.Files.Count} files. The Scanned lights are off until you scan.");
        foreach (var p in r.Problems) Append("PROBLEM: " + p);

        if (r.HasConfig)   // the package list that describes what the bundle holds
        {
            var tmp = Path.Combine(AppPaths.TempDir, "patchsync-bundle-config.json");
            await BundleService.ExtractAsync(bundleFile, "config.json", tmp);
            var parsed = AppConfig.Parse(File.ReadAllText(tmp)); File.Delete(tmp);
            if (parsed is not null) { _config.Targets = parsed.Targets; _config.Save(ConfigPath); }
        }
        ReloadRows(); RefreshAvStatus();
        if (r.Problems.Count > 0) MessageBox.Show($"{r.Problems.Count} file(s) did not import cleanly (see the log). Do not use them; make the bundle again or copy it again.", "Import bundle", MessageBoxButton.OK, MessageBoxImage.Warning);
        return r;
    }

    /// <summary>ClamAV install offer, PatchSync upgrade and settings from the bundle. Returns true if the program is restarting.</summary>
    async Task<bool> ImportBundleAfter(BundleService.ImportResult r, string bundleFile, CancellationToken ct)
    {
        if (!LocalAv.Installed && LocalAv.RepoIsNewer(RepositoryPath)
            && MessageBox.Show("ClamAV is not installed on this PC yet. Install it now from the repository?\n\nThis is the one thing installed without a scan first, because there is nothing to scan with yet. Its download was hash-checked on the connected PC and again on import.", "Install ClamAV", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            await InstallAvAsync();
        else if (LocalAv.Installed && LocalAv.RepoIsNewer(RepositoryPath))
            Append("The repository holds a newer ClamAV or newer virus databases. They are installed after the scan, once the new files have been scanned.");

        if (Version.TryParse(r.Info.PatchSyncVersion, out var theirs) && theirs > Updater.Current && r.HasExe
            && MessageBox.Show($"The bundle carries PatchSync {theirs}; this PC runs {Updater.Current}.\n\nInstall the newer version and restart?", "PatchSync", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            var exe = Path.Combine(AppPaths.TempDir, "PatchSync-bundle", "PatchSync.exe");
            await BundleService.ExtractAsync(bundleFile, "PatchSync.exe", exe);
            var code = AppPaths.Kind == InstallKind.Machine ? Installer.RunElevatedExe(exe, "--install-machine --airgap") : null;
            if (code == 0) { Process.Start(new ProcessStartInfo(Path.Combine(AppPaths.MachineInstallDir, "PatchSync.exe")) { UseShellExecute = true }); Application.Current.Shutdown(); }
            else Append("PatchSync was not upgraded (it needs to be installed for all users, and the administrator prompt accepted).");
            return code == 0;
        }

        if (r.SettingsUpdated.Count > 0)
        {
            Append($"Branding / settings updated from the bundle ({string.Join(", ", r.SettingsUpdated)}); restarting PatchSync to pick them up.");
            MessageBox.Show($"Updated from the bundle: {string.Join(", ", r.SettingsUpdated)}.\n\nPatchSync restarts now to pick them up.", "Import bundle", MessageBoxButton.OK, MessageBoxImage.Information);
            Process.Start(new ProcessStartInfo(AppPaths.ExePath) { UseShellExecute = true });
            Application.Current.Shutdown();
            return true;
        }
        return false;
    }

    /// <summary>Puts the bundle import itself into the permanent import log (before any scan), with its complete log.</summary>
    void RecordBundleImport(string bundleFile, (string Who, string Purpose) by, BundleService.ImportResult? r, string? failure)
    {
        var files = new List<ImportFile>();
        foreach (var f in r?.Info.Files ?? new List<BundleService.BundleFile>())
        {
            var problem = r!.Problems.FirstOrDefault(p => p.StartsWith(f.Path + ":", StringComparison.OrdinalIgnoreCase));
            files.Add(new ImportFile { Path = f.Path, Size = f.Bytes, SHA256 = f.SHA256, Status = "NotChecked",
                Note = problem ?? "Copied and its SHA256 matched the bundle's list; not scanned yet" });
        }
        var sb = new System.Text.StringBuilder();
        if (r is not null)
            sb.AppendLine($"Bundle made {r.Info.Created} by {r.Info.CreatedBy} (PatchSync {r.Info.PatchSyncVersion}, ClamAV databases {r.Info.ClamAvDatabases})").AppendLine();
        sb.AppendLine("----- Log of the bundle import -----");
        foreach (var l in TakeCapture()) sb.AppendLine(l);
        var problems = r?.Problems.Count ?? 0;
        var job = new ImportJob
        {
            When = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), ImportedBy = by.Who, Purpose = by.Purpose, Sources = new List<string> { "Transfer bundle: " + bundleFile },
            WindowsUser = $"{Environment.UserDomainName}\\{Environment.UserName} on {Environment.MachineName}",
            Files = files, Result = r is null ? "Error" : problems > 0 ? "Problem" : "Warning",
            Summary = r is null ? failure ?? "The import did not finish"
                : problems > 0 ? $"Bundle import: {problems} of {r.Info.Files.Count} file(s) did NOT import cleanly. Not scanned"
                : $"Bundle imported: {r.Files} file(s) copied and checked against the bundle's SHA256 list. NOT SCANNED yet",
            Notes = sb.ToString().TrimEnd(),
            Engine = "Import only: SHA256 check against the bundle's list (no virus scan yet)",
        };
        try
        {
            ImportLog.Append(job);
            _lastBundleEntry = job.Seq;
            SelectedImportMonth = ImportLog.CurrentMonth; LoadImportLog();
            Append($"Bundle import recorded in the File imports log as entry {job.Seq}: {job.Result.ToUpperInvariant()} - {job.Summary}");
        }
        catch (Exception ex) { Append("The bundle import could not be recorded in the import log: " + ex.Message); MessageBox.Show(ex.Message, "Import log", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    void ReloadRows()
    {
        Rows.Clear();
        foreach (var t in _config.Targets) { var row = PatchRow.From(t); Rows.Add(row); WatchEnabled(row); }
        foreach (var r in Rows.ToList()) { _service.LoadOffline(r); if (_service.FindEntry(r) is null) Rows.Remove(r); }
        SortRows();
        NextText = AirGapSummary();
    }

    /// <summary>Installs or upgrades PatchSync's own ClamAV from the repository (no administrator rights needed).</summary>
    async Task<bool> InstallAvAsync()
    {
        try { await LocalAv.InstallFromRepoAsync(RepositoryPath, Append); return true; }
        catch (Exception ex) { Append("ClamAV install failed: " + ex.Message); MessageBox.Show(ex.Message, "Install ClamAV", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
        finally { RefreshAvStatus(); _installAv?.Refresh(); }
    }

    // ---- Status lines at the top of the list: is ClamAV / Defender up to date on this PC ----
    static System.Windows.Media.Brush Light(string hex) { var b = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(hex)!; b.Freeze(); return b; }
    static readonly System.Windows.Media.Brush LGreen = Light("#2E9E5B"), LAmber = Light("#E0A100"), LRed = Light("#D14343"), LGrey = Light("#8A8F98");
    string _clamText = "", _defText = ""; System.Windows.Media.Brush _clamBrush = LGrey, _defBrush = LGrey;
    public string ClamStatusText { get => _clamText; private set => Set(ref _clamText, value); }
    public System.Windows.Media.Brush ClamBrush { get => _clamBrush; private set => Set(ref _clamBrush, value); }
    public string DefenderStatusText { get => _defText; private set => Set(ref _defText, value); }
    public System.Windows.Media.Brush DefenderBrush { get => _defBrush; private set => Set(ref _defBrush, value); }

    void RefreshAvStatus()
    {
        // ClamAV
        if (!LocalAv.Installed) { ClamBrush = LRed; ClamStatusText = "ClamAV is not installed on this PC (Install ClamAV, from the repository)"; }
        else
        {
            var d = LocalAv.DbDate(LocalAv.DbDir)!.Value; var age = (DateTime.Now - d).Days;
            var head = $"ClamAV {LocalAv.InstalledVersion}, virus databases dated {d:d MMM yyyy}";
            if (LocalAv.RepoIsNewer(RepositoryPath)) { ClamBrush = LAmber; ClamStatusText = head + " - a newer ClamAV is in the repository; it is installed after the next scan"; }
            else if (age > LocalAv.Grace.Days) { ClamBrush = LAmber; ClamStatusText = head + $" - {age} days old; bring in a new bundle"; }
            else { ClamBrush = LGreen; ClamStatusText = head + " - up to date"; }
        }
        // Defender
        var inst = LocalDefender.Installed(); var repo = LocalDefender.RepoVersion(RepositoryPath);
        if (inst is null) { DefenderBrush = LGrey; DefenderStatusText = "Microsoft Defender definitions: not found on this PC" + (repo is not null ? $" (repository holds {repo})" : ""); }
        else
        {
            var head = $"Microsoft Defender definitions {inst.Value.Version}" + (inst.Value.Applied is { } a ? $", updated {a:d MMM yyyy}" : "");
            if (repo is not null && repo > inst.Value.Version) { DefenderBrush = LAmber; DefenderStatusText = head + $" - {repo} is in the repository (Install Defender update)"; }
            else if (repo is null && inst.Value.Applied is { } ap && (DateTime.Now - ap).Days > LocalAv.Grace.Days) { DefenderBrush = LAmber; DefenderStatusText = head + " - more than a week old; bring in a new bundle"; }
            else { DefenderBrush = LGreen; DefenderStatusText = head + (repo is null ? "" : " - up to date"); }
        }
        _installDef?.Refresh();
    }

    AsyncCommand? _installDef;
    public ICommand InstallDefenderCommand { get; private set; } = null!;

    async Task InstallDefender(CancellationToken ct)
    {
        var row = Rows.FirstOrDefault(r => r.Name.Equals("Defender-Definitions", StringComparison.OrdinalIgnoreCase));
        if (row is not null && row.Scan != "Clean")
        {
            MessageBox.Show("Scan the repository first: the Defender definitions file has not been scanned clean yet, so it is not installed.", "Install Defender update", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var repo = LocalDefender.RepoVersion(RepositoryPath);
        if (MessageBox.Show($"Install Microsoft Defender definitions {repo} from the repository?\n\nWindows asks for administrator approval.", "Install Defender update", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Append($"Installing the Defender definitions {repo} ...");
        var code = await LocalDefender.InstallAsync(RepositoryPath);
        RefreshAvStatus();
        var now = LocalDefender.Installed();
        Append(code is null ? "The administrator prompt was declined; nothing was installed."
            : now is { } n && repo is not null && n.Version >= repo ? $"Defender definitions are now {n.Version}."
            : $"The definitions installer finished (exit code {code}), but Windows still reports {now?.Version.ToString() ?? "no version"}.");
    }

    /// <summary>Scanning is refused when the virus databases are more than a week older than the newest file to scan.</summary>
    async Task<bool> DatabasesFreshEnough(DateTime? newestFile = null)
    {
        if (!LocalAv.Installed)
        {
            if (MessageBox.Show("ClamAV is not installed on this PC yet. Install it from the repository now?", "Scan", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
            if (!await InstallAvAsync() || !LocalAv.Installed) return false;
        }
        DateTime? newest = newestFile;
        if (newest is null)
            foreach (var r in Rows.Where(r => !r.IsClam))
                if (_service.FindEntry(r) is { } f && DateTime.TryParse(f.Entry.Downloaded, out var d) && (newest is null || d > newest)) newest = d;
        var dbDate = LocalAv.DbDate(LocalAv.DbDir)!.Value;
        if (newest is null || newest.Value - dbDate <= LocalAv.Grace) return true;

        var msg = $"The ClamAV virus databases on this PC are dated {dbDate:d MMM yyyy}, more than a week older than the newest file in the repository (downloaded {newest:d MMM yyyy}).\n\nUpgrade ClamAV first.";
        var repoDb = LocalAv.DbDate(LocalAv.RepoDbDir(RepositoryPath));
        if (repoDb is not null && repoDb > dbDate)
        {
            if (MessageBox.Show(msg + $"\n\nThe repository holds databases dated {repoDb:d MMM yyyy}. Install them now?", "Scan", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return false;
            if (!await InstallAvAsync()) return false;
            dbDate = LocalAv.DbDate(LocalAv.DbDir)!.Value;
            if (newest.Value - dbDate <= LocalAv.Grace) return true;
        }
        MessageBox.Show(msg + "\n\nThe databases in the repository are not new enough either. Update ClamAV-Databases on the connected PC and make a new transfer bundle.", "Scan", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    bool _scanning;

    async Task ScanAll(CancellationToken ct)
    {
        if (_scanning) { Append("A scan is already running."); return; }
        // the same questions as for any other import, so everything that comes in is recorded the same way
        var packages = Rows.Where(r => !r.IsClam && _service.ScanFolder(r) is not null).Select(r => r.Name).ToList();
        var ask = new ImportDetailsWindow(
            new[] { "Repository: " + RepositoryPath, $"{packages.Count} package(s): {string.Join(", ", packages)}" },
            "Scan the transfer bundle", "Everything in the repository will be scanned (each package, one at a time):", "What is this bundle for?", "Scan the bundle",
            $"Transfer bundle {Month}", _lastImporter?.Who ?? "") { Owner = Application.Current.MainWindow };
        if (ask.ShowDialog() != true) return;
        lock (_captureLock) _capture = new List<string>();
        try
        {
            Append($"Bundle scan started by {ask.ImportedBy}: {ask.Purpose}");
            if (!await DatabasesFreshEnough()) return;
            _scanning = true;
            await ScanRows(null, ct, (ask.ImportedBy, ask.Purpose));
        }
        finally { _scanning = false; lock (_captureLock) _capture = null; }
    }

    /// <summary>The complete log of the scan (and a pointer to the bundle's import entry), for the record's notes.</summary>
    string FullHistory()
    {
        var sb = new System.Text.StringBuilder();
        if (_lastBundleEntry > 0) sb.AppendLine().AppendLine().AppendLine($"This scan follows the bundle import recorded as entry {_lastBundleEntry} (see its notes for the import log).");
        var scan = TakeCapture();
        if (scan.Count > 0) { sb.AppendLine().AppendLine().AppendLine("----- Log of the bundle scan -----"); foreach (var l in scan) sb.AppendLine(l); }
        return sb.ToString().TrimEnd();
    }

    /// <summary>Writes the result of a whole-repository scan into the permanent import log as one line, like any other import.</summary>
    void RecordBundleScan(IReadOnlyList<PatchRow> scanned, (string Who, string Purpose) by, string? stoppedNote)
    {
        var files = new List<ImportFile>(); var sb = new System.Text.StringBuilder();
        int clean = 0, warn = 0, bad = 0;
        foreach (var r in scanned)
        {
            var e = _service.FindEntry(r)?.Entry;
            var notRun = r.StatusText == "Not scanned (stopped)";   // not reached in this run, so any result on it is an old one
            var status = notRun ? "NotChecked" : r.Scan switch { "Clean" => "Clean", "Infected" => "Infected", _ => "NotChecked" };
            var note = notRun ? "Not scanned: the scan was stopped before this package" : e is not null && e.Scan.Length > 0 ? e.ScanNote : "Not scanned";
            if (status == "Clean") clean++; else if (status == "Infected") bad++; else warn++;
            sb.AppendLine($"{(status == "Clean" ? "OK       " : status == "Infected" ? "INFECTED " : "WARNING  ")}{r.Name}: {(status == "Clean" ? (note.Length > 0 ? note : "clean") : note)}");
            foreach (var f in e?.Files ?? new List<ManifestFile>())
                files.Add(new ImportFile { Path = r.Name + " > " + f.File, Size = f.Bytes, SHA256 = f.SHA256, Status = status, Note = status == "Clean" ? "" : note });
        }
        var usedDefender = scanned.Any(r => _service.FindEntry(r)?.Entry.ScanEngine.Contains("Defender") == true) || scanned.Any(r => r.ScanText.Contains("Microsoft Defender"));
        var summary = $"{scanned.Count} package(s), {files.Count} file(s): {clean} clean" + (warn > 0 ? $", {warn} NOT FULLY CHECKED" : "") + (bad > 0 ? $", {bad} INFECTED" : "");
        if (stoppedNote is not null) summary = stoppedNote + ": " + summary;
        var job = new ImportJob
        {
            When = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), ImportedBy = by.Who, Purpose = by.Purpose, Sources = new List<string> { "Transfer bundle: " + RepositoryPath },
            WindowsUser = $"{Environment.UserDomainName}\\{Environment.UserName} on {Environment.MachineName}",
            Files = files, Result = bad > 0 ? "Problem" : (warn > 0 || stoppedNote is not null) ? (stoppedNote is not null ? "Error" : "Warning") : "Clean",
            Summary = summary, Notes = sb.ToString().TrimEnd() + FullHistory(),
            Engine = $"ClamAV {LocalAv.InstalledVersion}, databases {LocalAv.DbDate(LocalAv.DbDir):yyyy-MM-dd HH:mm}" + (usedDefender ? $"; Microsoft Defender definitions {LocalDefender.Installed()?.Version}" : ""),
        };
        try
        {
            ImportLog.Append(job);
            SelectedImportMonth = ImportLog.CurrentMonth; LoadImportLog();
            Append($"Bundle scan recorded in the File imports log as entry {job.Seq}: {job.Result.ToUpperInvariant()} - {job.Summary}");
        }
        catch (Exception ex) { Append("The bundle scan could not be recorded in the import log: " + ex.Message); MessageBox.Show(ex.Message, "Import log", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    /// <summary>Right-click, "Scan again with ClamAV": scans just this one package.</summary>
    public Task RescanRowWithClamAv(PatchRow r) => Run(async ct =>
    {
        if (_scanning) { Append("A scan is already running."); return; }
        if (_service.ScanFolder(r) is null) { Append($"{r.Name}: there are no files in the repository to scan."); return; }
        if (!await DatabasesFreshEnough()) return;
        _scanning = true;
        try { await ScanRows(new[] { r }, ct, null); }
        finally { _scanning = false; }
    });

    /// <summary>Right-click, "Scan with Microsoft Defender": Defender scans the whole package folder (detection only; nothing is removed).</summary>
    public Task ScanRowWithDefender(PatchRow r) => Run(async ct =>
    {
        if (_scanning) { Append("A scan is already running."); return; }
        var folder = _service.ScanFolder(r);
        if (folder is null) { Append($"{r.Name}: there are no files in the repository to scan."); return; }
        _scanning = true; r.IsActive = true; r.Progress = 0; r.StatusText = "Scanning with Microsoft Defender ...";
        var t0 = DateTime.Now;
        try
        {
            Append($"[{r.Name}] scanning the whole folder with Microsoft Defender ...");
            var fs = await LocalDefender.ScanFileAsync(folder, ct, "Scanned by Microsoft Defender (the whole folder)");
            var res = fs.Status switch
            {
                "Clean" => new LocalAv.ScanResult(true, false, fs.Note, "Microsoft Defender"),
                "Infected" => new LocalAv.ScanResult(false, false, fs.Note, "Microsoft Defender"),
                _ => new LocalAv.ScanResult(false, true, "Microsoft Defender could not scan it: " + fs.Note, "Microsoft Defender"),
            };
            _service.RecordScan(r, res);
            r.Progress = 100;
            r.StatusText = r.Scan == "Clean" ? "Scanned: clean (Defender)" : r.Scan == "Error" ? "Scanned: NOT FULLY CHECKED (see the log)" : "Scanned: PROBLEM (see the log)";
            Append($"[{r.Name}] Microsoft Defender: {(res.Clean ? "clean" : res.Note)}  ({DateTime.Now - t0:h\\:mm\\:ss})");
        }
        finally { r.IsActive = false; _scanning = false; }
    });

    async Task ScanRows(IReadOnlyList<PatchRow>? only, CancellationToken ct, (string Who, string Purpose)? by)
    {
        Append($"Scanning with {LocalAv.Describe()} ...");
        var list = (only ?? (IEnumerable<PatchRow>)Rows).Where(r => !r.IsClam && _service.ScanFolder(r) is not null).ToList();
        var groups = list.GroupBy(r => _service.ScanFolder(r)!, StringComparer.OrdinalIgnoreCase).ToList();
        int clean = 0, bad = 0, n = 0; var started = DateTime.Now;
        foreach (var r in list) { r.Progress = 0; r.StatusText = "Waiting in the queue ..."; }
        Append($"Scanning {groups.Count} packages one at a time, so each row shows its result as soon as it is done. ClamAV loads its virus databases for each one (about a minute), then every file is checked; big packages take a long time.");
        try
        {
            foreach (var g in groups)
            {
                ct.ThrowIfCancellationRequested();
                var rows = g.ToList(); var folder = g.Key; n++;
                var label = string.Join(", ", rows.Select(r => r.Name));
                foreach (var r in rows) { r.IsActive = true; r.StatusText = "Loading ClamAV ..."; }
                RowActivated?.Invoke(rows[0]);   // keep the list scrolled to the package being scanned
                var t0 = DateTime.Now; var gotFile = false; var lastLog = DateTime.Now;
                using var tick = new CancellationTokenSource();
                var ticker = Task.Run(async () =>
                {
                    try { while (!gotFile) { await Task.Delay(2000, tick.Token); if (!gotFile) { var w = DateTime.Now - t0; foreach (var r in rows) r.StatusText = $"Loading ClamAV and scanning: {(int)w.TotalMinutes} min {w.Seconds} s ..."; } } }
                    catch (OperationCanceledException) { }
                });
                void Report(LocalAv.ScanProgress sp)
                {
                    gotFile = true;
                    foreach (var r in rows)
                    {
                        r.Progress = sp.FolderTotal == 0 ? 100 : sp.FolderDone * 100.0 / sp.FolderTotal;
                        r.StatusText = sp.Current.StartsWith("Microsoft Defender") ? $"Over 2 GB: {sp.Current} (this can take a while) ..."
                            : $"Scanning: file {sp.FolderDone} of {sp.FolderTotal}  ({DirectClient.FormatSize(sp.BytesDone)} of {DirectClient.FormatSize(sp.BytesTotal)})";
                    }
                    if (DateTime.Now - lastLog > TimeSpan.FromSeconds(60))
                    { lastLog = DateTime.Now; Append($"  {label}: {sp.BytesDone * 100 / Math.Max(1, sp.BytesTotal)}%  ({DateTime.Now - t0:h\\:mm\\:ss} so far, now at {sp.Current})"); }
                }
                LocalAv.ScanResult res;
                if (!Directory.Exists(folder)) res = new LocalAv.ScanResult(false, true, "The files are missing from the repository");
                else
                {
                    Append($"[{n} of {groups.Count}] {label} ...");
                    try { res = (await LocalAv.ScanAsync(new[] { folder }, Append, Report, ct)).TryGetValue(folder, out var x) ? x : new LocalAv.ScanResult(false, true, "ClamAV gave no result for this folder"); }
                    finally { gotFile = true; tick.Cancel(); await ticker; }
                
                    // ClamAV could not fully check it (limits, password-protected, etc.): say so, then let Microsoft Defender have a go.
                    if (res.Error && !res.Clean && LocalDefender.MpCmdRun() is not null)
                    {
                        Append($"[{n} of {groups.Count}] {label}: failed with ClamAV: {res.Note}");
                        Append($"[{n} of {groups.Count}] {label}: retrying with Microsoft Defender ...");
                        foreach (var r in rows) { r.Progress = 0; r.StatusText = "ClamAV could not fully check it: retrying with Microsoft Defender (this can take a while) ..."; }
                        var fs = await LocalDefender.ScanFileAsync(folder, ct, "Scanned by Microsoft Defender (the whole folder)");
                        var clamNote = res.Note;
                        res = fs.Status switch
                        {
                            "Clean" => new LocalAv.ScanResult(true, false, "ClamAV could not fully check it, so the whole folder was scanned by Microsoft Defender: no threats found.", null),
                            "Infected" => new LocalAv.ScanResult(false, false, "Microsoft Defender (after ClamAV could not fully check it): " + fs.Note, null),
                            _ => new LocalAv.ScanResult(false, true, clamNote + " Retrying with Microsoft Defender also failed: " + fs.Note, null),
                        };
                    }
                }
                foreach (var r in rows)
                {
                    _service.RecordScan(r, res);
                    if (r.Scan == "Clean") clean++; else bad++;
                    r.IsActive = false; r.Progress = 100;
                    r.StatusText = r.Scan == "Clean" ? "Scanned: clean" : r.Scan == "Error" ? "Scanned: NOT FULLY CHECKED (see the log)" : "Scanned: PROBLEM (see the log)";
                }
                Append($"[{n} of {groups.Count}] {label}: {(res.Clean ? "clean" : res.Note)}  ({DateTime.Now - t0:h\\:mm\\:ss})");
            }
        }
        catch (Exception ex) when (by is not null)
        {
            // a bundle scan that is stopped or fails is still on the record
            foreach (var r in list.Where(r => r.IsActive || r.StatusText.StartsWith("Waiting in the queue"))) { r.IsActive = false; r.StatusText = "Not scanned (stopped)"; }
            RecordBundleScan(list, by.Value, ex is OperationCanceledException ? "Stopped before the scan finished" : "The scan failed (" + ex.Message + ")");
            throw;
        }
        finally
        {
            foreach (var r in list.Where(r => r.IsActive || r.StatusText.StartsWith("Waiting in the queue"))) { r.IsActive = false; r.StatusText = "Not scanned (stopped)"; }
        }
        Append(bad == 0 ? $"Scan finished in {DateTime.Now - started:h\\:mm\\:ss}: all {clean} packages are clean." : $"Scan finished in {DateTime.Now - started:h\\:mm\\:ss}: {bad} package(s) with a problem, {clean} clean. Do not use the red ones.");

        if (by is not null) RecordBundleScan(list, by.Value, null);
        if (only is not null) { ShowScanDone(list); return; }   // a single package was scanned again: leave the installed ClamAV alone

        // The new ClamAV and databases came in with this repository and have just been scanned: now bring the installed ones up to date.
        if (LocalAv.RepoIsNewer(RepositoryPath))
        {
            var zipRow = Rows.FirstOrDefault(r => r.Name.Equals("ClamAV-Windows", StringComparison.OrdinalIgnoreCase));
            var programNew = LocalAv.RepoZip(RepositoryPath) is { } z && Version.TryParse(LocalAv.InstalledVersion, out var have) && LocalAv.VersionOf(z) > have;
            if (programNew && zipRow is not null && zipRow.Scan != "Clean")
                Append("The new ClamAV program in the repository did not scan clean, so the installed ClamAV was NOT upgraded.");
            else { Append("Updating the installed ClamAV from the repository ..."); await InstallAvAsync(); }
        }
        RefreshAvStatus();
        if (LocalDefender.RepoIsNewer(RepositoryPath)) Append("The repository holds newer Defender definitions: use Install Defender update.");
        ShowScanDone(list);
    }

    /// <summary>Pop-up when a scan has finished: successful, finished with errors (not fully checked), or a virus found.</summary>
    void ShowScanDone(List<PatchRow> list)
    {
        var infected = list.Where(r => r.Scan == "Infected").Select(r => r.Name).ToList();
        var errors = list.Where(r => r.Scan == "Error").Select(r => r.Name).ToList();
        var clean = list.Count(r => r.Scan == "Clean");
        string Names(List<string> l) => string.Join("\n", l.Take(10).Select(x => "   " + x)) + (l.Count > 10 ? $"\n   ... and {l.Count - 10} more" : "");
        if (infected.Count > 0)
            MessageBox.Show($"VIRUS FOUND in {infected.Count} package(s):\n{Names(infected)}\n\nDo not use these. The details are in the log and the Scanned light is red."
                + (errors.Count > 0 ? $"\n\n{errors.Count} more could not be fully checked:\n{Names(errors)}" : ""), "Scan finished: virus found", MessageBoxButton.OK, MessageBoxImage.Error);
        else if (errors.Count > 0)
            MessageBox.Show($"The scan finished with errors. {errors.Count} package(s) could not be fully checked (amber):\n{Names(errors)}\n\nNo virus was found in what could be scanned. {clean} package(s) are clean. See the log for the reasons.", "Scan finished with errors", MessageBoxButton.OK, MessageBoxImage.Warning);
        else
            MessageBox.Show($"The scan was successful. All {clean} package(s) are clean.", "Scan finished", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ---- File imports: files brought in on a USB stick, scanned, and recorded permanently ----
    public ObservableCollection<string> ImportMonths { get; } = new();
    string _importMonth = ImportLog.CurrentMonth;
    /// <summary>The month whose log is shown. The list starts on the current month (so it is "cleared" each month); earlier months can be picked and are read-only.</summary>
    public string SelectedImportMonth
    {
        get => _importMonth;
        set { if (value is not null && Set(ref _importMonth, value)) LoadImportLog(); }
    }

    void LoadImportLog()
    {
        var months = ImportLog.Months();
        if (!ImportMonths.SequenceEqual(months)) { ImportMonths.Clear(); foreach (var m in months) ImportMonths.Add(m); Raise(nameof(SelectedImportMonth)); }
        var (jobs, integrity, _) = ImportLog.Load(_importMonth);
        ImportJobs.Clear();
        foreach (var j in jobs.OrderByDescending(j => j.Seq)) ImportJobs.Add(new ImportRow(j));
        ImportIntegrity = integrity + (_importMonth == ImportLog.CurrentMonth ? "" : "   (an earlier month: view only)");
    }

    static string? RemovableRoot() => DriveInfo.GetDrives().FirstOrDefault(d => d.DriveType == DriveType.Removable && d.IsReady)?.RootDirectory.FullName;

    static List<string>? PickFiles()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose the files (or compressed folders) to scan", Multiselect = true, InitialDirectory = RemovableRoot() ?? "", Filter = "All files (*.*)|*.*" };
        return dlg.ShowDialog() == true ? dlg.FileNames.ToList() : null;
    }

    static List<string>? PickFolder()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the folder to scan", InitialDirectory = RemovableRoot() ?? "" };
        return dlg.ShowDialog() == true ? new List<string> { dlg.FolderName } : null;
    }

    async Task ImportFlow(List<string>? chosen, CancellationToken ct)
    {
        if (chosen is null || chosen.Count == 0) return;
        var ask = new ImportDetailsWindow(chosen) { Owner = Application.Current.MainWindow };
        if (ask.ShowDialog() != true) return;

        // the same rule as the repository scan: the virus databases may not be more than a week older than the newest file
        var times = chosen.Select(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Select(File.GetLastWriteTime).DefaultIfEmpty(DateTime.MinValue).Max() : File.GetLastWriteTime(p)).ToList();
        if (!await DatabasesFreshEnough(times.Count == 0 ? null : times.Max())) return;

        var row = new ImportRow(new ImportJob { When = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), ImportedBy = ask.ImportedBy, Purpose = ask.Purpose, Sources = chosen, Summary = "" }) { Live = "Starting ..." };
        ImportJobs.Insert(0, row);
        ImportJob job;
        try { job = await ImportService.RunAsync(chosen, ask.ImportedBy, ask.Purpose, Append, s => row.Live = s, ct); }
        catch (Exception ex)
        {
            // an import that fails or is stopped is still on the record
            var stopped = ex is OperationCanceledException;
            job = new ImportJob
            {
                When = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), ImportedBy = ask.ImportedBy, Purpose = ask.Purpose, Sources = chosen, Result = "Error",
                WindowsUser = $"{Environment.UserDomainName}\\{Environment.UserName} on {Environment.MachineName}",
                Summary = stopped ? "Stopped before the scan finished: nothing was checked" : "The scan failed: nothing was checked",
                Notes = stopped ? "The import was stopped before it finished." : "The import failed: " + ex.Message,
                Engine = $"ClamAV {LocalAv.InstalledVersion}, databases {LocalAv.DbDate(LocalAv.DbDir):yyyy-MM-dd HH:mm}",
            };
        }
        try { ImportLog.Append(job); }
        catch (Exception ex) { ImportJobs.Remove(row); Append("The import could not be recorded: " + ex.Message); MessageBox.Show(ex.Message, "Import log", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        ImportJobs.Remove(row);
        SelectedImportMonth = ImportLog.CurrentMonth;   // a new import opens the latest month's log and carries on from there
        LoadImportLog();
        Append($"Import {job.Seq} recorded: {job.Result.ToUpperInvariant()} - {job.Summary}");
    }

    public void OpenImportNotes(ImportRow row)
    {
        if (row.Live.Length > 0) return;
        new ImportNotesWindow(row.Job) { Owner = Application.Current.MainWindow }.ShowDialog();
    }

    bool _bulk;
    /// <summary>Raised when the number of ticked rows changes, so the Tick all box in the header can follow.</summary>
    public event Action? EnabledSummaryChanged;
    /// <summary>true = every row is ticked, false = none, null = some.</summary>
    public bool? AllEnabledState => Rows.Count > 0 && Rows.All(r => r.Enabled) ? true : Rows.Any(r => r.Enabled) ? null : false;

    /// <summary>The Tick all box in the On column header.</summary>
    public void SetAllEnabled(bool on)
    {
        _bulk = true;
        try { foreach (var r in Rows) r.Enabled = on; }
        finally { _bulk = false; }
        SortRows();
        SaveIfChanged();
        EnabledSummaryChanged?.Invoke();
    }

    // ---- Order of the list: ticked rows A-Z, then unticked rows A-Z; a sub-row stays under its parent ----
    static readonly System.Globalization.CompareInfo Cmp = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
    static readonly Comparer<string> TextOrder = Comparer<string>.Create((a, b) => Cmp.Compare(a, b, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering));
    System.Windows.Threading.DispatcherTimer? _sortTimer;

    /// <summary>Sorts a moment after the last tick, so rows do not jump about while you are still clicking down the list.</summary>
    void ScheduleSort()
    {
        _sortTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _sortTimer.Tick -= SortTick; _sortTimer.Tick += SortTick;
        _sortTimer.Stop(); _sortTimer.Start();
    }
    void SortTick(object? s, EventArgs e) { _sortTimer?.Stop(); SortRows(); SaveIfChanged(); }

    public void SortRows()
    {
        var names = new HashSet<string>(Rows.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
        bool IsSub(PatchRow r) => r.IsChild && names.Contains(r.Parent);
        var kids = Rows.Where(IsSub).ToLookup(r => r.Parent, StringComparer.OrdinalIgnoreCase);
        bool Ticked(PatchRow t) => t.Enabled || kids[t.Name].Any(k => k.Enabled);

        var ordered = new List<PatchRow>();
        foreach (var t in Rows.Where(r => !IsSub(r)).OrderBy(t => Ticked(t) ? 0 : 1).ThenBy(t => t.Label, TextOrder))
        {
            ordered.Add(t);
            ordered.AddRange(kids[t.Name].OrderBy(k => k.Label, TextOrder));
        }
        for (var i = 0; i < ordered.Count; i++)
        {
            var cur = Rows.IndexOf(ordered[i]);
            if (cur != i) Rows.Move(cur, i);
        }
    }

    // Ticking or unticking On saves the list straight away; unticking a row that has files offers to delete them.
    void WatchEnabled(PatchRow row) => row.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName == nameof(PatchRow.Status)) { RaiseSteps(); return; }
        if (e.PropertyName != nameof(PatchRow.Enabled)) return;
        RaiseSteps();
        EnabledSummaryChanged?.Invoke();
        if (_bulk) return;      // Tick all / untick all: saved once at the end, no question per row
        SaveIfChanged();
        ScheduleSort();
        if (!row.Enabled && !IsBusy) Application.Current.Dispatcher.BeginInvoke(() => DeleteRepoFiles(row, fromUntick: true));
    };

    /// <summary>Right-click "delete files", or the question after unticking a row: removes what the row has downloaded from the repository.</summary>
    public void DeleteRepoFiles(PatchRow row, bool fromUntick)
    {
        if (IsBusy) { MessageBox.Show("Something is already running. Wait for it to finish first.", "Delete files"); return; }
        var (files, bytes, items) = _service.FindRepoFiles(row);
        if (items.Count == 0 || (files == 0 && fromUntick)) { if (!fromUntick) MessageBox.Show($"{row.Name} has nothing in the repository.", "Delete files"); return; }
        var folders = string.Join("\n", items.Where(i => i.Folder is not null).Select(i => i.Folder));
        var what = files == 0
            ? "It only shares files with another package, so nothing will be removed from disk; it will just be forgotten in the repository's record."
            : $"{files} file{(files == 1 ? "" : "s")} ({DirectClient.FormatSize(bytes)}) in:\n{folders}";
        var head = fromUntick ? $"You switched {row.Name} off. Delete what it has downloaded from the repository?" : $"Delete what {row.Name} has downloaded from the repository?";
        var note = row.IsManual ? "\n\nThis is a manual download: the files you saved there yourself will be deleted too." : "";
        if (MessageBox.Show($"{head}\n\n{what}{note}\n\nThis cannot be undone.", "Delete files from the repository",
                MessageBoxButton.YesNo, fromUntick ? MessageBoxImage.Question : MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var failed = _service.DeleteRepoFiles(row, items);
        Append(failed == 0 ? $"[{row.Name}] files deleted from the repository." : $"[{row.Name}] {failed} folder(s) could not be deleted (in use?); see above.");
    }

    /// <summary>Right-click "open folder".</summary>
    public void OpenRowFolder(PatchRow row)
    {
        var dir = _service.RowFolder(row, Month);
        if (!Directory.Exists(dir))
        {
            var why = row.IsManual ? "It is where you save the file you download yourself." : "Nothing has been downloaded for it yet.";
            if (MessageBox.Show($"The folder for {row.Name} does not exist yet.\n\n{dir}\n\n{why}\n\nCreate it and open it?",
                    "Open folder", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try { Directory.CreateDirectory(dir); }
            catch (Exception ex) { MessageBox.Show("Could not create the folder: " + ex.Message, "Open folder"); return; }
        }
        Process.Start("explorer.exe", dir);
    }

    string _savedJson = "";
    string Snapshot() => System.Text.Json.JsonSerializer.Serialize(Rows.Select(r => r.ToConfig()).ToList());

    /// <summary>Saves the package list if anything in it changed since the last save (edits in the details form, Type, config.xml name ...).</summary>
    public void SaveIfChanged()
    {
        if (IsAirGapped) return;   // the list on the air-gapped PC comes from the bundle; nothing is edited here
        try
        {
            var now = Snapshot();
            if (now == _savedJson) return;
            _config.Targets = Rows.Select(r => r.ToConfig()).ToList();
            _config.Save(ConfigPath);
            _savedJson = now;
            Append("Package list saved.");
        }
        catch (Exception ex) { Append("Could not save the list: " + ex.Message); }
    }

    void Save()
    {
        _config.Targets = Rows.Select(r => r.ToConfig()).ToList();
        _config.Save(ConfigPath); _savedJson = Snapshot();
        Append("Package list saved to " + ConfigPath);
    }

    /// <summary>Headless PDQ export (same code as the button).</summary>
    public static Task<int> RunExportPdqAsync()
    {
        var cfg = AppConfig.Load(ConfigPath);
        var src = string.IsNullOrWhiteSpace(cfg.PdqSourcePath) ? cfg.RepositoryPath : cfg.PdqSourcePath;
        var r = PdqExporter.Export(cfg.RepositoryPath, src, PatchTuesday.CycleMonth(DateTime.Today), cfg.Targets.GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First()));
        File.WriteAllText(AppPaths.DataPath("PatchSync-pdq.txt"), $"{r.Written} written, {r.Skipped} skipped, {r.OutputDir}");
        return Task.FromResult(0);
    }

    /// <summary>Headless check only (same code path as the Check button). Writes PatchSync-check.txt next to the exe.</summary>
    public static async Task<int> RunCheckOnlyAsync(string? only = null)
    {
        var cfg = AppConfig.Load(ConfigPath);
        var month = PatchTuesday.CycleMonth(DateTime.Today);
        var lines = new List<string> { $"Cycle {month}, repository {cfg.RepositoryPath}" };
        var svc = new PatchService(cfg.RepositoryPath) { Log = l => lines.Add("  log: " + l) };
        foreach (var t in cfg.Targets.Where(t => t.Enabled && (only is null || t.Name == only)))
        {
            var row = PatchRow.From(t);
            await svc.CheckAsync(row, month);
            lines.Add($"{row.Status,-15} {row.Name,-30} {row.StatusText,-30} {row.LatestKb,-10} {row.Size,-10} {row.LatestTitle}");
        }
        File.WriteAllLines(AppPaths.DataPath("PatchSync-check.txt"), lines);
        return 0;
    }

    /// <summary>Headless mode for the scheduled task: check and download everything outstanding.</summary>
    public static async Task<int> RunAutoAsync(string? only = null)
    {
        var cfg = AppConfig.Load(ConfigPath);
        var month = PatchTuesday.CycleMonth(DateTime.Today);
        var logPath = AppPaths.DataPath("PatchSync-auto.log");
        void Log(string l) => File.AppendAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {l}{Environment.NewLine}");
        var svc = new PatchService(cfg.RepositoryPath) { Log = Log };
        var failed = 0;
        Log($"--auto start, cycle {month}");
        foreach (var t in cfg.Targets.Where(t => t.Enabled && (only is null || t.Name == only)))
        {
            var row = PatchRow.From(t);
            await svc.CheckAsync(row, month);
            if (row.Status == PatchStatus.UpdateAvailable) await svc.DownloadAsync(row, month);
            Log($"[{t.Name}] {row.Status}: {row.StatusText}");
            if (row.Status == PatchStatus.Error) failed++;
        }
        return failed == 0 ? 0 : 1;
    }
}



