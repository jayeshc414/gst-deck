namespace GstDeck.Core.Sales;

/// <summary>HSN codes for goods and SAC codes for services. Services start with 99.</summary>
public static class Hsn
{
    public static string Clean(string s) => new(s.Where(char.IsAsciiDigit).ToArray());
    public static bool IsService(string code) => code.StartsWith("99", StringComparison.Ordinal);

    /// <summary>Null when the code can be used, or a plain-language problem. Only the form is checked: the portal has the list of valid codes.</summary>
    public static string? Problem(string code, int atLeast)
    {
        if (code.Length == 0) return "The code is missing";
        if (code.Length is not (4 or 5 or 6 or 8) || code.Length == 5 && !IsService(code)) return $"\"{code}\" has {code.Length} digits. A code has 4, 6 or 8 digits";
        return code.Length < atLeast ? $"\"{code}\" has {code.Length} digits. This client needs at least {atLeast}" : null;
    }
}

/// <summary>Finds the portal's unit code for the units that people write.</summary>
public static class Unit
{
    /// <summary>Used for services, which have no unit.</summary>
    public const string None = "NA";
    /// <summary>For goods whose unit nobody gave.</summary>
    public const string Other = "OTH";
    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["no"] = "NOS", ["number"] = "NOS", ["numbers"] = "NOS", ["nos"] = "NOS", ["each"] = "NOS", ["ea"] = "NOS", ["pc"] = "PCS", ["piece"] = "PCS", ["pieces"] = "PCS",
        ["kg"] = "KGS", ["kgs"] = "KGS", ["kilo"] = "KGS", ["kilogram"] = "KGS", ["kilograms"] = "KGS", ["g"] = "GMS", ["gm"] = "GMS", ["gms"] = "GMS", ["gram"] = "GMS", ["grams"] = "GMS",
        ["quintal"] = "QTL", ["quintals"] = "QTL", ["tonne"] = "TON", ["tonnes"] = "TON", ["tons"] = "TON", ["mt"] = "MTS", ["metricton"] = "MTS", ["metrictons"] = "MTS",
        ["l"] = "LTR", ["lt"] = "LTR", ["ltr"] = "LTR", ["ltrs"] = "LTR", ["litre"] = "LTR", ["litres"] = "LTR", ["liter"] = "LTR", ["ml"] = "MLT", ["kl"] = "KLR",
        ["m"] = "MTR", ["mtr"] = "MTR", ["mtrs"] = "MTR", ["meter"] = "MTR", ["metre"] = "MTR", ["meters"] = "MTR", ["metres"] = "MTR", ["cm"] = "CMS", ["km"] = "KME", ["yard"] = "YDS", ["yards"] = "YDS",
        ["sqft"] = "SQF", ["squarefeet"] = "SQF", ["sqm"] = "SQM", ["sqmt"] = "SQM", ["sqmtr"] = "SQM", ["squaremeter"] = "SQM", ["squaremetre"] = "SQM", ["cbm"] = "CBM", ["cum"] = "CBM",
        ["box"] = "BOX", ["boxes"] = "BOX", ["bag"] = "BAG", ["bags"] = "BAG", ["bottle"] = "BTL", ["bottles"] = "BTL", ["btl"] = "BTL", ["can"] = "CAN", ["cans"] = "CAN", ["carton"] = "CTN", ["cartons"] = "CTN", ["ctn"] = "CTN",
        ["dozen"] = "DOZ", ["dozens"] = "DOZ", ["doz"] = "DOZ", ["drum"] = "DRM", ["drums"] = "DRM", ["pack"] = "PAC", ["packs"] = "PAC", ["packet"] = "PAC", ["packets"] = "PAC", ["pkt"] = "PAC", ["pkts"] = "PAC",
        ["pair"] = "PRS", ["pairs"] = "PRS", ["roll"] = "ROL", ["rolls"] = "ROL", ["set"] = "SET", ["sets"] = "SET", ["bundle"] = "BDL", ["bundles"] = "BDL", ["bunch"] = "BUN", ["tablet"] = "TBS", ["tablets"] = "TBS", ["tube"] = "TUB", ["tubes"] = "TUB",
        ["unit"] = "UNT", ["units"] = "UNT", ["other"] = "OTH", ["others"] = "OTH", ["na"] = "NA", ["notapplicable"] = "NA",
    };

    /// <summary>"Kgs.", "KGS-KILOGRAMS" and "kilograms" give KGS. Null when it is not clear.</summary>
    public static string? Find(string text, IReadOnlyDictionary<string, string> codes)
    {
        var t = text.Trim();
        if (t.Length == 0) return null;
        var head = t.Split('-', '(')[0].Trim();
        if (codes.ContainsKey(head)) return head.ToUpperInvariant();
        var key = new string(t.Where(char.IsLetter).ToArray());
        if (codes.ContainsKey(key)) return key.ToUpperInvariant();
        if (Words.TryGetValue(key, out var w) && codes.ContainsKey(w)) return w;
        return codes.FirstOrDefault(c => new string(c.Value.Where(char.IsLetter).ToArray()).Equals(key, StringComparison.OrdinalIgnoreCase)).Key;
    }
}
