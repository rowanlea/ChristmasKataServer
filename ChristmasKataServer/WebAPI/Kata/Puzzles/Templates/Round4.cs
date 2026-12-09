namespace WebAPI.Kata.Puzzles.Templates;

internal static class Round4
{
    public static string P41(Random rng)
    {
        var b = new ScriptBuilder().Size(Paint.Size);
        foreach (var cell in Paint.DistinctCells(rng, rng.Next(3, 7))) Paint.Set(b, cell, Paint.Colour(rng));
        var colour = Paint.Colour(rng);
        for (var run = rng.Next(6, 9); run > 0; run--)
        {
            var lit = colour;
            b.Repeat(rng.Next(9, 15), body => body.Line($"SEQUENCE {lit}"));
            colour = Paint.ColourOtherThan(rng, [colour]);
        }
        return b.ToString();
    }

    public static string P42(Random rng)
    {
        var b = new ScriptBuilder().Size(Paint.Size);
        Paint.DenseSets(b, rng);
        int laps;
        do laps = rng.Next(20, 201);
        while (laps % 136 == 0);
        return b.Repeat(laps, body => body.Line("CHASE")).ToString();
    }

    public static string P43(Random rng)
    {
        var b = new ScriptBuilder().Size(Paint.Size);
        // Each FALL empties the top two rows and both edges, so the tree is repainted between
        // falls. Random colours make a fall that lands one place off show up on every bulb.
        Paint.DenseSets(b, rng);
        for (var block = 2; block > 0; block--)
        {
            b.Repeat(rng.Next(1, 3), body => body.Line("FALL"));
            for (var i = rng.Next(3, 6); i > 0; i--) b.Line($"ROW {rng.Next(1, 9)} {Paint.Colour(rng)}");
            for (var i = rng.Next(4, 9); i > 0; i--) Paint.SetLine(b, rng);
        }
        return b.ToString();
    }

    public static string P44(Random rng)
    {
        var b = new ScriptBuilder().Size(Paint.Size);
        Paint.DenseSets(b, rng);
        var steps = new string[rng.Next(6, 11)];
        for (var i = 0; i < steps.Length; i++) steps[i] = RandomStep(rng, steps[..i]);
        var rotate = rng.Next(steps.Length - 1);
        steps[rotate] = "ROTATE";
        steps[rng.Next(rotate + 1, steps.Length)] = ChaseBlock(rng);
        foreach (var step in steps) b.Line(step);
        return b.ToString();
    }

    private static string ChaseBlock(Random rng) => $"REPEAT {rng.Next(20, 121)}\nCHASE\nEND";

    private static string RandomStep(Random rng, string[] before)
    {
        // No SEQUENCE: on a tree this full it lights a bulb or two, so a program without it would still pass.
        var step = rng.Next(4) switch
        {
            0 => ChaseBlock(rng),
            1 => "FALL",
            2 => "ROTATE",
            _ => "MIRROR",
        };
        return step == "FALL" && before.Count(s => s == "FALL") >= 2 ? ChaseBlock(rng) : step;
    }
}
