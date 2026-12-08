using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.Azure.Cosmos;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using WebAPI.Database;

namespace WebAPI.Service;

public sealed class CosmosFeedStore(ICosmosDbClient client, TimeProvider time, ILogger<CosmosFeedStore> logger) : IFeedStore
{
    private const string Events = "event";
    private const string Claims = "claim";
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    private readonly Container _container = client.Feed;

    [JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
    private sealed class Document
    {
        public string Id { get; set; } = "";

        public string Pk { get; set; } = "";

        public string? Kind { get; set; }

        public long Seq { get; set; }

        public Tile? Tile { get; set; }

        public string? TeamName { get; set; }

        public bool First { get; set; }
    }

    public Task EnsureCreated() =>
        _container.Database.CreateContainerIfNotExistsAsync(new ContainerProperties(_container.Id, "/pk"));

    public Task Append(FeedEvent feedEvent)
    {
        var document = new Document
        {
            Id = Guid.NewGuid().ToString(),
            Pk = Events,
            Seq = time.GetUtcNow().UtcTicks,
        };
        switch (feedEvent)
        {
            case TileAdded added:
                document.Kind = "tile";
                document.Tile = added.Tile;
                document.TeamName = added.Tile.TeamName;
                break;
            case ShowAdded show:
                document.Kind = "show";
                document.TeamName = show.TeamName;
                document.First = show.First;
                break;
            case TeamsChanged:
                document.Kind = "teams";
                break;
            default:
                throw new ArgumentException($"{feedEvent.GetType().Name} is not stored", nameof(feedEvent));
        }
        return _container.CreateItemAsync(document, new PartitionKey(Events));
    }

    public async Task<bool> Claim(string id)
    {
        try
        {
            await _container.CreateItemAsync(new Document { Id = id, Pk = Claims }, new PartitionKey(Claims));
            return true;
        }
        catch (CosmosException e) when (e.StatusCode == HttpStatusCode.Conflict)
        {
            return false;
        }
    }

    public async Task Unclaim(string id)
    {
        try
        {
            await _container.DeleteItemAsync<Document>(id, new PartitionKey(Claims));
        }
        catch (CosmosException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
        }
    }

    public async Task<IReadOnlyList<Tile>> LatestTiles(int count)
    {
        var query = new QueryDefinition(
                "SELECT TOP @count * FROM c WHERE c.pk = @pk AND c.kind = 'tile' ORDER BY c.seq DESC")
            .WithParameter("@count", count)
            .WithParameter("@pk", Events);
        using var iterator = _container.GetItemQueryIterator<Document>(query,
            requestOptions: new QueryRequestOptions { PartitionKey = new PartitionKey(Events) });

        var tiles = new List<Tile>();
        while (iterator.HasMoreResults)
        {
            foreach (var document in await iterator.ReadNextAsync())
            {
                if (document.Tile is not null) tiles.Add(document.Tile);
            }
        }
        return tiles;
    }

    public IAsyncEnumerable<FeedEvent> Listen(CancellationToken cancellationToken) =>
        Read(ChangeFeed(ChangeFeedStartFrom.Now()), cancellationToken);

    // Read as raw JSON, so one document that does not fit cannot stop every later event.
    private FeedIterator<JObject> ChangeFeed(ChangeFeedStartFrom from) =>
        _container.GetChangeFeedIterator<JObject>(from, ChangeFeedMode.LatestVersion);

    private async IAsyncEnumerable<FeedEvent> Read(
        FeedIterator<JObject> iterator, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? continuation = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            FeedResponse<JObject>? page = null;
            try
            {
                page = await iterator.ReadNextAsync(cancellationToken);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(e, "Could not read the feed; retrying");
            }

            if (page is null)
            {
                await Task.Delay(RetryInterval, cancellationToken);
                iterator.Dispose();
                iterator = ChangeFeed(continuation is null
                    ? ChangeFeedStartFrom.Now()
                    : ChangeFeedStartFrom.ContinuationToken(continuation));
                continue;
            }

            continuation = page.ContinuationToken;
            if (page.StatusCode == HttpStatusCode.NotModified)
            {
                await Task.Delay(PollInterval, cancellationToken);
                continue;
            }

            foreach (var document in page)
            {
                if (ToEvent(document) is { } feedEvent) yield return feedEvent;
            }
        }
    }

    private FeedEvent? ToEvent(JObject raw)
    {
        try
        {
            return ToEvent(raw.ToObject<Document>()!);
        }
        catch (JsonException e)
        {
            logger.LogError(e, "Skipped feed document {Id}: it could not be read", raw.Value<string>("id"));
            return null;
        }
    }

    private static FeedEvent? ToEvent(Document document) => document switch
    {
        { Pk: Events, Kind: "tile", Tile: { } tile } => new TileAdded(tile),
        { Pk: Events, Kind: "show", TeamName: { } team } => new ShowAdded(team, document.First),
        { Pk: Events, Kind: "teams" } => new TeamsChanged(),
        _ => null,
    };
}
