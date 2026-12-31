using System.Globalization;
using System.Text.RegularExpressions;
using GstDeck.Core.Imports;
using GstDeck.Core.Imports.Tally;

namespace GstDeck.Core.Sales;

/// <summary>An income account that was used without GST. A person says once per client if it is a sale.</summary>
public sealed record IncomeUsage(string Name, string Group, int Vouchers, decimal Amount, TaxKind? Answer);

/// <summary>What a Tally file says about itself, and the accounts that a person may have to explain.</summary>
public sealed class TallySalesDetail
{
    public string Company { get; set; } = "";
    public string CompanyGstin { get; set; } = "";
    /// <summary>GST accounts used in the month, except those that only hold input tax.</summary>
    public List<LedgerUsage> Ledgers { get; set; } = [];
    public List<IncomeUsage> Income { get; set; } = [];
    /// <summary>What was left out because Tally itself keeps it out of the accounts, such as sales orders. Blank when there was none.</summary>
    public string NotInAccounts { get; set; } = "";
    public DateOnly? FirstVoucher { get; set; }
    public DateOnly? LastVoucher { get; set; }
    public IEnumerable<LedgerUsage> Unclassified => Ledgers.Where(l => l.Class.Use == LedgerUse.Unclassified);
}

/// <summary>
/// Reads the sales of one month from a TallyPrime XML export (all masters and all vouchers), in two streaming passes.
/// The accounts of a voucher decide if it is a sale, not its type: sales of old machines and service income often sit in journals or receipts.
/// </summary>
public static partial class TallySales
{
    private const string SalesGroup = "Sales Accounts";
    private static readonly string[] IncomeGroups = ["Direct Incomes", "Indirect Incomes"];
    private static readonly string[] ValueGroups = [SalesGroup, "Direct Incomes", "Indirect Incomes", "Direct Expenses", "Indirect Expenses", "Fixed Assets", "Purchase Accounts", "Stock-in-Hand"];
    [GeneratedRegex(@"^\s*(-?[\d,]*\.?\d+)(?:-(\d+(?:\.\d+)?))?\s*([^=]*)")] private static partial Regex QuantityRx();

    private sealed record Part(string Ledger, decimal Amount, Node Node, Node? Stock = null, bool First = true);

    /// <summary>Amounts of one account: read from the vouchers, left out, and not yet explained.</summary>
    private sealed class Track
    {
        public int Vouchers, InSales;
        public decimal ReadDr, ReadCr, LeftDr, LeftCr, OpenDr, OpenCr;
        public readonly List<string> Why = [];
        public void Read(decimal a) { if (a < 0) ReadDr -= a; else ReadCr += a; }
        public void Leave(decimal a, string why) { if (a < 0) LeftDr -= a; else LeftCr += a; if (!Why.Contains(why)) Why.Add(why); }
        public void Open(decimal a) { if (a < 0) OpenDr -= a; else OpenCr += a; }
    }

    /// <param name="gstin">The client's GSTIN. One Tally company can hold several.</param>
    public static SalesImport Read(string path, SalesScope scope, string gstin, IReadOnlyDictionary<string, LedgerClass> saved, SalesAnswers answers, IEnumerable<decimal> knownRates, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var rates = knownRates.ToArray();
        var m = TallyMasters.Read(path, sales: true, ct);
        var tally = new TallySalesDetail { Company = m.Company, CompanyGstin = m.CompanyGstin };
        var res = new SalesImport { Tally = tally };
        var home = gstin[..2];

        var classes = new Dictionary<string, LedgerClass?>(StringComparer.Ordinal);
        LedgerClass? Class(string l) => classes.TryGetValue(l, out var c) ? c : classes[l] = LedgerRules.Classify(l, m.Chain(l), m.Ledgers.GetValueOrDefault(l)?.DutyHead ?? "", rates, saved.GetValueOrDefault(l));
        bool IsTax(string l) => Class(l) is { Use: not LedgerUse.Ignore };
        bool IsRound(string l) => LedgerRules.IsRoundOff(l) && !IsTax(l);
        bool IsValue(string l) => m.InGroup(l, ValueGroups) && !IsTax(l) && !IsRound(l);

        var taxes = new SortedDictionary<string, Track>(StringComparer.OrdinalIgnoreCase); var values = new SortedDictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
        Track Tax(string l) => taxes.TryGetValue(l, out var t) ? t : taxes[l] = new();
        Track Val(string l) => values.TryGetValue(l, out var t) ? t : values[l] = new();
        var income = new SortedDictionary<string, (int Vouchers, decimal Amount)>(StringComparer.OrdinalIgnoreCase);
        var notPosted = new SortedDictionary<string, (int Count, decimal Gst)>(StringComparer.OrdinalIgnoreCase);
        var otherUnits = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var saleTypes = new HashSet<string>(); var keys = new HashSet<string>(); // keys: documents already read
        var (saleTax, saleValue, rounding) = (new SaleSum(), 0m, 0m);
        int vouchers = 0, outside = 0, noDate = 0, notInBooks = 0, optional = 0, taken = 0;

        foreach (var v in TallyXml.Read(path, "VOUCHER"))
        {
            ct.ThrowIfCancellationRequested();
            if (++vouchers % 1000 == 0) progress?.Report(vouchers);
            if (TallyXml.Date(v.Get("DATE")) is not { } date)
            {
                if (v.Children.Count > 0) noDate++;
                continue;
            }
            if (tally.FirstVoucher is null || date < tally.FirstVoucher) tally.FirstVoucher = date;
            if (tally.LastVoucher is null || date > tally.LastVoucher) tally.LastVoucher = date;
            if (!scope.Takes(date)) { outside++; continue; }

            var raw = v.Get("VOUCHERTYPENAME"); if (raw.Length == 0) raw = v.VoucherTypeAttribute ?? "";
            var type = m.BaseType(raw); var no = v.Get("VOUCHERNUMBER");
            var registration = Gstin.Clean(v.Get("CMPGSTIN"));
            var elsewhere = registration.Length == 15 && registration != gstin;
            if (v.Get("ISCANCELLED") == "Yes")
            {
                notInBooks++;
                if (!elsewhere && type is "Sales" or "Credit Note" or "Debit Note") res.Cancelled.Add(new(type switch { "Credit Note" => SaleDoc.CreditNote, "Debit Note" => SaleDoc.DebitNote, _ => SaleDoc.Invoice }, no, date, raw));
                continue;
            }
            if (v.Get("ISOPTIONAL") == "Yes" || v.Get("ISDELETED") == "Yes")
            {
                notInBooks++;
                if (!elsewhere && v.Get("ISOPTIONAL") == "Yes" && type is "Sales" or "Credit Note") optional++;
                continue;
            }
            var parts = Parts(v);
            if (m.NotPosted(raw))
            {
                var had = notPosted.GetValueOrDefault(raw);
                notPosted[raw] = (had.Count + 1, had.Gst + parts.Where(p => IsTax(p.Ledger)).Sum(p => Math.Abs(p.Amount)));
                continue;
            }

            var party = v.Get("PARTYLEDGERNAME", "PARTYNAME");
            var tax = parts.Where(p => IsTax(p.Ledger)).ToList();
            var value = parts.Where(p => IsValue(p.Ledger) && p.Ledger != party).ToList();
            var round = parts.Where(p => IsRound(p.Ledger)).ToList();
            var duty = parts.Where(p => !IsTax(p.Ledger) && !IsRound(p.Ledger) && !IsValue(p.Ledger) && m.InGroup(p.Ledger, "Duties & Taxes")).ToList(); // TCS, for example
            var settle = parts.Except(tax).Except(value).Except(round).Except(duty).ToList();
            foreach (var g in tax.GroupBy(p => p.Ledger)) { var t = Tax(g.Key); t.Vouchers++; foreach (var p in g) t.Read(p.Amount); }
            foreach (var g in value.Where(p => m.InGroup(p.Ledger, SalesGroup)).GroupBy(p => p.Ledger)) { var t = Val(g.Key); t.Vouchers++; foreach (var p in g) t.Read(p.Amount); }

            var firstNote = res.Notes.Count;
            var name = party;
            if (name.Length == 0 || m.InGroup(name, "Cash-in-Hand", "Bank Accounts")) name = v.Get("PARTYNAME", "BASICBUYERNAME", "PARTYMAILINGNAME") is { Length: > 0 } b ? b : name;
            void Note(string code, string title, string detail, decimal amount) => res.Notes.Add(new(code, title, detail, no, date, name, amount));
            void LeaveAll(string why)
            {
                foreach (var p in tax) Tax(p.Ledger).Leave(p.Amount, why);
                foreach (var p in value.Where(p => m.InGroup(p.Ledger, SalesGroup))) Val(p.Ledger).Leave(p.Amount, why);
            }
            if (elsewhere)
            {
                otherUnits[registration] = otherUnits.GetValueOrDefault(registration) + 1;
                LeaveAll($"Entered under another GSTIN of the company, {registration}");
                continue;
            }

            // 1. Is it a sale?
            var sales = value.Any(p => m.InGroup(p.Ledger, SalesGroup)); var bought = value.Any(p => m.InGroup(p.Ledger, "Purchase Accounts"));
            var (worth, explicitOut, unsure) = (value.Sum(p => p.Amount), tax.Where(p => Class(p.Ledger)!.Use == LedgerUse.Output).Sum(p => p.Amount), tax.Where(p => Class(p.Ledger)!.Use is LedgerUse.Both or LedgerUse.Unclassified).Sum(p => p.Amount));
            var rcm = tax.Any(p => Class(p.Ledger)!.Use == LedgerUse.ReverseCharge || LedgerRules.IsRcm(p.Ledger)) || LedgerRules.IsRcm(raw);
            var out_ = explicitOut != 0 ? explicitOut : unsure;
            bool Other() => !bought && !rcm && settle.Count > 0 && worth != 0 && out_ != 0 && Math.Sign(worth) == Math.Sign(out_) && type is not ("Payment" or "Contra")
                && (worth > 0 ? explicitOut > 0 || type != "Debit Note" && !m.InGroup(party, "Sundry Creditors") : type == "Credit Note" || explicitOut < 0 && settle.Any(p => m.InGroup(p.Ledger, "Sundry Debtors")));
            if (sales && bought)
            {
                LeaveAll("Sales and purchases in one voucher, so a person must add the sale by hand");
                Note("SALE_AND_PURCHASE", "Sales and purchases in one voucher", "The app cannot tell which tax belongs to the sale. It was not taken in. Split the voucher in Tally and import again.", tax.Sum(p => p.Amount));
                continue;
            }
            if (sales && settle.Count == 0) { LeaveAll("Moved between accounts, with no buyer"); continue; }
            if (!sales && !Other())
            {
                if (tax.Count > 0) NotSale();
                else if (type is not ("Payment" or "Contra") && value.Count > 0 && value.All(p => m.InGroup(p.Ledger, IncomeGroups))) Income();
                continue;
            }

            void NotSale()
            {
                // A set-off moves tax between known accounts. "GST on advances" is not one of them.
                var setOff = value.Count == 0 && settle.Count == 0 && !tax.Any(p => Class(p.Ledger) is { Use: LedgerUse.Unclassified, Head: null });
                var loose = new List<Part>();
                foreach (var p in tax)
                {
                    var c = Class(p.Ledger)!;
                    var why = type is "Payment" or "Contra" ? "GST paid, or an expense paid" : rcm ? "Reverse charge on purchases"
                        : setOff ? "GST set-off" : c.IsInput && c.Use != LedgerUse.Both ? "Input tax" : c.Use != LedgerUse.Output && value.Count > 0 || p.Amount < 0 && worth < 0 ? "Tax on purchases and expenses" : "";
                    if (why.Length == 0) { why = "Output tax without a sale. See the list of findings"; if (c.Head is not null) loose.Add(p); }
                    Tax(p.Ledger).Leave(p.Amount, why);
                }
                if (loose.Count > 0) Note("OUTPUT_OUTSIDE", "Output tax without a sale", $"{type} {no} has output tax in {string.Join(", ", loose.Select(p => $"\"{p.Ledger}\"").Distinct())}, but no sales or income account. It was not taken in. Tax on an advance, free goods or a purchase return can belong in GSTR-1.", loose.Sum(p => p.Amount));
            }
            void Income()
            {
                foreach (var g in value.GroupBy(p => p.Ledger))
                {
                    var amount = g.Sum(p => p.Amount); var had = income.GetValueOrDefault(g.Key);
                    income[g.Key] = (had.Vouchers + 1, had.Amount + amount);
                    if (!answers.Income.TryGetValue(g.Key, out var kind) || kind == TaxKind.NotGiven) continue;
                    // Only its total is reported (Table 8), so no document number is needed.
                    var line = new SaleLine
                    {
                        SourceRow = vouchers, Doc = amount < 0 ? SaleDoc.CreditNote : SaleDoc.Invoice, Date = date, BuyerName = name, Kind = kind, Rate = 0, Taxable = amount, Ledgers = g.Key, Voucher = raw,
                        BuyerGstin = m.Ledgers.GetValueOrDefault(party)?.Gstin ?? "", PlaceOfSupply = Gstin.StateOf(m.Ledgers.GetValueOrDefault(party)?.Gstin) ?? States.Parse(m.Ledgers.GetValueOrDefault(party)?.State) ?? home, PlaceWorkedOut = true,
                    };
                    line.SourceKey = line.NewKey(); res.Lines.Add(line);
                    var t = Val(g.Key); t.Vouchers++; t.Read(amount); saleValue += amount;
                }
            }

            // 2. The buyer and the kind of supply.
            taken++; saleTypes.Add(raw);
            var master = m.Ledgers.GetValueOrDefault(party);
            var kindOfBuyer = v.Get("GSTREGISTRATIONTYPE") is { Length: > 0 } r ? r : master?.Registration ?? "";
            var buyer = Gstin.Clean(v.Get("PARTYGSTIN"));
            // A voucher that says "unregistered" is right for its date, even if the buyer registered later.
            if (buyer.Length == 0 && !(v.Get("GSTREGISTRATIONTYPE") is { } own && (own.Contains("Unreg", StringComparison.OrdinalIgnoreCase) || own.Contains("Consumer", StringComparison.OrdinalIgnoreCase)))) buyer = master?.Gstin ?? "";
            var heads = tax.Where(p => Class(p.Ledger)!.Head is not null).ToList();
            var inter = heads.Any(p => Class(p.Ledger)!.Head == TaxHead.Igst && p.Amount != 0);
            var nature = value.SelectMany(p => new[] { p.Node.Get("GSTOVRDNNATURE"), p.Stock?.Get("GSTOVRDNNATURE") ?? "" }).FirstOrDefault(n => n.Length > 0) ?? "";
            var said = SaleWords.Supply(nature, inter);
            var country = v.Get("COUNTRYOFRESIDENCE") is { Length: > 0 } c1 ? c1 : master?.Country ?? "";
            var place = v.Get("PLACEOFSUPPLY"); var pos = States.Parse(place) ?? "";
            var abroad = pos == "96" || pos.Length == 0 && country.Length > 0 && !country.Equals("India", StringComparison.OrdinalIgnoreCase);
            var supply = said is { Supply: not SupplyKind.Regular } s ? s.Supply : abroad ? (inter ? SupplyKind.ExportWithPayment : SupplyKind.ExportWithoutPayment)
                : kindOfBuyer.Contains("SEZ", StringComparison.OrdinalIgnoreCase) ? (inter ? SupplyKind.SezWithPayment : SupplyKind.SezWithoutPayment)
                : kindOfBuyer.Contains("Deemed", StringComparison.OrdinalIgnoreCase) ? SupplyKind.DeemedExport : SupplyKind.Regular;
            var workedOut = pos.Length == 0;
            if (workedOut)
                pos = supply is SupplyKind.ExportWithPayment or SupplyKind.ExportWithoutPayment ? "96" : Gstin.StateOf(buyer) ?? States.Parse(v.Get("STATENAME")) ?? States.Parse(master?.State)
                    ?? (heads.Any(p => Class(p.Ledger)!.Head is TaxHead.Cgst or TaxHead.Sgst && p.Amount != 0) ? home : "");
            var charge = v.Get("ISREVERSECHARGEAPPLICABLE") == "Yes";

            // 3. The document.
            var total = parts.Except(settle).Sum(p => p.Amount);
            var doc = type switch { "Credit Note" => SaleDoc.CreditNote, "Debit Note" when total > 0 => SaleDoc.DebitNote, _ => total < 0 ? SaleDoc.CreditNote : SaleDoc.Invoice };
            if (total < 0 && type is not "Credit Note") Note("SALE_NEGATIVE", "A minus sale is taken as a credit note", $"This {type} voucher reduces sales. Check that a credit note was given to the buyer.", total);
            else if (type is not ("Sales" or "Credit Note" or "Debit Note" or "Receipt")) Note("SALE_IN_JOURNAL", $"Sale entered as a {type.ToLowerInvariant()}", "It was taken in. Check that an invoice was given and that this is its number.", total);
            var diff = parts.Sum(p => p.Amount);
            if (Math.Abs(diff) > 1) Note("UNBALANCED", "Voucher debit and credit do not agree", $"They differ by {Money.Show(diff)}. The export may have left out part of this voucher.", diff);
            if (tax.Any(p => Class(p.Ledger)!.Use == LedgerUse.Input && p.Amount != 0)) Note("INPUT_IN_SALE", "An input tax account is used in a sale", $"The tax was taken as output tax: {string.Join(", ", tax.Where(p => Class(p.Ledger)!.Use == LedgerUse.Input).Select(p => p.Ledger).Distinct())}. Correct the voucher in Tally.", tax.Sum(p => p.Amount));

            // 4. Its values and tax, split by rate.
            var bases = value.Select(p => Base(p)).ToList();
            var (named, unnamed) = ByRate(heads);
            foreach (var p in tax)
            {
                var t = Tax(p.Ledger); t.InSales++;
                if (Class(p.Ledger)!.Head is null) t.Open(p.Amount);
            }
            var lines = RateSplit.Voucher(bases, named, unnamed, rates, out var extra);
            var original = doc == SaleDoc.Invoice ? "" : v.Get("REFERENCE") is { Length: > 0 } rf ? rf : settle.SelectMany(p => p.Node.All("BILLALLOCATIONS.LIST")).Where(b1 => b1.Get("BILLTYPE") == "Agst Ref").Select(b1 => b1.Get("NAME")).Distinct().ToList() is [var one] ? one : "";
            var made = new List<SaleLine>();
            foreach (var (b1, sum, rate) in lines)
            {
                var charged = sum.Igst + sum.Cgst + sum.Sgst != 0;
                made.Add(new SaleLine
                {
                    SourceRow = vouchers, Doc = doc, BuyerName = name, BuyerGstin = buyer, Number = no, Date = date, Value = Math.Abs(Money.Round(total)), PlaceOfSupply = pos, PlaceWorkedOut = workedOut, Supply = supply, ReverseCharge = charge,
                    Kind = charged ? TaxKind.Taxable : b1.Kind != TaxKind.NotGiven ? b1.Kind : supply is SupplyKind.SezWithoutPayment or SupplyKind.ExportWithoutPayment || charge ? TaxKind.Taxable : TaxKind.NotGiven,
                    Rate = rate, Taxable = sum.Taxable, Igst = sum.Igst, Cgst = sum.Cgst, Sgst = sum.Sgst, Cess = sum.Cess, Hsn = b1.Hsn, Item = b1.Item, Unit = b1.Unit, Quantity = b1.Quantity,
                    OriginalNo = original, OriginalDate = original.Length > 0 ? TallyXml.Date(v.Get("REFERENCEDATE")) : null, Irn = v.Get("IRN"), Voucher = raw, Ledgers = b1.Ledger,
                });
            }
            for (var copy = 0; made.Count > 0 && !keys.Add(made[0].NewKey()); copy++) foreach (var l in made) l.Copy = copy + 1;
            foreach (var l in made) l.SourceKey = l.NewKey();
            res.Lines.AddRange(made);

            var skipped = extra.ToHashSet();
            for (var i = 0; i < value.Count; i++)
            {
                var (p, b1) = (value[i], bases[i]); var t = Val(p.Ledger);
                if (!m.InGroup(p.Ledger, SalesGroup)) { t.Vouchers++; t.Read(p.Amount); }
                if (!skipped.Contains(b1)) { t.InSales++; saleValue += p.Amount; continue; }
                if (Math.Abs(p.Amount) < 1) { t.Leave(p.Amount, "Rounding"); continue; }
                t.Leave(p.Amount, "The tax charged shows that it is not part of the taxable value");
                Note("CHARGE_NOT_TAXED", p.Amount < 0 ? "A discount was given after the tax" : "A charge has no tax on it", p.Amount < 0
                    ? $"{Money.Show(-p.Amount)} in \"{p.Ledger}\" did not reduce the taxable value. The invoice total includes it."
                    : $"{Money.Show(p.Amount)} in \"{p.Ledger}\" is on the invoice, but no GST was charged on it. Freight, packing and similar charges normally carry the same GST as the goods.", p.Amount);
            }
            foreach (var p in heads) saleTax += Head(p);
            rounding += round.Sum(p => p.Amount);
            if (made.Count > 0) for (var i = firstNote; i < res.Notes.Count; i++) res.Notes[i] = res.Notes[i] with { DocKey = made[0].SourceKey };

            SaleBase Base(Part p)
            {
                var item = p.Stock?.Get("STOCKITEMNAME") ?? "";
                var fromItem = item.Length > 0 ? m.ItemFacts(item, date) : ("", TaxKind.NotGiven, null);
                var acc = m.Ledgers.GetValueOrDefault(p.Ledger)?.Gst;
                // What the voucher itself says comes first, then the item, then the account.
                var nodes = new[] { p.Stock, p.Node }.OfType<Node>().Distinct().ToList();
                string First(Func<Node, string> of) => nodes.Select(of).FirstOrDefault(x => x.Length > 0) ?? "";
                var hsn = First(n => Hsn.Clean(n.Get("GSTHSNNAME", "HSNCODE"))); if (hsn.Length == 0) hsn = fromItem.Item1.Length > 0 ? fromItem.Item1 : acc?.Hsn(date) ?? "";
                var kind = nodes.Select(n => SaleWords.Tax(n.Get("GSTOVRDNTAXABILITY"))).FirstOrDefault(x => x is not null) ?? SaleWords.Supply(First(n => n.Get("GSTOVRDNNATURE")), inter)?.Kind
                    ?? (fromItem.Item2 != TaxKind.NotGiven ? fromItem.Item2 : acc?.Kind(date) is { } k and not TaxKind.NotGiven ? k : m.Chain(p.Ledger).Prepend(p.Ledger).Select(SaleWords.Tax).FirstOrDefault(x => x is not null))
                    ?? (answers.Kinds.TryGetValue(item.Length > 0 ? item : p.Ledger, out var a) ? a : TaxKind.NotGiven);
                var rate = nodes.Select(GstFacts.RateOf).FirstOrDefault(x => x is not null) ?? fromItem.Item3 ?? acc?.Rate(date) ?? LedgerRules.ReadRate(p.Ledger, TaxHead.Igst, rates);
                var (qty, unit) = p.Stock is { } st && p.First ? Quantity(st.Get("BILLEDQTY", "ACTUALQTY")) : (0, "");
                return new SaleBase
                {
                    Amount = p.Amount, Rate = rate is { } x1 && (x1 == 0 || rates.Contains(x1)) ? x1 : null, Kind = kind, Hsn = hsn, Item = item, Unit = unit, Quantity = p.Amount < 0 ? -Math.Abs(qty) : Math.Abs(qty), Ledger = p.Ledger,
                    Extra = sales && !m.InGroup(p.Ledger, SalesGroup),
                };
            }
        }
        if (vouchers == 0) throw new ImportException("The file has no vouchers. Export again from Tally with all vouchers for the period.");

        res.Cancelled.RemoveAll(c => c.Doc == SaleDoc.DebitNote && !saleTypes.Contains(c.Voucher));
        Proof();
        return res;

        SaleSum Head(Part p) => Class(p.Ledger)!.Head switch { TaxHead.Igst => new(0, p.Amount, 0, 0, 0), TaxHead.Cgst => new(0, 0, p.Amount, 0, 0), TaxHead.Sgst => new(0, 0, 0, p.Amount, 0), TaxHead.Cess => new(0, 0, 0, 0, p.Amount), _ => new() };
        (Dictionary<decimal, SaleSum> Named, SaleSum Unnamed) ByRate(List<Part> tax)
        {
            var named = new Dictionary<decimal, SaleSum>(); var unnamed = new SaleSum();
            // Only one of the CGST and SGST pair may name its rate.
            var pair = tax.Where(p => Class(p.Ledger) is { Head: TaxHead.Cgst or TaxHead.Sgst, Rate: not null }).Select(p => Class(p.Ledger)!.Rate!.Value).Distinct().ToList();
            foreach (var p in tax)
            {
                var c = Class(p.Ledger)!;
                var rate = c.Head == TaxHead.Cess ? null : c.Rate ?? (c.Head != TaxHead.Igst && pair.Count == 1 ? pair[0] : null);
                if (rate is { } r) named[r] = named.GetValueOrDefault(r) + Head(p); else unnamed += Head(p);
            }
            foreach (var r in named.Where(n => n.Value == default).Select(n => n.Key).ToList()) named.Remove(r);
            return (named, unnamed);
        }
        // "2-6 Doz" is 2 dozen and 6 pieces. "10 Nos = 2 Box" gives the main unit first.
        (decimal Quantity, string Unit) Quantity(string text)
        {
            var x = QuantityRx().Match(text);
            if (!x.Success || !decimal.TryParse(x.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var q)) return (0, "");
            var name = x.Groups[3].Value.Trim(); var unit = m.Units.GetValueOrDefault(name);
            if (x.Groups[2].Success && unit is { Per: > 0 }) q += decimal.Parse(x.Groups[2].Value, CultureInfo.InvariantCulture) / unit.Per;
            if (unit is { Big.Length: > 0, Code.Length: 0 }) (name, unit) = (unit.Big, m.Units.GetValueOrDefault(unit.Big));
            return (Math.Round(q, 4), unit is { Code.Length: > 0 } ? unit.Code : name);
        }

        void Proof()
        {
            void Row(string name, decimal read, decimal left, decimal open, string why)
            {
                if (read != 0) res.Totals.Rows.Add(new ControlRow { Name = name, Read = read, LeftOut = left, NotClassified = open, InRegister = read - left - open, Why = why });
            }
            foreach (var (name, t) in taxes)
            {
                var c = Class(name)!;
                if (c is { IsInput: true, Use: not LedgerUse.Both } && t.InSales == 0) continue; // belongs to purchases
                var ask = t.OpenDr + t.OpenCr != 0;
                if (ask) c = new LedgerClass(LedgerUse.Unclassified, null, c.Rate, "Used in sales, but it is not clear if it is CGST, SGST, IGST or cess");
                tally.Ledgers.Add(new LedgerUsage { Name = name, Group = string.Join(" > ", m.Chain(name)), Class = c, Vouchers = t.Vouchers, Debit = t.ReadDr, Credit = t.ReadCr, Hint = t.InSales > 0 ? $"Used in {t.InSales} sales." : "Not used in sales." });
                var why = string.Join("; ", t.Why.Append(ask ? "NOT CLASSIFIED: " + c.Reason : "").Where(x => x.Length > 0));
                Row($"{name} (credit)", t.ReadCr, t.LeftCr, t.OpenCr, why); Row($"{name} (debit)", t.ReadDr, t.LeftDr, t.OpenDr, why);
            }
            foreach (var (name, t) in values)
            {
                var why = string.Join("; ", t.Why);
                Row($"{name} (credit)", t.ReadCr, t.LeftCr, 0, why); Row($"{name} (debit)", t.ReadDr, t.LeftDr, 0, why);
            }
            // The real proof: what the vouchers of these sales hold against what the finished rows add up to.
            var rows = SaleSum.Of(res.Lines);
            foreach (var (name, read, got) in new[] { ("Value of all sales", saleValue, rows.Taxable), ("CGST on all sales", saleTax.Cgst, rows.Cgst), ("SGST on all sales", saleTax.Sgst, rows.Sgst), ("IGST on all sales", saleTax.Igst, rows.Igst), ("Cess on all sales", saleTax.Cess, rows.Cess) })
                if (read != 0 || got != 0) res.Totals.Rows.Add(new ControlRow { Name = $"{name}, against the rows made", Read = read, InRegister = got });

            tally.Income = income.Select(i => new IncomeUsage(i.Key, string.Join(" > ", m.Chain(i.Key)), i.Value.Vouchers, i.Value.Amount, answers.Income.TryGetValue(i.Key, out var k) ? k : null)).ToList();
            var label = scope.Month.ToString("MMM yyyy", CultureInfo.InvariantCulture);
            res.Totals.Notes.Add($"{vouchers:N0} vouchers read, {taken:N0} of them sales of {label}. {outside:N0} are outside the month. {notInBooks:N0} are cancelled, optional or deleted in Tally.");
            if (rounding != 0) res.Totals.Notes.Add($"Rounding of {Money.Show(rounding)} is part of the invoice totals, not of the taxable value.");
            if (notPosted.Count > 0)
            {
                tally.NotInAccounts = $"Tally does not post these to the accounts, so they are not taken as sales: {string.Join(", ", notPosted.Select(t => $"{t.Value.Count:N0} {t.Key} (GST shown on them: {Money.Show(t.Value.Gst)})"))}.";
                res.Totals.Notes.Add(tally.NotInAccounts);
            }
            foreach (var (g, n) in otherUnits) res.Warnings.Add($"{n:N0} voucher{(n == 1 ? " was" : "s were")} entered under another GSTIN of the company, {g}, and {(n == 1 ? "is" : "are")} left out here.");
            if (optional > 0) res.Warnings.Add($"{optional:N0} sales voucher{(optional == 1 ? " is" : "s are")} marked optional in Tally, so {(optional == 1 ? "it is" : "they are")} not in the accounts and not in this return.");
            if (noDate > 0) res.Warnings.Add($"{noDate:N0} vouchers have no date and were not used.");
            if (taken == 0) res.Warnings.Add($"The file has no sales for {label}. Its vouchers run from {tally.FirstVoucher:dd-MM-yyyy} to {tally.LastVoucher:dd-MM-yyyy}.");
            else if (tally.LastVoucher < scope.End) res.Warnings.Add($"The last voucher in the file is of {tally.LastVoucher:dd-MM-yyyy}. Check that the whole month was exported.");
        }
    }

    private static List<Part> Parts(Node v)
    {
        var top = new List<Part>();
        foreach (var e in v.Children.Where(c => c.Name is "ALLLEDGERENTRIES.LIST" or "LEDGERENTRIES.LIST"))
        {
            var (ledger, amount) = (e.Get("LEDGERNAME"), TallyXml.Amount(e.Get("AMOUNT")));
            if (ledger.Length == 0) continue;
            var stock = e.All("INVENTORYALLOCATIONS.LIST").Where(i => i.Get("STOCKITEMNAME").Length > 0).Select(i => new Part(ledger, TallyXml.Amount(i.Get("AMOUNT")), i, i)).ToList();
            var rest = amount - stock.Sum(p => p.Amount);
            if (stock.Count == 0 || Math.Abs(rest) > 1) { top.Add(new(ledger, amount, e)); continue; }
            top.AddRange(stock);
            if (rest != 0) top.Add(new(ledger, rest, e));
        }
        var items = v.Children.Where(c => c.Name is "ALLINVENTORYENTRIES.LIST" or "INVENTORYENTRIES.LIST")
            .SelectMany(i => i.All("ACCOUNTINGALLOCATIONS.LIST").Where(a => a.Get("LEDGERNAME").Length > 0).Select((a, n) => new Part(a.Get("LEDGERNAME"), TallyXml.Amount(a.Get("AMOUNT")), a, i, n == 0))).ToList();
        if (items.Count == 0) return top;
        // Item invoices keep the sales account only in the stock lines. If the ledger lines already balance, the stock lines repeat them.
        if (Math.Abs(top.Sum(p => p.Amount)) > 1 || !items.Any(a => top.Any(t => t.Ledger == a.Ledger))) return [.. top, .. items];
        foreach (var g in items.GroupBy(a => a.Ledger))
        {
            var same = top.Where(t => t.Ledger == g.Key).ToList();
            if (same.Count == 0 || same.Sum(p => p.Amount) != g.Sum(p => p.Amount)) continue;
            top.RemoveAll(same.Contains); top.AddRange(g); // the same amounts, with the item named
        }
        return top;
    }
}
