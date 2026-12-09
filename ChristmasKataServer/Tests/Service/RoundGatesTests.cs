using WebAPI.Kata.Puzzles;
using WebAPI.Service;

namespace Tests.Service;

public class RoundGatesTests
{
    [TestCase("1.4", true)]
    [TestCase("2.4", true)]
    [TestCase("3.4", true)]
    [TestCase("4.4", true)]
    [TestCase("5.3", true)]
    [TestCase("6.3", true)]
    [TestCase("1.1", false)]
    [TestCase("5.2", false)]
    [TestCase("7.1", false)]
    public void IsGate_is_the_last_puzzle_of_rounds_1_to_6(string id, bool expected) =>
        Assert.That(RoundGates.IsGate(PuzzleCatalogue.Find(id)!), Is.EqualTo(expected));

    [Test]
    public void Notice_names_the_round_and_the_next_puzzle() =>
        Assert.That(RoundGates.Notice(1),
            Is.EqualTo("Round 1 done. Explain your solution to an organiser to unlock 2.1."));

    [TestCase(1, "2.1")]
    [TestCase(6, "7.1")]
    public void After_is_the_first_puzzle_of_the_next_round(int round, string expected) =>
        Assert.That(RoundGates.After(round)?.Id, Is.EqualTo(expected));

    [TestCase(0)]
    [TestCase(7)]
    [TestCase(8)]
    [TestCase(-1)]
    public void After_is_null_outside_rounds_1_to_6(int round) =>
        Assert.That(RoundGates.After(round), Is.Null);
}
