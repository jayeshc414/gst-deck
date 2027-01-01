using System.Globalization;
using GstDeck.Core.Sales;

namespace GstDeck.Core.Imports.Tally;

/// <summary>GST details of an item or account. Tally keeps them with the date from which they apply.</summary>
internal sealed class GstFacts
{
    private readonly List<(DateOnly From, TaxKind Kind, decimal? Rate)> _tax = [];
    private readonly List<(DateOnly From, string Code)> _hsn = [];

    public static GstFacts? Of(Node n)
    {
        var f = new GstFacts();
        foreach (var d in n.All("GSTDETAILS.LIST"))
        {
            var from = TallyXml.Date(d.Get("APPLICABLEFROM")) ?? DateOnly.MinValue;
            var kind = SaleWords.Tax(d.Get("TAXABILITY")) ?? TaxKind.NotGiven; var rate = RateOf(d);
            if (kind != TaxKind.NotGiven || rate is not null) f._tax.Add((from, kind, rate));
            if (Sales.Hsn.Clean(d.Get("HSNCODE")) is { Length: > 0 } code) f._hsn.Add((from, code));
        }
        foreach (var d in n.All("HSNDETAILS.LIST"))
            if (Sales.Hsn.Clean(d.Get("HSNCODE")) is { Length: > 0 } code) f._hsn.Add((TallyXml.Date(d.Get("APPLICABLEFROM")) ?? DateOnly.MinValue, code));
        return f._tax.Count + f._hsn.Count > 0 ? f : null;
    }

    /// <summary>The full rate in a list of rate rows: the IGST row, or CGST and SGST together. Null when there is none, or when it depends on the price.</summary>
    public static decimal? RateOf(Node n)
    {
        var rows = n.Deep("RATEDETAILS.LIST").Select(r => (Head: LedgerRules.HeadOf(r.Get("GSTRATEDUTYHEAD")),
            Rate: decimal.TryParse(r.Get("GSTRATE"), NumberStyles.Number, CultureInfo.InvariantCulture, out var x) ? x : (decimal?)null)).Where(r => r is { Head: not null, Rate: not null }).Distinct().ToList();
        decimal? One(TaxHead h) => rows.Where(r => r.Head == h).ToList() is [var only] ? only.Rate : null;
        return One(TaxHead.Igst) ?? (One(TaxHead.Cgst) is { } c && One(TaxHead.Sgst) is { } s ? c + s : null);
    }

    private static T? On<T>(List<T> list, Func<T, DateOnly> from, DateOnly date) where T : struct => list.Where(x => from(x) <= date).OrderBy(from).Select(x => (T?)x).LastOrDefault();
    public TaxKind Kind(DateOnly date) => On(_tax, x => x.From, date)?.Kind ?? TaxKind.NotGiven;
    public decimal? Rate(DateOnly date) => On(_tax, x => x.From, date)?.Rate;
    public string Hsn(DateOnly date) => On(_hsn, x => x.From, date)?.Code ?? "";
}

internal sealed record TallyLedger(string Parent, string Gstin, string DutyHead, string State = "", string Country = "", string Registration = "", GstFacts? Gst = null, bool Billwise = false);
internal sealed record TallyItem(string Parent, string Unit, GstFacts? Gst);
/// <param name="Per">For a compound unit such as "Box of 12 Pcs": how many small units make one.</param>
internal sealed record TallyUnit(string Code, string Big, decimal Per);

/// <summary>The masters of a Tally company, from the first pass over the file.</summary>
internal sealed class TallyMasters
{
    /// <summary>Orders, stock movements and provisional entries. Tally does not post them to any ledger, although they may show GST.</summary>
    private static readonly HashSet<string> OutsideAccounts = new(StringComparer.OrdinalIgnoreCase)
    {
        "Purchase Order", "Sales Order", "Job Work In Order", "Job Work Out Order", "Receipt Note", "Delivery Note", "Rejections In", "Rejections Out",
        "Material In", "Material Out", "Stock Journal", "Physical Stock", "Attendance", "Memorandum", "Reversing Journal",
    };
    private static readonly string[] StandardTypes = ["Purchase", "Journal", "Debit Note", "Credit Note", "Payment", "Receipt", "Contra", "Sales"];

    public string Company { get; private set; } = "";
    public string CompanyGstin { get; private set; } = "";
    public Dictionary<string, TallyLedger> Ledgers { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, TallyItem> Items { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, TallyUnit> Units { get; } = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _groups = new(StringComparer.Ordinal), _types = new(StringComparer.Ordinal);
    /// <summary>How a voucher type numbers its entries: "Automatic", "Manual" or a mix.</summary>
    public Dictionary<string, string> Numbering { get; } = new(StringComparer.Ordinal);
    public IEnumerable<string> Types => _types.Keys;
    private readonly Dictionary<string, TallyItem> _itemGroups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> _chains = new(StringComparer.Ordinal);

    /// <param name="sales">Also read items, units and the GST details of accounts, which only sales need.</param>
    public static TallyMasters Read(string path, bool sales, CancellationToken ct)
    {
        var m = new TallyMasters();
        foreach (var n in TallyXml.Read(path, ["GROUP", "LEDGER", "VOUCHERTYPE", "SVCURRENTCOMPANY", "COMPANY", .. sales ? new[] { "STOCKITEM", "STOCKGROUP", "UNIT" } : []]))
        {
            ct.ThrowIfCancellationRequested();
            var name = n.NameAttribute ?? "";
            switch (n.Name)
            {
                case "GROUP": m._groups[name] = n.Get("PARENT"); break;
                case "VOUCHERTYPE": m._types[name] = n.Get("PARENT"); m.Numbering[name] = n.Deep("NUMBERINGMETHOD").LastOrDefault(x => x.Text.Length > 0)?.Text ?? ""; break;
                case "SVCURRENTCOMPANY": if (m.Company.Length == 0) m.Company = n.Text; break;
                case "COMPANY": if (m.CompanyGstin.Length == 0) m.CompanyGstin = Gstin.Clean(n.Deep("GSTIN").FirstOrDefault()?.Text); break;
                case "STOCKGROUP": m._itemGroups[name] = new(n.Get("PARENT"), "", GstFacts.Of(n)); break;
                case "STOCKITEM": m.Items[name] = new(n.Get("PARENT"), n.Get("BASEUNITS"), GstFacts.Of(n)); break;
                case "UNIT":
                    decimal.TryParse(n.Get("CONVERSION"), NumberStyles.Number, CultureInfo.InvariantCulture, out var per);
                    m.Units[name] = new(n.Deep("REPORTINGUQCNAME").LastOrDefault(u => u.Text.Length > 0)?.Text ?? n.Get("GSTREPUOM"), n.Get("BASEUNITS"), per);
                    break;
                case "LEDGER":
                    var gstin = n.Get("PARTYGSTIN", "GSTIN");
                    // From TallyPrime 3 these sit in dated lists; the last one is the latest.
                    string Last(string tag) => n.Deep(tag).LastOrDefault(g => g.Text.Length > 0)?.Text ?? "";
                    if (gstin.Length == 0) gstin = Last("GSTIN");
                    m.Ledgers[name] = !sales ? new(n.Get("PARENT"), Gstin.Clean(gstin), n.Get("GSTDUTYHEAD")) : new(n.Get("PARENT"), Gstin.Clean(gstin), n.Get("GSTDUTYHEAD"),
                        n.Get("LEDSTATENAME", "STATENAME") is { Length: > 0 } s ? s : Last("STATE"), n.Get("COUNTRYOFRESIDENCE", "COUNTRYNAME") is { Length: > 0 } c ? c : Last("COUNTRY"), Last("GSTREGISTRATIONTYPE"), GstFacts.Of(n), n.Get("ISBILLWISEON") == "Yes");
                    break;
            }
        }
        if (m.Ledgers.Count == 0) throw new ImportException("The file has no ledger masters. Export again from Tally with all masters as well as all vouchers.");
        return m;
    }

    /// <summary>The groups above an account, nearest first.</summary>
    public string[] Chain(string ledger)
    {
        if (_chains.TryGetValue(ledger, out var c)) return c;
        var list = new List<string>();
        for (var p = Ledgers.TryGetValue(ledger, out var m) ? m.Parent : ""; p.Length > 0 && !list.Contains(p); p = _groups.GetValueOrDefault(p, "")) list.Add(p);
        return _chains[ledger] = [.. list];
    }
    public bool InGroup(string ledger, params string[] groups) => Chain(ledger).Any(groups.Contains);

    /// <summary>True for a voucher type that Tally keeps out of the accounts. "PO Mumbai" is made from "Purchase Order".</summary>
    public bool NotPosted(string type)
    {
        var seen = new HashSet<string> { type };
        while (_types.TryGetValue(type, out var from) && from.Length > 0 && seen.Add(from)) type = from;
        return OutsideAccounts.Contains(type);
    }

    public string BaseType(string raw)
    {
        var seen = new HashSet<string>();
        for (var p = raw; p.Length > 0 && seen.Add(p); p = _types.GetValueOrDefault(p, "")) if (StandardTypes.Contains(p)) return p;
        return StandardTypes.OrderByDescending(s => s.Length).FirstOrDefault(s => raw.Contains(s, StringComparison.OrdinalIgnoreCase)) ?? raw;
    }

    /// <summary>GST details of an item. An item without its own takes those of its stock group.</summary>
    public (string Hsn, TaxKind Kind, decimal? Rate) ItemFacts(string item, DateOnly date)
    {
        var (hsn, kind, rate) = ("", TaxKind.NotGiven, (decimal?)null);
        var seen = new HashSet<string>();
        for (var i = Items.GetValueOrDefault(item); i is not null; i = seen.Add(i.Parent) ? _itemGroups.GetValueOrDefault(i.Parent) : null)
        {
            if (i.Gst is not { } g) continue;
            if (hsn.Length == 0) hsn = g.Hsn(date);
            if (kind == TaxKind.NotGiven && rate is null) (kind, rate) = (g.Kind(date), g.Rate(date));
        }
        return (hsn, kind, rate);
    }
}
