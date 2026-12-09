namespace PatchSync;

/// <summary>Where things live in the repository: monthly Windows updates in one folder per month, everything else in "Latest".</summary>
public static class RepoLayout
{
    /// <summary>Folder for packages that are replaced in place (links, vendor pages, Office, ClamAV). Called "Direct" before 1.5.4.</summary>
    public const string LatestName = "Latest";

    /// <summary>The Latest folder of a repository. An older repository's Direct folder is renamed to Latest the first time it is seen.</summary>
    public static string LatestDir(string repositoryPath)
    {
        var latest = Path.Combine(repositoryPath, LatestName);
        var old = Path.Combine(repositoryPath, "Direct");
        if (!Directory.Exists(latest) && Directory.Exists(old))
        {
            try { Directory.Move(old, latest); }
            catch { return old; }   // in use or read-only: keep working from the old name
        }
        return latest;
    }
}
