using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using GstDeck.Core;
using GstDeck.Core.Sales;
using GstDeck.Data;
using GstDeck.Data.Services;
using GstDeck.Samples;
using Microsoft.EntityFrameworkCore;
using static GstDeck.Tests.T;

namespace GstDeck.Tests;

/// <summary>The entries for TallyPrime. They are read back with the app's own Tally reader, which was tested on its own.</summary>
public class TallyFileTests
{
    private static readonly string New = SampleSet.MadeUp("27", 611), Twin = SampleSet.MadeUp("29", 612), Plain = SampleSet.MadeUp("29", 613);

    /// <summary>A company with accounts for 5% and 18%. Its names differ from the usual ones.</summary>
    private static string Masters(Action<TallyWriter>? more = null, bool open = false)
    {
        var w = new StringWriter(); var t = new TallyWriter(w); t.Start("Sample & Sons"); t.StandardGroups();
        foreach (var (n, p) in new[] { ("Sales", "Sales"), ("GST Invoice", "Sales"), ("Sales Return", "Credit Note"), ("Debit Note", "Debit Note"), ("Journal", "Journal") }) t.Type(n, p);
        t.Unit("Nos", "NOS-NUMBERS"); t.Unit("Kg", "KGS-KILOGRAMS"); t.Item("Bolts", "Nos", "7318", 18); t.Item("Rice", "Kg", "1006", 5); t.Item("Milk", "Kg", "0401", null, "Exempt");
        foreach (var l in new[] { "Interstate Sales 18%", "Local Sales 18%", "Local Sales 5%", "Exempt Sales", "Export Sales 18%" }) t.Ledger(l, "Sales Accounts");
        foreach (var l in new[] { "Output CGST 9%", "Output SGST 9%", "Output CGST 2.5%", "Output SGST 2.5%", "Output IGST 18%", "Input CGST 9%" }) t.Ledger(l, "Duties & Taxes");
        t.Ledger("Round Off", "Indirect Expenses"); t.Ledger("Counter Sales", "Sundry Debtors"); t.Ledger("Cash", "Cash-in-Hand"); t.Ledger("Near Buyer", "Sundry Debtors", Sales.Near); t.Ledger("New & Co", "Sundry Creditors"); t.Ledger("No Number Stores", "Sundry Debtors");
        more?.Invoke(t); if (!open) t.End();
        return w.ToString();
    }
    private static TallyBooks Books(string masters) => TallyBooks.Read(Temp(masters), new Dictionary<string, Core.Imports.Tally.LedgerClass>(), Rules.AllRates);
    private static string? Code(string unit) => Unit.Find(unit, Rules.Units(D(2026, 10, 1)));
    private static TallyPlan Plan(IEnumerable<SaleLine> lines, string? masters = null, Dictionary<string, string>? chosen = null)
    {
        var (b, l) = (Books(masters ?? Masters()), lines.ToList());
        return new(l, b, chosen ?? new TallyPlan(l, b, new Dictionary<string, string>(), Sales.Client, Code).Needs.ToDictionary(n => n.Key, n => n.Suggested), Sales.Client, Code);
    }
    private static string Text(byte[] file) => Encoding.Unicode.GetString(file, 2, file.Length - 2);
    /// <summary>What TallyPrime would export after both files are imported.</summary>
    private static string After(string openMasters, TallyPlan p)
    {
        static string Messages(byte[]? f) => f is null ? "" : string.Concat(XDocument.Parse(Text(f)).Descendants("TALLYMESSAGE").Select(m => m.ToString()));
        return openMasters + Messages(p.Buyers()) + Messages(p.Entries()) + " </REQUESTDATA></IMPORTDATA></BODY></ENVELOPE>";
    }
    private static List<SalesDoc> ReadBack(string export) => SalesDoc.Of(Core.Sales.TallySales.Read(Temp(export), new SalesScope(D(2026, 10, 1)), Sales.Client, new Dictionary<string, Core.Imports.Tally.LedgerClass>(), new(), Rules.AllRates).Lines);

    private static SaleLine[] Everything() =>
    [
        Sales.Line("A/1", Sales.Near, 1000, also: l => l.Item = "Bolts"), Sales.Line("A/1", Sales.Near, 400, 5, also: l => { l.Item = "Rice"; l.Hsn = "1006"; l.Unit = "KGS"; l.Quantity = 20; }), // one invoice with two rates and two items
        Sales.Line("A/2", New, 2000, also: l => l.BuyerName = "New & Co"), // a new buyer, whose name a supplier has already
        Sales.Line("A/3", "", 300, also: l => l.Value = 354), Sales.Line("A/4", Plain, 50, 0, also: l => { l.Kind = TaxKind.Exempt; l.Hsn = "0401"; l.BuyerName = "no number stores"; }),
        Sales.Line("A/5", Twin, 99.99m, also: l => { l.BuyerName = "Twin\nTraders"; l.Value = 118; l.Cgst = l.Sgst = 9; }), // 99.99 + 9 + 9 = 117.99, rounded up by 0.01
        Sales.Line("A/6", "", 700, place: "27"),
        Sales.Note("C/1", Sales.Near, 100, also: l => { l.Item = "Bolts"; l.OriginalNo = "A/1"; l.OriginalDate = D(2026, 10, 5); }), Sales.Line("D/1", Sales.Near, 10, also: l => l.Doc = SaleDoc.DebitNote),
    ];

    [Fact]
    public void The_entries_say_the_same_as_the_approved_sales()
    {
        var lines = Everything(); var p = Plan(lines); Assert.True(p.Ready); Assert.Empty(p.ByHand); Assert.Equal(8, p.Docs.Count);
        var back = ReadBack(After(Masters(open: true), p)); var was = SalesDoc.Of(lines);
        Assert.Equal(8, back.Count);
        foreach (var (a, b) in was.OrderBy(d => d.First.Number).Zip(back.OrderBy(d => d.First.Number)))
        {
            Assert.Equal((a.First.Doc, a.First.Number, a.First.Date, a.First.BuyerGstin, a.First.PlaceOfSupply, a.Value), (b.First.Doc, b.First.Number, b.First.Date, b.First.BuyerGstin, b.First.PlaceOfSupply, b.Value));
            Assert.Equal((a.First.OriginalNo, a.First.OriginalDate), (b.First.OriginalNo, b.First.OriginalDate));
            Assert.Equal(a.Lines.OrderBy(l => l.Rate).Select(l => (l.Kind, l.Rate, l.Hsn, SaleSum.Of(l))), b.Lines.OrderBy(l => l.Rate).Select(l => (l.Kind, l.Rate, l.Hsn, SaleSum.Of(l))));
        }
        // Quantities come back where TallyPrime has the item.
        Assert.Equal([("Bolts", "NOS", 1m), ("Rice", "KGS", 20m)], back.Single(d => d.First.Number == "A/1").Lines.OrderBy(l => l.Item).Select(l => (l.Item, Code(l.Unit)!, l.Quantity)));
        Assert.Equal(("Bolts", -1m), (back.Single(d => d.First.Number == "C/1").First.Item, back.Single(d => d.First.Number == "C/1").First.Quantity));
    }

    [Fact]
    public void Each_buyer_gets_the_right_account()
    {
        var p = Plan(Everything()); var v = XDocument.Parse(Text(p.Entries())).Descendants("VOUCHER").ToDictionary(x => x.Element("VOUCHERNUMBER")!.Value);
        string Party(string no) => v[no].Element("PARTYLEDGERNAME")!.Value;
        Assert.Equal(("Near Buyer", $"New & Co {New}", "Counter Sales", "No Number Stores", "Twin Traders"), (Party("A/1"), Party("A/2"), Party("A/3"), Party("A/4"), Party("A/5"))); // by GSTIN, new, consumers, by name, new
        Assert.Equal([new TallyBuyer($"New & Co {New}", "New & Co", New), new TallyBuyer("Twin Traders", "Twin Traders", Twin)], p.NewBuyers);
        Assert.Contains(p.Notes, n => n.StartsWith("These buyers have no GSTIN in TallyPrime: No Number Stores."));
        var made = XDocument.Parse(Text(p.Buyers()!)).Descendants("LEDGER").ToList(); Assert.Equal(["Sundry Debtors"], made.Select(l => l.Element("PARENT")!.Value).Distinct()); Assert.Equal(("27", New), (States.Parse(made[0].Element("LEDSTATENAME")!.Value), made[0].Element("PARTYGSTIN")!.Value));
        Assert.Null(Plan([Sales.Line("A/1", Sales.Near, 1000)]).Buyers()); // nobody new, so there is no such file
    }

    [Fact]
    public void A_credit_note_turns_the_signs_and_names_its_invoice()
    {
        var p = Plan(Everything()); var v = XDocument.Parse(Text(p.Entries())).Descendants("VOUCHER").Single(x => x.Element("VOUCHERNUMBER")!.Value == "C/1");
        Assert.Equal(("Sales Return", "A/1", "20261005", "Item Invoice"), (v.Element("VOUCHERTYPENAME")!.Value, v.Element("REFERENCE")!.Value, v.Element("REFERENCEDATE")!.Value, v.Element("VCHENTRYMODE")!.Value));
        Assert.Equal([("Near Buyer", "118.00", "No"), ("Output CGST 9%", "-9.00", "Yes"), ("Output SGST 9%", "-9.00", "Yes")], v.Elements("LEDGERENTRIES.LIST").Select(e => (e.Element("LEDGERNAME")!.Value, e.Element("AMOUNT")!.Value, e.Element("ISDEEMEDPOSITIVE")!.Value)));
        var stock = v.Element("ALLINVENTORYENTRIES.LIST")!; Assert.Equal(("Bolts", "-100.00", "100/Nos", " 1 Nos"), (stock.Element("STOCKITEMNAME")!.Value, stock.Element("AMOUNT")!.Value, stock.Element("RATE")!.Value, stock.Element("BILLEDQTY")!.Value));
    }

    [Fact]
    public void Names_are_suggested_only_when_they_are_clear()
    {
        var p = new TallyPlan(Everything(), Books(Masters()), new Dictionary<string, string>(), Sales.Client, Code); Assert.False(p.Ready);
        Assert.Equal(new Dictionary<string, string>
        {
            ["type|Invoice"] = "Sales", ["type|CreditNote"] = "Sales Return", ["type|DebitNote"] = "Debit Note",
            ["sales|18|home"] = "Local Sales 18%", ["sales|5|home"] = "Local Sales 5%", ["sales|18|other states"] = "Interstate Sales 18%", ["sales|Exempt"] = "Exempt Sales",
            ["tax|Cgst|18"] = "Output CGST 9%", ["tax|Sgst|18"] = "Output SGST 9%", ["tax|Cgst|5"] = "Output CGST 2.5%", ["tax|Sgst|5"] = "Output SGST 2.5%", ["tax|Igst|18"] = "Output IGST 18%", ["round"] = "Round Off", ["consumers"] = "Counter Sales",
        }, p.Needs.ToDictionary(n => n.Key, n => n.Suggested));
        // 12% has no account of its own, and nothing else is suggested for it. A name that TallyPrime no longer has does not count as chosen.
        var other = new TallyPlan([Sales.Line("A/1", Sales.Near, 100, 12)], Books(Masters()), new Dictionary<string, string> { ["type|Invoice"] = "Old Invoice" }, Sales.Client, Code);
        Assert.Equal([("type|Invoice", "", "Sales"), ("sales|12|home", "", ""), ("tax|Cgst|12", "", ""), ("tax|Sgst|12", "", "")], other.Needs.Select(n => (n.Key, n.Chosen, n.Suggested)));
        Assert.Throws<InvalidOperationException>(other.Entries);
        // Two accounts that fit equally well: a person has to choose.
        Assert.Equal("", new TallyPlan([Sales.Line("A/1", Sales.Near, 100)], Books(Masters(t => t.Ledger("Sales 18% within the state", "Sales Accounts"))), new Dictionary<string, string>(), Sales.Client, Code).Needs.Single(n => n.Key == "sales|18|home").Suggested);
        // One account for all rates is fine.
        var w = new StringWriter(); var one = new TallyWriter(w); one.Start("S"); one.StandardGroups(); one.Ledger("Sales", "Sales Accounts"); one.Ledger("Output CGST", "Duties & Taxes"); one.Ledger("Output SGST", "Duties & Taxes"); one.End();
        Assert.Equal([("type|Invoice", "Sales"), ("sales|12|home", "Sales"), ("tax|Cgst|12", "Output CGST"), ("tax|Sgst|12", "Output SGST")], new TallyPlan([Sales.Line("A/1", Sales.Near, 100, 12)], Books(w.ToString()), new Dictionary<string, string>(), Sales.Client, Code).Needs.Select(n => (n.Key, n.Suggested)));
    }

    [Fact]
    public void Sales_with_special_details_are_listed_for_a_person()
    {
        var p = Plan([
            Sales.Line("A/1", Sales.Near, 1000), Sales.Line("E/1", "", 500, place: "96", also: l => l.Supply = SupplyKind.ExportWithoutPayment), Sales.Line("E/2", Sales.Zone, 600, also: l => l.Supply = SupplyKind.SezWithPayment),
            Sales.Line("E/3", Sales.Near, 700, also: l => l.Supply = SupplyKind.DeemedExport), Sales.Line("E/4", "", 80, also: l => l.EcomGstin = Sales.Operator), Sales.Line("E/5", Sales.Near, 90, also: l => l.ReverseCharge = true), Sales.Line("E/6", Sales.Near, 100, also: l => l.Doc = SaleDoc.AdvanceReceived)]);
        Assert.Equal(["A/1"], p.Docs.Select(d => d.First.Number)); Assert.Equal(6, p.ByHand.Count); Assert.Equal(500m + 600 + 700 + 80 + 90 + 100, p.ByHand.Sum(b => b.Sum.Taxable)); Assert.All(p.ByHand, b => Assert.NotEmpty(b.Why));
        Assert.Contains(p.ByHand, b => b.Document == "Invoice E/1, Cash sale" && b.Why.Contains("shipping bill"));
    }

    [Fact]
    public void The_notes_say_what_the_import_does_not_do()
    {
        var auto = Masters().Replace("<VOUCHERTYPE NAME=\"Sales\"><PARENT>Sales</PARENT>", "<VOUCHERTYPE NAME=\"Sales\"><PARENT>Sales</PARENT><NUMBERINGMETHOD>Automatic</NUMBERINGMETHOD>"); Assert.Contains("NUMBERINGMETHOD", auto);
        var p = Plan([Sales.Line("A/1", Sales.Near, 1000, also: l => { l.Irn = "abc"; l.Item = "Nails"; l.Value = 1200; }), Sales.Line("", "", 90), Sales.Line("A/2", Sales.Near, 10, also: l => { l.Item = "Bolts"; l.Quantity = 5; l.Unit = "KGS"; })], auto);
        Assert.Collection(p.Notes, n => Assert.StartsWith("TallyPrime numbers the entries of \"Sales\" by itself", n), n => Assert.StartsWith("1 entry has no number", n), n => Assert.StartsWith("1 entry has an e-invoice already. Do not send it", n),
            n => Assert.StartsWith("2 entries are written without stock items", n), n => Assert.StartsWith("1 invoice has a total that is not value plus tax", n));
        Assert.Empty(Plan([Sales.Line("A/1", Sales.Near, 1000, also: l => l.Item = "Bolts")]).Notes);
    }

    [Fact]
    public void The_same_sale_always_has_the_same_identifier()
    {
        string[] Ids(TallyPlan p) => [.. XDocument.Parse(Text(p.Entries())).Descendants("VOUCHER").Select(v => v.Attribute("REMOTEID")!.Value)];
        var (one, two) = (Ids(Plan(Everything())), Ids(Plan(Everything().Reverse()))); Assert.Equal(8, one.Distinct().Count()); Assert.Equal(one.Order(), two.Order());
        var other = new TallyPlan(Everything(), Books(Masters()), Plan(Everything()).Needs.ToDictionary(n => n.Key, n => n.Chosen), Sales.Near, Code); Assert.Empty(Ids(other).Intersect(one)); // another client
    }

    [Fact]
    public async Task From_the_approval_to_the_import_and_back()
    {
        var (app, desk) = await StartAsync(); using var _ = app; var oct = D(2026, 10, 1); var s = desk.Service; var files = app.Get<ReturnFiles>(); var tally = app.Get<TallyEntryService>();
        // Excel has four sales. TallyPrime has one of them.
        await desk.SheetAsync(SalesDesk.Row("A/1", "05-10-2026", Sales.Near, 1000), SalesDesk.Row("A/2", "06-10-2026", Sales.Far, 2000), SalesDesk.Row("A/3", "07-10-2026", Twin, 500), SalesDesk.Row("A/4", "08-10-2026", "", 300));
        await desk.TallyAsync([oct], true, t => SalesDesk.Sale(t, "A/1", D(2026, 10, 5), "Near Buyer", 1000));
        var id = await desk.IdAsync(); Assert.Null(await tally.WorkAsync(id)); // before the review there is nothing to show
        await desk.ConfirmAllAsync(id); await desk.ApproveAsync(id);

        Task<ReturnFile> Make() => files.CreateAsync(desk.Work, ReturnType.Gstr1, oct, app.Staff);
        var work = (await tally.WorkAsync(id))!; Assert.Equal(["A/2", "A/3", "A/4"], work.Plan!.Docs.Select(d => d.First.Number)); Assert.Equal("tally.xml", work.Source!.OriginalName);
        Assert.Contains("First choose the accounts in TallyPrime", await SalesDesk.RefusedAsync(Make));
        var names = work.Plan.Needs.ToDictionary(n => n.Key, n => n.Suggested); Assert.Equal(("Sales", "Cash", "Output IGST 18%"), (names["sales|18|home"], names["consumers"], names["tax|Igst|18"]));
        Assert.Contains("has no \"Cash Box\"", await SalesDesk.RefusedAsync(() => tally.SaveNamesAsync(id, new Dictionary<string, string>(names) { ["consumers"] = "Cash Box" }, app.Staff)));
        await Assert.ThrowsAsync<UserException>(() => tally.SaveNamesAsync(id, names, app.Reviewer)); // a reviewer does not change the work
        await tally.SaveNamesAsync(id, names, app.Staff); Assert.Contains("Nothing was changed", await SalesDesk.RefusedAsync(() => tally.SaveNamesAsync(id, names, app.Staff)));
        Assert.Contains("Buyers without a GSTIN: Cash", Assert.Single(await app.Get<WorkService>().AuditAsync(null, desk.Work, "accounts chosen", 5)).Details);

        var zip = await Make(); Assert.EndsWith(".zip", zip.Name); using var z = new ZipArchive(new MemoryStream(zip.Bytes));
        Assert.Equal([$"Sample_Traders_Tally_1_New_Buyers_102026_{Sales.Client}.xml", $"Sample_Traders_Tally_2_Sales_102026_{Sales.Client}.xml"], z.Entries.Select(e => e.Name.Replace(e.Name[..e.Name.IndexOf("_Tally")], "Sample_Traders")));
        string Messages(ZipArchiveEntry e) { using var x = e.Open(); return string.Concat(XDocument.Load(x).Descendants("TALLYMESSAGE").Select(m => m.ToString())); }
        var made = string.Concat(z.Entries.Select(Messages));

        // The next export has the new entries too. Now the app finds nothing missing.
        await s.SendBackAsync(id, "Compare again", app.Reviewer); var w = new StringWriter(); var t = new TallyWriter(w);
        t.Start("Sample Company"); t.StandardGroups(); t.Type("Sales", "Sales"); t.Unit("Nos", "NOS-NUMBERS"); t.Item("Bolts", "Nos", "7318", 18); t.Ledger("Sales", "Sales Accounts"); foreach (var l in new[] { "Output CGST 9%", "Output SGST 9%", "Output IGST 18%" }) t.Ledger(l, "Duties & Taxes");
        t.Ledger("Near Buyer", "Sundry Debtors", Sales.Near); t.Ledger("Far Buyer", "Sundry Debtors", Sales.Far); t.Ledger("Cash", "Cash-in-Hand"); SalesDesk.Sale(t, "A/1", D(2026, 10, 5), "Near Buyer", 1000); w.Write(made); t.End();
        await s.ImportTallyAsync(await desk.StoreAsync(FileKind.BooksTally, "after.xml", w.ToString()), true, new([oct]), app.Staff);
        var v = await s.ViewAsync(id); Assert.All(v.Books, b => Assert.Equal(CompareKind.Same, b.Kind)); Assert.Equal(4, v.Books.Count); Assert.Equal(new SaleSum(), v.Compared.Single().Difference);
        await desk.ApproveAsync(id); Assert.Null((await tally.WorkAsync(id))!.Plan); Assert.Contains("has every sale of this return already", await SalesDesk.RefusedAsync(Make));
    }

    private static Task<(TestApp App, SalesDesk Desk)> StartAsync() => StartAsync(new TestApp());
    private static async Task<(TestApp App, SalesDesk Desk)> StartAsync(TestApp app)
    {
        await app.UsersAsync(); var w = await app.OpenAsync();
        await using (var db = await app.Get<IDbContextFactory<AppDb>>().CreateDbContextAsync()) { (await db.Clients.SingleAsync()).FilingRoute = FilingRoute.TallyPrime; await db.SaveChangesAsync(); }
        return (app, new(app, w));
    }
}
