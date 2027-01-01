using GstDeck.Core;
using GstDeck.Core.Imports;
using GstDeck.Core.Sales;
using GstDeck.Samples;
using GstDeck.Web;
using static GstDeck.Tests.T;

namespace GstDeck.Tests;

/// <summary>Makes sales rows by hand. The client is in Karnataka (29).</summary>
public static class Sales
{
    public static readonly string Client = SampleSet.Client, Near = SampleSet.MadeUp("29", 601), Far = SampleSet.MadeUp("27", 602), Zone = SampleSet.MadeUp("33", 603), Operator = SampleSet.MadeUp("29", 604);
    private static int row;

    public static SalesSetup Setup(bool iff = false, bool large = false, bool einvoices = false, DateOnly? start = null, DateOnly? end = null) => new(Client, start ?? D(2026, 10, 1), end ?? D(2026, 10, 31), Rules) { Iff = iff, LargeTurnover = large, MakesEInvoices = einvoices };

    /// <summary>An invoice with the right tax for its place of supply. Goods with HSN 7318 in numbers.</summary>
    public static SaleLine Line(string no, string gstin, decimal value, decimal? rate = 18, string place = "", int day = 5, Action<SaleLine>? also = null)
    {
        var l = new SaleLine { SourceRow = ++row, Number = no, BuyerGstin = gstin, BuyerName = gstin.Length > 0 ? "Buyer " + gstin[^4..] : "Cash sale", Date = D(2026, 10, day), PlaceOfSupply = place.Length > 0 ? place : gstin.Length > 0 ? gstin[..2] : "29", Taxable = value, Rate = rate, Hsn = "7318", Item = "Bolts", Unit = "NOS", Quantity = 1, Kind = TaxKind.Taxable };
        also?.Invoke(l);
        if (rate is { } r && !l.TaxFree && !l.NoTaxKind && !l.ReverseCharge && l.Tax == 0) { if (SalesWork.Inter(l, "29")) l.Igst = value * r / 100; else l.Cgst = l.Sgst = value * r / 200; }
        l.SourceKey = l.NewKey();
        return l;
    }
    public static SaleLine Note(string no, string gstin, decimal value, decimal rate = 18, string place = "", Action<SaleLine>? also = null) => Line(no, gstin, -value, rate, place, 20, l => { l.Doc = SaleDoc.CreditNote; l.Quantity = -1; also?.Invoke(l); });

    public static SalesWork Work(SalesSetup s, params SaleLine[] lines) => SalesWork.Build(lines, s, new(), []);
    public static Gstr1Data Make(SalesWork w) => Gstr1.Make(w, []);
    public static List<SalesFinding> Check(SalesWork w) => SalesChecks.Run(new() { Work = w, Today = D(2026, 11, 5) });
}

public class Gstr1TableTests
{
    private static SalesTable Of(SaleLine l, decimal? value = null, DateOnly? month = null) => Gstr1.TableOf(l, value ?? l.Taxable + l.Tax, month is { } m ? Sales.Setup(start: m, end: m.AddMonths(1).AddDays(-1)) : Sales.Setup());

    [Fact]
    public void Every_kind_of_sale_goes_in_its_table()
    {
        Assert.Equal(SalesTable.T4A, Of(Sales.Line("1", Sales.Near, 1000))); Assert.Equal(SalesTable.T4A, Of(Sales.Line("1", Sales.Far, 1000)));
        Assert.Equal(SalesTable.T4B, Of(Sales.Line("1", Sales.Near, 1000, also: l => l.ReverseCharge = true)));
        Assert.Equal(SalesTable.T6B, Of(Sales.Line("1", Sales.Zone, 1000, also: l => l.Supply = SupplyKind.SezWithPayment))); Assert.Equal(SalesTable.T6C, Of(Sales.Line("1", Sales.Far, 1000, also: l => l.Supply = SupplyKind.DeemedExport)));
        Assert.Equal(SalesTable.T6A, Of(Sales.Line("1", "", 1000, place: "96", also: l => l.Supply = SupplyKind.ExportWithoutPayment)));
        Assert.Equal(SalesTable.T7, Of(Sales.Line("1", "", 500000))); // within the state, however large
        Assert.Equal(SalesTable.T8, Of(Sales.Line("1", Sales.Near, 1000, 0, also: l => l.Kind = TaxKind.Exempt))); Assert.Equal(SalesTable.T14, Of(Sales.Line("1", "", 1000, also: l => l.Supply = SupplyKind.OperatorPays)));
        Assert.Equal(SalesTable.T6A, Of(Sales.Line("1", "", 1000, 0, "96", also: l => { l.Supply = SupplyKind.ExportWithoutPayment; l.Kind = TaxKind.Exempt; }))); // zero-rated, not exempt
        Assert.Equal(SalesTable.T9Reg, Of(Sales.Note("1", Sales.Near, 1000))); Assert.Equal(SalesTable.T9Unreg, Of(Sales.Note("1", "", 1000, place: "96", also: l => l.Supply = SupplyKind.ExportWithPayment))); Assert.Equal(SalesTable.T7, Of(Sales.Note("1", "", 500000)));
        Assert.Equal(SalesTable.T11A, Of(Sales.Line("1", Sales.Near, 1000, also: l => l.Doc = SaleDoc.AdvanceReceived)));
    }

    [Fact]
    public void Large_consumer_sales_to_other_states_follow_the_limit_of_the_month()
    {
        var l = Sales.Line("1", "", 100000, place: "27");
        Assert.Equal(SalesTable.T7, Of(l, 100000)); Assert.Equal(SalesTable.T5, Of(l, 100000.01m)); Assert.Equal(SalesTable.T7, Of(l, 200000, D(2024, 7, 1))); Assert.Equal(SalesTable.T5, Of(l, 200000, D(2024, 8, 1)));
        var n = Sales.Note("1", "", 1000, place: "27"); Assert.Equal(SalesTable.T7, Of(n)); n.OriginalLarge = true; Assert.Equal(SalesTable.T9Unreg, Of(n));
        Assert.Contains("above 1,00,000.00", Gstr1.Why(l, 200000, Sales.Setup())); Assert.Contains("not above", Gstr1.Why(l, 5000, Sales.Setup()));
    }

    [Fact]
    public void A_whole_return()
    {
        var w = Sales.Work(Sales.Setup(),
            Sales.Line("A/1", Sales.Near, 1000), Sales.Line("A/1", Sales.Near, 400, 5, also: l => l.Hsn = "4802"), Sales.Line("A/1", Sales.Near, 100, 0, also: l => { l.Kind = TaxKind.Exempt; l.Hsn = "0401"; }), // one invoice: 18%, 5% and exempt
            Sales.Line("A/2", Sales.Far, 2000), Sales.Line("A/3", "", 200000, place: "27"), Sales.Line("A/4", "", 3000, place: "27"), Sales.Note("C/1", "", 500, place: "27"), Sales.Line("A/5", "", 700), Sales.Note("C/2", Sales.Near, 100),
            Sales.Line("A/6", "", 50, 0, also: l => { l.Kind = TaxKind.NilRated; l.Hsn = "1001"; }), Sales.Line("R/1", Sales.Near, 5000, also: l => { l.Doc = SaleDoc.AdvanceReceived; l.Hsn = ""; }), Sales.Line("R/0", Sales.Near, -1000, also: l => { l.Doc = SaleDoc.AdvanceAdjusted; l.Hsn = ""; }),
            Sales.Line("A/7", "", 900, 5, also: l => { l.Supply = SupplyKind.OperatorPays; l.EcomGstin = Sales.Operator; l.Cgst = l.Sgst = 0.0001m; }), Sales.Line("A/8", "", 600, also: l => l.EcomGstin = Sales.Operator));
        var d = Sales.Make(w);
        Assert.Equal([(SalesTable.T4A, 2, 3400m), (SalesTable.T5, 1, 200000m), (SalesTable.T7, 2, 3800m), (SalesTable.T8, 2, 150m), (SalesTable.T9Reg, 1, -100m), (SalesTable.T11A, 1, 5000m), (SalesTable.T11B, 1, -1000m), (SalesTable.T14, 1, 900m)], d.Totals.Select(t => (t.Table, t.Count, t.Sum.Taxable)));
        var a1 = d.Docs.Single(x => x.Number == "A/1"); Assert.Equal((1000m + 180 + 400 + 20 + 100, 2), (a1.Value, a1.Rates.Count)); Assert.Equal([(5m, 400m, 10m), (18m, 1000m, 90m)], a1.Rates.Select(r => (r.Rate, r.Sum.Taxable, r.Sum.Cgst)));
        var note = d.Docs.Single(x => x.Number == "C/2"); Assert.Equal((118m, 100m, 9m), (note.Value, note.Rates.Single().Sum.Taxable, note.Rates.Single().Sum.Cgst)); // plus, as on the portal
        Assert.Equal([("27", 18m, 2500m, 450m), ("29", 18m, 1300m, 234m)], d.Consumers.Select(r => (r.Place, r.Rate, r.Sum.Taxable, r.Sum.Tax))); // the small note is set off
        Assert.Equal([new FreeRow(false, true, 0, 100, 0), new FreeRow(false, false, 50, 0, 0)], d.Free);
        Assert.Equal((5000m, 1000m), (d.AdvancesReceived.Single().Sum.Taxable, d.AdvancesAdjusted.Single().Sum.Taxable));
        Assert.Equal([("0401", 100m), ("4802", 400m), ("7318", 2900m)], d.HsnRegistered.Select(h => (h.Hsn, h.Sum.Taxable))); // 1,000 + 2,000 - 100
        Assert.Equal([("1001", 50m), ("7318", 203800m)], d.HsnConsumers.Select(h => (h.Hsn, h.Sum.Taxable))); Assert.Equal(4 - 1 + 0, d.HsnConsumers.Last().Quantity);
        Assert.Equal([(Sales.Operator, false, 600m), (Sales.Operator, true, 900m)], d.Operators.Select(o => (o.Gstin, o.PaysTax, o.Sum.Taxable)));
        Assert.Equal(d.Totals.Sum(t => t.Sum.Taxable), d.Parts.Sum(p => p.Sum.Taxable)); Assert.Equal(d.Total.Taxable + 900, d.Totals.Sum(t => t.Sum.Taxable));
        // Table 12 has all sales but advances and those that the operator pays for.
        Assert.Equal(3400 + 200000 + 3800 + 150 - 100, d.HsnRegistered.Concat(d.HsnConsumers).Sum(h => h.Sum.Taxable));
    }

    [Fact]
    public void Under_reverse_charge_the_return_shows_the_tax_but_the_client_does_not_owe_it()
    {
        var d = Sales.Make(Sales.Work(Sales.Setup(), Sales.Line("1", Sales.Far, 1000, 5, also: l => l.ReverseCharge = true), Sales.Line("2", Sales.Far, 1000)));
        Assert.Equal((50m, 180m), (d.Docs[1].Rates.Single().Sum.Igst, d.Docs[0].Rates.Single().Sum.Igst)); Assert.Equal((230m, 180m, 0m), (d.Total.Igst, d.ToPay.Igst, d.ToPay.Taxable)); Assert.Equal(230, d.HsnRegistered.Sum(h => h.Sum.Igst));
    }

    [Fact]
    public void Before_May_2025_the_code_list_was_in_one_part() => Assert.False(Sales.Make(Sales.Work(Sales.Setup(start: D(2025, 4, 1), end: D(2025, 4, 30)))).HsnTwoParts);

    [Fact]
    public void Monthly_file_of_a_quarterly_filer_and_the_return_of_its_quarter()
    {
        SaleLine[] Rows(bool reported) => [Sales.Line("1", Sales.Near, 1000, also: l => l.Reported = reported), Sales.Line("1", Sales.Near, 100, 0, also: l => { l.Kind = TaxKind.Exempt; l.Hsn = "0401"; l.Reported = reported; }), Sales.Line("2", "", 700), Sales.Line("3", "", 200000, place: "27")];
        var w = Sales.Work(Sales.Setup(iff: true), Rows(false)); var iff = Sales.Make(w);
        Assert.Equal([(SalesTable.T4A, 1000m)], iff.Totals.Select(t => (t.Table, t.Sum.Taxable))); Assert.Empty(iff.HsnRegistered); Assert.Empty(iff.Issued); Assert.Equal(["2", "3"], w.Later.Select(d => d.First.Number));
        var q = Sales.Make(Sales.Work(Sales.Setup(end: D(2026, 12, 31)), Rows(true)));
        // The exempt item of the reported invoice, and everything else that the monthly file cannot hold.
        Assert.Equal([(SalesTable.T5, 200000m), (SalesTable.T7, 700m), (SalesTable.T8, 100m)], q.Totals.Select(t => (t.Table, t.Sum.Taxable)));
        Assert.Equal([("0401", 100m), ("7318", 1000m)], q.HsnRegistered.Select(h => (h.Hsn, h.Sum.Taxable))); Assert.Equal(D(2026, 12, 1), q.Month);
    }

    [Fact]
    public void A_consumer_note_follows_its_invoice_when_that_is_known()
    {
        var w = Sales.Work(Sales.Setup(), Sales.Line("1", "", 200000, place: "27"), Sales.Note("C/1", "", 500, place: "27", also: l => l.OriginalNo = "1"), Sales.Line("2", "", 200, place: "27"), Sales.Note("C/2", "", 50, place: "27", also: l => l.OriginalNo = "2"), Sales.Note("C/3", "", 60, place: "27"));
        Assert.Equal([true, false, null], w.Docs.Where(d => d.First.IsNote).Select(d => d.First.OriginalLarge)); Assert.Equal("NOTE_ORIGINAL|" + w.Docs[^1].First.SourceKey, Sales.Check(w).Single(f => f.Code == "NOTE_ORIGINAL").Key);
    }
}

public class SalesFixTests
{
    private static SalesWork Build(SaleLine[] rows, params SalesFix[] fixes) => SalesWork.Build(rows, Sales.Setup(), new(), fixes);

    [Fact]
    public void A_correction_goes_by_what_the_file_says_and_can_be_taken_back()
    {
        // The file has no place of supply. The app takes it from the GSTIN, and a person corrects it.
        SaleLine[] Rows(string gstin) => [Sales.Line("1", gstin, 1000, also: l => { l.PlaceOfSupply = ""; l.Cgst = l.Sgst = 90; })];
        var now = Build(Rows(Sales.Far)); Assert.Equal(("27", true), (now.Docs[0].First.PlaceOfSupply, now.Docs[0].First.PlaceWorkedOut)); Assert.Contains(Sales.Check(now), f => f.Code == "TAX_TYPE");
        var fix = SalesFixes.Make(Rows(Sales.Far), [.. now.Lines], SalesFixField.PlaceOfSupply, "29").Single(); Assert.Equal(("", "29"), (fix.From, fix.To));
        var after = Build(Rows(Sales.Far), fix); Assert.Equal(("29", false), (after.Docs[0].First.PlaceOfSupply, after.Docs[0].First.PlaceWorkedOut)); Assert.DoesNotContain(Sales.Check(after), f => f.Code == "TAX_TYPE");
        // The next file gives a place itself, so the correction is not used, and a person is told.
        var changed = Rows(Sales.Far); changed[0].PlaceOfSupply = "33"; var loose = Build(changed, fix); Assert.Equal("33", loose.Docs[0].First.PlaceOfSupply); Assert.Contains(Sales.Check(loose), f => f.Code == "FIX_LOOSE");
    }

    [Fact]
    public void Only_the_wrong_rate_of_an_invoice_is_corrected()
    {
        SaleLine[] Rows() => [Sales.Line("1", Sales.Near, 1000), Sales.Line("1", Sales.Near, 1000, null, also: l => l.Cgst = l.Sgst = 24)];
        var now = Build(Rows()); var f = Sales.Check(now).Single(f => f.Code == "RATE_UNKNOWN"); Assert.Contains("4.8%", f.Reason);
        var fix = SalesFixes.Make(Rows(), [.. now.Lines], SalesFixField.Rate, "5", f.Subject).Single(); Assert.Equal(("", "5"), (fix.From, fix.To));
        Assert.Equal([18m, 5m], Build(Rows(), fix).Lines.Select(l => l.Rate!.Value)); Assert.Contains(Sales.Check(Build(Rows(), fix)), x => x.Code == "TAX_MISMATCH"); // 48 instead of 50
    }

    [Fact]
    public void Leaving_out_holds_only_while_the_amounts_stay_the_same()
    {
        SaleLine[] Rows(decimal v) => [Sales.Line("1", Sales.Near, v), Sales.Line("2", Sales.Near, 10)];
        var fix = SalesFixes.Make([Rows(1000)[0]], [Rows(1000)[0]], SalesFixField.LeaveOut, "Yes").Single();
        var w = Build(Rows(1000), fix); Assert.Equal("1", w.LeftOut.Single().First.Number); Assert.Equal("2", w.Docs.Single().First.Number);
        var back = Build(Rows(1001), fix); Assert.Empty(back.LeftOut); Assert.Contains(Sales.Check(back), f => f.Code == "FIX_LOOSE" && f.Reason.Contains("back in the return"));
    }

    [Fact]
    public void Why_there_is_no_tax_is_said_only_for_rows_without_tax()
    {
        SaleLine[] Rows() => [Sales.Line("1", Sales.Near, 1000, also: l => l.Kind = TaxKind.NotGiven), Sales.Line("1", Sales.Near, 50, 0, also: l => { l.Kind = TaxKind.NotGiven; l.Item = "Milk"; })];
        var fix = SalesFixes.Make(Rows(), [.. Build(Rows()).Lines], SalesFixField.Kind, "Exempt").Single(); var w = Build(Rows(), fix);
        Assert.Equal([TaxKind.Taxable, TaxKind.Exempt], w.Lines.Select(l => l.Kind)); Assert.Equal([(SalesTable.T4A, 1180m), (SalesTable.T8, 50m)], Sales.Make(w).Totals.Select(t => (t.Table, t.Sum.Total)));
        // A sale that the file calls exempt, but with tax, can be made taxable.
        SaleLine[] Odd() => [Sales.Line("1", Sales.Near, 1000, also: l => { l.Kind = TaxKind.Exempt; l.Cgst = l.Sgst = 90; })];
        Assert.Equal((SalesTable.T4A, 180m), Sales.Make(Build(Odd(), SalesFixes.Make(Odd(), Odd(), SalesFixField.Kind, "Taxable").Single())).Totals.Select(t => (t.Table, t.Sum.Tax)).Single());
    }

    [Fact]
    public void The_type_of_tax_can_be_put_right()
    {
        SaleLine[] Rows() => [Sales.Line("1", Sales.Near, 1000, also: l => l.Igst = 180)];
        var w = Build(Rows(), new SalesFix(Rows()[0].SourceKey, SalesFixField.TaxType, "IGST", "CGST+SGST")); Assert.Equal((0m, 90m, 90m), (w.Docs[0].Sum.Igst, w.Docs[0].Sum.Cgst, w.Docs[0].Sum.Sgst));
        SaleLine[] Odd() => [Sales.Line("1", Sales.Near, 1000, also: l => { l.Cgst = 80; l.Sgst = 100; })];
        var fix = SalesFixes.Make(Odd(), Odd(), SalesFixField.TaxType, "CGST+SGST").Single(); Assert.Equal((90m, 90m), (Build(Odd(), fix).Docs[0].Sum.Cgst, Build(Odd(), fix).Docs[0].Sum.Sgst));
    }

    [Theory]
    [InlineData(SalesFixField.BuyerGstin, "29ABC", "15")] [InlineData(SalesFixField.Number, "A#1", "only letters")] [InlineData(SalesFixField.Number, "", "missing")] [InlineData(SalesFixField.Date, "31-02-2026", "day, month")] [InlineData(SalesFixField.Rate, "-5", "full GST rate")]
    [InlineData(SalesFixField.PlaceOfSupply, "Nowhere", "state")] [InlineData(SalesFixField.Kind, "NotGiven", "what it is")] [InlineData(SalesFixField.EcomGstin, "", "missing")] [InlineData(SalesFixField.LeaveOut, "No", "back")]
    public void Wrong_corrections_are_refused(SalesFixField f, string text, string says) => Assert.Contains(says, Assert.Throws<FormatException>(() => SalesFixes.Clean(f, text)).Message);
    [Theory]
    [InlineData(SalesFixField.Date, "5/10/2026", "05-10-2026")] [InlineData(SalesFixField.Rate, "18.0%", "18")] [InlineData(SalesFixField.PlaceOfSupply, "Maharashtra", "27")] [InlineData(SalesFixField.PortCode, " inblr4 ", "INBLR4")] [InlineData(SalesFixField.BuyerGstin, "", "")]
    public void Corrections_are_tidied(SalesFixField f, string text, string to) => Assert.Equal(to, SalesFixes.Clean(f, text));

    [Fact]
    public void Answers_are_used_for_all_rows_of_the_client()
    {
        var a = new SalesAnswers(); a.Units["Lot"] = "BOX"; a.Hsn["Bolts|73"] = "7318"; a.Kinds["Milk"] = TaxKind.Exempt; a.Places["Bangalore"] = "29";
        var w = SalesWork.Build([Sales.Line("1", Sales.Near, 100, also: l => { l.Unit = "Lot"; l.Hsn = "73"; }), Sales.Line("2", "", 50, 0, "Bangalore", also: l => { l.Item = "Milk"; l.Kind = TaxKind.NotGiven; l.Unit = "kgs."; l.Igst = l.Cgst = l.Sgst = 0; })], Sales.Setup(), a, []);
        var l = w.Lines.ToList(); Assert.Equal(("BOX", "7318"), (l[0].Unit, l[0].Hsn)); Assert.Equal((TaxKind.Exempt, "KGS", "29"), (l[1].Kind, l[1].Unit, l[1].PlaceOfSupply));
    }

    [Fact]
    public void A_file_with_only_the_rate_gets_its_tax_from_the_place_of_supply()
    {
        SaleLine Bare(string no, string gstin, decimal v, Action<SaleLine>? also = null) => Sales.Line(no, gstin, v, 18, also: l => { l.TaxFromRate = true; l.Kind = TaxKind.NotGiven; l.Igst = 0.01m; also?.Invoke(l); });
        var w = Sales.Work(Sales.Setup(), Bare("1", Sales.Near, 33.33m), Bare("2", Sales.Far, 33.33m), Bare("3", Sales.Zone, 100, l => { l.Supply = SupplyKind.SezWithoutPayment; l.Igst = 0; }), Bare("4", Sales.Near, 100, l => { l.ReverseCharge = true; l.Igst = 0; }));
        Assert.Equal([(0m, 3m, 3m), (6m, 0m, 0m), (0m, 0m, 0m), (0m, 0m, 0m)], w.Lines.Select(l => (l.Igst, l.Cgst, l.Sgst))); Assert.All(w.Lines, l => Assert.Equal(TaxKind.Taxable, l.Kind)); Assert.Empty(Sales.Check(w));
    }
}

public class SalesCheckTests
{
    [Fact]
    public void Every_problem_and_question_has_its_own_explanation()
    {
        var all = SalesCodes.AllStops.Concat(SalesCodes.AllQuestions).ToList(); var unknown = SalesGuide.For("something else"); Assert.Equal(all.Count, all.Distinct().Count());
        Assert.All(all, c => { var h = SalesGuide.For(c); Assert.False(h == unknown, $"{c} has no explanation."); Assert.EndsWith(".", h.Why); Assert.EndsWith(".", h.Do); });
        Assert.Equal(all.Count, all.Select(c => SalesGuide.For(c).Title).Distinct().Count());
    }

    [Fact]
    public void A_clean_month_has_no_findings() => Assert.Empty(Sales.Check(Sales.Work(Sales.Setup(), Sales.Line("A/1", Sales.Near, 1000), Sales.Line("A/2", Sales.Far, 500), Sales.Line("A/3", "", 300), Sales.Note("C/1", Sales.Near, 100),
        Sales.Line("A/4", Sales.Zone, 100, also: l => l.Supply = SupplyKind.SezWithoutPayment), Sales.Line("E/1", "", 100, place: "96", also: l => { l.Supply = SupplyKind.ExportWithoutPayment; (l.PortCode, l.ShippingBillNo, l.ShippingBillDate) = ("INBLR4", "1234567", D(2026, 10, 6)); }), Sales.Line("A/5", "", 200, 0, also: l => l.Kind = TaxKind.NilRated))));

    public static TheoryData<string, string> Problems() => new()
    {
        { "GSTIN_INVALID", "gstin" }, { "GSTIN_OWN", "own" }, { "GSTIN_NEEDED", "sez" }, { "GSTIN_NEEDED", "rcm" }, { "NUMBER_MISSING", "nonumber" }, { "NUMBER_BAD", "badnumber" }, { "NUMBER_BAD", "longnumber" }, { "DATE_MISSING", "nodate" }, { "DATE_AFTER", "after" }, { "TOO_LATE", "late" }, { "LATE_DOC", "early" },
        { "PLACE_MISSING", "noplace" }, { "PLACE_UNKNOWN", "oddplace" }, { "PLACE_ASSUMED", "assumed" }, { "TAX_TYPE", "igst" }, { "TAX_TYPE", "cgst" }, { "TAX_TYPE", "both" }, { "TAX_TYPE", "unequal" }, { "TAX_NOT_EXPECTED", "lut" }, { "TAX_NOT_EXPECTED", "exemptwithtax" }, { "RATE_UNKNOWN", "zerowithtax" }, { "TAX_MISSING", "notax" }, { "KIND_MISSING", "nokind" }, { "KIND_MISSING", "nokindnoname" }, { "KIND_MISSING", "zero" },
        { "RATE_UNKNOWN", "norate" }, { "RATE_NEEDED", "rcmrate" }, { "RATE_WRONG", "oddrate" }, { "RATE_OLD", "oldrate" }, { "TAX_MISMATCH", "mismatch" }, { "SIGN", "minus" }, { "SIGN_MIXED", "mixedsign" }, { "DOC_MIXED", "mixed" }, { "VALUE_MISMATCH", "value" }, { "ROW_TWICE", "twice" },
        { "HSN_MISSING", "nohsn" }, { "HSN_MISSING_SMALL", "nohsnsmall" }, { "HSN_INVALID", "badhsn" }, { "UNIT_UNKNOWN", "unit" }, { "UNIT_MISSING", "nounit" }, { "OPERATOR", "operator" }, { "OPERATOR", "badoperator" }, { "EXPORT_DETAILS", "export" }, { "NOTE_ORIGINAL", "note" }, { "GSTIN_KNOWN", "known" },
    };

    [Theory, MemberData(nameof(Problems))]
    public void Each_problem_is_found_alone(string code, string what)
    {
        SaleLine L(Action<SaleLine> also, string gstin = "near", decimal value = 1000, decimal? rate = 18, string place = "") => Sales.Line("A/1", gstin == "near" ? Sales.Near : gstin, value, rate, place, also: also);
        SaleLine[] rows = what switch
        {
            "gstin" => [L(l => { l.BuyerGstin = Sales.Near[..14] + (Sales.Near[14] == '1' ? '2' : '1'); })], "own" => [L(l => l.BuyerGstin = Sales.Client)], "sez" => [L(l => l.Supply = SupplyKind.SezWithPayment, "", place: "29")], "rcm" => [L(l => l.ReverseCharge = true, "")],
            "nonumber" => [L(l => l.Number = "")], "badnumber" => [L(l => l.Number = "A#1")], "longnumber" => [L(l => l.Number = "INVOICE/2026-27/1")], "nodate" => [L(l => l.Date = null)], "after" => [L(l => l.Date = D(2026, 11, 1))], "late" => [L(l => l.Date = D(2025, 3, 31))], "early" => [L(l => l.Date = D(2026, 9, 30))],
            "noplace" => [L(l => { l.PlaceOfSupply = ""; l.Igst = 180; }, "")], "oddplace" => [L(l => { l.PlaceOfSupply = "Bangalore"; l.Cgst = l.Sgst = 90; }, "")], "assumed" => [L(l => { l.PlaceOfSupply = ""; l.Kind = TaxKind.NilRated; l.Rate = 0; }, "", rate: 0)],
            "igst" => [L(l => l.Igst = 180)], "cgst" => [L(l => l.Cgst = l.Sgst = 90, Sales.Far)], "both" => [L(l => { l.Igst = 90; l.Cgst = l.Sgst = 45; })], "unequal" => [L(l => { l.Cgst = 100; l.Sgst = 80; })], "lut" => [L(l => { l.Supply = SupplyKind.SezWithoutPayment; l.Igst = 180; }, Sales.Zone)],
            "notax" => [L(l => { l.Cgst = 0.001m; l.Sgst = -0.001m; })], "nokind" => [L(l => l.Kind = TaxKind.NotGiven, rate: 0)], "nokindnoname" => [L(l => { l.Kind = TaxKind.NotGiven; l.Item = ""; }, rate: 0)], "zero" => [L(_ => { }, rate: 0)], "exemptwithtax" => [L(l => { l.Kind = TaxKind.Exempt; l.Cgst = l.Sgst = 90; })], "zerowithtax" => [L(l => l.Cgst = l.Sgst = 90, rate: 0)],
            "norate" => [L(l => l.Cgst = l.Sgst = 24, rate: null)], "rcmrate" => [L(l => l.ReverseCharge = true, rate: 0)], "oddrate" => [L(_ => { }, rate: 17)], "oldrate" => [L(_ => { }, rate: 12)], "mismatch" => [L(l => l.Cgst = l.Sgst = 100)],
            "minus" => [L(_ => { }, value: -1000)], "mixedsign" => [L(_ => { }), L(l => l.Item = "Discount", value: -100, rate: 5)], "mixed" => [L(_ => { }), L(l => { l.PlaceOfSupply = "27"; l.Cgst = l.Sgst = 90; l.Item = "Nuts"; })], "value" => [L(l => l.Value = 1200)], "twice" => [L(_ => { }), L(_ => { })],
            "nohsn" => [L(l => l.Hsn = "")], "nohsnsmall" => [L(l => l.Hsn = "", "")], "badhsn" => [L(l => l.Hsn = "731")], "unit" => [L(l => l.Unit = "lots")], "nounit" => [L(l => l.Unit = "")],
            "operator" => [L(l => l.Supply = SupplyKind.OperatorPays, "")], "badoperator" => [L(l => l.EcomGstin = "29ABC", "")], "export" => [L(l => { l.Supply = SupplyKind.ExportWithoutPayment; l.PortCode = "INBLR4"; }, "", place: "96")],
            "note" => [Sales.Note("C/1", "", 100, place: "27")], "known" => [L(l => l.BuyerName = "Ravi Tools"), Sales.Line("A/2", "", 100, also: l => l.BuyerName = "RAVI TOOLS")], _ => throw new ArgumentException(what),
        };
        // "No tax" was written with amounts that cancel out, so that the helper does not add the right tax.
        if (what == "notax") rows[0].Cgst = rows[0].Sgst = 0;
        var found = Sales.Check(Sales.Work(Sales.Setup(), rows));
        Assert.Equal(code, Assert.Single(found).Code);
        Assert.Contains(rows[0].SourceKey, what == "known" ? [rows[0].SourceKey] : found[0].Docs);
        if (SalesCodes.IsStop(code) && code is not ("SIGN_MIXED")) Assert.True(SalesCodes.Fixes(code).Length > 0 || SalesCodes.Answer(code) is not null, code + " cannot be put right");
    }

    [Fact]
    public void Large_firms_need_longer_codes() => Assert.Contains("at least 6", Sales.Check(Sales.Work(Sales.Setup(large: true), Sales.Line("1", Sales.Near, 100))).Single(f => f.Code == "HSN_INVALID").Reason);

    [Fact]
    public void One_question_for_many_rows_with_the_same_cause()
    {
        var rows = Enumerable.Range(1, 300).Select(i => Sales.Line($"A/{i}", Sales.Near, 100, also: l => l.Unit = "lots")).ToArray();
        var f = Sales.Check(Sales.Work(Sales.Setup(), rows)).Single(); Assert.Equal(("UNIT_UNKNOWN|lots", "lots", "300 documents", 30000m, 200), (f.Key, f.Subject, f.DocNo, f.Amount, f.Docs.Count)); Assert.Equal(SalesAnswerKind.Unit, SalesCodes.Answer(f.Code));
    }

    [Fact]
    public void The_same_number_twice_is_a_stop_only_when_it_is_listed()
    {
        Assert.Equal("NUMBER_TWICE", Sales.Check(Sales.Work(Sales.Setup(), Sales.Line("a/1", Sales.Near, 100), Sales.Line("A/1", Sales.Far, 100))).Single().Code);
        Assert.Equal("NUMBER_TWICE_SMALL", Sales.Check(Sales.Work(Sales.Setup(), Sales.Line("A/1", "", 100), Sales.Line("A/1", "", 100, day: 6))).Single().Code);
        Assert.Empty(Sales.Check(Sales.Work(Sales.Setup(), Sales.Line("A/1", Sales.Near, 100), Sales.Note("A/1", Sales.Near, 10)))); // an invoice and a note may share a number
    }

    [Fact]
    public void A_number_of_an_earlier_return_is_found()
    {
        var before = new[] { ((SaleDoc.Invoice, 2026, "A/1"), new ReportedDoc("GSTR-1 of Sep 2026", "k", D(2026, 9, 30), 118)), ((SaleDoc.Invoice, 2025, "A/7"), new("GSTR-1 of Jan 2026", "k", D(2026, 1, 5), 118)) }.ToLookup(x => x.Item1, x => x.Item2);
        SalesFinding Run(decimal v) => SalesChecks.Run(new() { Work = Sales.Work(Sales.Setup(), Sales.Line("a/1", Sales.Near, v), Sales.Line("A/7", Sales.Near, v)), Today = D(2026, 11, 5), Reported = before }).Single(f => f.Code != "NUMBER_GAP");
        Assert.Contains("Leave this one out.", Run(100).Reason); Assert.Contains("as an amendment", Run(200).Reason); Assert.Equal("ALREADY_REPORTED", Run(100).Code);
    }

    [Fact]
    public void Notes_of_the_reader_stay_with_their_document()
    {
        var l = Sales.Line("1", Sales.Near, 100); SalesNote[] notes = [new("SALE_IN_JOURNAL", "t", "d", "1", l.Date, "B", 118, l.SourceKey), new("SALE_IN_JOURNAL", "t", "d", "9", l.Date, "B", 118, "gone"), new("SALE_AND_PURCHASE", "t", "d", "8", l.Date, "B", 18)];
        var r = SalesChecks.Run(new() { Work = Sales.Work(Sales.Setup(), l), Today = D(2026, 11, 5), Notes = notes, UnclearAccounts = [("GST", 18)], Income = [new("Interest", "", 2, 500, null), new("Rent", "", 1, 5, TaxKind.Exempt)] });
        Assert.Equal(["LEDGER_HEAD", "INCOME", "SALE_AND_PURCHASE", "SALE_IN_JOURNAL"], r.Select(f => f.Code)); Assert.Equal("Interest", r[1].Subject);
    }
}

public class SeriesTests
{
    private static List<NumberSeries> Find(string[] used, string[]? cancelled = null, bool gaps = true) => Series.Find(used.Select(n => (SaleDoc.Invoice, n)), (cancelled ?? []).Select(n => (SaleDoc.Invoice, n)), gaps);

    [Fact]
    public void A_number_of_another_month_is_not_missing()
    {
        var r = SalesChecks.Issued(new() { Work = Sales.Work(Sales.Setup(), Sales.Line("A/1", Sales.Near, 1), Sales.Line("A/2", Sales.Near, 1, also: l => l.Date = D(2026, 9, 30)), Sales.Line("A/4", Sales.Near, 1), Sales.Line("A/5", Sales.Near, 1, also: l => l.Date = D(2026, 9, 30))), Today = D(2026, 11, 5) }).Single();
        Assert.Equal(new IssuedRow(1, "A/1", "A/4", 4, 1), r.Row); Assert.Equal(["A/3"], r.Missing);
    }

    [Fact]
    public void Numbers_become_series()
    {
        var r = Find(["INV/001/26-27", "INV/002/26-27", "INV/004/26-27", "B-9", "B-10", "B-11", "CASH"], ["INV/005/26-27"]);
        Assert.Equal([new IssuedRow(1, "B-9", "B-11", 3, 0), new IssuedRow(1, "CASH", "CASH", 1, 0), new IssuedRow(1, "INV/001/26-27", "INV/005/26-27", 5, 2)], r.Select(x => x.Row)); Assert.Equal(["INV/003/26-27"], r[2].Missing); Assert.Equal(3, r[2].Row.Net);
    }
    [Fact]
    public void The_counter_is_the_part_that_changes()
    {
        Assert.Equal(("26-27/0099", "26-27/0101", 3), Find(["26-27/0099", "26-27/0100", "26-27/0101"]).Select(x => (x.Row.From, x.Row.To, x.Row.Total)).Single());
        Assert.Equal([("2610-1", "2610-2"), ("2611-1", "2611-2")], Find(["2610-1", "2610-2", "2611-1", "2611-2"]).Select(x => (x.Row.From, x.Row.To)));
        Assert.Equal(2, Find(["A/1", "A/2", "A/500"]).Count); // a large jump is a new series
    }
    [Fact]
    public void Missing_numbers_are_not_called_cancelled_when_some_sales_have_no_number() { var r = Find(["1", "3"], gaps: false).Single(); Assert.Equal((3, 0, "2"), (r.Row.Total, r.Row.Cancelled, r.Missing.Single())); }

    [Fact]
    public void Only_documents_of_the_period_are_listed_by_kind()
    {
        SaleLine[] rows = [Sales.Line("1", Sales.Near, 100), Sales.Line("2", "", 100), Sales.Line("88", Sales.Near, 100, also: l => l.Date = D(2026, 9, 30)), Sales.Note("C1", Sales.Near, 10), Sales.Line("4", Sales.Near, 100)];
        var out_ = new SalesFix(rows[4].SourceKey, SalesFixField.LeaveOut, "100/18", "Yes");
        SalesCheckInput In(params string[] cancelled) => new() { Work = SalesWork.Build(rows, Sales.Setup(), new(), [out_]), Today = D(2026, 11, 5), Cancelled = cancelled.Select(n => (SaleDoc.Invoice, n)).ToList() };
        Assert.Equal([(1, "1", "4", 4, 1), (5, "C1", "C1", 1, 0)], SalesChecks.Issued(In()).Select(x => (x.Row.Nature, x.Row.From, x.Row.To, x.Row.Total, x.Row.Cancelled))); // 3 is missing; 4 was left out but given
        Assert.Equal(2, SalesChecks.Issued(In("4")).First().Row.Cancelled); Assert.Contains(SalesChecks.Run(In()), f => f.Code == "NUMBER_GAP" && f.Reason.Contains(": 3."));
    }
}

public class SalesCompareTests
{
    private static readonly SalesSetup S = Sales.Setup(einvoices: true);

    [Fact]
    public void Books_and_working_are_compared_by_document()
    {
        SaleLine[] mine = [Sales.Line("A/1", Sales.Near, 100), Sales.Line("A/2", Sales.Near, 200), Sales.Line("INV-003", Sales.Near, 300), Sales.Line("X", Sales.Far, 400), Sales.Line("A/5", Sales.Near, 500), Sales.Line("", "", 50), Sales.Line("A/9", Sales.Near, 900)];
        SaleLine[] books = [Sales.Line("a/1", Sales.Near, 100), Sales.Line("A/2", Sales.Near, 250), Sales.Line("INV/3", Sales.Near, 300), Sales.Line("Y", Sales.Far, 400), Sales.Line("A/6", Sales.Near, 600), Sales.Line("", "", 70)];
        var w = SalesWork.Build(mine, S, new(), [new(mine[6].SourceKey, SalesFixField.LeaveOut, "900/162", "Yes")]); var other = SalesDoc.Of(books); var rows = SalesCompare.Run(SalesCompare.All(w), other);
        Assert.Equal([(CompareKind.Same, "A/1"), (CompareKind.Differs, "A/2"), (CompareKind.Differs, "INV-003"), (CompareKind.Differs, "X"), (CompareKind.OnlyHere, "A/5"), (CompareKind.OnlyHere, "A/9"), (CompareKind.OnlyThere, "A/6")], rows.Select(r => (r.Kind, r.Any.First.Number)));
        Assert.Contains("Taxable value: 200.00 here, 250.00 there, difference -50.00.", rows[1].Reason); Assert.Contains("written as INV-003 here and as INV/3", rows[2].Reason); Assert.Contains("X here and Y there", rows[3].Reason);
        var why = SalesCompare.Variance(w, SalesCompare.All(w), other, rows);
        Assert.Equal([("In the return, but not in the books", 1, 500m), ("In the books, but not in the return", 1, -600m), ("In both, with other details or amounts", 3, -50m), ("Sales without a number", 0, -20m)], why.Select(x => (x.Name, x.Count, x.Difference.Taxable)));
        Assert.Equal(w.Docs.Aggregate(new SaleSum(), (a, d) => a + d.Sum) - other.Aggregate(new SaleSum(), (a, d) => a + d.Sum), why.Aggregate(new SaleSum(), (a, x) => a + x.Difference));
        var f = SalesCompare.WithBooks(w, SalesCompare.All(w), other, rows); Assert.Equal(["BOOKS_DIFFER", "BOOKS_DIFFER", "BOOKS_DIFFER", "BOOKS_MISSING", "BOOKS_ONLY", "BOOKS_TOTAL"], f.Select(x => x.Code)); Assert.Contains("50.00 here, 70.00 in the books", f[^1].Reason); // the one left out raises no question
    }

    [Fact]
    public void Typed_totals()
    {
        var mine = new SaleSum(1000, 0, 90, 90, 0); Assert.Empty(SalesCompare.WithTotals(mine, mine with { Taxable = 1000.5m }));
        Assert.Equal("CGST: 90.00 here, 80.00 in the books, difference 10.00.", SalesCompare.WithTotals(mine, mine with { Cgst = 80 }).Single().Reason);
    }

    private static readonly object?[] Heads = ["GSTIN/UIN of Recipient", "Receiver Name", "Invoice Number", "Invoice date", "Invoice Value", "Place Of Supply", "Reverse Charge", "Applicable % of Tax Rate", "Invoice Type", "E-Commerce GSTIN", "Rate", "Taxable Value", "Integrated Tax", "Central Tax", "State/UT Tax", "Cess Amount", "IRN", "IRN date", "E-invoice status", "GSTR-1 auto-population/ deletion upon cancellation date", "GSTR-1 auto-population/ deletion status", "Error in auto-population/ deletion"];
    private static object?[] Row(string no, string gstin, decimal v, string status = "Valid", string fate = "Auto-populated", string error = "") => [gstin, "Buyer", no, "05-10-2026", v * 1.18m, "29-Karnataka", "N", "", "Regular B2B", "", 18, v, 0, v * .09m, v * .09m, 0, new string('a', 64), "05-10-2026", status, "07-10-2026", fate, error];
    private static SalesImport Read(params object?[][] rows) => EInvoiceFile.Read([new("Read me", [["GSTIN", Sales.Client], ["Made-up list"]]), new("b2b, sez, de", [["Invoices"], Heads, .. rows]), new("cdnr", [["Notes"], Heads])], Sales.Client, D(2026, 10, 1), Rules.AllRates);

    [Fact]
    public void The_list_of_e_invoices_is_read_by_the_words_of_its_headings()
    {
        var r = Read(Row("1", Sales.Near, 100), Row("2", Sales.Near, 200, "Cancelled", "Deleted"), Row("3", Sales.Near, 300, fate: "Auto-population failed", error: "Return filed"), Row("4", Sales.Near, 400, "Cancelled", "Deletion failed"), Row("5", Sales.Near, 500, fate: ""));
        Assert.Equal([EInvoiceState.InReturn, EInvoiceState.Cancelled, EInvoiceState.Failed, EInvoiceState.CancelledButThere, EInvoiceState.Failed], r.Lines.Select(l => l.EInvoice)); Assert.Equal("Return filed", r.Lines[2].Voucher); Assert.Equal(["2", "4"], r.Cancelled.Select(c => c.Number)); Assert.True(r.Totals.Balanced); Assert.Empty(r.Warnings);
        Assert.Contains("belongs to", Assert.Throws<ImportException>(() => EInvoiceFile.Read([new("a", [["GSTIN", Sales.Far]])], Sales.Client, D(2026, 10, 1), Rules.AllRates)).Message);
        Assert.Contains("does not look like", Assert.Throws<ImportException>(() => EInvoiceFile.Read([new("a", [["x"]])], Sales.Client, D(2026, 10, 1), Rules.AllRates)).Message);
        Assert.Empty(Read().Lines); // a month without e-invoices
    }

    [Fact]
    public void E_invoices_are_not_put_in_the_file_twice()
    {
        SaleLine[] mine = [Sales.Line("1", Sales.Near, 100), Sales.Line("2", Sales.Near, 200), Sales.Line("3", Sales.Near, 300), Sales.Line("5", Sales.Near, 501.5m), Sales.Line("6", Sales.Near, 600), Sales.Line("7", "", 700), Sales.Line("8", Sales.Near, 800, 0, also: l => l.Kind = TaxKind.Exempt), Sales.Line("9", Sales.Near, 900)];
        var w = SalesWork.Build(mine, S, new(), [new(mine[7].SourceKey, SalesFixField.LeaveOut, "900/162", "Yes")]);
        var list = Read(Row("1", Sales.Near, 100), Row("2", Sales.Near, 200, "Cancelled", "Deleted"), Row("3", Sales.Near, 300, fate: "Auto-population failed"), Row("4", Sales.Near, 400), Row("5", Sales.Near, 500), Row("9", Sales.Near, 900), Row("10", Sales.Near, 1000, "Cancelled", "Deletion failed"));
        var rows = SalesCompare.Run(SalesCompare.All(w), SalesDoc.Of(list.Lines));
        Assert.Equal([mine[0].SourceKey], SalesCompare.OnPortal(rows).Except([mine[7].SourceKey])); // 3 failed, 5 differs, so both go in the file
        // 7 is a consumer sale and 8 is exempt, so they need no e-invoice.
        Assert.Equal([("EINV_CANCELLED", "2"), ("EINV_DIFFERS", "5"), ("EINV_LEFT_OUT", "9"), ("EINV_MISSING", "6"), ("EINV_NOT_REMOVED", "10"), ("EINV_ONLY", "4")], SalesCompare.WithEInvoices(w, rows).Select(f => (f.Code, f.DocNo)).Order());
    }
}
