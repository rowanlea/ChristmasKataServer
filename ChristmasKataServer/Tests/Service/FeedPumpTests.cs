using System.Runtime.CompilerServices;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using WebAPI.API;
using WebAPI.Service;

namespace Tests.Service;

public class FeedPumpTests
{
    private sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationTokenSource Stopping { get; } = new();

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => Stopping.Token;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => Stopping.Cancel();
    }

    // Fails its first listeners the way a dropped connection would, then behaves.
    private sealed class FlakyStore(InMemoryFeedStore inner, params Exception[] failures) : IFeedStore
    {
        private int _listens;

        public int Listens => Volatile.Read(ref _listens);

        public Task Append(FeedEvent feedEvent) => inner.Append(feedEvent);

        public Task<bool> Claim(string id) => inner.Claim(id);

        public Task Unclaim(string id) => inner.Unclaim(id);

        public Task<IReadOnlyList<Tile>> LatestTiles(int count) => inner.LatestTiles(count);

        public IAsyncEnumerable<FeedEvent> Listen(CancellationToken cancellationToken)
        {
            var attempt = Interlocked.Increment(ref _listens);
            return attempt <= failures.Length ? Failing(failures[attempt - 1]) : inner.Listen(cancellationToken);
        }

        private static async IAsyncEnumerable<FeedEvent> Failing(
            Exception failure, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            throw failure;
#pragma warning disable CS0162
            yield break;
#pragma warning restore CS0162
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.That(condition(), Is.True);
    }

    [Test]
    public async Task Pump_keeps_delivering_after_the_listener_fails_or_is_cancelled_from_outside()
    {
        var store = new FlakyStore(new InMemoryFeedStore(),
            new OperationCanceledException("connection timed out"), new InvalidOperationException("boom"));
        var feed = new Feed(store, NullLogger<Feed>.Instance);
        var lifetime = new Lifetime();
        using var pump = new FeedPump(store, feed, new LeaderboardCache(new ParticipantRepository()), lifetime,
            NullLogger<FeedPump>.Instance) { RetryDelay = TimeSpan.FromMilliseconds(10) };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var reader = feed.Subscribe(cts.Token);

        await pump.StartAsync(CancellationToken.None);
        await Until(() => store.Listens == 3);
        await feed.PublishShow("alpha", true);

        Assert.That(await reader.ReadAsync(cts.Token), Is.EqualTo(new ShowAdded("alpha", true)));
        await pump.StopAsync(CancellationToken.None);
    }
}
