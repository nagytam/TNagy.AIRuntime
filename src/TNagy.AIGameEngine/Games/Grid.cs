namespace TNagy.AIGameEngine.Games;

/// <summary>Helpers for rectangular boards. Cell 0 is the top left one; row 0 is the top row.</summary>
internal static class Grid
{
    public static readonly (int X, int Y)[] Orthogonal = [(1, 0), (-1, 0), (0, 1), (0, -1)];
    public static readonly (int X, int Y)[] Diagonal = [(1, 1), (1, -1), (-1, 1), (-1, -1)];
    public static readonly (int X, int Y)[] All = [.. Orthogonal, .. Diagonal];

    /// <summary>The cell a step away, or -1 when that leaves the board.</summary>
    public static int Step(int cell, int x, int y, int width, int height)
    {
        var newX = cell % width + x;
        var newY = cell / width + y;
        return newX >= 0 && newX < width && newY >= 0 && newY < height ? newY * width + newX : -1;
    }

    /// <summary>A coordinate such as D4: a column letter from the left and a row number from the bottom.</summary>
    public static string Name(int cell, int width, int height) => $"{(char)('a' + cell % width)}{height - cell / width}";

    /// <summary>A stone of one of the two sides, or an empty cell. The first side's stone is drawn as given.</summary>
    public static BoardCell Stone(string name, char value, char first, char second, string firstText, string secondText, string firstName, string secondName)
    {
        if (value == first)
        {
            return new(name, value.ToString(), firstText, Side.First, $"{name}, {firstName}");
        }

        return value == second
            ? new(name, value.ToString(), secondText, Side.Second, $"{name}, {secondName}")
            : new(name, ".", string.Empty, null, name);
    }
}
