namespace GstDeck.Core.Imports;

public enum PurchaseField
{
    /// <summary>Nobody has said what this column is.</summary>
    Undecided,
    /// <summary>A person said to leave this column out.</summary>
    NotUsed,
    SupplierName, SupplierGstin, InvoiceNo, InvoiceDate, Taxable, Cgst, Sgst, Igst, Cess, Rate, PlaceOfSupply,
    VoucherNo, VoucherType, VoucherDate, PaymentDate, ReverseCharge, Ledger, Narration,
}

/// <summary>Saved per client. Columns are remembered by heading, so their order can change.</summary>
public sealed class ColumnMapping
{
    public string Sheet { get; set; } = "";
    /// <summary>Counted from 1.</summary>
    public int HeaderRow { get; set; } = 1;
    public Dictionary<string, PurchaseField> Columns { get; set; } = [];
}

public sealed class PurchaseImport
{
    public List<BookLine> Lines { get; } = [];
    public ControlTotals Totals { get; } = new();
    public List<string> Warnings { get; } = [];
}

public static class PurchaseSheet
{
    private static readonly PurchaseField[] AmountFields = [PurchaseField.Taxable, PurchaseField.Cgst, PurchaseField.Sgst, PurchaseField.Igst, PurchaseField.Cess];
    // Several columns may feed one amount: "CGST 9%" and "CGST 2.5%" are added together.
    private static readonly (PurchaseField Field, string[] Names)[] Known =
    [
        (PurchaseField.PlaceOfSupply, ["placeofsupply", "pos", "supplystate"]),
        (PurchaseField.SupplierGstin, ["gstinofsupplier", "suppliergstin", "gstin", "gstinuin", "partygstin", "vendorgstin", "gstno", "suppliergstno", "gstnumber"]),
        (PurchaseField.InvoiceNo, ["supplierinvoiceno", "supplierinvoicenumber", "invoiceno", "invoicenumber", "billno", "billnumber", "documentnumber", "docno", "refno", "referenceno", "supplierinvno", "invno"]),
        (PurchaseField.InvoiceDate, ["supplierinvoicedate", "invoicedate", "billdate", "documentdate", "docdate", "refdate", "invdate", "supplierinvdate"]),
        (PurchaseField.Taxable, ["taxablevalue", "taxableamount", "taxable", "assessablevalue", "basicvalue", "basicamount"]),
        (PurchaseField.Cgst, ["cgst", "cgstamount", "centraltax", "centraltaxamount", "inputcgst"]),
        (PurchaseField.Sgst, ["sgst", "sgstamount", "sgstutgst", "statetax", "statetaxamount", "stateuttax", "utgst", "inputsgst"]),
        (PurchaseField.Igst, ["igst", "igstamount", "integratedtax", "integratedtaxamount", "inputigst"]),
        (PurchaseField.Cess, ["cess", "cessamount", "gstcess", "compensationcess"]),
        (PurchaseField.Rate, ["gstrate", "taxrate", "rate", "rateoftax"]),
        (PurchaseField.VoucherNo, ["voucherno", "vouchernumber", "vchno", "vchnumber"]),
        (PurchaseField.VoucherType, ["vouchertype", "vchtype"]),
        (PurchaseField.VoucherDate, ["date", "voucherdate", "vchdate", "bookingdate", "postingdate"]),
        (PurchaseField.PaymentDate, ["paymentdate", "paidon", "paiddate", "dateofpayment"]),
        (PurchaseField.ReverseCharge, ["reversecharge", "rcm", "supplyattractreversecharge", "isrcm"]),
        (PurchaseField.SupplierName, ["suppliername", "supplier", "particulars", "partyname", "party", "vendor", "vendorname", "nameofsupplier", "tradename"]),
        (PurchaseField.Ledger, ["ledger", "purchaseledger", "expenseledger", "expensehead", "account"]),
        (PurchaseField.Narration, ["narration", "remarks", "description"]),
    ];

    /// <summary>Headings of a row, made unique: "CGST", "CGST (2)".</summary>
    public static List<string> Headers(Sheet sheet, int headerRow)
    {
        if (headerRow < 1 || headerRow > sheet.Rows.Count) return [];
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        return sheet.Rows[headerRow - 1].Select((c, i) =>
        {
            var t = Cells.Text(c).Replace("\r", "").Replace('\n', ' ');
            if (t.Length == 0) t = $"Column {i + 1}";
            var n = seen[t] = seen.GetValueOrDefault(t) + 1;
            return n == 1 ? t : $"{t} ({n})";
        }).ToList();
    }

    /// <summary>A first guess for a person to check. A saved mapping wins where headings still match.</summary>
    public static ColumnMapping Suggest(List<Sheet> sheets, ColumnMapping? saved)
    {
        if (saved is not null && sheets.FirstOrDefault(s => s.Name == saved.Sheet) is { } same)
        {
            var heads = Headers(same, saved.HeaderRow);
            if (saved.Columns.Where(c => c.Value > PurchaseField.NotUsed).All(c => heads.Contains(c.Key)))
                return Fill(new ColumnMapping { Sheet = same.Name, HeaderRow = saved.HeaderRow }, heads, saved.Columns);
        }
        var best = (Score: -1, Map: new ColumnMapping { Sheet = sheets.FirstOrDefault()?.Name ?? "" });
        foreach (var s in sheets)
            for (var row = 1; row <= Math.Min(25, s.Rows.Count); row++)
            {
                var heads = Headers(s, row);
                var map = Fill(new ColumnMapping { Sheet = s.Name, HeaderRow = row }, heads, null);
                var score = map.Columns.Values.Where(f => f > PurchaseField.NotUsed).Distinct().Count();
                if (score > best.Score) best = (score, map);
            }
        return best.Map;
    }

    public static ColumnMapping Fill(ColumnMapping map, List<string> heads, Dictionary<string, PurchaseField>? saved)
    {
        var used = new HashSet<PurchaseField>();
        foreach (var h in heads)
        {
            if (saved is not null && saved.TryGetValue(h, out var s)) { map.Columns[h] = s; used.Add(s); continue; }
            var f = Guess(h);
            // Only amounts may come from more than one column.
            if (f != PurchaseField.Undecided && !AmountFields.Contains(f) && !used.Add(f)) f = PurchaseField.Undecided;
            map.Columns[h] = f;
        }
        return map;
    }

    private static PurchaseField Guess(string header)
    {
        var key = Cells.HeaderKey(header);
        foreach (var (f, names) in Known) if (names.Contains(key)) return f;
        if (LooksOutput(header)) return PurchaseField.Undecided;
        // "CGST 9%", "Input IGST @18%"
        if (key.Contains("rate")) return PurchaseField.Undecided;
        if (key.Contains("cgst")) return PurchaseField.Cgst;
        if (key.Contains("sgst") || key.Contains("utgst")) return PurchaseField.Sgst;
        if (key.Contains("igst")) return PurchaseField.Igst;
        return PurchaseField.Undecided;
    }

    private static bool LooksOutput(string h) => h.Contains("output", StringComparison.OrdinalIgnoreCase) || h.Contains("payable", StringComparison.OrdinalIgnoreCase);
    private static bool LooksTax(string h)
    {
        var k = Cells.HeaderKey(h);
        return !k.Contains("rate") && !k.Contains("gstin") && !k.Contains("gstno") && (k.Contains("gst") || k.Contains("cess") || k.EndsWith("tax") || k.Contains("taxamount"));
    }

    /// <summary>Problems that stop the import, in plain words.</summary>
    public static List<string> Problems(ColumnMapping map)
    {
        var bad = new List<string>();
        var set = map.Columns.Values.ToHashSet();
        if (!set.Contains(PurchaseField.Cgst) && !set.Contains(PurchaseField.Sgst) && !set.Contains(PurchaseField.Igst)) bad.Add("Choose at least one tax column (CGST, SGST or IGST).");
        if (!set.Contains(PurchaseField.InvoiceNo) && !set.Contains(PurchaseField.VoucherNo)) bad.Add("Choose the supplier invoice number or the voucher number column.");
        foreach (var g in map.Columns.Where(c => c.Value > PurchaseField.NotUsed && !AmountFields.Contains(c.Value)).GroupBy(c => c.Value).Where(g => g.Count() > 1))
            bad.Add($"{Label(g.Key)} is chosen for more than one column: {string.Join(", ", g.Select(c => c.Key))}.");
        return bad;
    }

    public static string Label(PurchaseField f) => f switch
    {
        PurchaseField.Undecided => "Not decided", PurchaseField.NotUsed => "Leave out", PurchaseField.SupplierName => "Supplier name",
        PurchaseField.SupplierGstin => "Supplier GSTIN", PurchaseField.InvoiceNo => "Supplier invoice number", PurchaseField.InvoiceDate => "Supplier invoice date",
        PurchaseField.Taxable => "Taxable value", PurchaseField.Cgst => "CGST", PurchaseField.Sgst => "SGST / UTGST", PurchaseField.Igst => "IGST", PurchaseField.Cess => "Cess",
        PurchaseField.Rate => "GST rate", PurchaseField.PlaceOfSupply => "Place of supply", PurchaseField.VoucherNo => "Voucher number", PurchaseField.VoucherType => "Voucher type",
        PurchaseField.VoucherDate => "Voucher date", PurchaseField.PaymentDate => "Payment date", PurchaseField.ReverseCharge => "Reverse charge (yes/no)",
        PurchaseField.Ledger => "Purchase or expense ledger", _ => f.ToString(),
    };

    public static PurchaseImport Read(List<Sheet> sheets, ColumnMapping map, IEnumerable<decimal> knownRates)
    {
        var sheet = sheets.FirstOrDefault(s => s.Name == map.Sheet) ?? throw new ImportException($"The file has no sheet called \"{map.Sheet}\".");
        var heads = Headers(sheet, map.HeaderRow);
        var problems = Problems(map);
        foreach (var c in map.Columns.Where(c => c.Value > PurchaseField.NotUsed && !heads.Contains(c.Key))) problems.Add($"The file has no column called \"{c.Key}\".");
        if (problems.Count > 0) throw new ImportException(string.Join("\n", problems));

        var field = heads.Select(h => map.Columns.GetValueOrDefault(h)).ToArray();
        var res = new PurchaseImport();
        var read = AmountFields.ToDictionary(f => f, _ => 0m); var kept = AmountFields.ToDictionary(f => f, _ => 0m); var left = AmountFields.ToDictionary(f => f, _ => 0m);
        var otherTax = new decimal[heads.Count];
        var badCells = new List<string>(); var badDates = 0; var totals = 0; var flipped = 0; var creditNotes = 0;
        var rates = knownRates.ToArray();

        for (var i = map.HeaderRow; i < sheet.Rows.Count; i++)
        {
            var row = sheet.Rows[i];
            if (row.All(c => Cells.Text(c).Length == 0)) continue;
            string T(PurchaseField f) { var k = Array.IndexOf(field, f); return k >= 0 && k < row.Length ? Cells.Text(row[k]) : ""; }
            DateOnly? Dt(PurchaseField f)
            {
                var k = Array.IndexOf(field, f);
                if (k < 0 || k >= row.Length || Cells.Text(row[k]).Length == 0) return null;
                var d = Cells.Date(row[k]);
                if (d is null) badDates++;
                return d;
            }
            var amounts = AmountFields.ToDictionary(f => f, _ => 0m);
            var hasTaxable = false;
            for (var k = 0; k < row.Length && k < field.Length; k++)
            {
                if (AmountFields.Contains(field[k]))
                {
                    if (!Cells.TryAmount(row[k], out var a)) { badCells.Add($"Row {i + 1}, {heads[k]}: \"{Cells.Text(row[k])}\""); continue; }
                    amounts[field[k]] += a; read[field[k]] += a;
                    if (field[k] == PurchaseField.Taxable && Cells.Text(row[k]).Length > 0) hasTaxable = true;
                }
                else if (field[k] <= PurchaseField.NotUsed && LooksTax(heads[k]) && Cells.TryAmount(row[k], out var a)) otherTax[k] += Math.Abs(a);
            }
            var id = T(PurchaseField.InvoiceNo) + T(PurchaseField.SupplierGstin) + T(PurchaseField.VoucherNo);
            var firstText = row.Select(Cells.Text).FirstOrDefault(t => t.Length > 0 && !decimal.TryParse(t, out _)) ?? "";
            if (id.Length == 0 && (firstText.Length == 0 || firstText.Contains("total", StringComparison.OrdinalIgnoreCase)))
            {
                totals++;
                foreach (var f in AmountFields) left[f] += amounts[f];
                continue;
            }
            if (amounts.Values.All(v => v == 0) && id.Length == 0) continue; // a heading or note inside the sheet, with no money in it
            foreach (var f in AmountFields) kept[f] += amounts[f];

            var rcm = T(PurchaseField.ReverseCharge).ToUpperInvariant() is "Y" or "YES" or "TRUE" or "1" or "RCM" || Tally.LedgerRules.IsRcm(T(PurchaseField.VoucherType));
            var line = new BookLine
            {
                SourceRow = i + 1, SupplierName = T(PurchaseField.SupplierName), SupplierGstin = Gstin.Clean(T(PurchaseField.SupplierGstin)),
                InvoiceNo = T(PurchaseField.InvoiceNo), InvoiceDate = Dt(PurchaseField.InvoiceDate), VoucherNo = T(PurchaseField.VoucherNo),
                VoucherType = T(PurchaseField.VoucherType) is { Length: > 0 } vt ? vt : "Purchase", VoucherDate = Dt(PurchaseField.VoucherDate), PaymentDate = Dt(PurchaseField.PaymentDate),
                Taxable = hasTaxable ? amounts[PurchaseField.Taxable] : null, Cgst = amounts[PurchaseField.Cgst], Sgst = amounts[PurchaseField.Sgst],
                Igst = amounts[PurchaseField.Igst], Cess = amounts[PurchaseField.Cess], Ledgers = T(PurchaseField.Ledger), Narration = T(PurchaseField.Narration),
                PlaceOfSupply = States.Parse(T(PurchaseField.PlaceOfSupply)) ?? T(PurchaseField.PlaceOfSupply),
            };
            if (FixSigns(line)) flipped++;
            if (line.Tax > 0 && line.VoucherType.Contains("credit note", StringComparison.OrdinalIgnoreCase)) creditNotes++;
            line.Nature = rcm ? Nature.ReverseCharge
                : line.VoucherType.Contains("import", StringComparison.OrdinalIgnoreCase) ? Nature.Import
                : line.Tax < 0 && line.Taxable is null or 0 && line.InvoiceNo.Length == 0 ? Nature.Reversal : Nature.Normal;
            var rk = Array.IndexOf(field, PurchaseField.Rate);
            line.Rate = rk >= 0 && rk < row.Length && ReadRate(row[rk]) is { } given ? given : Rates.FromAmounts(line.Taxable, line.Cgst + line.Sgst + line.Igst, rates);
            res.Lines.Add(line);
        }
        if (badCells.Count > 0)
            throw new ImportException($"{badCells.Count} amounts could not be read, so nothing was imported. Correct them and try again.\n" + string.Join("\n", badCells.Take(20)));

        for (var k = 0; k < heads.Count; k++)
        {
            if (otherTax[k] == 0) continue;
            if (field[k] == PurchaseField.Undecided)
                throw new ImportException($"Column \"{heads[k]}\" looks like tax and has {Money.Show(otherTax[k])} in it, but nobody has said what it is. Choose what it is, or choose \"Leave out\".");
            res.Totals.Rows.Add(new ControlRow { Name = $"Column \"{heads[k]}\"", Read = otherTax[k], LeftOut = otherTax[k], Why = "Marked \"Leave out\" in the column mapping" });
        }
        foreach (var f in AmountFields.Where(field.Contains))
            res.Totals.Rows.Add(new ControlRow { Name = Label(f), Read = read[f], InRegister = kept[f], LeftOut = left[f], Why = left[f] != 0 ? "Total rows in the file" : "" });
        res.Totals.Notes.Add($"{res.Lines.Count} rows imported. {totals} total rows left out.");
        foreach (var f in AmountFields.Where(f => totals == 1 && left[f] != 0 && left[f] != kept[f]))
            res.Warnings.Add($"{Label(f)}: the file's own total is {Money.Show(left[f])} but its rows add up to {Money.Show(kept[f])}.");
        if (flipped > 0) res.Totals.Notes.Add($"{flipped} debit note rows had plus amounts in the file. They are held as minus amounts in the register, because they reduce credit.");
        if (creditNotes > 0) res.Warnings.Add($"{creditNotes} credit note row{(creditNotes == 1 ? " has" : "s have")} plus amounts, so {(creditNotes == 1 ? "it adds" : "they add")} to the credit. A credit note from a supplier reduces it. If that is what they are, put a minus before the amounts in the file and import it again.");
        if (badDates > 0) res.Warnings.Add($"{badDates} dates could not be read. Those rows are imported with the date blank and listed as missing.");
        if (res.Lines.Count == 0) throw new ImportException("No purchase rows were found. Check the sheet and the heading row.");
        return res;
    }

    /// <summary>A debit note row typed with positive amounts still reduces credit.</summary>
    private static bool FixSigns(BookLine l)
    {
        if (!l.VoucherType.Contains("debit note", StringComparison.OrdinalIgnoreCase) && !l.VoucherType.Contains("return", StringComparison.OrdinalIgnoreCase)) return false;
        if (l.Tax <= 0 && l.Taxable is null or <= 0) return false;
        (l.Taxable, l.Cgst, l.Sgst, l.Igst, l.Cess) = (-l.Taxable, -l.Cgst, -l.Sgst, -l.Igst, -l.Cess);
        return true;
    }

    private static decimal? ReadRate(object? cell)
    {
        var t = Cells.Text(cell);
        if (t.Length == 0) return null;
        var pct = t.EndsWith('%');
        if (!decimal.TryParse(t.TrimEnd('%').Trim(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var r)) return null;
        return !pct && r is > 0 and < 0.5m && cell is double && r != 0.25m && r != 0.1m ? Money.Round(r * 100) : r; // 0.18 in a percent cell
    }
}

public static class Rates
{
    /// <summary>The nearest real GST rate, or null when the tax does not work out to one.</summary>
    public static decimal? Snap(decimal rate, IReadOnlyCollection<decimal> known)
    {
        var best = known.Where(r => r > 0).OrderBy(r => Math.Abs(r - rate)).FirstOrDefault();
        return best > 0 && Math.Abs(best - rate) <= Math.Max(0.05m, best * 0.01m) ? best : null;
    }

    public static decimal? FromAmounts(decimal? taxable, decimal tax, IReadOnlyCollection<decimal> known) =>
        taxable is null or 0 ? null : tax == 0 ? 0 : Snap(Math.Abs(tax * 100 / taxable.Value), known);
}
