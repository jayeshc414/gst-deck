using System.Globalization;

namespace GstDeck.Core;

public enum FilerType { Monthly, Quarterly }
public enum ReturnType { Gstr1, Gstr3b, Pmt06, Iff, Gstr2b }
/// <summary>Where a client's GSTR-1 is prepared: with a file for the GST portal, or with sales entries for TallyPrime.</summary>
public enum FilingRoute { GstPortal, TallyPrime }

/// <summary>A tax period: one month, or one quarter for quarterly filers.</summary>
public readonly record struct TaxPeriod(DateOnly Start, FilerType Filer)
{
    public static TaxPeriod For(DateOnly anyDay, FilerType filer)
    {
        var m = filer == FilerType.Monthly ? anyDay.Month : (anyDay.Month - 1) / 3 * 3 + 1;
        return new(new DateOnly(anyDay.Year, m, 1), filer);
    }

    public int Months => Filer == FilerType.Monthly ? 1 : 3;
    public DateOnly End => Start.AddMonths(Months).AddDays(-1);
    public DateOnly LastMonth => Start.AddMonths(Months - 1);
    public bool Contains(DateOnly d) => d >= Start && d <= End;
    public TaxPeriod Next => For(Start.AddMonths(Months), Filer);
    public TaxPeriod Previous => For(Start.AddDays(-1), Filer);
    public string Label => Months == 1
        ? Start.ToString("MMM yyyy", CultureInfo.InvariantCulture)
        : $"{Start.ToString("MMM", CultureInfo.InvariantCulture)} to {LastMonth.ToString("MMM yyyy", CultureInfo.InvariantCulture)}";
    /// <summary>Folder and sort key: 2026-04 or 2026-04_2026-06.</summary>
    public string Key => Months == 1 ? $"{Start:yyyy-MM}" : $"{Start:yyyy-MM}_{LastMonth:yyyy-MM}";
}

public static class Fy
{
    /// <summary>The year the financial year starts in: April 2025 to March 2026 gives 2025.</summary>
    public static int StartYear(DateOnly d) => d.Month >= 4 ? d.Year : d.Year - 1;
    public static DateOnly End(DateOnly d) => new(StartYear(d) + 1, 3, 31);
    public static string Label(DateOnly d) => $"{StartYear(d)}-{(StartYear(d) + 1) % 100:00}";
}

public static class Money
{
    public static readonly CultureInfo India = CultureInfo.GetCultureInfo("en-IN");
    public static decimal Round(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
    /// <summary>The same text for 18, 18.0 and 18.00, on any computer. Use it wherever a stored value is compared as text, because a database may add or drop zeros.</summary>
    public static string Key(decimal? v) => v?.ToString("0.######", CultureInfo.InvariantCulture) ?? "";
    /// <summary>Indian digit grouping, for example 75,20,440.68. Does not rely on the computer's settings.</summary>
    public static string Show(decimal v)
    {
        var s = Math.Abs(Round(v)).ToString("0.00", CultureInfo.InvariantCulture);
        var whole = s[..^3];
        var tail = whole.Length > 3 ? whole[^3..] : whole;
        for (var rest = whole.Length > 3 ? whole[..^3] : ""; rest.Length > 0; rest = rest.Length > 2 ? rest[..^2] : "")
            tail = (rest.Length > 2 ? rest[^2..] : rest) + "," + tail;
        return (Round(v) < 0 ? "-" : "") + tail + s[^3..];
    }
}
