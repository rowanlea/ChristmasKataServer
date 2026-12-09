using Newtonsoft.Json;
using WebAPI.Kata.Puzzles;
using WebAPI.Scoring;

namespace WebAPI.Service;

public sealed record Show(IReadOnlyList<string> Frames, DateTimeOffset SubmittedAt);

public sealed record ScoreUpdate(int BestPoints, Puzzle? Unlocked, string? Notice);

/// <param name="ReachedAt">Null for a team that passed the gate puzzle before gates were recorded.</param>
public sealed record Gate(DateTimeOffset? ReachedAt, DateTimeOffset? ClearedAt);

public record Participant
{
    [JsonProperty(PropertyName = "id")]
    public string Id { get; set; } = "";

    [JsonProperty(PropertyName = "teamName")]
    public string TeamName { get; set; } = "";

    public string UserSecret { get; set; } = "";

    public Dictionary<string, int> BestCorrect { get; set; } = new();

    public Show? Show { get; set; }

    /// <summary>Keyed by round number.</summary>
    public Dictionary<string, Gate> Gates { get; set; } = new();

    [JsonProperty(PropertyName = "_etag")]
    public string? ETag { get; set; }

    private const string SecretSantaId = "7.1";

    private static int BulbCount(Puzzle p) => p.Size * (p.Size + 1) / 2;

    public ScoreUpdate RecordScore(Puzzle puzzle, int correct, DateTimeOffset now)
    {
        var bulbs = BulbCount(puzzle);
        var before = BestCorrect.GetValueOrDefault(puzzle.Id);
        var best = Math.Max(before, correct);
        BestCorrect[puzzle.Id] = best;

        var passes = Points.Passes(best, bulbs);
        var opened = !Points.Passes(before, bulbs) && passes;
        if (!RoundGates.IsGate(puzzle))
            return new ScoreUpdate(Points.For(best, bulbs), opened ? PuzzleCatalogue.Next(puzzle) : null, null);

        var key = Key(puzzle.Round);
        if (passes && !Gates.ContainsKey(key)) Gates[key] = new Gate(now, null);
        var waiting = WaitingAtGate == puzzle.Round;
        return new ScoreUpdate(Points.For(best, bulbs), null, waiting ? RoundGates.Notice(puzzle.Round) : null);
    }

    public bool IsUnlocked(Puzzle p)
    {
        var previous = PuzzleCatalogue.Previous(p);
        if (previous is null) return true;
        if (!Points.Passes(BestCorrect.GetValueOrDefault(previous.Id), BulbCount(previous))) return false;
        return previous.Round == p.Round || IsCleared(previous.Round);
    }

    /// <summary>The round the team has finished whose uncleared gate keeps its next puzzle locked.</summary>
    [JsonIgnore]
    public int? WaitingAtGate
    {
        get
        {
            // Only the gate in front of the team's next puzzle holds it up. A team stored before
            // gates were recorded may have earlier gates with no entry; those block nothing.
            var next = PuzzleCatalogue.All.FirstOrDefault(p =>
                !Points.Passes(BestCorrect.GetValueOrDefault(p.Id), BulbCount(p)));
            if (next is null || PuzzleCatalogue.Previous(next) is not { } previous) return null;
            return previous.Round != next.Round && !IsCleared(previous.Round) ? previous.Round : null;
        }
    }

    /// <summary>When the team reached the gate it is waiting at. Null when it is not waiting, or the time was never recorded.</summary>
    [JsonIgnore]
    public DateTimeOffset? WaitingSince =>
        WaitingAtGate is { } round ? Gates.GetValueOrDefault(Key(round))?.ReachedAt : null;

    [JsonIgnore]
    public IReadOnlyList<int> ClearedRounds =>
        PuzzleCatalogue.All.Select(p => p.Round).Distinct().Where(IsCleared).ToList();

    /// <returns>False when the team is not waiting at this round's gate.</returns>
    public bool ClearGate(int round, DateTimeOffset now)
    {
        if (WaitingAtGate != round) return false;
        var key = Key(round);
        Gates[key] = new Gate(Gates.GetValueOrDefault(key)?.ReachedAt, now);
        return true;
    }

    private bool IsCleared(int round) => Gates.GetValueOrDefault(Key(round))?.ClearedAt is not null;

    private static string Key(int round) => round.ToString(System.Globalization.CultureInfo.InvariantCulture);

    [JsonIgnore]
    public bool MayShow
    {
        get
        {
            var santa = PuzzleCatalogue.Find(SecretSantaId)!;
            return BestCorrect.GetValueOrDefault(SecretSantaId) == BulbCount(santa);
        }
    }
}
