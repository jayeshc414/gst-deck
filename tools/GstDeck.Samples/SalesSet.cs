using System.Globalization;
using System.Text;
using ClosedXML.Excel;

namespace GstDeck.Samples;

/// <param name="Place">As people write it: a state, or "Foreign country".</param>
/// <param name="Supply">Supply type in words. Blank for a normal sale.</param>
public sealed record Buyer(string Name, string Gstin, string Place, string Supply = "") { public bool Abroad => Supply.StartsWith("Export", StringComparison.Ordinal); }
/// <param name="Unit">As the client writes it. Blank for a service.</param>
/// <param name="Code">Name of the unit in Tally with the portal's code behind it, for example "Nos|NOS-NUMBERS".</param>
/// <param name="Rate">Blank when no tax is charged.</param>
public sealed record Goods(string Name, string Hsn, string Unit, decimal? Rate, string Code = "Nos|NOS-NUMBERS", string Status = "Taxable") { public string TallyUnit => Code.Split('|')[0]; }

/// <summary>One row of a made-up sale. Credit notes are minus, as in the lists that billing programs give.</summary>
/// <param name="Total">Of the whole document, the same on each of its rows.</param>
public sealed record Sold(string No, DateOnly Date, Buyer To, Goods What, decimal Quantity, decimal Taxable, decimal Igst, decimal Cgst, decimal Sgst, decimal Total, string Doc = Sold.Invoice)
{
    public const string Invoice = "Tax Invoice", Note = "Credit Note", Advance = "Advance Received";
    public bool BuyerPaysTax { get; init; }
    public string Port { get; init; } = ""; public string Bill { get; init; } = ""; public DateOnly? BillDate { get; init; }
    public string OldNo { get; init; } = ""; public DateOnly? OldDate { get; init; }
    public decimal Tax => Igst + Cgst + Sgst;
}

/// <summary>
/// Made-up sales of the sample client for October 2026: its own list with mistakes put in on purpose, the same sales in its Tally,
/// and the portal's list of its e-invoices. The answers were worked out by hand, not by the app.
/// </summary>
public static class SalesSet
{
    public static readonly Buyer Mart = new("Sample Build Mart", SampleSet.MadeUp("29", 301), "Karnataka"), Coast = new("Sample Coast Hardware", SampleSet.MadeUp("27", 302), "Maharashtra"), Farm = new("Sample Farm Supplies", SampleSet.MadeUp("29", 303), "Karnataka");
    private static readonly Buyer Zone = new("Sample Zone Works", SampleSet.MadeUp("29", 304), "Karnataka", "SEZ without payment"), Overseas = new("Sample Overseas Tools", "", "Foreign country", "Export without payment"), Home = new("Sample Home Owner", "", "Tamil Nadu"),
        Cash = new("Cash sale", "", "Karnataka"), CashKerala = new("Cash sale", "", "Kerala");
    /// <summary>The same buyer with the last two characters of the GSTIN swapped.</summary>
    private static readonly Buyer MartWrong = Mart with { Gstin = Mart.Gstin[..13] + Mart.Gstin[14] + Mart.Gstin[13] };
    private static readonly Goods Rods = new("Steel rods", "7214", "KGS", 18, "Kgs|KGS-KILOGRAMS"), Pumps = new("Hand pumps", "8413", "NOS", 5), Spades = new("Spades", "8201", "NOS", null, Status: "Exempt"), Tools = new("Hand tools", "8205", "NOS", 18), Free = Tools with { Rate = null },
        Transport = new("Transport by road", "9965", "", 5), Nails = new("Nails", "7317", "POUCH", 18), Brushes = new("Paint brushes", "", "NOS", 18), Repair = new("Repair service", "9987", "", 18);
    private static DateOnly O(int day) => new(2026, 10, day);

    /// <summary>What the client's billing program lists. Mistakes: ST/110 has the wrong tax type, ST/111 a wrong GSTIN, nails an unknown unit, brushes no HSN code. ST/109 is not there.</summary>
    public static readonly Sold[] List =
    [
        new("ST/101", O(5), Mart, Rods, 2000, 100000, 0, 9000, 9000, 118000),
        new("ST/102", O(7), Coast, Rods, 1000, 50000, 9000, 0, 0, 80000), new("ST/102", O(7), Coast, Pumps, 10, 20000, 1000, 0, 0, 80000),
        new("ST/103", O(8), Farm, Spades, 100, 10000, 0, 0, 0, 15900), new("ST/103", O(8), Farm, Tools, 50, 5000, 0, 450, 450, 15900),
        new("ST/104", O(10), Zone, Free, 300, 30000, 0, 0, 0, 30000),
        new("ST/105", O(12), Overseas, Free, 2000, 200000, 0, 0, 0, 200000) { Port = "INMAA1", Bill = "7654321", BillDate = O(14) },
        new("ST/106", O(14), Cash, Tools, 20, 2000, 0, 180, 180, 2360),
        new("ST/107", O(15), Home, Rods, 2400, 120000, 21600, 0, 0, 141600),
        new("ST/108", O(16), CashKerala, Pumps, 2, 4000, 200, 0, 0, 4200),
        new("ST/110", O(19), Coast, Tools, 100, 10000, 0, 900, 900, 11800),
        new("ST/111", O(20), MartWrong, Rods, 160, 8000, 0, 720, 720, 9440),
        new("ST/112", O(22), Mart, Transport, 0, 6000, 0, 0, 0, 6000) { BuyerPaysTax = true },
        new("CN/11", O(25), Mart, Rods, -200, -10000, 0, -900, -900, -11800, Sold.Note) { OldNo = "ST/101", OldDate = O(5) },
        new("CN/12", O(26), Cash, Tools, -5, -500, 0, -45, -45, -590, Sold.Note) { OldNo = "ST/106", OldDate = O(14) },
        new("ST/113", O(28), Cash, Nails, 40, 1000, 0, 90, 90, 1180),
        new("ST/114", O(30), Farm, Brushes, 40, 2000, 0, 180, 180, 2360),
        new("AR/1", O(30), Mart, Repair, 0, 5000, 0, 450, 450, 5900, Sold.Advance),
        new("ST/116", new(2026, 11, 2), Mart, Rods, 20, 1000, 0, 90, 90, 1180), // next month
    ];

    /// <summary>The same sales in the client's Tally. ST/112 to ST/114, CN/12 and the advance are not entered yet, the export has another amount, ST/115 is there by mistake and ST/109 is cancelled.</summary>
    public static IEnumerable<Sold> Books => List.Where(s => s.Date.Month == 10 && s.No is not ("ST/112" or "ST/113" or "ST/114" or "CN/12" or "AR/1")).Select(s => s.No switch
    {
        "ST/105" => s with { Taxable = 205000, Total = 205000 }, "ST/110" => s with { Igst = 1800, Cgst = 0, Sgst = 0 }, "ST/111" => s with { To = Mart }, _ => s,
    }).Append(new("ST/115", O(31), Farm, Tools, 30, 3000, 0, 270, 270, 3540));
    public static readonly (string No, DateOnly Date) Cancelled = ("ST/109", O(17));

    /// <summary>What the portal has of the client's e-invoices. ST/103, ST/112 and ST/114 have none.</summary>
    private static IEnumerable<Sold> EInvoices => List.Where(s => s.No is "ST/101" or "ST/102" or "ST/104" or "ST/105" or "ST/110" or "ST/111" or "CN/11").Select(s => s.No switch { "ST/110" => s with { Igst = 1800, Cgst = 0, Sgst = 0 }, "ST/111" => s with { To = Mart }, _ => s });

    /// <param name="Count">Documents where the table lists them, otherwise rows.</param>
    public sealed record Table(string Name, int Count, decimal Taxable, decimal Igst, decimal Cgst, decimal Sgst);
    public sealed record Code(string Hsn, string Unit, decimal Rate, decimal Quantity, decimal Taxable, decimal Igst, decimal Cgst, decimal Sgst);
    public static readonly object Answers = new
    {
        note = "Made-up data. These answers were written by hand, not by the app.",
        client = new { gstin = SampleSet.Client, period = "2026-10" },
        // The October rows of the list as they are in the file, mistakes included.
        file = new { rows = 18, documents = 16, taxable = 562500.00m, igst = 31800.00m, cgst = 11025.00m, sgst = 11025.00m, leftOutTaxable = 1000.00m + 563500.00m },
        mustBeCorrected = new Dictionary<string, string> { ["GSTIN_INVALID"] = "ST/111", ["TAX_TYPE"] = "ST/110", ["UNIT_UNKNOWN"] = "ST/113", ["HSN_MISSING"] = "ST/114" },
        questions = new Dictionary<string, string> { ["NUMBER_GAP"] = "ST/109" },
        corrections = new { gstin = new { document = "ST/111", to = Mart.Gstin }, taxType = new { document = "ST/110", to = "IGST" }, unit = new { from = "POUCH", to = "PAC" }, hsn = new { item = "Paint brushes", to = "9603" } },
        // After the corrections.
        tables = new Table[]
        {
            new("4A", 6, 195000, 11800, 10350, 10350), // 101: 100,000 + 102: 70,000 + 103: 5,000 + 110: 10,000 + 111: 8,000 + 114: 2,000
            new("4B", 1, 6000, 0, 150, 150),           // 112: 5%, paid by the buyer
            new("5", 1, 120000, 21600, 0, 0),          // 107: above Rs 1 lakh to another state
            new("6A", 1, 200000, 0, 0, 0), new("6B", 1, 30000, 0, 0, 0),
            new("7", 2, 6500, 200, 225, 225),          // Karnataka 18%: 2,000 + 1,000 - 500. Kerala 5%: 4,000
            new("8", 1, 10000, 0, 0, 0),               // the spades on 103
            new("9B", 1, -10000, 0, -900, -900), new("11A", 1, 5000, 0, 450, 450),
        },
        total = new { taxable = 562500.00m, igst = 33600.00m, cgst = 10275.00m, sgst = 10275.00m },
        clientOwes = new { igst = 33600.00m, cgst = 10125.00m, sgst = 10125.00m }, // without 4B
        hsnRegistered = new Code[]
        {
            new("7214", "KGS", 18, 2960, 148000, 9000, 8820, 8820), // 2,000 + 1,000 + 160 - 200
            new("8201", "NOS", 0, 100, 10000, 0, 0, 0), new("8205", "NOS", 0, 300, 30000, 0, 0, 0), new("8205", "NOS", 18, 150, 15000, 1800, 450, 450), new("8413", "NOS", 5, 10, 20000, 1000, 0, 0),
            new("9603", "NOS", 18, 40, 2000, 0, 180, 180), new("9965", "NA", 5, 0, 6000, 0, 150, 150),
        },
        hsnConsumers = new Code[] { new("7214", "KGS", 18, 2400, 120000, 21600, 0, 0), new("7317", "PAC", 18, 40, 1000, 0, 90, 90), new("8205", "NOS", 0, 2000, 200000, 0, 0, 0), new("8205", "NOS", 18, 15, 1500, 0, 135, 135), new("8413", "NOS", 5, 2, 4000, 200, 0, 0) },
        documents = new[] { new { nature = 1, from = "ST/101", to = "ST/114", total = 14, cancelled = 1 }, new { nature = 5, from = "CN/11", to = "CN/12", total = 2, cancelled = 0 }, new { nature = 6, from = "AR/1", to = "AR/1", total = 1, cancelled = 0 } },
        // Against the Tally export, after the corrections.
        books = new { same = 10, other = new[] { "ST/105" }, notInBooks = new[] { "ST/112", "ST/113", "ST/114", "CN/12", "AR/1" }, onlyInBooks = new[] { "ST/115" }, taxable = 557000.00m, igst = 33600.00m, cgst = 9720.00m, sgst = 9720.00m },
        // For the client whose GSTR-1 is made in TallyPrime.
        forTally = new { entries = new[] { "CN/12", "ST/113", "ST/114" }, byHand = new[] { "AR/1", "ST/112" }, toCorrect = new[] { "ST/105", "ST/115" } },
        // For a client who makes e-invoices.
        eInvoices = new { onPortal = new[] { "CN/11", "ST/101", "ST/102", "ST/104", "ST/105", "ST/110", "ST/111" }, missing = new[] { "ST/103", "ST/112", "ST/114" }, cancelled = "ST/109" },
        quarter = new
        {
            gstin = SampleSet.Quarterly, period = "2026-07_2026-09", rows = 5, tables = new Table[] { new("4A", 3, 38000, 3600, 1620, 1620), new("7", 2, 7000, 100, 125, 125) },
            // July's sale to a registered buyer can go in the optional monthly file. The quarter then does not repeat it.
            julyInMonthlyFile = new Table("4A", 1, 10000, 0, 900, 900), restOfQuarter = new Table[] { new("4A", 2, 28000, 3600, 720, 720), new("7", 2, 7000, 100, 125, 125) },
        },
    };

    public static void WriteAll(string dir)
    {
        WriteList(Path.Combine(dir, "sales-2026-10.xlsx"), "Sample Client One (made-up)", "Sales register, October 2026", List);
        WriteEInvoices(Path.Combine(dir, "einvoices-2026-10.xlsx"), SampleSet.Client, EInvoices, [new(Cancelled.No, Cancelled.Date, Coast, Tools, 60, 6000, 1080, 0, 0, 7080)]);
        var (north, hill) = (SampleSet.MadeUp("07", 401), SampleSet.MadeUp("06", 402));
        File.WriteAllText(Path.Combine(dir, "quarterly-sales-2026-q2.csv"), $"""
            Bill No,Bill Date,Party Name,GSTIN,Place of Supply,Product,HSN/SAC,Unit,Qty,Tax Rate,Taxable Amount,CGST,SGST,IGST,Bill Amount
            Q/1,06-07-2026,Sample North Offices,{north},Delhi,Pens,9608,NOS,500,18%,"10,000.00",900.00,900.00,,"11,800.00"
            Q/2,11-08-2026,Sample Hill Schools,{hill},Haryana,Pens,9608,NOS,1000,18%,"20,000.00",,,"3,600.00","23,600.00"
            Q/3,20-08-2026,Cash,,Delhi,Paper bags,4819,NOS,1000,5%,"5,000.00",125.00,125.00,,"5,250.00"
            Q/4,09-09-2026,Sample North Offices,{north},Delhi,Pens,9608,NOS,400,18%,"8,000.00",720.00,720.00,,"9,440.00"
            Q/5,18-09-2026,Cash,,Uttar Pradesh,Paper bags,4819,NOS,400,5%,"2,000.00",,,100.00,"2,100.00"
            Total,,,,,,,,,,"45,000.00","1,745.00","1,745.00","3,700.00","52,190.00"
            """.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        File.WriteAllText(Path.Combine(dir, "expected-sales.json"), SampleSet.Json(Answers));
    }

    // ---- the client's list -----------------------------------------------
    /// <summary>A sales list as a billing program exports it, with a title above and a total below.</summary>
    public static void WriteList(string path, string company, string title, IReadOnlyList<Sold> rows)
    {
        using var wb = new XLWorkbook(); var s = wb.AddWorksheet("Sales Register");
        s.Cell(1, 1).Value = company; s.Cell(2, 1).Value = title;
        string[] h = ["Invoice No", "Invoice Date", "Document Type", "Customer Name", "GSTIN", "Place of Supply", "Supply Type", "Reverse Charge", "Item", "HSN/SAC", "Unit", "Quantity", "Taxability", "GST Rate", "Taxable Value", "IGST", "CGST", "SGST", "Invoice Total", "Port Code", "Shipping Bill No", "Shipping Bill Date", "Original Invoice No", "Original Invoice Date"];
        for (var i = 0; i < h.Length; i++) s.Cell(4, i + 1).Value = h[i];
        var r = 5;
        foreach (var x in rows)
        {
            object?[] v = [x.No, x.Date, x.Doc, x.To.Name, x.To.Gstin, x.To.Place, x.To.Supply, x.BuyerPaysTax ? "Yes" : "", x.What.Name, x.What.Hsn, x.What.Unit, x.Quantity == 0 ? null : x.Quantity, x.What.Status, x.What.Rate, x.Taxable, x.Igst, x.Cgst, x.Sgst, x.Total, x.Port, x.Bill, x.BillDate, x.OldNo, x.OldDate];
            for (var i = 0; i < v.Length; i++)
                if (v[i] is DateOnly d) { s.Cell(r, i + 1).Value = d.ToDateTime(default); s.Cell(r, i + 1).Style.DateFormat.Format = "dd-mm-yyyy"; }
                else if (v[i] is decimal m) { s.Cell(r, i + 1).Value = m; if (i >= 14) s.Cell(r, i + 1).Style.NumberFormat.Format = "#,##0.00"; }
                else if (v[i] is string { Length: > 0 } t) s.Cell(r, i + 1).Value = t;
            r++;
        }
        s.Cell(r, 4).Value = "Grand Total"; s.Cell(r, 15).Value = rows.Sum(x => x.Taxable); s.Cell(r, 16).Value = rows.Sum(x => x.Igst); s.Cell(r, 17).Value = rows.Sum(x => x.Cgst); s.Cell(r, 18).Value = rows.Sum(x => x.Sgst); s.Cell(r, 19).Value = rows.GroupBy(x => (x.Doc, x.No)).Sum(g => g.First().Total);
        s.Range(r, 15, r, 19).Style.NumberFormat.Format = "#,##0.00"; s.Row(4).Style.Font.Bold = true; s.Columns().Width = 16;
        wb.SaveAs(path);
    }

    // ---- the same in Tally -----------------------------------------------
    /// <summary>The masters that the sales need: buyers, units, items and output tax accounts.</summary>
    public static void TallyMasters(TallyWriter t, IReadOnlyCollection<Sold> rows)
    {
        foreach (var b in rows.Select(r => r.To).Where(b => !IsCash(b)).DistinctBy(b => b.Name)) t.Ledger(b.Name, "Sundry Debtors", b.Gstin);
        foreach (var u in rows.Where(r => r.What.Unit.Length > 0).Select(r => r.What.Code).Distinct()) t.Unit(u.Split('|')[0], u.Split('|')[1]);
        foreach (var g in rows.Where(r => r.What.Unit.Length > 0).GroupBy(r => r.What.Name)) { var w = g.Select(r => r.What).OrderByDescending(x => x.Rate ?? -1).First(); t.Item(w.Name, w.TallyUnit, w.Hsn, w.Rate, w.Status); }
        foreach (var w in rows.Where(r => r.What.Unit.Length == 0).Select(r => r.What).DistinctBy(w => w.Name)) t.SalesLedger(w.Name, w.Hsn, w.Rate, w.Status);
        foreach (var l in rows.SelectMany(TaxOf).Select(x => x.Ledger).Distinct().Order()) t.Ledger(l, "Duties & Taxes");
    }
    /// <summary>The vouchers. Types "Sales" and "Credit Note", the account "Goods Sales" and the group "Cash-in-Hand" with "Cash" must be there.</summary>
    public static void TallyVouchers(TallyWriter t, IEnumerable<Sold> rows)
    {
        foreach (var d in rows.GroupBy(r => (r.Doc, r.No)))
        {
            var f = d.First(); var party = IsCash(f.To) ? "Cash" : f.To.Name; var note = f.Doc == Sold.Note; var goods = d.Where(r => r.What.Unit.Length > 0).ToList();
            var lines = new List<(string, decimal, string)> { (party, f.Total, IsCash(f.To) ? "" : note && f.OldNo.Length > 0 ? "Agst:" + f.OldNo : "New:" + f.No) };
            lines.AddRange(d.Where(r => r.What.Unit.Length == 0).GroupBy(r => r.What.Name).Select(g => (g.Key, -g.Sum(r => r.Taxable), "")));
            lines.AddRange(d.SelectMany(TaxOf).GroupBy(x => x.Ledger).Select(g => (g.Key, -g.Sum(x => x.Amount), "")));
            var extra = (f.To.Supply.StartsWith("SEZ", StringComparison.Ordinal) ? "<GSTREGISTRATIONTYPE>Regular - SEZ</GSTREGISTRATIONTYPE>" : f.To.Abroad ? "<COUNTRYOFRESIDENCE>Singapore</COUNTRYOFRESIDENCE>" : "")
                + TallyWriter.Stock("Goods Sales", [.. goods.Select(r => (r.What.Name, Math.Abs(r.Quantity), r.What.TallyUnit, r.Taxable))]);
            t.Voucher(note ? "Credit Note" : "Sales", f.No, f.Date, party, lines, extra: extra, pos: f.To.Abroad ? "" : f.To.Place);
        }
    }
    private static bool IsCash(Buyer b) => b.Name.StartsWith("Cash", StringComparison.Ordinal);
    private static IEnumerable<(string Ledger, decimal Amount)> TaxOf(Sold r)
    {
        var half = ((r.What.Rate ?? 0) / 2).ToString("0.##", CultureInfo.InvariantCulture);
        if (r.Igst != 0) yield return ($"Output IGST {r.What.Rate:0.##}%", r.Igst);
        if (r.Cgst != 0) yield return ($"Output CGST {half}%", r.Cgst);
        if (r.Sgst != 0) yield return ($"Output SGST {half}%", r.Sgst);
    }

    /// <summary>A Tally export that has only sales.</summary>
    public static void WriteTally(string path, string company, IReadOnlyList<Sold> rows, IEnumerable<(string No, DateOnly Date)> cancelled)
    {
        using var w = new StreamWriter(path, false, Encoding.Unicode); var t = new TallyWriter(w);
        t.Start(company); t.StandardGroups(); t.Type("Sales", "Sales"); t.Type("Credit Note", "Credit Note"); t.Ledger("Cash", "Cash-in-Hand"); t.Ledger("Goods Sales", "Sales Accounts"); t.Ledger("Round Off", "Indirect Expenses");
        TallyMasters(t, rows); TallyVouchers(t, rows);
        foreach (var (no, date) in cancelled) Cancel(t, no, date);
        t.End();
    }
    public static void Cancel(TallyWriter t, string no, DateOnly date) => t.Voucher("Sales", no, date, "", [], extra: "<ISCANCELLED>Yes</ISCANCELLED>");

    // ---- the portal's list of e-invoices -----------------------------------
    /// <summary>In the way the portal's help describes the list. The exact headings are not published, so these are made up too.</summary>
    public static void WriteEInvoices(string path, string gstin, IEnumerable<Sold> there, IEnumerable<Sold> cancelled)
    {
        using var wb = new XLWorkbook(); var about = wb.AddWorksheet("Read me"); about.Cell(1, 1).Value = "GSTIN"; about.Cell(1, 2).Value = gstin; about.Cell(2, 1).Value = "Details from e-invoices (made-up)";
        var all = there.Select(r => (Row: r, Gone: false)).Concat(cancelled.Select(r => (Row: r, Gone: true))).ToList(); var irn = 0;
        Sheet("b2b, sez, de", ["GSTIN/UIN of Recipient", "Receiver Name", "Invoice Number", "Invoice date", "Invoice Value", "Place Of Supply", "Reverse Charge", "Invoice Type"], r => [r.To.Gstin, r.To.Name, r.No, r.Date, r.Total, r.To.Place, r.BuyerPaysTax ? "Y" : "N", r.To.Supply.StartsWith("SEZ", StringComparison.Ordinal) ? "SEZ supplies without payment" : "Regular B2B"], r => r is { Doc: Sold.Invoice, To.Abroad: false });
        Sheet("cdnr", ["GSTIN/UIN of Recipient", "Receiver Name", "Note Number", "Note date", "Note Value", "Place Of Supply", "Reverse Charge", "Note Type"], r => [r.To.Gstin, r.To.Name, r.No, r.Date, Math.Abs(r.Total), r.To.Place, "N", "C"], r => r is { Doc: Sold.Note, To.Abroad: false });
        Sheet("exp", ["Export Type", "Receiver Name", "Invoice Number", "Invoice date", "Invoice Value", "Port Code", "Shipping Bill Number", "Shipping Bill Date"], r => ["WOPAY", r.To.Name, r.No, r.Date, r.Total, r.Port, r.Bill, r.BillDate], r => r.To.Abroad);
        wb.SaveAs(path);

        void Sheet(string name, string[] heads, Func<Sold, object?[]> cells, Func<Sold, bool> mine)
        {
            var s = wb.AddWorksheet(name); s.Cell(1, 1).Value = "Details from e-invoices";
            string[] h = [.. heads, "Rate", "Taxable Value", "Integrated Tax", "Central Tax", "State/UT Tax", "Cess Amount", "IRN", "IRN date", "E-invoice status", "GSTR-1 auto-population/ deletion upon cancellation date", "GSTR-1 auto-population/ deletion status", "Error in auto-population/ deletion"];
            for (var i = 0; i < h.Length; i++) s.Cell(3, i + 1).Value = h[i];
            var at = 4;
            foreach (var (r, gone) in all.Where(x => mine(x.Row)))
            {
                object?[] v = [.. cells(r), r.What.Rate ?? 0, Math.Abs(r.Taxable), Math.Abs(r.Igst), Math.Abs(r.Cgst), Math.Abs(r.Sgst), 0m, (++irn).ToString("x8", CultureInfo.InvariantCulture).PadLeft(64, '5'), r.Date, gone ? "Cancelled" : "Valid", r.Date.AddDays(2), gone ? "Deleted" : "Auto-populated", ""];
                for (var i = 0; i < v.Length; i++) s.Cell(at, i + 1).Value = v[i] switch { DateOnly d => d.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture), decimal m => m, string t => t, _ => "" };
                at++;
            }
        }
    }
}
