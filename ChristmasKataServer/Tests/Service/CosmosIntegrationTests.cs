using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using WebAPI.Database;
using WebAPI.Kata;
using WebAPI.Kata.Puzzles;
using WebAPI.Service;

namespace Tests.Service;

// Runs only on request, against a Cosmos emulator:
//   docker run -d -p 8081:8081 mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-preview
//   dotnet test --filter CosmosIntegrationTests
[Explicit("Needs a Cosmos emulator on localhost:8081")]
public class CosmosIntegrationTests
{
    // The emulator's fixed, published key. It is not a secret.
    private const string EmulatorKey =
        "C2y6yDjf5/R+ob0N8A7Cgv30VRDJIWEHLM+4QDU5DE2nQ9nDuVTqobD4b8mGGyPMbIZnqyMsEcaGQy67XIw/Jw==";

    private sealed class EmulatorClient : ICosmosDbClient, IDisposable
    {
        private readonly CosmosClient _client = new("http://localhost:8081", EmulatorKey,
            new CosmosClientOptions { ConnectionMode = ConnectionMode.Gateway, LimitToEndpoint = true });

        public EmulatorClient(string database)
        {
            Database = _client.GetDatabase(database);
            Container = Database.GetContainer("participants");
            Challenges = Database.GetContainer("challenges");
            Feed = Database.GetContainer("feed");
        }

        public Database Database { get; }

        public Container Container { get; }

        public Container Challenges { get; }

        public Container Feed { get; }

        public void Dispose() => _client.Dispose();
    }

    private static readonly Puzzle Puzzle = PuzzleCatalogue.Find("1.1")!;

    private EmulatorClient _client = null!;
    private CosmosChallengeStore _challenges = null!;
    private CosmosFeedStore _feed = null!;

    [OneTimeSetUp]
    public async Task CreateDatabase()
    {
        _client = new EmulatorClient("hth-" + Guid.NewGuid().ToString("N")[..8]);
        await new CosmosParticipantRepository(_client, TimeProvider.System).EnsureCreated();
        _challenges = new CosmosChallengeStore(_client, TimeProvider.System);
        _feed = new CosmosFeedStore(_client, TimeProvider.System, NullLogger<CosmosFeedStore>.Instance);
        await _challenges.EnsureCreated();
        await _feed.EnsureCreated();
    }

    [OneTimeTearDown]
    public async Task DeleteDatabase()
    {
        await _client.Database.DeleteAsync();
        _client.Dispose();
    }

    private Task<ChallengeRecord> Issue(string team) =>
        _challenges.Issue(team, Puzzle, new GeneratedChallenge("SIZE 16\n", new Tree(16)));

    private static Tile T(string team) => new(team, "1.1", 136, 136, 16, "RGBWK", new Banner("first-full-marks", "x"));

    private static async Task<List<FeedEvent>> Take(IAsyncEnumerable<FeedEvent> events, int count)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var taken = new List<FeedEvent>();
        await foreach (var e in events.WithCancellation(cts.Token))
        {
            taken.Add(e);
            if (taken.Count == count) break;
        }
        return taken;
    }

    [Test]
    public async Task Cleared_gate_round_trips_and_shows_in_scores()
    {
        var repository = new CosmosParticipantRepository(_client, TimeProvider.System);
        await repository.Create("gate-team");
        foreach (var puzzle in PuzzleCatalogue.InRound(1)) await repository.RecordScore("gate-team", puzzle, 136);

        Assert.That(await repository.ClearGate("gate-team", 2), Is.False);
        Assert.That(await repository.ClearGate("nobody", 1), Is.False);
        Assert.That(await repository.ClearGate("gate-team", 1), Is.True);
        var afterClear = (await repository.GetParticipantBy("gate-team"))!.ETag;
        Assert.That(await repository.ClearGate("gate-team", 1), Is.False);
        Assert.That((await repository.GetParticipantBy("gate-team"))!.ETag, Is.EqualTo(afterClear),
            "a refused clear must not rewrite the document");

        var stored = (await repository.GetParticipantBy("gate-team"))!;
        Assert.That(stored.Gates["1"].ReachedAt, Is.Not.Null);
        Assert.That(stored.Gates["1"].ClearedAt, Is.Not.Null);
        Assert.That(stored.IsUnlocked(PuzzleCatalogue.Find("2.1")!), Is.True);
        var score = (await repository.GetScores()).Single(p => p.TeamName == "gate-team");
        Assert.That(score.Gates["1"].ClearedAt, Is.Not.Null);
    }

    [Test]
    public async Task Simultaneous_gate_clears_have_one_winner()
    {
        var repository = new CosmosParticipantRepository(_client, TimeProvider.System);
        await repository.Create("race-team");
        foreach (var puzzle in PuzzleCatalogue.InRound(1)) await repository.RecordScore("race-team", puzzle, 136);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => repository.ClearGate("race-team", 1)));

        Assert.That(results.Count(cleared => cleared), Is.EqualTo(1));
    }

    [Test]
    public async Task Challenge_is_stored_with_the_documented_field_names()
    {
        var issued = await Issue("team-a");

        var raw = (await _client.Challenges.ReadItemAsync<JObject>(issued.Id, new PartitionKey("team-a"))).Resource;

        Assert.That(raw["id"]!.Value<string>(), Is.EqualTo(issued.Id));
        Assert.That(raw["teamName"]!.Value<string>(), Is.EqualTo("team-a"));
        Assert.That(raw["script"]!.Value<string>(), Is.EqualTo("SIZE 16\n"));
        Assert.That(raw["expected"]!.Value<string>(), Is.EqualTo(new string('K', 136)));
        Assert.That(raw["attempts"], Is.Empty);
    }

    [Test]
    public async Task Challenge_take_complete_and_duplicate_round_trip()
    {
        var issued = await Issue("team-b");
        var id = Guid.Parse(issued.Id);

        var (first, record) = await _challenges.Take(id, "team-b");
        await _challenges.Complete(id, "team-b", AttemptOutcome.Scored, new string('K', 136), 136);
        var (second, _) = await _challenges.Take(id, "team-b");
        var (other, _) = await _challenges.Take(id, "team-c");
        var (unknown, _) = await _challenges.Take(Guid.NewGuid(), "team-b");

        Assert.That(first, Is.EqualTo(TakeOutcome.Ok));
        Assert.That(record!.Expected, Is.EqualTo(new string('K', 136)));
        Assert.That(second, Is.EqualTo(TakeOutcome.AlreadySubmitted));
        Assert.That(other, Is.EqualTo(TakeOutcome.NotFound));
        Assert.That(unknown, Is.EqualTo(TakeOutcome.NotFound));
        var stored = (await _client.Challenges.ReadItemAsync<ChallengeRecord>(issued.Id, new PartitionKey("team-b"))).Resource;
        Assert.That(stored.Taken, Is.True);
        Assert.That(stored.Attempts.Select(a => a.Outcome), Is.EqualTo(new[] { "scored", "duplicate" }));
        Assert.That(stored.Attempts[0].Points, Is.EqualTo(100));
    }

    [Test]
    public async Task Failed_attempt_frees_the_challenge()
    {
        var issued = await Issue("team-d");
        var id = Guid.Parse(issued.Id);
        await _challenges.Take(id, "team-d");

        await _challenges.Complete(id, "team-d", AttemptOutcome.InvalidImage);

        Assert.That((await _challenges.Take(id, "team-d")).Outcome, Is.EqualTo(TakeOutcome.Ok));
    }

    [Test]
    public async Task Simultaneous_takes_score_once()
    {
        var issued = await Issue("team-e");
        var id = Guid.Parse(issued.Id);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => _challenges.Take(id, "team-e")));

        Assert.That(outcomes.Count(o => o.Outcome == TakeOutcome.Ok), Is.EqualTo(1));
        Assert.That(outcomes.Count(o => o.Outcome == TakeOutcome.AlreadySubmitted), Is.EqualTo(11));
    }

    [Test]
    public async Task Audit_queries_from_the_README_run()
    {
        var issued = await Issue("team-f");
        await _challenges.Take(Guid.Parse(issued.Id), "team-f");
        await _challenges.Complete(Guid.Parse(issued.Id), "team-f", AttemptOutcome.Scored, new string('K', 136), 100);
        var queries = new[]
        {
            "SELECT c.teamName, c.puzzle, c.issuedAt, a.at, a.secondsAfterIssue, a.outcome, a.correct, a.bulbCount, a.points FROM c JOIN a IN c.attempts",
            "SELECT c.teamName, c.puzzle, a.at, a.outcome, a.correct, a.bulbCount FROM c JOIN a IN c.attempts WHERE a.outcome != \"scored\" OR a.correct < a.bulbCount",
            "SELECT c.teamName, c.puzzle, c.issuedAt FROM c WHERE ARRAY_LENGTH(c.attempts) = 0",
            "SELECT c.issuedAt, c.script, c.expected, c.attempts FROM c WHERE c.teamName = \"team-f\" AND c.puzzle = \"1.1\"",
            "SELECT c.id, c.teamName, c.puzzle FROM c WHERE c.taken AND NOT EXISTS (SELECT VALUE a FROM a IN c.attempts WHERE a.outcome = \"scored\")",
        };

        var counts = new List<int>();
        foreach (var query in queries)
        {
            var rows = 0;
            using var iterator = _client.Challenges.GetItemQueryIterator<JObject>(query);
            while (iterator.HasMoreResults) rows += (await iterator.ReadNextAsync()).Count;
            counts.Add(rows);
        }

        Assert.That(counts[0], Is.GreaterThanOrEqualTo(1));
        Assert.That(counts[1], Is.GreaterThanOrEqualTo(1));
        Assert.That(counts[3], Is.EqualTo(1));
    }

    [Test]
    public async Task Claim_has_one_winner()
    {
        var id = "first-puzzle-" + Guid.NewGuid().ToString("N");

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => _feed.Claim(id)));

        Assert.That(results.Count(won => won), Is.EqualTo(1));
        Assert.That(await _feed.Claim(id), Is.False);
    }

    [Test]
    public async Task Unclaim_lets_the_id_be_claimed_again()
    {
        var id = "first-puzzle-" + Guid.NewGuid().ToString("N");
        await _feed.Claim(id);

        await _feed.Unclaim(id);
        await _feed.Unclaim("never-claimed-" + Guid.NewGuid().ToString("N"));

        Assert.That(await _feed.Claim(id), Is.True);
    }

    [Test]
    public async Task Tile_without_a_banner_round_trips_and_is_stored_in_camel_case()
    {
        var tile = new Tile("plain-" + Guid.NewGuid().ToString("N")[..6], "1.1", 5, 136, 16, "RGBWK", null) { Id = "abc" };
        await _feed.Append(new TileAdded(tile));

        var latest = await _feed.LatestTiles(1);
        using var iterator = _client.Feed.GetItemQueryIterator<JObject>(
            new QueryDefinition("SELECT * FROM c WHERE c.teamName = @team").WithParameter("@team", tile.TeamName));
        var raw = (await iterator.ReadNextAsync()).Single();

        Assert.That(latest.Single(), Is.EqualTo(tile));
        Assert.That(((JObject)raw["tile"]!).Properties().Select(p => p.Name),
            Is.EquivalentTo(new[] { "teamName", "puzzle", "correct", "bulbCount", "size", "states", "banner", "id" }));
    }

    [Test]
    public async Task Listener_skips_a_document_it_cannot_read()
    {
        using var stop = new CancellationTokenSource();
        var events = Take(_feed.Listen(stop.Token), 1);
        await Task.Delay(TimeSpan.FromSeconds(3));

        await _client.Feed.CreateItemAsync(
            JObject.Parse("{\"id\":\"" + Guid.NewGuid() + "\",\"pk\":\"event\",\"kind\":\"tile\",\"tile\":\"not a tile\"}"),
            new PartitionKey("event"));
        await _feed.Append(new ShowAdded("after-bad", true));

        Assert.That(await events, Is.EqualTo(new FeedEvent[] { new ShowAdded("after-bad", true) }));
        stop.Cancel();
    }

    [Test]
    public async Task Latest_tiles_are_newest_first_and_round_trip()
    {
        for (var i = 0; i < 10; i++)
        {
            await _feed.Append(new TileAdded(T($"latest-{i}")));
            await Task.Delay(5);
        }
        await _feed.Append(new ShowAdded("latest-9", true));

        var latest = await _feed.LatestTiles(8);

        Assert.That(latest.Select(t => t.TeamName), Is.EqualTo(Enumerable.Range(2, 8).Reverse().Select(i => $"latest-{i}")));
        Assert.That(latest[0], Is.EqualTo(T("latest-9")));
    }

    [Test]
    public async Task Every_listener_receives_events_written_after_it_started_and_no_claims()
    {
        using var stop = new CancellationTokenSource();
        var one = Take(_feed.Listen(stop.Token), 3);
        var two = Take(_feed.Listen(stop.Token), 3);
        await Task.Delay(TimeSpan.FromSeconds(3));

        await _feed.Claim("first-round-" + Guid.NewGuid().ToString("N"));
        await _feed.Append(new TileAdded(T("live")));
        await _feed.Append(new ShowAdded("live", true));
        await _feed.Append(new TeamsChanged());

        var expected = new FeedEvent[] { new TileAdded(T("live")), new ShowAdded("live", true), new TeamsChanged() };
        Assert.That(await one, Is.EqualTo(expected));
        Assert.That(await two, Is.EqualTo(expected));
        stop.Cancel();
    }
}
