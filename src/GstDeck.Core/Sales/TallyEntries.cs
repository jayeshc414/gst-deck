using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using GstDeck.Core.Imports.Tally;

namespace GstDeck.Core.Sales;

/// <summary>Something that the entries use and that has its own name in the client's TallyPrime.</summary>
/// <param name="Chosen">What a person chose. Blank when nobody has, or when TallyPrime does not have that name any more.</param>
/// <param name="Suggested">What fits by its name and group. Blank when the app cannot tell.</param>
public sealed record TallyNeed(string Key, TallyList List, string Label, string Chosen, string Suggested);

/// <summary>A document that a person enters in TallyPrime, because the app does not write all details that Tally needs for it.</summary>
public sealed record TallyByHand(string Document, SaleSum Sum, string Why);

/// <summary>A buyer that TallyPrime does not have yet.</summary>
public sealed record TallyBuyer(string Account, string Name, string Gstin);

/// <summary>
/// Sales that TallyPrime does not have yet, as entries for it: one voucher for each document, with its own number, accounts and tax.
/// Nothing is written until a person has chosen every account.
/// </summary>
public sealed class TallyPlan
{
    private const string CessKey = "tax|cess", RoundKey = "round", ConsumerKey = "consumers";
    private const int MaxName = 99; // longer names are cut, so that no program has to

    private readonly TallyBooks _books;
    private readonly string _gstin;
    private readonly Func<string, string?> _unitCode;
    private readonly Dictionary<string, TallyBuyer> _new = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TallyNeed> _needs = new(StringComparer.Ordinal);
    private readonly Dictionary<SalesDoc, string> _party = [];

    /// <summary>The documents that the file has.</summary>
    public List<SalesDoc> Docs { get; } = [];
    public List<TallyByHand> ByHand { get; } = [];
    public IReadOnlyList<TallyNeed> Needs { get; }
    public IReadOnlyList<TallyBuyer> NewBuyers { get; }
    /// <summary>What a person should know before the import.</summary>
    public List<string> Notes { get; } = [];
    public SaleSum Sum => Docs.Aggregate(new SaleSum(), (a, d) => a + d.Sum);
    public bool Ready => Needs.All(n => n.Chosen.Length > 0);
    /// <summary>The names that a person can choose from.</summary>
    public IReadOnlyList<string> Names(TallyList list) => _books.Names(list);

    /// <param name="lines">Rows of the approved return that TallyPrime does not have.</param>
    /// <param name="chosen">Names that a person chose, by the key of the need.</param>
    /// <param name="unitCode">The portal's code for a unit as TallyPrime writes it. Null when it is not known.</param>
    public TallyPlan(IEnumerable<SaleLine> lines, TallyBooks books, IReadOnlyDictionary<string, string> chosen, string gstin, Func<string, string?> unitCode)
    {
        (_books, _gstin, _unitCode) = (books, gstin, unitCode);
        foreach (var d in SalesDoc.Of(lines).OrderBy(d => d.First.Date).ThenBy(d => d.First.Number, StringComparer.OrdinalIgnoreCase))
            if (Why(d) is { } why) ByHand.Add(new(Words(d.First), d.Sum, why)); else Docs.Add(d);

        void Need(TallyList list, string key, string label, Func<string> fits)
        {
            if (!_needs.ContainsKey(key)) _needs[key] = new(key, list, label, chosen.GetValueOrDefault(key) is { } c && books.Names(list).Contains(c) ? c : "", fits());
        }
        List<string> twice = [], bare = [];
        foreach (var d in Docs)
        {
            var type = TypeOf(d.First.Doc);
            Need(TallyList.VoucherType, TypeKey(d), $"Voucher type for {(type == "Sales" ? "invoices" : type == "Credit Note" ? "credit notes" : "debit notes")}", () => books.Type(type));
            foreach (var l in d.Lines)
            {
                var (inter, rate) = (Inter(l), l.Rate ?? 0);
                Need(TallyList.SalesAccount, SalesKey(l), l.NoTaxKind ? $"{SaleWords.Label(l.Kind)} sales" : $"Sales at {Money.Key(rate)}%, {(inter ? "to other states" : "within the state")}", () => books.Sales(l.Kind, rate, inter));
                foreach (var (head, amount) in Heads(l))
                    if (amount != 0) Need(TallyList.TaxAccount, TaxKey(head, rate), head == TaxHead.Cess ? "Cess on sales" : $"{head.ToString().ToUpperInvariant()} on sales at {Money.Key(rate)}%{(head == TaxHead.Igst ? "" : $" (its half: {Money.Key(rate / 2)}%)")}", () => books.Tax(head, rate));
            }
            if (Rounding(d) != 0) Need(TallyList.RoundOff, RoundKey, "Rounding of invoice totals", books.RoundOff);
            if ((_party[d] = PartyOf(d.First, twice, bare)).Length == 0) Need(TallyList.Party, ConsumerKey, "Buyers without a GSTIN", books.Consumers);
        }
        Needs = [.. _needs.Values.OrderBy(n => n.List).ThenBy(n => n.Key, StringComparer.Ordinal)];
        NewBuyers = [.. _new.Values.OrderBy(b => b.Account, StringComparer.OrdinalIgnoreCase)];
        TellNotes(twice, bare);
    }

    private static string Words(SaleLine l) => $"{SaleWords.Label(l.Doc)} {(l.Number.Length > 0 ? l.Number : "without a number")}{(l.BuyerName.Length > 0 ? ", " + l.BuyerName : "")}";

    /// <summary>Why a person has to enter it. Null when the app can write it.</summary>
    private static string? Why(SalesDoc d) => d.First switch
    {
        { IsAdvance: true } => "An advance is entered as a receipt, with its tax.",
        { IsExport: true } => "An export needs its port, shipping bill and LUT or bond details.",
        { IsSez: true } => "A sale to SEZ needs the buyer's SEZ status, and the LUT or bond details if no tax was charged.",
        { Supply: SupplyKind.DeemedExport } => "A deemed export needs its nature of transaction.",
        { EcomGstin.Length: > 0 } => "A sale through an e-commerce operator needs the operator's details.",
        { ReverseCharge: true } => "A sale on which the buyer pays the tax needs the reverse charge setting.",
        { Date: null } => "It has no date.",
        _ when d.Lines.All(l => SaleSum.Of(l) == default) => "It has no value.",
        _ => null,
    };

    private void TellNotes(List<string> twice, List<string> bare)
    {
        static string Few(IEnumerable<string> names) { var all = names.Distinct().ToList(); return string.Join(", ", all.Take(5)) + (all.Count > 5 ? $" and {all.Count - 5:N0} more" : ""); }
        static string Entries(int n, string one, string many) => n == 1 ? $"1 entry {one}" : $"{n:N0} entries {many}";

        foreach (var t in Needs.Where(n => n.List == TallyList.VoucherType && n.Chosen.Length > 0).Select(n => n.Chosen).Distinct())
            if (_books.Masters.Numbering.GetValueOrDefault(t) is "Automatic" or "Multi-user Auto" or "None")
                Notes.Add($"TallyPrime numbers the entries of \"{t}\" by itself, so your invoice numbers would be lost at the import. In TallyPrime, set its method of voucher numbering to \"Manual\" or \"Automatic (Manual Override)\" first.");
        if (Docs.Count(d => d.First.Number.Length == 0) is > 0 and var daily) Notes.Add($"{Entries(daily, "has", "have")} no number, for example a day's total of counter sales. TallyPrime may ask for a number.");
        if (Docs.Count(d => d.First.Irn.Length > 0) is > 0 and var registered) Notes.Add($"{Entries(registered, "has an e-invoice", "have e-invoices")} already. Do not send {(registered == 1 ? "it" : "them")} to the e-invoice portal again from TallyPrime.");
        if (Docs.Count(d => d.Lines.Any(l => l.Quantity != 0) && Items(d) is null) is > 0 and var plain)
            Notes.Add($"{Entries(plain, "is", "are")} written without stock items, because TallyPrime has no item with the same name, unit, HSN code and rate. Value and tax are complete, but stock does not change, and TallyPrime's HSN summary lacks these quantities.");
        if (Docs.Count(d => Math.Abs(d.Value - d.Sum.Total) > 1) is > 0 and var off) Notes.Add($"{(off == 1 ? "1 invoice has" : $"{off:N0} invoices have")} a total that is not value plus tax, for example because of TCS or a charge without GST. The entry has value plus tax.");
        if (twice.Count > 0) Notes.Add($"TallyPrime has more than one account with the same GSTIN. The entries use {Few(twice)}. Check that this is right.");
        if (bare.Count > 0) Notes.Add($"These buyers have no GSTIN in TallyPrime: {Few(bare)}. The entries carry it. Add it to the accounts too.");
    }

    // ---- accounts --------------------------------------------------------
    private bool Inter(SaleLine l) => SalesWork.Inter(l, _gstin[..2]);
    private static string TypeOf(SaleDoc d) => d switch { SaleDoc.CreditNote => "Credit Note", SaleDoc.DebitNote => "Debit Note", _ => "Sales" };
    private static string TypeKey(SalesDoc d) => $"type|{d.First.Doc}";
    private string SalesKey(SaleLine l) => l.NoTaxKind ? $"sales|{l.Kind}" : $"sales|{Money.Key(l.Rate ?? 0)}|{(Inter(l) ? "other states" : "home")}";
    private static string TaxKey(TaxHead h, decimal rate) => h == TaxHead.Cess ? CessKey : $"tax|{h}|{Money.Key(rate)}";
    private static (TaxHead Head, decimal Amount)[] Heads(SaleLine l) => [(TaxHead.Cgst, l.Cgst), (TaxHead.Sgst, l.Sgst), (TaxHead.Igst, l.Igst), (TaxHead.Cess, l.Cess)];
    private string Account(string key) => _needs[key].Chosen;
    /// <summary>A few paise between the invoice total and value plus tax. A larger difference is not rounding.</summary>
    private static decimal Rounding(SalesDoc d) => d.Value - d.Sum.Total is var r && Math.Abs(r) <= 1 ? r : 0;

    /// <summary>The buyer's account. Blank for consumers, who share one account that a person chooses.</summary>
    private string PartyOf(SaleLine l, List<string> twice, List<string> bare)
    {
        var (gstin, name) = (l.BuyerGstin, Clean(l.BuyerName));
        var same = name.Length > 0 ? _books.WithoutGstin(name) : "";
        if (gstin.Length == 0) return same;
        var there = _books.WithGstin(gstin);
        if (there.FirstOrDefault(a => a.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } exact) return exact;
        if (there.Count > 0) { if (there.Count > 1) twice.Add(there[0]); return there[0]; }
        if (same.Length > 0) { bare.Add(same); return same; }
        if (_new.TryGetValue(gstin, out var made)) return made.Account;
        // A new buyer must not take the name of an account that is there already.
        bool Used(string n) => _books.Has(n) || _new.Values.Any(b => b.Account.Equals(n, StringComparison.OrdinalIgnoreCase));
        var account = name.Length == 0 ? gstin : Used(name) ? $"{name[..Math.Min(name.Length, MaxName - 16)].Trim()} {gstin}" : name;
        _new[gstin] = new(account, name.Length == 0 ? gstin : name, gstin);
        return account;
    }

    /// <summary>The stock item for each row, when TallyPrime has all of them. Otherwise null.</summary>
    private List<(SaleLine Line, string Item, string Unit)>? Items(SalesDoc d)
    {
        var res = new List<(SaleLine, string, string)>();
        foreach (var l in d.Lines) if (_books.ItemOf(l, _unitCode) is { } i) res.Add((l, i.Item, i.Unit)); else return null;
        return res;
    }

    // ---- files -----------------------------------------------------------
    private static string Amount(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);
    private static string YesNo(bool v) => v ? "Yes" : "No";
    /// <summary>XML does not allow control characters, and a name is one line.</summary>
    private static string Clean(string s)
    {
        var t = string.Join(' ', new string(s.Select(c => char.IsControl(c) || char.IsSurrogate(c) || c is '\uFFFE' or '\uFFFF' ? ' ' : c).ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return t.Length > MaxName ? t[..MaxName].Trim() : t;
    }
    private static XElement El(string name, object? value) => new(name, value);
    private static XElement Name(string tag, string text) => new(tag, Clean(text));
    /// <summary>UTF-16, as TallyPrime writes its own files.</summary>
    private static byte[] Bytes(XElement x) => [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(x.ToString())];

    /// <summary>The new buyers, to import before the entries. Null when there are none.</summary>
    public byte[]? Buyers()
    {
        if (_new.Count == 0) return null;
        var from = Docs.Min(d => d.First.Date)!.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return Bytes(new("ENVELOPE", new XElement("HEADER", El("TALLYREQUEST", "Import Data")), new XElement("BODY", new XElement("IMPORTDATA", new XElement("REQUESTDESC", El("REPORTNAME", "All Masters")), new XElement("REQUESTDATA", NewBuyers.Select(Ledger))))));

        XElement Ledger(TallyBuyer b)
        {
            var state = _books.State(b.Gstin[..2]);
            return new("TALLYMESSAGE", new XElement("LEDGER", new XAttribute("NAME", b.Account), new XAttribute("ACTION", "Create"),
                El("NAME", b.Account), El("PARENT", "Sundry Debtors"), El("ISBILLWISEON", "Yes"), El("COUNTRYNAME", "India"), El("LEDSTATENAME", state), El("GSTREGISTRATIONTYPE", "Regular"), El("PARTYGSTIN", b.Gstin),
                new XElement("LEDMAILINGDETAILS.LIST", El("APPLICABLEFROM", from), El("MAILINGNAME", b.Name), El("STATE", state), El("COUNTRY", "India")),
                new XElement("LEDGSTREGDETAILS.LIST", El("APPLICABLEFROM", from), El("GSTREGISTRATIONTYPE", "Regular"), El("PLACEOFSUPPLY", state), El("GSTIN", b.Gstin))));
        }
    }

    /// <summary>The entries. Call it only when the plan is ready.</summary>
    public byte[] Entries()
    {
        if (!Ready || Docs.Count == 0) throw new InvalidOperationException("The plan is not ready.");
        var file = Bytes(new("ENVELOPE", new XElement("HEADER", El("VERSION", "1"), El("TALLYREQUEST", "Import"), El("TYPE", "Data"), El("ID", "Vouchers")),
            new XElement("BODY", new XElement("DESC"), new XElement("DATA", Docs.Select(d => new XElement("TALLYMESSAGE", Voucher(d)))))));
        Prove(file);
        return file;
    }

    /// <summary>One entry. In Tally's XML a debit is minus.</summary>
    private XElement Voucher(SalesDoc d)
    {
        var (f, type, items, registered) = (d.First, Account(TypeKey(d)), Items(d), d.First.BuyerGstin.Length > 0);
        var party = _party[d].Length > 0 ? _party[d] : Account(ConsumerKey); var ledger = _books.Masters.Ledgers.GetValueOrDefault(party); var buyer = Clean(f.BuyerName) is { Length: > 0 } n ? n : party;
        var total = d.Sum.Total + Rounding(d); string Day(DateOnly? x) => $"{x:yyyyMMdd}";
        var status = ledger is { Registration.Length: > 0 } && registered == ledger.Gstin.Length > 0 ? ledger.Registration : registered ? "Regular" : "Unregistered/Consumer";

        var v = new XElement("VOUCHER", new XAttribute("REMOTEID", Id(f.SourceKey)), new XAttribute("VCHTYPE", type), new XAttribute("ACTION", "Create"), new XAttribute("OBJVIEW", "Invoice Voucher View"),
            El("DATE", Day(f.Date)), El("EFFECTIVEDATE", Day(f.Date)), El("GSTREGISTRATIONTYPE", status), El("STATENAME", _books.State(registered ? f.BuyerGstin[..2] : f.PlaceOfSupply)), El("COUNTRYOFRESIDENCE", "India"),
            registered ? El("PARTYGSTIN", f.BuyerGstin) : null, El("PLACEOFSUPPLY", _books.State(f.PlaceOfSupply)), El("PARTYNAME", buyer), El("CMPGSTIN", _gstin), El("VOUCHERTYPENAME", type), El("PARTYLEDGERNAME", party), El("BASICBUYERNAME", buyer), El("PARTYMAILINGNAME", buyer),
            f.Number.Length > 0 ? Name("VOUCHERNUMBER", f.Number) : null, f.IsNote && f.OriginalNo.Length > 0 ? new[] { Name("REFERENCE", f.OriginalNo), f.OriginalDate is null ? null : El("REFERENCEDATE", Day(f.OriginalDate)) } : null,
            El("PERSISTEDVIEW", "Invoice Voucher View"), El("VCHENTRYMODE", items is null ? "Accounting Invoice" : "Item Invoice"), El("ISINVOICE", "Yes"), El("NARRATION", "From GST Deck, approved sales"));

        // A credit note is set against its invoice when the number is known.
        var bill = f.Doc == SaleDoc.CreditNote && f.OriginalNo.Length > 0 ? (Name: f.OriginalNo, Type: "Agst Ref") : (Name: f.Number, Type: "New Ref");
        var billwise = bill.Name.Length > 0 && (ledger?.Billwise ?? _new.ContainsKey(f.BuyerGstin));
        v.Add(Line(party, -total, true, billwise ? new XElement("BILLALLOCATIONS.LIST", Name("NAME", bill.Name), El("BILLTYPE", bill.Type), El("AMOUNT", Amount(-total))) : null));
        if (items is not null) v.Add(items.Select(i => Stock(i.Line, i.Item, i.Unit)));
        else foreach (var g in d.Lines.GroupBy(l => (Account: Account(SalesKey(l)), l.Hsn, l.Kind, l.Rate))) v.Add(Line(g.Key.Account, g.Sum(l => l.Taxable), false, Gst(g.First())));
        foreach (var g in d.Lines.SelectMany(l => Heads(l).Select(h => (Key: TaxKey(h.Head, l.Rate ?? 0), h.Amount))).Where(x => x.Amount != 0).GroupBy(x => x.Key)) v.Add(Line(Account(g.Key), g.Sum(x => x.Amount), false));
        if (Rounding(d) != 0) v.Add(Line(Account(RoundKey), Rounding(d), false));
        return v;
    }

    private static XElement Line(string account, decimal amount, bool party, params object?[] more) => new("LEDGERENTRIES.LIST", El("LEDGERNAME", account), El("ISDEEMEDPOSITIVE", YesNo(amount < 0)), El("ISPARTYLEDGER", YesNo(party)), El("AMOUNT", Amount(amount)), more);

    /// <summary>HSN code, tax status and rate of a line, so that TallyPrime does not have to take them from the account.</summary>
    private static object[] Gst(SaleLine l) =>
    [
        El("GSTOVRDNTAXABILITY", l.Kind switch { TaxKind.Exempt => "Exempt", TaxKind.NilRated => "Nil Rated", TaxKind.NonGst => "Non-GST", _ => "Taxable" }),
        .. l.Hsn.Length > 0 ? new object[] { El("GSTHSNNAME", l.Hsn) } : [],
        .. l.NoTaxKind ? [] : new[] { (Head: "CGST", Part: 2), (Head: "SGST/UTGST", Part: 2), (Head: "IGST", Part: 1) }
            .Select(h => (object)new XElement("RATEDETAILS.LIST", El("GSTRATEDUTYHEAD", h.Head), El("GSTRATEVALUATIONTYPE", "Based on Value"), El("GSTRATE", Money.Key((l.Rate ?? 0) / h.Part)))),
    ];

    private XElement Stock(SaleLine l, string item, string unit)
    {
        var (qty, amount) = ($" {Money.Key(Math.Abs(l.Quantity))} {unit}", Amount(l.Taxable)); XElement[] Counts() => [El("AMOUNT", amount), El("ACTUALQTY", qty), El("BILLEDQTY", qty)];
        return new("ALLINVENTORYENTRIES.LIST", El("STOCKITEMNAME", item), El("ISDEEMEDPOSITIVE", YesNo(l.Taxable < 0)), El("RATE", $"{Money.Key(Math.Round(Math.Abs(l.Taxable / l.Quantity), 4))}/{unit}"), Counts(), Gst(l),
            new XElement("BATCHALLOCATIONS.LIST", El("GODOWNNAME", "Main Location"), El("BATCHNAME", "Primary Batch"), El("DESTINATIONGODOWNNAME", "Main Location"), Counts()),
            new XElement("ACCOUNTINGALLOCATIONS.LIST", El("LEDGERNAME", Account(SalesKey(l))), El("ISDEEMEDPOSITIVE", YesNo(l.Taxable < 0)), El("AMOUNT", amount)));
    }

    /// <summary>
    /// TallyPrime knows an entry by this identifier. The same document always gets the same one, and no two documents share one,
    /// so that TallyPrime can recognise an entry that is imported a second time.
    /// </summary>
    private string Id(string key) => new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{_gstin}|{key}"))[..16]).ToString();

    /// <summary>Reads the file again and adds it up by account. A file that does not agree with the approved sales is never handed out.</summary>
    private void Prove(byte[] file)
    {
        var vouchers = XDocument.Parse(Encoding.Unicode.GetString(file, 2, file.Length - 2)).Descendants("VOUCHER").ToList();
        var found = new SortedDictionary<string, decimal>(StringComparer.Ordinal); var wanted = new SortedDictionary<string, decimal>(StringComparer.Ordinal);
        static void Add(SortedDictionary<string, decimal> to, string account, decimal amount) { if ((to[account] = to.GetValueOrDefault(account) + amount) == 0) to.Remove(account); }
        foreach (var v in vouchers)
        {
            var parts = v.Elements("LEDGERENTRIES.LIST").Concat(v.Elements("ALLINVENTORYENTRIES.LIST").Elements("ACCOUNTINGALLOCATIONS.LIST")).Select(e => (Account: e.Element("LEDGERNAME")!.Value, Party: e.Element("ISPARTYLEDGER")?.Value == "Yes", Amount: decimal.Parse(e.Element("AMOUNT")!.Value, CultureInfo.InvariantCulture))).ToList();
            if (parts.Sum(p => p.Amount) != 0) throw new InvalidOperationException($"Voucher {v.Element("VOUCHERNUMBER")?.Value} does not balance.");
            foreach (var p in parts.Where(p => !p.Party)) Add(found, p.Account, p.Amount);
        }
        foreach (var d in Docs)
        {
            foreach (var l in d.Lines) { Add(wanted, Account(SalesKey(l)), l.Taxable); foreach (var (head, amount) in Heads(l)) if (amount != 0) Add(wanted, Account(TaxKey(head, l.Rate ?? 0)), amount); }
            if (Rounding(d) != 0) Add(wanted, Account(RoundKey), Rounding(d));
        }
        if (vouchers.Count != Docs.Count || vouchers.Select(v => v.Attribute("REMOTEID")!.Value).Distinct().Count() != Docs.Count || !found.SequenceEqual(wanted)) throw new InvalidOperationException("The entries do not add up to the approved sales.");
    }
}
