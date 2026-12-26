using FleetPresets;

internal static class RouteBookTests
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("Route book: " + name);
            checks++;
        }

        // Deliberately non-alphabetic IDs and unsorted maps, with repeated sector codes.
        var book = new RouteBook([
            (8, "Outer", 56, "O"), (8, "Outer", 41, "J"),
            (1, "Inner", 15, "O"), (1, "Inner", 10, "J"), (1, "Inner", 8, "A"),
            (1, "Inner", 7, "B"), (1, "Inner", 6, "C"), (1, "Inner", 5, "D"),
            (1, "Inner", 99, "AA"), (1, "Inner", 98, "AB"),
            (0, "Reserved", 2, "A"), (3, "Origin", 0, "X"), (4, "Empty", 9, ""),
            (6, "Ambiguous", 20, "O"), (6, "Ambiguous", 21, "o"),
            (7, "Duplicate", 17, "R"), (8, "Outer", 17, "B")
        ]);
        Check(book.Maps.SequenceEqual(new uint[] { 1, 8 }), "maps");
        Check(book.Sea(8) == "Outer" && book.Sea(2) == "", "map names");
        Check(book.Describe([15, 10]) == "Inner  O > J", "ordered description");
        Check(book.Describe([10, 15]) == "Inner  J > O", "reverse order");
        Check(book.Describe([56, 41]) == "Outer  O > J", "map scope");
        Check(book.Describe([15, 99, 10]) == "Inner  O > [AA] > J", "bracketed description");
        Check(book.ShortCode([15, 99, 10]) == "O[AA]J", "short code");
        Check(book.ShortCode([8, 7]) == "AB" && book.ShortCode([98]) == "[AB]", "disambiguation");

        void Parse(uint map, string text, params uint[] expected)
        {
            Check(book.TryParse(map, text, out var result) && result.SequenceEqual(expected), text);
        }
        foreach (string input in new[] { "OJ", "oj", "Ｏｊ", "　Ｏ　Ｊ　", "o J", "O→J", "o->j", "O - J", "O > J",
            "Ｏ－Ｊ", "O ／ J", "O、J", "O, J", "Ｏ　－＞　ｊ" })
            Parse(1, input, 15, 10);
        Parse(8, "OJ", 56, 41);
        Parse(1, "JO", 10, 15);
        Parse(1, "AB", 8, 7);
        Parse(1, "[AB]", 98);
        Parse(1, "o［Ａａ］j", 15, 99, 10);
        Parse(1, "O → [AA] → J", 15, 99, 10);
        Parse(1, "J[AB][AA]OD", 10, 98, 99, 15, 5);

        void Invalid(uint map, string text) =>
            Check(!book.TryParse(map, text, out var result) && result.Length == 0, "reject " + text);
        foreach (var input in new[] { "", "   ", "0J", "OX", "OO", "O > j > ｏ", "[AB][ab]", "AA",
            "OJO", "O-J-", "-OJ", "O,,J", "O--J", "O > > J", "O←J", "O- >J", "O→", ">O",
            "[]", "[A]", "[AA", "AA]", "[A A]", "[A-B]", "[XY]", "[[AB]]", "[AB]]", "A[B]",
            "OJABCD", "O J A B C [AB]", "O\0J", new string(' ', 129) + "O" })
            Invalid(1, input);
        Invalid(2, "OJ");
        Invalid(6, "O");
        Invalid(8, "B");
        Invalid(8, "[AB]");
        foreach (var invalid in new uint[][] { [], [0], [17], [20], [21], [15, 41], [15, 15], [15, 10, 8, 7, 6, 5] })
            Check(book.Describe(invalid) == null && book.ShortCode(invalid) == "", "reject invalid ID sequence");
        Check(RouteBook.Empty.Maps.Length == 0 && !RouteBook.Empty.TryParse(1, "OJ", out _) &&
            RouteBook.Empty.Describe([15, 10]) == null, "empty catalog");

        uint[] all = [15, 10, 8, 7, 6, 5, 99, 98];
        foreach (var a in all)
        foreach (var b in all.Where(id => id != a))
        foreach (var c in all.Where(id => id != a && id != b))
            Parse(1, book.ShortCode([a, b, c]), a, b, c);
        Console.WriteLine($"Route book: {checks} checks.");
        return checks;
    }
}
