using FluentAssertions;
using SBOMViewer.Blazor.Models;
using SBOMViewer.Blazor.Services;

namespace SBOMViewer.Blazor.Tests.Services;

public class ScanDeltaServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 12, 9, 0, 0, TimeSpan.Zero);

    private static SnapshotFinding F(string pkg, string ver, string id, bool kev = false) => new(pkg, ver, id, kev);

    private static ScanSnapshot Snap(IEnumerable<SnapshotFinding> findings,
        bool truncated = false, bool kevEnriched = true) =>
        new(T0, 10, truncated, kevEnriched, findings.ToList());

    [Fact]
    public void Identical_ScansProduceAnEmptyDelta()
    {
        var f = new[] { F("a", "1", "CVE-1"), F("b", "2", "CVE-2") };

        var delta = ScanDeltaService.Compute(Snap(f), Snap(f));

        delta.NewFindings.Should().BeEmpty();
        delta.NewlyKev.Should().BeEmpty();
        delta.ResolvedCount.Should().Be(0);
        delta.Reliable.Should().BeTrue();
        delta.PreviousScanAt.Should().Be(T0);
    }

    [Fact]
    public void AddedFinding_IsReportedAsNew()
    {
        var delta = ScanDeltaService.Compute(
            Snap([F("a", "1", "CVE-1")]),
            Snap([F("a", "1", "CVE-1"), F("a", "1", "CVE-2")]));

        delta.NewFindings.Should().ContainSingle().Which.Should().Be(("a", "1", "CVE-2"));
    }

    [Fact]
    public void MissingFinding_IsCountedAsResolved()
    {
        var delta = ScanDeltaService.Compute(
            Snap([F("a", "1", "CVE-1"), F("a", "1", "CVE-2")]),
            Snap([F("a", "1", "CVE-1")]));

        delta.ResolvedCount.Should().Be(1);
        delta.NewFindings.Should().BeEmpty();
    }

    [Fact]
    public void SameVulnOnTwoPackages_IsTwoFindings()
    {
        var delta = ScanDeltaService.Compute(
            Snap([F("a", "1", "CVE-1")]),
            Snap([F("a", "1", "CVE-1"), F("b", "1", "CVE-1")]));

        delta.NewFindings.Should().ContainSingle().Which.Should().Be(("b", "1", "CVE-1"));
    }

    [Fact]
    public void SamePackageNewVersion_IsANewFinding()
    {
        var delta = ScanDeltaService.Compute(Snap([F("a", "1", "CVE-1")]), Snap([F("a", "2", "CVE-1")]));

        delta.NewFindings.Should().ContainSingle();
        delta.ResolvedCount.Should().Be(1);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void CappedScan_MakesTheDeltaUnreliable(bool prevTruncated, bool currTruncated)
    {
        var delta = ScanDeltaService.Compute(
            Snap([F("a", "1", "CVE-1")], truncated: prevTruncated),
            Snap([F("a", "1", "CVE-1")], truncated: currTruncated));

        delta.Reliable.Should().BeFalse();
    }

    [Fact]
    public void NewlyKev_IsReported_WhenBothScansHadKev()
    {
        var delta = ScanDeltaService.Compute(
            Snap([F("a", "1", "CVE-1", kev: false)]),
            Snap([F("a", "1", "CVE-1", kev: true)]));

        delta.NewlyKev.Should().BeEquivalentTo(["CVE-1"]);
        delta.KevCompared.Should().BeTrue();
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void NewlyKev_IsSuppressed_WhenEitherScanLackedKev(bool prevEnriched, bool currEnriched)
    {
        // A failed KEV fetch last time must not flag every exploited CVE as newly listed today.
        var delta = ScanDeltaService.Compute(
            Snap([F("a", "1", "CVE-1", kev: false)], kevEnriched: prevEnriched),
            Snap([F("a", "1", "CVE-1", kev: true)], kevEnriched: currEnriched));

        delta.NewlyKev.Should().BeEmpty();
        delta.KevCompared.Should().BeFalse();
    }

    [Fact]
    public void AlreadyKev_IsNotNewlyKev()
    {
        var f = new[] { F("a", "1", "CVE-1", kev: true) };

        ScanDeltaService.Compute(Snap(f), Snap(f)).NewlyKev.Should().BeEmpty();
    }

    [Fact]
    public void ToSnapshot_ProjectsFindingsAndDeduplicates()
    {
        var results = new List<VulnerabilityResult>
        {
            new("a", "1", [new("CVE-1", null, null, null, null, null, null, true), new("CVE-1", null, null, null, null)]),
            new("b", "2", [new("CVE-1", null, null, null, null)])
        };

        var snap = ScanDeltaService.ToSnapshot(results, 2, truncated: true, kevEnriched: false, T0);

        snap.PackageCount.Should().Be(2);
        snap.Truncated.Should().BeTrue();
        snap.KevEnriched.Should().BeFalse();
        snap.Findings.Should().Contain(F("a", "1", "CVE-1", true));
        snap.Findings.Should().Contain(F("b", "2", "CVE-1"));
    }
}
