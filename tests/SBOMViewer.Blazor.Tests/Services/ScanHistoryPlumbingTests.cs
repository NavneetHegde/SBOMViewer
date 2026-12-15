using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using SBOMViewer.Blazor.Models;
using SBOMViewer.Blazor.Services;

namespace SBOMViewer.Blazor.Tests.Services;

/// <summary>RecentId plumbing, the best-effort scan store, and what the scan reports for history.</summary>
public class ScanHistoryPlumbingTests
{
    private sealed class FakeJs(Func<string, object?> handler) : IJSRuntime
    {
        public List<string> Calls { get; } = [];

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            Calls.Add(identifier);
            return new ValueTask<TValue>((TValue)handler(identifier)!);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken ct, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);
    }

    private sealed class RouteAwareMockHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }

    private sealed class FakeFile(string name, string content) : IBrowserFile
    {
        public string Name => name;
        public DateTimeOffset LastModified => DateTimeOffset.UtcNow;
        public long Size => content.Length;
        public string ContentType => "application/json";
        public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken ct = default) =>
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content));
    }

    [Fact]
    public async Task LoadAsync_SurfacesTheRecentId()
    {
        var store = new RecentSbomStore(new FakeJs(_ => (long?)42));
        var loader = new SbomLoader(new SchemaService(), store);

        var result = await loader.LoadAsync(new FakeFile("bom.json", TestData.TestJson.ValidCycloneDXWithComponents));

        result.Success.Should().BeTrue();
        result.RecentId.Should().Be(42);
    }

    [Fact]
    public async Task LoadAsync_WhenStorageFails_StillSucceedsWithNoId()
    {
        var store = new RecentSbomStore(new FakeJs(_ => throw new JSException("no IndexedDB")));
        var loader = new SbomLoader(new SchemaService(), store);

        var result = await loader.LoadAsync(new FakeFile("bom.json", TestData.TestJson.ValidCycloneDXWithComponents));

        result.Success.Should().BeTrue();
        result.RecentId.Should().BeNull();
    }

    [Fact]
    public void Load_String_LeavesRecentIdNull()
    {
        new SbomLoader(new SchemaService()).Load(TestData.TestJson.ValidCycloneDXWithComponents, "x.json")
            .RecentId.Should().BeNull();
    }

    [Fact]
    public void SbomState_CarriesRecentId_AndClearResetsIt()
    {
        var state = new SbomState();
        var loaded = new SbomLoader(new SchemaService())
            .Load(TestData.TestJson.ValidCycloneDXWithComponents, "x.json") with { RecentId = 7 };

        state.Load(loaded, scanOnOpen: true);
        state.RecentId.Should().Be(7);
        state.ScanOnOpen.Should().BeTrue();

        state.Clear();
        state.RecentId.Should().BeNull();
        state.ScanOnOpen.Should().BeFalse();
    }

    [Fact]
    public void SbomState_Sample_GetsNoRecentId()
    {
        var state = new SbomState();
        var loaded = new SbomLoader(new SchemaService())
            .Load(TestData.TestJson.ValidCycloneDXWithComponents, "x.json") with { RecentId = 7 };

        state.Load(loaded, isSample: true);

        state.RecentId.Should().BeNull();
    }

    [Fact]
    public async Task ScanStore_WhenJsThrows_DegradesToNoHistory()
    {
        var store = new RecentSbomStore(new FakeJs(_ => throw new JSException("quota")));
        var snap = new ScanSnapshot(DateTimeOffset.UtcNow, 1, false, true, []);

        await store.SaveScanAsync(1, snap);          // must not throw
        (await store.GetScanAsync(1)).Should().BeNull();
    }

    [Fact]
    public async Task ScanStore_WhenNothingStored_ReturnsNull()
    {
        var store = new RecentSbomStore(new FakeJs(_ => null));

        (await store.GetScanAsync(1)).Should().BeNull();
    }

    [Fact]
    public void RecentSbom_ScanLabel_ReadsLikeTheLandingPageRow()
    {
        var now = DateTimeOffset.UtcNow;
        var item = new RecentSbom(1, "bom.json", "CycloneDX 1.6", 100, now.ToUnixTimeMilliseconds(),
            ScannedAt: now.AddDays(-23).ToUnixTimeMilliseconds(), FindingCount: 47);

        item.ScanLabel(now).Should().Be("scanned 23 days ago, 47 found");
        new RecentSbom(1, "bom.json", "x", 1, 0).ScanLabel(now).Should().BeNull();
    }

    private static HttpResponseMessage Ok(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    [Fact]
    public async Task ScanAsync_ReportsKevEnriched_AndNotTruncated()
    {
        var handler = new RouteAwareMockHandler(r =>
        {
            var url = r.RequestUri!.ToString();
            if (url.Contains("querybatch")) return Ok("""{ "results": [{ "vulns": [{ "id": "GHSA-1" }] }] }""");
            if (url.Contains("/v1/vulns/")) return Ok("""{ "id": "GHSA-1", "aliases": ["CVE-1"] }""");
            if (url.Contains("api.first.org")) return Ok("""{ "data": [] }""");
            if (url.Contains("kev-data")) return Ok("""{ "vulnerabilities": [] }""");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var service = new VulnerabilityService(new HttpClient(handler) { BaseAddress = new Uri("https://api.osv.dev") });
        var info = new ScanInfo();

        await service.ScanAsync([new("a", "1", "npm", null)], info: info);

        info.KevEnriched.Should().BeTrue();
        info.Truncated.Should().BeFalse();
    }

    [Fact]
    public async Task ScanAsync_WhenKevFetchFails_ReportsNotEnriched()
    {
        var handler = new RouteAwareMockHandler(r =>
        {
            var url = r.RequestUri!.ToString();
            if (url.Contains("querybatch")) return Ok("""{ "results": [{ "vulns": [{ "id": "GHSA-1" }] }] }""");
            if (url.Contains("/v1/vulns/")) return Ok("""{ "id": "GHSA-1", "aliases": ["CVE-1"] }""");
            if (url.Contains("api.first.org")) return Ok("""{ "data": [] }""");
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        });
        var service = new VulnerabilityService(new HttpClient(handler) { BaseAddress = new Uri("https://api.osv.dev") });
        var info = new ScanInfo();

        await service.ScanAsync([new("a", "1", "npm", null)], info: info);

        info.KevEnriched.Should().BeFalse();
    }

    [Fact]
    public async Task ScanAsync_WhenOsvBatchFails_ReportsFailed()
    {
        var handler = new RouteAwareMockHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var service = new VulnerabilityService(new HttpClient(handler) { BaseAddress = new Uri("https://api.osv.dev") });
        var info = new ScanInfo();

        await service.ScanAsync([new("a", "1", "npm", null)], info: info);

        info.Failed.Should().BeTrue();
    }

    [Fact]
    public async Task ScanAsync_OverThePackageCap_ReportsTruncated()
    {
        var handler = new RouteAwareMockHandler(_ => Ok("""{ "results": [] }"""));
        var service = new VulnerabilityService(new HttpClient(handler) { BaseAddress = new Uri("https://api.osv.dev") });
        var info = new ScanInfo();
        var many = Enumerable.Range(0, VulnerabilityService.MaxPackagesToScan + 1)
            .Select(i => new PackageInfo($"p{i}", "1", "npm", null)).ToList();

        await service.ScanAsync(many, info: info);

        info.Truncated.Should().BeTrue();
    }
}
