using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ClosedXML.Excel;
using GstDeck.Core;

namespace GstDeck.Samples;

/// <summary>
/// Made-up clients, suppliers and invoices with answers written by hand below. The answers are not worked out by the app,
/// so the tests compare two independent things.
/// </summary>
public static class SampleSet
{
    /// <summary>A made-up GSTIN with a right check digit. The PAN part "ZZZZZ" marks it as a sample.</summary>
    public static string MadeUp(string state, int n) { var s = $"{state}ZZZZZ{n:0000}Z1Z"; return s + Gstin.CheckDigit(s); }

    public static readonly string Client = MadeUp("29", 1), Quarterly = MadeUp("07", 2);
    private static readonly string Asha = MadeUp("29", 101), Bharat = MadeUp("27", 102), Chitra = MadeUp("29", 103), Deepa = MadeUp("29", 104), Unknown = MadeUp("33", 105), North = MadeUp("07", 201), Hill = MadeUp("06", 202);
    private const string AshaN = "Sample Asha Steels", BharatN = "Sample Bharat Tools", ChitraN = "Sample Chitra Papers", DeepaN = "Sample Deepa Services", OverseasN = "Sample Overseas Parts";

    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    internal sealed record Doc(string Ctin, string Name, string Kind, string No, DateOnly Date, decimal Taxable, decimal Cgst, decimal Sgst, decimal Igst, string Pos = "29", bool Rejected = false, bool InIms = true, string Avail = "Y", string Reason = "", bool Rcm = false);

    // What the portal has for October 2026.
    private static readonly Doc[] Portal =
    [
        new(Asha, AshaN, "inv", "INV/2026-27/0045", D(2026, 10, 5), 100000, 9000, 9000, 0),
        new(Asha, AshaN, "inv", "INV/2026-27/0051", D(2026, 10, 20), 15000, 1350, 1350, 0),
        new(Asha, AshaN, "inv", "INV/2026-27/0060", D(2026, 10, 25), 30000, 1400, 1400, 0),
        new(Asha, AshaN, "cn", "CN/9", D(2026, 10, 15), 10000, 900, 900, 0),
        new(Bharat, BharatN, "inv", "MH-778", D(2026, 10, 7), 50000, 0, 0, 9000),
        new(Bharat, BharatN, "inv", "MH-102", D(2026, 4, 2), 40000, 0, 0, 7200),
        new(Bharat, BharatN, "inv", "MH-009", D(2025, 2, 10), 8000, 0, 0, 1440, Avail: "N", Reason: "C"),
        new(Chitra, ChitraN, "inv", "A-12", D(2026, 10, 9), 20000, 500.40m, 500.40m, 0),
        new(Chitra, ChitraN, "inv", "A-19", D(2026, 10, 12), 12000, 1080, 1080, 0),
        new(Deepa, DeepaN, "inv", "C-7", D(2026, 10, 14), 5000, 125, 125, 0),
        new(Unknown, "Sample Unknown Traders", "inv", "ZZ/9", D(2026, 10, 18), 7000, 0, 0, 1260, Rejected: true),
    ];
    private const string BoeNo = "1234567", Port = "INBLR4";

    public sealed record Expect(string InvoiceNo, string Result, string MustSay);
    public static readonly object Answers = new
    {
        note = "Made-up data. These answers were written by hand, not by the app.",
        client = new { gstin = Client, period = "2026-10" },
        ledgersToClassify = new[] { "CGST 9%", "SGST 9%" },
        afterClassifying = new { rows = 15, cgst = 14025.00m, sgst = 14025.00m, igst = 64440.00m, monthEndAdjustmentRows = 2 },
        // CGST: P/101 9,000 + P/103 500 + P/104 900 + P/105 2,700 + P/106 125 + P/109 500 + P/110 900 and 500 - DN/1 900 + J/2 250 - J/3 450
        // IGST: P/102 9,000 + P/107 7,200 + P/108 1,440 + IP/1 46,800
        gstr2b = new Expect[]
        {
            new("INV/2026-27/0045", "Exact", "all amounts are the same"),
            new("MH778", "Probable", "written differently"),
            new("A-12", "Probable", "rounding"),
            new("A-19", "ValueMismatch", "2,000.00"),
            new("K/55", "MissingInPortal", "but not this one"),
            new("CN/9", "Exact", "all amounts are the same"),
            new("1234567", "Exact", "all amounts are the same"),
            new("C-7", "Exact", "all amounts are the same"),
            new("MH-102", "Exact", "all amounts are the same"),
            new("MH-009", "Exact", "ITC is not available"),
            new("INV/2026-27/0060", "Exact", "all amounts are the same"),
            new("INV/2026-27/0051", "MissingInBooks", "not in books"),
            new("ZZ/9", "MissingInBooks", "rejected part"),
        },
        ims = new Dictionary<string, string> { ["INV/2026-27/0045"] = "Accept", ["MH-778"] = "Accept", ["A-12"] = "Accept", ["A-19"] = "Pending", ["CN/9"] = "Accept", ["INV/2026-27/0051"] = "Pending", ["ZZ/9"] = "Pending", ["1234567"] = "Accept" },
        flags = new Dictionary<string, string[]>
        {
            ["S17_5"] = ["C-7"], ["UNPAID_180"] = ["MH-009", "MH-102"], ["TIME_LIMIT"] = ["MH-009"], ["ITC_NOT_AVAILABLE"] = ["MH-009"], ["REVERSE_CHARGE"] = ["J/2"], ["DUPLICATE"] = ["A-12"],
            ["MISSING_IN_2B"] = ["A-12", "K/55"], ["MISSING_IN_BOOKS"] = ["INV/2026-27/0051"], ["MISMATCH"] = ["A-19"], ["PROBABLE_MATCH"] = ["A-12", "MH-778"], ["REVERSAL"] = ["J/3"], ["MISSING_FIELD"] = ["J/2"],
        },
    };

    public static void WriteAll(string dir)
    {
        Directory.CreateDirectory(dir);
        string P(string n) => Path.Combine(dir, n);
        using (var w = new StreamWriter(P("tally-2026-10.xml"), false, Encoding.Unicode)) Tally(w);
        PurchaseExcel(P("purchases-2026-10.xlsx"));
        File.WriteAllText(P("ims-2026-10.json"), Json(ImsJson()));
        File.WriteAllText(P("gstr2b-2026-10.json"), Json(Gstr2bJson()));
        Gstr2bExcel(P("gstr2b-2026-10.xlsx"));
        File.WriteAllText(P("quarterly-purchases-2026-q2.csv"), $"""
            Bill Date,Bill No,Party Name,GSTIN,Taxable Amount,CGST,SGST,IGST,Invoice Total
            05-07-2026,N/1,Sample North Stores,{North},"10,000.00",900.00,900.00,,"11,800.00"
            18-08-2026,N/2,Sample North Stores,{North},"4,000.00",100.00,100.00,,"4,200.00"
            22-09-2026,HR-77,Sample Hill Motors,{Hill},"25,000.00",,,"4,500.00","29,500.00"
            Total,,,,"39,000.00","1,000.00","1,000.00","4,500.00","45,500.00"
            """.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        File.WriteAllText(P("quarterly-gstr2b-2026-q2.json"), Json(Wrap(Quarterly, "092026", "14-10-2026",
            [new(North, "Sample North Stores", "inv", "N/1", D(2026, 7, 5), 10000, 900, 900, 0, "07"), new(Hill, "Sample Hill Motors", "inv", "HR-77", D(2026, 9, 22), 25000, 0, 0, 4500, "07")], false)));
        File.WriteAllText(P("expected.json"), Json(Answers));
        SalesSet.WriteAll(dir);
    }

    internal static string Json(object o) => JsonSerializer.Serialize(o, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }).Replace("\r\n", "\n") + "\n";
    private static string Dm(DateOnly d) => d.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);

    // ---- Tally -----------------------------------------------------------
    private static void Tally(TextWriter w)
    {
        var t = new TallyWriter(w);
        t.Start("Sample Client One (made-up)"); t.StandardGroups();
        t.Type("Purchase", "Purchase"); t.Type("Import Purchase", "Purchase"); t.Type("Journal", "Journal"); t.Type("Debit Note", "Debit Note"); t.Type("Payment", "Payment"); t.Type("Sales", "Sales"); t.Type("Credit Note", "Credit Note");
        t.Ledger(AshaN, "Local Suppliers", Asha); t.Ledger(BharatN, "Sundry Creditors", Bharat); t.Ledger(ChitraN, "Local Suppliers", Chitra); t.Ledger(DeepaN, "Local Suppliers", Deepa); t.Ledger(OverseasN, "Sundry Creditors"); t.Ledger("Cash", "Cash-in-Hand");
        t.Ledger("Goods Purchase", "Purchase Accounts"); t.Ledger("Staff Food and Catering", "Indirect Expenses"); t.Ledger("Freight Inward", "Direct Expenses"); t.Ledger("ITC Reversed Expense", "Indirect Expenses"); t.Ledger("Goods Sales", "Sales Accounts"); t.Ledger("Sample Bank", "Bank Accounts"); t.Ledger("Round Off", "Indirect Expenses");
        // The trap: these two say neither input nor output, and are really input tax.
        t.Ledger("CGST 9%", "Duties & Taxes", head: "Central Tax"); t.Ledger("SGST 9%", "Duties & Taxes", head: "State Tax");
        foreach (var l in new[] { "Input CGST 9%", "Input SGST 9%", "Input CGST 2.5%", "Input SGST 2.5%", "Input IGST 18%", "Input CGST RCM 2.5%", "Input SGST RCM 2.5%", "Input IGST on Import 18%", "RCM CGST Payable", "RCM SGST Payable", "GST Payable", "TDS on Contract" }) t.Ledger(l, "Duties & Taxes");

        var sold = SalesSet.Books.ToList(); SalesSet.TallyMasters(t, sold);

        void Buy(string no, DateOnly date, string party, string inv, DateOnly invDate, decimal taxable, (string, decimal)[] tax, string exp = "Goods Purchase", string type = "Purchase", string narration = "", decimal? round = null)
        {
            var total = taxable + tax.Sum(x => x.Item2) + (round ?? 0);
            var lines = new List<(string, decimal, string)> { (party, -total, "New:" + inv), (exp, taxable, "") };
            lines.AddRange(tax.Select(x => (x.Item1, x.Item2, "")));
            if (round is { } r) lines.Add(("Round Off", r, ""));
            t.Voucher(type, no, date, party, lines, inv, invDate, narration, pos: party == OverseasN ? "" : "Karnataka");
        }
        void Pay(string no, DateOnly date, string party, string bill, decimal amount) => t.Voucher("Payment", no, date, party, [(party, amount, "Agst:" + bill), ("Sample Bank", -amount, "")]);

        Buy("P/101", D(2026, 10, 6), AshaN, "INV/2026-27/0045", D(2026, 10, 5), 100000, [("CGST 9%", 9000), ("SGST 9%", 9000)]);
        Buy("P/102", D(2026, 10, 8), BharatN, "MH778", D(2026, 10, 7), 50000, [("Input IGST 18%", 9000)]);
        Buy("P/103", D(2026, 10, 10), ChitraN, "A-12", D(2026, 10, 9), 20000, [("Input CGST 2.5%", 500), ("Input SGST 2.5%", 500)]);
        Buy("P/104", D(2026, 10, 13), ChitraN, "A-19", D(2026, 10, 12), 10000, [("Input CGST 9%", 900), ("Input SGST 9%", 900)]);
        Buy("P/105", D(2026, 10, 16), DeepaN, "K/55", D(2026, 10, 16), 30000, [("Input CGST 9%", 2700), ("Input SGST 9%", 2700)]);
        Buy("P/106", D(2026, 10, 14), DeepaN, "C-7", D(2026, 10, 14), 5000, [("Input CGST 2.5%", 125), ("Input SGST 2.5%", 125)], "Staff Food and Catering", narration: "Food for staff & guests");
        Buy("P/107", D(2026, 10, 19), BharatN, "MH-102", D(2026, 4, 2), 40000, [("Input IGST 18%", 7200)], narration: "Old bill received now");
        Buy("P/108", D(2026, 10, 19), BharatN, "MH-009", D(2025, 2, 10), 8000, [("Input IGST 18%", 1440)]);
        Buy("P/109", D(2026, 10, 21), ChitraN, "A-12", D(2026, 10, 9), 20000, [("Input CGST 2.5%", 500), ("Input SGST 2.5%", 500)]); // entered twice
        Buy("P/110", D(2026, 10, 26), AshaN, "INV/2026-27/0060", D(2026, 10, 25), 30000, [("Input CGST 9%", 900), ("Input SGST 9%", 900), ("Input CGST 2.5%", 500), ("Input SGST 2.5%", 500)]); // two rates
        Buy("IP/1", D(2026, 10, 22), OverseasN, BoeNo, D(2026, 10, 21), 260000, [("Input IGST on Import 18%", 46800)], type: "Import Purchase");
        t.Voucher("Debit Note", "DN/1", D(2026, 10, 15), AshaN, [(AshaN, 11800, "Agst:INV/2026-27/0045"), ("Goods Purchase", -10000, ""), ("Input CGST 9%", -900, ""), ("Input SGST 9%", -900, "")], "CN/9", D(2026, 10, 15), "Goods returned");
        t.Voucher("Journal", "J/2", D(2026, 10, 24), "Freight Inward", [("Freight Inward", 10000, ""), ("Sample Bank", -10000, ""), ("Input CGST RCM 2.5%", 250, ""), ("Input SGST RCM 2.5%", 250, ""), ("RCM CGST Payable", -250, ""), ("RCM SGST Payable", -250, "")], narration: "Goods transport, reverse charge");
        t.Voucher("Journal", "J/3", D(2026, 10, 28), "ITC Reversed Expense", [("ITC Reversed Expense", 900, ""), ("Input CGST 9%", -450, ""), ("Input SGST 9%", -450, "")], narration: "Credit reversed on goods lost");
        t.Voucher("Journal", "J/4", D(2026, 10, 31), "Output CGST 9%", [("Output CGST 9%", 1800, ""), ("Output SGST 9%", 1800, ""), ("Input CGST 9%", -1800, ""), ("Input SGST 9%", -1800, "")], narration: "GST set-off for October");
        SalesSet.TallyVouchers(t, sold); SalesSet.Cancel(t, SalesSet.Cancelled.No, SalesSet.Cancelled.Date);
        t.Voucher("Purchase", "P/111", D(2026, 10, 27), AshaN, [(AshaN, -118, ""), ("Goods Purchase", 100, ""), ("Input CGST 9%", 9, ""), ("Input SGST 9%", 9, "")], "CANCELLED/1", D(2026, 10, 27), extra: "<ISCANCELLED>Yes</ISCANCELLED>");
        Buy("P/120", D(2026, 11, 2), AshaN, "INV/2026-27/0070", D(2026, 11, 2), 1000, [("Input CGST 9%", 90), ("Input SGST 9%", 90)]); // next month
        Pay("PAY/1", D(2026, 10, 30), AshaN, "INV/2026-27/0045", 106200);
        Pay("PAY/2", D(2026, 10, 30), BharatN, "MH778", 20000); // part payment only
        t.End();
    }

    // ---- the same purchases as an Excel register -------------------------
    private static void PurchaseExcel(string path)
    {
        using var wb = new XLWorkbook(); var s = wb.AddWorksheet("Purchase Register");
        s.Cell(1, 1).Value = "Sample Client One (made-up)"; s.Cell(2, 1).Value = "Purchase register, October 2026";
        string[] h = ["Date", "Particulars", "Voucher Type", "Vch No.", "GSTIN/UIN", "Supplier Inv No", "Supplier Inv Date", "Taxable Value", "CGST 9%", "SGST 9%", "CGST 2.5%", "SGST 2.5%", "IGST", "TCS", "Gross Total", "Place of Supply"];
        for (var i = 0; i < h.Length; i++) s.Cell(4, i + 1).Value = h[i];
        var r = 5;
        void Row(DateOnly d, string p, string type, string no, string g, string inv, DateOnly id, decimal tv, decimal c9, decimal c25, decimal ig)
        {
            object[] v = [d, p, type, no, g, inv, id, tv, c9, c9, c25, c25, ig, 0m, tv + 2 * c9 + 2 * c25 + ig, "Karnataka"];
            for (var i = 0; i < v.Length; i++) s.Cell(r, i + 1).Value = v[i] switch { DateOnly x => x.ToDateTime(default), decimal m => m, var o => o.ToString() };
            r++;
        }
        Row(D(2026, 10, 6), AshaN, "Purchase", "P/101", Asha, "INV/2026-27/0045", D(2026, 10, 5), 100000, 9000, 0, 0);
        Row(D(2026, 10, 8), BharatN, "Purchase", "P/102", Bharat, "MH778", D(2026, 10, 7), 50000, 0, 0, 9000);
        Row(D(2026, 10, 10), ChitraN, "Purchase", "P/103", Chitra, "A-12", D(2026, 10, 9), 20000, 0, 500, 0);
        Row(D(2026, 10, 13), ChitraN, "Purchase", "P/104", Chitra, "A-19", D(2026, 10, 12), 10000, 900, 0, 0);
        Row(D(2026, 10, 15), AshaN, "Debit Note", "DN/1", Asha, "CN/9", D(2026, 10, 15), 10000, 900, 0, 0); // plus in the file, minus in the register
        s.Cell(r, 2).Value = "Grand Total"; s.Cell(r, 8).Value = 190000; s.Cell(r, 9).Value = 10800; s.Cell(r, 10).Value = 10800; s.Cell(r, 11).Value = 500; s.Cell(r, 12).Value = 500; s.Cell(r, 13).Value = 9000;
        s.Range(5, 1, r, 1).Style.DateFormat.Format = "dd-mm-yyyy"; s.Range(5, 7, r, 7).Style.DateFormat.Format = "dd-mm-yyyy"; s.Columns().Width = 18;
        wb.SaveAs(path);
    }

    // ---- portal files ----------------------------------------------------
    private static object ImsJson() => Ims(Client, "102026", Portal, true);

    internal static object Ims(string gstin, string period, IEnumerable<Doc> docs, bool import)
    {
        List<object> List(string kind) => docs.Where(d => d.Kind == kind && d.InIms).Select(d => (object)new Dictionary<string, object>
        {
            ["stin"] = d.Ctin, ["trdnm"] = d.Name, [kind == "cn" ? "nt_num" : "inum"] = d.No, [kind == "cn" ? "nt_dt" : "idt"] = Dm(d.Date), ["val"] = d.Taxable + d.Cgst + d.Sgst + d.Igst, ["txval"] = d.Taxable,
            ["iamt"] = d.Igst, ["camt"] = d.Cgst, ["samt"] = d.Sgst, ["cess"] = 0, ["pos"] = d.Pos, ["rtnprd"] = period, ["srcform"] = "R1", ["srcfilstatus"] = "Filed", ["action"] = "N", ["ispendactblocked"] = "N",
        }).ToList();
        var all = new Dictionary<string, object> { ["rgstin"] = gstin, ["rtnprd"] = period, ["b2b"] = List("inv"), ["b2bcn"] = List("cn") };
        if (import) all["impg"] = new[] { new { boenum = BoeNo, boedt = "21-10-2026", portcode = Port, txval = 260000, igst = 46800, cess = 0, action = "N", srcfilstatus = "Filed" } };
        return all;
    }

    private static object Gstr2bJson() => Wrap(Client, "102026", "14-11-2026", Portal, true);

    internal static object Wrap(string gstin, string period, string made, IEnumerable<Doc> docs, bool import)
    {
        var all = docs.ToList();
        List<object> Sec(string kind, bool rejected) => all.Where(d => d.Kind == kind && d.Rejected == rejected).GroupBy(d => (d.Ctin, d.Name)).Select(g => (object)new Dictionary<string, object>
        {
            ["ctin"] = g.Key.Ctin, ["trdnm"] = g.Key.Name, ["supprd"] = period, ["supfildt"] = made,
            [kind == "cn" ? "nt" : "inv"] = g.Select(d => new Dictionary<string, object>
            {
                [kind == "cn" ? "ntnum" : "inum"] = d.No, ["typ"] = kind == "cn" ? "C" : "R", ["dt"] = Dm(d.Date), ["val"] = d.Taxable + d.Cgst + d.Sgst + d.Igst, ["pos"] = d.Pos, ["rev"] = d.Rcm ? "Y" : "N", ["itcavl"] = d.Avail, ["rsn"] = d.Reason,
                ["txval"] = d.Taxable, ["igst"] = d.Igst, ["cgst"] = d.Cgst, ["sgst"] = d.Sgst, ["cess"] = 0, ["imsStatus"] = d.Rejected ? "R" : "A",
            }).ToList(),
        }).ToList();
        List<object> Sum(string kind) => all.Where(d => d.Kind == kind && !d.Rejected).GroupBy(d => (d.Ctin, d.Name)).Select(g => (object)new { ctin = g.Key.Ctin, trdnm = g.Key.Name, supprd = period, ttldocs = g.Count(), txval = g.Sum(d => d.Taxable), igst = g.Sum(d => d.Igst), cgst = g.Sum(d => d.Cgst), sgst = g.Sum(d => d.Sgst), cess = 0 }).ToList();
        var data = new Dictionary<string, object> { ["b2b"] = Sec("inv", false), ["cdnr"] = Sec("cn", false) };
        if (import) data["impg"] = new[] { new { refdt = "21-10-2026", recdt = "21-10-2026", portcode = Port, boenum = BoeNo, boedt = "21-10-2026", isamd = "N", txval = 260000, igst = 46800, cess = 0 } };
        return new { chksum = "made-up", data = new { gstin, rtnprd = period, version = "4.0", gendt = made, cpsumm = new Dictionary<string, object> { ["b2b"] = Sum("inv"), ["cdnr"] = Sum("cn") }, docdata = data, docRejdata = new { b2b = Sec("inv", true) } } };
    }

    /// <summary>In the layout of the portal's Excel download, as far as it is publicly described.</summary>
    private static void Gstr2bExcel(string path)
    {
        using var wb = new XLWorkbook();
        var read = wb.AddWorksheet("Read me");
        foreach (var (i, a, b) in new[] { (4, "Financial Year", "2026-27"), (5, "Tax Period", "October"), (6, "GSTIN", Client), (7, "Legal Name", "Sample Client One (made-up)"), (8, "Date of generation", "14/11/2026") }) { read.Cell(i, 1).Value = a; read.Cell(i, 2).Value = b; }
        void Sheet(string name, string kind, bool rejected)
        {
            var s = wb.AddWorksheet(name); var n = kind == "cn" ? "Note" : "Invoice";
            s.Cell(1, 1).Value = "Goods and Services Tax - GSTR-2B"; s.Cell(3, 1).Value = "Taxable inward supplies received from registered persons";
            (string Top, string Sub)[] h = [("GSTIN of supplier", ""), ("Trade/Legal name", ""), ($"{(kind == "cn" ? "Credit note/Debit note" : "Invoice")} Details", $"{n} number"), .. (kind == "cn" ? new[] { ("", "Note type") } : []), ("", $"{n} type"), ("", $"{n} Date"), ("", $"{n} Value(₹)"),
                ("Place of supply", ""), ("Supply Attract Reverse Charge", ""), ("Taxable Value (₹)", ""), ("Tax Amount", "Integrated Tax(₹)"), ("", "Central Tax(₹)"), ("", "State/UT Tax(₹)"), ("", "Cess(₹)"), ("GSTR-1/IFF/GSTR-5 Period", ""), ("GSTR-1/IFF/GSTR-5 Filing Date", ""), ("ITC Availability", ""), ("Reason", "")];
            for (var i = 0; i < h.Length; i++) { if (h[i].Top.Length > 0) s.Cell(5, i + 1).Value = h[i].Top; if (h[i].Sub.Length > 0) s.Cell(6, i + 1).Value = h[i].Sub; }
            var r = 7;
            foreach (var d in Portal.Where(d => d.Kind == kind && d.Rejected == rejected))
            {
                object[] v = [d.Ctin, d.Name, d.No, .. (kind == "cn" ? new object[] { "Credit Note" } : []), "Regular", d.Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), d.Taxable + d.Cgst + d.Sgst + d.Igst, States.Name(d.Pos), "No", d.Taxable, d.Igst, d.Cgst, d.Sgst, 0m, "Oct'26", "11/11/2026", d.Avail == "Y" ? "Yes" : "No", d.Reason == "C" ? "Return filed post annual cut-off" : ""];
                for (var i = 0; i < v.Length; i++) s.Cell(r, i + 1).Value = v[i] is decimal m ? m : v[i].ToString();
                r++;
            }
        }
        Sheet("B2B", "inv", false); Sheet("B2B-CDNR", "cn", false); Sheet("B2B(Rejected)", "inv", true);
        var im = wb.AddWorksheet("IMPG");
        string[] top = ["ICEGATE Reference Date", "Port Code", "Bill of Entry Details", "", "", "Amount of tax (₹)", ""], sub = ["", "", "Number", "Date", "Taxable Value", "Integrated Tax(₹)", "Cess(₹)"];
        for (var i = 0; i < 7; i++) { if (top[i].Length > 0) im.Cell(5, i + 1).Value = top[i]; if (sub[i].Length > 0) im.Cell(6, i + 1).Value = sub[i]; }
        im.Cell(7, 1).Value = "21/10/2026"; im.Cell(7, 2).Value = Port; im.Cell(7, 3).Value = BoeNo; im.Cell(7, 4).Value = "21/10/2026"; im.Cell(7, 5).Value = 260000; im.Cell(7, 6).Value = 46800; im.Cell(7, 7).Value = 0;
        wb.SaveAs(path);
    }
}
