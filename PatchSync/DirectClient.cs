using System.Globalization;

namespace PatchSync;

public sealed record ProbeResult(string FileName, string Stamp, long Length);

/// <summary>Direct-URL packages: detects a new file from HTTP headers and downloads it.</summary>
public sealed class DirectClient
{
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("PatchSync/1.0");
        return c;
    }

    /// <summary>Last-Modified, else ETag, else length. Used only to tell whether the file changed.</summary>
    static string StampOf(HttpResponseMessage r)
    {
        if (r.Content.Headers.LastModified is { } lm) return lm.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        if (r.Headers.ETag is { } et) return et.Tag.Trim('"');
        return r.Content.Headers.ContentLength?.ToString() ?? "";
    }

    static string FileNameOf(HttpResponseMessage r)
    {
        var cd = r.Content.Headers.ContentDisposition;
        var name = cd?.FileNameStar ?? cd?.FileName;
        if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileName(r.RequestMessage!.RequestUri!.LocalPath);
        name = name!.Trim('"');
        foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        return name;
    }

    public Task<string> GetStringAsync(string url, CancellationToken ct = default) => Http.GetStringAsync(url, ct);

    // A link that answers with a web page (login wall, mirror picker) is not a file.
    static void RequireFile(HttpResponseMessage r, string fileName)
    {
        if (r.Content.Headers.ContentType?.MediaType == "text/html" && !fileName.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The link returned a web page, not a file ({r.RequestMessage?.RequestUri?.Host}).");
    }

    // GET with headers-only: works on servers that reject HEAD, and the body is never read.
    public async Task<ProbeResult> ProbeAsync(string url, CancellationToken ct = default)
    {
        using var r = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        r.EnsureSuccessStatusCode();
        var name = FileNameOf(r);
        RequireFile(r, name);
        return new ProbeResult(name, StampOf(r), r.Content.Headers.ContentLength ?? 0);
    }

    /// <summary>Downloads into <paramref name="dir"/> under the server's file name; returns result and final path.</summary>
    /// <summary>Copies a stream, reporting (bytes so far, total) a few times a second.</summary>
    public static async Task CopyWithProgressAsync(Stream src, Stream dst, long total, Action<long, long>? progress, CancellationToken ct)
    {
        var buf = new byte[81920]; long done = 0, last = -1000; var sw = System.Diagnostics.Stopwatch.StartNew(); int n;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct); done += n;
            if (progress is not null && sw.ElapsedMilliseconds - last >= 150) { last = sw.ElapsedMilliseconds; progress(done, total); }
        }
        progress?.Invoke(done, total);
    }

    public async Task<(ProbeResult info, string path)> DownloadAsync(string url, string dir, CancellationToken ct = default,
        Action<long, long>? progress = null, long expected = 0)
    {
        using var r = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        r.EnsureSuccessStatusCode();
        var info = new ProbeResult(FileNameOf(r), StampOf(r), r.Content.Headers.ContentLength ?? 0);
        RequireFile(r, info.FileName);
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, info.FileName);
        var part = dest + ".part";
        try
        {
            await using var src = await r.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(part);
            var len = info.Length > 0 ? info.Length : expected;   // the server's size if it gives one, else last time's
            await CopyWithProgressAsync(src, dst, len, progress, ct);
        }
        catch { try { File.Delete(part); } catch { } throw; }
        File.Move(part, dest, overwrite: true);
        return (info, dest);
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        <= 0 => "",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1048576.0:0.#} MB",
        _ => $"{bytes / 1073741824.0:0.#} GB",
    };
}
