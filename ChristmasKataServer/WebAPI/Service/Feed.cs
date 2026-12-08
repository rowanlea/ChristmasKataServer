using System.Threading.Channels;
using WebAPI.Kata.Puzzles;

namespace WebAPI.Service;

public sealed record Banner(string Kind, string Text);

public sealed record Tile(string TeamName, string Puzzle, int Correct, int BulbCount, int Size, string States, Banner? Banner)
{
    // Lets a scoreboard tell a tile it fetched from the same tile arriving live.
    public string? Id { get; init; }
}

public abstract record FeedEvent;

public sealed record TileAdded(Tile Tile) : FeedEvent;

public sealed record LeaderboardChanged : FeedEvent;

public sealed record ShowAdded(string TeamName, bool First) : FeedEvent;

public sealed record TeamsChanged : FeedEvent;

// Holds only this instance's connected scoreboards. Everything else lives in the store, so
// instances share it. The feed is decoration: a store failure is logged and never reaches a team.
public sealed class Feed(IFeedStore store, ILogger<Feed> logger)
{
    private const string SecretSantaId = "7.1";
    private const int LatestCount = 8;
    private const int SubscriberCapacity = 64;

    private readonly object _gate = new();
    private readonly List<Channel<FeedEvent>> _subscribers = [];

    public async Task<IReadOnlyList<Tile>> Latest()
    {
        try
        {
            return await store.LatestTiles(LatestCount);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Could not read the latest tiles");
            return [];
        }
    }

    private static int BulbCount(Puzzle p) => p.Size * (p.Size + 1) / 2;

    private static string PuzzleClaim(Puzzle p) => $"first-puzzle-{p.Id}";

    private static string RoundClaim(int round) => $"first-round-{round}";

    private static bool HasFullMarks(Participant participant, Puzzle p) =>
        participant.BestCorrect.GetValueOrDefault(p.Id) == BulbCount(p);

    private static bool RoundDone(Participant participant, int round) =>
        PuzzleCatalogue.InRound(round).All(p => HasFullMarks(participant, p));

    // Scores saved before the claims existed must not be announced as new firsts.
    public async Task InitialiseAsync(IParticipantRepository repository)
    {
        var participants = (await repository.GetScores()).ToList();
        var solved = PuzzleCatalogue.All.Where(p => participants.Any(x => HasFullMarks(x, p))).ToList();
        foreach (var puzzle in solved) await store.Claim(PuzzleClaim(puzzle));
        foreach (var round in solved.Select(p => p.Round).Distinct())
        {
            if (participants.Any(x => RoundDone(x, round))) await store.Claim(RoundClaim(round));
        }
    }

    // participant must be the one RecordScore returned, so it already holds this score.
    public async Task<Tile> Publish(Participant participant, Puzzle p, int correct, string sampledStates)
    {
        Banner? banner = null;
        try
        {
            if (correct == BulbCount(p)) banner = await DecideBanner(participant, p);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Could not decide the banner for {Team} on {Puzzle}", participant.TeamName, p.Id);
        }

        var tile = new Tile(participant.TeamName, p.Id, correct, BulbCount(p), p.Size, sampledStates, banner)
        {
            Id = Guid.NewGuid().ToString("N"),
        };
        await Append(new TileAdded(tile));
        return tile;
    }

    public Task PublishShow(string team, bool first) => Append(new ShowAdded(team, first));

    public Task PublishTeamsChanged() => Append(new TeamsChanged());

    public void Deliver(FeedEvent feedEvent)
    {
        lock (_gate)
        {
            switch (feedEvent)
            {
                case TileAdded:
                    Broadcast(feedEvent);
                    Broadcast(new LeaderboardChanged());
                    break;
                case ShowAdded:
                    Broadcast(feedEvent);
                    break;
            }
        }
    }

    public ChannelReader<FeedEvent> Subscribe(CancellationToken cancellationToken)
    {
        var channel = Channel.CreateBounded<FeedEvent>(new BoundedChannelOptions(SubscriberCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });

        lock (_gate) _subscribers.Add(channel);

        cancellationToken.Register(() =>
        {
            lock (_gate) _subscribers.Remove(channel);
            channel.Writer.TryComplete();
        });

        return channel.Reader;
    }

    private async Task<Banner?> DecideBanner(Participant participant, Puzzle p)
    {
        var team = participant.TeamName;
        var firstOnPuzzle = await store.Claim(PuzzleClaim(p));
        var firstOfRound = RoundDone(participant, p.Round) && await store.Claim(RoundClaim(p.Round));

        if (p.Id == SecretSantaId) return new Banner("secret-santa", $"{team} found Santa!");
        if (firstOfRound) return new Banner("first-round-finish", $"{team} first to finish round {p.Round}");
        if (firstOnPuzzle) return new Banner("first-full-marks", $"{team} first to solve {p.Id} {p.Name}");
        return null;
    }

    private async Task Append(FeedEvent feedEvent)
    {
        try
        {
            await store.Append(feedEvent);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Could not write {Event} to the feed", feedEvent.GetType().Name);
        }
    }

    private void Broadcast(FeedEvent feedEvent)
    {
        foreach (var subscriber in _subscribers) subscriber.Writer.TryWrite(feedEvent);
    }
}
