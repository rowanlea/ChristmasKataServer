using System.Net;
using Microsoft.Azure.Cosmos;
using WebAPI.Database;
using WebAPI.Kata.Puzzles;

namespace WebAPI.Service;

public sealed class CosmosChallengeStore(ICosmosDbClient client, TimeProvider time) : IChallengeStore
{
    private readonly Container _container = client.Challenges;

    public Task EnsureCreated() =>
        _container.Database.CreateContainerIfNotExistsAsync(new ContainerProperties(_container.Id, "/teamName"));

    public async Task<ChallengeRecord> Issue(string team, Puzzle puzzle, GeneratedChallenge generated)
    {
        var record = ChallengeRecord.Issue(team, puzzle, generated, time.GetUtcNow());
        await _container.CreateItemAsync(record, new PartitionKey(team));
        return record;
    }

    public async Task<(TakeOutcome Outcome, ChallengeRecord? Challenge)> Take(Guid id, string team)
    {
        var token = Guid.NewGuid().ToString("N");
        var outcome = TakeOutcome.NotFound;
        var record = await ReadModifyReplace(id, team, r => outcome = r.Take(time.GetUtcNow(), token));
        if (record is null) return (TakeOutcome.NotFound, null);
        return (outcome, outcome == TakeOutcome.Ok ? record : null);
    }

    public Task Complete(Guid id, string team, string outcome, string? submitted = null, int? correct = null) =>
        ReadModifyReplace(id, team, r => r.Complete(time.GetUtcNow(), outcome, submitted, correct));

    private async Task<ChallengeRecord?> ReadModifyReplace(Guid id, string team, Action<ChallengeRecord> modify)
    {
        const int attempts = 10;
        var key = new PartitionKey(team);
        for (var attempt = 1; ; attempt++)
        {
            ItemResponse<ChallengeRecord> read;
            try
            {
                read = await _container.ReadItemAsync<ChallengeRecord>(id.ToString(), key);
            }
            catch (CosmosException e) when (e.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            var record = read.Resource;
            modify(record);
            try
            {
                var written = await _container.ReplaceItemAsync(record, record.Id, key,
                    new ItemRequestOptions { IfMatchEtag = read.ETag });
                return written.Resource;
            }
            catch (CosmosException e) when (e.StatusCode == HttpStatusCode.PreconditionFailed && attempt < attempts)
            {
                // Spread simultaneous writers out, so a burst on one challenge settles.
                await Task.Delay(Random.Shared.Next(10, 60));
            }
        }
    }
}
