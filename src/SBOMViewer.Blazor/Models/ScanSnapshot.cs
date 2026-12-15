namespace SBOMViewer.Blazor.Models;

/// <summary>One finding as remembered between scans: identity plus the KEV flag, nothing else.</summary>
public record SnapshotFinding(string Package, string Version, string VulnId, bool Kev);

/// <summary>
/// What is kept in IndexedDB after a scan so the next scan of the same file can say what is new.
/// <c>Truncated</c> means a hard cap was hit; <c>KevEnriched</c> means KEV enrichment succeeded.
/// </summary>
public record ScanSnapshot(
    DateTimeOffset ScannedAt,
    int PackageCount,
    bool Truncated,
    bool KevEnriched,
    IReadOnlyList<SnapshotFinding> Findings);

/// <summary>
/// The difference between the previous scan of a file and the current one.
/// <c>Reliable</c> is false when either scan was capped, so "new" may only mean "inside the cap this time".
/// <c>KevCompared</c> is false when KEV enrichment was missing from either scan, in which case
/// <c>NewlyKev</c> is empty by design rather than because nothing changed.
/// </summary>
public record ScanDelta(
    DateTimeOffset PreviousScanAt,
    IReadOnlySet<(string Package, string Version, string VulnId)> NewFindings,
    IReadOnlySet<string> NewlyKev,
    int ResolvedCount,
    bool Reliable,
    bool KevCompared = true);

/// <summary>Filled in by <c>VulnerabilityService.ScanAsync</c> so the caller can build a snapshot.</summary>
public class ScanInfo
{
    /// <summary>Either the package cap or the vuln-detail cap was hit.</summary>
    public bool Truncated { get; set; }

    /// <summary>An OSV batch query failed, so the results are incomplete and must not become the new snapshot.</summary>
    public bool Failed { get; set; }

    /// <summary>KEV status is trustworthy for this scan (fetched, or there was nothing to look up).</summary>
    public bool KevEnriched { get; set; }
}
