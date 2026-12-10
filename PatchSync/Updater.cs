using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace PatchSync;

public sealed record ReleaseInfo(Version Version, string Tag, string Notes, string HtmlUrl, string ExeUrl, string? ShaUrl);

/// <summary>Checks GitHub Releases for a newer PatchSync.exe and replaces the running exe with it.</summary>
public static class Updater
{
    public const string Owner = "martinabbservcom";
    public const string Repo = "PatchSync";
    const string ExeAsset = "PatchSync.exe";
    const string ShaAsset = "PatchSync.exe.sha256";

    static readonly HttpClient Http = CreateClient();
    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("PatchSync-Updater");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public static Version Current
    {
        get
        {
            var info = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var text = info?.Split('+')[0];
            return Version.TryParse(text, out var v) ? v : new Version(0, 0, 0);
        }
    }

    /// <summary>Latest published release, or null when the repo has no release yet.</summary>
    public static async Task<ReleaseInfo?> GetLatestAsync(CancellationToken ct = default)
    {
        using var r = await Http.GetAsync($"https://api.github.com/repos/{Owner}/{Repo}/releases/latest", ct);
        if (r.StatusCode == HttpStatusCode.NotFound) return null;
        r.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;

        string? exe = null, sha = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString();
            var url = a.GetProperty("browser_download_url").GetString();
            if (name == ExeAsset) exe = url; else if (name == ShaAsset) sha = url;
        }
        if (exe is null) return null;
        return new ReleaseInfo(version, tag, root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "",
            root.GetProperty("html_url").GetString() ?? "", exe, sha);
    }

    public static bool IsNewer(ReleaseInfo r) => r.Version > Current;

    /// <summary>
    /// Downloads the new exe, verifies its SHA256 against the release's checksum file, then swaps it in.
    /// The running exe is renamed to *.old (Windows allows this while it runs); the caller restarts the app.
    /// </summary>
    public static async Task ApplyAsync(ReleaseInfo r, CancellationToken ct = default)
    {
        var exePath = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the running exe.");
        if (!string.Equals(Path.GetFileName(exePath), ExeAsset, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Self-update only works from {ExeAsset} (running as {Path.GetFileName(exePath)}).");
        if (r.ShaUrl is null)
            throw new InvalidOperationException("Release has no SHA256 file; refusing to update unverified.");

        var expected = (await Http.GetStringAsync(r.ShaUrl, ct)).Trim().Split(' ', '\t')[0];
        var newPath = exePath + ".new";
        try
        {
            using (var resp = await Http.GetAsync(r.ExeUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(newPath);
                await src.CopyToAsync(dst, ct);
            }
            string actual;
            await using (var fs = File.OpenRead(newPath)) actual = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Downloaded update failed its SHA256 check; not installed.");

            // the running exe cannot be overwritten but can be renamed; the renamed copy is deleted as soon as it is free
            Installer.RemoveOldCopies(Path.GetDirectoryName(exePath)!);
            var oldPath = exePath + "." + Guid.NewGuid().ToString("N")[..6] + ".old";
            File.Move(exePath, oldPath);
            try { File.Move(newPath, exePath); }
            catch { File.Move(oldPath, exePath); throw; }   // roll back so the app is never left without an exe
        }
        finally { if (File.Exists(newPath)) File.Delete(newPath); }
    }

    public static void Relaunch() =>
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true });

    /// <summary>Removes the previous exe left behind by the last update.</summary>
    public static void CleanupOld()
    {
        try { var p = Environment.ProcessPath + ".old"; if (File.Exists(p)) File.Delete(p); } catch { /* still locked: next start */ }
        try { if (Path.GetDirectoryName(Environment.ProcessPath) is { } d) Installer.RemoveOldCopies(d); } catch { }
    }
}
