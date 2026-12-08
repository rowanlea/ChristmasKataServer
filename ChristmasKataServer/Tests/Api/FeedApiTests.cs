using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Tests.Api;

public class FeedApiTests
{
    private KataApiFactory _factory = null!;
    private HttpClient _team = null!;

    [SetUp]
    public async Task SetUp()
    {
        _factory = new KataApiFactory();
        _team = await _factory.RegisterTeam("team-07");
    }

    [TearDown]
    public void TearDown()
    {
        _team.Dispose();
        _factory.Dispose();
    }

    private static string Line() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "render", "tree-16-cycle.txt")).TrimEnd();

    private async Task SubmitPerfect()
    {
        _factory.Generator.Override = new FixedAnswerGenerator(Line(), 16);
        var issued = await _team.PostAsync("/puzzles/1.1/challenges", null);
        var id = JsonDocument.Parse(await issued.Content.ReadAsStringAsync()).RootElement.GetProperty("challengeId").GetString();
        var content = new ByteArrayContent(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "render", "tree-16-cycle.png")));
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        var response = await _team.PostAsync($"/challenges/{id}/submission", content);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task Feed_matches_the_contract_shape()
    {
        await SubmitPerfect();

        var feed = JsonDocument.Parse(await _factory.CreateClient().GetStringAsync("/feed")).RootElement;

        Assert.That(feed.TryGetProperty("frozen", out _), Is.False);
        var tile = feed.GetProperty("tiles")[0];
        Assert.That(tile.GetProperty("teamName").GetString(), Is.EqualTo("team-07"));
        Assert.That(tile.GetProperty("puzzle").GetString(), Is.EqualTo("1.1"));
        Assert.That(tile.GetProperty("correct").GetInt32(), Is.EqualTo(136));
        Assert.That(tile.GetProperty("bulbCount").GetInt32(), Is.EqualTo(136));
        Assert.That(tile.GetProperty("size").GetInt32(), Is.EqualTo(16));
        Assert.That(tile.GetProperty("states").GetString(), Is.EqualTo(Line()));
        Assert.That(tile.GetProperty("banner").GetProperty("kind").GetString(), Is.EqualTo("first-full-marks"));
    }

    [Test]
    public async Task Events_stream_a_tile_after_a_submission()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/feed/events", HttpCompletionOption.ResponseHeadersRead);
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("text/event-stream"));
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);

        await SubmitPerfect();

        var events = await ReadEvents(reader, "tile");
        Assert.That(JsonDocument.Parse(events["tile"]).RootElement.GetProperty("teamName").GetString(), Is.EqualTo("team-07"));
    }

    [Test]
    public async Task Live_tile_and_fetched_tile_carry_the_same_id_so_the_page_can_tell_them_apart()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/feed/events", HttpCompletionOption.ResponseHeadersRead);
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);

        await SubmitPerfect();

        var live = JsonDocument.Parse((await ReadEvents(reader, "tile"))["tile"]).RootElement.GetProperty("id").GetString();
        var fetched = JsonDocument.Parse(await client.GetStringAsync("/feed")).RootElement
            .GetProperty("tiles")[0].GetProperty("id").GetString();
        Assert.That(live, Is.Not.Null.And.Not.Empty);
        Assert.That(fetched, Is.EqualTo(live));
    }

    [Test]
    public async Task Events_from_another_instance_refresh_this_instances_leaderboard()
    {
        using var client = _factory.CreateClient();
        var before = JsonDocument.Parse(await client.GetStringAsync("/leaderboard")).RootElement;
        Assert.That(before.GetProperty("teams").GetArrayLength(), Is.EqualTo(1));
        var services = _factory.Services;
        await services.GetRequiredService<WebAPI.Service.IParticipantRepository>().Create("elsewhere");

        await services.GetRequiredService<WebAPI.Service.IFeedStore>().Append(new WebAPI.Service.TeamsChanged());

        var teams = 0;
        for (var i = 0; i < 100 && teams != 2; i++)
        {
            await Task.Delay(20);
            teams = JsonDocument.Parse(await client.GetStringAsync("/leaderboard")).RootElement
                .GetProperty("teams").GetArrayLength();
        }
        Assert.That(teams, Is.EqualTo(2));
    }

    [Test]
    public async Task Leaderboard_event_carries_teams_and_ladder_and_no_ladder_event_is_sent()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/feed/events", HttpCompletionOption.ResponseHeadersRead);
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);

        await SubmitPerfect();

        var names = await ReadEventNames(reader, until: "leaderboard");
        var board = JsonDocument.Parse(names["leaderboard"]).RootElement;
        Assert.That(board.GetProperty("teams")[0].GetProperty("rank").GetInt32(), Is.EqualTo(1));
        Assert.That(board.GetProperty("teams")[0].GetProperty("total").GetInt32(), Is.EqualTo(100));
        var onTwo = board.GetProperty("ladder").EnumerateArray().Single(r => r.GetProperty("level").GetString() == "1.2");
        Assert.That(onTwo.GetProperty("teams")[0].GetProperty("teamName").GetString(), Is.EqualTo("team-07"));
        var after = await ReadEventNames(reader, until: null, quiet: TimeSpan.FromMilliseconds(500));
        Assert.That(names.Keys.Concat(after.Keys), Has.No.Member("ladder"));
    }

    [Test]
    public async Task Leaderboard_is_read_once_per_change_however_many_subscribers()
    {
        var clients = Enumerable.Range(0, 3).Select(_ => _factory.CreateClient()).ToList();
        var responses = await Task.WhenAll(clients.Select(c =>
            c.GetAsync("/feed/events", HttpCompletionOption.ResponseHeadersRead)));
        var readers = new List<StreamReader>();
        foreach (var r in responses) readers.Add(new StreamReader(await r.Content.ReadAsStreamAsync()));
        var empty = JsonDocument.Parse(await clients[0].GetStringAsync("/leaderboard")).RootElement;
        Assert.That(empty.GetProperty("teams")[0].GetProperty("total").GetInt32(), Is.EqualTo(0));
        var before = _factory.Spy.AllTeamReads;

        await SubmitPerfect();
        foreach (var reader in readers)
        {
            var events = await ReadEvents(reader, "leaderboard");
            Assert.That(JsonDocument.Parse(events["leaderboard"]).RootElement.GetProperty("teams")[0].GetProperty("total").GetInt32(),
                Is.EqualTo(100));
        }
        var board = JsonDocument.Parse(await clients[0].GetStringAsync("/leaderboard")).RootElement;

        Assert.That(board.GetProperty("teams")[0].GetProperty("total").GetInt32(), Is.EqualTo(100));
        Assert.That(_factory.Spy.AllTeamReads - before, Is.EqualTo(1));
        foreach (var reader in readers) reader.Dispose();
        foreach (var r in responses) r.Dispose();
        foreach (var c in clients) c.Dispose();
    }

    internal static async Task<Dictionary<string, string>> ReadEvents(StreamReader reader, params string[] wanted)
    {
        var found = new Dictionary<string, string>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        string? name = null;
        while (!wanted.All(found.ContainsKey))
        {
            var line = await reader.ReadLineAsync(timeout.Token) ?? throw new EndOfStreamException();
            if (line.StartsWith("event: ")) name = line["event: ".Length..];
            else if (line.StartsWith("data: ") && name is not null) found[name] = line["data: ".Length..];
        }
        return found;
    }

    private static async Task<Dictionary<string, string>> ReadEventNames(
        StreamReader reader, string? until, TimeSpan? quiet = null)
    {
        var found = new Dictionary<string, string>();
        using var timeout = new CancellationTokenSource(quiet ?? TimeSpan.FromSeconds(2));
        string? name = null;
        try
        {
            while (until is null || !found.ContainsKey(until))
            {
                var line = await reader.ReadLineAsync(timeout.Token) ?? throw new EndOfStreamException();
                if (line.StartsWith("event: ")) name = line["event: ".Length..];
                else if (line.StartsWith("data: ") && name is not null) found[name] = line["data: ".Length..];
            }
        }
        catch (OperationCanceledException) when (quiet is not null)
        {
        }
        return found;
    }
}
