namespace WebAPI.Service;

public interface IFeedStore
{
    // Accepts TileAdded, ShowAdded and TeamsChanged.
    Task Append(FeedEvent feedEvent);

    // True only for the first caller of an id, across every instance.
    Task<bool> Claim(string id);

    Task<IReadOnlyList<Tile>> LatestTiles(int count);

    // Listening starts when this is called, not when the result is first enumerated.
    IAsyncEnumerable<FeedEvent> Listen(CancellationToken cancellationToken);
}
