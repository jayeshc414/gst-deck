namespace GstDeck.Core.Matching;

/// <summary>Documents are only compared with the same class. In books a purchase return is a debit note; on the portal it is the supplier's credit note.</summary>
public enum DocClass { AddsCredit, ReducesCredit, BillOfEntry }

/// <summary>One supplier document in books, made of one or more register rows. Amounts are positive.</summary>
public sealed class BookDoc
{
    public string Key { get; set; } = "";
    public DocClass Class { get; init; }
    public string Gstin { get; init; } = "";
    public string Supplier { get; init; } = "";
    public string DocNo { get; init; } = "";
    /// <summary>The invoice number was blank, so Tally's bill reference is used.</summary>
    public bool FromBillRef { get; init; }
    public DateOnly? Date { get; init; }
    public decimal? Taxable { get; init; }
    public decimal Cgst { get; init; }
    public decimal Sgst { get; init; }
    public decimal Igst { get; init; }
    public decimal Cess { get; init; }
    public Nature Nature { get; init; }
    public string Vouchers { get; init; } = "";
    public List<long> LineIds { get; init; } = [];
    /// <summary>The earlier period the entry was booked in, when it is still waiting for the supplier.</summary>
    public string CarriedFrom { get; set; } = "";
    public bool PossibleDuplicate { get; set; }
    public decimal Tax => Cgst + Sgst + Igst + Cess;
}

public static class BookDocs
{
    public static DocClass ClassOf(PortalDocData p) => p.Kind switch { DocKind.CreditNote => DocClass.ReducesCredit, DocKind.BillOfEntry => DocClass.BillOfEntry, _ => DocClass.AddsCredit };

    public static string KeyOf(string gstin, DocClass c, string docNo, DateOnly? date) =>
        $"{gstin}|{(c == DocClass.AddsCredit ? "INV" : c == DocClass.ReducesCredit ? "CN" : "BOE")}|{DocNumber.Normal(docNo)}|{(date is { } d ? Fy.StartYear(d).ToString() : "")}";

    public static string KeyOf(PortalDocData p) => KeyOf(p.SupplierGstin, ClassOf(p), p.DocNo, p.DocDate);

    /// <summary>
    /// Joins the rate rows of one voucher, then vouchers that carry the same invoice. Two vouchers with the same
    /// invoice and the same amounts are kept apart, because that is more likely a duplicate entry than a split.
    /// </summary>
    public static List<BookDoc> Build(IEnumerable<BookLine> lines)
    {
        var vouchers = new List<(string DocKey, BookDoc Doc)>();
        // Excel files may have no voucher number; rows with the same invoice are then one document.
        foreach (var g in lines.GroupBy(l => (l.VoucherNo, l.VoucherDate, l.VoucherType, l.SupplierGstin, l.SupplierName, No: DocNumber.Exact(l.InvoiceNo), Row: l.VoucherNo.Length + l.InvoiceNo.Length == 0 ? l.SourceRow : 0, l.Nature)))
        {
            var d = Join(g.ToList());
            var hasNumber = d.DocNo.Length > 0 && d.Nature != Nature.Reversal;
            vouchers.Add((hasNumber ? $"{(d.Gstin.Length > 0 ? d.Gstin : d.Supplier.ToUpperInvariant())}|{d.Class}|{DocNumber.Exact(d.DocNo)}|{(d.Date is { } x ? Fy.StartYear(x) : 0)}" : "", d));
        }
        var docs = new List<BookDoc>();
        foreach (var g in vouchers.GroupBy(v => v.DocKey))
        {
            if (g.Key.Length == 0) { docs.AddRange(g.Select(v => v.Doc)); continue; }
            var parts = new List<BookDoc>();
            foreach (var (_, d) in g)
            {
                if (parts.Any(p => p.Cgst == d.Cgst && p.Sgst == d.Sgst && p.Igst == d.Igst && p.Taxable == d.Taxable)) { d.PossibleDuplicate = true; docs.Add(d); }
                else parts.Add(d);
            }
            docs.Add(parts.Count == 1 ? parts[0] : Merge(parts));
        }
        var seen = new Dictionary<string, int>();
        foreach (var d in docs)
        {
            var key = "B|" + (d.DocNo.Length > 0 ? KeyOf(d.Gstin.Length > 0 ? d.Gstin : d.Supplier.ToUpperInvariant(), d.Class, d.DocNo, d.Date) : $"{d.Gstin}|{d.Supplier.ToUpperInvariant()}|V:{d.Vouchers}|{d.Date:yyyyMMdd}");
            var n = seen[key] = seen.GetValueOrDefault(key) + 1;
            d.Key = n == 1 ? key : $"{key}#{n}";
        }
        return docs;
    }

    private static BookDoc Join(List<BookLine> g)
    {
        var f = g[0]; var tax = g.Sum(l => l.Tax); var taxable = g.All(l => l.Taxable is null) ? null : g.Sum(l => l.Taxable);
        var sign = tax < 0 || tax == 0 && taxable < 0 ? -1 : 1;
        return new BookDoc
        {
            Class = f.Nature == Nature.Import ? DocClass.BillOfEntry : sign < 0 ? DocClass.ReducesCredit : DocClass.AddsCredit,
            Gstin = f.SupplierGstin, Supplier = f.SupplierName, DocNo = f.InvoiceNo.Length > 0 ? f.InvoiceNo : f.BillRef, FromBillRef = f.InvoiceNo.Length == 0 && f.BillRef.Length > 0,
            Date = f.InvoiceDate, Taxable = taxable * sign, Cgst = g.Sum(l => l.Cgst) * sign, Sgst = g.Sum(l => l.Sgst) * sign, Igst = g.Sum(l => l.Igst) * sign, Cess = g.Sum(l => l.Cess) * sign,
            Nature = f.Nature, Vouchers = f.VoucherNo, LineIds = g.Select(l => l.Id).ToList(),
        };
    }

    private static BookDoc Merge(List<BookDoc> p) => new()
    {
        Class = p[0].Class, Gstin = p[0].Gstin, Supplier = p[0].Supplier, DocNo = p[0].DocNo, FromBillRef = p[0].FromBillRef, Date = p[0].Date,
        Taxable = p.All(x => x.Taxable is null) ? null : p.Sum(x => x.Taxable), Cgst = p.Sum(x => x.Cgst), Sgst = p.Sum(x => x.Sgst), Igst = p.Sum(x => x.Igst), Cess = p.Sum(x => x.Cess),
        Nature = p[0].Nature, Vouchers = string.Join(", ", p.Select(x => x.Vouchers).Where(v => v.Length > 0).Distinct()), LineIds = p.SelectMany(x => x.LineIds).ToList(),
    };
}
