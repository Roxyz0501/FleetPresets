using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace FleetPresets;

// Location is the sector code. Destination is localized prose, and the same
// sector codes recur on different maps. AutoRetainer stores global row IDs.
internal sealed class RouteBook
{
    public static readonly RouteBook Empty = new([]);
    public uint[] Maps { get; }
    private readonly Dictionary<uint, string> seas = [];
    private readonly Dictionary<(uint Map, string Code), uint> ids = [];
    private readonly Dictionary<uint, (uint Map, string Label)> sectors = [];

    public static RouteBook Load(IDataManager data)
    {
        var names = new Dictionary<uint, string>();
        var rows = new List<(uint, string, uint, string)>();
        foreach (var row in data.GetExcelSheet<SubmarineExploration>())
        {
            var map = row.Map.RowId;
            if (row.StartingPoint || map == 0 || row.RowId == 0) continue;
            if (!names.TryGetValue(map, out var name))
            {
                if (!row.Map.IsValid) continue;
                names[map] = name = row.Map.Value.Name.ToString();
            }
            rows.Add((map, name, row.RowId, row.Location.ToString()));
        }
        return new(rows);
    }

    public RouteBook(IEnumerable<(uint Map, string Sea, uint Id, string Code)> rows)
    {
        var valid = rows.Where(r => r.Map != 0 && r.Id != 0 && !string.IsNullOrWhiteSpace(r.Sea) &&
            !string.IsNullOrEmpty(r.Code) && r.Code.All(char.IsAsciiLetter))
            .Select(r => (r.Map, r.Sea, r.Id, Code: r.Code.ToUpperInvariant())).ToArray();
        var byCode = valid.ToLookup(r => (r.Map, r.Code));
        var byId = valid.ToLookup(r => r.Id);
        foreach (var row in valid)
        {
            var key = (row.Map, row.Code);
            // Never pick a point by iteration order if the sheet is ambiguous.
            if (byCode[key].Count() != 1 || byId[row.Id].Count() != 1) continue;
            seas[row.Map] = row.Sea;
            ids.Add(key, row.Id);
            sectors.Add(row.Id, (row.Map, row.Code.Length == 1 ? row.Code : $"[{row.Code}]"));
        }
        Maps = seas.Keys.Order().ToArray();
    }

    public string Sea(uint map) => seas.GetValueOrDefault(map, "");
    public string? Describe(uint[] points) => Format(points, true);
    public string ShortCode(uint[] points) => Format(points, false) ?? "";

    private string? Format(uint[] points, bool includeSea)
    {
        if (points is not { Length: >= 1 and <= 5 }) return null;
        uint map = 0;
        var labels = new string[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            if (!sectors.TryGetValue(points[i], out var sector) || (i > 0 && map != sector.Map) ||
                points.AsSpan(0, i).Contains(points[i])) return null;
            map = sector.Map;
            labels[i] = sector.Label;
        }
        return includeSea ? $"{Sea(map)}  {string.Join(" > ", labels)}" : string.Concat(labels);
    }

    public bool TryParse(uint map, string text, out uint[] points)
    {
        points = [];
        if (!seas.ContainsKey(map) || text is not { Length: >= 1 and <= 128 }) return false;
        Span<char> input = stackalloc char[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is >= '！' and <= '～') c = (char)(c - '！' + '!');
            input[i] = char.IsAsciiLetterLower(c) ? char.ToUpperInvariant(c) : c;
        }
        ReadOnlySpan<char> rest = input.Trim();
        Span<uint> route = stackalloc uint[5];
        int count = 0;
        while (!rest.IsEmpty)
        {
            if (count == route.Length) return false;
            if (count > 0 && rest[0] is '→' or '>' or '-' or '/' or ',' or '、')
            {
                rest = rest[(rest.StartsWith("->") ? 2 : 1)..].TrimStart();
                if (rest.IsEmpty) return false;
            }
            // AB always means A then B. Only [AB] refers to the single sector AB.
            string code;
            if (rest[0] == '[')
            {
                int end = rest.IndexOf(']');
                if (end < 3) return false;
                code = rest[1..end].ToString();
                rest = rest[(end + 1)..];
            }
            else
            {
                if (!char.IsAsciiLetterUpper(rest[0])) return false;
                code = rest[0].ToString();
                rest = rest[1..];
            }
            if (!ids.TryGetValue((map, code), out uint id) || route[..count].Contains(id)) return false;
            route[count++] = id;
            rest = rest.TrimStart();
        }
        if (count == 0) return false;
        points = route[..count].ToArray();
        return true;
    }
}
