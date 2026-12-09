using System.Net;

namespace Tests.Api;

public class AdminPageTests
{
    [Test]
    public async Task Admin_page_is_served_without_credentials_when_a_key_is_configured()
    {
        using var factory = new KataApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/admin");
        var html = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("text/html"));
        foreach (var asset in new[] { "/admin.js", "/admin.css", "/team.css", "/tokens.css" })
            Assert.That(html, Does.Contain($"\"{asset}\""));
        foreach (var id in new[] { "key-form", "waiting", "teams" })
            Assert.That(html, Does.Contain($"id=\"{id}\""));
    }

    [Test]
    public async Task Admin_page_does_not_contain_the_key()
    {
        using var factory = new KataApiFactory();
        using var client = factory.CreateClient();

        Assert.That(await client.GetStringAsync("/admin"), Does.Not.Contain(KataApiFactory.TestAdminKey));
    }

    [TestCase(null)]
    [TestCase("")]
    public async Task Admin_page_is_404_when_no_key_is_configured(string? key)
    {
        using var factory = new KataApiFactory { AdminKey = key };
        using var client = factory.CreateClient();

        Assert.That((await client.GetAsync("/admin")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [TestCase("/admin.js")]
    [TestCase("/admin.css")]
    public async Task Admin_assets_are_served(string path)
    {
        using var factory = new KataApiFactory();
        using var client = factory.CreateClient();

        Assert.That((await client.GetAsync(path)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task Admin_script_sends_the_key_header_the_page_names_and_never_builds_html_from_team_names()
    {
        using var factory = new KataApiFactory();
        using var client = factory.CreateClient();

        var page = await client.GetStringAsync("/admin");
        var script = await client.GetStringAsync("/admin.js");

        Assert.That(page, Does.Contain("data-key-header=\"X-Admin-Key\""));
        Assert.That(script, Does.Contain("dataset.keyHeader"));
        Assert.That(script, Does.Not.Contain("innerHTML"));
    }

    [Test]
    public async Task Admin_page_shows_errors_outside_the_sections_that_start_hidden()
    {
        using var factory = new KataApiFactory();
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync("/admin");

        Assert.That(html.IndexOf("id=\"status\"", StringComparison.Ordinal),
            Is.InRange(0, html.IndexOf("id=\"key-form\"", StringComparison.Ordinal)));
    }
}
