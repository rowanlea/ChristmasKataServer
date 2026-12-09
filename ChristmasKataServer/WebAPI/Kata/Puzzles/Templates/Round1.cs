namespace WebAPI.Kata.Puzzles.Templates;

internal static class Round1
{
    public static string P11(Random rng)
    {
        var b = new ScriptBuilder().Size(Paint.Size);
        Paint.HalfLit(b, rng);
        return b.ToString();
    }

    private const int RowBulbs = 58;

    public static string P12(Random rng)
    {
        var fill = Paint.Colour(rng);
        var b = new ScriptBuilder().Size(Paint.Size).Line($"FILL {fill}");
        // Rows in another colour over a little under half the tree, so a program without ROW
        // and a program without FILL both fall well short.
        var rows = Enumerable.Range(4, Paint.Size - 4).ToList();
        Paint.Shuffle(rng, rows);
        var lines = new List<string>();
        for (var painted = 0; painted < RowBulbs; painted += rows[lines.Count - 1] + 1)
            lines.Add($"ROW {rows[lines.Count]} {Paint.ColourOtherThan(rng, [fill])}");
        for (var i = rng.Next(8, 15); i > 0; i--) lines.Add(Paint.SetText(rng));
        Paint.Shuffle(rng, lines);
        foreach (var line in lines) b.Line(line);
        return b.ToString();
    }

    public static string P13(Random rng)
    {
        var b = new ScriptBuilder().Size(Paint.Size);
        Paint.HalfLit(b, rng);
        return b.Line("ROTATE").ToString();
    }

    public static string P14(Random rng)
    {
        var b = new ScriptBuilder().Size(Paint.Size);
        Paint.HalfLit(b, rng);
        for (var i = rng.Next(3, 6); i > 0; i--)
        {
            var row = 2 * rng.Next(1, Paint.Size / 2);
            Paint.Set(b, (row, row / 2), Paint.Colour(rng));
        }
        return b.Line("MIRROR").ToString();
    }
}
