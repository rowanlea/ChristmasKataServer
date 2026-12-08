using Microsoft.Extensions.Logging.Abstractions;
using WebAPI.Kata.Puzzles;
using WebAPI.Service;

namespace Tests.Service;

public class FeedTests
{
    private InMemoryFeedStore _store = null!;
    private ParticipantRepository _repository = null!;
    private CancellationTokenSource _stop = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new InMemoryFeedStore();
        _repository = new ParticipantRepository();
        _stop = new CancellationTokenSource();
    }

    [TearDown]
    public void TearDown()
    {
        _stop.Cancel();
        _stop.Dispose();
    }

    // A feed on the shared store, with what the store yields delivered to it as FeedPump does.
    private Feed NewFeed()
    {
        var feed = new Feed(_store, NullLogger<Feed>.Instance);
        var events = _store.Listen(_stop.Token);
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var e in events) feed.Deliver(e);
            }
            catch (OperationCanceledException)
            {
            }
        });
        return feed;
    }

    private static Puzzle P(string id) => PuzzleCatalogue.Find(id)!;

    private static int Full(string id) => P(id).Size * (P(id).Size + 1) / 2;

    private async Task<Tile> Score(Feed feed, string team, string id, int correct)
    {
        await _repository.Create(team);
        var (participant, _) = await _repository.RecordScore(team, P(id), correct);
        return await feed.Publish(participant, P(id), correct, "R");
    }

    private Task<Tile> Solve(Feed feed, string team, string id) => Score(feed, team, id, Full(id));

    private static List<string> Round1() => PuzzleCatalogue.InRound(1).Select(p => p.Id).ToList();

    [Test]
    public async Task First_full_marks_gets_banner_second_does_not()
    {
        var feed = NewFeed();

        var first = await Solve(feed, "alpha", "1.1");
        var second = await Solve(feed, "beta", "1.1");

        Assert.That(first.Banner, Is.EqualTo(new Banner("first-full-marks", "alpha first to solve 1.1 Paint by Numbers")));
        Assert.That(second.Banner, Is.Null);
    }

    [Test]
    public async Task Two_feeds_on_one_store_announce_a_first_once()
    {
        var one = NewFeed();
        var two = NewFeed();

        var tiles = await Task.WhenAll(Solve(one, "alpha", "1.1"), Solve(two, "beta", "1.1"));

        Assert.That(tiles.Count(t => t.Banner is not null), Is.EqualTo(1));
    }

    [Test]
    public async Task Partial_marks_get_no_banner()
    {
        var tile = await Score(NewFeed(), "alpha", "1.1", Full("1.1") - 1);

        Assert.That(tile.Banner, Is.Null);
    }

    [Test]
    public async Task Secret_santa_every_solve_gets_banner()
    {
        var feed = NewFeed();

        var first = await Solve(feed, "alpha", "7.1");
        var second = await Solve(feed, "beta", "7.1");

        Assert.That(first.Banner, Is.EqualTo(new Banner("secret-santa", "alpha found Santa!")));
        Assert.That(second.Banner, Is.EqualTo(new Banner("secret-santa", "beta found Santa!")));
    }

    [Test]
    public async Task Round_finish_banner_once()
    {
        var feed = NewFeed();
        var ids = Round1();
        foreach (var id in ids[..^1]) await Solve(feed, "beta", id);
        await Solve(feed, "alpha", ids[^1]);

        Tile alphaFinish = null!;
        foreach (var id in ids[..^1]) alphaFinish = await Solve(feed, "alpha", id);
        var betaFinish = await Solve(feed, "beta", ids[^1]);

        Assert.That(alphaFinish.Banner, Is.EqualTo(new Banner("first-round-finish", "alpha first to finish round 1")));
        Assert.That(betaFinish.Banner, Is.Null);
    }

    [Test]
    public async Task Round_finish_beats_puzzle_first_on_same_tile()
    {
        var feed = NewFeed();
        var ids = Round1();
        foreach (var id in ids[..^1]) await Solve(feed, "alpha", id);

        var finish = await Solve(feed, "alpha", ids[^1]);
        var later = await Solve(feed, "beta", ids[^1]);

        Assert.That(finish.Banner, Is.EqualTo(new Banner("first-round-finish", "alpha first to finish round 1")));
        Assert.That(later.Banner, Is.Null);
    }

    [Test]
    public async Task Feed_keeps_latest_eight_newest_first()
    {
        var feed = NewFeed();

        for (var i = 0; i < 10; i++) await Score(feed, $"team-{i}", "1.1", 1);

        Assert.That((await feed.Latest()).Select(t => t.TeamName),
            Is.EqualTo(Enumerable.Range(2, 8).Reverse().Select(i => $"team-{i}")));
    }

    [Test]
    public async Task Latest_tiles_are_read_from_the_store()
    {
        await Score(NewFeed(), "alpha", "1.1", 1);

        var restarted = NewFeed();

        Assert.That((await restarted.Latest()).Select(t => t.TeamName), Is.EqualTo(new[] { "alpha" }));
    }

    [Test]
    public async Task Seeded_firsts_survive_restart()
    {
        await _repository.Create("veteran");
        await _repository.RecordScore("veteran", P("1.1"), Full("1.1"));
        var feed = NewFeed();

        await feed.InitialiseAsync(_repository);

        Assert.That((await Solve(feed, "newcomer", "1.1")).Banner, Is.Null);
    }

    [Test]
    public async Task Seeded_round_finish_survives_restart()
    {
        await _repository.Create("veteran");
        var ids = Round1();
        foreach (var id in ids) await _repository.RecordScore("veteran", P(id), Full(id));
        var feed = NewFeed();
        await feed.InitialiseAsync(_repository);

        // Puzzle firsts are seeded too, so only the round banner could appear; it must not.
        var tiles = new List<Tile>();
        foreach (var id in ids) tiles.Add(await Solve(feed, "newcomer", id));

        Assert.That(tiles.Select(t => t.Banner), Is.All.Null);
    }

    [Test]
    public async Task Tile_always_carries_correct_and_banner()
    {
        var tile = await Solve(NewFeed(), "alpha", "1.1");

        Assert.That(tile.Correct, Is.EqualTo(Full("1.1")));
        Assert.That(tile.Banner, Is.Not.Null);
    }

    [Test]
    public async Task Every_score_broadcasts_LeaderboardChanged()
    {
        var feed = NewFeed();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var reader = feed.Subscribe(cts.Token);

        await Score(feed, "alpha", "1.1", 5);
        await Score(feed, "beta", "1.1", 6);

        var events = new[]
        {
            await reader.ReadAsync(cts.Token), await reader.ReadAsync(cts.Token),
            await reader.ReadAsync(cts.Token), await reader.ReadAsync(cts.Token),
        };
        Assert.That(events.OfType<LeaderboardChanged>().Count(), Is.EqualTo(2));
    }

    [Test]
    public async Task Subscriber_receives_tile_and_show()
    {
        var feed = NewFeed();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var reader = feed.Subscribe(cts.Token);

        var tile = await Score(feed, "alpha", "1.1", 5);
        await feed.PublishShow("alpha", true);

        Assert.That(await reader.ReadAsync(cts.Token), Is.EqualTo(new TileAdded(tile)));
        Assert.That(await reader.ReadAsync(cts.Token), Is.EqualTo(new LeaderboardChanged()));
        Assert.That(await reader.ReadAsync(cts.Token), Is.EqualTo(new ShowAdded("alpha", true)));
    }

    [Test]
    public async Task Subscribers_of_every_feed_on_the_store_receive_a_tile()
    {
        var one = NewFeed();
        var two = NewFeed();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var reader = two.Subscribe(cts.Token);

        var tile = await Score(one, "alpha", "1.1", 5);

        Assert.That(await reader.ReadAsync(cts.Token), Is.EqualTo(new TileAdded(tile)));
    }

    [Test]
    public async Task Teams_changed_tells_subscribers_the_leaderboard_changed()
    {
        var feed = NewFeed();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var reader = feed.Subscribe(cts.Token);

        await feed.PublishTeamsChanged();

        Assert.That(await reader.ReadAsync(cts.Token), Is.EqualTo(new LeaderboardChanged()));
    }

    [Test]
    public async Task A_first_is_not_spent_when_its_tile_cannot_be_written()
    {
        var store = new LossyFeedStore(_store) { FailAppends = 1 };
        var feed = new Feed(store, NullLogger<Feed>.Instance);

        await Solve(feed, "alpha", "1.1");
        var second = await Solve(feed, "beta", "1.1");

        Assert.That(second.Banner, Is.EqualTo(new Banner("first-full-marks", "beta first to solve 1.1 Paint by Numbers")));
    }

    [Test]
    public async Task A_first_is_not_spent_when_the_round_claim_fails()
    {
        var store = new LossyFeedStore(_store) { FailClaimsContaining = "first-round" };
        var feed = new Feed(store, NullLogger<Feed>.Instance);
        var ids = Round1();
        foreach (var id in ids[..^1]) await Score(feed, "alpha", id, Full(id));

        await Solve(feed, "alpha", ids[^1]);
        store.FailClaimsContaining = null;

        Assert.That(await _store.Claim($"first-puzzle-{ids[^1]}"), Is.True);
    }

    [Test]
    public async Task Publish_returns_the_tile_when_the_store_fails()
    {
        var feed = new Feed(new BrokenFeedStore(), NullLogger<Feed>.Instance);
        await _repository.Create("alpha");
        var (participant, _) = await _repository.RecordScore("alpha", P("1.1"), Full("1.1"));

        var tile = await feed.Publish(participant, P("1.1"), Full("1.1"), "R");

        Assert.That(tile.Correct, Is.EqualTo(Full("1.1")));
        await feed.PublishShow("alpha", true);
        await feed.PublishTeamsChanged();
    }

    [Test]
    public async Task Latest_is_empty_when_the_store_fails()
    {
        var feed = new Feed(new BrokenFeedStore(), NullLogger<Feed>.Instance);

        Assert.That(await feed.Latest(), Is.Empty);
    }

    [Test]
    public async Task Every_tile_carries_its_own_id()
    {
        var feed = NewFeed();

        var one = await Score(feed, "alpha", "1.1", 5);
        var two = await Score(feed, "alpha", "1.1", 5);

        Assert.That(one.Id, Is.Not.Null.And.Not.Empty);
        Assert.That(two.Id, Is.Not.EqualTo(one.Id));
        Assert.That((await feed.Latest()).Select(t => t.Id), Is.EqualTo(new[] { two.Id, one.Id }));
    }

    [Test]
    public async Task Slow_subscriber_drops_oldest_and_cancel_completes()
    {
        var feed = new Feed(_store, NullLogger<Feed>.Instance);
        using var cts = new CancellationTokenSource();
        var reader = feed.Subscribe(cts.Token);
        for (var i = 0; i < 200; i++) feed.Deliver(new ShowAdded($"t{i}", false));

        var first = (ShowAdded)await reader.ReadAsync();
        cts.Cancel();

        Assert.That(first.TeamName, Is.Not.EqualTo("t0"));
        while (reader.TryRead(out _)) { }
        await reader.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class LossyFeedStore(IFeedStore inner) : IFeedStore
    {
        public int FailAppends { get; set; }

        public string? FailClaimsContaining { get; set; }

        public Task Append(FeedEvent feedEvent) =>
            FailAppends-- > 0 ? Task.FromException(new InvalidOperationException("lost")) : inner.Append(feedEvent);

        public Task<bool> Claim(string id) =>
            FailClaimsContaining is { } part && id.Contains(part)
                ? Task.FromException<bool>(new InvalidOperationException("lost"))
                : inner.Claim(id);

        public Task Unclaim(string id) => inner.Unclaim(id);

        public Task<IReadOnlyList<Tile>> LatestTiles(int count) => inner.LatestTiles(count);

        public IAsyncEnumerable<FeedEvent> Listen(CancellationToken cancellationToken) => inner.Listen(cancellationToken);
    }

    private sealed class BrokenFeedStore : IFeedStore
    {
        public Task Unclaim(string id) => Task.FromException(new InvalidOperationException("down"));

        public Task Append(FeedEvent feedEvent) => Task.FromException(new InvalidOperationException("down"));

        public Task<bool> Claim(string id) => Task.FromException<bool>(new InvalidOperationException("down"));

        public Task<IReadOnlyList<Tile>> LatestTiles(int count) =>
            Task.FromException<IReadOnlyList<Tile>>(new InvalidOperationException("down"));

        public IAsyncEnumerable<FeedEvent> Listen(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("down");
    }
}
