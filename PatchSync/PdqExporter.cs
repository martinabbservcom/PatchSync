namespace PatchSync;

/// <summary>
/// Turns a downloaded package into a PDQ Deploy package file.
/// PDQ's XML schema is not publicly documented, so the real exporter is added once a
/// sample package export from PDQ Deploy is available. Until then <see cref="NotAvailable"/> is used.
/// </summary>
public interface IPdqExporter
{
    /// <summary>Writes one PDQ-importable file per entry into <paramref name="outputDir"/>.</summary>
    void Export(string repositoryPath, string month, IEnumerable<ManifestEntry> entries, string outputDir);
}

public sealed class NotAvailable : IPdqExporter
{
    public void Export(string repositoryPath, string month, IEnumerable<ManifestEntry> entries, string outputDir) =>
        throw new NotSupportedException(
            "PDQ export is not implemented yet: it needs a sample package export from PDQ Deploy to match its XML format.");
}
