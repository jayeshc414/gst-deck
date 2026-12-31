using GstDeck.Core.Matching;

namespace GstDeck.Core.Sales;

public enum SaleDoc { Invoice, CreditNote, DebitNote, AdvanceReceived, AdvanceAdjusted }

public enum SupplyKind
{
    Regular, SezWithPayment, SezWithoutPayment, DeemedExport, ExportWithPayment, ExportWithoutPayment,
    /// <summary>Sold through an e-commerce operator who pays the tax, section 9(5).</summary>
    OperatorPays,
}

public enum TaxKind
{
    /// <summary>No tax was charged and nothing says why. A person has to say.</summary>
    NotGiven,
    Taxable, NilRated, Exempt, NonGst,
}

/// <summary>What the portal did with an e-invoice.</summary>
public enum EInvoiceState
{
    /// <summary>Not a row of the e-invoice list.</summary>
    None,
    /// <summary>The portal has put it in GSTR-1 by itself.</summary>
    InReturn,
    /// <summary>Valid, but not in GSTR-1: the portal could not put it in, or has not done so yet.</summary>
    Failed,
    Cancelled,
    /// <summary>Cancelled, but the portal could not take it out of GSTR-1.</summary>
    CancelledButThere,
}

/// <summary>One sales row: one document, GST rate, HSN code and unit. Credit notes and advances set off are negative, because they reduce sales.</summary>
public class SaleLine
{
    public long Id { get; set; }
    public int SourceRow { get; set; }
    /// <summary>The document as the file named it. It stays the same when a person corrects a detail, so the correction finds its row again after a new import.</summary>
    public string SourceKey { get; set; } = "";
    /// <summary>More than 0 when the books hold the same number twice for one buyer and date.</summary>
    public int Copy { get; set; }
    public SaleDoc Doc { get; set; }
    public string BuyerName { get; set; } = "";
    public string BuyerGstin { get; set; } = "";
    public string Number { get; set; } = "";
    public DateOnly? Date { get; set; }
    /// <summary>Total of the whole document, the same on each of its rows. Null when the file does not give it.</summary>
    public decimal? Value { get; set; }
    /// <summary>Two-digit state code. 96 is a foreign country.</summary>
    public string PlaceOfSupply { get; set; } = "";
    /// <summary>The books or the file did not give it. It was worked out from the tax and the buyer's GSTIN.</summary>
    public bool PlaceWorkedOut { get; set; }
    public SupplyKind Supply { get; set; }
    public bool ReverseCharge { get; set; }
    public string EcomGstin { get; set; } = "";
    public TaxKind Kind { get; set; }
    public decimal? Rate { get; set; }
    public decimal Taxable { get; set; }
    public decimal Igst { get; set; }
    public decimal Cgst { get; set; }
    public decimal Sgst { get; set; }
    public decimal Cess { get; set; }
    /// <summary>The file gave only the rate, so the app worked out the tax, as the portal's own offline tool does.</summary>
    public bool TaxFromRate { get; set; }
    public string Hsn { get; set; } = "";
    /// <summary>The item, or the sales account when there is none.</summary>
    public string Item { get; set; } = "";
    /// <summary>The portal's unit code, or the unit as the file has it when the code is not known yet.</summary>
    public string Unit { get; set; } = "";
    public decimal Quantity { get; set; }
    public string PortCode { get; set; } = "";
    public string ShippingBillNo { get; set; } = "";
    public DateOnly? ShippingBillDate { get; set; }
    /// <summary>For a note: the invoice that it corrects.</summary>
    public string OriginalNo { get; set; } = "";
    public DateOnly? OriginalDate { get; set; }
    /// <summary>For a note to a consumer: whether the invoice it corrects was large enough for Table 5. Null when not known.</summary>
    public bool? OriginalLarge { get; set; }
    public string Irn { get; set; } = "";
    /// <summary>Only for rows of the portal's e-invoice list.</summary>
    public EInvoiceState EInvoice { get; set; }
    /// <summary>Voucher type in the books.</summary>
    public string Voucher { get; set; } = "";
    public string Ledgers { get; set; } = "";
    /// <summary>A person left the document out of the return. Worked out from the corrections, never stored with the row.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Excluded { get; set; }
    /// <summary>A monthly file of the same quarter has it already. Set when the working is made, never stored with the row.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Reported { get; set; }

    public decimal Tax => Igst + Cgst + Sgst + Cess;
    public bool IsNote => Doc is SaleDoc.CreditNote or SaleDoc.DebitNote;
    public bool IsAdvance => Doc is SaleDoc.AdvanceReceived or SaleDoc.AdvanceAdjusted;
    public bool IsExport => Supply is SupplyKind.ExportWithPayment or SupplyKind.ExportWithoutPayment;
    public bool IsSez => Supply is SupplyKind.SezWithPayment or SupplyKind.SezWithoutPayment;
    /// <summary>Exports and SEZ sales under a bond or LUT, on which no tax is charged.</summary>
    public bool TaxFree => Supply is SupplyKind.SezWithoutPayment or SupplyKind.ExportWithoutPayment;
    public bool NoTaxKind => Kind is TaxKind.NilRated or TaxKind.Exempt or TaxKind.NonGst;
    public string NewKey() => $"{Doc}|{BuyerGstin}|{DocNumber.Exact(Number)}|{Date:yyyyMMdd}|{(Number.Length == 0 ? $"row {SourceRow}" : Copy > 0 ? $"copy {Copy}" : "")}";
}

/// <summary>Amounts that are added up in the same way everywhere.</summary>
public readonly record struct SaleSum(decimal Taxable, decimal Igst, decimal Cgst, decimal Sgst, decimal Cess)
{
    public decimal Tax => Igst + Cgst + Sgst + Cess;
    public decimal Total => Taxable + Tax;
    public static SaleSum Of(IEnumerable<SaleLine> lines)
    {
        var s = new SaleSum();
        foreach (var l in lines) s += Of(l);
        return s;
    }
    public static SaleSum Of(SaleLine l) => new(l.Taxable, l.Igst, l.Cgst, l.Sgst, l.Cess);
    public static SaleSum operator +(SaleSum a, SaleSum b) => new(a.Taxable + b.Taxable, a.Igst + b.Igst, a.Cgst + b.Cgst, a.Sgst + b.Sgst, a.Cess + b.Cess);
    public static SaleSum operator -(SaleSum a, SaleSum b) => new(a.Taxable - b.Taxable, a.Igst - b.Igst, a.Cgst - b.Cgst, a.Sgst - b.Sgst, a.Cess - b.Cess);
    public static SaleSum operator -(SaleSum a) => new SaleSum() - a;
    public bool Within(decimal limit) => Math.Abs(Taxable) <= limit && Math.Abs(Igst) <= limit && Math.Abs(Cgst) <= limit && Math.Abs(Sgst) <= limit && Math.Abs(Cess) <= limit;
}

/// <summary>All rows of one sales document.</summary>
public sealed class SalesDoc
{
    private SalesDoc(List<SaleLine> lines) { Lines = lines; Sum = SaleSum.Of(lines); Value = ValueOf(lines, Sum.Total); }

    public IReadOnlyList<SaleLine> Lines { get; }
    public SaleLine First => Lines[0];
    public string Key => First.NewKey();
    public SaleSum Sum { get; }
    /// <summary>Total of the document, with its sign.</summary>
    public decimal Value { get; }

    /// <summary>Rows without a number stand alone, for example a day's total of consumer sales.</summary>
    public static List<SalesDoc> Of(IEnumerable<SaleLine> lines) => lines.GroupBy(l => l.NewKey()).Select(g => new SalesDoc([.. g])).ToList();

    /// <summary>
    /// Some files repeat the invoice total on each row, others give the total of the row.
    /// Whichever is nearer to taxable value plus tax is right.
    /// </summary>
    private static decimal ValueOf(List<SaleLine> lines, decimal worked)
    {
        var given = lines.Where(l => l.Value is not null).Select(l => Math.Abs(l.Value!.Value)).ToList();
        if (given.Count == 0) return worked;
        var sign = worked < 0 || worked == 0 && lines[0].Doc is SaleDoc.CreditNote or SaleDoc.AdvanceAdjusted ? -1 : 1;
        var (one, all) = (given.Max(), given.Sum());
        return sign * (Math.Abs(all - Math.Abs(worked)) < Math.Abs(one - Math.Abs(worked)) ? all : one);
    }
}

/// <summary>Reads the words that clients use for document and supply types.</summary>
public static class SaleWords
{
    private static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    public static bool Yes(string s) => Key(s) is "y" or "yes" or "true" or "1" or "rcm";

    /// <summary>Null when the text does not say.</summary>
    public static SaleDoc? Doc(string text)
    {
        var k = Key(text);
        return k switch
        {
            "" => null,
            "c" or "cn" or "cr" or "crn" or "sr" => SaleDoc.CreditNote,
            "d" or "dn" or "dr" or "drn" => SaleDoc.DebitNote,
            "i" or "inv" or "ti" or "bos" or "si" => SaleDoc.Invoice,
            _ when k.Contains("advance") || k.Contains("receiptvoucher") => k.Contains("adjust") || k.Contains("setoff") ? SaleDoc.AdvanceAdjusted : SaleDoc.AdvanceReceived,
            _ when k.Contains("credit") || k.Contains("return") => SaleDoc.CreditNote,
            _ when k.Contains("debit") || k.Contains("supplementary") => SaleDoc.DebitNote,
            _ when k.Contains("inv") || k.Contains("sale") || k.Contains("bill") || k.Contains("cashmemo") => SaleDoc.Invoice,
            _ => null,
        };
    }

    /// <param name="charged">IGST was charged. "Export" or "SEZ" alone does not say if tax was paid, but the amounts do.</param>
    public static (SupplyKind Supply, TaxKind? Kind)? Supply(string text, bool charged)
    {
        var k = Key(text);
        if (k.Length == 0) return (SupplyKind.Regular, null);
        var without = k.Contains("without") || k.Contains("wop") || k.Contains("lut") || k.Contains("bond");
        var with = !without && (k.Contains("with") || k.Contains("wp"));
        if (k.Contains("deemed") || k is "de" or "dexp") return (SupplyKind.DeemedExport, null);
        if (k.Contains("sez") || k is "sewp" or "sewop") return (without || !with && !charged ? SupplyKind.SezWithoutPayment : SupplyKind.SezWithPayment, null);
        if (k.Contains("exp") || k is "wpay" or "wopay" or "lut" || k.Contains("overseas")) return (without || !with && !charged ? SupplyKind.ExportWithoutPayment : SupplyKind.ExportWithPayment, null);
        if (k.Contains("95")) return (SupplyKind.OperatorPays, null);
        if (Tax(text) is { } kind) return (SupplyKind.Regular, kind);
        return k is "r" or "oe" or "e" or "regular" or "normal" or "local" or "interstate" or "intrastate" or "registered" or "unregistered" or "composition" or "consumer" or "domestic" or "goods" or "services" or "service"
            || k.Contains("b2b") || k.Contains("b2c") || k.Contains("regular") || k.Contains("unregistered") ? (SupplyKind.Regular, null) : null;
    }

    /// <summary>"Exempt", "Nil rated", "Non-GST" or "Taxable". Null when the text does not say.</summary>
    public static TaxKind? Tax(string text)
    {
        var k = Key(text);
        return k.Contains("nongst") || k.Contains("outofscope") ? TaxKind.NonGst : k.StartsWith("nil", StringComparison.Ordinal) || k.Contains("nilrated") ? TaxKind.NilRated
            : k.Contains("exempt") ? TaxKind.Exempt : k.Contains("taxable") ? TaxKind.Taxable : null;
    }

    public static string Label(SaleDoc d) => d switch { SaleDoc.CreditNote => "Credit note", SaleDoc.DebitNote => "Debit note", SaleDoc.AdvanceReceived => "Advance received", SaleDoc.AdvanceAdjusted => "Advance set off", _ => "Invoice" };
    public static string Label(SupplyKind s) => s switch
    {
        SupplyKind.SezWithPayment => "SEZ, tax paid", SupplyKind.SezWithoutPayment => "SEZ, no tax (LUT or bond)", SupplyKind.DeemedExport => "Deemed export",
        SupplyKind.ExportWithPayment => "Export, tax paid", SupplyKind.ExportWithoutPayment => "Export, no tax (LUT or bond)", SupplyKind.OperatorPays => "E-commerce operator pays the tax", _ => "Normal sale",
    };
    public static string Label(TaxKind k) => k switch { TaxKind.NilRated => "Nil rated", TaxKind.NonGst => "Non-GST", TaxKind.NotGiven => "Not given", _ => k.ToString() };
}
