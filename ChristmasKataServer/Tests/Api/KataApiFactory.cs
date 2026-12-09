using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using WebAPI.Kata;
using WebAPI.Kata.Puzzles;
using WebAPI.Service;

namespace Tests.Api;

public class KataApiFactory : WebApplicationFactory<Program>
{
    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 10, 18, 0, 0, TimeSpan.Zero));

    public const string TestAdminKey = "test-admin-key-3f9c1e7a";

    /// <summary>Null runs the server with no admin key, so admin is off.</summary>
    public string? AdminKey { get; init; } = TestAdminKey;

    public SwitchableGenerator Generator { get; } = new();

    public FailingChallengeStore Challenges => Services.GetRequiredService<FailingChallengeStore>();

    public SlowFeedStore FeedStore => Services.GetRequiredService<SlowFeedStore>();

    public SpyRepository Spy => Services.GetRequiredService<SpyRepository>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:Provider"] = "InMemory",
                ["Admin:Key"] = AdminKey,
            }));

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Time);
            services.RemoveAll<IParticipantRepository>();
            services.AddSingleton<ParticipantRepository>();
            services.AddSingleton(sp => new SpyRepository(sp.GetRequiredService<ParticipantRepository>()));
            services.AddSingleton<IParticipantRepository>(sp => sp.GetRequiredService<SpyRepository>());
            services.RemoveAll<IChallengeStore>();
            services.AddSingleton(sp => new FailingChallengeStore(sp.GetRequiredService<InMemoryChallengeStore>()));
            services.AddSingleton<IChallengeStore>(sp => sp.GetRequiredService<FailingChallengeStore>());
            services.RemoveAll<IFeedStore>();
            services.AddSingleton(_ => new SlowFeedStore(new InMemoryFeedStore()));
            services.AddSingleton<IFeedStore>(sp => sp.GetRequiredService<SlowFeedStore>());
            services.RemoveAll<IChallengeGenerator>();
            services.AddSingleton<IChallengeGenerator>(Generator);
        });
    }

    public HttpClient Admin(string? key = TestAdminKey)
    {
        var client = CreateClient();
        if (key is not null) client.DefaultRequestHeaders.Add("X-Admin-Key", key);
        return client;
    }

    public async Task<HttpClient> RegisterTeam(string name)
    {
        var client = CreateClient();
        var secret = await client.GetFromJsonAsync<string>($"/register/{name}");
        client.DefaultRequestHeaders.Add("X-Team-Name", name);
        client.DefaultRequestHeaders.Add("X-Unique-Key", secret);
        return client;
    }

    /// <summary>Passes every puzzle up to this one and clears each gate, so the puzzle after it is open.</summary>
    public async Task UnlockThrough(string team, string puzzleId)
    {
        var repository = Services.GetRequiredService<IParticipantRepository>();
        foreach (var puzzle in PuzzleCatalogue.All)
        {
            await repository.RecordScore(team, puzzle, puzzle.Size * (puzzle.Size + 1) / 2);
            if (RoundGates.IsGate(puzzle)) await repository.ClearGate(team, puzzle.Round);
            if (puzzle.Id == puzzleId) return;
        }
    }
}

public sealed class FailingChallengeStore(IChallengeStore inner) : IChallengeStore
{
    public bool FailComplete { get; set; }

    public Task<ChallengeRecord> Issue(string team, Puzzle puzzle, GeneratedChallenge generated) =>
        inner.Issue(team, puzzle, generated);

    public Task<(TakeOutcome Outcome, ChallengeRecord? Challenge)> Take(Guid id, string team) => inner.Take(id, team);

    public Task Complete(Guid id, string team, string outcome, string? submitted = null, int? correct = null) =>
        FailComplete
            ? Task.FromException(new InvalidOperationException("audit store unavailable"))
            : inner.Complete(id, team, outcome, submitted, correct);
}

public sealed class SlowFeedStore(IFeedStore inner) : IFeedStore
{
    public TimeSpan AppendDelay { get; set; }

    public System.Collections.Concurrent.ConcurrentQueue<FeedEvent> Appended { get; } = new();

    public async Task Append(FeedEvent feedEvent)
    {
        Appended.Enqueue(feedEvent);
        if (AppendDelay > TimeSpan.Zero) await Task.Delay(AppendDelay);
        await inner.Append(feedEvent);
    }

    public Task<bool> Claim(string id) => inner.Claim(id);

    public Task Unclaim(string id) => inner.Unclaim(id);

    public Task<IReadOnlyList<Tile>> LatestTiles(int count) => inner.LatestTiles(count);

    public IAsyncEnumerable<FeedEvent> Listen(CancellationToken cancellationToken) => inner.Listen(cancellationToken);
}

public sealed class SwitchableGenerator : IChallengeGenerator
{
    private readonly ChallengeGenerator _real = new();

    public IChallengeGenerator? Override { get; set; }

    public GeneratedChallenge Generate(Puzzle puzzle, Random rng) =>
        (Override ?? _real).Generate(puzzle, rng);
}

public sealed class ThrowingGenerator : IChallengeGenerator
{
    public GeneratedChallenge Generate(Puzzle puzzle, Random rng) =>
        throw new InvalidOperationException("no challenge after 50 attempts");
}

public sealed class FixedAnswerGenerator(string answerLine, int size) : IChallengeGenerator
{
    public GeneratedChallenge Generate(Puzzle puzzle, Random rng) =>
        new($"SIZE {size}\n", Tree.FromAnswerLine(answerLine, size));
}
