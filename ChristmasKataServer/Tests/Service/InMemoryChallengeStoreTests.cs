using Microsoft.Extensions.Time.Testing;
using WebAPI.Kata;
using WebAPI.Kata.Puzzles;
using WebAPI.Service;

namespace Tests.Service;

public class InMemoryChallengeStoreTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 10, 18, 0, 0, TimeSpan.Zero));
    private InMemoryChallengeStore _store = null!;
    private readonly Puzzle _puzzle = PuzzleCatalogue.Find("1.1")!;

    [SetUp]
    public void SetUp() => _store = new InMemoryChallengeStore(_time);

    private Task<ChallengeRecord> Issue(string team) =>
        _store.Issue(team, _puzzle, new GeneratedChallenge("SIZE 16", new Tree(16)));

    private async Task<TakeOutcome> Take(ChallengeRecord c, string team) =>
        (await _store.Take(Guid.Parse(c.Id), team)).Outcome;

    [Test]
    public async Task Take_returns_the_challenge_once()
    {
        var c = await Issue("a");
        var (outcome, taken) = await _store.Take(Guid.Parse(c.Id), "a");

        Assert.That(outcome, Is.EqualTo(TakeOutcome.Ok));
        Assert.That(taken!.Id, Is.EqualTo(c.Id));
        Assert.That(c.ExpiresAt, Is.EqualTo(_time.GetUtcNow() + TimeSpan.FromMinutes(5)));
    }

    [Test]
    public async Task Expired_challenge_stays_Expired_after_another_team_issues()
    {
        var c = await Issue("a");
        _time.Advance(TimeSpan.FromMinutes(6));
        await Issue("b");

        Assert.That(await Take(c, "a"), Is.EqualTo(TakeOutcome.Expired));
    }

    [Test]
    public async Task Take_twice_is_AlreadySubmitted()
    {
        var c = await Issue("a");
        await Take(c, "a");

        Assert.That(await Take(c, "a"), Is.EqualTo(TakeOutcome.AlreadySubmitted));
    }

    [Test]
    public async Task Take_by_other_team_is_NotFound()
    {
        var c = await Issue("a");

        Assert.That(await Take(c, "b"), Is.EqualTo(TakeOutcome.NotFound));
        Assert.That(await Take(c, "a"), Is.EqualTo(TakeOutcome.Ok));
    }

    [Test]
    public async Task Take_by_other_team_records_nothing()
    {
        var c = await Issue("a");
        await Take(c, "b");

        Assert.That(_store.Find(Guid.Parse(c.Id))!.Attempts, Is.Empty);
    }

    [Test]
    public async Task Take_unknown_is_NotFound() =>
        Assert.That((await _store.Take(Guid.NewGuid(), "a")).Outcome, Is.EqualTo(TakeOutcome.NotFound));

    [Test]
    public async Task Take_after_5_minutes_is_Expired()
    {
        var c = await Issue("a");
        _time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));

        Assert.That(await Take(c, "a"), Is.EqualTo(TakeOutcome.Expired));
    }

    [Test]
    public async Task Concurrent_take_succeeds_once()
    {
        var c = await Issue("a");

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 50)
            .Select(_ => Task.Run(() => _store.Take(Guid.Parse(c.Id), "a"))));

        Assert.That(outcomes.Count(o => o.Outcome == TakeOutcome.Ok), Is.EqualTo(1));
        Assert.That(_store.Find(Guid.Parse(c.Id))!.Attempts.Count(a => a.Outcome == "duplicate"), Is.EqualTo(49));
    }

    [Test]
    public async Task Complete_records_the_attempt()
    {
        var c = await Issue("a");
        await Take(c, "a");

        await _store.Complete(Guid.Parse(c.Id), "a", AttemptOutcome.InvalidImage);

        Assert.That(_store.Find(Guid.Parse(c.Id))!.Attempts.Single().Outcome, Is.EqualTo("invalid-image"));
        Assert.That(await Take(c, "a"), Is.EqualTo(TakeOutcome.Ok));
    }
}
