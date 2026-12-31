using System.Text.RegularExpressions;

namespace GstDeck.Core;

/// <summary>GSTIN format and check digit.</summary>
public static partial class Gstin
{
    private const string Chars = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    [GeneratedRegex("^[0-9]{2}[0-9A-Z]{13}$")]
    private static partial Regex AnyShape();

    // Normal taxpayer: state, PAN, entity number, Z, check digit.
    [GeneratedRegex("^[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][0-9A-Z]{3}$")]
    private static partial Regex PanShape();

    public static string Clean(string? value) =>
        new string((value ?? "").Where(c => !char.IsWhiteSpace(c) && c != '\u00a0').ToArray()).ToUpperInvariant();

    public static char CheckDigit(string first14)
    {
        var sum = 0;
        for (var i = 0; i < 14; i++)
        {
            var n = Chars.IndexOf(first14[i]) * (i % 2 == 0 ? 1 : 2);
            sum += n / 36 + n % 36;
        }
        return Chars[(36 - sum % 36) % 36];
    }

    /// <summary>Returns null when the GSTIN is good, or a plain-language problem.</summary>
    public static string? Problem(string? value)
    {
        var g = Clean(value);
        if (g.Length == 0) return "GSTIN is missing";
        if (g.Length != 15) return $"GSTIN has {g.Length} characters, not 15";
        if (!AnyShape().IsMatch(g)) return "GSTIN has characters that are not allowed";
        if (!States.IsKnown(g[..2])) return $"GSTIN starts with {g[..2]}, which is not a state code";
        // Non-residents, UN bodies and similar have other shapes; the check digit still applies to them.
        if (!PanShape().IsMatch(g) && g[..2] is not ("97" or "99") && !char.IsDigit(g[2]))
            return "GSTIN does not contain a PAN in the right place";
        return CheckDigit(g) == g[14] ? null : "GSTIN check digit is wrong, so a character was probably mistyped";
    }

    public static bool IsValid(string? value) => Problem(value) is null;
    public static string? StateOf(string? value) { var g = Clean(value); return g.Length >= 2 && States.IsKnown(g[..2]) ? g[..2] : null; }
    public static string? PanOf(string? value) { var g = Clean(value); return g.Length == 15 ? g[2..12] : null; }
}

public static class States
{
    public static readonly IReadOnlyDictionary<string, string> All = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        ["01"] = "Jammu and Kashmir", ["02"] = "Himachal Pradesh", ["03"] = "Punjab", ["04"] = "Chandigarh", ["05"] = "Uttarakhand",
        ["06"] = "Haryana", ["07"] = "Delhi", ["08"] = "Rajasthan", ["09"] = "Uttar Pradesh", ["10"] = "Bihar", ["11"] = "Sikkim",
        ["12"] = "Arunachal Pradesh", ["13"] = "Nagaland", ["14"] = "Manipur", ["15"] = "Mizoram", ["16"] = "Tripura", ["17"] = "Meghalaya",
        ["18"] = "Assam", ["19"] = "West Bengal", ["20"] = "Jharkhand", ["21"] = "Odisha", ["22"] = "Chhattisgarh", ["23"] = "Madhya Pradesh",
        ["24"] = "Gujarat", ["25"] = "Daman and Diu", ["26"] = "Dadra and Nagar Haveli and Daman and Diu", ["27"] = "Maharashtra",
        ["28"] = "Andhra Pradesh (before division)", ["29"] = "Karnataka", ["30"] = "Goa", ["31"] = "Lakshadweep", ["32"] = "Kerala",
        ["33"] = "Tamil Nadu", ["34"] = "Puducherry", ["35"] = "Andaman and Nicobar Islands", ["36"] = "Telangana", ["37"] = "Andhra Pradesh",
        ["38"] = "Ladakh", ["96"] = "Foreign country", ["97"] = "Other territory", ["99"] = "Centre jurisdiction",
    };

    public static bool IsKnown(string? code) => code is not null && All.ContainsKey(code);
    public static string Name(string? code) => code is not null && All.TryGetValue(code, out var n) ? n : code ?? "";

    /// <summary>Reads "29", "29-Karnataka", "Karnataka" or "KA". Returns null when it cannot tell.</summary>
    public static string? Parse(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return null;
        var digits = new string(t.TakeWhile(char.IsDigit).ToArray());
        if (digits.Length is 1 or 2 && IsKnown(digits.PadLeft(2, '0'))) return digits.PadLeft(2, '0');
        static string Key(string s) => new string(s.Where(char.IsLetter).ToArray()).ToLowerInvariant().Replace("and", "");
        var key = Key(t);
        if (key.Length == 0) return null;
        foreach (var (code, name) in All)
            if (code != "28" && Key(name) == key) return code;
        return key switch
        {
            "orissa" => "21", "pondicherry" => "34", "uttaranchal" => "05", "newdelhi" => "07", "chattisgarh" => "22",
            "dadranagarhaveli" => "26", "tamilnadu" => "33", "odisha" => "21",
            "othercountries" or "othercountry" or "outsideindia" or "foreigncountries" or "foreign" or "overseas" => "96", _ => null,
        };
    }
}
