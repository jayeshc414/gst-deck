using System.Globalization;
using System.Text.Json.Serialization;
using GstDeck.Core.Imports;
using GstDeck.Core.Imports.Tally;

namespace GstDeck.Core.Sales;

[JsonConverter(typeof(JsonStringEnumConverter<SalesField>))]
public enum SalesField
{
    /// <summary>Nobody has said what this column is.</summary>
    Undecided,
    /// <summary>A person said to leave this column out.</summary>
    NotUsed,
    DocType, BuyerName, BuyerGstin, Number, Date, Value, PlaceOfSupply, SupplyType, TaxStatus, ReverseCharge, EcomGstin,
    Rate, Taxable, Igst, Cgst, Sgst, Cess, NilRated, Exempt, NonGst,
    Hsn, Item, Unit, Quantity, PortCode, ShippingBillNo, ShippingBillDate, OriginalNo, OriginalDate, Irn, Ledger,
}

public sealed class SalesMapping : ColumnMapping<SalesField>;

/// <summary>Which rows of a file belong to the import. A file may hold a whole quarter or year; each month is imported on its own.</summary>
/// <param name="Month">First day of the month.</param>
/// <param name="Earlier">Also take rows dated before the month. Only when a person says that they were never reported.</param>
/// <param name="Undated">Also take rows without a date.</param>
public sealed record SalesScope(DateOnly Month, bool Earlier = false, bool Undated = true)
{
    public DateOnly End => Month.AddMonths(1).AddDays(-1);
    public bool Takes(DateOnly? d) => d is { } x ? x <= End && (Earlier || x >= Month) : Undated;
}

/// <summary>Something the reader noticed that a person must look at.</summary>
/// <param name="DocKey">The document it is about. Blank when the entry was not taken in as a sale.</param>
public sealed record SalesNote(string Code, string Title, string Detail, string Number, DateOnly? Date, string Party, decimal Amount, string DocKey = "");
public sealed record CancelledDoc(SaleDoc Doc, string Number, DateOnly? Date, string Voucher = "");

public sealed class SalesImport
{
    public List<SaleLine> Lines { get; } = [];
    public ControlTotals Totals { get; } = new();
    public List<string> Warnings { get; } = [];
    public List<SalesNote> Notes { get; } = [];
    /// <summary>Documents cancelled in the books. Their numbers are needed for the list of documents issued.</summary>
    public List<CancelledDoc> Cancelled { get; } = [];
    /// <summary>Null for a sheet.</summary>
    public TallySalesDetail? Tally { get; init; }
}

/// <summary>Reads a client's sales list from Excel or CSV into the standard sales rows.</summary>
public static class SalesSheet
{
    private static readonly SalesField[] ValueFields = [SalesField.Taxable, SalesField.NilRated, SalesField.Exempt, SalesField.NonGst];
    private static readonly SalesField[] TaxFields = [SalesField.Igst, SalesField.Cgst, SalesField.Sgst, SalesField.Cess];
    private static readonly (SalesField Field, string[] Names)[] Known =
    [
        (SalesField.PlaceOfSupply, ["placeofsupply", "pos", "supplystate", "placeofsupplystate", "statepos"]),
        (SalesField.EcomGstin, ["ecommercegstin", "ecomgstin", "gstinofecommerceoperator", "ecommerceoperatorgstin", "ecogstin", "operatorgstin"]),
        (SalesField.BuyerGstin, ["gstinuinofrecipient", "gstinofrecipient", "buyergstin", "customergstin", "partygstin", "gstin", "gstinuin", "gstno", "gstnumber", "recipientgstin", "receivergstin", "buyergstno", "partygstno", "customergstno", "gstinofbuyer", "gstinofcustomer"]),
        (SalesField.OriginalNo, ["originalinvoicenumber", "originalinvoiceno", "againstinvoiceno", "againstinvoicenumber", "againstinvoice", "refinvoiceno", "invoiceadvancereceiptnumber"]),
        (SalesField.OriginalDate, ["originalinvoicedate", "againstinvoicedate", "refinvoicedate", "invoiceadvancereceiptdate"]),
        (SalesField.ShippingBillNo, ["shippingbillnumber", "shippingbillno", "sbno", "sbnumber"]),
        (SalesField.ShippingBillDate, ["shippingbilldate", "sbdate"]),
        (SalesField.PortCode, ["portcode", "port"]),
        (SalesField.Number, ["invoicenumber", "invoiceno", "invno", "billno", "billnumber", "documentnumber", "docno", "voucherno", "vouchernumber", "vchno", "vchnumber", "notenumber", "noteno", "creditnoteno", "creditnotenumber", "taxinvoiceno", "salesinvoiceno"]),
        (SalesField.Date, ["invoicedate", "invdate", "date", "billdate", "documentdate", "docdate", "voucherdate", "vchdate", "notedate", "creditnotedate"]),
        (SalesField.Value, ["invoicevalue", "totalinvoicevalue", "grosstotal", "totalamount", "invoiceamount", "billamount", "notevalue", "documentvalue", "total", "grandtotal", "netamount", "invoicetotal", "billvalue"]),
        (SalesField.SupplyType, ["invoicetype", "supplytype", "typeofsupply", "exporttype", "urtype", "supplycategory", "notesupplytype"]),
        (SalesField.DocType, ["documenttype", "doctype", "typeofdocument", "vouchertype", "vchtype", "notetype"]),
        (SalesField.TaxStatus, ["taxability", "taxstatus", "taxabilitytype"]),
        (SalesField.ReverseCharge, ["reversecharge", "rcm", "supplyattractreversecharge", "isrcm"]),
        (SalesField.Taxable, ["taxablevalue", "taxableamount", "taxable", "assessablevalue", "assessableamount", "basicvalue", "basicamount"]),
        (SalesField.Igst, ["igst", "igstamount", "integratedtax", "integratedtaxamount", "outputigst"]),
        (SalesField.Cgst, ["cgst", "cgstamount", "centraltax", "centraltaxamount", "outputcgst"]),
        (SalesField.Sgst, ["sgst", "sgstamount", "sgstutgst", "statetax", "statetaxamount", "stateuttax", "stateuttaxamount", "utgst", "outputsgst", "outpututgst"]),
        (SalesField.Cess, ["cess", "cessamount", "gstcess", "compensationcess", "outputcess"]),
        (SalesField.NilRated, ["nilrated", "nilratedsupplies", "nilratedvalue", "nilratedsales"]),
        (SalesField.Exempt, ["exempt", "exempted", "exemptvalue", "exemptedvalue", "exemptsupplies", "exemptsales", "exemptedsupplies"]),
        (SalesField.NonGst, ["nongst", "nongstsupplies", "nongstvalue", "nongstsales"]),
        (SalesField.Rate, ["gstrate", "taxrate", "rate", "rateoftax", "ratepercent"]),
        (SalesField.Hsn, ["hsn", "hsncode", "hsnsac", "hsnsaccode", "sac", "saccode", "hsnorsac"]),
        (SalesField.Unit, ["uqc", "unit", "uom", "units", "unitofmeasurement", "unitofmeasure", "unitquantitycode"]),
        (SalesField.Quantity, ["quantity", "qty", "totalquantity", "billedquantity", "billedqty"]),
        (SalesField.Item, ["item", "itemname", "itemdescription", "product", "productname", "description", "goodsdescription", "descriptionofgoods", "nameofitem", "stockitem"]),
        (SalesField.Irn, ["irn", "invoicereferencenumber", "irnnumber", "irnno"]),
        (SalesField.BuyerName, ["buyername", "customername", "customer", "receivername", "partyname", "party", "particulars", "nameofrecipient", "recipientname", "buyer", "billto", "billtoname", "clientname", "nameofcustomer", "tradename", "buyersname"]),
        (SalesField.Ledger, ["ledger", "salesledger", "salesaccount"]),
    ];

    private static bool Many(SalesField f) => ValueFields.Contains(f) || TaxFields.Contains(f);

    public static SalesMapping Suggest(List<Sheet> sheets, SalesMapping? saved) => Headings.Suggest(sheets, saved, Guess, Many);
    public static SalesMapping Fill(SalesMapping map, List<string> heads, Dictionary<string, SalesField>? saved) => Headings.Fill(map, heads, saved, Guess, Many);

    private static SalesField Guess(string header)
    {
        var key = Cells.HeaderKey(header);
        foreach (var (f, names) in Known) if (names.Contains(key)) return f;
        if (key.Contains("input") || key.Contains("purchase")) return SalesField.Undecided;
        // "Output CGST 9%", "Sales @ 18%"
        if (!key.Contains("rate"))
        {
            if (key.Contains("cgst")) return SalesField.Cgst;
            if (key.Contains("sgst") || key.Contains("utgst")) return SalesField.Sgst;
            if (key.Contains("igst")) return SalesField.Igst;
            if (key.Contains("sales") && header.Contains('%')) return SalesField.Taxable;
        }
        return SalesField.Undecided;
    }

    /// <summary>Problems that stop the import, in plain words.</summary>
    public static List<string> Problems(SalesMapping map)
    {
        var bad = new List<string>();
        var set = map.Columns.Values.ToHashSet();
        if (!ValueFields.Any(set.Contains)) bad.Add("Choose the taxable value column.");
        if (!TaxFields.Any(set.Contains) && !set.Contains(SalesField.Rate) && set.Contains(SalesField.Taxable)) bad.Add("Choose the tax columns (CGST, SGST, IGST) or the GST rate column.");
        if (!set.Contains(SalesField.Number) && set.Contains(SalesField.BuyerGstin)) bad.Add("Choose the invoice number column. Sales to registered buyers are reported invoice by invoice.");
        foreach (var g in map.Columns.Where(c => Headings.Used(c.Value) && !Many(c.Value)).GroupBy(c => c.Value).Where(g => g.Count() > 1))
            bad.Add($"{Label(g.Key)} is chosen for more than one column: {string.Join(", ", g.Select(c => c.Key))}.");
        return bad;
    }

    public static string Label(SalesField f) => f switch
    {
        SalesField.Undecided => "Not decided", SalesField.NotUsed => "Leave out", SalesField.DocType => "Document type (invoice, credit note)", SalesField.BuyerName => "Buyer's name",
        SalesField.BuyerGstin => "Buyer's GSTIN", SalesField.Number => "Invoice or note number", SalesField.Date => "Invoice or note date", SalesField.Value => "Invoice total",
        SalesField.PlaceOfSupply => "Place of supply", SalesField.SupplyType => "Supply type (normal, SEZ, export)", SalesField.TaxStatus => "Taxable, exempt or nil rated", SalesField.ReverseCharge => "Reverse charge (yes/no)",
        SalesField.EcomGstin => "E-commerce operator's GSTIN", SalesField.Rate => "GST rate", SalesField.Taxable => "Taxable value", SalesField.Igst => "IGST", SalesField.Cgst => "CGST", SalesField.Sgst => "SGST / UTGST", SalesField.Cess => "Cess",
        SalesField.NilRated => "Nil rated value", SalesField.Exempt => "Exempt value", SalesField.NonGst => "Non-GST value", SalesField.Hsn => "HSN or SAC code", SalesField.Item => "Item or description", SalesField.Unit => "Unit",
        SalesField.PortCode => "Port code", SalesField.ShippingBillNo => "Shipping bill number", SalesField.ShippingBillDate => "Shipping bill date", SalesField.OriginalNo => "Original invoice number (for notes)",
        SalesField.OriginalDate => "Original invoice date (for notes)", SalesField.Irn => "E-invoice number (IRN)", SalesField.Ledger => "Sales account", _ => f.ToString(),
    };

    /// <summary>How many rows the file has for each month. The key is null for rows without a date.</summary>
    public static List<(DateOnly? Month, int Rows)> Months(List<Sheet> sheets, SalesMapping map)
    {
        var sheet = sheets.FirstOrDefault(s => s.Name == map.Sheet);
        if (sheet is null) return [];
        var heads = Headings.Of(sheet, map.HeaderRow);
        var date = heads.FindIndex(h => map.Columns.GetValueOrDefault(h) == SalesField.Date);
        var value = Enumerable.Range(0, heads.Count).Where(i => ValueFields.Contains(map.Columns.GetValueOrDefault(heads[i]))).ToList();
        // A row without number, date and GSTIN is a total. "Total" can stand in the column of the number.
        var names = Enumerable.Range(0, heads.Count).Where(i => map.Columns.GetValueOrDefault(heads[i]) is SalesField.Number or SalesField.Date or SalesField.BuyerGstin).ToList();
        bool IsTotal(object?[] r) => r.Any(c => Cells.SaysTotal(Cells.Text(c))) && names.All(i => i >= r.Length || Cells.Text(r[i]) is var t && (t.Length == 0 || Cells.SaysTotal(t)));
        return sheet.Rows.Skip(map.HeaderRow).Where(r => !IsTotal(r) && value.Any(i => i < r.Length && Cells.TryAmount(r[i], out var a) && a != 0))
            .GroupBy(r => date >= 0 && date < r.Length && Cells.Date(r[date]) is { } d ? new DateOnly(d.Year, d.Month, 1) : (DateOnly?)null)
            .Select(g => (g.Key, g.Count())).OrderBy(g => g.Key is null).ThenBy(g => g.Key).ToList();
    }

    public static SalesImport Read(List<Sheet> sheets, SalesMapping map, SalesScope scope, IEnumerable<decimal> knownRates)
    {
        var sheet = sheets.FirstOrDefault(s => s.Name == map.Sheet) ?? throw new ImportException($"The file has no sheet called \"{map.Sheet}\".");
        var heads = Headings.Of(sheet, map.HeaderRow);
        var problems = Problems(map);
        foreach (var c in map.Columns.Where(c => Headings.Used(c.Value) && !heads.Contains(c.Key))) problems.Add($"The file has no column called \"{c.Key}\".");
        if (problems.Count > 0) throw new ImportException(string.Join("\n", problems));

        var rates = knownRates.ToArray();
        var field = heads.Select(h => map.Columns.GetValueOrDefault(h)).ToArray();
        // "Output CGST 9%" and "Sales 18%" name their rate, so one row can hold several rates.
        var headRate = heads.Select((h, i) => !h.Contains('%') ? null : field[i] switch
        {
            SalesField.Cgst => LedgerRules.ReadRate(h, TaxHead.Cgst, rates), SalesField.Sgst => LedgerRules.ReadRate(h, TaxHead.Sgst, rates),
            SalesField.Igst or SalesField.Taxable => LedgerRules.ReadRate(h, TaxHead.Igst, rates), _ => (decimal?)null,
        }).ToArray();
        var hasTax = TaxFields.Any(field.Contains);

        var res = new SalesImport();
        var file = new SaleSum(); var totalRows = new SaleSum(); var elsewhere = new SortedDictionary<string, (int Rows, SaleSum Sum)>(StringComparer.Ordinal);
        var otherTax = new decimal[heads.Count];
        List<string> badCells = [], badDates = [], notRates = [], docWords = [], supplyWords = [];
        int totals = 0; var typed = new HashSet<SaleLine>();

        for (var i = map.HeaderRow; i < sheet.Rows.Count; i++)
        {
            var row = sheet.Rows[i];
            if (row.All(c => Cells.Text(c).Length == 0)) continue;
            object? Cell(SalesField f) { var k = Array.IndexOf(field, f); return k >= 0 && k < row.Length ? row[k] : null; }
            string T(SalesField f) => Cells.Text(Cell(f));
            DateOnly? Dt(SalesField f)
            {
                if (T(f).Length == 0) return null;
                var d = Cells.Date(Cell(f));
                if (d is null) badDates.Add($"Row {i + 1}: \"{T(f)}\"");
                return d;
            }
            var value = ValueFields.ToDictionary(f => f, _ => 0m);
            var parts = new Dictionary<decimal, SaleSum>(); var plain = new SaleSum(); // amounts whose heading names a rate, and the rest
            var row0 = new SaleSum();
            for (var k = 0; k < row.Length && k < field.Length; k++)
            {
                var f = field[k];
                if (Many(f))
                {
                    if (!Cells.TryAmount(row[k], out var a, creditIsPlus: true)) { badCells.Add($"Row {i + 1}, {heads[k]}: \"{Cells.Text(row[k])}\""); continue; }
                    var one = f switch { SalesField.Igst => new SaleSum(0, a, 0, 0, 0), SalesField.Cgst => new(0, 0, a, 0, 0), SalesField.Sgst => new(0, 0, 0, a, 0), SalesField.Cess => new(0, 0, 0, 0, a), _ => new SaleSum(a, 0, 0, 0, 0) };
                    row0 += one;
                    if (ValueFields.Contains(f)) value[f] += a;
                    if (f is SalesField.NilRated or SalesField.Exempt or SalesField.NonGst) continue;
                    if (headRate[k] is { } r) { if (a != 0) parts[r] = parts.GetValueOrDefault(r) + one; } else plain += one;
                }
                else if (!Headings.Used(f) && Headings.LooksTax(heads[k]) && Cells.TryAmount(row[k], out var a)) otherTax[k] += Math.Abs(a);
            }
            // A total row has amounts but nothing that says what they are.
            var number = Cells.SaysTotal(T(SalesField.Number)) ? "" : T(SalesField.Number); var gstin = Gstin.Clean(T(SalesField.BuyerGstin));
            var says = new[] { SalesField.BuyerName, SalesField.Date, SalesField.PlaceOfSupply, SalesField.Rate, SalesField.Hsn, SalesField.Item, SalesField.DocType, SalesField.Ledger }.Count(f => T(f).Length > 0);
            if (number.Length + gstin.Length == 0 && (says == 0 || says == 1 && row.Any(c => Cells.Text(c).Contains("total", StringComparison.OrdinalIgnoreCase))))
            {
                if (row0 == default) continue; // a heading or note inside the sheet, with no money in it
                totals++; file += row0; totalRows += row0;
                continue;
            }
            if (row0 == default && number.Length + gstin.Length == 0) continue;
            file += row0;
            var date = Dt(SalesField.Date);
            if (!scope.Takes(date))
            {
                var why = date is { } x ? $"dated in {x.ToString("MMM yyyy", CultureInfo.InvariantCulture)}" : "without a date";
                var had = elsewhere.GetValueOrDefault(why); elsewhere[why] = (had.Rows + 1, had.Sum + row0);
                continue;
            }

            var docText = T(SalesField.DocType); var doc = SaleWords.Doc(docText);
            if (doc is null && docText.Length > 0) docWords.Add(docText);
            var supplyText = T(SalesField.SupplyType); var supply = SaleWords.Supply(supplyText, row0.Igst != 0);
            if (supply is null) supplyWords.Add(supplyText);
            var kind = SaleWords.Tax(T(SalesField.TaxStatus)) ?? supply?.Kind;
            var given = Rates.Read(Cell(SalesField.Rate));
            if (given is { } g && !rates.Contains(g)) { notRates.Add(T(SalesField.Rate)); given = null; }
            decimal.TryParse(T(SalesField.Quantity).Replace(",", "").Split(' ')[0], NumberStyles.Number, CultureInfo.InvariantCulture, out var qty);
            SaleLine Line(SaleSum s, decimal? rate, TaxKind? k)
            {
                var l = new SaleLine
                {
                    SourceRow = i + 1, Doc = doc ?? SaleDoc.Invoice, BuyerName = T(SalesField.BuyerName), BuyerGstin = gstin, Number = number, Date = date,
                    Value = Cells.TryAmount(Cell(SalesField.Value), out var v, creditIsPlus: true) && v != 0 ? v : null, PlaceOfSupply = States.Parse(T(SalesField.PlaceOfSupply)) ?? T(SalesField.PlaceOfSupply),
                    Supply = supply?.Supply ?? SupplyKind.Regular, ReverseCharge = SaleWords.Yes(T(SalesField.ReverseCharge)), EcomGstin = Gstin.Clean(T(SalesField.EcomGstin)),
                    Kind = k ?? TaxKind.NotGiven, Rate = rate, Taxable = s.Taxable, Igst = s.Igst, Cgst = s.Cgst, Sgst = s.Sgst, Cess = s.Cess, TaxFromRate = !hasTax && k is null or TaxKind.Taxable,
                    Hsn = Hsn.Clean(T(SalesField.Hsn)), Item = T(SalesField.Item), Unit = T(SalesField.Unit), Quantity = Math.Round(qty, 4), PortCode = T(SalesField.PortCode).ToUpperInvariant(),
                    ShippingBillNo = T(SalesField.ShippingBillNo), ShippingBillDate = Dt(SalesField.ShippingBillDate), OriginalNo = T(SalesField.OriginalNo), OriginalDate = Dt(SalesField.OriginalDate),
                    Irn = T(SalesField.Irn), Voucher = docText, Ledgers = T(SalesField.Ledger),
                };
                if (doc is not null) typed.Add(l);
                res.Lines.Add(l);
                qty = 0; // the quantity belongs to the first part only
                return l;
            }
            var before = res.Lines.Count;
            if (parts.Count > 0) foreach (var (s, r) in RateSplit.Columns(parts, plain, rates)) Line(s, r, s.Tax == 0 && kind == TaxKind.Taxable ? null : kind);
            else if (plain != default || value.Values.All(v => v == 0)) Line(plain, given ?? Rates.FromAmounts(plain.Taxable, plain.Igst + plain.Cgst + plain.Sgst, rates), kind);
            if (value[SalesField.NilRated] != 0) Line(new(value[SalesField.NilRated], 0, 0, 0, 0), 0, TaxKind.NilRated);
            if (value[SalesField.Exempt] != 0) Line(new(value[SalesField.Exempt], 0, 0, 0, 0), 0, TaxKind.Exempt);
            if (value[SalesField.NonGst] != 0) Line(new(value[SalesField.NonGst], 0, 0, 0, 0), 0, TaxKind.NonGst);
            foreach (var l in res.Lines.Skip(before)) if (l.Rate is null && l.Tax == 0 && l.Taxable != 0 && l.Kind == TaxKind.NotGiven && !l.TaxFromRate) l.Rate = 0;
        }

        badDates = badDates.Distinct().ToList();
        static string Some(IEnumerable<string> l) => string.Join(", ", l.Distinct().Take(8).Select(x => $"\"{x}\""));
        if (badCells.Count > 0) throw new ImportException($"{badCells.Count} amounts could not be read, so nothing was imported. Correct them and try again.\n" + string.Join("\n", badCells.Take(20)));
        if (notRates.Count > 0) throw new ImportException($"The column chosen as \"GST rate\" has {notRates.Count} values that are not GST rates, such as {Some(notRates)}. If it is the price of one piece, choose \"Leave out\".");
        if (docWords.Count > 0) throw new ImportException($"These document types were not understood: {Some(docWords)}. Use words such as Invoice, Credit note or Debit note, or choose \"Leave out\" for the column. Rows with a minus amount are then taken as credit notes.");
        if (supplyWords.Count > 0) throw new ImportException($"These supply types were not understood: {Some(supplyWords)}. Use words such as Regular, SEZ with payment, SEZ without payment, Deemed export, Export with payment or Export without payment. If the column says something else, choose \"Leave out\".");
        for (var k = 0; k < heads.Count; k++)
            if (otherTax[k] != 0 && field[k] == SalesField.Undecided)
                throw new ImportException($"Column \"{heads[k]}\" looks like tax and has {Money.Show(otherTax[k])} in it, but nobody has said what it is. Choose what it is, or choose \"Leave out\".");

        var turned = Signs(res, typed);
        foreach (var l in res.Lines) { if (l.Doc == SaleDoc.CreditNote) l.Quantity = -Math.Abs(l.Quantity); l.SourceKey = l.NewKey(); }
        // A numbered document with no amount at all is one that was cancelled.
        foreach (var d in res.Lines.Where(l => l.Number.Length > 0).GroupBy(l => l.SourceKey).Where(g => SaleSum.Of(g) == default && g.All(l => l.Taxable == 0)).ToList())
        {
            res.Cancelled.Add(new(d.First().Doc, d.First().Number, d.First().Date));
            res.Lines.RemoveAll(l => l.SourceKey == d.Key);
        }
        if (res.Cancelled.Count > 0) res.Warnings.Add($"{res.Cancelled.Count} document{(res.Cancelled.Count == 1 ? " has" : "s have")} no amount, so {(res.Cancelled.Count == 1 ? "it is" : "they are")} counted as cancelled: {string.Join(", ", res.Cancelled.Take(10).Select(c => c.Number))}{(res.Cancelled.Count > 10 ? " and more" : "")}.");

        // The proof is taken from the finished rows. Amounts whose sign was turned are turned back for it.
        var made = new SaleSum();
        foreach (var l in res.Lines) made += turned.Contains(l) ? -SaleSum.Of(l) : SaleSum.Of(l);
        var other = elsewhere.Values.Aggregate(new SaleSum(), (a, b) => a + b.Sum);
        var left = totalRows + other;
        var reason = string.Join("; ", (totals > 0 ? new[] { $"{totals} total row{(totals == 1 ? "" : "s")} in the file" } : []).Concat(elsewhere.Select(e => $"{e.Value.Rows} row{(e.Value.Rows == 1 ? "" : "s")} {e.Key}")));
        void Row(string name, Func<SaleSum, decimal> of, bool there)
        {
            if (there) res.Totals.Rows.Add(new ControlRow { Name = name, Read = of(file), InRegister = of(made), LeftOut = of(left), Why = of(left) != 0 ? reason : "" });
        }
        Row("Value before tax", s => s.Taxable, true); Row("IGST", s => s.Igst, field.Contains(SalesField.Igst)); Row("CGST", s => s.Cgst, field.Contains(SalesField.Cgst));
        Row("SGST / UTGST", s => s.Sgst, field.Contains(SalesField.Sgst)); Row("Cess", s => s.Cess, field.Contains(SalesField.Cess));
        for (var k = 0; k < heads.Count; k++)
            if (otherTax[k] != 0) res.Totals.Rows.Add(new ControlRow { Name = $"Column \"{heads[k]}\"", Read = otherTax[k], LeftOut = otherTax[k], Why = "Marked \"Leave out\" in the column mapping" });

        res.Totals.Notes.Add($"{res.Lines.Count:N0} rows made for {scope.Month.ToString("MMM yyyy", CultureInfo.InvariantCulture)}.{(reason.Length > 0 ? $" Left out: {reason}." : "")}");
        if (turned.Count > 0) res.Totals.Notes.Add($"{turned.Count} credit note rows had plus amounts in the file. They are held as minus amounts, because they reduce sales.");
        var guessed = res.Lines.Count(l => l.Doc == SaleDoc.CreditNote && !typed.Contains(l));
        if (guessed > 0) res.Warnings.Add($"{guessed} row{(guessed == 1 ? " has" : "s have")} a minus amount and no document type. {(guessed == 1 ? "It is" : "They are")} taken as credit notes.");
        if (totals == 1 && totalRows.Taxable != 0 && file.Taxable - totalRows.Taxable != totalRows.Taxable) res.Warnings.Add($"The file's own total of the value before tax is {Money.Show(totalRows.Taxable)}, but its rows add up to {Money.Show(file.Taxable - totalRows.Taxable)}.");
        if (!hasTax) res.Warnings.Add("The file has no tax columns. The tax was worked out from the rate and the place of supply, as the portal's own offline tool does. Compare the totals with the books.");
        if (badDates.Count > 0) res.Warnings.Add($"{badDates.Count} date{(badDates.Count == 1 ? "" : "s")} could not be read and {(badDates.Count == 1 ? "is" : "are")} blank here: {string.Join(", ", badDates.Take(5))}.");
        var early = res.Lines.Count(l => l.Date < scope.Month);
        if (early > 0) res.Warnings.Add($"{early} row{(early == 1 ? " is" : "s are")} dated before {scope.Month.ToString("MMMM yyyy", CultureInfo.InvariantCulture)}. Check that they were never reported before.");
        if (res.Lines.Count + res.Cancelled.Count + elsewhere.Count == 0) throw new ImportException("No sales rows were found. Check the sheet and the heading row.");
        return res;
    }

    /// <summary>Credit notes are held as minus amounts. A minus document without a type is a credit note. Returns the rows whose sign was turned.</summary>
    private static HashSet<SaleLine> Signs(SalesImport res, HashSet<SaleLine> typed)
    {
        var turned = new HashSet<SaleLine>();
        foreach (var d in res.Lines.GroupBy(l => (l.Doc, l.BuyerGstin, l.Number, l.Date, Row: l.Number.Length == 0 ? l.SourceRow : 0)))
        {
            var sum = SaleSum.Of(d).Total;
            if (!typed.Contains(d.First())) { if (sum < 0) foreach (var l in d) l.Doc = SaleDoc.CreditNote; }
            else if (d.Key.Doc is SaleDoc.CreditNote or SaleDoc.AdvanceAdjusted && sum > 0) foreach (var l in d) { Turn(l); turned.Add(l); }
        }
        return turned;
    }

    private static void Turn(SaleLine l) => (l.Taxable, l.Igst, l.Cgst, l.Sgst, l.Cess, l.Quantity) = (-l.Taxable, -l.Igst, -l.Cgst, -l.Sgst, -l.Cess, -Math.Abs(l.Quantity));
}
