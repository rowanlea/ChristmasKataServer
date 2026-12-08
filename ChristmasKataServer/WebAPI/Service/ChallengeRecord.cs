using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using WebAPI.Kata.Puzzles;
using WebAPI.Scoring;

namespace WebAPI.Service;

public enum TakeOutcome { Ok, NotFound, AlreadySubmitted, Expired }

public static class AttemptOutcome
{
    public const string Scored = "scored";
    public const string Expired = "expired";
    public const string Duplicate = "duplicate";
    public const string InvalidImage = "invalid-image";
    public const string Error = "error";
}

[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public sealed record Attempt(
    DateTimeOffset At, string Outcome, double SecondsAfterIssue,
    string? Submitted, int? Correct, int? BulbCount, int? Points);

[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public sealed class ChallengeRecord
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    public string Id { get; set; } = "";

    public string TeamName { get; set; } = "";

    public string Puzzle { get; set; } = "";

    public int Size { get; set; }

    public string Script { get; set; } = "";

    public string Expected { get; set; } = "";

    public DateTimeOffset IssuedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public bool Taken { get; set; }

    // Names the request that took the challenge, so its own retried write is not a duplicate.
    public string? TakeToken { get; set; }

    public List<Attempt> Attempts { get; set; } = new();

    [JsonProperty("_etag")]
    public string? ETag { get; set; }

    public static ChallengeRecord Issue(string team, Puzzle puzzle, GeneratedChallenge generated, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid().ToString(),
        TeamName = team,
        Puzzle = puzzle.Id,
        Size = puzzle.Size,
        Script = generated.Script,
        Expected = generated.Answer.ToAnswerLine(),
        IssuedAt = now,
        ExpiresAt = now + Lifetime,
    };

    public TakeOutcome Take(DateTimeOffset now, string? token = null)
    {
        if (Taken)
        {
            if (token is not null && TakeToken == token) return TakeOutcome.Ok;
            Append(now, AttemptOutcome.Duplicate, null, null);
            return TakeOutcome.AlreadySubmitted;
        }
        if (ExpiresAt <= now)
        {
            Append(now, AttemptOutcome.Expired, null, null);
            return TakeOutcome.Expired;
        }
        Taken = true;
        TakeToken = token;
        return TakeOutcome.Ok;
    }

    public void Complete(DateTimeOffset now, string outcome, string? submitted = null, int? correct = null)
    {
        Append(now, outcome, submitted, correct);
        Taken = outcome == AttemptOutcome.Scored;
        if (!Taken) TakeToken = null;
    }

    private void Append(DateTimeOffset now, string outcome, string? submitted, int? correct)
    {
        int? bulbCount = correct is null ? null : Size * (Size + 1) / 2;
        int? points = correct is null ? null : Points.For(correct.Value, bulbCount!.Value);
        Attempts.Add(new Attempt(now, outcome, (now - IssuedAt).TotalSeconds, submitted, correct, bulbCount, points));
    }
}
