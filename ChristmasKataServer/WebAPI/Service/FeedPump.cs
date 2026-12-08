using WebAPI.API;

namespace WebAPI.Service;

// Delivers every instance's feed events to this instance's scoreboards and leaderboard cache.
// Scoreboards get tiles only through this loop, so it restarts whenever the listener ends
// for any reason other than shutdown.
public sealed class FeedPump(
    IFeedStore store, Feed feed, LeaderboardCache leaderboard, IHostApplicationLifetime lifetime, ILogger<FeedPump> logger)
    : BackgroundService
{
    // Listening starts at construction, before the server takes its first request.
    private IAsyncEnumerable<FeedEvent>? _events = store.Listen(lifetime.ApplicationStopping);

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _events ??= store.Listen(lifetime.ApplicationStopping);
                await foreach (var feedEvent in _events.WithCancellation(stoppingToken))
                {
                    if (feedEvent is TileAdded or TeamsChanged) leaderboard.Invalidate();
                    feed.Deliver(feedEvent);
                }
                if (!stoppingToken.IsCancellationRequested) logger.LogError("The feed listener ended; restarting");
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(e, "The feed listener failed; restarting");
            }
            catch (OperationCanceledException)
            {
                return;
            }

            _events = null;
            try
            {
                await Task.Delay(RetryDelay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
