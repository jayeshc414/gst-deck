using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ExcelDataReader;

namespace GstDeck.Core.Imports;

public sealed record Sheet(string Name, List<object?[]> Rows);

/// <summary>Reads .xlsx, .xls and .csv into plain cells.</summary>
public static partial class Cells
{
    static Cells() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static List<Sheet> ReadWorkbook(Stream s, string fileName)
    {
        var csv = fileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
        try
        {
            using var r = csv
                ? ExcelReaderFactory.CreateCsvReader(s, new ExcelReaderConfiguration { FallbackEncoding = Encoding.GetEncoding(1252), LeaveOpen = true })
                : ExcelReaderFactory.CreateReader(s, new ExcelReaderConfiguration { LeaveOpen = true });
            var sheets = new List<Sheet>();
            do
            {
                var rows = new List<object?[]>();
                while (r.Read())
                {
                    var row = new object?[r.FieldCount];
                    for (var i = 0; i < row.Length; i++)
                        row[i] = r.GetCellError(i) is { } err ? new CellError(err.ToString()) : r.GetValue(i);
                    rows.Add(row);
                }
                sheets.Add(new Sheet(csv ? "" : r.Name, rows));
            } while (r.NextResult());
            return sheets;
        }
        catch (Exception e) when (e is ExcelDataReader.Exceptions.ExcelReaderException or InvalidDataException or ArgumentException or IndexOutOfRangeException or System.Xml.XmlException)
        {
            throw new ImportException($"\"{fileName}\" could not be opened as {(csv ? "a CSV" : "an Excel")} file. Open it, save it again and retry. If it has a password, remove it first.");
        }
    }

    public sealed record CellError(string Name) { public override string ToString() => "#" + Name; }

    public static string Text(object? v) => v switch
    {
        null => "",
        string s => s.Replace('\u00a0', ' ').Trim(),
        double d => d == Math.Floor(d) && Math.Abs(d) < 1e15 ? d.ToString("0", CultureInfo.InvariantCulture) : d.ToString("0.##########", CultureInfo.InvariantCulture),
        DateTime t => t.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim() ?? "",
    };

    /// <summary>Reads an amount. Blank gives 0. Returns false when there is text that is not a number.</summary>
    /// <param name="creditIsPlus">For sales. In purchases a credit reduces the amount.</param>
    public static bool TryAmount(object? v, out decimal amount, bool creditIsPlus = false)
    {
        amount = 0;
        if (v is double d) { if (double.IsNaN(d) || Math.Abs(d) > 1e15) return false; amount = Money.Round((decimal)d); return true; }
        if (v is int n) { amount = n; return true; }
        if (v is DateTime or CellError or bool) return false;
        var s = Text(v).Replace(",", "").Replace("₹", "").Replace(" ", "");
        if (s.StartsWith("Rs.", StringComparison.OrdinalIgnoreCase)) s = s[3..];
        if (s.Length == 0 || s == "-") return true;
        var neg = false;
        if (s.StartsWith('(') && s.EndsWith(')')) { neg = true; s = s[1..^1]; }
        // Tally exports "1,200.00 Dr" and "50.00 Cr".
        if (s.EndsWith("Dr", StringComparison.OrdinalIgnoreCase)) { if (creditIsPlus) neg = !neg; s = s[..^2]; }
        else if (s.EndsWith("Cr", StringComparison.OrdinalIgnoreCase)) { if (!creditIsPlus) neg = !neg; s = s[..^2]; }
        if (!decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount)) { amount = 0; return false; }
        amount = Money.Round(neg ? -amount : amount);
        return true;
    }

    private static readonly string[] DateShapes =
    [
        "d-M-yyyy", "d/M/yyyy", "d.M.yyyy", "d-M-yy", "d/M/yy", "d.M.yy", "yyyy-M-d", "yyyy/M/d", "yyyyMMdd",
        "d-MMM-yyyy", "d-MMM-yy", "d MMM yyyy", "d MMM yy", "d/MMM/yyyy", "d-MMMM-yyyy", "d MMMM yyyy", "dd-MM-yyyy HH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss",
    ];

    /// <summary>Reads a date, day first as used in India. Null when blank or not a date.</summary>
    public static DateOnly? Date(object? v)
    {
        if (v is DateTime t) return DateOnly.FromDateTime(t);
        if (v is double n && n is > 36526 and < 73050) return DateOnly.FromDateTime(DateTime.FromOADate(n)); // Excel serial, 2000 to 2099
        var s = Text(v);
        if (s.Length < 6) return null;
        return DateTime.TryParseExact(s, DateShapes, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year is >= 2000 and < 2100
            ? DateOnly.FromDateTime(d) : null;
    }

    [GeneratedRegex(@"^\W*((grand|sub|net|page|month|monthly|overall)[\s-]*)?totals?\b\D*$", RegexOptions.IgnoreCase)] private static partial Regex TotalRx();
    /// <summary>"Total", "Grand Total:" and the like. In many lists it stands in the column of the invoice number.</summary>
    public static bool SaysTotal(string s) => TotalRx().IsMatch(s);

    public static string HeaderKey(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
