using Microsoft.Playwright;
using NUnit.Framework;

namespace SBOMViewer.E2E.Tests;

/// <summary>
/// Scan history: the delta banner after a second scan, one-click Re-check, and the lifecycle of the
/// snapshots in IndexedDB. OSV, EPSS and KEV are mocked so the second scan can differ from the first
/// without depending on live data. Snapshots are read straight from IndexedDB, not through the UI.
/// </summary>
[TestFixture]
public class ScanHistoryTests : TestBase
{
    private static string Bom(string subject) => $$"""
        {
          "bomFormat": "CycloneDX", "specVersion": "1.6", "version": 1,
          "metadata": { "component": { "type": "application", "name": "{{subject}}", "version": "1.0.0" } },
          "components": [ { "type": "library", "name": "lodash", "version": "4.17.20", "purl": "pkg:npm/lodash@4.17.20" } ]
        }
        """;

    private static FilePayload Payload(string name, string content) => new()
    {
        Name = name, MimeType = "application/json",
        Buffer = System.Text.Encoding.UTF8.GetBytes(content)
    };

    /// <summary>Mocks the scan's four endpoints. <paramref name="vulnIds"/> is read on every request, so a test can change it between scans.</summary>
    private async Task MockScan(Func<string[]> vulnIds, Func<bool>? osvDown = null)
    {
        await Page.RouteAsync("**/api.osv.dev/**", async route =>
        {
            if (osvDown?.Invoke() == true) { await route.AbortAsync(); return; }
            var url = route.Request.Url;
            if (url.Contains("querybatch"))
            {
                var vulns = string.Join(",", vulnIds().Select(i => $"{{\"id\":\"{i}\"}}"));
                await route.FulfillAsync(new() { ContentType = "application/json", Body = $"{{\"results\":[{{\"vulns\":[{vulns}]}}]}}" });
            }
            else
            {
                var id = url[(url.LastIndexOf('/') + 1)..];
                await route.FulfillAsync(new() { ContentType = "application/json",
                    Body = $"{{\"id\":\"{id}\",\"summary\":\"mock\",\"database_specific\":{{\"severity\":\"HIGH\"}}}}" });
            }
        });
        await Page.RouteAsync("**/api.first.org/**", r => r.FulfillAsync(new() { ContentType = "application/json", Body = "{\"data\":[]}" }));
        await Page.RouteAsync("**/raw.githubusercontent.com/**", r => r.FulfillAsync(new() { ContentType = "application/json", Body = "{\"vulnerabilities\":[]}" }));
    }

    private async Task ClearStoreAndReload()
    {
        await Page.EvaluateAsync("() => window.sbomRecentClear()");
        await Page.ReloadAsync();
        await Page.WaitForSelectorAsync(".nav", new() { Timeout = 30_000 });
    }

    private async Task ScanFromViewer()
    {
        await Page.Locator(".sidebar-item", new() { HasText = "Vulnerabilities" }).ClickAsync();
        var scan = Page.GetByRole(AriaRole.Button, new() { Name = "Scan for Vulnerabilities" })
            .Or(Page.GetByRole(AriaRole.Button, new() { Name = "Re-scan" }));
        await scan.First.ClickAsync();
        await Expect(Page.Locator(".vuln-card").Or(Page.Locator(".empty-state-title", new() { HasText = "No vulnerabilities" })).First)
            .ToBeVisibleAsync(new() { Timeout = 30_000 });
    }

    private async Task UploadScanAndReturnHome(FilePayload file)
    {
        await Page.Locator("input[type='file']").SetInputFilesAsync(file);
        await Expect(Page.Locator(".dashboard")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await ScanFromViewer();
        // Let the snapshot write land before the reload tears the page down.
        await Page.WaitForFunctionAsync("async () => (await window.sbomRecentList()).some(e => e.scannedAt)");
        await Page.ReloadAsync();
        await Page.WaitForSelectorAsync(".dropzone", new() { Timeout = 30_000 });
    }

    private Task<int> SnapshotCount() => Page.EvaluateAsync<int>("""
        () => new Promise((resolve, reject) => {
          const req = indexedDB.open('sbom-viewer');
          req.onsuccess = () => {
            const db = req.result;
            const r = db.transaction('scans', 'readonly').objectStore('scans').count();
            r.onsuccess = () => resolve(r.result);
            r.onerror = () => reject(r.error);
          };
          req.onerror = () => reject(req.error);
        })
        """);

    [Test]
    public async Task SecondScan_ShowsWhatIsNew_AndMarksTheRow()
    {
        var ids = new[] { "GHSA-aaaa" };
        await MockScan(() => ids);
        await ClearStoreAndReload();

        await UploadScanAndReturnHome(Payload("bom.json", Bom("shop")));
        Assert.That(await Page.Locator("[data-testid='scan-delta']").CountAsync(), Is.EqualTo(0), "no banner before a second scan");

        ids = ["GHSA-aaaa", "GHSA-bbbb"];
        await Page.Locator(".recent-recheck").First.ClickAsync();

        var banner = Page.Locator("[data-testid='scan-delta']");
        await Expect(banner).ToContainTextAsync("1 new since your last scan", new() { Timeout = 30_000 });
        await Expect(Page.Locator(".new-pill")).ToHaveCountAsync(1);
        await Expect(Page.Locator(".vuln-card", new() { HasText = "GHSA-bbbb" }).Locator(".new-pill")).ToBeVisibleAsync();

        await Page.GetByRole(AriaRole.Button, new() { Name = "New only" }).ClickAsync();
        await Expect(Page.Locator(".vuln-card")).ToHaveCountAsync(1);
    }

    [Test]
    public async Task Recheck_StartsAScan_AndReportsNothingNewWhenUnchanged()
    {
        await MockScan(() => ["GHSA-aaaa"]);
        await ClearStoreAndReload();
        await UploadScanAndReturnHome(Payload("bom.json", Bom("shop")));

        await Expect(Page.Locator(".recent-item-scan")).ToContainTextAsync("scanned");
        await Page.Locator(".recent-recheck").First.ClickAsync();

        await Expect(Page.Locator("[data-testid='scan-delta']"))
            .ToContainTextAsync("No new vulnerabilities", new() { Timeout = 30_000 });
    }

    [Test]
    public async Task RemoveAndClear_DeleteTheSnapshot()
    {
        await MockScan(() => ["GHSA-aaaa"]);
        await ClearStoreAndReload();
        await UploadScanAndReturnHome(Payload("a.json", Bom("one")));
        await Page.Locator("input[type='file']").SetInputFilesAsync(Payload("b.json", Bom("two")));
        await ScanFromViewer();
        await Page.WaitForFunctionAsync("async () => (await window.sbomRecentList()).filter(e => e.scannedAt).length === 2");
        await Page.ReloadAsync();
        await Page.WaitForSelectorAsync(".dropzone", new() { Timeout = 30_000 });
        Assert.That(await SnapshotCount(), Is.EqualTo(2));

        await Page.Locator(".recent-remove").First.ClickAsync();
        await Expect(Page.Locator(".recent-entry")).ToHaveCountAsync(1);
        Assert.That(await SnapshotCount(), Is.EqualTo(1), "removing an entry deletes its snapshot");

        await Page.Locator(".recent-clear").ClickAsync();
        await Expect(Page.Locator(".recent-entry")).ToHaveCountAsync(0);
        Assert.That(await SnapshotCount(), Is.EqualTo(0), "Clear deletes every snapshot");
    }

    [Test]
    public async Task ContentEvictedEntry_KeepsItsHistory_AndComparesOnRedrop()
    {
        var ids = new[] { "GHSA-aaaa" };
        await MockScan(() => ids);
        await ClearStoreAndReload();

        var first = Payload("first.json", Bom("first"));
        await UploadScanAndReturnHome(first);
        for (var i = 0; i < 5; i++)
        {
            await Page.Locator("input[type='file']").SetInputFilesAsync(Payload($"f{i}.json", Bom($"filler{i}")));
            await Expect(Page.Locator(".dashboard")).ToBeVisibleAsync(new() { Timeout = 15_000 });
            await Page.ReloadAsync();
            await Page.WaitForSelectorAsync(".dropzone", new() { Timeout = 30_000 });
        }

        Assert.That(await SnapshotCount(), Is.EqualTo(1), "evicting the content must not delete the snapshot");
        await Page.Locator(".recent-more").ClickAsync();
        await Expect(Page.Locator(".recent-item-gone .recent-item-meta", new() { HasText = "scanned" })).ToBeVisibleAsync();

        ids = ["GHSA-aaaa", "GHSA-cccc"];
        await Page.Locator("input[type='file']").SetInputFilesAsync(first);
        await Expect(Page.Locator(".dashboard")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await ScanFromViewer();
        await Expect(Page.Locator("[data-testid='scan-delta']")).ToContainTextAsync("1 new since your last scan");
    }

    [Test]
    public async Task FailedScan_LeavesThePreviousSnapshotUntouched()
    {
        var down = false;
        await MockScan(() => ["GHSA-aaaa"], () => down);
        await ClearStoreAndReload();
        await UploadScanAndReturnHome(Payload("bom.json", Bom("shop")));

        var before = await Page.EvaluateAsync<long>("async () => (await window.sbomRecentList())[0].scannedAt");

        down = true;
        await Page.Locator(".recent-recheck").First.ClickAsync();
        // OSV batch failures degrade to "no vulnerabilities" per package; wait for the scan to finish.
        await Expect(Page.Locator(".dashboard")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Expect(Page.Locator(".scan-running")).ToHaveCountAsync(0, new() { Timeout = 30_000 });

        // The batch failure is swallowed into "no vulnerabilities", but it must not replace the history.
        var after = await Page.EvaluateAsync<long>("async () => (await window.sbomRecentList())[0].scannedAt");
        Assert.That(after, Is.EqualTo(before));
        Assert.That(await SnapshotCount(), Is.EqualTo(1));
    }
}
