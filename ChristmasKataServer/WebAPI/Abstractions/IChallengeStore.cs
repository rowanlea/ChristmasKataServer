using WebAPI.Kata.Puzzles;

namespace WebAPI.Service;

public interface IChallengeStore
{
    Task<ChallengeRecord> Issue(string team, Puzzle puzzle, GeneratedChallenge generated);

    // NotFound, with a null record, for an unknown id or another team's challenge.
    Task<(TakeOutcome Outcome, ChallengeRecord? Challenge)> Take(Guid id, string team);

    Task Complete(Guid id, string team, string outcome, string? submitted = null, int? correct = null);
}
