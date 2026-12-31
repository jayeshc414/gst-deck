using System.Text;
using System.Text.RegularExpressions;

namespace GstDeck.Core.Matching;

/// <summary>Different ways of writing the same invoice number.</summary>
public static partial class DocNumber
{
    public static string Exact(string s) => s.Trim().ToUpperInvariant();

    /// <summary>Letters and digits only, without leading zeros. Separate runs of digits stay apart: "INV/025-07" gives "INV25.7".</summary>
    public static string Normal(string s)
    {
        var sb = new StringBuilder();
        var t = Exact(s);
        for (var i = 0; i < t.Length;)
        {
            if (char.IsAsciiDigit(t[i]))
            {
                var j = i;
                while (j < t.Length && char.IsAsciiDigit(t[j])) j++;
                var run = t[i..j].TrimStart('0');
                if (sb.Length > 0 && char.IsAsciiDigit(sb[^1])) sb.Append('.'); // keep 1/23 apart from 12/3
                sb.Append(run.Length == 0 ? "0" : run);
                i = j;
            }
            else { if (char.IsLetter(t[i])) sb.Append(t[i]); i++; }
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"(?<!\d)(20)?\d{2}\s*[-/]\s*(20)?\d{2}(?!\d)")] private static partial Regex YearRx();
    [GeneratedRegex(@"(?<!\d)(2[0-9])(2[0-9])(?!\d)")] private static partial Regex JoinedYearRx();

    /// <summary>Without a financial year such as 2025-26, 25-26 or 2526.</summary>
    public static string WithoutYear(string s)
    {
        var t = YearRx().Replace(Exact(s), m =>
        {
            var p = m.Value.Split('-', '/');
            return int.Parse(p[1].Trim()) % 100 == (int.Parse(p[0].Trim()) + 1) % 100 ? " " : m.Value;
        });
        t = JoinedYearRx().Replace(t, m => int.Parse(m.Groups[2].Value) == int.Parse(m.Groups[1].Value) + 1 ? " " : m.Value);
        return Normal(t);
    }

    /// <summary>The last run of digits, without leading zeros. Empty when the number has none.</summary>
    public static string Tail(string s)
    {
        var n = WithoutYear(s);
        var end = n.Length;
        while (end > 0 && !char.IsAsciiDigit(n[end - 1])) end--;
        var start = end;
        while (start > 0 && char.IsAsciiDigit(n[start - 1])) start--;
        return n[start..end];
    }

    /// <summary>True when one is probably the other typed in short: "45" for "INV/25-26/0045".</summary>
    public static bool Approximate(string a, string b)
    {
        var (x, y) = (WithoutYear(a), WithoutYear(b));
        if (x.Length == 0 || y.Length == 0) return false;
        if (x == y) return true;
        var (t, u) = (Tail(a), Tail(b));
        return t.Length > 0 && t == u && t != "0" && (x == t || y == u || x.EndsWith(y, StringComparison.Ordinal) || y.EndsWith(x, StringComparison.Ordinal));
    }
}
