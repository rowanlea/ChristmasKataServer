using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using WebAPI.Kata.Puzzles;
using WebAPI.Service;

namespace Tests.Api;

public class AdminApiTests
{
    private KataApiFactory _factory = null!;
    private HttpClient _admin = null!;

    [SetUp]
    public void SetUp()
    {
        _factory = new KataApiFactory();
        _admin = _factory.Admin();
    }

    [TearDown]
    public void TearDown()
    {
        _admin.Dispose();
        _factory.Dispose();
    }

    private IParticipantRepository Repository => _factory.Services.GetRequiredService<IParticipantRepository>();

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private async Task<JsonElement> Teams()
    {
        var response = await _admin.GetAsync("/admin/teams");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return await Json(response);
    }

    private async Task<HttpClient> TeamPastRoundOne(string name)
    {
        var client = await _factory.RegisterTeam(name);
        foreach (var puzzle in PuzzleCatalogue.InRound(1)) await Repository.RecordScore(name, puzzle, 136);
        return client;
    }

    private Task<HttpResponseMessage> Clear(string team, string round) =>
        _admin.PostAsync($"/admin/teams/{team}/gates/{round}", null);

    private static string[] Names(JsonElement list) =>
        list.EnumerateArray().Select(e => e.GetProperty("teamName").GetString()!).ToArray();

    [TestCase(null)]
    [TestCase("")]
    [TestCase("wrong")]
    [TestCase(KataApiFactory.TestAdminKey + "x")]
    [TestCase("test-admin-key-3f9c1e7")]
    public async Task Without_the_right_key_admin_is_401_and_tells_nothing(string? key)
    {
        using var team = await TeamPastRoundOne("secret-squirrels");
        using var client = _factory.Admin(key);

        var list = await client.GetAsync("/admin/teams");
        var clear = await client.PostAsync("/admin/teams/secret-squirrels/gates/1", null);

        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await list.Content.ReadAsStringAsync(), Does.Not.Contain("secret-squirrels"));
        Assert.That(clear.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await Repository.GetParticipantBy("secret-squirrels"))!.WaitingAtGate, Is.EqualTo(1));
    }

    [Test]
    public async Task Team_credentials_do_not_open_admin()
    {
        using var team = await TeamPastRoundOne("a");

        Assert.That((await team.GetAsync("/admin/teams")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await team.PostAsync("/admin/teams/a/gates/1", null)).StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await Repository.GetParticipantBy("a"))!.WaitingAtGate, Is.EqualTo(1));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase(KataApiFactory.TestAdminKey)]
    public async Task Admin_is_404_when_no_key_is_configured(string? key)
    {
        using var factory = new KataApiFactory { AdminKey = null };
        using var team = await factory.RegisterTeam("a");
        using var client = factory.Admin(key);

        Assert.That((await client.GetAsync("/admin/teams")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await client.PostAsync("/admin/teams/a/gates/1", null)).StatusCode,
            Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Admin_is_404_when_the_configured_key_is_empty()
    {
        using var factory = new KataApiFactory { AdminKey = "" };
        using var client = factory.Admin("");

        Assert.That((await client.GetAsync("/admin/teams")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Teams_lists_who_is_waiting_oldest_first()
    {
        using var b = await TeamPastRoundOne("b");
        var bReached = _factory.Time.GetUtcNow();
        _factory.Time.Advance(TimeSpan.FromMinutes(2));
        using var a = await TeamPastRoundOne("a");

        var waiting = (await Teams()).GetProperty("waiting");

        Assert.That(Names(waiting), Is.EqualTo(new[] { "b", "a" }));
        Assert.That(waiting[0].GetProperty("round").GetInt32(), Is.EqualTo(1));
        Assert.That(waiting[0].GetProperty("next").GetString(), Is.EqualTo("2.1"));
        Assert.That(waiting[0].GetProperty("waitingSince").GetDateTimeOffset(), Is.EqualTo(bReached));
    }

    [Test]
    public async Task Teams_lists_every_team_with_current_puzzle_and_cleared_rounds()
    {
        using var fresh = await _factory.RegisterTeam("fresh");
        using var past = await TeamPastRoundOne("past");
        await Clear("past", "1");

        var body = await Teams();
        var teams = body.GetProperty("teams");

        Assert.That(Names(teams), Is.EqualTo(new[] { "fresh", "past" }));
        Assert.That(teams[0].GetProperty("current").GetString(), Is.EqualTo("1.1"));
        Assert.That(teams[0].GetProperty("clearedRounds").GetArrayLength(), Is.Zero);
        Assert.That(teams[1].GetProperty("current").GetString(), Is.EqualTo("2.1"));
        Assert.That(teams[1].GetProperty("clearedRounds").EnumerateArray().Select(r => r.GetInt32()),
            Is.EqualTo(new[] { 1 }));
        Assert.That(body.GetProperty("waiting").GetArrayLength(), Is.Zero);
        Assert.That(body.GetRawText(), Does.Not.Contain("ecret"));
    }

    [Test]
    public async Task Clear_unlocks_the_next_round()
    {
        using var team = await TeamPastRoundOne("a");
        _factory.Time.Advance(TimeSpan.FromMinutes(3));

        var response = await Clear("a", "1");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That((await team.PostAsync("/puzzles/2.1/challenges", null)).StatusCode,
            Is.EqualTo(HttpStatusCode.Created));
        Assert.That((await Repository.GetParticipantBy("a"))!.Gates["1"].ClearedAt,
            Is.EqualTo(_factory.Time.GetUtcNow()));
    }

    [Test]
    public async Task Clear_twice_is_409_the_second_time_and_changes_nothing()
    {
        using var team = await TeamPastRoundOne("a");
        await Clear("a", "1");
        var first = (await Repository.GetParticipantBy("a"))!.Gates["1"];
        _factory.Time.Advance(TimeSpan.FromMinutes(1));

        var second = await Clear("a", "1");

        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That((await Json(second)).GetProperty("error").GetString(),
            Is.EqualTo("team is not waiting at this gate"));
        Assert.That((await Repository.GetParticipantBy("a"))!.Gates["1"], Is.EqualTo(first));
    }

    [TestCase("2")]
    [TestCase("7")]
    [TestCase("0")]
    [TestCase("-1")]
    [TestCase("99")]
    public async Task Clear_for_a_round_the_team_is_not_waiting_at_is_409(string round)
    {
        using var team = await TeamPastRoundOne("a");

        var response = await Clear("a", round);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That((await Repository.GetParticipantBy("a"))!.WaitingAtGate, Is.EqualTo(1));
    }

    [Test]
    public async Task Clear_for_a_team_that_has_not_reached_the_gate_is_409()
    {
        using var team = await _factory.RegisterTeam("a");

        var response = await Clear("a", "1");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That((await team.PostAsync("/puzzles/1.2/challenges", null)).StatusCode,
            Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [TestCase("nobody")]
    [TestCase("bad name")]
    [TestCase("a%2Fb")]
    public async Task Clear_for_an_unknown_team_is_404(string team)
    {
        var response = await Clear(team, "1");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [TestCase("x")]
    [TestCase("1.5")]
    [TestCase("")]
    public async Task Clear_with_a_round_that_is_not_a_number_is_404(string round)
    {
        using var team = await TeamPastRoundOne("a");

        var response = await Clear("a", round);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await Repository.GetParticipantBy("a"))!.WaitingAtGate, Is.EqualTo(1));
    }

    [Test]
    public async Task Clear_publishes_a_feed_event_and_a_refused_clear_does_not()
    {
        using var team = await TeamPastRoundOne("a");
        var before = _factory.FeedStore.Appended.OfType<TeamsChanged>().Count();

        await Clear("a", "1");
        await Clear("a", "1");

        Assert.That(_factory.FeedStore.Appended.OfType<TeamsChanged>().Count(), Is.EqualTo(before + 1));
    }

    [Test]
    public async Task Simultaneous_clears_answer_204_once_and_409_for_the_rest()
    {
        using var team = await TeamPastRoundOne("a");

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Clear("a", "1")));

        Assert.That(responses.Count(r => r.StatusCode == HttpStatusCode.NoContent), Is.EqualTo(1));
        Assert.That(responses.Count(r => r.StatusCode == HttpStatusCode.Conflict), Is.EqualTo(7));
        Assert.That(_factory.FeedStore.Appended.OfType<TeamsChanged>().Count(), Is.EqualTo(2));
    }

    [TestCase("a")]
    [TestCase("fifteen-chars-xx")]
    [TestCase("                    ")]
    public async Task Admin_is_off_when_the_configured_key_is_too_short_to_be_safe(string key)
    {
        Assume.That(key.Trim(), Has.Length.LessThan(20));
        using var factory = new KataApiFactory { AdminKey = key };
        using var client = factory.Admin(key);

        Assert.That((await client.GetAsync("/admin/teams")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await client.GetAsync("/admin")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task A_key_of_the_shortest_safe_length_opens_admin()
    {
        var key = new string('k', 20);
        using var factory = new KataApiFactory { AdminKey = key };
        using var client = factory.Admin(key);

        Assert.That((await client.GetAsync("/admin/teams")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task Spaces_around_the_configured_key_do_not_lock_organisers_out()
    {
        using var factory = new KataApiFactory { AdminKey = "  " + KataApiFactory.TestAdminKey + " " };
        using var client = factory.Admin();

        Assert.That((await client.GetAsync("/admin/teams")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task Clear_does_not_wait_for_a_slow_feed()
    {
        using var team = await TeamPastRoundOne("a");
        _factory.FeedStore.AppendDelay = TimeSpan.FromSeconds(30);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var response = await Clear("a", "1");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(12)));
        Assert.That((await Repository.GetParticipantBy("a"))!.WaitingAtGate, Is.Null);
    }
}
