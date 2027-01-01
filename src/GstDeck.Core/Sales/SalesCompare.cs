using GstDeck.Core.Matching;

namespace GstDeck.Core.Sales;

public enum CompareKind { Same, Differs, OnlyHere, OnlyThere }

/// <param name="Mine">From the sales working.</param>
/// <param name="Other">From the books or the e-invoice list.</param>
public sealed record CompareRow(CompareKind Kind, SalesDoc? Mine, SalesDoc? Other, string Reason)
{
    public SalesDoc Any => (Mine ?? Other)!;
    /// <summary>What the working has more than the other side.</summary>
    public SaleSum Difference => (Mine?.Sum ?? new()) - (Other?.Sum ?? new());
}

/// <summary>One reason why the return and the books do not add up to the same, with its part of the difference.</summary>
public sealed record VarianceRow(string Name, int Count, SaleSum Difference);

/// <summary>Compares the sales working with the books, or with the e-invoices, document by document.</summary>
public static class SalesCompare
{
    private const decimal Rounding = 1;

    /// <summary>Everything the working knows, also what goes in another return or was left out. Otherwise it would seem to be missing.</summary>
    public static List<SalesDoc> All(SalesWork w) => [.. w.Docs, .. w.Later, .. w.Reported, .. w.LeftOut];

    public static List<CompareRow> Run(IReadOnlyList<SalesDoc> mine, IReadOnlyList<SalesDoc> other)
    {
        var res = new List<CompareRow>();
        var left = other.Where(d => d.First.Number.Length > 0).ToHashSet();
        var open = new List<SalesDoc>();
        void Pair(SalesDoc a, SalesDoc b, string also)
        {
            left.Remove(b);
            var why = Differences(a, b);
            if (also.Length > 0) why.Insert(0, also);
            res.Add(new(why.Count == 0 ? CompareKind.Same : CompareKind.Differs, a, b, why.Count == 0 ? "All details agree." : string.Join(" ", why)));
        }
        // 1. The same number. Several documents can share one, so the nearest wins.
        var byNumber = left.ToLookup(d => (d.First.Doc, DocNumber.Exact(d.First.Number)));
        foreach (var a in mine.Where(d => d.First.Number.Length > 0))
        {
            var b = byNumber[(a.First.Doc, DocNumber.Exact(a.First.Number))].Where(left.Contains).OrderBy(b => b.First.BuyerGstin != a.First.BuyerGstin).ThenBy(b => b.First.Date != a.First.Date).ThenBy(b => Math.Abs(b.Value - a.Value)).FirstOrDefault();
            if (b is null) open.Add(a); else Pair(a, b, "");
        }
        // 2. The number is written in another way, with the same amounts.
        var byNormal = left.ToLookup(d => (d.First.Doc, DocNumber.Normal(d.First.Number)));
        foreach (var a in open.ToList())
            if (byNormal[(a.First.Doc, DocNumber.Normal(a.First.Number))].Where(b => left.Contains(b) && (a.Sum - b.Sum).Within(Rounding)).ToList() is [var b]) { open.Remove(a); Pair(a, b, $"The number is written as {a.First.Number} here and as {b.First.Number} there."); }
        // 3. Another number, but the same buyer, date and amounts.
        var byDay = left.ToLookup(d => (d.First.Doc, d.First.BuyerGstin, d.First.Date));
        foreach (var a in open.ToList())
            if (a.Sum.Total != 0 && byDay[(a.First.Doc, a.First.BuyerGstin, a.First.Date)].Where(b => left.Contains(b) && (a.Sum - b.Sum).Within(Rounding) && (a.First.BuyerGstin.Length > 0 || b.First.BuyerName.Equals(a.First.BuyerName, StringComparison.OrdinalIgnoreCase))).Take(2).ToList() is [var b])
            { open.Remove(a); Pair(a, b, $"The number is {a.First.Number} here and {b.First.Number} there. Buyer, date and amounts agree."); }
        res.AddRange(open.Select(a => new CompareRow(CompareKind.OnlyHere, a, null, "Only in the sales working.")));
        res.AddRange(left.Select(b => new CompareRow(CompareKind.OnlyThere, null, b, "Not in the sales working.")));
        return res;
    }

    /// <summary>Sales without a number, such as day totals, can only be compared as one sum.</summary>
    public static SaleSum Unnumbered(IEnumerable<SalesDoc> docs) => docs.Where(d => d.First.Number.Length == 0).Aggregate(new SaleSum(), (a, d) => a + d.Sum);

    /// <summary>The comparison shows if the other side has this detail right. It does not look at the others.</summary>
    public static bool Covers(SalesFixField f) => f is SalesFixField.BuyerGstin or SalesFixField.Number or SalesFixField.Date or SalesFixField.DocType or SalesFixField.PlaceOfSupply or SalesFixField.Supply or SalesFixField.ReverseCharge or SalesFixField.TaxType;

    private static List<string> Differences(SalesDoc a, SalesDoc b)
    {
        var why = new List<string>();
        var (x, y) = (a.First, b.First);
        void Text(string name, string m, string o) { if (m != o) why.Add($"{name}: {(m.Length > 0 ? m : "blank")} here, {(o.Length > 0 ? o : "blank")} there."); }
        Text("GSTIN", x.BuyerGstin, y.BuyerGstin);
        Text("Date", $"{x.Date:dd-MM-yyyy}", $"{y.Date:dd-MM-yyyy}");
        if (x.PlaceOfSupply.Length > 0 && y.PlaceOfSupply.Length > 0) Text("Place of supply", States.Name(x.PlaceOfSupply), States.Name(y.PlaceOfSupply));
        Text("Supply type", SaleWords.Label(x.Supply), SaleWords.Label(y.Supply));
        Text("Reverse charge", x.ReverseCharge ? "yes" : "no", y.ReverseCharge ? "yes" : "no");
        foreach (var (name, m, o) in Heads(a.Sum, b.Sum)) if (Math.Abs(m - o) > Rounding) why.Add($"{name}: {Money.Show(m)} here, {Money.Show(o)} there, difference {Money.Show(m - o)}.");
        return why;
    }

    public static (string Name, decimal Mine, decimal Other)[] Heads(SaleSum a, SaleSum b) => [("Taxable value", a.Taxable, b.Taxable), ("IGST", a.Igst, b.Igst), ("CGST", a.Cgst, b.Cgst), ("SGST", a.Sgst, b.Sgst), ("Cess", a.Cess, b.Cess)];

    private static SalesFinding Of(string code, SalesDoc d, string title, string reason, CompareRow r) => new(code, $"{code}|{d.First.SourceKey}", title, reason, d.First.BuyerName, d.First.BuyerGstin, d.First.Number, d.First.Date, d.Value,
        string.Join('|', new[] { r.Mine, r.Other }.Select(x => x is null ? "" : $"{Money.Key(x.Sum.Taxable)}/{Money.Key(x.Sum.Tax)}/{x.First.BuyerGstin}/{x.First.Date:yyyyMMdd}/{x.First.PlaceOfSupply}/{x.First.Supply}")), r.Mine is null ? [] : r.Mine.Lines.Select(l => l.SourceKey).Distinct().ToList());

    /// <summary>
    /// Explains the whole difference between what is reported and what the books have. The rows add up to it exactly.
    /// </summary>
    public static List<VarianceRow> Variance(SalesWork w, IReadOnlyList<SalesDoc> mine, IReadOnlyList<SalesDoc> books, IReadOnlyList<CompareRow> rows)
    {
        var out_ = w.LeftOut.ToHashSet(); var res = new List<VarianceRow>();
        bool Out(CompareRow r) => r.Mine is not null && out_.Contains(r.Mine);
        void Add(string name, IEnumerable<CompareRow> of, Func<CompareRow, SaleSum> diff) { var l = of.ToList(); if (l.Count > 0) res.Add(new(name, l.Count, l.Aggregate(new SaleSum(), (a, r) => a + diff(r)))); }
        Add("In the return, but not in the books", rows.Where(r => r.Kind == CompareKind.OnlyHere && !Out(r)), r => r.Mine!.Sum);
        Add("In the books, but not in the return", rows.Where(r => r.Kind == CompareKind.OnlyThere), r => -r.Other!.Sum);
        Add("In both, with other details or amounts", rows.Where(r => r.Kind == CompareKind.Differs && !Out(r)), r => r.Difference);
        Add("Left out of the return by a person, but in the books", rows.Where(r => Out(r) && r.Other is not null), r => -r.Other!.Sum);
        Add("Rounding", rows.Where(r => r.Kind == CompareKind.Same && !Out(r) && r.Difference != default), r => r.Difference);
        if (Unnumbered(mine.Where(d => !out_.Contains(d))) - Unnumbered(books) is var loose && loose != default) res.Add(new("Sales without a number", 0, loose));
        return res;
    }

    /// <summary>Questions from the comparison with the books.</summary>
    /// <param name="mine">The documents of the working that were compared.</param>
    public static List<SalesFinding> WithBooks(SalesWork w, IReadOnlyList<SalesDoc> mine, IReadOnlyList<SalesDoc> books, IReadOnlyList<CompareRow> rows)
    {
        var out_ = w.LeftOut.ToHashSet();
        var all = rows.Where(r => r.Kind != CompareKind.Same && (r.Mine is null || !out_.Contains(r.Mine))).Select(r => r.Kind switch
        {
            CompareKind.Differs => Of("BOOKS_DIFFER", r.Mine!, "Books and sales working do not agree", r.Reason, r),
            CompareKind.OnlyHere => Of("BOOKS_MISSING", r.Mine!, "Not in the books", "The document is in the sales working, but not in the books of this period.", r),
            _ => Of("BOOKS_ONLY", r.Other!, "In the books, but not in the sales working", $"{(r.Other!.First.Voucher.Length > 0 ? r.Other.First.Voucher : "Sale")} of {Money.Show(r.Other.Value)} in the books. If it is a sale of this period, it is missing from the return.", r),
        }).ToList();
        var (a, b) = (Unnumbered(mine.Where(d => !out_.Contains(d))), Unnumbered(books));
        if (!(a - b).Within(Rounding)) all.Add(new("BOOKS_TOTAL", "BOOKS_TOTAL|unnumbered", "Sales without a number do not agree with the books", Explain(a, b), "", "", "", null, (a - b).Total, $"{Money.Key(a.Total)}|{Money.Key(b.Total)}", []));
        return all;
    }

    private static string Explain(SaleSum a, SaleSum b) => string.Join(" ", Heads(a, b).Where(x => Math.Abs(x.Mine - x.Other) > Rounding).Select(x => $"{x.Name}: {Money.Show(x.Mine)} here, {Money.Show(x.Other)} in the books, difference {Money.Show(x.Mine - x.Other)}."));

    /// <summary>Compares with totals that a person typed from the books.</summary>
    public static List<SalesFinding> WithTotals(SaleSum mine, SaleSum typed) => (mine - typed).Within(Rounding) ? []
        : [new("BOOKS_TOTAL", "BOOKS_TOTAL|typed", "The totals do not agree with the books", Explain(mine, typed), "", "", "", null, (mine - typed).Total, string.Join('|', Heads(mine, typed).Select(x => $"{Money.Key(x.Mine)}/{Money.Key(x.Other)}")), [])];

    /// <summary>Documents for which the law asks for an e-invoice, if the client has to make them at all.</summary>
    public static bool NeedsEInvoice(SalesDoc d, SalesSetup s) => d.Lines.Any(l => l is { NoTaxKind: false } && (l.IsExport || Gstr1.InIff(Gstr1.TableOf(l, d.Value, s))));

    /// <summary>Questions from the comparison with the portal's e-invoice list.</summary>
    public static List<SalesFinding> WithEInvoices(SalesWork w, IReadOnlyList<CompareRow> rows)
    {
        var all = new List<SalesFinding>(); var out_ = w.LeftOut.ToHashSet();
        foreach (var r in rows)
        {
            var state = r.Other?.First.EInvoice ?? EInvoiceState.None; var left = r.Mine is not null && out_.Contains(r.Mine);
            if (state == EInvoiceState.CancelledButThere) all.Add(Of("EINV_NOT_REMOVED", r.Any, "Cancelled e-invoice is still in GSTR-1", $"The portal could not take it out{(r.Other!.First.Voucher.Length > 0 ? $" ({r.Other.First.Voucher})" : "")}. Delete its row in GSTR-1 on the portal.", r));
            if (state is EInvoiceState.Cancelled or EInvoiceState.CancelledButThere) { if (r.Mine is not null && !left) all.Add(Of("EINV_CANCELLED", r.Mine, "The e-invoice of this sale is cancelled", "The portal's list shows it as cancelled. Leave the sale out. If the sale is good, it needs a new invoice with a new number.", r)); }
            else if (left) { if (state == EInvoiceState.InReturn) all.Add(Of("EINV_LEFT_OUT", r.Mine!, "Left out here, but the portal has it", "A person left this sale out of the return, but the portal has put its e-invoice in GSTR-1. Delete its row there, or take the sale back in.", r)); }
            else if (r.Kind == CompareKind.Differs) all.Add(Of("EINV_DIFFERS", r.Mine!, "The e-invoice has other details", $"{r.Reason} If yours are right, the file for the portal will replace what the e-invoice put there.", r));
            else if (r.Kind == CompareKind.OnlyThere) all.Add(Of("EINV_ONLY", r.Other!, "E-invoice that is not in the sales working", $"The portal has an e-invoice of {Money.Show(r.Other!.Value)}{(state == EInvoiceState.InReturn ? " and has put it in GSTR-1" : "")}. Add the sale to the file. If the e-invoice was a mistake, cancel it, or delete its row in GSTR-1 on the portal.", r));
            else if (r.Kind == CompareKind.OnlyHere && w.Setup.MakesEInvoices && NeedsEInvoice(r.Mine!, w.Setup)) all.Add(Of("EINV_MISSING", r.Mine!, "No e-invoice for this sale", "This client must make e-invoices. Without one, the invoice does not count as a valid invoice.", r));
        }
        return all;
    }

    /// <summary>Documents that the portal has put in GSTR-1 with the same details, so they need not be in the file.</summary>
    public static HashSet<string> OnPortal(IEnumerable<CompareRow> rows) => rows.Where(r => r is { Kind: CompareKind.Same, Mine: not null, Other.First.EInvoice: EInvoiceState.InReturn }).Select(r => r.Mine!.First.SourceKey).ToHashSet();
}
