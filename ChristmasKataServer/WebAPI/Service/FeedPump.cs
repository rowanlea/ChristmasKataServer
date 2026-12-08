using WebAPI.API;

namespace WebAPI.Service;

// Delivers every instance's feed events to this instance's scoreboards and leaderboard cache.
public sealed class FeedPump(IFeedStore store, Feed feed, LeaderboardCache leaderboard, IHostApplicationLifetime lifetime)
    : BackgroundService
{
    // Listening starts at construction, before the server takes its first request.
    private readonly IAsyncEnumerable<FeedEvent> _events = store.Listen(lifetime.ApplicationStopping);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var feedEvent in _events.WithCancellation(stoppingToken))
            {
                if (feedEvent is TileAdded or TeamsChanged) leaderboard.Invalidate();
                feed.Deliver(feedEvent);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
