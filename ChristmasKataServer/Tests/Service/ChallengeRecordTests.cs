using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WebAPI.Kata;
using WebAPI.Kata.Puzzles;
using WebAPI.Scoring;
using WebAPI.Service;

namespace Tests.Service;

public class ChallengeRecordTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 18, 0, 0, TimeSpan.Zero);
    private readonly Puzzle _puzzle = PuzzleCatalogue.Find("1.1")!;

    private ChallengeRecord Issue() =>
        ChallengeRecord.Issue("team-07", _puzzle, new GeneratedChallenge("SIZE 16\n", new Tree(16)), Now);

    [Test]
    public void Issue_copies_the_challenge()
    {
        var r = Issue();

        Assert.That(Guid.TryParseExact(r.Id, "D", out _), Is.True);
        Assert.That(r.TeamName, Is.EqualTo("team-07"));
        Assert.That(r.Puzzle, Is.EqualTo("1.1"));
        Assert.That(r.Size, Is.EqualTo(16));
        Assert.That(r.Script, Is.EqualTo("SIZE 16\n"));
        Assert.That(r.Expected, Is.EqualTo(new string('K', 136)));
        Assert.That(r.IssuedAt, Is.EqualTo(Now));
        Assert.That(r.ExpiresAt, Is.EqualTo(Now.AddMinutes(5)));
        Assert.That(r.Taken, Is.False);
        Assert.That(r.Attempts, Is.Empty);
    }

    [Test]
    public void Take_claims_an_open_challenge_without_recording_an_attempt()
    {
        var r = Issue();

        Assert.That(r.Take(Now.AddSeconds(30)), Is.EqualTo(TakeOutcome.Ok));
        Assert.That(r.Taken, Is.True);
        Assert.That(r.Attempts, Is.Empty);
    }

    [Test]
    public void Take_when_taken_records_a_duplicate()
    {
        var r = Issue();
        r.Take(Now.AddSeconds(30));

        Assert.That(r.Take(Now.AddSeconds(40)), Is.EqualTo(TakeOutcome.AlreadySubmitted));
        Assert.That(r.Attempts.Single(),
            Is.EqualTo(new Attempt(Now.AddSeconds(40), "duplicate", 40, null, null, null, null)));
    }

    [Test]
    public void Take_again_with_the_same_token_is_Ok_and_records_nothing()
    {
        var r = Issue();

        Assert.That(r.Take(Now, "abc"), Is.EqualTo(TakeOutcome.Ok));
        Assert.That(r.Take(Now.AddSeconds(1), "abc"), Is.EqualTo(TakeOutcome.Ok));
        Assert.That(r.Take(Now.AddSeconds(2), "other"), Is.EqualTo(TakeOutcome.AlreadySubmitted));
        Assert.That(r.Attempts.Select(a => a.Outcome), Is.EqualTo(new[] { "duplicate" }));
    }

    [Test]
    public void A_failed_attempt_forgets_the_take_token()
    {
        var r = Issue();
        r.Take(Now, "abc");
        r.Complete(Now, AttemptOutcome.InvalidImage);
        r.Take(Now, "next");

        Assert.That(r.Take(Now, "abc"), Is.EqualTo(TakeOutcome.AlreadySubmitted));
    }

    [Test]
    public void Take_at_expiry_records_expired_and_leaves_the_challenge_untaken()
    {
        var r = Issue();

        Assert.That(r.Take(Now.AddMinutes(5)), Is.EqualTo(TakeOutcome.Expired));
        Assert.That(r.Taken, Is.False);
        Assert.That(r.Attempts.Single().Outcome, Is.EqualTo("expired"));
        Assert.That(r.Attempts.Single().SecondsAfterIssue, Is.EqualTo(300));
    }

    [Test]
    public void Take_two_hours_after_expiry_is_still_Expired() =>
        Assert.That(Issue().Take(Now.AddHours(2)), Is.EqualTo(TakeOutcome.Expired));

    [Test]
    public void Taken_wins_over_expired()
    {
        var r = Issue();
        r.Take(Now);

        Assert.That(r.Take(Now.AddMinutes(6)), Is.EqualTo(TakeOutcome.AlreadySubmitted));
    }

    [Test]
    public void Complete_scored_records_the_result_and_keeps_the_challenge_taken()
    {
        var r = Issue();
        r.Take(Now.AddSeconds(12));
        var line = new string('K', 135) + "R";

        r.Complete(Now.AddSeconds(12), AttemptOutcome.Scored, line, 135);

        Assert.That(r.Taken, Is.True);
        Assert.That(r.Attempts.Single(),
            Is.EqualTo(new Attempt(Now.AddSeconds(12), "scored", 12, line, 135, 136, Points.For(135, 136))));
    }

    [TestCase(AttemptOutcome.InvalidImage)]
    [TestCase(AttemptOutcome.Error)]
    public void Complete_with_a_failure_frees_the_challenge(string outcome)
    {
        var r = Issue();
        r.Take(Now);

        r.Complete(Now, outcome);

        Assert.That(r.Taken, Is.False);
        Assert.That(r.Attempts.Single(), Is.EqualTo(new Attempt(Now, outcome, 0, null, null, null, null)));
        Assert.That(r.Take(Now), Is.EqualTo(TakeOutcome.Ok));
    }

    [Test]
    public void Serialises_with_the_documented_field_names_and_round_trips()
    {
        var r = Issue();
        r.Take(Now);
        r.Complete(Now.AddSeconds(3), AttemptOutcome.Scored, new string('K', 136), 136);
        r.ETag = "\"abc\"";

        var json = JObject.FromObject(r);

        Assert.That(json.Properties().Select(p => p.Name), Is.EquivalentTo(new[]
        {
            "id", "teamName", "puzzle", "size", "script", "expected",
            "issuedAt", "expiresAt", "taken", "takeToken", "attempts", "_etag",
        }));
        Assert.That(((JObject)json["attempts"]![0]!).Properties().Select(p => p.Name),
            Is.EquivalentTo(new[] { "at", "outcome", "secondsAfterIssue", "submitted", "correct", "bulbCount", "points" }));

        var back = json.ToObject<ChallengeRecord>()!;
        Assert.That(back.Id, Is.EqualTo(r.Id));
        Assert.That(back.IssuedAt, Is.EqualTo(r.IssuedAt));
        Assert.That(back.Taken, Is.True);
        Assert.That(back.Attempts, Is.EqualTo(r.Attempts));
        Assert.That(back.ETag, Is.EqualTo("\"abc\""));
    }

    [TestCase("5.1")]
    [TestCase("7.1")]
    public void Largest_scripts_fit_in_a_Cosmos_item(string puzzleId)
    {
        var puzzle = PuzzleCatalogue.Find(puzzleId)!;
        var generated = new ChallengeGenerator().Generate(puzzle, new Random(1));

        var r = ChallengeRecord.Issue("team-07", puzzle, generated, Now);

        var bytes = System.Text.Encoding.UTF8.GetByteCount(JsonConvert.SerializeObject(r));
        Assert.That(bytes, Is.LessThan(500_000));
    }
}
