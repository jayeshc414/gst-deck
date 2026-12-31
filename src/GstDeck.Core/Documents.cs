namespace GstDeck.Core;

public enum DocKind { Invoice, DebitNote, CreditNote, BillOfEntry, Isd, Reversal }
/// <summary>What the entry is, apart from its voucher type.</summary>
public enum Nature { Normal, ReverseCharge, Import, Reversal }

/// <summary>One purchase register row: one voucher and one GST rate. Tax that reduces credit is negative.</summary>
public class BookLine
{
    public long Id { get; set; }
    public int SourceRow { get; set; }
    public DateOnly? VoucherDate { get; set; }
    public string VoucherNo { get; set; } = "";
    public string VoucherType { get; set; } = "";
    public string SupplierName { get; set; } = "";
    public string SupplierGstin { get; set; } = "";
    public string InvoiceNo { get; set; } = "";
    public DateOnly? InvoiceDate { get; set; }
    public decimal? Taxable { get; set; }
    public decimal Cgst { get; set; }
    public decimal Sgst { get; set; }
    public decimal Igst { get; set; }
    public decimal Cess { get; set; }
    public decimal? Rate { get; set; }
    /// <summary>Two-digit state code.</summary>
    public string PlaceOfSupply { get; set; } = "";
    public Nature Nature { get; set; }
    public DateOnly? PaymentDate { get; set; }
    /// <summary>Purchase and expense ledgers, used to spot blocked credit.</summary>
    public string Ledgers { get; set; } = "";
    public string Narration { get; set; } = "";
    /// <summary>Tally bill reference, used to find the payment.</summary>
    public string BillRef { get; set; } = "";

    public decimal Tax => Cgst + Sgst + Igst + Cess;
    public bool IsInterState => Igst != 0 || (Cgst == 0 && Sgst == 0 && Rate is not null && Cess == 0);
    /// <summary>Reverse charge and imports are told apart in the Voucher Type column, as in the firm's register.</summary>
    public string VoucherTypeLabel => Nature switch { Nature.ReverseCharge => "RCM", Nature.Import => "Import", _ => VoucherType };
}

public enum PortalSource { Ims, Gstr2b }
public enum PortalBucket { Normal, Rejected, Reversal37A }
public enum ImsAction { NoAction, Accept, Reject, Pending }

/// <summary>One document from GSTR-2B or IMS. Amounts are always positive as on the portal.</summary>
public class PortalDocData
{
    public long Id { get; set; }
    public PortalSource Source { get; set; }
    public string Section { get; set; } = "";
    public PortalBucket Bucket { get; set; }
    public DocKind Kind { get; set; }
    public string SupplierGstin { get; set; } = "";
    public string SupplierName { get; set; } = "";
    public string DocNo { get; set; } = "";
    public DateOnly? DocDate { get; set; }
    public string OriginalNo { get; set; } = "";
    public DateOnly? OriginalDate { get; set; }
    public decimal Value { get; set; }
    public decimal Taxable { get; set; }
    public decimal Cgst { get; set; }
    public decimal Sgst { get; set; }
    public decimal Igst { get; set; }
    public decimal Cess { get; set; }
    public string PlaceOfSupply { get; set; } = "";
    public bool ReverseCharge { get; set; }
    /// <summary>Null when the file does not say.</summary>
    public bool? ItcAvailable { get; set; }
    public string ItcReason { get; set; } = "";
    public string SupplierPeriod { get; set; } = "";
    public bool? SupplierFiled { get; set; }
    public ImsAction Action { get; set; }
    public bool PendingBlocked { get; set; }
    public string PortCode { get; set; } = "";

    public bool IsAmendment => OriginalNo.Length > 0;
    public decimal Tax => Cgst + Sgst + Igst + Cess;
}

/// <summary>Proof that nothing was dropped: every amount read is in exactly one of the parts.</summary>
public sealed class ControlTotals
{
    public List<ControlRow> Rows { get; set; } = [];
    public List<string> Notes { get; set; } = [];
    public bool Balanced => Rows.All(r => r.Difference == 0);
}

public sealed class ControlRow
{
    public string Name { get; set; } = "";
    /// <summary>Total read from the file.</summary>
    public decimal Read { get; set; }
    public decimal InRegister { get; set; }
    public decimal LeftOut { get; set; }
    public decimal NotClassified { get; set; }
    public string Why { get; set; } = "";
    public decimal Difference => Money.Round(Read - InRegister - LeftOut - NotClassified);
}

public sealed class ImportException(string message) : Exception(message);
