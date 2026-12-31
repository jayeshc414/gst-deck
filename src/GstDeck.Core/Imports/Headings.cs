namespace GstDeck.Core.Imports;

/// <summary>
/// What a person said about the columns of a client's file. Saved per client. Columns are remembered by heading, so their order can change.
/// In every field list, 0 means "not decided" and 1 means "leave out".
/// </summary>
public class ColumnMapping<T> where T : struct, Enum
{
    public string Sheet { get; set; } = "";
    /// <summary>Counted from 1.</summary>
    public int HeaderRow { get; set; } = 1;
    public Dictionary<string, T> Columns { get; set; } = [];
}

/// <summary>Finds the heading row of a sheet and guesses what its columns are.</summary>
public static class Headings
{
    public static bool Used<T>(T field) where T : struct, Enum => Convert.ToInt32(field) > 1;

    /// <summary>Headings of a row, made unique: "CGST", "CGST (2)".</summary>
    public static List<string> Of(Sheet sheet, int headerRow)
    {
        if (headerRow < 1 || headerRow > sheet.Rows.Count) return [];
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        return sheet.Rows[headerRow - 1].Select((c, i) =>
        {
            var t = Cells.Text(c).Replace("\r", "").Replace('\n', ' ');
            if (t.Length == 0) t = $"Column {i + 1}";
            var n = seen[t] = seen.GetValueOrDefault(t) + 1;
            return n == 1 ? t : $"{t} ({n})";
        }).ToList();
    }

    /// <param name="many">Fields that may come from more than one column, such as amounts.</param>
    public static TMap Suggest<TMap, T>(List<Sheet> sheets, TMap? saved, Func<string, T> guess, Func<T, bool> many) where TMap : ColumnMapping<T>, new() where T : struct, Enum
    {
        if (saved is not null && sheets.FirstOrDefault(s => s.Name == saved.Sheet) is { } same)
        {
            var heads = Of(same, saved.HeaderRow);
            if (saved.Columns.Where(c => Used(c.Value)).All(c => heads.Contains(c.Key)))
                return Fill(new TMap { Sheet = same.Name, HeaderRow = saved.HeaderRow }, heads, saved.Columns, guess, many);
        }
        var best = (Score: -1, Map: new TMap { Sheet = sheets.FirstOrDefault()?.Name ?? "" });
        foreach (var s in sheets)
            for (var row = 1; row <= Math.Min(25, s.Rows.Count); row++)
            {
                var map = Fill(new TMap { Sheet = s.Name, HeaderRow = row }, Of(s, row), null, guess, many);
                var score = map.Columns.Values.Where(Used).Distinct().Count();
                if (score > best.Score) best = (score, map);
            }
        return best.Map;
    }

    public static TMap Fill<TMap, T>(TMap map, List<string> heads, Dictionary<string, T>? saved, Func<string, T> guess, Func<T, bool> many) where TMap : ColumnMapping<T> where T : struct, Enum
    {
        var used = new HashSet<T>();
        foreach (var h in heads)
        {
            if (saved is not null && saved.TryGetValue(h, out var s)) { map.Columns[h] = s; used.Add(s); continue; }
            var f = guess(h);
            if (Used(f) && !many(f) && !used.Add(f)) f = default;
            map.Columns[h] = f;
        }
        return map;
    }

    /// <summary>True when a column that nobody has explained may hold tax.</summary>
    public static bool LooksTax(string heading)
    {
        var k = Cells.HeaderKey(heading);
        return !k.Contains("rate") && !k.Contains("gstin") && !k.Contains("gstno") && (k.Contains("gst") || k.Contains("cess") || k.EndsWith("tax") || k.Contains("taxamount"));
    }
}
