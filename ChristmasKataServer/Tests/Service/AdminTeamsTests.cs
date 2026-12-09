using WebAPI.API;
using WebAPI.Kata.Puzzles;
using WebAPI.Service;

namespace Tests.Service;

public class AdminTeamsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 19, 0, 0, TimeSpan.Zero);

    private static Participant Team(string name) => new() { Id = name, TeamName = name, UserSecret = "s" };

    private static Participant PastRoundOne(string name, DateTimeOffset at)
    {
        var p = Team(name);
        foreach (var puzzle in PuzzleCatalogue.InRound(1)) p.RecordScore(puzzle, 136, at);
        return p;
    }

    [Test]
    public void A_team_with_no_time_reached_is_listed_after_teams_with_one()
    {
        var legacy = Team("a-legacy");
        foreach (var puzzle in PuzzleCatalogue.InRound(1)) legacy.BestCorrect[puzzle.Id] = 136;

        var view = AdminTeams.Build([legacy, PastRoundOne("z", T0.AddMinutes(9)), PastRoundOne("m", T0)]);

        Assert.That(view.Waiting, Is.EqualTo(new[]
        {
            new WaitingTeam("m", 1, "2.1", T0),
            new WaitingTeam("z", 1, "2.1", T0.AddMinutes(9)),
            new WaitingTeam("a-legacy", 1, "2.1", null),
        }));
    }

    [Test]
    public void Teams_that_reached_the_gate_together_are_in_name_order()
    {
        var view = AdminTeams.Build([PastRoundOne("b", T0), PastRoundOne("a", T0)]);

        Assert.That(view.Waiting.Select(w => w.TeamName), Is.EqualTo(new[] { "a", "b" }));
    }

    [Test]
    public void A_team_waiting_at_a_later_gate_shows_that_round_and_its_cleared_rounds()
    {
        var p = PastRoundOne("a", T0);
        p.ClearGate(1, T0);
        foreach (var puzzle in PuzzleCatalogue.InRound(2)) p.RecordScore(puzzle, 136, T0.AddMinutes(20));

        var view = AdminTeams.Build([p]);

        Assert.That(view.Waiting.Single(), Is.EqualTo(new WaitingTeam("a", 2, "3.1", T0.AddMinutes(20))));
        Assert.That(view.Teams.Single().Current, Is.EqualTo("3.1"));
        Assert.That(view.Teams.Single().ClearedRounds, Is.EqualTo(new[] { 1 }));
    }

    [Test]
    public void A_team_that_found_Santa_is_not_waiting()
    {
        var p = Team("a");
        foreach (var puzzle in PuzzleCatalogue.All)
        {
            p.RecordScore(puzzle, puzzle.Size * (puzzle.Size + 1) / 2, T0);
            if (RoundGates.IsGate(puzzle)) p.ClearGate(puzzle.Round, T0);
        }

        var view = AdminTeams.Build([p]);

        Assert.That(view.Waiting, Is.Empty);
        Assert.That(view.Teams.Single(), Has.Property("Current").EqualTo(Ladder.Santa));
        Assert.That(view.Teams.Single().ClearedRounds, Is.EqualTo(new[] { 1, 2, 3, 4, 5, 6 }));
    }

    [Test]
    public void No_teams_gives_two_empty_lists()
    {
        var view = AdminTeams.Build([]);

        Assert.That(view.Waiting, Is.Empty);
        Assert.That(view.Teams, Is.Empty);
    }

    [Test]
    public void A_team_with_two_gates_passed_before_gates_existed_is_listed_once_for_the_gate_that_blocks_it()
    {
        var legacy = Team("a");
        foreach (var puzzle in PuzzleCatalogue.InRound(1).Concat(PuzzleCatalogue.InRound(2)))
            legacy.BestCorrect[puzzle.Id] = 136;

        var view = AdminTeams.Build([legacy]);

        Assert.That(view.Waiting, Is.EqualTo(new[] { new WaitingTeam("a", 2, "3.1", null) }));
    }
}
