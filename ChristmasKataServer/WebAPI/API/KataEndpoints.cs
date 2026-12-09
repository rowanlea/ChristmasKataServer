using Microsoft.Net.Http.Headers;
using Microsoft.AspNetCore.Mvc;
using WebAPI.Kata.Puzzles;
using WebAPI.Scoring;
using WebAPI.Service;

namespace WebAPI.API;

public sealed record LeaderboardEntry(int Rank, string TeamName, int Total);

public static class Leaderboard
{
    public static List<LeaderboardEntry> Build(IEnumerable<Participant> participants)
    {
        var totals = participants
            .Select(participant => (participant.TeamName, Total: PuzzleCatalogue.All
                .Where(puzzle => participant.BestCorrect.ContainsKey(puzzle.Id))
                .Sum(puzzle => Points.For(participant.BestCorrect[puzzle.Id], puzzle.Size * (puzzle.Size + 1) / 2))))
            .OrderByDescending(team => team.Total)
            .ThenBy(team => team.TeamName, StringComparer.Ordinal)
            .ToList();
        return totals
            .Select(team => new LeaderboardEntry(1 + totals.Count(other => other.Total > team.Total), team.TeamName, team.Total))
            .ToList();
    }
}

public static class KataEndpoints
{
    public const int MaxPngBytes = 1024 * 1024;

    // The score is already saved, so a slow feed must not hold the team's answer.
    internal static readonly TimeSpan FeedWait = TimeSpan.FromSeconds(2);

    public static void MapKataEndpoints(this WebApplication app)
    {
        app.MapPost("/puzzles/{puzzle}/challenges", async (
                string puzzle, HttpContext context, IParticipantRepository repository,
                IChallengeGenerator generator, IChallengeStore store) =>
            {
                if (PuzzleCatalogue.Find(puzzle) is not { } found)
                    return Bodies.Error(StatusCodes.Status404NotFound, $"unknown puzzle {puzzle}");

                var participant = await repository.GetParticipantBy(Bodies.Team(context));
                if (participant is null)
                    return Bodies.Error(StatusCodes.Status401Unauthorized, "Invalid team credentials");

                if (!participant.IsUnlocked(found))
                {
                    var previous = PuzzleCatalogue.Previous(found)!;
                    return Bodies.Error(StatusCodes.Status403Forbidden,
                        participant.WaitingAtGate == previous.Round && previous.Round != found.Round
                            ? RoundGates.Notice(previous.Round)
                            : $"puzzle {found.Id} is locked: reach {Points.PassPercent}% on {previous.Id} first");
                }

                var generated = generator.Generate(found, Random.Shared);
                var challenge = await store.Issue(participant.TeamName, found, generated);
                return Results.Json(new
                {
                    challengeId = challenge.Id,
                    puzzle = challenge.Puzzle,
                    size = challenge.Size,
                    script = challenge.Script,
                    expiresAt = challenge.ExpiresAt,
                }, statusCode: StatusCodes.Status201Created);
            })
            .RequireRateLimiting("challenges")
            .WithName("IssueChallenge");

        app.MapPost("/challenges/{challengeId}/submission", async (
                string challengeId, HttpContext context, IParticipantRepository repository,
                IChallengeStore store, Feed feed, LeaderboardCache leaderboard, ILogger<Program> logger) =>
            {
                var team = Bodies.Team(context);
                var png = await Bodies.ReadBounded(context.Request, MaxPngBytes, context.RequestAborted);
                if (png is null)
                    return Bodies.Error(StatusCodes.Status413PayloadTooLarge, "image must be at most 1 MiB");

                if (!Guid.TryParse(challengeId, out var id))
                    return Bodies.Error(StatusCodes.Status404NotFound, "unknown challenge");

                // The audit record must never change the answer a team gets.
                async Task Record(string attemptOutcome, string? submitted = null, int? attemptCorrect = null)
                {
                    try
                    {
                        await store.Complete(id, team, attemptOutcome, submitted, attemptCorrect);
                    }
                    catch (Exception e)
                    {
                        logger.LogError(e, "Could not record {Outcome} attempt on challenge {Challenge} for {Team}",
                            attemptOutcome, id, team);
                    }
                }

                var (outcome, challenge) = await store.Take(id, team);
                switch (outcome)
                {
                    case TakeOutcome.NotFound:
                        return Bodies.Error(StatusCodes.Status404NotFound, "unknown challenge");
                    case TakeOutcome.AlreadySubmitted:
                        return Bodies.Error(StatusCodes.Status409Conflict, "challenge already submitted");
                    case TakeOutcome.Expired:
                        return Bodies.Error(StatusCodes.Status410Gone, "challenge expired");
                }

                string sampled;
                try
                {
                    sampled = PngSampler.Sample(png, challenge!.Size);
                }
                catch (InvalidImageException e)
                {
                    await Record(AttemptOutcome.InvalidImage);
                    return Bodies.Error(StatusCodes.Status400BadRequest, e.Message);
                }

                var puzzle = PuzzleCatalogue.Find(challenge.Puzzle)!;
                var bulbCount = puzzle.Size * (puzzle.Size + 1) / 2;
                var expected = challenge.Expected;
                var correct = Enumerable.Range(0, bulbCount).Count(i => sampled[i] == expected[i]);

                Participant scored;
                ScoreUpdate update;
                try
                {
                    (scored, update) = await repository.RecordScore(team, puzzle, correct);
                }
                catch
                {
                    await Record(AttemptOutcome.Error, sampled, correct);
                    throw;
                }
                await Record(AttemptOutcome.Scored, sampled, correct);
                leaderboard.Invalidate();
                try
                {
                    await feed.Publish(scored, puzzle, correct, sampled).WaitAsync(FeedWait);
                }
                catch (TimeoutException)
                {
                    logger.LogWarning("Feed still writing the tile for {Team} on {Puzzle}; answered without waiting", team, puzzle.Id);
                }

                return Results.Ok(new
                {
                    puzzle = puzzle.Id,
                    correct,
                    bulbCount,
                    points = Points.For(correct, bulbCount),
                    bestPoints = update.BestPoints,
                    unlocked = update.Unlocked?.Id,
                    notice = update.Notice,
                });
            })
            .WithMetadata(new RequestSizeLimitAttribute(MaxPngBytes))
            .RequireRateLimiting("submissions")
            .WithName("Submit");

        app.MapGet("/leaderboard", async (HttpContext context, LeaderboardCache leaderboard) =>
            {
                var cached = await leaderboard.Current();
                context.Response.Headers.ETag = cached.ETag;
                var etag = EntityTagHeaderValue.Parse(cached.ETag);
                if (context.Request.GetTypedHeaders().IfNoneMatch.Any(tag => tag.Equals(EntityTagHeaderValue.Any) || tag.Compare(etag, useStrongComparison: false)))
                    return Results.StatusCode(StatusCodes.Status304NotModified);
                return Results.Bytes(cached.Json, "application/json");
            })
            .WithName("Leaderboard")
            .WithMetadata(new SkipTeamValidationAttribute());

        app.MapGet("/progress", async (HttpContext context, IParticipantRepository repository) =>
            {
                var participant = await repository.GetParticipantBy(Bodies.Team(context));
                if (participant is null)
                    return Bodies.Error(StatusCodes.Status401Unauthorized, "Invalid team credentials");
                return Results.Ok(Progress.Build(participant));
            })
            .WithName("Progress");
    }
}
