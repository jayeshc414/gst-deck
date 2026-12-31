using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GstDeck.Core;

/// <summary>One dated rule. The value's shape depends on the key.</summary>
public sealed record DatedRule
{
    public string Key { get; init; } = "";
    public DateOnly From { get; init; }
    public DateOnly? To { get; init; }
    public JsonElement Value { get; init; }
    public string Source { get; init; } = "";
    public string SourceUrl { get; init; } = "";
    public bool Confirmed { get; init; }
    public DateOnly? CheckedOn { get; init; }
    public string Note { get; init; } = "";
    public bool Covers(DateOnly d) => d >= From && (To is null || d <= To);
}

public sealed record BlockedCategory(string Code, string Label, string[] Keywords);

public sealed class RuleFileException(string message) : Exception(message);

/// <summary>The loaded rules file. Every lookup takes a date, so an old month uses that month's rules.</summary>
public sealed class RuleBook
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private const string Extension = "due.extension";
    private static readonly Dictionary<string, Action<JsonElement>> Shapes = new()
    {
        ["due.gstr1.monthly"] = Day, ["due.gstr1.quarterly"] = Day, ["due.iff"] = Day, ["due.gstr2b"] = Day,
        ["due.gstr3b.monthly"] = Day, ["due.pmt06"] = Day,
        ["due.gstr3b.quarterly"] = v => { foreach (var g in v.GetProperty("groups").EnumerateArray()) { Day(g); _ = Strings(g, "states"); } },
        [Extension] = v =>
        {
            if (!Enum.TryParse<ReturnType>(v.GetProperty("return").GetString(), true, out _)) throw new FormatException("unknown return");
            _ = Enum.Parse<FilerType>(v.GetProperty("filer").GetString()!);
            _ = Date(v, "date"); _ = Month(v.GetProperty("period").GetString()!);
            if (v.TryGetProperty("states", out _)) _ = Strings(v, "states");
        },
        ["itc.timeLimit"] = v => _ = new DateOnly(2001, v.GetProperty("month").GetInt32(), v.GetProperty("day").GetInt32()),
        ["itc.unpaidDays"] = v => { _ = v.GetProperty("days").GetInt32(); _ = v.GetProperty("excludeReverseCharge").GetBoolean(); },
        ["itc.onlyIn2B"] = v => _ = v.GetProperty("required").GetBoolean(),
        ["itc.supplierUnpaid37A"] = v => { _ = v.GetProperty("supplierBy").GetProperty("day").GetInt32(); _ = v.GetProperty("reverseBy").GetProperty("day").GetInt32(); },
        ["ims.active"] = v => { _ = v.GetProperty("noActionMeansAccepted").GetBoolean(); _ = v.GetProperty("recomputeAfterChange").GetBoolean(); },
        ["ims.reverseChargeInIms"] = v => _ = v.GetProperty("included").GetBoolean(),
        ["ims.creditNotePending"] = v => { _ = v.GetProperty("allowed").GetBoolean(); _ = v.GetProperty("maxPeriods").GetInt32(); },
        ["ims.importGoods"] = v => { _ = v.GetProperty("included").GetBoolean(); _ = v.GetProperty("rejectAllowed").GetBoolean(); },
        ["invoice.number"] = v => _ = v.GetProperty("maxLength").GetInt32(),
        ["gst.rates"] = v => { _ = Decimals(v, "usual"); _ = Decimals(v, "check"); },
        ["itc.blocked"] = v => _ = Categories(v),
        ["gstr1.consumerInvoice"] = v => _ = v.GetProperty("moreThan").GetDecimal(),
        ["gstr1.hsnDigits"] = v => { _ = v.GetProperty("turnoverAbove").GetDecimal(); _ = v.GetProperty("digitsAbove").GetInt32(); _ = v.GetProperty("digitsUpTo").GetInt32(); },
        ["gstr1.hsnTwoParts"] = v => _ = v.GetProperty("separate").GetBoolean(),
        ["gstr1.documents"] = v => _ = v.GetProperty("required").GetBoolean(),
        ["gstr1.blocked"] = v => { _ = v.GetProperty("previousGstr1").GetBoolean(); _ = v.GetProperty("previousGstr3b").GetBoolean(); },
        ["gstr1.lastDate"] = v => _ = new DateOnly(2001, v.GetProperty("month").GetInt32(), v.GetProperty("day").GetInt32()),
        ["gstr1.upload"] = v => { if (v.GetProperty("maxMegabytes").GetInt32() < 1) throw new FormatException("maxMegabytes must be 1 or more"); if (v.TryGetProperty("maxRows", out var r) && r.GetInt32() < 1) throw new FormatException("maxRows must be 1 or more"); },
        ["gstr1.units"] = v => { if (Pairs(v, "codes").Count == 0) throw new FormatException("codes are missing"); },
    };
    /// <summary>Rules the app cannot work without for current periods.</summary>
    private static readonly string[] Required = ["due.gstr1.monthly", "due.gstr1.quarterly", "due.gstr2b", "due.gstr3b.monthly", "due.gstr3b.quarterly",
        "due.pmt06", "due.iff", "itc.timeLimit", "itc.unpaidDays", "itc.blocked", "gst.rates", "invoice.number", "ims.active", "ims.creditNotePending", "ims.reverseChargeInIms",
        "gstr1.consumerInvoice", "gstr1.hsnDigits", "gstr1.hsnTwoParts", "gstr1.documents", "gstr1.blocked", "gstr1.lastDate", "gstr1.upload", "gstr1.units"];

    public string Version { get; }
    public DateOnly PublishedOn { get; }
    public string Description { get; }
    public IReadOnlyList<string> Notes { get; }
    public IReadOnlyList<DatedRule> Rules { get; }

    private sealed record RuleFile
    {
        public string Version { get; init; } = "";
        public DateOnly PublishedOn { get; init; }
        public string Description { get; init; } = "";
        public string[] Notes { get; init; } = [];
        public DatedRule[] Rules { get; init; } = [];
    }

    private RuleBook(RuleFile f) => (Version, PublishedOn, Description, Notes, Rules) = (f.Version, f.PublishedOn, f.Description, f.Notes, f.Rules);

    /// <summary>Reads and checks a rules file. Throws <see cref="RuleFileException"/> with every problem found.</summary>
    /// <param name="stored">A file accepted by an earlier version of the app. It may lack rules that came later; they are asked for when they are needed.</param>
    public static RuleBook Parse(string json, bool stored = false)
    {
        RuleFile? f;
        try { f = JsonSerializer.Deserialize<RuleFile>(json, Json); }
        catch (JsonException e) { throw new RuleFileException("The rules file could not be read: " + e.Message); }
        if (f is null || f.Rules.Length == 0) throw new RuleFileException("The rules file has no rules.");
        var bad = new List<string>();
        if (string.IsNullOrWhiteSpace(f.Version)) bad.Add("The file has no version.");
        foreach (var r in f.Rules)
        {
            var name = $"{r.Key} from {r.From:yyyy-MM-dd}";
            if (!Shapes.TryGetValue(r.Key, out var check)) { bad.Add($"{name}: unknown rule name."); continue; }
            if (r.From == default) bad.Add($"{name}: start date is missing.");
            if (r.To < r.From) bad.Add($"{name}: end date is before the start date.");
            if (string.IsNullOrWhiteSpace(r.Source)) bad.Add($"{name}: source is missing.");
            try { check(r.Value); }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or OverflowException)
            { bad.Add($"{name}: value is not valid ({e.Message})."); }
        }
        foreach (var g in f.Rules.Where(r => r.Key != Extension).GroupBy(r => r.Key))
        {
            var list = g.OrderBy(r => r.From).ToList();
            for (var i = 1; i < list.Count; i++)
                if (list[i - 1].To is null || list[i - 1].To >= list[i].From)
                    bad.Add($"{g.Key}: the rule from {list[i].From:yyyy-MM-dd} overlaps the one before it.");
        }
        foreach (var k in stored ? [] : Required)
            if (!f.Rules.Any(r => r.Key == k && r.To is null)) bad.Add($"{k}: no rule is in force today (one with no end date).");
        if (bad.Count > 0) throw new RuleFileException(string.Join("\n", bad));
        return new RuleBook(f);
    }

    public DatedRule? Find(string key, DateOnly on) => Rules.FirstOrDefault(r => r.Key == key && r.Covers(on));
    /// <summary>A date typed before GST began uses the oldest rule, so one wrong date does not stop a whole import.</summary>
    private DatedRule Need(string key, DateOnly on) => Find(key, on)
        ?? Rules.Where(r => r.Key == key).OrderBy(r => r.From).Take(1).FirstOrDefault(r => on < r.From)
        ?? throw new RuleFileException($"The rules file has no \"{key}\" rule for {on:dd MMM yyyy}. An admin needs to add one.");

    // ---- due dates -------------------------------------------------------
    /// <summary>The due date, with any extension for that period. The month is the last month of the return.</summary>
    public (DateOnly Date, DatedRule Rule) DueDate(ReturnType ret, FilerType filer, DateOnly month, string stateCode)
    {
        month = new DateOnly(month.Year, month.Month, 1);
        var ext = Rules.FirstOrDefault(r => r.Key == Extension
            && string.Equals(r.Value.GetProperty("return").GetString(), ret.ToString(), StringComparison.OrdinalIgnoreCase)
            && r.Value.GetProperty("filer").GetString() == filer.ToString()
            && Month(r.Value.GetProperty("period").GetString()!) == month
            && (!r.Value.TryGetProperty("states", out _) || Strings(r.Value, "states").Contains(stateCode)));
        if (ext is not null) return (Date(ext.Value, "date"), ext);
        var key = ret switch
        {
            ReturnType.Gstr1 => filer == FilerType.Monthly ? "due.gstr1.monthly" : "due.gstr1.quarterly",
            ReturnType.Gstr3b => filer == FilerType.Monthly ? "due.gstr3b.monthly" : "due.gstr3b.quarterly",
            ReturnType.Pmt06 => "due.pmt06",
            ReturnType.Iff => "due.iff",
            _ => "due.gstr2b",
        };
        var rule = Need(key, month);
        var day = ret == ReturnType.Gstr3b && filer == FilerType.Quarterly
            ? rule.Value.GetProperty("groups").EnumerateArray().Where(g => Strings(g, "states").Contains(stateCode)).Select(g => (int?)g.GetProperty("day").GetInt32()).FirstOrDefault()
              ?? rule.Value.GetProperty("groups").EnumerateArray().Min(g => g.GetProperty("day").GetInt32()) // unknown state: the earlier date is the safe one
            : rule.Value.GetProperty("day").GetInt32();
        var next = month.AddMonths(1);
        return (new DateOnly(next.Year, next.Month, day), rule);
    }

    // ---- ITC rules -------------------------------------------------------
    /// <summary>Last day to take credit on a document of this date, unless the annual return was filed earlier.</summary>
    public (DateOnly Date, DatedRule Rule) ItcLastDate(DateOnly docDate)
    {
        var r = Need("itc.timeLimit", docDate);
        return (new DateOnly(Fy.StartYear(docDate) + 1, r.Value.GetProperty("month").GetInt32(), r.Value.GetProperty("day").GetInt32()), r);
    }

    public (int Days, bool ExcludeReverseCharge) UnpaidRule(DateOnly docDate)
    {
        var v = Need("itc.unpaidDays", docDate).Value;
        return (v.GetProperty("days").GetInt32(), v.GetProperty("excludeReverseCharge").GetBoolean());
    }

    public IReadOnlyList<BlockedCategory> Blocked(DateOnly docDate) => Categories(Need("itc.blocked", docDate).Value);
    public (decimal[] Usual, decimal[] Check) Rates(DateOnly docDate) { var v = Need("gst.rates", docDate).Value; return (Decimals(v, "usual"), Decimals(v, "check")); }
    public IEnumerable<decimal> AllRates => Rules.Where(r => r.Key == "gst.rates").SelectMany(r => Decimals(r.Value, "usual").Concat(Decimals(r.Value, "check"))).Distinct().Order();
    /// <summary>Last day on which a rate was a usual one, before this date.</summary>
    public DateOnly? RateEnded(decimal rate, DateOnly before) => Rules.Where(r => r.Key == "gst.rates" && r.To < before && Decimals(r.Value, "usual").Contains(rate)).Max(r => r.To);
    public int InvoiceNumberLength(DateOnly docDate) => Need("invoice.number", docDate).Value.GetProperty("maxLength").GetInt32();

    // ---- IMS rules (by tax period) ---------------------------------------
    public bool ImsActive(DateOnly period) => Find("ims.active", period) is not null;
    public bool ReverseChargeInIms(DateOnly period) => Find("ims.reverseChargeInIms", period)?.Value.GetProperty("included").GetBoolean() ?? false;
    public bool CreditNotePendingAllowed(DateOnly period) => Find("ims.creditNotePending", period)?.Value.GetProperty("allowed").GetBoolean() ?? false;
    public (bool InIms, bool RejectAllowed) ImportGoods(DateOnly period) => Find("ims.importGoods", period) is { } r
        ? (r.Value.GetProperty("included").GetBoolean(), r.Value.GetProperty("rejectAllowed").GetBoolean()) : (false, false);

    // ---- GSTR-1 rules (by the last month of the return) -------------------
    /// <summary>A sale to a consumer in another state is listed invoice by invoice when it is above this amount.</summary>
    public decimal ConsumerInvoiceLimit(DateOnly month) => Need("gstr1.consumerInvoice", month).Value.GetProperty("moreThan").GetDecimal();
    public decimal HsnTurnover(DateOnly month) => Need("gstr1.hsnDigits", month).Value.GetProperty("turnoverAbove").GetDecimal();
    public int HsnDigits(DateOnly month, bool largeTurnover) => Need("gstr1.hsnDigits", month).Value.GetProperty(largeTurnover ? "digitsAbove" : "digitsUpTo").GetInt32();
    public bool HsnTwoParts(DateOnly month) => Find("gstr1.hsnTwoParts", month)?.Value.GetProperty("separate").GetBoolean() ?? false;
    public bool DocumentsRequired(DateOnly month) => Find("gstr1.documents", month)?.Value.GetProperty("required").GetBoolean() ?? false;
    /// <summary>Which returns of the period before must be filed first.</summary>
    public (bool Gstr1, bool Gstr3b, DatedRule? Rule) Gstr1Blocked(DateOnly month) => Find("gstr1.blocked", month) is { } r
        ? (r.Value.GetProperty("previousGstr1").GetBoolean(), r.Value.GetProperty("previousGstr3b").GetBoolean(), r) : (false, false, null);
    /// <summary>Last day to report or correct a sale of this date.</summary>
    public DateOnly SaleLastDate(DateOnly docDate) { var v = Need("gstr1.lastDate", docDate).Value; return new(Fy.StartYear(docDate) + 1, v.GetProperty("month").GetInt32(), v.GetProperty("day").GetInt32()); }
    /// <summary>The largest file that the portal takes in one upload.</summary>
    public (long Bytes, int Rows) UploadLimit(DateOnly month) { var v = Need("gstr1.upload", month).Value; return (v.GetProperty("maxMegabytes").GetInt32() * 1_000_000L, v.TryGetProperty("maxRows", out var r) ? r.GetInt32() : 10_000); }
    /// <summary>Unit codes the portal knows: "KGS" and "KILOGRAMS".</summary>
    public IReadOnlyDictionary<string, string> Units(DateOnly month) => Pairs(Need("gstr1.units", month).Value, "codes");

    // ---- value readers ---------------------------------------------------
    private static Dictionary<string, string> Pairs(JsonElement v, string name) => v.GetProperty(name).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? throw new FormatException(name), StringComparer.OrdinalIgnoreCase);
    private static void Day(JsonElement v) { var d = v.GetProperty("day").GetInt32(); if (d is < 1 or > 28) throw new FormatException("day must be 1 to 28"); }
    private static string[] Strings(JsonElement v, string name) => v.GetProperty(name).EnumerateArray().Select(x => x.GetString() ?? throw new FormatException(name)).ToArray();
    private static decimal[] Decimals(JsonElement v, string name) => v.GetProperty(name).EnumerateArray().Select(x => x.GetDecimal()).ToArray();
    private static DateOnly Date(JsonElement v, string name) => DateOnly.ParseExact(v.GetProperty(name).GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateOnly Month(string s) => DateOnly.ParseExact(s + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static List<BlockedCategory> Categories(JsonElement v) => v.GetProperty("categories").EnumerateArray()
        .Select(c => new BlockedCategory(c.GetProperty("code").GetString()!, c.GetProperty("label").GetString()!, Strings(c, "keywords"))).ToList();
}
