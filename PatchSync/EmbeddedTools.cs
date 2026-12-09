using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace PatchSync;

/// <summary>The private Python + cvdupdate that ships inside PatchSync.exe (see Tools\Build-Tools.ps1), so no machine needs Python installed.</summary>
public static class EmbeddedTools
{
    const string BundleName = "tools/cvdupdate-bundle.zip", InfoName = "tools/bundle.json";
    static readonly Assembly Asm = typeof(EmbeddedTools).Assembly;

    public static bool Available => Asm.GetManifestResourceInfo(BundleName) is not null;

    /// <summary>For example "Python 3.15.3 with cvdupdate 1.2.0".</summary>
    public static string Description
    {
        get
        {
            try
            {
                using var s = Asm.GetManifestResourceStream(InfoName);
                if (s is null) return "built-in Python with cvdupdate";
                using var doc = JsonDocument.Parse(s);
                return $"Python {doc.RootElement.GetProperty("python").GetString()} with cvdupdate {doc.RootElement.GetProperty("cvdupdate").GetString()}";
            }
            catch { return "built-in Python with cvdupdate"; }
        }
    }

    /// <summary>Path of the bundled python.exe, unpacked on first use to %LOCALAPPDATA%\PatchSync\tools\&lt;build id&gt;; null if this build carries no bundle.</summary>
    public static string? PythonExe()
    {
        if (!Available) return null;
        string id;
        using (var info = Asm.GetManifestResourceStream(InfoName))
        using (var bundle = Asm.GetManifestResourceStream(BundleName)!)
        {
            var seed = new MemoryStream();
            info?.CopyTo(seed);
            seed.Write(BitConverter.GetBytes(bundle.Length));
            id = Convert.ToHexString(SHA256.HashData(seed.ToArray()))[..12].ToLowerInvariant();
        }
        var tools = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PatchSync", "tools");
        var dir = Path.Combine(tools, id);
        var exe = Path.Combine(dir, "python.exe");
        if (File.Exists(Path.Combine(dir, ".ok")) && File.Exists(exe)) return exe;

        Directory.CreateDirectory(tools);
        foreach (var old in Directory.GetDirectories(tools)) { try { Directory.Delete(old, true); } catch { } }   // earlier builds' copies
        var tmp = dir + ".tmp";
        Directory.CreateDirectory(tmp);
        using (var bundle = Asm.GetManifestResourceStream(BundleName)!)
            new ZipArchive(bundle).ExtractToDirectory(tmp, overwriteFiles: true);
        File.WriteAllText(Path.Combine(tmp, ".ok"), id);
        Directory.Move(tmp, dir);
        return exe;
    }
}
