using System.Globalization;
using GstDeck.Core.Imports;

namespace GstDeck.Core.Sales;

/// <summary>What a person can correct on a document. The file itself is never changed.</summary>
public enum SalesFixField { LeaveOut, DocType, BuyerGstin, Number, Date, PlaceOfSupply, Supply, ReverseCharge, EcomGstin, Rate, Kind, TaxType, OriginalLarge, PortCode, ShippingBillNo, ShippingBillDate }

/// <param name="DocKey">The document as the file names it.</param>
/// <param name="From">What the file says. After a new import the correction is used only if the file still says this.</param>
public sealed record SalesFix(string DocKey, SalesFixField Field, string From, string To);

public static class SalesFixes
{
    public const string Inter = "IGST", Intra = "CGST+SGST", Yes = "Yes", No = "No";
    private const string Both = "IGST and CGST+SGST", Unequal = "CGST and SGST that are not equal";

    public static string Label(SalesFixField f) => f switch
    {
        SalesFixField.LeaveOut => "Left out of the return", SalesFixField.DocType => "Document type", SalesFixField.BuyerGstin => "Buyer's GSTIN", SalesFixField.PlaceOfSupply => "Place of supply", SalesFixField.Supply => "Supply type",
        SalesFixField.ReverseCharge => "Reverse charge", SalesFixField.EcomGstin => "E-commerce operator's GSTIN", SalesFixField.Rate => "GST rate", SalesFixField.Kind => "Why there is no tax", SalesFixField.TaxType => "Type of tax",
        SalesFixField.OriginalLarge => "The original invoice was a large one", SalesFixField.PortCode => "Port code", SalesFixField.ShippingBillNo => "Shipping bill number", SalesFixField.ShippingBillDate => "Shipping bill date", _ => f.ToString(),
    };

    /// <summary>A stored value in words, for lists and the history.</summary>
    public static string Say(SalesFixField f, string value) => value.Length == 0 ? "blank" : f switch
    {
        SalesFixField.PlaceOfSupply => States.Name(value), SalesFixField.Rate => value + "%", SalesFixField.Supply => SaleWords.Label(Enum.Parse<SupplyKind>(value)), SalesFixField.Kind => SaleWords.Label(Enum.Parse<TaxKind>(value)),
        SalesFixField.DocType => SaleWords.Label(Enum.Parse<SaleDoc>(value)), _ => value,
    };

    private static string Date(DateOnly? d) => d?.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture) ?? "";

    /// <summary>The value of a field, as text. Leaving out goes by the amounts, so that a changed document is asked about again.</summary>
    public static string Get(IReadOnlyList<SaleLine> doc, SaleLine l, SalesFixField f)
    {
        if (f == SalesFixField.LeaveOut) { var all = SaleSum.Of(doc); return $"{Money.Key(all.Taxable)}/{Money.Key(all.Tax)}"; }
        if (f == SalesFixField.TaxType) { var t = SaleSum.Of(doc); return t.Igst != 0 ? t.Cgst + t.Sgst != 0 ? Both : Inter : t.Cgst + t.Sgst == 0 ? "" : Math.Abs(t.Cgst - t.Sgst) > SalesChecks.HalfTolerance ? Unequal : Intra; }
        return f switch
        {
            SalesFixField.DocType => l.Doc.ToString(), SalesFixField.BuyerGstin => l.BuyerGstin, SalesFixField.Number => l.Number, SalesFixField.Date => Date(l.Date), SalesFixField.PlaceOfSupply => l.PlaceOfSupply, SalesFixField.Supply => l.Supply.ToString(),
            SalesFixField.ReverseCharge => l.ReverseCharge ? Yes : No, SalesFixField.EcomGstin => l.EcomGstin, SalesFixField.Rate => Money.Key(l.Rate), SalesFixField.Kind => l.Kind.ToString(), SalesFixField.OriginalLarge => l.OriginalLarge is { } b ? b ? Yes : No : "",
            SalesFixField.PortCode => l.PortCode, SalesFixField.ShippingBillNo => l.ShippingBillNo, SalesFixField.ShippingBillDate => Date(l.ShippingBillDate), _ => "",
        };
    }

    /// <summary>Checks and tidies what a person typed. Throws <see cref="FormatException"/> with a plain reason.</summary>
    public static string Clean(SalesFixField f, string text)
    {
        text = text.Trim();
        static string Bad(string why) => throw new FormatException(why);
        return f switch
        {
            SalesFixField.BuyerGstin => text.Length == 0 ? "" : Gstin.Problem(text) is { } p ? Bad(p + ".") : Gstin.Clean(text), SalesFixField.EcomGstin => Gstin.Problem(text) is { } p ? Bad(p + ".") : Gstin.Clean(text),
            SalesFixField.Number => SalesChecks.NumberProblem(text, 16) is { } p ? Bad(p) : text, SalesFixField.PlaceOfSupply => States.Parse(text) ?? Bad("Choose a state."),
            SalesFixField.Date or SalesFixField.ShippingBillDate => Cells.Date(text) is { } d ? Date(d) : Bad("Type the date as day, month and year, for example 05-10-2026."),
            SalesFixField.Rate => decimal.TryParse(text.TrimEnd('%', ' '), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var r) && r <= 100 ? Money.Key(r) : Bad("Type the full GST rate, for example 18."),
            SalesFixField.DocType => Enum.TryParse<SaleDoc>(text, out _) ? text : Bad("Choose a document type."), SalesFixField.Supply => Enum.TryParse<SupplyKind>(text, out _) ? text : Bad("Choose a supply type."),
            SalesFixField.Kind => Enum.TryParse<TaxKind>(text, out var k) && k != TaxKind.NotGiven ? text : Bad("Choose what it is."), SalesFixField.TaxType => text is Inter or Intra ? text : Bad("Choose IGST, or CGST and SGST."),
            SalesFixField.ReverseCharge or SalesFixField.OriginalLarge => text is Yes or No ? text : Bad("Choose yes or no."), SalesFixField.LeaveOut => text == Yes ? text : Bad("Take the correction back instead."),
            _ => text.Length > 0 ? text.ToUpperInvariant() : Bad("Type a value."),
        };
    }

    /// <summary>Turns a correction made on the screen into one against what the file says.</summary>
    /// <param name="raw">The document's rows as the file has them.</param>
    /// <param name="now">The same rows, in the same order, as the working shows them.</param>
    /// <param name="only">Correct only the rows that show this value now. Used when one of several rates is wrong.</param>
    public static List<SalesFix> Make(IReadOnlyList<SaleLine> raw, IReadOnlyList<SaleLine> now, SalesFixField field, string to, string? only = null) =>
        raw.Where((_, i) => only is null || Get(now, now[i], field) == only).Select(l => new SalesFix(l.SourceKey, field, Get(raw, l, field), to)).Distinct().ToList();

    /// <summary>Finds the rows that each correction is for. Call it before anything else changes the rows.</summary>
    internal static List<(SalesFix Fix, List<SaleLine> Lines)> Find(IReadOnlyList<SaleLine> raw, IEnumerable<SalesFix> fixes, List<SalesFix> loose)
    {
        var list = fixes.ToList(); var res = new List<(SalesFix, List<SaleLine>)>();
        if (list.Count == 0) return res;
        var wanted = list.Select(f => f.DocKey).ToHashSet();
        // A document that is filed can be in the file again with other amounts. Both keep their own amounts.
        var docs = raw.Where(l => wanted.Contains(l.SourceKey)).GroupBy(l => (l.SourceKey, l.Reported)).Select(g => g.ToList()).ToLookup(g => g[0].SourceKey);
        foreach (var f in list)
            if (docs[f.DocKey].SelectMany(doc => doc.Where(l => Get(doc, l, f.Field) == f.From)).ToList() is { Count: > 0 } hit) res.Add((f, hit)); else loose.Add(f);
        return res;
    }

    internal static void Set(SaleLine l, SalesFix fix)
    {
        var to = fix.To;
        switch (fix.Field)
        {
            case SalesFixField.LeaveOut: l.Excluded = to == Yes; break;
            case SalesFixField.DocType: l.Doc = Enum.Parse<SaleDoc>(to); break;
            case SalesFixField.BuyerGstin: l.BuyerGstin = to; break;
            case SalesFixField.Number: l.Number = to; break;
            case SalesFixField.Date: l.Date = Cells.Date(to); break;
            case SalesFixField.PlaceOfSupply: (l.PlaceOfSupply, l.PlaceWorkedOut) = (to, false); break;
            case SalesFixField.Supply: l.Supply = Enum.Parse<SupplyKind>(to); break;
            case SalesFixField.ReverseCharge: l.ReverseCharge = to == Yes; break;
            case SalesFixField.EcomGstin: l.EcomGstin = to; break;
            case SalesFixField.Rate: l.Rate = decimal.Parse(to, CultureInfo.InvariantCulture); break;
            // An invoice can also have rows with tax. They stay as they are.
            case SalesFixField.Kind: if (to == nameof(TaxKind.Taxable) || l.Igst + l.Cgst + l.Sgst == 0) l.Kind = Enum.Parse<TaxKind>(to); break;
            case SalesFixField.OriginalLarge: l.OriginalLarge = to == Yes; break;
            case SalesFixField.PortCode: l.PortCode = to; break;
            case SalesFixField.ShippingBillNo: l.ShippingBillNo = to; break;
            case SalesFixField.ShippingBillDate: l.ShippingBillDate = Cells.Date(to); break;
            case SalesFixField.TaxType:
                var gst = l.Igst + l.Cgst + l.Sgst;
                if (to == Inter) (l.Igst, l.Cgst, l.Sgst) = (gst, 0, 0); else (l.Igst, l.Cgst, l.Sgst) = (0, Money.Round(gst / 2), gst - Money.Round(gst / 2));
                break;
        }
    }
}
