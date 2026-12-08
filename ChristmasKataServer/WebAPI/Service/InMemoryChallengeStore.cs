using WebAPI.Kata.Puzzles;

namespace WebAPI.Service;

public sealed class InMemoryChallengeStore(TimeProvider time) : IChallengeStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, ChallengeRecord> _records = new();

    public Task<ChallengeRecord> Issue(string team, Puzzle puzzle, GeneratedChallenge generated)
    {
        var record = ChallengeRecord.Issue(team, puzzle, generated, time.GetUtcNow());
        lock (_gate) _records[Guid.Parse(record.Id)] = record;
        return Task.FromResult(record);
    }

    public Task<(TakeOutcome Outcome, ChallengeRecord? Challenge)> Take(Guid id, string team)
    {
        lock (_gate)
        {
            if (!_records.TryGetValue(id, out var record) || record.TeamName != team)
                return Task.FromResult<(TakeOutcome, ChallengeRecord?)>((TakeOutcome.NotFound, null));

            var outcome = record.Take(time.GetUtcNow());
            return Task.FromResult<(TakeOutcome, ChallengeRecord?)>((outcome, outcome == TakeOutcome.Ok ? record : null));
        }
    }

    public Task Complete(Guid id, string team, string outcome, string? submitted = null, int? correct = null)
    {
        lock (_gate)
        {
            if (_records.TryGetValue(id, out var record) && record.TeamName == team)
                record.Complete(time.GetUtcNow(), outcome, submitted, correct);
        }
        return Task.CompletedTask;
    }

    public ChallengeRecord? Find(Guid id)
    {
        lock (_gate) return _records.GetValueOrDefault(id);
    }
}
