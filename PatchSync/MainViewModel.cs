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
            Process.Start(new ProcessStartInfo(AppPaths.ExePath, "--update-and-restart") { UseShellExecute = true, Verb = "runas" });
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
            if (value is not null) BottomTab = 0;      // show the details form when a package is picked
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

        foreach (var m in _config.Migrated) Append("List fixed: " + m);
        _savedJson = Snapshot();
        var today = DateTime.Today;
        Month = PatchTuesday.CycleMonth(today);
        SortRows();
        foreach (var r in Rows) { _service.LoadIntegrity(r, Month); if (r.IsManual) r.ManualFolder = _service.FolderFor(r); }
        var next = PatchTuesday.Next(today);
        NextText = $"Cycle {Month}   |   Next Patch Tuesday: {next:dddd d MMMM yyyy} ({(next - today).Days} days)";

        ToggleThemeCommand = Cmd(() => { ThemeManager.Toggle(); Raise(nameof(ThemeButtonText)); return Task.CompletedTask; }, needsIdle: false);
        CheckAppUpdateCommand = Cmd(() => CheckAppUpdate(false));
        InstallUpdateCommand = Cmd(InstallUpdate);
        _ = CheckAppUpdate(silent: true);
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

    public void Append(string line) =>
        Application.Current.Dispatcher.Invoke(() => LogText += $"{DateTime.Now:HH:mm:ss}  {line}{Environment.NewLine}");

    CancellationTokenSource? _cts;
    /// <summary>True while a check or download is running and can be stopped.</summary>
    public bool CanStop { get => _canStop; private set { if (Set(ref _canStop, value)) Raise(nameof(DownloadButtonText)); } }
    bool _canStop;
    public string DownloadButtonText => CanStop ? "Stop" : "Download all outdated";

    async Task Run(Func<CancellationToken, Task> work)
    {
        BottomTab = 1;      // show the log while something is running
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
        if (e.PropertyName != nameof(PatchRow.Enabled)) return;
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



