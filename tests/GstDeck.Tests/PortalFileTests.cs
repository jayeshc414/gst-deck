using System.Text;
using System.Text.Json.Nodes;
using GstDeck.Core;
using GstDeck.Core.Sales;
using GstDeck.Data;
using GstDeck.Data.Services;
using Microsoft.EntityFrameworkCore;
using static GstDeck.Tests.T;

namespace GstDeck.Tests;

/// <summary>The GSTR-1 file for the GST portal. All amounts are worked out by hand.</summary>
public class PortalFileTests
{
    private static List<byte[]> Write(Gstr1Data d, long bytes = 5_000_000, int rows = 10_000) { var f = PortalGstr1.Write(d, bytes, rows); Assert.Equal(PortalGstr1.Expected(d), PortalGstr1.Read(f)); return f; }
    private static JsonNode Json(byte[] file) => JsonNode.Parse(file)!;
    private static void Same(string expected, JsonNode? actual) => Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), actual?.ToJsonString());

    /// <summary>The operator pays the tax, so the client charges none.</summary>
    private static SaleLine Operator(SaleLine l) { (l.Supply, l.EcomGstin, l.Cgst, l.Sgst) = (SupplyKind.OperatorPays, Sales.Operator, 0, 0); return l; }

    [Fact]
    public void Every_kind_of_sale_is_in_its_part_of_the_file()
    {
        var w = Sales.Work(Sales.Setup(),
            Sales.Line("A/1", Sales.Near, 1000), Sales.Line("A/1", Sales.Near, 400, 5, also: l => (l.Hsn, l.Item) = ("4802", "Paper (A4), 80 g/m²")), Sales.Line("A/2", Sales.Far, 2000, day: 6, also: l => l.ReverseCharge = true),
            Sales.Line("A/6", Sales.Zone, 3000, day: 7, also: l => l.Supply = SupplyKind.SezWithPayment), Sales.Note("C/1", Sales.Near, 100), Sales.Line("A/3", "", 200000, place: "27"), Sales.Line("A/4", "", 700), Sales.Line("A/8", "", 1000, 5, "27"),
            Sales.Line("E/1", "", 5000, place: "96", also: l => { l.Supply = SupplyKind.ExportWithoutPayment; (l.PortCode, l.ShippingBillNo, l.ShippingBillDate) = ("INBLR4", "1234567", D(2026, 10, 6)); }), Sales.Note("C/2", "", 200, place: "96", also: l => l.Supply = SupplyKind.ExportWithoutPayment),
            Sales.Line("A/5", "", 50, 0, also: l => { l.Kind = TaxKind.Exempt; (l.Hsn, l.Item) = ("0401", "Milk"); }), Sales.Line("R/1", Sales.Near, 5000, also: l => { l.Doc = SaleDoc.AdvanceReceived; l.Hsn = ""; }), Sales.Line("R/0", Sales.Far, -1000, also: l => { l.Doc = SaleDoc.AdvanceAdjusted; l.Hsn = ""; }),
            Operator(Sales.Line("A/7", "", 900, 5)), Sales.Line("A/9", "", 600, also: l => l.EcomGstin = Sales.Operator));
        var f = Json(Assert.Single(Write(Gstr1.Make(w, [new(1, "A/1", "A/9", 9, 1), new(5, "C/1", "C/2", 2, 0)]))));

        Assert.Equal(["gstin", "fp", "b2b", "b2cl", "cdnr", "cdnur", "exp", "b2cs", "at", "txpd", "nil", "hsn", "doc_issue", "supeco"], f.AsObject().Select(p => p.Key)); Assert.Equal((Sales.Client, "102026"), ((string)f["gstin"]!, (string)f["fp"]!));
        Same($$$"""
            [{"ctin":"{{{Sales.Far}}}","inv":[{"inum":"A/2","idt":"06-10-2026","val":2000,"pos":"27","rchrg":"Y","inv_typ":"R","itms":[{"num":1,"itm_det":{"rt":18,"txval":2000,"iamt":360,"csamt":0}}]}]},
             {"ctin":"{{{Sales.Near}}}","inv":[{"inum":"A/1","idt":"05-10-2026","val":1600,"pos":"29","rchrg":"N","inv_typ":"R","itms":[{"num":1,"itm_det":{"rt":5,"txval":400,"camt":10,"samt":10,"csamt":0}},{"num":2,"itm_det":{"rt":18,"txval":1000,"camt":90,"samt":90,"csamt":0}}]}]},
             {"ctin":"{{{Sales.Zone}}}","inv":[{"inum":"A/6","idt":"07-10-2026","val":3540,"pos":"33","rchrg":"N","inv_typ":"SEWP","itms":[{"num":1,"itm_det":{"rt":18,"txval":3000,"iamt":540,"csamt":0}}]}]}]
            """, f["b2b"]);
        Same("""[{"pos":"27","inv":[{"inum":"A/3","idt":"05-10-2026","val":236000,"itms":[{"num":1,"itm_det":{"rt":18,"txval":200000,"iamt":36000,"csamt":0}}]}]}]""", f["b2cl"]);
        Same($$$"""[{"ctin":"{{{Sales.Near}}}","nt":[{"ntty":"C","nt_num":"C/1","nt_dt":"20-10-2026","val":118,"pos":"29","rchrg":"N","inv_typ":"R","itms":[{"num":1,"itm_det":{"rt":18,"txval":100,"camt":9,"samt":9,"csamt":0}}]}]}]""", f["cdnr"]);
        Same("""[{"typ":"EXPWOP","ntty":"C","nt_num":"C/2","nt_dt":"20-10-2026","val":200,"itms":[{"num":1,"itm_det":{"rt":18,"txval":200,"iamt":0,"csamt":0}}]}]""", f["cdnur"]);
        Same("""[{"exp_typ":"WOPAY","inv":[{"inum":"E/1","idt":"05-10-2026","val":5000,"sbpcode":"INBLR4","sbnum":"1234567","sbdt":"06-10-2026","itms":[{"rt":18,"txval":5000,"iamt":0,"csamt":0}]}]}]""", f["exp"]);
        Same("""[{"rt":5,"txval":1000,"iamt":50,"csamt":0,"sply_ty":"INTER","typ":"OE","pos":"27"},{"rt":18,"txval":1300,"camt":117,"samt":117,"csamt":0,"sply_ty":"INTRA","typ":"OE","pos":"29"}]""", f["b2cs"]);
        Same("""[{"pos":"29","sply_ty":"INTRA","itms":[{"rt":18,"ad_amt":5000,"camt":450,"samt":450,"csamt":0}]}]""", f["at"]); Same("""[{"pos":"27","sply_ty":"INTER","itms":[{"rt":18,"ad_amt":1000,"iamt":180,"csamt":0}]}]""", f["txpd"]);
        Same("""{"inv":[{"sply_ty":"INTRAB2C","expt_amt":50,"nil_amt":0,"ngsup_amt":0}]}""", f["nil"]);
        Same("""
            {"hsn_b2b":[{"num":1,"hsn_sc":"4802","desc":"Paper A4 , 80 g m","uqc":"NOS","qty":1,"rt":5,"txval":400,"iamt":0,"camt":10,"samt":10,"csamt":0},{"num":2,"hsn_sc":"7318","desc":"Bolts","uqc":"NOS","qty":2,"rt":18,"txval":5900,"iamt":900,"camt":81,"samt":81,"csamt":0}],
             "hsn_b2c":[{"num":1,"hsn_sc":"0401","desc":"Milk","uqc":"NOS","qty":1,"rt":0,"txval":50,"iamt":0,"camt":0,"samt":0,"csamt":0},{"num":2,"hsn_sc":"7318","desc":"Bolts","uqc":"NOS","qty":1,"rt":5,"txval":1000,"iamt":50,"camt":0,"samt":0,"csamt":0},
                        {"num":3,"hsn_sc":"7318","desc":"Bolts","uqc":"NOS","qty":3,"rt":18,"txval":206100,"iamt":36000,"camt":117,"samt":117,"csamt":0}]}
            """, f["hsn"]);
        Same("""{"doc_det":[{"doc_num":1,"docs":[{"num":1,"from":"A/1","to":"A/9","totnum":9,"cancel":1,"net_issue":8}]},{"doc_num":5,"docs":[{"num":1,"from":"C/1","to":"C/2","totnum":2,"cancel":0,"net_issue":2}]}]}""", f["doc_issue"]);
        Same($$$"""{"clttx":[{"etin":"{{{Sales.Operator}}}","suppval":600,"igst":0,"cgst":54,"sgst":54,"cess":0}],"paytx":[{"etin":"{{{Sales.Operator}}}","suppval":900,"igst":0,"cgst":0,"sgst":0,"cess":0}]}""", f["supeco"]);
    }

    [Fact]
    public void What_the_portal_has_from_e_invoices_is_not_sent_again()
    {
        var d = Sales.Make(Sales.Work(Sales.Setup(einvoices: true), Sales.Line("A/1", Sales.Near, 1000), Sales.Line("A/2", Sales.Near, 500), Sales.Note("C/1", Sales.Near, 100), Sales.Line("A/3", "", 300)));
        foreach (var x in d.Docs.Where(x => x.Number != "A/2")) x.OnPortal = true;
        var f = Json(Assert.Single(Write(d))); Assert.Equal(["A/2"], f["b2b"]![0]!["inv"]!.AsArray().Select(i => (string)i!["inum"]!)); Assert.Null(f["cdnr"]);
        Assert.Equal((1700m, 2), (f["hsn"]!["hsn_b2b"]!.AsArray().Sum(h => (decimal)h!["txval"]!) + f["hsn"]!["hsn_b2c"]!.AsArray().Sum(h => (decimal)h!["txval"]!), f["hsn"]!.AsObject().Count)); // the lists by code always have everything
    }

    [Fact]
    public void Large_returns_are_split_and_nothing_is_lost_or_doubled()
    {
        var rows = Enumerable.Range(1, 300).Select(i => Sales.Line($"A/{i}", i % 3 == 0 ? Sales.Far : Sales.Near, 100 + i)).Append(Sales.Line("B/1", "", 50)).ToArray(); var d = Gstr1.Make(Sales.Work(Sales.Setup(), rows), [new(1, "A/1", "A/300", 300, 0)]);
        var some = Write(d, rows: 100); Assert.Equal(4, some.Count); Assert.All(some, f => Assert.Equal((Sales.Client, "102026"), ((string)Json(f)["gstin"]!, (string)Json(f)["fp"]!)));
        Assert.Equal(300, some.SelectMany(f => Json(f)["b2b"]?.AsArray().SelectMany(g => g!["inv"]!.AsArray()) ?? []).Select(i => (string)i!["inum"]!).Distinct().Count()); Assert.Equal([3], some.Select((f, i) => (f, i)).Where(x => Json(x.f)["hsn"] is not null).Select(x => x.i));
        var small = Write(d, bytes: 6000); Assert.True(small.Count > 5); Assert.All(small, f => Assert.True(f.Length <= 6000, f.Length.ToString()));
    }

    [Fact]
    public void A_monthly_file_has_only_sales_to_registered_buyers_and_an_old_month_one_list_of_codes()
    {
        var iff = Json(Assert.Single(Write(Sales.Make(Sales.Work(Sales.Setup(iff: true), Sales.Line("A/1", Sales.Near, 1000), Sales.Note("C/1", Sales.Near, 100), Sales.Line("A/2", "", 300)))))); Assert.Equal(["gstin", "fp", "b2b", "cdnr"], iff.AsObject().Select(p => p.Key));
        var old = Json(Assert.Single(Write(Sales.Make(Sales.Work(Sales.Setup(start: D(2025, 4, 1), end: D(2025, 4, 30)), Sales.Line("A/1", Sales.Near, 1000), Sales.Line("A/2", "", 300)))))); Assert.Equal(["data"], old["hsn"]!.AsObject().Select(p => p.Key)); Assert.Equal(1300, (decimal)old["hsn"]!["data"]![0]!["txval"]!);
    }

    [Fact]
    public void A_part_that_the_check_does_not_know_is_never_taken_as_right() => Assert.Contains(PortalGstr1.Read([Encoding.UTF8.GetBytes("""{"gstin":"x","fp":"102026","b2ba":[]}""")]), p => p.Name == "unknown part b2ba");

    [Fact]
    public async Task Only_the_approved_return_is_in_the_file()
    {
        using var app = new TestApp(); await app.UsersAsync(); var desk = new SalesDesk(app, await app.OpenAsync()); var (s, files, oct) = (desk.Service, app.Get<ReturnFiles>(), D(2026, 10, 1));
        Task<ReturnFile> Make() => files.CreateAsync(desk.Work, ReturnType.Gstr1, oct, app.Staff);
        await desk.SheetAsync(SalesDesk.Row("A/1", "05-10-2026", Sales.Near, 1000), SalesDesk.Row("A/2", "06-10-2026", "", 300)); var id = await desk.IdAsync(); await s.SetNoBooksAsync(id, "Books are written later", app.Staff);
        Assert.Contains("not approved yet", await SalesDesk.RefusedAsync(Make)); await s.SubmitAsync(id, app.Staff); Assert.Contains("not approved yet", await SalesDesk.RefusedAsync(Make)); await s.ApproveAsync(id, "", app.Reviewer);
        var f = await Make(); Assert.Equal(($"Sample_Client_ZZ00_GSTR1_102026_{Sales.Client}.json", "application/json"), (f.Name, f.ContentType));
        Assert.Equal([("12", 1000m), ("12 consumers", 300m), ("13", 2m), ("4A", 1000m), ("7", 300m)], PortalGstr1.Read([f.Bytes]).Select(p => (p.Name, p.Sum.Taxable)));
        Assert.Contains(await app.Get<WorkService>().AuditAsync(null, desk.Work, "", 500), a => a.Action == "Return file made" && a.Details.EndsWith(f.Name));
        await s.SendBackAsync(id, "One more invoice came", app.Reviewer); Assert.Contains("not approved yet", await SalesDesk.RefusedAsync(Make));
    }

    [Fact]
    public async Task When_there_is_nothing_to_send_the_app_says_what_to_do()
    {
        using var app = new TestApp(); await app.UsersAsync(); var w = await app.OpenAsync(month: 7, filer: FilerType.Quarterly); var (s, files) = (app.Get<SalesService>(), app.Get<ReturnFiles>()); var aug = D(2026, 8, 1);
        var iff = await s.StartIffAsync(w, aug, app.Staff); await s.SetNoSalesAsync(iff, "Closed in August", app.Staff); await s.SubmitAsync(iff, app.Staff); await s.ApproveAsync(iff, "", app.Reviewer);
        Assert.Contains("leave it out", await SalesDesk.RefusedAsync(() => files.CreateAsync(w, ReturnType.Iff, aug, app.Staff)));
        await s.SendBackAsync(iff, "Not used", app.Reviewer); await s.DropIffAsync(iff, app.Staff); var id = (await s.ReturnsAsync(w)).Single().Id; await s.SetNoSalesAsync(id, "Closed all quarter", app.Staff); await s.SubmitAsync(id, app.Staff); await s.ApproveAsync(id, "", app.Reviewer);
        Assert.Contains("Nil GSTR-1", await SalesDesk.RefusedAsync(() => files.CreateAsync(w, ReturnType.Gstr1, D(2026, 9, 1), app.Staff)));
    }
}
