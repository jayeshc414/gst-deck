using System.Globalization;

namespace GstDeck.Core.Sales;

/// <summary>Everything outside the rows that a return depends on.</summary>
/// <param name="gstin">The client's GSTIN.</param>
/// <param name="start">First day of the first month of the return.</param>
/// <param name="end">Last day of the return's period.</param>
public sealed class SalesSetup(string gstin, DateOnly start, DateOnly end, RuleBook rules)
{
    public string Gstin { get; } = gstin;
    public DateOnly Start { get; } = start;
    public DateOnly End { get; } = end;
    public RuleBook Rules { get; } = rules;
    /// <summary>Turnover of the year before was above the limit for longer HSN codes.</summary>
    public bool LargeTurnover { get; init; }
    public bool MakesEInvoices { get; init; }
    /// <summary>The optional monthly file of a quarterly filer. It has only sales to registered buyers.</summary>
    public bool Iff { get; init; }

    public string Home => Gstin[..2];
    /// <summary>First day of the last month. Its rules apply to the whole return.</summary>
    public DateOnly Month { get; } = new(end.Year, end.Month, 1);
    public decimal ConsumerLimit { get; } = rules.ConsumerInvoiceLimit(new(end.Year, end.Month, 1));
    public int HsnDigits => Rules.HsnDigits(Month, LargeTurnover);
    /// <summary>"October 2026" or "July to September 2026".</summary>
    public string Period() => Start == Month ? $"{Start.ToString("MMMM yyyy", CultureInfo.InvariantCulture)}" : $"{Start.ToString("MMMM", CultureInfo.InvariantCulture)} to {Month.ToString("MMMM yyyy", CultureInfo.InvariantCulture)}";
}

/// <summary>
/// The sales working of one return: the rows as imported, with the saved answers and corrections on top.
/// It is made again each time, so a correction can always be taken back.
/// </summary>
public sealed class SalesWork
{
    public required SalesSetup Setup { get; init; }
    /// <summary>Documents that go in the return.</summary>
    public List<SalesDoc> Docs { get; private set; } = [];
    /// <summary>Documents that a person left out.</summary>
    public List<SalesDoc> LeftOut { get; private set; } = [];
    /// <summary>Documents of the period that a monthly file has reported already.</summary>
    public List<SalesDoc> Reported { get; private set; } = [];
    /// <summary>For a monthly file: consumer sales and others that have to wait for the quarter's return.</summary>
    public List<SalesDoc> Later { get; private set; } = [];
    /// <summary>Corrections that no longer fit, because the file has changed.</summary>
    public List<SalesFix> Loose { get; } = [];
    public IEnumerable<SaleLine> Lines => Docs.SelectMany(d => d.Lines);

    /// <param name="rows">Rows as imported. They are changed in place, so pass copies.</param>
    public static SalesWork Build(IReadOnlyList<SaleLine> rows, SalesSetup setup, SalesAnswers answers, IEnumerable<SalesFix> fixes)
    {
        var w = new SalesWork { Setup = setup };
        var found = SalesFixes.Find(rows, fixes, w.Loose); // against what the file says, before anything is changed
        answers.Apply(rows, setup.Rules.Units(setup.Month));
        foreach (var (fix, lines) in found) foreach (var l in lines) SalesFixes.Set(l, fix);
        foreach (var l in rows)
        {
            if (l.PlaceOfSupply.Length == 0 && (l.IsExport ? "96" : Gstin.StateOf(l.BuyerGstin) ?? (l.Cgst + l.Sgst != 0 && l.Igst == 0 ? setup.Home : null)) is { } place) (l.PlaceOfSupply, l.PlaceWorkedOut) = (place, true);
            if (l.Kind == TaxKind.NotGiven && (l.Tax != 0 || l.TaxFree || l.ReverseCharge && l.Rate is not 0 || l.TaxFromRate && l.Rate > 0)) l.Kind = TaxKind.Taxable;
            if (l.TaxFromRate && l.Rate is { } rate && l is { NoTaxKind: false, TaxFree: false, ReverseCharge: false, Supply: not SupplyKind.OperatorPays }) (l.Igst, l.Cgst, l.Sgst) = TaxOn(l, rate, setup.Home);
        }
        (w.Reported, w.LeftOut, w.Docs) = (SalesDoc.Of(rows.Where(l => l.Reported)), SalesDoc.Of(rows.Where(l => !l.Reported && l.Excluded)), SalesDoc.Of(rows.Where(l => !l.Reported && !l.Excluded)));
        w.FindOriginals();
        if (setup.Iff) (w.Docs, w.Later) = (w.Docs.Where(InIff).ToList(), w.Docs.Where(d => !InIff(d)).ToList());
        return w;

        bool InIff(SalesDoc d) => d.Lines.Any(l => Gstr1.InIff(Gstr1.TableOf(l, d.Value, setup)));
    }

    /// <summary>A note to a consumer is reported like its invoice. When that invoice is here too, its size is known.</summary>
    private void FindOriginals()
    {
        var notes = Docs.Where(d => d.First is { IsNote: true, BuyerGstin.Length: 0, OriginalLarge: null, OriginalNo.Length: > 0 }).ToList();
        if (notes.Count == 0) return;
        var invoices = Docs.Where(d => d.First.Doc == SaleDoc.Invoice && d.First.Number.Length > 0).ToLookup(d => d.First.Number, StringComparer.OrdinalIgnoreCase);
        foreach (var n in notes)
            if (invoices[n.First.OriginalNo].ToList() is [var one]) foreach (var l in n.Lines) l.OriginalLarge = Math.Abs(one.Value) > Setup.ConsumerLimit;
    }

    /// <summary>IGST when the sale leaves the state, and always for exports and SEZ.</summary>
    public static bool Inter(SaleLine l, string home) => l.IsExport || l.IsSez || l.PlaceOfSupply.Length > 0 && l.PlaceOfSupply != home;

    internal static (decimal Igst, decimal Cgst, decimal Sgst) TaxOn(SaleLine l, decimal rate, string home) => Inter(l, home) ? (Money.Round(l.Taxable * rate / 100), 0, 0) : (0, Money.Round(l.Taxable * rate / 200), Money.Round(l.Taxable * rate / 200));
}
