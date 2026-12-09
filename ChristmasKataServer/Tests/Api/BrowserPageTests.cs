using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using WebAPI.Kata.Puzzles;
using WebAPI.Service;

namespace Tests.Api;

[Explicit("Needs Chrome or Edge installed. Set CHROME_PATH if it is somewhere unusual.")]
[Category("Browser")]
public class BrowserPageTests
{
    private const string RoundOneNotice = "Round 1 done. Explain your solution to an organiser to unlock 2.1.";

    private KataApiFactory _factory = null!;
    private HeadlessBrowser _browser = null!;
    private string _server = null!;

    [SetUp]
    public async Task SetUp()
    {
        var executable = HeadlessBrowser.Find();
        Assume.That(executable, Is.Not.Null, "No Chrome or Edge found");

        _factory = new KataApiFactory();
        _factory.UseKestrel(0);
        _factory.StartServer();
        _server = _factory.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
        _browser = await HeadlessBrowser.Start(executable!);
    }

    [TearDown]
    public async Task TearDown()
    {
        if (_browser is not null) await _browser.DisposeAsync();
        _factory?.Dispose();
    }

    private IParticipantRepository Repository => _factory.Services.GetRequiredService<IParticipantRepository>();

    private async Task<HttpClient> TeamPastRoundOne(string name)
    {
        var client = await _factory.RegisterTeam(name);
        foreach (var puzzle in PuzzleCatalogue.InRound(1)) await Repository.RecordScore(name, puzzle, 136);
        return client;
    }

    private async Task OpenAdminWithKey(string key)
    {
        await _browser.Open(_server + "/admin");
        await _browser.Until("!document.getElementById('key-form').hidden");
        await _browser.Run($$"""
            document.querySelector('[name=adminKey]').value = {{System.Text.Json.JsonSerializer.Serialize(key)}};
            document.getElementById('key-form').requestSubmit();
            """);
    }

    [Test]
    public async Task Organiser_sees_a_waiting_team_and_clears_its_gate()
    {
        using var pandas = await TeamPastRoundOne("festive-pandas");
        using var fresh = await _factory.RegisterTeam("grinch");

        await OpenAdminWithKey(KataApiFactory.TestAdminKey);
        await _browser.Until("document.querySelectorAll('#waiting tbody tr').length === 1");

        var row = await _browser.Text("#waiting tbody tr");
        Assert.That(row, Does.Contain("festive-pandas").And.Contain("round 1").And.Contain("2.1"));
        Assert.That(row, Does.Contain("under 1 min").And.Contain("Clear gate"));
        Assert.That((await _browser.Run("document.getElementById('key-form').hidden")).GetBoolean(), Is.True);
        Assert.That((await _browser.Run("document.querySelectorAll('#teams tbody tr').length")).GetInt32(), Is.EqualTo(2));

        await _browser.Run("document.querySelector('#waiting .clear').click()");
        await _browser.Until("!document.getElementById('waiting-empty').hidden");

        Assert.That(_browser.Dialogs, Is.EqualTo(new[] { "Clear round 1 for festive-pandas? They can start 2.1." }));
        Assert.That((await _browser.Run("document.getElementById('waiting').hidden")).GetBoolean(), Is.True);
        Assert.That((await _browser.Run("document.getElementById('clear-error').hidden")).GetBoolean(), Is.True);
        var teams = await _browser.Text("#teams tbody");
        Assert.That(teams, Does.Contain("festive-pandas2.11").And.Contain("grinch1.1—"));
        Assert.That((await Repository.GetParticipantBy("festive-pandas"))!.WaitingAtGate, Is.Null);
        Assert.That((await pandas.PostAsync("/puzzles/2.1/challenges", null)).StatusCode,
            Is.EqualTo(HttpStatusCode.Created));
    }

    [Test]
    public async Task A_team_that_reaches_a_gate_appears_without_a_reload()
    {
        await OpenAdminWithKey(KataApiFactory.TestAdminKey);
        await _browser.Until("!document.getElementById('waiting-empty').hidden");

        using var team = await TeamPastRoundOne("late-arrival");

        await _browser.Until("document.querySelectorAll('#waiting tbody tr').length === 1");
        Assert.That(await _browser.Text("#waiting tbody tr"), Does.Contain("late-arrival"));
    }

    [Test]
    public async Task A_wrong_key_is_refused_and_forgotten()
    {
        using var team = await TeamPastRoundOne("festive-pandas");

        await OpenAdminWithKey("not-the-organiser-key-at-all");
        await _browser.Until("!document.getElementById('key-error').hidden");

        Assert.That(await _browser.Text("#key-error"), Is.EqualTo("Key not recognised"));
        Assert.That((await _browser.Run("document.getElementById('key-form').hidden")).GetBoolean(), Is.False);
        Assert.That((await _browser.Run("document.getElementById('waiting-section').hidden")).GetBoolean(), Is.True);
        Assert.That((await _browser.Run("sessionStorage.length + localStorage.length")).GetInt32(), Is.Zero);
        Assert.That((await _browser.Run("document.body.innerText")).GetString(), Does.Not.Contain("festive-pandas"));
    }

    [Test]
    public async Task A_key_that_cannot_be_sent_is_explained_and_not_reported_as_a_network_failure()
    {
        await OpenAdminWithKey("organiser-kéy-with-an-accent");
        await _browser.Until("!document.getElementById('key-error').hidden");

        Assert.That(await _browser.Text("#key-error"), Does.Contain("cannot be sent"));
        Assert.That((await _browser.Run("document.getElementById('status').hidden")).GetBoolean(), Is.True);
    }

    [Test]
    public async Task The_key_lasts_for_the_tab_and_signing_out_forgets_it()
    {
        await OpenAdminWithKey(KataApiFactory.TestAdminKey);
        await _browser.Until("!document.getElementById('teams-section').hidden");

        await _browser.Open(_server + "/admin");
        await _browser.Until("!document.getElementById('teams-section').hidden");
        Assert.That((await _browser.Run("localStorage.length")).GetInt32(), Is.Zero);

        await _browser.Run("document.getElementById('sign-out').click()");

        await _browser.Until("!document.getElementById('key-form').hidden");
        Assert.That((await _browser.Run("sessionStorage.length")).GetInt32(), Is.Zero);
        Assert.That((await _browser.Run("document.getElementById('teams-section').hidden")).GetBoolean(), Is.True);
    }

    [Test]
    public async Task A_failed_load_is_shown_before_anything_has_loaded()
    {
        await _browser.Open(_server + "/admin");
        await _browser.Until("!document.getElementById('key-form').hidden");
        await _browser.Run("window.fetch = () => Promise.resolve(new Response('', { status: 503 }))");
        await _browser.Run($$"""
            document.querySelector('[name=adminKey]').value = {{System.Text.Json.JsonSerializer.Serialize(KataApiFactory.TestAdminKey)}};
            document.getElementById('key-form').requestSubmit();
            """);

        await _browser.Until("!document.getElementById('status').hidden");
        Assert.That(await _browser.Text("#status"), Is.EqualTo("Could not load teams (HTTP 503), retrying"));
        Assert.That((await _browser.Run("getComputedStyle(document.getElementById('status')).display")).GetString(),
            Is.Not.EqualTo("none"));
    }

    [Test]
    public async Task A_clear_the_server_refuses_is_reported_and_the_message_survives_the_next_refresh()
    {
        using var pandas = await TeamPastRoundOne("festive-pandas");
        await OpenAdminWithKey(KataApiFactory.TestAdminKey);
        await _browser.Until("document.querySelectorAll('#waiting tbody tr').length === 1");
        await _browser.Run("""
            const real = window.fetch;
            window.fetch = (url, options) => options?.method === 'POST'
              ? Promise.resolve(new Response('', { status: 500 }))
              : real(url, options);
            """);

        await _browser.Run("document.querySelector('#waiting .clear').click()");
        await _browser.Until("!document.getElementById('clear-error').hidden");

        Assert.That(await _browser.Text("#clear-error"),
            Is.EqualTo("Could not clear the gate for festive-pandas (HTTP 500). Try again."));
        await Task.Delay(TimeSpan.FromSeconds(6));
        Assert.That((await _browser.Run("document.getElementById('clear-error').hidden")).GetBoolean(), Is.False);
        Assert.That((await _browser.Run("document.querySelector('#waiting .clear').disabled")).GetBoolean(), Is.False);
        Assert.That((await Repository.GetParticipantBy("festive-pandas"))!.WaitingAtGate, Is.EqualTo(1));
    }

    [Test]
    public async Task A_clear_whose_reply_is_lost_is_not_reported_as_failed()
    {
        using var pandas = await TeamPastRoundOne("festive-pandas");
        await OpenAdminWithKey(KataApiFactory.TestAdminKey);
        await _browser.Until("document.querySelectorAll('#waiting tbody tr').length === 1");
        await _browser.Run("""
            const real = window.fetch;
            window.fetch = (url, options) => options?.method === 'POST'
              ? real(url, options).then(() => { throw new TypeError('connection lost'); })
              : real(url, options);
            """);

        await _browser.Run("document.querySelector('#waiting .clear').click()");
        await _browser.Until("!document.getElementById('waiting-empty').hidden");

        Assert.That((await _browser.Run("document.getElementById('clear-error').hidden")).GetBoolean(), Is.True);
    }

    [Test]
    public async Task Team_page_says_to_see_an_organiser_and_moves_on_when_the_gate_is_cleared()
    {
        using var pandas = await TeamPastRoundOne("festive-pandas");
        var secret = pandas.DefaultRequestHeaders.GetValues("X-Unique-Key").Single();

        await _browser.Open(_server + "/team");
        await _browser.Run($$"""
            localStorage.setItem('hth.teamName', 'festive-pandas');
            localStorage.setItem('hth.uniqueKey', {{System.Text.Json.JsonSerializer.Serialize(secret)}});
            """);
        await _browser.Open(_server + "/team");
        await _browser.Until("document.querySelector('#next-up .detail')");

        Assert.That(await _browser.Text("#next-up .detail"), Is.EqualTo(RoundOneNotice));
        Assert.That(await _browser.Text("#next-up"), Does.StartWith("2.1 "));
        Assert.That(await _browser.Text("tr[data-puzzle='2.1'] .status"), Is.EqualTo("locked"));
        await _browser.Run("window.loadedAt = performance.timeOrigin");

        using var admin = _factory.Admin();
        Assert.That((await admin.PostAsync("/admin/teams/festive-pandas/gates/1", null)).StatusCode,
            Is.EqualTo(HttpStatusCode.NoContent));

        await _browser.Until("document.querySelector('#next-up .detail')?.textContent.includes('to pass')");
        Assert.That(await _browser.Text("#next-up .detail"), Does.Not.Contain("organiser"));
        Assert.That(await _browser.Text("tr[data-puzzle='2.1'] .status"), Is.EqualTo("current"));
        Assert.That((await _browser.Run("window.loadedAt === performance.timeOrigin")).GetBoolean(), Is.True,
            "the page must update without a reload");
    }

    [Test]
    public async Task Team_page_for_a_team_not_at_a_gate_shows_the_usual_detail()
    {
        using var team = await _factory.RegisterTeam("grinch");
        var secret = team.DefaultRequestHeaders.GetValues("X-Unique-Key").Single();

        await _browser.Open(_server + "/team");
        await _browser.Run($$"""
            localStorage.setItem('hth.teamName', 'grinch');
            localStorage.setItem('hth.uniqueKey', {{System.Text.Json.JsonSerializer.Serialize(secret)}});
            """);
        await _browser.Open(_server + "/team");
        await _browser.Until("document.querySelector('#next-up .detail')");

        Assert.That(await _browser.Text("#next-up .detail"), Is.EqualTo("16 rows · no attempt yet · 80% to pass"));
    }
}
