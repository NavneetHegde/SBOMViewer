using SBOMViewer.Blazor.Models;

namespace SBOMViewer.Blazor.Services;

/// <summary>
/// Pure comparison of two scans of the same file. A finding's identity is (package, version, vulnId).
/// </summary>
public static class ScanDeltaService
{
    public static ScanSnapshot ToSnapshot(
        IReadOnlyList<VulnerabilityResult> results, int packageCount, bool truncated, bool kevEnriched,
        DateTimeOffset scannedAt)
    {
        var findings = results
            .SelectMany(r => r.Vulnerabilities.Select(v =>
                new SnapshotFinding(r.PackageName, r.PackageVersion, v.Id, v.IsKnownExploited)))
            .Distinct()
            .ToList();

        return new ScanSnapshot(scannedAt, packageCount, truncated, kevEnriched, findings);
    }

    public static ScanDelta Compute(ScanSnapshot previous, ScanSnapshot current)
    {
        static (string, string, string) Key(SnapshotFinding f) => (f.Package, f.Version, f.VulnId);

        var before = previous.Findings.Select(Key).ToHashSet();
        var now = current.Findings.Select(Key).ToHashSet();

        var added = now.Where(k => !before.Contains(k)).ToHashSet();
        var resolved = before.Count(k => !now.Contains(k));

        // A failed KEV fetch in either scan would make every entry look newly listed (or newly unlisted).
        var kevCompared = previous.KevEnriched && current.KevEnriched;
        var newlyKev = new HashSet<string>();
        if (kevCompared)
        {
            var wasKev = previous.Findings.Where(f => f.Kev).Select(f => f.VulnId).ToHashSet();
            foreach (var f in current.Findings)
                if (f.Kev && !wasKev.Contains(f.VulnId))
                    newlyKev.Add(f.VulnId);
        }

        return new ScanDelta(
            previous.ScannedAt, added, newlyKev, resolved,
            Reliable: !previous.Truncated && !current.Truncated,
            KevCompared: kevCompared);
    }
}
