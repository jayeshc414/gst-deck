using System.IO.Compression;
using System.Text;
using GstDeck.Core;
using GstDeck.Core.Checks;
using GstDeck.Core.Imports;
using GstDeck.Core.Imports.Tally;
using GstDeck.Core.Matching;
using GstDeck.Samples;
using static GstDeck.Tests.T;

namespace GstDeck.Tests;

public class TallyTests
{
    private static TallyImport Read(string path, Dictionary<string, LedgerClass>? saved = null, TaxPeriod? p = null) => TallyImporter.Read(path, p ?? Oct, saved ?? [], Rules.AllRates);
    private static TallyImport Small(Action<TallyWriter> vouchers, Dictionary<string, LedgerClass>? saved = null, Action<TallyWriter>? masters = null)
    {
        var w = new StringWriter(); var t = new TallyWriter(w);
        t.Start("X"); t.StandardGroups(); t.Ledger("S", "Sundry Creditors", SampleSet.MadeUp("29", 9)); t.Ledger("Goods", "Purchase Accounts"); t.Ledger("Sales A", "Sales Accounts"); t.Ledger("Cust", "Sundry Debtors");
        foreach (var l in new[] { "Input CGST 9%", "Input SGST 9%", "Output CGST 9%", "Output SGST 9%", "CGST", "SGST", "GST Payable" }) t.Ledger(l, "Duties & Taxes");
        masters?.Invoke(t); vouchers(t); t.End();
        var path = Temp(w.ToString());
        try { return Read(path, saved); } finally { File.Delete(path); }
    }
    private static readonly DateOnly Day = D(2026, 10, 5);

    [Fact]
    public void Unclear_ledgers_are_listed_and_never_dropped()
    {
        var r = Read(Sample("tally-2026-10.xml"));
        Assert.Equal(Expected.GetProperty("ledgersToClassify").EnumerateArray().Select(x => x.GetString()), r.Unclassified.Select(l => l.Name));
        Assert.True(r.Totals.Balanced);
        Assert.Equal(18000, r.Totals.Rows.Sum(x => x.NotClassified)); // the tax is shown, not lost
        Assert.Contains("may be input tax", r.Unclassified.First().Hint);
    }

    [Fact]
    public void Sample_register_agrees_with_the_hand_written_answer()
    {
        var r = Read(Sample("tally-2026-10.xml"), Trap); var e = Expected.GetProperty("afterClassifying");
        Assert.Empty(r.Unclassified); Assert.True(r.Totals.Balanced);
        Assert.Equal(e.GetProperty("rows").GetInt32(), r.Lines.Count);
        Assert.Equal((e.GetProperty("cgst").GetDecimal(), e.GetProperty("sgst").GetDecimal(), e.GetProperty("igst").GetDecimal()), (r.Lines.Sum(l => l.Cgst), r.Lines.Sum(l => l.Sgst), r.Lines.Sum(l => l.Igst)));
        Assert.Equal(e.GetProperty("monthEndAdjustmentRows").GetInt32(), r.Adjustments.Count);
        Assert.DoesNotContain(r.Lines, l => l.VoucherNo is "J/4" or "P/111" or "P/120" or "ST/101"); // adjustment, cancelled, next month, sale
        var dn = r.Lines.Single(l => l.VoucherNo == "DN/1"); Assert.Equal((-10000m, -900m, "Debit Note"), (dn.Taxable!.Value, dn.Cgst, dn.VoucherTypeLabel));
        var rev = r.Lines.Single(l => l.VoucherNo == "J/3"); Assert.Null(rev.Taxable); Assert.Equal(Nature.Reversal, rev.Nature);
        Assert.Equal("RCM", r.Lines.Single(l => l.VoucherNo == "J/2").VoucherTypeLabel); Assert.Equal("Import", r.Lines.Single(l => l.VoucherNo == "IP/1").VoucherTypeLabel);
        Assert.Equal([(18m, 10000m), (5m, 20000m)], r.Lines.Where(l => l.VoucherNo == "P/110").Select(l => (l.Rate!.Value, l.Taxable!.Value)));
        Assert.Equal(D(2026, 10, 30), r.Lines.Single(l => l.VoucherNo == "P/101").PaymentDate); Assert.Null(r.Lines.Single(l => l.VoucherNo == "P/102").PaymentDate); // part payment
        var p = r.Lines.Single(l => l.VoucherNo == "P/101"); Assert.Equal(("INV/2026-27/0045", D(2026, 10, 5), "29", 18m), (p.InvoiceNo, p.InvoiceDate!.Value, p.PlaceOfSupply, p.Rate!.Value));
    }

    [Fact]
    public void Purchases_of_another_GSTIN_of_the_company_are_left_out_in_the_open()
    {
        var (mine, other) = (SampleSet.Client, SampleSet.MadeUp("27", 77)); (string, decimal, string)[] lines = [("S", -118, ""), ("Goods", 100, ""), ("Input CGST 9%", 9, ""), ("Input SGST 9%", 9, "")];
        var w = new StringWriter(); var t = new TallyWriter(w);
        t.Start("X"); t.StandardGroups(); t.Ledger("S", "Sundry Creditors"); t.Ledger("Goods", "Purchase Accounts"); t.Ledger("Input CGST 9%", "Duties & Taxes"); t.Ledger("Input SGST 9%", "Duties & Taxes");
        t.Voucher("Purchase", "1", Day, "S", lines, extra: $"<CMPGSTIN>{mine}</CMPGSTIN>"); t.Voucher("Purchase", "2", Day, "S", lines, extra: $"<CMPGSTIN>{other}</CMPGSTIN>"); t.Voucher("Purchase", "3", Day, "S", lines); t.End();
        var path = Temp(w.ToString());
        try
        {
            var r = TallyImporter.Read(path, Oct, new Dictionary<string, LedgerClass>(), Rules.AllRates, own: mine);
            Assert.Equal(["1", "3"], r.Lines.Select(l => l.VoucherNo)); Assert.True(r.Totals.Balanced); Assert.Equal((other, 1), (r.OtherUnits.Single().Key, r.OtherUnits.Single().Value));
            var c = r.Totals.Rows.First(x => x.Name.StartsWith("Input CGST 9% (debit)")); Assert.Equal((27m, 18m, 9m), (c.Read, c.InRegister, c.LeftOut)); Assert.Contains(other, c.Why);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void One_ledger_for_input_and_output()
    {
        Dictionary<string, LedgerClass> both = new() { ["CGST"] = new(LedgerUse.Both, TaxHead.Cgst, null, ""), ["SGST"] = new(LedgerUse.Both, TaxHead.Sgst, null, "") };
        var r = Small(t =>
        {
            t.Voucher("Purchase", "1", Day, "S", [("S", -118, ""), ("Goods", 100, ""), ("CGST", 9, ""), ("SGST", 9, "")], "A1", Day);
            t.Voucher("Sales", "2", Day, "Cust", [("Cust", 236, ""), ("Sales A", -200, ""), ("CGST", -18, ""), ("SGST", -18, "")]);
        }, both);
        Assert.Equal((9m, 18m), (Assert.Single(r.Lines).Cgst, r.Lines[0].Rate!.Value)); // the rate comes from the amounts
        Assert.True(r.Totals.Balanced); Assert.Contains(r.Totals.Rows, x => x.Name == "CGST (credit)" && x.LeftOut == 18);
    }

    [Fact]
    public void Output_named_ledger_used_on_purchases_is_asked_about()
    {
        var r = Small(t => t.Voucher("Purchase", "1", Day, "S", [("S", -118, ""), ("Goods", 100, ""), ("Output CGST 9%", 9, ""), ("Output SGST 9%", 9, "")], "A1", Day));
        Assert.Equal(["Output CGST 9%", "Output SGST 9%"], r.Unclassified.Select(l => l.Name)); Assert.True(r.Totals.Balanced);
    }

    [Fact]
    public void Item_invoice_with_the_purchase_ledger_in_stock_lines()
    {
        var r = Small(t => t.Voucher("Purchase", "1", Day, "S", [("S", -118, ""), ("Input CGST 9%", 9, ""), ("Input SGST 9%", 9, "")], "A1", Day,
            extra: "<ALLINVENTORYENTRIES.LIST><STOCKITEMNAME>Bolt</STOCKITEMNAME><AMOUNT>-100.00</AMOUNT><ACCOUNTINGALLOCATIONS.LIST><LEDGERNAME>Goods</LEDGERNAME><AMOUNT>-100.00</AMOUNT></ACCOUNTINGALLOCATIONS.LIST></ALLINVENTORYENTRIES.LIST>"));
        Assert.Equal(100, Assert.Single(r.Lines).Taxable); Assert.Empty(r.Notes);
    }

    [Fact]
    public void Purchase_return_against_a_supplier_is_not_taken_as_an_adjustment()
    {
        var r = Small(t => t.Voucher("Journal", "1", Day, "S", [("S", 118, ""), ("Goods", -100, ""), ("Input CGST 9%", -9, ""), ("Input SGST 9%", -9, "")]));
        Assert.Equal(-9, Assert.Single(r.Lines).Cgst); Assert.Empty(r.Adjustments);
    }

    private static IEnumerable<(string, decimal, string)> Bill(decimal value) => [("S", -value * 1.18m, ""), ("Goods", value, ""), ("Input CGST 9%", value * .09m, ""), ("Input SGST 9%", value * .09m, "")];

    [Theory] // name in the file, and the Tally type it is made from
    [InlineData("Purchase Order", "Purchase Order")] [InlineData("PO Mumbai", "Purchase Order")] [InlineData("Receipt Note", "Receipt Note")] [InlineData("Memorandum", "")]
    public void Vouchers_that_tally_keeps_out_of_the_accounts_are_left_out_and_reported(string type, string parent)
    {
        var r = Small(t => { t.Voucher("Purchase", "1", Day, "S", Bill(100), "A1", Day); t.Voucher(type, "2", Day, "S", Bill(1000), "A2", Day); }, masters: t => { if (parent.Length > 0) t.Type(type, parent); });
        Assert.Equal("1", Assert.Single(r.Lines).VoucherNo); Assert.True(r.Totals.Balanced);
        Assert.Contains(type, r.NotInAccounts); Assert.Contains("180.00", r.NotInAccounts); Assert.Contains(r.NotInAccounts, r.Totals.Notes);
    }

    [Fact]
    public void A_purchase_type_that_is_only_named_like_an_order_still_counts()
    {
        var r = Small(t => t.Voucher("Purchase Order", "1", Day, "S", Bill(100), "A1", Day), masters: t => t.Type("Purchase Order", "Purchase"));
        Assert.Equal("Purchase", Assert.Single(r.Lines).VoucherType); Assert.Empty(r.NotInAccounts);
    }

    [Theory]
    [InlineData("Freight under reverse charge", true)] [InlineData("Being RCM on legal fees, bill no 45", true)] [InlineData("Invoice no 45 RCM", true)]
    [InlineData("Supply attracts reverse charge: Yes", true)] [InlineData("RCM no. 45/2026", true)] [InlineData("GST not paid yet under RCM", true)] [InlineData("RCM not applicable up to Sep, RCM from Oct", true)]
    [InlineData("Reverse charge applicable: No", false)] [InlineData("Rent for Oct. No RCM", false)] [InlineData("Supplies attract reverse charge (N)", false)]
    [InlineData("Reverse charge: No", false)] [InlineData("RCM - N", false)] [InlineData("not under reverse charge", false)] [InlineData("Reverse charge not applicable", false)] [InlineData("Office rent", false)]
    public void Reverse_charge_in_words(string narration, bool yes) => Assert.Equal(yes, LedgerRules.IsRcm(narration));

    [Fact] public void Unbalanced_voucher_is_noted() => Assert.Contains(Small(t => t.Voucher("Purchase", "1", Day, "S", [("S", -500, ""), ("Goods", 100, ""), ("Input CGST 9%", 9, ""), ("Input SGST 9%", 9, "")])).Notes, n => n.Code == "UNBALANCED");
    [Fact] public void No_masters_is_refused() { var p = Temp("<ENVELOPE><VOUCHER><DATE>20261001</DATE></VOUCHER></ENVELOPE>"); try { Assert.Contains("no ledger masters", Assert.Throws<ImportException>(() => Read(p)).Message); } finally { File.Delete(p); } }
    [Fact] public void A_cut_off_file_is_refused()
    {
        var all = File.ReadAllText(Sample("tally-2026-10.xml")); var p = Temp(all[..(all.Length * 3 / 4)]);
        try { Assert.Throws<ImportException>(() => Read(p)); } finally { File.Delete(p); }
    }

    [Theory] // name, group, use, full rate
    [InlineData("CGST 9%", "Duties & Taxes", LedgerUse.Unclassified, 18)]
    [InlineData("Input CGST 9%", "Duties & Taxes", LedgerUse.Input, 18)]
    [InlineData("CGST 9%", "Input Tax Credit", LedgerUse.Input, 18)]
    [InlineData("IGST Input @ 18%", "Duties & Taxes", LedgerUse.Input, 18)]
    [InlineData("SGST Input 2.5%", "Duties & Taxes", LedgerUse.Input, 5)]
    [InlineData("Output SGST 9%", "Duties & Taxes", LedgerUse.Output, 18)]
    [InlineData("Input IGST RCM 5%", "Duties & Taxes", LedgerUse.ReverseCharge, 5)]
    [InlineData("GST Payable", "Duties & Taxes", LedgerUse.Output, null)]
    [InlineData("Duty Clearing", "Duties & Taxes", LedgerUse.Unclassified, null)]
    public void Ledger_names(string name, string group, LedgerUse use, int? rate)
    {
        var c = LedgerRules.Classify(name, group == "Input Tax Credit" ? [group, "Duties & Taxes"] : [group], "", [.. Rules.AllRates], null)!;
        Assert.Equal((use, (decimal?)rate), (c.Use, c.Rate));
    }
    [Theory] [InlineData("TDS on Contract", "Duties & Taxes")] [InlineData("GST Consultancy Fees", "Indirect Expenses")] [InlineData("Rent", "Indirect Expenses")]
    public void Other_ledgers_are_left_alone(string name, string group) => Assert.Null(LedgerRules.Classify(name, [group], "", [.. Rules.AllRates], null));
}

/// <summary>Runs by itself. It measures the memory of the whole process, so a test beside it would change the answer.</summary>
[CollectionDefinition("Alone", DisableParallelization = true)] public sealed class Alone;

[Collection("Alone")]
public class LargeFileTests
{
    [Fact]
    public void A_large_file_is_read_as_a_stream()
    {
        var p = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".xml");
        try
        {
            BigTally.Write(p, 60000); // about 90 MB
            // Outside the period, so only the reader itself could hold memory.
            // The largest rise above any earlier reading: what other tests left behind can still be freed meanwhile, so a reading can also fall.
            GC.Collect(); GC.WaitForPendingFinalizers(); long low = GC.GetTotalMemory(true), rise = 0; var readings = 0;
            var r = TallyImporter.Read(p, new TaxPeriod(D(2026, 9, 1), FilerType.Monthly), new Dictionary<string, LedgerClass>(), Rules.AllRates, new Now(() => { var now = GC.GetTotalMemory(true); low = Math.Min(low, now); rise = Math.Max(rise, now - low); readings++; }));
            Assert.Empty(r.Lines); Assert.InRange(readings, 5, 1000); Assert.InRange(rise, 0, new FileInfo(p).Length / 5);
        }
        finally { File.Delete(p); }
    }
    private sealed class Now(Action a) : IProgress<int> { private int _n; public void Report(int v) { if (_n++ % 10 == 0) a(); } }
}

public class SheetTests
{
    private static List<Sheet> Csv(string s) => Cells.ReadWorkbook(new MemoryStream(Encoding.UTF8.GetBytes(s)), "x.csv");
    private static PurchaseImport Read(List<Sheet> s, Action<ColumnMapping>? f = null) { var m = PurchaseSheet.Suggest(s, null); f?.Invoke(m); return PurchaseSheet.Read(s, m, Rules.AllRates); }

    [Fact]
    public void Sample_excel()
    {
        using var f = File.OpenRead(Sample("purchases-2026-10.xlsx")); var s = Cells.ReadWorkbook(f, "a.xlsx"); var m = PurchaseSheet.Suggest(s, null);
        Assert.Equal((4, PurchaseField.Cgst, PurchaseField.Cgst, PurchaseField.InvoiceNo, PurchaseField.VoucherNo), (m.HeaderRow, m.Columns["CGST 9%"], m.Columns["CGST 2.5%"], m.Columns["Supplier Inv No"], m.Columns["Vch No."]));
        var r = PurchaseSheet.Read(s, m, Rules.AllRates);
        Assert.Equal(5, r.Lines.Count); Assert.True(r.Totals.Balanced); Assert.Empty(r.Warnings);
        Assert.Equal((-900m, -10000m), (r.Lines[^1].Cgst, r.Lines[^1].Taxable!.Value));
        Assert.Equal(D(2026, 10, 5), r.Lines[0].InvoiceDate); Assert.Equal([18, 18, 5, 18, 18], r.Lines.Select(l => (int)l.Rate!));
    }

    [Fact]
    public void Sample_csv()
    {
        using var f = File.OpenRead(Sample("quarterly-purchases-2026-q2.csv")); var r = Read(Cells.ReadWorkbook(f, "a.csv"));
        Assert.Equal(3, r.Lines.Count); Assert.Equal((1000m, 1000m, 4500m), (r.Lines.Sum(l => l.Cgst), r.Lines.Sum(l => l.Sgst), r.Lines.Sum(l => l.Igst))); Assert.Empty(r.Warnings);
    }

    [Fact] public void An_unnamed_tax_column_stops_the_import() => Assert.Contains("looks like tax", Assert.Throws<ImportException>(() => Read(Csv("Invoice No,GSTIN,Taxable Value,CGST,SGST,Output GST\nA1,,100,9,9,5\n"))).Message);
    [Fact]
    public void A_left_out_tax_column_shows_in_the_control_totals()
    {
        var r = Read(Csv("Invoice No,GSTIN,Taxable Value,CGST,SGST,Output GST\nA1,,100,9,9,5\n"), m => m.Columns["Output GST"] = PurchaseField.NotUsed);
        Assert.Contains(r.Totals.Rows, x => x.LeftOut == 5 && x.Name.Contains("Output GST"));
    }
    [Fact] public void Text_in_an_amount_stops_the_import() => Assert.Contains("Row 2, CGST", Assert.Throws<ImportException>(() => Read(Csv("Invoice No,Taxable Value,CGST,SGST\nA1,100,nine,9\n"))).Message);
    [Fact] public void A_wrong_total_row_is_reported() => Assert.Contains("own total", Assert.Single(Read(Csv("Invoice No,Party,CGST,SGST\nA1,S,9,9\nA2,S,9,9\n,Total,20,18\n")).Warnings));
    [Fact] public void A_total_in_the_column_of_the_number_is_no_purchase() { var r = Read(Csv("Invoice No,Party,CGST,SGST\nA1,S,9,9\nA2,S,9,9\nTotal,,18,18\n")); Assert.Equal(2, r.Lines.Count); Assert.True(r.Totals.Balanced); Assert.Empty(r.Warnings); }
    [Fact] public void A_row_with_tax_but_no_number_is_kept() => Assert.Equal(2, Read(Csv("Invoice No,Party,CGST,SGST\nA1,S,9,9\n,Some supplier,9,9\n")).Lines.Count);
    [Fact]
    public void Credit_notes_with_plus_amounts_are_questioned()
    {
        Assert.Contains("credit note", Assert.Single(Read(Csv("Invoice No,Voucher Type,Taxable Value,CGST,SGST\nA1,Purchase,100,9,9\nC1,Credit Note,50,4.5,4.5\n")).Warnings));
        Assert.Empty(Read(Csv("Invoice No,Voucher Type,Taxable Value,CGST,SGST\nC1,Credit Note,-50,-4.5,-4.5\n")).Warnings);
    }
    [Fact]
    public void A_saved_mapping_is_used_again_when_columns_move()
    {
        var one = Csv("Doc,Who,Input A,SGST\nA1,S,9,9\n"); var m = PurchaseSheet.Suggest(one, null); m.Columns["Input A"] = PurchaseField.Cgst; m.Columns["Doc"] = PurchaseField.InvoiceNo;
        var again = PurchaseSheet.Suggest(Csv("SGST,Input A,Who,Doc\n9,9,S,A1\n"), m);
        Assert.Equal((PurchaseField.Cgst, PurchaseField.InvoiceNo), (again.Columns["Input A"], again.Columns["Doc"]));
    }
    [Fact] public void Not_an_excel_file() => Assert.Contains("could not be opened", Assert.Throws<ImportException>(() => Cells.ReadWorkbook(new MemoryStream("hello world, not excel"u8.ToArray()), "a.xlsx")).Message);
}

public class PortalTests
{
    private static PortalImport Read(string name, PortalSource s) { using var f = File.OpenRead(Sample(name)); return PortalFiles.Read(f, name, s); }

    [Fact]
    public void Gstr2b_json()
    {
        var r = Read("gstr2b-2026-10.json", PortalSource.Gstr2b);
        Assert.Equal((SampleSet.Client, D(2026, 10, 1), D(2026, 11, 14)), (r.Gstin, r.Month!.Value, r.GeneratedOn!.Value));
        Assert.Equal(12, r.Docs.Count); Assert.True(r.Totals.Balanced); Assert.NotEmpty(r.Totals.Rows); Assert.Empty(r.Warnings);
        Assert.Equal(PortalBucket.Rejected, r.Docs.Single(d => d.DocNo == "ZZ/9").Bucket); Assert.Equal(DocKind.CreditNote, r.Docs.Single(d => d.DocNo == "CN/9").Kind);
        Assert.Equal(DocKind.BillOfEntry, r.Docs.Single(d => d.DocNo == "1234567").Kind); Assert.False(r.Docs.Single(d => d.DocNo == "MH-009").ItcAvailable);
    }

    [Fact]
    public void Excel_and_json_downloads_give_the_same_documents()
    {
        static IEnumerable<string> Of(PortalImport r) => r.Docs.Select(d => $"{d.Kind}|{d.Bucket}|{d.SupplierGstin}|{d.DocNo}|{d.DocDate:yyyyMMdd}|{d.Taxable:0.00}|{d.Igst:0.00}|{d.Cgst:0.00}|{d.Sgst:0.00}|{d.Value * (d.Kind == DocKind.BillOfEntry ? 0 : 1):0.00}").Order();
        var x = Read("gstr2b-2026-10.xlsx", PortalSource.Gstr2b);
        Assert.Equal(Of(Read("gstr2b-2026-10.json", PortalSource.Gstr2b)), Of(x));
        Assert.Equal((SampleSet.Client, D(2026, 10, 1)), (x.Gstin, x.Month!.Value));
    }

    [Fact] public void Ims_json() { var r = Read("ims-2026-10.json", PortalSource.Ims); Assert.Equal(12, r.Docs.Count); Assert.Equal(DocKind.CreditNote, r.Docs.Single(d => d.DocNo == "CN/9").Kind); Assert.Empty(r.Warnings); }
    [Fact] public void Wrong_file_type_is_refused() { Assert.Throws<ImportException>(() => Read("ims-2026-10.json", PortalSource.Gstr2b)); Assert.Throws<ImportException>(() => Read("expected.json", PortalSource.Ims)); }

    [Fact]
    public void Zip_of_parts()
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true)) z.CreateEntryFromFile(Sample("gstr2b-2026-10.json"), "part1.json");
        ms.Position = 0;
        Assert.Equal(12, PortalFiles.Read(ms, "a.zip", PortalSource.Gstr2b).Docs.Count);
    }

    [Fact]
    public void Unknown_parts_are_reported_not_hidden()
    {
        var json = File.ReadAllText(Sample("gstr2b-2026-10.json")).Replace("\"cdnr\": [", "\"newtable\": [");
        Assert.Contains(PortalFiles.Read(new MemoryStream(Encoding.UTF8.GetBytes(json)), "a.json", PortalSource.Gstr2b).Warnings, w => w.Contains("newtable"));
    }

    [Fact]
    public void A_sheet_with_unknown_headings_is_refused_only_when_it_holds_amounts()
    {
        using var f = File.OpenRead(Sample("gstr2b-2026-10.xlsx")); var good = Cells.ReadWorkbook(f, "a.xlsx");
        PortalImport With(params object?[][] rows) => PortalExcel.Read([.. good.Where(s => s.Name != "IMPG"), new Sheet("IMPG", [.. rows])], PortalSource.Gstr2b);
        object?[] heads = ["Slip", "Harbour", "Paper", "Day", "Worth", "Duty"]; // an import has no GSTIN to give it away
        Assert.Contains("IMPG", Assert.Throws<ImportException>(() => With(heads, ["1", "INMAA1", "7654321", "05/10/2026", 50000d, 9000d])).Message);
        Assert.Contains(With(heads).Totals.Notes, n => n.Contains("IMPG"));
    }

    [Fact]
    public void A_missing_document_breaks_the_control_total()
    {
        var json = File.ReadAllText(Sample("gstr2b-2026-10.json")); var i = json.IndexOf("\"docdata\"", StringComparison.Ordinal);
        json = json[..i] + json[i..].Replace("\"igst\": 9000", "\"igst\": 0");
        Assert.False(PortalFiles.Read(new MemoryStream(Encoding.UTF8.GetBytes(json)), "a.json", PortalSource.Gstr2b).Totals.Balanced);
    }
}

/// <summary>The whole sample set against the answers written by hand.</summary>
public class KnownAnswerTests
{
    private static readonly List<BookLine> Lines = Load();
    private static List<BookLine> Load() { var r = TallyImporter.Read(Sample("tally-2026-10.xml"), Oct, Trap, Rules.AllRates); var id = 0; foreach (var l in r.Lines) l.Id = ++id; return r.Lines; }
    private static List<MatchResult> Match(PortalSource s, string file) { using var f = File.OpenRead(Sample(file)); return Matcher.Run(BookDocs.Build(Lines), PortalFiles.Read(f, file, s).Docs, s, Oct.Start, Rules, new()); }

    [Theory] [InlineData("gstr2b-2026-10.json")] [InlineData("gstr2b-2026-10.xlsx")]
    public void Gstr2b(string file)
    {
        var r = Match(PortalSource.Gstr2b, file);
        foreach (var e in Expected.GetProperty("gstr2b").EnumerateArray())
        {
            var no = e.GetProperty("invoiceNo").GetString()!;
            var m = r.First(x => (x.Book?.DocNo ?? x.Portal!.DocNo) == no);
            Assert.True(e.GetProperty("result").GetString() == m.Category.ToString(), $"{no}: {m.Category}, {m.Reason}");
            Assert.Contains(e.GetProperty("mustSay").GetString()!, m.Reason);
        }
    }

    [Fact]
    public void Ims_suggestions()
    {
        var r = Match(PortalSource.Ims, "ims-2026-10.json").Where(x => x.Portal is not null).ToDictionary(x => x.Portal!.DocNo, x => ImsAdvisor.Suggest(x, Oct.Start, Rules, null).Action.ToString());
        foreach (var e in Expected.GetProperty("ims").EnumerateObject()) Assert.Equal((e.Name, e.Value.GetString()), (e.Name, r[e.Name]));
    }

    [Fact]
    public void Flags()
    {
        var m = Match(PortalSource.Gstr2b, "gstr2b-2026-10.json"); var t = TallyImporter.Read(Sample("tally-2026-10.xml"), Oct, Trap, Rules.AllRates);
        var all = Validator.Run(Lines, SampleSet.Client, Oct, Rules).Concat(Validator.FromTally(t.Notes)).Concat(Eligibility.FromMatch(m)).Concat(Eligibility.Run(Lines, [], m, new Dictionary<string, Decision>(), Oct, D(2026, 11, 20), D(2026, 12, 20), Rules)).ToLookup(f => f.Code, f => f.DocNo);
        foreach (var e in Expected.GetProperty("flags").EnumerateObject()) Assert.Equal((e.Name, string.Join(",", e.Value.EnumerateArray().Select(x => x.GetString()!).Order(StringComparer.Ordinal))), (e.Name, string.Join(",", all[e.Name].Order(StringComparer.Ordinal))));
        Assert.Equal(Expected.GetProperty("flags").EnumerateObject().Select(x => x.Name).Order(), all.Select(g => g.Key).Order());
    }

    [Fact]
    public void Files_in_the_repo_are_what_the_generator_makes()
    {
        var dir = Directory.CreateTempSubdirectory().FullName; SampleSet.WriteAll(dir);
        foreach (var f in Directory.GetFiles(dir).Where(f => !f.EndsWith(".xlsx"))) Assert.Equal(File.ReadAllText(Sample(Path.GetFileName(f))).ReplaceLineEndings(), File.ReadAllText(f).ReplaceLineEndings());
        Directory.Delete(dir, true);
    }
}
