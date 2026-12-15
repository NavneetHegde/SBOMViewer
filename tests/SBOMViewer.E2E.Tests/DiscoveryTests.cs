using NUnit.Framework;

namespace SBOMViewer.E2E.Tests;

/// <summary>
/// Crawler / agent discovery files. Fetched over HTTP rather than through the page:
/// the SPA fallback in staticwebapp.config.json would serve index.html for a missing
/// file with a 200, so the tests check the body is not the app shell.
/// </summary>
[TestFixture]
public class DiscoveryTests : TestBase
{
    [TestCase("/robots.txt", "Sitemap: https://sbomviewer.com/sitemap.xml")]
    [TestCase("/llms.txt", "# SBOM Viewer")]
    [Category("Smoke")]
    public async Task DiscoveryFile_IsServedAsPlainText(string path, string expected)
    {
        var response = await Page.APIRequest.GetAsync(BaseUrl.TrimEnd('/') + path);
        Assert.That(response.Status, Is.EqualTo(200));
        Assert.That(response.Headers["content-type"], Does.StartWith("text/plain"));

        var body = await response.TextAsync();
        Assert.That(body, Does.Contain(expected));
        Assert.That(body, Does.Not.Contain("<div id=\"app\">"), "SPA fallback served instead of the file");
    }

    [Test, Category("Smoke")]
    public async Task IndexHtml_CarriesStaticSummaryForAgents()
    {
        // Agents that don't execute WebAssembly only ever see the raw index.html.
        var response = await Page.APIRequest.GetAsync(BaseUrl.TrimEnd('/') + "/");
        var html = await response.TextAsync();
        Assert.That(html, Does.Contain("id=\"about-sbom-viewer\""));
        Assert.That(html, Does.Contain("href=\"/llms.txt\""));
        Assert.That(html, Does.Not.Contain("Your Organization"));
    }

    [Test]
    public async Task StaticSummary_IsReplacedOnceTheAppRenders() =>
        // TestBase has already waited for .nav, i.e. Blazor rendered into #app.
        await Expect(Page.Locator("#about-sbom-viewer")).ToHaveCountAsync(0);
}
