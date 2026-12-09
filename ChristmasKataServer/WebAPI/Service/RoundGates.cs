using WebAPI.Kata.Puzzles;

namespace WebAPI.Service;

/// <summary>The last puzzle of a round is a gate: an organiser clears it before the next round opens.</summary>
public static class RoundGates
{
    public static bool IsGate(Puzzle puzzle) =>
        PuzzleCatalogue.Next(puzzle) is { } next && next.Round != puzzle.Round;

    /// <returns>The first puzzle of the round after this one, or null when no round follows.</returns>
    public static Puzzle? After(int round) =>
        PuzzleCatalogue.InRound(round).Any() ? PuzzleCatalogue.InRound(round + 1).FirstOrDefault() : null;

    public static string Notice(int round) =>
        $"Round {round} done. Explain your solution to an organiser to unlock {After(round)!.Id}.";
}
