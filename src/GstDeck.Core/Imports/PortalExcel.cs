namespace GstDeck.Core.Imports;

/// <summary>
/// Reads the Excel downloads of GSTR-2B and IMS. Headings are found by their words, not their position,
/// because the portal has moved columns before. Sheets that cannot be read are always reported.
/// </summary>
public static class PortalExcel
{
    private static (DocKind Kind, PortalBucket Bucket, string Section)? SheetKind(string name)
    {
        var k = new string(name.ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        var bucket = k.Contains("REJECT") ? PortalBucket.Rejected : k.Contains("REVERS") ? PortalBucket.Reversal37A : PortalBucket.Normal;
        k = k.Replace("ITCREJECTED", "").Replace("ITCREVERSED", "").Replace("ITCREVERSAL", "").Replace("REJECTED", "").Replace("REVERSED", "").Replace("REVERSAL", "").Replace("AMENDMENTS", "A").Replace("AMENDMENT", "A");
        (DocKind, string)? r = k switch
        {
            "B2B" or "B2BINVOICES" => (DocKind.Invoice, "B2B"), "B2BA" => (DocKind.Invoice, "B2BA"),
            "B2BCDNR" or "CDNR" => (DocKind.CreditNote, "B2B-CDNR"), "B2BCDNRA" or "CDNRA" => (DocKind.CreditNote, "B2B-CDNRA"),
            "B2BDN" or "B2BDNR" => (DocKind.DebitNote, "B2B-DN"), "B2BDNA" or "B2BDNRA" => (DocKind.DebitNote, "B2B-DNA"),
            "B2BCN" => (DocKind.CreditNote, "B2B-CN"), "B2BCNA" => (DocKind.CreditNote, "B2B-CNA"),
            "ISD" => (DocKind.Isd, "ISD"), "ISDA" => (DocKind.Isd, "ISDA"), "IMPG" => (DocKind.BillOfEntry, "IMPG"), "IMPGA" => (DocKind.BillOfEntry, "IMPGA"),
            "IMPGSEZ" => (DocKind.BillOfEntry, "IMPGSEZ"), "IMPGSEZA" => (DocKind.BillOfEntry, "IMPGSEZA"), "ECO" or "ECOM" => (DocKind.Invoice, "ECO"), "ECOA" or "ECOMA" => (DocKind.Invoice, "ECOA"),
            _ => null,
        };
        return r is { } x ? (x.Item1, bucket, x.Item2) : null;
    }

    private sealed class Columns
    {
        public int Gstin = -1, Name = -1, No = -1, Date = -1, OldNo = -1, OldDate = -1, Type = -1, Value = -1, Taxable = -1, Igst = -1, Cgst = -1, Sgst = -1, Cess = -1,
            Pos = -1, Rcm = -1, Avail = -1, Reason = -1, Period = -1, Filed = -1, Action = -1, Port = -1;
        public int Score => new[] { Gstin, No, Date, Taxable, Igst }.Count(x => x >= 0);
    }

    public static PortalImport Read(List<Sheet> sheets, PortalSource source)
    {
        var res = new PortalImport { Source = source };
        ReadIdentity(sheets, res);
        var any = false;
        foreach (var s in sheets)
        {
            if (SheetKind(s.Name) is not { } kind) { if (s.Name.Trim().Length > 0) res.Totals.Notes.Add($"Sheet \"{s.Name}\" has no document table and was not used."); continue; }
            any = true;
            var (cols, first) = FindHeader(s);
            if (cols is null)
            {
                if (s.Rows.Any(HoldsAmounts)) throw new ImportException($"The headings of sheet \"{s.Name}\" are not the ones this version knows, so the file was not imported. Use the JSON download instead, and tell your admin.");
                res.Totals.Notes.Add($"Sheet \"{s.Name}\" has no documents in it.");
                continue;
            }
            var docs = new Dictionary<(string, string, DateOnly?, DocKind), PortalDocData>();
            for (var i = first; i < s.Rows.Count; i++)
            {
                var row = s.Rows[i];
                string T(int c) => c >= 0 && c < row.Length ? Cells.Text(row[c]) : "";
                decimal A(int c)
                {
                    if (c < 0 || c >= row.Length) return 0;
                    return Cells.TryAmount(row[c], out var a) ? a : throw new ImportException($"Sheet \"{s.Name}\", row {i + 1}: \"{Cells.Text(row[c])}\" is not an amount.");
                }
                var no = T(cols.No);
                if (no.Length == 0)
                {
                    if (A(cols.Igst) != 0 || A(cols.Cgst) != 0 || A(cols.Taxable) != 0) throw new ImportException($"Sheet \"{s.Name}\", row {i + 1} has amounts but no document number.");
                    continue;
                }
                var k = kind.Kind;
                if (kind.Section.Contains("CDN")) k = T(cols.Type).StartsWith("D", StringComparison.OrdinalIgnoreCase) ? DocKind.DebitNote : DocKind.CreditNote;
                var gstin = Core.Gstin.Clean(T(cols.Gstin));
                var date = Cells.Date(cols.Date >= 0 && cols.Date < row.Length ? row[cols.Date] : null);
                var key = (gstin, no, date, k);
                if (docs.TryGetValue(key, out var d))
                {
                    // Older downloads repeat the document once for each rate.
                    d.Taxable += A(cols.Taxable); d.Igst += A(cols.Igst); d.Cgst += A(cols.Cgst); d.Sgst += A(cols.Sgst); d.Cess += A(cols.Cess);
                    continue;
                }
                var avail = T(cols.Avail); var filed = T(cols.Filed);
                docs[key] = d = new PortalDocData
                {
                    Source = source, Section = kind.Section, Bucket = kind.Bucket, Kind = k, SupplierGstin = gstin, SupplierName = T(cols.Name), DocNo = no, DocDate = date,
                    OriginalNo = T(cols.OldNo), OriginalDate = cols.OldDate >= 0 && cols.OldDate < row.Length ? Cells.Date(row[cols.OldDate]) : null,
                    Value = A(cols.Value), Taxable = A(cols.Taxable), Igst = A(cols.Igst), Cgst = A(cols.Cgst), Sgst = A(cols.Sgst), Cess = A(cols.Cess),
                    PlaceOfSupply = States.Parse(T(cols.Pos)) ?? "", ReverseCharge = T(cols.Rcm).StartsWith("Y", StringComparison.OrdinalIgnoreCase),
                    ItcAvailable = avail.Length == 0 ? null : !avail.StartsWith("N", StringComparison.OrdinalIgnoreCase), ItcReason = T(cols.Reason), SupplierPeriod = T(cols.Period),
                    SupplierFiled = source == PortalSource.Gstr2b ? true : filed.Length == 0 ? null : filed.StartsWith("Filed", StringComparison.OrdinalIgnoreCase),
                    Action = PortalFiles.ActionOf(T(cols.Action)), PortCode = T(cols.Port),
                };
                res.Docs.Add(d);
            }
        }
        if (!any) throw new ImportException($"This does not look like {(source == PortalSource.Ims ? "an IMS" : "a GSTR-2B")} Excel file: no sheet such as B2B was found.");
        PortalFiles.Finish(res);
        return res;
    }

    /// <summary>A row of a document table: several cells, and at least one figure. Titles and headings have none.</summary>
    private static bool HoldsAmounts(object?[] row) => row.Count(c => Cells.Text(c).Length > 0) >= 4 && row.Any(c => Cells.TryAmount(c, out var a) && a != 0);

    /// <summary>The portal uses two heading rows: a group heading above, for example "Invoice Details", and the column names below.</summary>
    private static (Columns?, int) FindHeader(Sheet s)
    {
        (Columns? Best, int Row) best = (null, 0);
        for (var i = 0; i < Math.Min(12, s.Rows.Count); i++)
        {
            foreach (var two in new[] { true, false })
            {
                if (two && i + 1 >= s.Rows.Count) continue;
                var c = Map(s.Rows[i], two ? s.Rows[i + 1] : null);
                if (c.No >= 0 && (c.Igst >= 0 || c.Cgst >= 0) && c.Score > (best.Best?.Score ?? 0)) best = (c, i + (two ? 2 : 1));
            }
        }
        return best;
    }

    private static Columns Map(object?[] top, object?[]? below)
    {
        var c = new Columns();
        var group = "";
        var width = Math.Max(top.Length, below?.Length ?? 0);
        for (var i = 0; i < width; i++)
        {
            var a = i < top.Length ? Cells.HeaderKey(Cells.Text(top[i])) : "";
            var b = below is not null && i < below.Length ? Cells.HeaderKey(Cells.Text(below[i])) : "";
            if (a.Length > 0) group = a;
            var old = group.Contains("original") && !group.Contains("revised") || (b.Length > 0 ? b : a).StartsWith("original", StringComparison.Ordinal);
            var h = b.Length > 0 ? b : a;
            if (h.Length == 0) continue;
            void Set(ref int slot) { if (slot < 0) slot = i; }
            if (h.Contains("gstin") && !h.Contains("ecommerce") && !h.Contains("isdgstin")) Set(ref c.Gstin);
            else if (h.Contains("gstinofisd")) Set(ref c.Gstin);
            else if (h.Contains("legalname") || h.Contains("tradename")) Set(ref c.Name);
            else if (h.Contains("reversecharge")) Set(ref c.Rcm);
            else if (h.Contains("placeofsupply")) Set(ref c.Pos);
            else if (h.Contains("itcavailab") || h.Contains("eligibilityofitc")) Set(ref c.Avail);
            else if (h == "reason") Set(ref c.Reason);
            else if (h.Contains("integratedtax") || h == "igst") Set(ref c.Igst);
            else if (h.Contains("centraltax") || h == "cgst") Set(ref c.Cgst);
            else if (h.Contains("stateuttax") || h.Contains("statetax") || h == "sgst" || h == "sgstutgst") Set(ref c.Sgst);
            else if (h.StartsWith("cess", StringComparison.Ordinal)) Set(ref c.Cess);
            else if (h.StartsWith("taxablevalue", StringComparison.Ordinal)) Set(ref c.Taxable);
            else if (h.Contains("filingstatus") || h.Contains("filedstatus")) Set(ref c.Filed);
            else if (h.Contains("filingdate") || h.Contains("irn") || h == "source" || h.Contains("applicable") || h.Contains("remark") || h.Contains("refdate") || h.Contains("referencedate")) { }
            else if (h.Contains("period")) Set(ref c.Period);
            else if (h.Contains("action") || h == "status" || h == "imsstatus") Set(ref c.Action);
            else if (h.Contains("portcode")) Set(ref c.Port);
            else if (h is "invoicevalue" or "notevalue" or "documentvalue" or "invoicevalue₹" || h.StartsWith("invoicevalue", StringComparison.Ordinal) || h.StartsWith("notevalue", StringComparison.Ordinal)) Set(ref c.Value);
            else if (h is "invoicetype" or "notetype" or "isddocumenttype" or "documenttype") Set(ref c.Type);
            else if (IsNo(h)) { if (old) Set(ref c.OldNo); else Set(ref c.No); }
            else if (IsDate(h)) { if (old) Set(ref c.OldDate); else Set(ref c.Date); }
        }
        return c;

        static bool IsNo(string h) => h is "number" or "invoiceno" or "invoicenumber" or "notenumber" or "noteno" or "documentnumber" or "isddocumentnumber" or "creditnotenumber" or "debitnotenumber" or "billofentrynumber" or "boenumber" or "creditnotedebitnotenumber"
            || h.StartsWith("original", StringComparison.Ordinal) && (h.EndsWith("number") || h.EndsWith("no"));
        static bool IsDate(string h) => h is "date" or "invoicedate" or "notedate" or "documentdate" or "isddocumentdate" or "creditnotedate" or "debitnotedate" or "billofentrydate" or "boedate" or "creditnotedebitnotedate"
            || h.StartsWith("original", StringComparison.Ordinal) && h.EndsWith("date");
    }

    /// <summary>The first sheet carries the GSTIN, year and month beside their labels.</summary>
    private static void ReadIdentity(List<Sheet> sheets, PortalImport res)
    {
        string year = "", month = "";
        foreach (var row in sheets.Take(2).SelectMany(s => s.Rows.Take(20)))
            for (var i = 0; i < row.Length; i++)
            {
                var k = Cells.HeaderKey(Cells.Text(row[i]));
                var next = row.Skip(i + 1).Select(Cells.Text).FirstOrDefault(t => t.Length > 0) ?? "";
                if (k == "gstin" && res.Gstin.Length == 0 && Core.Gstin.Clean(next).Length == 15) res.Gstin = Core.Gstin.Clean(next);
                else if (k == "financialyear" && year.Length == 0) year = next;
                else if (k is "taxperiod" or "returnperiod" && month.Length == 0) month = next;
                else if (k is "dateofgeneration" or "generatedon" or "gstr2bgenerationdate" && res.GeneratedOn is null) res.GeneratedOn = Cells.Date(next);
            }
        if (year.Length >= 4 && int.TryParse(year[..4], out var y) && month.Length >= 3)
        {
            var name = month.Split('-', ' ').Last(t => t.Length > 0); // "Apr-Jun" is known by its last month
            for (var m = 1; m <= 12; m++)
                if (System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m).StartsWith(name[..Math.Min(3, name.Length)], StringComparison.OrdinalIgnoreCase))
                    res.Month = new DateOnly(m >= 4 ? y : y + 1, m, 1);
        }
    }
}
