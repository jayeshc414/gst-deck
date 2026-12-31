namespace GstDeck.Core.Sales;

/// <summary>The tables of GSTR-1 that the app fills. Corrections of earlier months (9A, 9C, 10) are made on the portal.</summary>
public enum SalesTable { T4A, T4B, T5, T6A, T6B, T6C, T7, T8, T9Reg, T9Unreg, T11A, T11B, T14 }

public sealed record RateRow(string Place, decimal Rate, SaleSum Sum);

/// <summary>One invoice or note that the return lists by number. Amounts are plus, also for credit notes, as on the portal.</summary>
public sealed record ReturnDoc(SalesTable Table, SaleDoc Doc, string Gstin, string Name, string Number, DateOnly? Date, decimal Value, string Place, SupplyKind Supply, bool ReverseCharge, string Port, string BillNo, DateOnly? BillDate, List<RateRow> Rates, string Key)
{
    /// <summary>The portal has it from the e-invoice, with the same details. It is not put in the file.</summary>
    public bool OnPortal { get; set; }
}
public sealed record FreeRow(bool Inter, bool Registered, decimal Nil, decimal Exempt, decimal NonGst);
public sealed record HsnRow(string Hsn, string Description, string Unit, decimal Quantity, decimal Rate, SaleSum Sum);
public sealed record OperatorRow(string Gstin, bool PaysTax, SaleSum Sum);
/// <param name="Count">Documents for tables that list them, otherwise rows.</param>
/// <param name="Sum">With its sign: credit notes and advances set off are minus.</param>
public sealed record TableTotal(SalesTable Table, int Count, SaleSum Sum);
/// <summary>The finest split that GSTR-3B needs.</summary>
public sealed record SalesPart(SalesTable Table, SupplyKind Supply, TaxKind Kind, string Place, decimal Rate, SaleSum Sum);

/// <summary>One GSTR-1 or IFF, ready to be shown, approved or written to a file.</summary>
public sealed class Gstr1Data
{
    public string Gstin { get; set; } = "";
    /// <summary>First day of the month that the portal names the return after. For a quarter, its last month.</summary>
    public DateOnly Month { get; set; }
    public bool Iff { get; set; }
    public List<ReturnDoc> Docs { get; set; } = [];
    public List<RateRow> Consumers { get; set; } = [];
    public List<FreeRow> Free { get; set; } = [];
    public List<RateRow> AdvancesReceived { get; set; } = [];
    public List<RateRow> AdvancesAdjusted { get; set; } = [];
    public List<HsnRow> HsnRegistered { get; set; } = [];
    public List<HsnRow> HsnConsumers { get; set; } = [];
    public bool HsnTwoParts { get; set; }
    /// <summary>Value of sales that Table 12 does not show, because they have no HSN code.</summary>
    public decimal WithoutHsn { get; set; }
    public List<OperatorRow> Operators { get; set; } = [];
    public List<IssuedRow> Issued { get; set; } = [];
    public List<TableTotal> Totals { get; set; } = [];
    public List<SalesPart> Parts { get; set; } = [];

    /// <summary>All sales of the return. Table 14 repeats sales or has those that the operator pays for, so it is not added.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public SaleSum Total => Totals.Where(t => t.Table != SalesTable.T14).Aggregate(new SaleSum(), (a, t) => a + t.Sum);
    /// <summary>Tax that the client owes. In Table 4B the buyer pays it.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public SaleSum ToPay => Totals.Where(t => t.Table is not (SalesTable.T14 or SalesTable.T4B)).Aggregate(new SaleSum(), (a, t) => a + t.Sum) with { Taxable = 0 };
}

public static class Gstr1
{
    public static string Number(SalesTable t) => t switch { SalesTable.T4A => "4A", SalesTable.T4B => "4B", SalesTable.T6A => "6A", SalesTable.T6B => "6B", SalesTable.T6C => "6C", SalesTable.T9Reg or SalesTable.T9Unreg => "9B", SalesTable.T11A => "11A", SalesTable.T11B => "11B", _ => t.ToString()[1..] };
    public static string Name(SalesTable t) => t switch
    {
        SalesTable.T4A => "Sales to registered buyers", SalesTable.T4B => "Sales on which the buyer pays the tax", SalesTable.T5 => "Large sales to consumers in other states", SalesTable.T6A => "Exports", SalesTable.T6B => "Sales to SEZ", SalesTable.T6C => "Deemed exports",
        SalesTable.T7 => "Other sales to consumers", SalesTable.T8 => "Nil rated, exempt and non-GST sales", SalesTable.T9Reg => "Credit and debit notes to registered buyers", SalesTable.T9Unreg => "Notes for exports and large consumer sales", SalesTable.T11A => "Advances received",
        SalesTable.T11B => "Advances set off against invoices", _ => "Sales where the e-commerce operator pays the tax",
    };
    /// <summary>The tables of the optional monthly file of a quarterly filer.</summary>
    public static bool InIff(SalesTable t) => t is SalesTable.T4A or SalesTable.T4B or SalesTable.T6B or SalesTable.T6C or SalesTable.T9Reg;
    /// <summary>Tables that list each document by its number.</summary>
    public static bool Lists(SalesTable t) => InIff(t) || t is SalesTable.T5 or SalesTable.T6A or SalesTable.T9Unreg;
    private static bool Registered(SaleLine l) => l.BuyerGstin.Length > 0 && !l.IsExport;

    public static SalesTable TableOf(SaleLine l, decimal docValue, SalesSetup s) => l switch
    {
        { Doc: SaleDoc.AdvanceReceived } => SalesTable.T11A, { Doc: SaleDoc.AdvanceAdjusted } => SalesTable.T11B, { Supply: SupplyKind.OperatorPays } => SalesTable.T14,
        // Exports and SEZ sales are zero-rated even when the goods are exempt at home.
        { NoTaxKind: true, IsExport: false, IsSez: false } => SalesTable.T8,
        { IsExport: true } => l.IsNote ? SalesTable.T9Unreg : SalesTable.T6A,
        { BuyerGstin.Length: > 0 } => l.IsNote ? SalesTable.T9Reg : l.IsSez ? SalesTable.T6B : l.Supply == SupplyKind.DeemedExport ? SalesTable.T6C : l.ReverseCharge ? SalesTable.T4B : SalesTable.T4A,
        _ when SalesWork.Inter(l, s.Home) => l.IsNote ? (l.OriginalLarge ?? Math.Abs(docValue) > s.ConsumerLimit) ? SalesTable.T9Unreg : SalesTable.T7 : Math.Abs(docValue) > s.ConsumerLimit ? SalesTable.T5 : SalesTable.T7,
        _ => SalesTable.T7,
    };

    /// <summary>Says in plain words why a row is in its table.</summary>
    public static string Why(SaleLine l, decimal docValue, SalesSetup s)
    {
        var t = TableOf(l, docValue, s);
        return t switch
        {
            SalesTable.T4A => "The buyer has a GSTIN, so the invoice is listed.", SalesTable.T4B => "The buyer has a GSTIN and pays the tax under reverse charge.", SalesTable.T6A => "It is an export.", SalesTable.T6B => "The buyer is an SEZ unit or developer.", SalesTable.T6C => "It is a deemed export.",
            SalesTable.T5 => $"The buyer has no GSTIN, the sale goes to another state and the invoice is above {Money.Show(s.ConsumerLimit)}.",
            SalesTable.T7 when l.IsNote => "The buyer has no GSTIN, so the note is set off against other consumer sales of the same state and rate.",
            SalesTable.T7 => $"The buyer has no GSTIN and {(SalesWork.Inter(l, s.Home) ? $"the invoice is not above {Money.Show(s.ConsumerLimit)}" : "the sale is within the state")}, so only totals by state and rate are reported.",
            SalesTable.T8 => $"{SaleWords.Label(l.Kind)}: only totals are reported.", SalesTable.T9Reg => "It is a note to a buyer with a GSTIN, so it is listed.", SalesTable.T9Unreg => l.IsExport ? "It is a note for an export." : "It is a note for a large consumer sale to another state.",
            SalesTable.T11A => "It is an advance, and no invoice was given yet.", SalesTable.T11B => "An advance of an earlier month is set off.", _ => "The e-commerce operator pays the tax, section 9(5).",
        };
    }

    /// <summary>
    /// The amounts as the return shows them. Under reverse charge the books have no tax, because the buyer pays it,
    /// but the return lists the rate and the tax.
    /// </summary>
    private static SaleSum Shown(SaleLine l, SalesTable t, string home)
    {
        var s = SaleSum.Of(l);
        if (l.Rate is not { } rate || s.Igst + s.Cgst + s.Sgst != 0 || !l.ReverseCharge || t is not (SalesTable.T4B or SalesTable.T9Reg)) return s;
        var (i, c, g) = SalesWork.TaxOn(l, rate, home);
        return s with { Igst = i, Cgst = c, Sgst = g };
    }

    /// <param name="issued">Table 13, as a person has checked it. A monthly file has none.</param>
    public static Gstr1Data Make(SalesWork w, List<IssuedRow> issued)
    {
        var s = w.Setup;
        var d = new Gstr1Data { Gstin = s.Gstin, Month = s.Month, Iff = s.Iff, HsnTwoParts = s.Rules.HsnTwoParts(s.Month) };
        var rows = new List<(SaleLine Line, SalesTable Table, SaleSum Sum)>();
        (SaleLine Line, SalesTable Table, SaleSum Sum) Sort(SalesDoc doc, SaleLine l) { var t = TableOf(l, doc.Value, s); return (l, t, Shown(l, t, s.Home)); }
        foreach (var doc in w.Docs)
        {
            var mine = doc.Lines.Select(l => Sort(doc, l)).Where(x => !s.Iff || InIff(x.Table)).ToList(); var f = doc.First;
            rows.AddRange(mine);
            foreach (var g in mine.Where(x => Lists(x.Table) && x.Sum != default).GroupBy(x => x.Table))
                d.Docs.Add(new(g.Key, f.Doc, f.BuyerGstin, f.BuyerName, f.Number, f.Date, Math.Abs(doc.Value), f.PlaceOfSupply, f.Supply, f.ReverseCharge, f.PortCode, f.ShippingBillNo, f.ShippingBillDate,
                    g.GroupBy(x => x.Line.Rate ?? 0).OrderBy(r => r.Key).Select(r => new RateRow(f.PlaceOfSupply, r.Key, f.Doc == SaleDoc.CreditNote ? -Add(r) : Add(r))).ToList(), f.SourceKey));
        }
        // An invoice in a monthly file can also have exempt items. Those wait for the quarter's return.
        var before = s.Iff ? [] : w.Reported.SelectMany(doc => doc.Lines.Select(l => Sort(doc, l))).ToList();
        rows.AddRange(before.Where(x => !InIff(x.Table)));

        string Place(SaleLine l) => l.PlaceOfSupply.Length > 0 ? l.PlaceOfSupply : s.Home;
        List<RateRow> ByRate(SalesTable t) => rows.Where(x => x.Table == t).GroupBy(x => (Place: Place(x.Line), Rate: x.Line.Rate ?? 0)).OrderBy(g => g.Key).Select(g => new RateRow(g.Key.Place, g.Key.Rate, t == SalesTable.T11B ? -Add(g) : Add(g))).Where(r => r.Sum != default).ToList();
        d.Docs = [.. d.Docs.OrderBy(x => x.Table).ThenBy(x => x.Date).ThenBy(x => x.Number, StringComparer.OrdinalIgnoreCase)];
        (d.Consumers, d.AdvancesReceived, d.AdvancesAdjusted) = (ByRate(SalesTable.T7), ByRate(SalesTable.T11A), ByRate(SalesTable.T11B));
        d.Free = rows.Where(x => x.Table == SalesTable.T8).GroupBy(x => (Inter: SalesWork.Inter(x.Line, s.Home), Registered: Registered(x.Line))).OrderByDescending(g => g.Key.Registered).ThenByDescending(g => g.Key.Inter)
            .Select(g => { decimal Of(TaxKind k) => g.Where(x => x.Line.Kind == k).Sum(x => x.Sum.Taxable); return new FreeRow(g.Key.Inter, g.Key.Registered, Of(TaxKind.NilRated), Of(TaxKind.Exempt), Of(TaxKind.NonGst)); }).ToList();
        d.Totals = rows.GroupBy(x => x.Table).OrderBy(g => g.Key).Select(g => new TableTotal(g.Key, Lists(g.Key) ? d.Docs.Count(x => x.Table == g.Key) : g.Key switch
        {
            SalesTable.T7 => d.Consumers.Count, SalesTable.T8 => d.Free.Count, SalesTable.T11A => d.AdvancesReceived.Count, SalesTable.T11B => d.AdvancesAdjusted.Count, _ => g.Select(x => x.Line.EcomGstin).Distinct().Count(),
        }, Add(g))).ToList();
        d.Parts = rows.GroupBy(x => (x.Table, x.Line.Supply, x.Line.Kind, Place: Place(x.Line), Rate: x.Line.Rate ?? 0)).OrderBy(g => g.Key).Select(g => new SalesPart(g.Key.Table, g.Key.Supply, g.Key.Kind, g.Key.Place, g.Key.Rate, Add(g))).ToList();
        if (s.Iff) return d;

        d.Issued = issued;
        // The lists of a quarter cover all of it, with the sales that a monthly file has reported.
        var all = rows.Concat(before.Where(x => InIff(x.Table))).ToList();
        d.Operators = all.Where(x => x.Line.EcomGstin.Length > 0).GroupBy(x => (Pays: x.Table == SalesTable.T14, x.Line.EcomGstin)).OrderBy(g => g.Key).Select(g => new OperatorRow(g.Key.EcomGstin, g.Key.Pays, Add(g))).ToList();
        var hsn = all.Where(x => x.Table is not (SalesTable.T11A or SalesTable.T11B or SalesTable.T14)).ToList();
        d.WithoutHsn = hsn.Where(x => x.Line.Hsn.Length == 0).Sum(x => x.Sum.Taxable);
        (d.HsnRegistered, d.HsnConsumers) = (Codes(hsn.Where(x => Registered(x.Line))), Codes(hsn.Where(x => !Registered(x.Line))));
        return d;
    }

    private static List<HsnRow> Codes(IEnumerable<(SaleLine Line, SalesTable Table, SaleSum Sum)> rows) => rows.Where(x => x.Line.Hsn.Length > 0)
        .GroupBy(x => (x.Line.Hsn, Unit: x.Line.Unit.Length > 0 ? x.Line.Unit : Hsn.IsService(x.Line.Hsn) ? Unit.None : Unit.Other, Rate: x.Line.Rate ?? 0)).OrderBy(g => g.Key)
        .Select(g => new HsnRow(g.Key.Hsn, g.Select(x => x.Line.Item).Distinct().Take(2).ToList() is [var one] ? one : "", g.Key.Unit, Money.Round(g.Sum(x => x.Line.Quantity)), g.Key.Rate, Add(g))).ToList();

    private static SaleSum Add(IEnumerable<(SaleLine Line, SalesTable Table, SaleSum Sum)> rows) => rows.Aggregate(new SaleSum(), (a, x) => a + x.Sum);
}
