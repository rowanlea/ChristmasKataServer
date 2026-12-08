using WebAPI.Service;

namespace Tests.Service;

public class InMemoryFeedStoreTests
{
    private static Tile T(string team) => new(team, "1.1", 1, 136, 16, "R", null);

    private static async Task<List<FeedEvent>> Take(IAsyncEnumerable<FeedEvent> events, int count)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var taken = new List<FeedEvent>();
        await foreach (var e in events.WithCancellation(cts.Token))
        {
            taken.Add(e);
            if (taken.Count == count) break;
        }
        return taken;
    }

    [Test]
    public async Task Claim_is_true_once_per_id()
    {
        var store = new InMemoryFeedStore();

        Assert.That(await store.Claim("first-puzzle-1.1"), Is.True);
        Assert.That(await store.Claim("first-puzzle-1.1"), Is.False);
        Assert.That(await store.Claim("first-puzzle-1.2"), Is.True);
    }

    [Test]
    public async Task Unclaim_lets_the_id_be_claimed_again()
    {
        var store = new InMemoryFeedStore();
        await store.Claim("first-puzzle-1.1");

        await store.Unclaim("first-puzzle-1.1");
        await store.Unclaim("never-claimed");

        Assert.That(await store.Claim("first-puzzle-1.1"), Is.True);
    }

    [Test]
    public async Task Concurrent_claims_have_one_winner()
    {
        var store = new InMemoryFeedStore();

        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() => store.Claim("first-round-1"))));

        Assert.That(results.Count(won => won), Is.EqualTo(1));
    }

    [Test]
    public async Task LatestTiles_returns_newest_first_and_only_tiles()
    {
        var store = new InMemoryFeedStore();
        for (var i = 0; i < 10; i++) await store.Append(new TileAdded(T($"team-{i}")));
        await store.Append(new ShowAdded("team-9", true));
        await store.Append(new TeamsChanged());

        var latest = await store.LatestTiles(8);

        Assert.That(latest.Select(t => t.TeamName), Is.EqualTo(Enumerable.Range(2, 8).Reverse().Select(i => $"team-{i}")));
    }

    [Test]
    public async Task Listen_yields_events_appended_after_the_call_even_before_enumeration()
    {
        var store = new InMemoryFeedStore();
        await store.Append(new ShowAdded("before", false));
        var events = store.Listen(CancellationToken.None);

        await store.Append(new TileAdded(T("alpha")));
        await store.Append(new ShowAdded("alpha", true));

        Assert.That(await Take(events, 2), Is.EqualTo(new FeedEvent[] { new TileAdded(T("alpha")), new ShowAdded("alpha", true) }));
    }

    [Test]
    public async Task Every_listener_gets_every_event()
    {
        var store = new InMemoryFeedStore();
        var one = store.Listen(CancellationToken.None);
        var two = store.Listen(CancellationToken.None);

        await store.Append(new TeamsChanged());

        Assert.That(await Take(one, 1), Is.EqualTo(new FeedEvent[] { new TeamsChanged() }));
        Assert.That(await Take(two, 1), Is.EqualTo(new FeedEvent[] { new TeamsChanged() }));
    }
}
