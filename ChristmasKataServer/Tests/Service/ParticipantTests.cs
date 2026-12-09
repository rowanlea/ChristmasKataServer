using WebAPI.Kata.Puzzles;
using WebAPI.Service;

namespace Tests.Service;

public class ParticipantTests
{
    private static Puzzle P(string id) => PuzzleCatalogue.Find(id)!;
    private static Participant New() => new() { Id = "t", TeamName = "t", UserSecret = "s" };
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 19, 0, 0, TimeSpan.Zero);
    private static readonly string[] Round1 = ["1.1", "1.2", "1.3", "1.4"];

    private static void PassRound1(Participant p, DateTimeOffset at)
    {
        foreach (var id in Round1) p.RecordScore(P(id), 136, at);
    }

    [Test]
    public void RecordScore_keeps_best()
    {
        var p = New();
        p.RecordScore(P("1.1"), 130, T0);
        var update = p.RecordScore(P("1.1"), 120, T0);

        Assert.That(p.BestCorrect["1.1"], Is.EqualTo(130));
        Assert.That(update.BestPoints, Is.EqualTo(Points(130)));
    }

    private static int Points(int correct) => WebAPI.Scoring.Points.For(correct, 136);

    [Test]
    public void RecordScore_reports_unlock_once()
    {
        var p = New();
        Assert.That(p.RecordScore(P("1.1"), 100, T0).Unlocked, Is.Null);
        Assert.That(p.RecordScore(P("1.1"), 120, T0).Unlocked?.Id, Is.EqualTo("1.2"));
        Assert.That(p.RecordScore(P("1.1"), 136, T0).Unlocked, Is.Null);
    }

    [Test]
    public void IsUnlocked_follows_previous_puzzle()
    {
        var p = New();
        Assert.That(p.IsUnlocked(P("1.1")), Is.True);
        Assert.That(p.IsUnlocked(P("1.2")), Is.False);

        p.RecordScore(P("1.1"), 120, T0);

        Assert.That(p.IsUnlocked(P("1.2")), Is.True);
        Assert.That(p.IsUnlocked(P("1.3")), Is.False);
    }

    [Test]
    public void MayShow_needs_full_marks_on_secret_santa()
    {
        var p = New();
        p.RecordScore(P("7.1"), 1175, T0);
        Assert.That(p.MayShow, Is.False);
        p.RecordScore(P("7.1"), 1176, T0);
        Assert.That(p.MayShow, Is.True);
    }

    [Test]
    public void Legacy_document_with_PublicBestCorrect_still_loads()
    {
        var json = """{"id":"t","teamName":"t","BestCorrect":{"1.1":136},"PublicBestCorrect":{"1.1":100}}""";

        var p = Newtonsoft.Json.JsonConvert.DeserializeObject<Participant>(json)!;

        Assert.That(p.BestCorrect["1.1"], Is.EqualTo(136));
    }

    [Test]
    public void Next_round_stays_locked_until_the_gate_is_cleared()
    {
        var p = New();
        PassRound1(p, T0);
        Assert.That(p.IsUnlocked(P("2.1")), Is.False);
        Assert.That(p.WaitingAtGate, Is.EqualTo(1));
        Assert.That(p.Gates["1"].ReachedAt, Is.EqualTo(T0));

        Assert.That(p.ClearGate(1, T0.AddMinutes(3)), Is.True);

        Assert.That(p.IsUnlocked(P("2.1")), Is.True);
        Assert.That(p.WaitingAtGate, Is.Null);
        Assert.That(p.Gates["1"].ClearedAt, Is.EqualTo(T0.AddMinutes(3)));
    }

    [Test]
    public void Passing_a_gate_puzzle_reports_a_notice_and_no_unlock()
    {
        var p = New();
        foreach (var id in Round1[..3]) p.RecordScore(P(id), 136, T0);

        var update = p.RecordScore(P("1.4"), 120, T0);

        Assert.That(update.Unlocked, Is.Null);
        Assert.That(update.Notice, Is.EqualTo(RoundGates.Notice(1)));
        Assert.That(p.BestCorrect["1.4"], Is.EqualTo(120));
    }

    [Test]
    public void Failing_a_gate_puzzle_reports_no_notice_and_records_no_gate()
    {
        var p = New();
        foreach (var id in Round1[..3]) p.RecordScore(P(id), 136, T0);

        var update = p.RecordScore(P("1.4"), 100, T0);

        Assert.That(update.Notice, Is.Null);
        Assert.That(p.Gates, Is.Empty);
        Assert.That(p.WaitingAtGate, Is.Null);
    }

    [Test]
    public void A_better_score_while_waiting_keeps_the_time_reached_and_repeats_the_notice()
    {
        var p = New();
        PassRound1(p, T0);

        var update = p.RecordScore(P("1.4"), 136, T0.AddMinutes(5));

        Assert.That(p.Gates["1"].ReachedAt, Is.EqualTo(T0));
        Assert.That(update.Notice, Is.EqualTo(RoundGates.Notice(1)));
    }

    [Test]
    public void A_cleared_gate_stays_cleared_when_the_gate_puzzle_is_scored_again()
    {
        var p = New();
        PassRound1(p, T0);
        p.ClearGate(1, T0);

        var update = p.RecordScore(P("1.4"), 136, T0.AddMinutes(1));

        Assert.That(p.IsUnlocked(P("2.1")), Is.True);
        Assert.That(update.Notice, Is.Null);
        Assert.That(p.Gates["1"].ClearedAt, Is.EqualTo(T0));
    }

    [Test]
    public void ClearGate_refuses_a_round_the_team_is_not_waiting_at()
    {
        var p = New();
        Assert.That(p.ClearGate(1, T0), Is.False);
        PassRound1(p, T0);
        Assert.That(p.ClearGate(2, T0), Is.False);
        Assert.That(p.ClearGate(7, T0), Is.False);
        Assert.That(p.ClearGate(0, T0), Is.False);
        Assert.That(p.ClearGate(1, T0), Is.True);
        Assert.That(p.ClearGate(1, T0), Is.False);
    }

    [Test]
    public void A_team_that_passed_before_gates_existed_is_waiting_with_no_time_and_can_be_cleared()
    {
        var p = New();
        foreach (var id in Round1) p.BestCorrect[id] = 136;

        Assert.That(p.WaitingAtGate, Is.EqualTo(1));
        Assert.That(p.IsUnlocked(P("2.1")), Is.False);
        Assert.That(p.ClearGate(1, T0), Is.True);
        Assert.That(p.Gates["1"].ReachedAt, Is.Null);
        Assert.That(p.IsUnlocked(P("2.1")), Is.True);
    }

    [Test]
    public void Puzzles_inside_a_round_keep_the_old_rule()
    {
        var p = New();
        var update = p.RecordScore(P("1.1"), 120, T0);

        Assert.That(p.IsUnlocked(P("1.2")), Is.True);
        Assert.That(update.Notice, Is.Null);
        Assert.That(update.Unlocked?.Id, Is.EqualTo("1.2"));
    }

    [Test]
    public void Santa_is_not_a_gate()
    {
        var p = New();
        var update = p.RecordScore(P("7.1"), 1176, T0);

        Assert.That(update.Notice, Is.Null);
        Assert.That(p.Gates, Is.Empty);
    }

    [Test]
    public void Gates_survive_a_round_trip_through_the_stored_document()
    {
        var p = New();
        PassRound1(p, T0);
        p.ClearGate(1, T0.AddMinutes(2));

        var loaded = Newtonsoft.Json.JsonConvert.DeserializeObject<Participant>(
            Newtonsoft.Json.JsonConvert.SerializeObject(p))!;

        Assert.That(loaded.Gates["1"], Is.EqualTo(new Gate(T0, T0.AddMinutes(2))));
        Assert.That(loaded.IsUnlocked(P("2.1")), Is.True);
    }

    private static Participant LegacyThrough(string lastId)
    {
        var p = New();
        foreach (var puzzle in PuzzleCatalogue.All)
        {
            p.BestCorrect[puzzle.Id] = puzzle.Size * (puzzle.Size + 1) / 2;
            if (puzzle.Id == lastId) break;
        }
        return p;
    }

    [Test]
    public void A_team_with_two_gates_passed_before_gates_existed_waits_at_the_one_that_blocks_it()
    {
        var p = LegacyThrough("2.4");

        Assert.That(p.WaitingAtGate, Is.EqualTo(2));
        Assert.That(p.IsUnlocked(P("3.1")), Is.False);
        Assert.That(p.ClearGate(1, T0), Is.False);
        Assert.That(p.ClearGate(2, T0), Is.True);
        Assert.That(p.IsUnlocked(P("3.1")), Is.True);
        Assert.That(p.WaitingAtGate, Is.Null);
    }

    [Test]
    public void A_team_part_way_through_a_round_is_not_waiting_at_an_earlier_gate()
    {
        var p = LegacyThrough("2.2");

        Assert.That(p.WaitingAtGate, Is.Null);
        Assert.That(p.IsUnlocked(P("2.3")), Is.True);
    }

    [Test]
    public void Scoring_an_earlier_gate_puzzle_again_gives_no_notice_for_a_round_long_passed()
    {
        var p = LegacyThrough("2.4");

        var earlier = p.RecordScore(P("1.4"), 136, T0);
        var blocking = p.RecordScore(P("2.4"), 136, T0);

        Assert.That(earlier.Notice, Is.Null);
        Assert.That(blocking.Notice, Is.EqualTo(RoundGates.Notice(2)));
    }
}
