using System.Net;
using Microsoft.Azure.Cosmos;
using WebAPI.Database;
using WebAPI.Kata.Puzzles;

namespace WebAPI.Service;

public class CosmosParticipantRepository : IParticipantRepository
{
    private readonly Container _container;
    private readonly TimeProvider _time;

    public CosmosParticipantRepository(ICosmosDbClient client, TimeProvider time)
    {
        _container = client.Container;
        _time = time;
    }
    public Task<IEnumerable<Participant>> GetAllParticipants() => Query("SELECT * FROM c");

    public Task<IEnumerable<Participant>> GetScores() =>
        Query("SELECT c.id, c.teamName, c.BestCorrect, c.Gates FROM c");

    private async Task<IEnumerable<Participant>> Query(string query)
    {
        var queryDefinition = new QueryDefinition(query);
        var result = _container.GetItemQueryIterator<Participant>(queryDefinition);
        
        var results = new List<Participant>();
        while (result.HasMoreResults)
        {
            results.AddRange(await result.ReadNextAsync());
        }

        return results;
    }

    public async Task<Participant?> GetParticipantBy(string teamName)
    {
        // Header values reach this point unchecked, and ids may not contain '/', '\', '?' or '#'.
        if (!TeamNames.IsValid(teamName)) return null;
        try
        {
            var read = await _container.ReadItemAsync<Participant>(teamName, new PartitionKey(teamName));
            return read.Resource;
        }
        catch (CosmosException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<string?> Create(string teamName)
    {
        var userSecret = TeamSecrets.New();
        var participant = new Participant
        {
            Id = teamName, 
            TeamName = teamName,
            UserSecret = userSecret,
        };

        try
        {
            var result = await _container.CreateItemAsync(participant, new PartitionKey(teamName));
            return result.Resource.UserSecret;
        }
        catch (CosmosException e) when (e.StatusCode == HttpStatusCode.Conflict)
        {
            return null;
        }
    }

    public async Task<bool> ParticipantExists(string teamName, string teamSecret)
    {
        var participant = await GetParticipantBy(teamName);
        return participant != null && participant.UserSecret == teamSecret;
    }

    public async Task EnsureCreated()
    {
        var database = _container.Database;
        await database.Client.CreateDatabaseIfNotExistsAsync(database.Id);
        await database.CreateContainerIfNotExistsAsync(new ContainerProperties(_container.Id, "/id"));
    }

    public async Task<(Participant, ScoreUpdate)> RecordScore(string teamName, Puzzle puzzle, int correct)
    {
        ScoreUpdate? update = null;
        var participant = await ReadModifyReplace(teamName, p => update = p.RecordScore(puzzle, correct, _time.GetUtcNow()));
        return (participant, update!);
    }

    public async Task<bool> SaveShow(string teamName, Show show)
    {
        var first = false;
        await ReadModifyReplace(teamName, p =>
        {
            first = p.Show is null;
            p.Show = show;
        });
        return first;
    }

    public async Task<bool> ClearGate(string teamName, int round)
    {
        if (!TeamNames.IsValid(teamName)) return false;
        try
        {
            return (await ReadModifyReplaceIf(teamName, p => p.ClearGate(round, _time.GetUtcNow()))).Changed;
        }
        catch (CosmosException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    private async Task<Participant> ReadModifyReplace(string teamName, Action<Participant> modify) =>
        (await ReadModifyReplaceIf(teamName, p =>
        {
            modify(p);
            return true;
        })).Participant;

    /// <summary>Writes only when <paramref name="modify"/> says it changed the team, so a refused change costs no write.</summary>
    private async Task<(Participant Participant, bool Changed)> ReadModifyReplaceIf(
        string teamName, Func<Participant, bool> modify)
    {
        const int attempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            var key = new PartitionKey(teamName);
            var read = await _container.ReadItemAsync<Participant>(teamName, key);
            var participant = read.Resource;
            if (!modify(participant)) return (participant, false);
            try
            {
                var written = await _container.ReplaceItemAsync(participant, teamName, key,
                    new ItemRequestOptions { IfMatchEtag = read.ETag });
                return (written.Resource, true);
            }
            catch (CosmosException e) when (e.StatusCode == HttpStatusCode.PreconditionFailed && attempt < attempts)
            {
            }
        }
    }
}
