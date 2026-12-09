using WebAPI.API;
using WebAPI.Kata.Puzzles;
using WebAPI.Service;

namespace Tests.Service;

public class ProgressTests
{
    private static int Bulbs(string id)
    {
        var size = PuzzleCatalogue.Find(id)!.Size;
        return size * (size + 1) / 2;
    }

    private static Participant Team(params (string Puzzle, int Correct)[] scores)
    {
        var p = new Participant { Id = "t", TeamName = "t", UserSecret = "s" };
        foreach (var (puzzle, correct) in scores) p.BestCorrect[puzzle] = correct;
        return p;
    }

    private static PuzzleProgress For(TeamProgress progress, string id) =>
        progress.Puzzles.Single(p => p.Id == id);

    [Test]
    public void New_team_is_on_1_1_with_everything_else_locked()
    {
        var progress = Progress.Build(Team());

        Assert.That(progress.TeamName, Is.EqualTo("t"));
        Assert.That(progress.Next, Is.EqualTo("1.1"));
        Assert.That(progress.ShowsUnlocked, Is.False);
        Assert.That(For(progress, "1.1").Status, Is.EqualTo("current"));
        Assert.That(progress.Puzzles.Skip(1).Select(p => p.Status), Is.All.EqualTo("locked"));
        Assert.That(progress.Puzzles.Select(p => p.Percent), Is.All.Null);
    }

    [Test]
    public void Passing_without_full_marks_unlocks_the_next_puzzle()
    {
        var pass = (int)Math.Ceiling(0.8 * Bulbs("1.1"));

        var progress = Progress.Build(Team(("1.1", pass)));

        Assert.That(For(progress, "1.1"), Is.EqualTo(new PuzzleProgress("1.1", "passed", (int)Math.Floor(100.0 * pass / Bulbs("1.1")))));
        Assert.That(For(progress, "1.2").Status, Is.EqualTo("current"));
        Assert.That(For(progress, "1.3").Status, Is.EqualTo("locked"));
        Assert.That(progress.Next, Is.EqualTo("1.2"));
    }

    [Test]
    public void Failed_attempt_shows_percent_but_stays_current()
    {
        var progress = Progress.Build(Team(("1.1", 56)));

        Assert.That(For(progress, "1.1"), Is.EqualTo(new PuzzleProgress("1.1", "current", 41)));
        Assert.That(For(progress, "1.2").Status, Is.EqualTo("locked"));
        Assert.That(progress.Next, Is.EqualTo("1.1"));
    }

    [Test]
    public void All_passed_means_next_is_santa()
    {
        var all = PuzzleCatalogue.All.Select(p => (p.Id, (int)Math.Ceiling(0.8 * Bulbs(p.Id)))).ToArray();

        var progress = Progress.Build(Team(all));

        Assert.That(progress.Puzzles.Select(p => p.Status), Is.All.EqualTo("passed"));
        Assert.That(progress.Next, Is.EqualTo(Ladder.Santa));
    }

    [Test]
    public void Full_marks_on_7_1_unlocks_shows()
    {
        Assert.That(Progress.Build(Team(("7.1", Bulbs("7.1")))).ShowsUnlocked, Is.True);
    }

    [Test]
    public void Passing_7_1_without_full_marks_does_not()
    {
        Assert.That(Progress.Build(Team(("7.1", Bulbs("7.1") - 1))).ShowsUnlocked, Is.False);
    }

    [Test]
    public void Puzzles_are_listed_in_catalogue_order()
    {
        var progress = Progress.Build(Team());

        Assert.That(progress.Puzzles.Select(p => p.Id), Is.EqualTo(PuzzleCatalogue.All.Select(p => p.Id)));
    }

    private static readonly (string, int)[] RoundOne = [("1.1", 136), ("1.2", 136), ("1.3", 136), ("1.4", 136)];

    [Test]
    public void A_team_waiting_at_a_gate_has_the_notice_and_the_next_round_locked()
    {
        var progress = Progress.Build(Team(RoundOne));

        Assert.That(progress.Notice, Is.EqualTo(RoundGates.Notice(1)));
        Assert.That(progress.Next, Is.EqualTo("2.1"));
        Assert.That(For(progress, "1.4").Status, Is.EqualTo("passed"));
        Assert.That(For(progress, "2.1").Status, Is.EqualTo("locked"));
    }

    [Test]
    public void A_team_whose_gate_is_cleared_has_no_notice_and_the_next_round_current()
    {
        var team = Team(RoundOne);
        team.ClearGate(1, DateTimeOffset.UnixEpoch);

        var progress = Progress.Build(team);

        Assert.That(progress.Notice, Is.Null);
        Assert.That(For(progress, "2.1").Status, Is.EqualTo("current"));
    }

    [Test]
    public void A_new_team_has_no_notice() => Assert.That(Progress.Build(Team()).Notice, Is.Null);

    [Test]
    public void A_team_with_two_gates_passed_before_gates_existed_is_told_about_the_puzzle_it_is_waiting_for()
    {
        var progress = Progress.Build(Team([.. RoundOne, ("2.1", 136), ("2.2", 136), ("2.3", 136), ("2.4", 136)]));

        Assert.That(progress.Next, Is.EqualTo("3.1"));
        Assert.That(progress.Notice, Is.EqualTo(RoundGates.Notice(2)));
    }
}
