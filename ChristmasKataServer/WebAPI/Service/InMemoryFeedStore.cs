using System.Threading.Channels;

namespace WebAPI.Service;

public sealed class InMemoryFeedStore : IFeedStore
{
    private readonly object _gate = new();
    private readonly List<Tile> _tiles = [];
    private readonly HashSet<string> _claims = [];
    private readonly List<Channel<FeedEvent>> _listeners = [];

    public Task Append(FeedEvent feedEvent)
    {
        lock (_gate)
        {
            if (feedEvent is TileAdded added) _tiles.Add(added.Tile);
            foreach (var listener in _listeners) listener.Writer.TryWrite(feedEvent);
        }
        return Task.CompletedTask;
    }

    public Task<bool> Claim(string id)
    {
        lock (_gate) return Task.FromResult(_claims.Add(id));
    }

    public Task Unclaim(string id)
    {
        lock (_gate) _claims.Remove(id);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Tile>> LatestTiles(int count)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<Tile>>(_tiles.AsEnumerable().Reverse().Take(count).ToList());
    }

    public IAsyncEnumerable<FeedEvent> Listen(CancellationToken cancellationToken)
    {
        var channel = Channel.CreateUnbounded<FeedEvent>();
        lock (_gate) _listeners.Add(channel);
        cancellationToken.Register(() =>
        {
            lock (_gate) _listeners.Remove(channel);
            channel.Writer.TryComplete();
        });
        return channel.Reader.ReadAllAsync(cancellationToken);
    }
}
