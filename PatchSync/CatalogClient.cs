using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace PatchSync;

public sealed record CatalogHit(string Id, string Title, DateTime Updated, string Size);

/// <summary>Scrapes the Microsoft Update Catalog (no official API exists).</summary>
public sealed class CatalogClient
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };
    const string Base = "https://www.catalog.update.microsoft.com";

    public async Task<List<CatalogHit>> SearchAsync(string query, CancellationToken ct = default)
    {
        var html = await Http.GetStringAsync($"{Base}/Search.aspx?q={Uri.EscapeDataString(query)}", ct);
        var hits = new List<CatalogHit>();
        foreach (Match row in Regex.Matches(html, "(?s)<tr id=\"([0-9a-f-]{36})_R\\d+\".*?</tr>"))
        {
            var cells = Regex.Matches(row.Value, "(?s)<td[^>]*>(.*?)</td>")
                .Select(m => WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, "<[^>]+>", "")).Trim())
                .ToList();
            if (cells.Count < 7) continue;
            DateTime.TryParseExact(cells[4], "M/d/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var updated);
            var size = Regex.Match(cells[6], @"^[\d.,]+\s*(KB|MB|GB)").Value;
            hits.Add(new CatalogHit(row.Groups[1].Value, cells[1], updated, size));
        }
        return hits;
    }

    public async Task<List<string>> GetUrlsAsync(string id, CancellationToken ct = default)
    {
        var json = $"[{{\"size\":0,\"languages\":\"\",\"uidInfo\":\"{id}\",\"updateID\":\"{id}\"}}]";
        using var resp = await Http.PostAsync($"{Base}/DownloadDialog.aspx",
            new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("updateIDs", json) }), ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        return Regex.Matches(body, @"downloadInformation\[\d+\]\.files\[\d+\]\.url\s*=\s*'([^']+)'")
            .Select(m => m.Groups[1].Value).ToList();
    }

    public async Task DownloadAsync(string url, string dest, CancellationToken ct = default, Action<long, long>? progress = null)
    {
        var part = dest + ".part";
        using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(part);
            await DirectClient.CopyWithProgressAsync(src, dst, resp.Content.Headers.ContentLength ?? 0, progress, ct);
        }
        File.Move(part, dest, overwrite: true);
    }
}
