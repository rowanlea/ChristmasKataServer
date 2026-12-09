using WebAPI.Kata.Puzzles;
using WebAPI.Service;

namespace Tests.Service;

public class InMemoryRepositoryTests
{
    [Test]
    public async Task Concurrent_record_keeps_best()
    {
        var repo = new ParticipantRepository();
        await repo.Create("team");
        var puzzle = PuzzleCatalogue.Find("1.1")!;

        await Task.WhenAll(Enumerable.Range(1, 50)
            .Select(n => Task.Run(() => repo.RecordScore("team", puzzle, n))));

        var p = await repo.GetParticipantBy("team");
        Assert.That(p!.BestCorrect["1.1"], Is.EqualTo(50));
    }

    [Test]
    public async Task SaveShow_replaces_and_reports_first()
    {
        var repo = new ParticipantRepository();
        await repo.Create("team");
        var at = new DateTimeOffset(2026, 12, 10, 19, 0, 0, TimeSpan.Zero);

        var first = await repo.SaveShow("team", new Show(["A"], at));
        var second = await repo.SaveShow("team", new Show(["B"], at.AddMinutes(1)));

        Assert.That(first, Is.True);
        Assert.That(second, Is.False);
        Assert.That((await repo.GetParticipantBy("team"))!.Show!.Frames, Is.EqualTo(new[] { "B" }));
    }

    [Test]
    public async Task Reads_are_snapshots_safe_against_concurrent_writes()
    {
        var repo = new ParticipantRepository();
        await repo.Create("team");
        var (held, _) = await repo.RecordScore("team", PuzzleCatalogue.All[0], 1);
        var heldCount = held.BestCorrect.Count;
        var done = false;

        var reader = Task.Run(async () =>
        {
            while (!Volatile.Read(ref done))
                foreach (var p in await repo.GetAllParticipants())
                    foreach (var _ in p.BestCorrect) { }
        });
        var writers = Task.WhenAll(Enumerable.Range(0, 4).Select(w => Task.Run(async () =>
        {
            for (var i = 0; i < 200; i++)
                foreach (var puzzle in PuzzleCatalogue.All)
                    await repo.RecordScore("team", puzzle, i + w);
        })));

        await writers;
        Volatile.Write(ref done, true);
        await reader;

        Assert.That(held.BestCorrect.Count, Is.EqualTo(heldCount));
        Assert.That(held.BestCorrect["1.1"], Is.EqualTo(1));
        var now = await repo.GetParticipantBy("team");
        Assert.That(now!.BestCorrect.Count, Is.EqualTo(PuzzleCatalogue.All.Count));
    }

    [Test]
    public async Task Create_on_a_taken_name_returns_null_and_keeps_the_first_secret()
    {
        var repo = new ParticipantRepository();
        var first = await repo.Create("team");

        var second = await repo.Create("team");

        Assert.That(second, Is.Null);
        Assert.That(await repo.ParticipantExists("team", first!), Is.True);
    }

    [Test]
    public async Task Scores_carry_best_scores_but_not_shows()
    {
        var repo = new ParticipantRepository();
        await repo.Create("team");
        await repo.RecordScore("team", PuzzleCatalogue.Find("1.1")!, 120);
        await repo.RecordScore("team", PuzzleCatalogue.Find("1.1")!, 136);
        await repo.SaveShow("team", new Show(["A"], DateTimeOffset.UnixEpoch));

        var score = (await repo.GetScores()).Single();

        Assert.That(score.TeamName, Is.EqualTo("team"));
        Assert.That(score.BestCorrect["1.1"], Is.EqualTo(136));
        Assert.That(score.Show, Is.Null);
        Assert.That(score.UserSecret, Is.Empty);
    }

    private static readonly DateTimeOffset Start = new(2026, 12, 10, 19, 0, 0, TimeSpan.Zero);

    private static async Task<ParticipantRepository> TeamPastRoundOne(TimeProvider? time = null)
    {
        var repo = new ParticipantRepository(time);
        await repo.Create("team");
        foreach (var puzzle in PuzzleCatalogue.InRound(1)) await repo.RecordScore("team", puzzle, 136);
        return repo;
    }

    [Test]
    public async Task ClearGate_unlocks_the_next_round_once()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Start);
        var repo = await TeamPastRoundOne(time);
        time.Advance(TimeSpan.FromMinutes(4));

        Assert.That(await repo.ClearGate("team", 1), Is.True);

        var team = (await repo.GetParticipantBy("team"))!;
        Assert.That(team.IsUnlocked(PuzzleCatalogue.Find("2.1")!), Is.True);
        Assert.That(team.Gates["1"], Is.EqualTo(new Gate(Start, Start.AddMinutes(4))));
        Assert.That(await repo.ClearGate("team", 1), Is.False);
    }

    [Test]
    public async Task ClearGate_is_false_for_an_unknown_team()
    {
        var repo = new ParticipantRepository();

        Assert.That(await repo.ClearGate("nobody", 1), Is.False);
    }

    [Test]
    public async Task Scores_carry_gates()
    {
        var repo = await TeamPastRoundOne();

        var team = (await repo.GetScores()).Single();

        Assert.That(team.WaitingAtGate, Is.EqualTo(1));
        Assert.That(team.UserSecret, Is.Empty);
    }

    [Test]
    public async Task A_snapshot_does_not_share_gates_with_the_stored_team()
    {
        var repo = await TeamPastRoundOne();

        var snapshot = (await repo.GetParticipantBy("team"))!;
        snapshot.ClearGate(1, Start);
        var scores = (await repo.GetScores()).Single();
        scores.ClearGate(1, Start);

        Assert.That((await repo.GetParticipantBy("team"))!.WaitingAtGate, Is.EqualTo(1));
    }

    [Test]
    public async Task Simultaneous_clears_have_one_winner()
    {
        var repo = await TeamPastRoundOne();

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => repo.ClearGate("team", 1))));

        Assert.That(results.Count(cleared => cleared), Is.EqualTo(1));
    }
}
