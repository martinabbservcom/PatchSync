using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PatchSync;

/// <summary>Helpers for checking a downloaded file against a published (or pasted) hash.</summary>
public static class Integrity
{
    // The algorithm is recognised from the length of the hash: MD5, SHA-1, SHA-256, SHA-512.
    static readonly int[] Lengths = { 32, 40, 64, 128 };

    public static string AlgorithmName(int hexLength) => hexLength switch
        { 32 => "MD5", 40 => "SHA-1", 64 => "SHA-256", 128 => "SHA-512", _ => "hash" };

    /// <summary>Tidies a pasted hash ("SHA256: ab:cd ..." and the like) into plain upper-case hex, or null if it is not a valid hash.</summary>
    public static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = Regex.Replace(text, @"^\s*(sha-?\d+|md5)\s*[:=-]?\s*", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"[\s:\-]", "");
        if (!Regex.IsMatch(s, "^[0-9a-fA-F]+$") || Array.IndexOf(Lengths, s.Length) < 0) return null;
        return s.ToUpperInvariant();
    }

    public static async Task<string> ComputeAsync(string path, int hexLength, CancellationToken ct = default)
    {
        await using var fs = File.OpenRead(path);
        var bytes = hexLength switch
        {
            32 => await MD5.HashDataAsync(fs, ct),
            40 => await SHA1.HashDataAsync(fs, ct),
            128 => await SHA512.HashDataAsync(fs, ct),
            _ => await SHA256.HashDataAsync(fs, ct),
        };
        return Convert.ToHexString(bytes);
    }

    /// <summary>Finds the hash for a file in a vendor's checksum page or file: the line naming the file, or a lone hash.</summary>
    /// <summary>The hash for a file from a checksum page, or from a GitHub release (api.github.com/repos/.../releases/latest), whose assets carry a "digest" of the form sha256:...</summary>
    public static string? FindHash(string text, string fileName)
    {
        var t = text.TrimStart();
        if (t.StartsWith('{'))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var a in assets.EnumerateArray())
                        if (a.TryGetProperty("name", out var n) && string.Equals(n.GetString(), fileName, StringComparison.OrdinalIgnoreCase)
                            && a.TryGetProperty("digest", out var d) && d.GetString() is { } dg && dg.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                            return dg[7..].ToUpperInvariant();
                    return null;   // a release page that does not list this file: do not guess from other files' digests
                }
            }
            catch (System.Text.Json.JsonException) { }
        }
        return FindInText(text, fileName);
    }

    public static string? FindInText(string text, string fileName)
    {
        var token = new Regex(@"(?<![0-9a-fA-F])[0-9a-fA-F]{32,128}(?![0-9a-fA-F])");
        string? Pick(string s) => token.Matches(s).Select(m => m.Value).FirstOrDefault(v => Array.IndexOf(Lengths, v.Length) >= 0)?.ToUpperInvariant();

        foreach (var line in text.Split('\n'))
            if (line.Contains(fileName, StringComparison.OrdinalIgnoreCase) && Pick(line) is { } h) return h;

        var all = token.Matches(text).Select(m => m.Value).Where(v => Array.IndexOf(Lengths, v.Length) >= 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return all.Count == 1 ? all[0].ToUpperInvariant() : null;   // a checksum file with just one hash in it
    }

    /// <summary>Microsoft Update Catalog download links carry the file's SHA-1 in the file name.</summary>
    public static string? FromCatalogFileName(string fileName)
    {
        var m = Regex.Match(fileName, @"(?<![0-9a-fA-F])([0-9a-fA-F]{40})(?![0-9a-fA-F])");
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }
}

public sealed class InverseBoolToVisibility : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is true ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}
