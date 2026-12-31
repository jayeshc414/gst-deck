namespace GstDeck.Core.Imports.Tally;

public sealed record LedgerUsage
{
    public string Name { get; init; } = "";
    public string Group { get; init; } = "";
    public LedgerClass Class { get; set; } = null!;
    public int Vouchers { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    /// <summary>What its use in the vouchers looks like. A hint only; a person decides.</summary>
    public string Hint { get; set; } = "";
}

public sealed record TallyNote(string Code, string Title, string Detail, string VoucherNo, DateOnly? Date, string Party, decimal Amount);
public sealed record Adjustment(DateOnly Date, string VoucherNo, string VoucherType, string Ledger, decimal Credit, string Narration);

public sealed class TallyImport
{
    public string Company { get; set; } = "";
    public string CompanyGstin { get; set; } = "";
    public List<BookLine> Lines { get; } = [];
    public ControlTotals Totals { get; } = new();
    /// <summary>Every ledger that touches GST and was used in the period, or needs classifying.</summary>
    public List<LedgerUsage> Ledgers { get; } = [];
    public List<TallyNote> Notes { get; } = [];
    public List<Adjustment> Adjustments { get; } = [];
    /// <summary>Bills fully paid according to the file: party, bill reference, date the last part was paid.</summary>
    public Dictionary<(string Party, string Bill), DateOnly> Paid { get; } = [];
    /// <summary>What was left out because Tally itself keeps it out of the accounts, such as purchase orders. Blank when there was none.</summary>
    public string NotInAccounts { get; set; } = "";
    public DateOnly? FirstVoucher { get; set; }
    public DateOnly? LastVoucher { get; set; }
    public IEnumerable<LedgerUsage> Unclassified => Ledgers.Where(l => l.Class.Use == LedgerUse.Unclassified);
}

/// <summary>
/// Builds the ITC register from a TallyPrime XML export (all masters and all vouchers).
/// The file is read in two streaming passes: masters, then vouchers.
/// </summary>
public static class TallyImporter
{
    private static readonly string[] BaseGroups = ["Purchase Accounts", "Direct Expenses", "Indirect Expenses", "Fixed Assets", "Stock-in-Hand"];
    private static readonly string[] PartyGroups = ["Sundry Creditors", "Sundry Debtors"];
    private static readonly string[] StandardTypes = ["Purchase", "Journal", "Debit Note", "Credit Note", "Payment", "Receipt", "Contra", "Sales"];
    /// <summary>Orders, stock movements and provisional entries. Tally does not post them to any ledger, although they may show GST.</summary>
    private static readonly HashSet<string> OutsideAccounts = new(StringComparer.OrdinalIgnoreCase)
    {
        "Purchase Order", "Sales Order", "Job Work In Order", "Job Work Out Order", "Receipt Note", "Delivery Note", "Rejections In", "Rejections Out",
        "Material In", "Material Out", "Stock Journal", "Physical Stock", "Attendance", "Memorandum", "Reversing Journal",
    };

    private sealed record Master(string Parent, string Gstin, string DutyHead);
    private sealed class Totals
    {
        public int Vouchers; public decimal ReadDr, ReadCr, LeftDr, LeftCr, OpenDr, OpenCr;
        public readonly HashSet<string> Why = [];
        public int WithPurchase, WithSales, DebitedInPurchase;
    }

    public static TallyImport Read(string path, TaxPeriod period, IReadOnlyDictionary<string, LedgerClass> saved, IEnumerable<decimal> knownRates, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var rates = knownRates.ToArray();
        var res = new TallyImport();
        var groups = new Dictionary<string, string>(StringComparer.Ordinal);
        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        var masters = new Dictionary<string, Master>(StringComparer.Ordinal);

        foreach (var n in TallyXml.Read(path, "GROUP", "LEDGER", "VOUCHERTYPE", "SVCURRENTCOMPANY", "COMPANY"))
        {
            ct.ThrowIfCancellationRequested();
            var name = n.NameAttribute ?? "";
            switch (n.Name)
            {
                case "GROUP": groups[name] = n.Get("PARENT"); break;
                case "VOUCHERTYPE": types[name] = n.Get("PARENT"); break;
                case "SVCURRENTCOMPANY": if (res.Company.Length == 0) res.Company = n.Text; break;
                case "COMPANY": if (res.CompanyGstin.Length == 0) res.CompanyGstin = Gstin.Clean(n.Deep("GSTIN").FirstOrDefault()?.Text); break;
                case "LEDGER":
                    var gstin = n.Get("PARTYGSTIN", "GSTIN");
                    // From TallyPrime 3 the GSTIN sits in a dated list; the last one is the latest.
                    if (gstin.Length == 0) gstin = n.Deep("GSTIN").LastOrDefault(g => g.Text.Length > 0)?.Text ?? "";
                    masters[name] = new Master(n.Get("PARENT"), Gstin.Clean(gstin), n.Get("GSTDUTYHEAD"));
                    break;
            }
        }
        if (masters.Count == 0) throw new ImportException("The file has no ledger masters. Export again from Tally with all masters as well as all vouchers.");

        var chains = new Dictionary<string, string[]>(StringComparer.Ordinal);
        string[] Chain(string ledger)
        {
            if (chains.TryGetValue(ledger, out var c)) return c;
            var list = new List<string>();
            for (var p = masters.TryGetValue(ledger, out var m) ? m.Parent : ""; p.Length > 0 && !list.Contains(p); p = groups.GetValueOrDefault(p, "")) list.Add(p);
            return chains[ledger] = [.. list];
        }
        var classes = new Dictionary<string, LedgerClass?>(StringComparer.Ordinal);
        LedgerClass? Class(string ledger) => classes.TryGetValue(ledger, out var c) ? c
            : classes[ledger] = LedgerRules.Classify(ledger, Chain(ledger), masters.GetValueOrDefault(ledger)?.DutyHead ?? "", rates, saved.GetValueOrDefault(ledger));
        bool InGroup(string ledger, params string[] g) => Chain(ledger).Any(g.Contains);
        bool IsTaxLike(string l) => Class(l) is { Use: not LedgerUse.Ignore } || InGroup(l, "Duties & Taxes");
        bool IsBase(string l) => InGroup(l, BaseGroups) && !LedgerRules.IsRoundOff(l) && !IsTaxLike(l);

        var totals = new Dictionary<string, Totals>(StringComparer.Ordinal);
        Totals Tot(string l) => totals.TryGetValue(l, out var t) ? t : totals[l] = new Totals();
        var bills = new Dictionary<(string, string), List<(DateOnly Date, decimal Amount, bool New)>>();
        int outside = 0, notInBooks = 0, vouchers = 0, noDate = 0;
        var notPosted = new SortedDictionary<string, (int Count, decimal Gst)>(StringComparer.OrdinalIgnoreCase);
        var firstUse = new Dictionary<string, List<BookLine>>();

        foreach (var v in TallyXml.Read(path, "VOUCHER"))
        {
            ct.ThrowIfCancellationRequested();
            if (++vouchers % 1000 == 0) progress?.Report(vouchers);
            if (v.Get("ISCANCELLED") == "Yes" || v.Get("ISOPTIONAL") == "Yes" || v.Get("ISDELETED") == "Yes") { notInBooks++; continue; }
            if (TallyXml.Date(v.Get("DATE")) is not { } date)
            {
                if (v.Children.Count > 0) noDate++;
                continue;
            }
            if (res.FirstVoucher is null || date < res.FirstVoucher) res.FirstVoucher = date;
            if (res.LastVoucher is null || date > res.LastVoucher) res.LastVoucher = date;

            var raw = v.Get("VOUCHERTYPENAME"); if (raw.Length == 0) raw = v.VoucherTypeAttribute ?? "";
            if (OutsideAccounts.Contains(MadeFrom(raw, types)))
            {
                if (!period.Contains(date)) { outside++; continue; }
                var gst = Entries(v, [], date).Where(e => Class(e.Ledger) is not null).Sum(e => Math.Abs(e.Amount)); var sum = notPosted.GetValueOrDefault(raw);
                notPosted[raw] = (sum.Count + 1, sum.Gst + gst);
                continue;
            }
            var entries = Entries(v, bills, date);
            if (!period.Contains(date)) { outside++; continue; }

            var names = entries.Select(e => e.Ledger).ToHashSet();
            var hasSales = names.Any(n => InGroup(n, "Sales Accounts"));
            var hasPurchase = names.Any(n => InGroup(n, BaseGroups) && IsBase(n));
            foreach (var g in entries.Where(e => Class(e.Ledger) is not null).GroupBy(e => e.Ledger))
            {
                var t = Tot(g.Key); t.Vouchers++;
                if (hasSales) t.WithSales++; else if (hasPurchase) t.WithPurchase++;
                if (hasPurchase && !hasSales && g.Sum(e => e.Amount) < 0) t.DebitedInPurchase++;
                foreach (var e in g) if (e.Amount < 0) t.ReadDr -= e.Amount; else t.ReadCr += e.Amount;
            }
            void Leave(IEnumerable<Entry> list, string why)
            {
                foreach (var e in list) { var t = Tot(e.Ledger); if (e.Amount < 0) t.LeftDr -= e.Amount; else t.LeftCr += e.Amount; t.Why.Add(why); }
            }
            foreach (var e in entries)
            {
                var c = Class(e.Ledger);
                if (c is null || c.IsInput) continue;
                if (c.Use == LedgerUse.Unclassified) { var t = Tot(e.Ledger); if (e.Amount < 0) t.OpenDr -= e.Amount; else t.OpenCr += e.Amount; }
                else Leave([e], c.ByPerson ? (c.Use == LedgerUse.Output ? "A person classified it as output tax" : "A person classified it as not GST input") : c.Reason);
            }
            var input = entries.Where(e => Class(e.Ledger) is { IsInput: true } && e.Amount != 0).ToList();
            if (hasSales)
            {
                var both = input.Where(e => Class(e.Ledger)!.Use == LedgerUse.Both).ToList();
                Leave(both, "Output tax on sales, in a ledger that holds both");
                input = input.Except(both).ToList();
            }
            if (input.Count == 0) continue;

            var no = v.Get("VOUCHERNUMBER");
            var narration = v.Get("NARRATION"); var type = BaseType(raw, types);
            var party = v.Get("PARTYLEDGERNAME", "PARTYNAME");
            if (party.Length == 0) party = entries.Select(e => e.Ledger).FirstOrDefault(n => InGroup(n, PartyGroups))
                ?? entries.Select(e => e.Ledger).FirstOrDefault(n => !IsTaxLike(n) && !IsBase(n) && !LedgerRules.IsRoundOff(n))
                ?? entries.Select(e => e.Ledger).FirstOrDefault(n => Class(n) is not { IsInput: true }) ?? "";
            var gstin = Gstin.Clean(v.Get("PARTYGSTIN"));
            if (gstin.Length == 0) gstin = masters.GetValueOrDefault(party)?.Gstin ?? "";
            void Note(string code, string title, string detail, decimal amount) => res.Notes.Add(new(code, title, detail, no, date, party, amount));

            var diff = entries.Sum(e => e.Amount);
            if (Math.Abs(diff) > 1) Note("UNBALANCED", "Voucher debit and credit do not agree", $"They differ by {Money.Show(diff)}. The export may have left out part of this voucher.", diff);

            // Month-end adjustment: the input ledger is credited against output GST, GST payable or the credit
            // ledger, with no supplier and no purchase. Returns and expense reversals are not adjustments.
            var against = entries.Any(e => e.Amount < 0 && Class(e.Ledger) is not { IsInput: true } && (IsTaxLike(e.Ledger) || LedgerRules.IsControl(e.Ledger)));
            var credit = input.Sum(e => e.Amount) > 0;
            if (credit && against && !names.Any(n => InGroup(n, PartyGroups) || InGroup(n, "Purchase Accounts")))
            {
                Leave(input, "Month-end GST adjustment");
                foreach (var e in input) res.Adjustments.Add(new(date, no, type, e.Ledger, e.Amount, narration));
                var expense = names.Where(IsBase).ToList();
                if (expense.Count > 0)
                    Note("ADJUSTMENT_WITH_EXPENSE", "GST adjustment also has an expense line", $"Left out as an adjustment. Check that it does not hold an ITC reversal: {string.Join(", ", expense)}.", -input.Sum(e => e.Amount));
                continue;
            }

            foreach (var line in Lines(entries, input, Class, IsBase, rates))
            {
                line.SourceRow = vouchers; line.VoucherDate = date; line.VoucherNo = no; line.VoucherType = type; line.SupplierName = party; line.SupplierGstin = gstin;
                line.InvoiceNo = v.Get("REFERENCE"); line.InvoiceDate = TallyXml.Date(v.Get("REFERENCEDATE")); line.Narration = narration;
                line.PlaceOfSupply = States.Parse(v.Get("PLACEOFSUPPLY")) ?? v.Get("PLACEOFSUPPLY");
                line.BillRef = entries.FirstOrDefault(e => e.Bill.Length > 0 && e.Ledger == party).Bill ?? "";
                line.Ledgers = string.Join(", ", entries.Select(e => e.Ledger).Where(IsBase).Distinct());
                if (LedgerRules.IsRcm(raw) || LedgerRules.IsRcm(narration)) line.Nature = Nature.ReverseCharge;
                else if (line.Nature == Nature.Normal && raw.Contains("import", StringComparison.OrdinalIgnoreCase)) line.Nature = Nature.Import;
                if (line.Nature == Nature.Normal && line.Taxable is null && line.Tax < 0)
                {
                    line.Nature = Nature.Reversal;
                    Note("REVERSAL", "ITC reversal, no taxable value in the voucher", narration.Length > 0 ? narration : "The voucher records only the tax.", line.Tax);
                }
                res.Lines.Add(line);
                foreach (var key in new[] { line.BillRef }.Where(b => b.Length > 0).Select(b => party + "\u0001" + b))
                    (firstUse.TryGetValue(key, out var l) ? l : firstUse[key] = []).Add(line);
            }
        }
        if (vouchers == 0) throw new ImportException("The file has no vouchers. Export again from Tally with all vouchers for the period.");

        Settle(bills, res);
        foreach (var ((party, bill), paid) in res.Paid)
            if (firstUse.TryGetValue(party + "\u0001" + bill, out var list)) foreach (var l in list) l.PaymentDate = paid;

        foreach (var (name, t) in totals.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase))
        {
            var c = Class(name)!;
            if (c is { Use: LedgerUse.Output, ByPerson: false } && t.DebitedInPurchase > 0)
            {
                // Its name says output but it is used like input tax. Ask, do not drop.
                c = new LedgerClass(LedgerUse.Unclassified, c.Head, null, $"{c.Reason}, but it is debited in {t.DebitedInPurchase} purchase vouchers");
                (t.OpenDr, t.OpenCr, t.LeftDr, t.LeftCr) = (t.LeftDr, t.LeftCr, 0, 0);
                t.Why.Clear();
            }
            res.Ledgers.Add(new LedgerUsage
            {
                Name = name, Group = string.Join(" > ", Chain(name)), Class = c, Vouchers = t.Vouchers, Debit = t.ReadDr, Credit = t.ReadCr,
                Hint = t.WithPurchase > 0 && t.WithSales > 0 ? $"Used in {t.WithPurchase} purchase or expense vouchers and {t.WithSales} sales vouchers, so it may hold both."
                    : t.WithPurchase > 0 ? $"Used in {t.WithPurchase} purchase or expense vouchers, so it may be input tax."
                    : t.WithSales > 0 ? $"Used in {t.WithSales} sales vouchers, so it may be output tax." : "Used only in journals or payments.",
            });
            var why = string.Join("; ", t.Why);
            if (c.Use == LedgerUse.Unclassified) why = "NOT CLASSIFIED: " + c.Reason;
            void Row(string side, decimal read, decimal left, decimal open)
            {
                if (read != 0) res.Totals.Rows.Add(new ControlRow { Name = $"{name} ({side})", Read = read, LeftOut = left, NotClassified = open, InRegister = c.IsInput ? read - left - open : 0, Why = why });
            }
            Row("debit", t.ReadDr, t.LeftDr, t.OpenDr);
            Row("credit", t.ReadCr, t.LeftCr, t.OpenCr);
        }
        // The real proof: what the ledgers say should be in the register against what the register rows add up to.
        foreach (var head in Enum.GetValues<TaxHead>())
        {
            var ledgers = res.Ledgers.Where(l => l.Class.IsInput && l.Class.Head == head).ToList();
            if (ledgers.Count == 0) continue;
            var net = ledgers.Sum(l => { var t = totals[l.Name]; return t.ReadDr - t.LeftDr - (t.ReadCr - t.LeftCr); });
            var reg = res.Lines.Sum(l => head switch { TaxHead.Cgst => l.Cgst, TaxHead.Sgst => l.Sgst, TaxHead.Igst => l.Igst, _ => l.Cess });
            res.Totals.Rows.Add(new ControlRow { Name = $"All {head.ToString().ToUpperInvariant()} input ledgers, net, against the register", Read = net, InRegister = reg });
        }
        res.Totals.Notes.Add($"{vouchers:N0} vouchers read. {outside:N0} are outside {period.Label}. {notInBooks:N0} are cancelled, optional or deleted in Tally.");
        if (notPosted.Count > 0)
        {
            res.NotInAccounts = $"Tally does not post these to the accounts, so they are not in the register: {string.Join(", ", notPosted.Select(t => $"{t.Value.Count:N0} {t.Key} (GST shown on them: {Money.Show(t.Value.Gst)})"))}.";
            res.Totals.Notes.Add(res.NotInAccounts);
        }
        if (noDate > 0) res.Totals.Notes.Add($"{noDate:N0} vouchers have no date and were not used.");
        if (res.Adjustments.Count > 0) res.Totals.Notes.Add($"{res.Adjustments.Count:N0} month-end GST adjustment lines were left out. They are listed separately.");
        return res;
    }

    private readonly record struct Entry(string Ledger, decimal Amount, string Bill);

    private static List<Entry> Entries(Node v, Dictionary<(string, string), List<(DateOnly, decimal, bool)>> bills, DateOnly date)
    {
        var top = new List<Entry>();
        foreach (var tag in new[] { "ALLLEDGERENTRIES.LIST", "LEDGERENTRIES.LIST" })
            foreach (var e in v.All(tag))
            {
                var ledger = e.Get("LEDGERNAME");
                if (ledger.Length == 0) continue;
                var bill = "";
                foreach (var b in e.All("BILLALLOCATIONS.LIST"))
                {
                    var name = b.Get("NAME"); var kind = b.Get("BILLTYPE");
                    if (name.Length == 0 || kind is not ("New Ref" or "Agst Ref")) continue;
                    if (kind == "New Ref" && bill.Length == 0) bill = name;
                    (bills.TryGetValue((ledger, name), out var l) ? l : bills[(ledger, name)] = []).Add((date, TallyXml.Amount(b.Get("AMOUNT")), kind == "New Ref"));
                }
                top.Add(new Entry(ledger, TallyXml.Amount(e.Get("AMOUNT")), bill));
            }
        var alloc = v.Deep("ACCOUNTINGALLOCATIONS.LIST").Select(a => new Entry(a.Get("LEDGERNAME"), TallyXml.Amount(a.Get("AMOUNT")), "")).Where(a => a.Ledger.Length > 0).ToList();
        // Item invoices keep the purchase ledger only in the stock lines. If the ledger lines already balance, the stock lines repeat them.
        if (alloc.Count > 0 && (Math.Abs(top.Sum(e => e.Amount)) > 1 || !alloc.Any(a => top.Any(t => t.Ledger == a.Ledger)))) top.AddRange(alloc);
        return top;
    }

    /// <summary>The Tally type that a firm's own voucher type was made from. "PO Mumbai" gives "Purchase Order".</summary>
    private static string MadeFrom(string type, Dictionary<string, string> types)
    {
        var seen = new HashSet<string> { type };
        while (types.TryGetValue(type, out var from) && from.Length > 0 && seen.Add(from)) type = from;
        return type;
    }

    private static string BaseType(string raw, Dictionary<string, string> types)
    {
        var seen = new HashSet<string>();
        for (var p = raw; p.Length > 0 && seen.Add(p); p = types.GetValueOrDefault(p, "")) if (StandardTypes.Contains(p)) return p;
        return StandardTypes.OrderByDescending(s => s.Length).FirstOrDefault(s => raw.Contains(s, StringComparison.OrdinalIgnoreCase)) ?? raw;
    }

    /// <summary>One line per GST rate. A 2.5% CGST ledger gives only 5% rows.</summary>
    private static List<BookLine> Lines(List<Entry> entries, List<Entry> input, Func<string, LedgerClass?> cls, Func<string, bool> isBase, decimal[] rates)
    {
        var baseValue = Math.Abs(entries.Where(e => isBase(e.Ledger)).Sum(e => e.Amount));
        var allTax = Math.Abs(input.Sum(e => e.Amount));
        // Only one of the CGST and SGST pair may name its rate.
        var known = input.Select(e => cls(e.Ledger)!).Where(c => c.Head is TaxHead.Cgst or TaxHead.Sgst && c.Rate is not null).Select(c => c.Rate).Distinct().ToList();
        var groups = new List<(decimal? Rate, bool Inter, BookLine Line, HashSet<LedgerUse> Uses)>();
        BookLine Group(decimal? rate, bool inter, LedgerUse use)
        {
            var i = groups.FindIndex(g => g.Rate == rate && g.Inter == inter);
            if (i < 0) { groups.Add((rate, inter, new BookLine(), [])); i = groups.Count - 1; }
            groups[i].Uses.Add(use);
            return groups[i].Line;
        }
        foreach (var e in input)
        {
            var c = cls(e.Ledger)!;
            if (c.Head == TaxHead.Cess) continue;
            var inter = c.Head == TaxHead.Igst;
            var rate = c.Rate ?? (!inter && known.Count == 1 ? known[0] : null);
            var l = Group(rate, inter, c.Use);
            if (inter) l.Igst -= e.Amount; else if (c.Head == TaxHead.Cgst) l.Cgst -= e.Amount; else l.Sgst -= e.Amount;
        }
        groups.RemoveAll(g => g.Line.Tax == 0 && g.Line.Cgst == 0 && g.Line.Igst == 0);
        foreach (var e in input.Where(e => cls(e.Ledger)!.Head == TaxHead.Cess))
        {
            // Cess has no rate of its own here, so it goes with the largest GST line of the voucher.
            var l = groups.Count > 0 ? groups.MaxBy(g => Math.Abs(g.Line.Tax)).Line : Group(null, true, cls(e.Ledger)!.Use);
            l.Cess -= e.Amount;
        }
        foreach (var (named, _, l, uses) in groups)
        {
            var rate = named; var gst = l.Cgst + l.Sgst + l.Igst; var sign = l.Tax > 0 ? 1 : -1;
            if (rate is null && baseValue > 0 && groups.Count == 1 && gst != 0) rate = Imports.Rates.Snap(Math.Abs(gst) * 100 / baseValue, rates);
            if (l.Tax < 0 && (baseValue == 0 || Math.Abs(baseValue - allTax) < 1)) l.Taxable = null; // a reversal holds only the tax
            else if (groups.Count == 1 && baseValue > 0) l.Taxable = sign * baseValue;
            else if (rate is > 0) l.Taxable = Money.Round(gst * 100 / rate.Value); // several rates in one voucher
            l.Rate = rate;
            l.Nature = uses.Contains(LedgerUse.ReverseCharge) ? Nature.ReverseCharge : uses.Contains(LedgerUse.Import) ? Nature.Import : Nature.Normal;
        }
        return groups.Select(g => g.Line).ToList();
    }

    /// <summary>A bill is paid on the date its payments and returns reach the bill amount.</summary>
    private static void Settle(Dictionary<(string Party, string Bill), List<(DateOnly Date, decimal Amount, bool New)>> bills, TallyImport res)
    {
        foreach (var (key, moves) in bills)
        {
            var due = moves.Where(m => m.New && m.Amount > 0).Sum(m => m.Amount);
            if (due <= 0) continue;
            foreach (var m in moves.Where(m => !m.New && m.Amount < 0).OrderBy(m => m.Date))
                if ((due += m.Amount) <= 1) { res.Paid[key] = m.Date; break; }
        }
    }
}
