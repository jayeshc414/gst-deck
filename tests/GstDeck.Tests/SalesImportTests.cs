using GstDeck.Core;
using GstDeck.Core.Imports;
using GstDeck.Core.Imports.Tally;
using GstDeck.Core.Sales;
using GstDeck.Samples;
using static GstDeck.Tests.T;

namespace GstDeck.Tests;

public class SalesSheetTests
{
    private static readonly string Buyer = SampleSet.MadeUp("29", 501), Far = SampleSet.MadeUp("27", 502);
    private static readonly SalesScope Month = new(D(2026, 10, 1));

    private static SalesImport Read(object?[] heads, params object?[][] rows) => Read(Month, null, heads, rows);
    private static SalesImport Read(SalesScope scope, Action<SalesMapping>? change, object?[] heads, params object?[][] rows)
    {
        List<Sheet> file = [new("Sales", [["Made-up register"], heads, .. rows])];
        var map = SalesSheet.Suggest(file, null); change?.Invoke(map);
        Assert.Equal(2, map.HeaderRow);
        return SalesSheet.Read(file, map, scope, Rules.AllRates);
    }
    private static readonly object?[] Usual = ["Invoice No", "Invoice Date", "Customer Name", "GSTIN", "Place of Supply", "Taxable Value", "CGST", "SGST", "IGST", "Invoice Value"];

    [Fact]
    public void Rows_of_one_invoice_become_one_document_with_two_rates()
    {
        var r = Read(Usual, ["A/1", "05-10-2026", "B One", Buyer, "Karnataka", 1000, 90, 90, null, 1705], ["A/1", "05-10-2026", "B One", Buyer, "29-Karnataka", 500, 12.5, 12.5, null, 1705], ["A/2", "06-10-2026", "B Two", Far, "27", 200, null, null, 36, 236]);
        var docs = SalesDoc.Of(r.Lines);
        Assert.Equal([(18m, 1000m), (5m, 500m)], docs[0].Lines.Select(l => (l.Rate!.Value, l.Taxable)));
        Assert.Equal((1705m, 236m), (docs[0].Value, docs[1].Value)); Assert.Equal(("29", "27"), (docs[0].First.PlaceOfSupply, docs[1].First.PlaceOfSupply));
        Assert.True(r.Totals.Balanced); Assert.Empty(r.Warnings);
    }

    [Fact]
    public void Row_totals_and_invoice_totals_are_told_apart()
    {
        var r = Read(Usual, ["A/1", "05-10-2026", "B", Buyer, "29", 1000, 90, 90, null, 1180], ["A/1", "05-10-2026", "B", Buyer, "29", 500, 12.5, 12.5, null, 525]);
        Assert.Equal(1705, Assert.Single(SalesDoc.Of(r.Lines)).Value);
    }

    [Fact]
    public void Columns_that_name_their_rate_split_the_row()
    {
        object?[] h = ["Bill No", "Date", "Party", "GSTIN", "Sales 18%", "Sales 5%", "Exempt Sales", "Output CGST 9%", "Output SGST 9%", "Output CGST 2.5%", "Output SGST 2.5%", "Total"];
        var r = Read(h, ["1", "05-10-2026", "B", Buyer, 1000, 200, 50, 90, 90, 5, 5, 1440]);
        Assert.Equal([(5m, 200m, 10m, TaxKind.NotGiven), (18m, 1000m, 180m, TaxKind.NotGiven), (0m, 50m, 0m, TaxKind.Exempt)], r.Lines.Select(l => (l.Rate!.Value, l.Taxable, l.Tax, l.Kind)));
        Assert.Equal(1440, SalesDoc.Of(r.Lines).Single().Value); Assert.True(r.Totals.Balanced);
    }

    [Fact]
    public void One_value_column_with_tax_columns_by_rate_is_split_from_the_tax()
    {
        object?[] h = ["Bill No", "Date", "GSTIN", "Taxable Value", "CGST 9%", "SGST 9%", "CGST 2.5%", "SGST 2.5%"];
        var r = Read(h, ["1", "05-10-2026", Buyer, 1500, 90, 90, 5, 5], ["2", "05-10-2026", Buyer, 1000, 90, 90, null, null]);
        // 200 at 5%, 1,000 at 18% and 300 without tax, which a person has to explain.
        Assert.Equal([(5m, 200m), (18m, 1000m), (0m, 300m)], r.Lines.Where(l => l.Number == "1").Select(l => (l.Rate!.Value, l.Taxable)));
        Assert.Equal((18m, 1000m), r.Lines.Where(l => l.Number == "2").Select(l => (l.Rate!.Value, l.Taxable)).Single()); Assert.True(r.Totals.Balanced);
    }

    [Fact]
    public void Credit_notes_reduce_sales_however_the_file_writes_them()
    {
        object?[] h = ["Document Type", .. Usual];
        var r = Read(h, ["Credit Note", "C/1", "05-10-2026", "B", Buyer, "29", 100, 9, 9, null, 118], ["CN", "C/2", "05-10-2026", "B", Buyer, "29", -100, -9, -9, null, -118], ["Invoice", "A/1", "05-10-2026", "B", Buyer, "29", 100, 9, 9, null, 118]);
        Assert.Equal([-118m, -118m, 118m], SalesDoc.Of(r.Lines).Select(d => d.Value)); Assert.True(r.Totals.Balanced);
        Assert.Contains(r.Totals.Notes, n => n.Contains("1 credit note rows had plus amounts"));
        var bare = Read(Usual, ["A/9", "05-10-2026", "B", Buyer, "29", -100, -9, -9, null, -118]);
        Assert.Equal(SaleDoc.CreditNote, bare.Lines.Single().Doc); Assert.Contains("no document type", bare.Warnings.Single());
    }

    [Fact]
    public void Other_months_and_total_rows_are_left_out_in_the_open()
    {
        object?[][] rows = [["A/1", "30-09-2026", "B", Buyer, "29", 700, 63, 63, null, 826], ["A/2", "01-10-2026", "B", Buyer, "29", 1000, 90, 90, null, 1180], ["A/3", "01-11-2026", "B", Buyer, "29", 50, 4.5, 4.5, null, 59], ["", "Total", "", "", "", 1750, 157.5, 157.5, null, 2065]];
        var r = Read(Usual, rows);
        Assert.Equal("A/2", r.Lines.Single().Number); Assert.True(r.Totals.Balanced);
        var value = r.Totals.Rows.First(); Assert.Equal((3500m, 1000m, 2500m), (value.Read, value.InRegister, value.LeftOut));
        Assert.Contains("1 row dated in Sep 2026", value.Why); Assert.Contains("1 row dated in Nov 2026", value.Why); Assert.Contains("1 total row", value.Why); Assert.Empty(r.Warnings);
        var late = Read(Month with { Earlier = true }, null, Usual, rows);
        Assert.Equal(["A/1", "A/2"], late.Lines.Select(l => l.Number)); Assert.Contains("dated before October 2026", late.Warnings.Single());
    }

    [Fact]
    public void A_wrong_total_in_the_file_is_reported() => Assert.Contains("own total", Read(Usual, ["A/2", "01-10-2026", "B", Buyer, "29", 1000, 90, 90, null, 1180], ["", "", "", "", "", 1100, 90, 90, null, 1280]).Warnings.Single());

    [Fact]
    public void A_total_in_the_column_of_the_number_is_no_sale()
    {
        var r = Read(Usual, ["A/2", "01-10-2026", "B", Buyer, "29", 1000, 90, 90, null, 1180], ["Total", "", "", "", "", 1000, 90, 90, null, 1180]);
        Assert.Equal("A/2", r.Lines.Single().Number); Assert.True(r.Totals.Balanced); Assert.Contains("1 total row", r.Totals.Rows.First().Why); Assert.Empty(r.Warnings);
    }

    [Fact]
    public void Months_in_a_file()
    {
        List<Sheet> f = [new("S", [Usual, ["1", "05-09-2026", "", "", "", 5], ["2", "06-10-2026", "", "", "", 5], ["3", "07-10-2026", "", "", "", 5], ["4", "", "", "", "", 5], ["5", "08-10-2026", "", "", "", 0], ["Grand Total", "", "", "", "", 20]])]; // the total stands in the column of the number
        Assert.Equal([(D(2026, 9, 1), 1), (D(2026, 10, 1), 2), (null, 1)], SalesSheet.Months(f, SalesSheet.Suggest(f, null)));
    }

    [Theory]
    [InlineData("Rate", 1250.0, "price of one piece")] [InlineData("Invoice Type", "Something odd", "supply types were not understood")] [InlineData("Document Type", "Something odd", "document types were not understood")] [InlineData("GST extra", 5.0, "looks like tax")]
    public void Unclear_columns_stop_the_import(string head, object cell, string says) =>
        Assert.Contains(says, Assert.Throws<ImportException>(() => Read([.. Usual, head], ["A/1", "05-10-2026", "B", Buyer, "29", 1000, 90, 90, null, 1180, cell])).Message);

    [Fact]
    public void A_sheet_without_tax_columns_gives_the_rate_only()
    {
        var r = Read(["Invoice Number", "Invoice date", "GSTIN/UIN of Recipient", "Place Of Supply", "Invoice Type", "Rate", "Taxable Value", "Invoice Value"], ["A/1", "05-Oct-2026", Far, "27-Maharashtra", "SEZ supplies without payment", 18, 1000, 1000], ["A/2", "05-Oct-2026", Buyer, "29-Karnataka", "Regular B2B", "18%", 1000, 1180]);
        Assert.Equal([(SupplyKind.SezWithoutPayment, true, 18m), (SupplyKind.Regular, true, 18m)], r.Lines.Select(l => (l.Supply, l.TaxFromRate, l.Rate!.Value))); Assert.Contains("no tax columns", r.Warnings.Single());
    }

    [Fact]
    public void Invoices_without_an_amount_are_cancelled_ones()
    {
        var r = Read(Usual, ["A/1", "05-10-2026", "B", Buyer, "29", 1000, 90, 90, null, 1180], ["A/2", "05-10-2026", "Cancelled", "", "", 0, 0, 0, 0, 0]);
        Assert.Equal("A/2", r.Cancelled.Single().Number); Assert.Single(r.Lines); Assert.Contains("counted as cancelled: A/2", r.Warnings.Single());
    }

    [Fact]
    public void Daily_totals_to_consumers_need_no_number()
    {
        var r = Read(["Date", "Particulars", "Place of Supply", "Taxable Value", "CGST", "SGST"], ["05-10-2026", "Counter sales", "Karnataka", 1000, 90, 90], ["06-10-2026", "Counter sales", "Karnataka", 1000, 90, 90]);
        Assert.Equal(2, SalesDoc.Of(r.Lines).Count); Assert.All(r.Lines, l => Assert.Equal("", l.Number));
    }

    [Theory]
    [InlineData("SEZ supplies with payment", false, SupplyKind.SezWithPayment)] [InlineData("SEWOP", true, SupplyKind.SezWithoutPayment)] [InlineData("SEZ", true, SupplyKind.SezWithPayment)] [InlineData("SEZ", false, SupplyKind.SezWithoutPayment)]
    [InlineData("Export under LUT", false, SupplyKind.ExportWithoutPayment)] [InlineData("EXPWP", false, SupplyKind.ExportWithPayment)] [InlineData("WOPAY", false, SupplyKind.ExportWithoutPayment)] [InlineData("Export", true, SupplyKind.ExportWithPayment)]
    [InlineData("Deemed Exp", true, SupplyKind.DeemedExport)] [InlineData("Regular B2B", true, SupplyKind.Regular)] [InlineData("Supply u/s 9(5)", false, SupplyKind.OperatorPays)] [InlineData("Unregistered", false, SupplyKind.Regular)]
    public void Supply_words(string text, bool charged, SupplyKind kind) => Assert.Equal(kind, SaleWords.Supply(text, charged)!.Value.Supply);

    [Theory]
    [InlineData("KGS-KILOGRAMS", "KGS")] [InlineData("Kgs.", "KGS")] [InlineData("Nos", "NOS")] [InlineData("numbers", "NOS")] [InlineData("Pc", "PCS")] [InlineData("KILOGRAMS", "KGS")] [InlineData("Sq.ft", "SQF")] [InlineData("lots", null)] [InlineData("", null)]
    public void Units(string text, string? code) => Assert.Equal(code, Unit.Find(text, Rules.Units(D(2026, 10, 1))));

    [Theory]
    [InlineData("8471", 4, null)] [InlineData("8471", 6, "at least 6")] [InlineData("84713010", 6, null)] [InlineData("99831", 4, null)] [InlineData("84713", 4, "has 5 digits")] [InlineData("847", 4, "has 3 digits")] [InlineData("", 4, "missing")]
    public void Hsn_codes(string code, int atLeast, string? says) { var p = Hsn.Problem(code, atLeast); if (says is null) Assert.Null(p); else Assert.Contains(says, p); }
}

public class TallySalesTests
{
    private static readonly string Client = SampleSet.Client, Buyer = SampleSet.MadeUp("29", 501), Far = SampleSet.MadeUp("27", 502), Zone = SampleSet.MadeUp("33", 503);
    private static readonly DateOnly Day = D(2026, 10, 5);

    private static SalesImport Small(Action<TallyWriter> vouchers, SalesAnswers? answers = null, Dictionary<string, LedgerClass>? saved = null)
    {
        var w = new StringWriter(); var t = new TallyWriter(w);
        t.Start("X"); t.StandardGroups(); t.Ledger("Cust", "Sundry Debtors", Buyer); t.Ledger("Far Cust", "Sundry Debtors", Far); t.Ledger("Walk-in", "Sundry Debtors"); t.Ledger("Cash", "Cash-in-Hand"); t.Ledger("Bank", "Bank Accounts"); t.Ledger("Supplier", "Sundry Creditors");
        t.Ledger("Sales", "Sales Accounts"); t.Ledger("Sales Exempt", "Sales Accounts"); t.SalesLedger("Consulting", "998311", 18); t.Ledger("Freight Outward", "Indirect Incomes"); t.Ledger("Interest Received", "Indirect Incomes"); t.Ledger("Discount Allowed", "Indirect Expenses");
        t.Ledger("Old Machine", "Fixed Assets"); t.Ledger("Goods", "Purchase Accounts"); t.Ledger("Round Off", "Indirect Expenses"); t.Ledger("GST on Advances", "Current Assets");
        foreach (var l in new[] { "Output CGST 9%", "Output SGST 9%", "Output CGST 2.5%", "Output SGST 2.5%", "Output IGST 18%", "Output CGST", "Output SGST", "CGST Payable", "SGST Payable", "Input CGST 9%", "Input SGST 9%", "Output GST 18%", "TCS on Sales", "RCM CGST Payable", "RCM SGST Payable", "Input CGST RCM 9%", "Input SGST RCM 9%" }) t.Ledger(l, "Duties & Taxes");
        t.Unit("Nos", "NOS-NUMBERS"); t.Unit("Kg", ""); t.Item("Bolt", "Nos", "73181500", 18); t.Item("Paper", "Kg", "48025690", 5); t.Item("Milk", "Kg", "04012000", null, "Exempt");
        vouchers(t); t.End();
        var path = Temp(w.ToString());
        try
        {
            var r = TallySales.Read(path, new(D(2026, 10, 1)), Client, saved ?? [], answers ?? new(), Rules.AllRates);
            Assert.True(r.Totals.Balanced, string.Join("\n", r.Totals.Rows.Where(x => x.Difference != 0).Select(x => $"{x.Name}: read {x.Read}, in {x.InRegister}, left {x.LeftOut}, open {x.NotClassified}")));
            return r;
        }
        finally { File.Delete(path); }
    }
    private static (string, decimal, string)[] Sale(string party, decimal value, string ledger = "Sales") => [(party, value * 1.18m, "New:x"), (ledger, -value, ""), ("Output CGST 9%", -value * .09m, ""), ("Output SGST 9%", -value * .09m, "")];

    [Fact]
    public void The_sales_in_the_sample_file()
    {
        var r = TallySales.Read(Sample("tally-2026-10.xml"), new(D(2026, 10, 1)), Client, Trap, new(), Rules.AllRates);
        Assert.Equal(14, r.Lines.Count); // 12 documents, two of them with two items
        var l = r.Lines.Single(x => x.Number == "ST/106"); Assert.Equal((2000m, 180m, 180m, 18m, 2360m, TaxKind.Taxable, "29", "8205", 20m), (l.Taxable, l.Cgst, l.Sgst, l.Rate!.Value, l.Value!.Value, l.Kind, l.PlaceOfSupply, l.Hsn, l.Quantity)); Assert.False(l.PlaceWorkedOut);
        Assert.Equal([("ST/103", TaxKind.Exempt), ("ST/104", TaxKind.Taxable), ("ST/105", TaxKind.Taxable)], r.Lines.Where(x => x.Tax == 0).Select(x => (x.Number, x.Kind)));
        Assert.True(r.Totals.Balanced);
    }

    [Fact]
    public void Item_invoice_with_two_rates_and_freight()
    {
        // Bolts 1,000 at 18% and paper 2,000 at 5%. Freight of 100 carries 18%, so it belongs to the bolts.
        var r = Small(t => t.Voucher("Sales", "1", Day, "Cust", [("Cust", 3398, "New:1"), ("Freight Outward", -100, ""), ("Output CGST 9%", -99, ""), ("Output SGST 9%", -99, ""), ("Output CGST 2.5%", -50, ""), ("Output SGST 2.5%", -50, "")],
            extra: TallyWriter.Stock("Sales", ("Bolt", 10, "Nos", 1000), ("Paper", 4, "Kg", 2000)), pos: "Karnataka"));
        Assert.Equal([("Bolt", 1100m, 99m, "73181500", "NOS-NUMBERS", 10m), ("Paper", 2000m, 50m, "48025690", "Kg", 4m)], r.Lines.OrderBy(l => l.Item).Select(l => (l.Item, l.Taxable, l.Cgst, l.Hsn, l.Unit, l.Quantity)));
        Assert.Equal(3398, SalesDoc.Of(r.Lines).Single().Value); Assert.False(r.Lines[0].PlaceWorkedOut); Assert.Empty(r.Notes);
        Assert.Contains(r.Totals.Rows, x => x.Name == "Freight Outward (credit)" && x.InRegister == 100);
    }

    [Fact]
    public void Tax_accounts_without_a_rate_are_shared_by_the_rates_of_the_items()
    {
        var r = Small(t => t.Voucher("Sales", "1", Day, "Cust", [("Cust", 3280, "New:1"), ("CGST Payable", -140, ""), ("SGST Payable", -140, "")], extra: TallyWriter.Stock("Sales", ("Bolt", 10, "Nos", 1000), ("Paper", 4, "Kg", 2000))));
        Assert.Equal([("Bolt", 18m, 90m), ("Paper", 5m, 50m)], r.Lines.OrderBy(l => l.Item).Select(l => (l.Item, l.Rate!.Value, l.Cgst)));
    }

    [Fact]
    public void Without_rates_in_the_masters_the_tax_decides()
    {
        // "Sales" has no rate. 1,000 fits the 18% tax, and only that way.
        var r = Small(t => t.Voucher("Sales", "1", Day, "Cust", [("Cust", 1480, ""), ("Sales", -1000, ""), ("Sales Exempt", -300, ""), ("Output CGST 9%", -90, ""), ("Output SGST 9%", -90, "")]));
        Assert.Equal([(18m, 1000m, TaxKind.Taxable), (0m, 300m, TaxKind.Exempt)], r.Lines.OrderByDescending(l => l.Rate).Select(l => (l.Rate!.Value, l.Taxable, l.Kind)));
        // One account for two rates: the value of each rate comes from its tax.
        var two = Small(t => t.Voucher("Sales", "1", Day, "Cust", [("Cust", 3280, ""), ("Sales", -3000, ""), ("Output CGST 9%", -90, ""), ("Output SGST 9%", -90, ""), ("Output CGST 2.5%", -50, ""), ("Output SGST 2.5%", -50, "")]));
        Assert.Equal([(5m, 2000m), (18m, 1000m)], two.Lines.OrderBy(l => l.Rate).Select(l => (l.Rate!.Value, l.Taxable)));
    }

    [Fact]
    public void Rounding_tcs_and_charges_without_tax()
    {
        var r = Small(t => t.Voucher("Sales", "1", Day, "Cust", [("Cust", 1232, ""), ("Sales", -1000, ""), ("Freight Outward", -50, ""), ("TCS on Sales", -1.6m, ""), ("Round Off", -0.4m, ""), ("Output CGST 9%", -90, ""), ("Output SGST 9%", -90, "")]));
        var l = r.Lines.Single(); Assert.Equal((1000m, 1232m), (l.Taxable, l.Value!.Value));
        Assert.Equal(("CHARGE_NOT_TAXED", 50m), (r.Notes.Single().Code, r.Notes[0].Amount)); Assert.Contains(r.Totals.Rows, x => x.Name == "Freight Outward (credit)" && x.LeftOut == 50 && x.Why.Contains("not part of the taxable value"));
        Assert.Contains(r.Totals.Notes, n => n.Contains("Rounding of 0.40"));
    }

    [Fact]
    public void Discount_before_tax_reduces_the_value_of_the_goods()
    {
        var r = Small(t => t.Voucher("Sales", "1", Day, "Cust", [("Cust", 1062, ""), ("Discount Allowed", 100, ""), ("Output CGST 9%", -81, ""), ("Output SGST 9%", -81, "")], extra: TallyWriter.Stock("Sales", ("Bolt", 10, "Nos", 1000))));
        Assert.Equal((900m, "Bolt", 18m), (r.Lines.Single().Taxable, r.Lines[0].Item, r.Lines[0].Rate!.Value)); Assert.Empty(r.Notes);
    }

    [Fact]
    public void A_sales_return_is_a_credit_note_against_its_invoice()
    {
        var r = Small(t => t.Voucher("Credit Note", "CN/1", Day, "Cust", [("Cust", -118, "Agst:S/77"), ("Output CGST 9%", 9, ""), ("Output SGST 9%", 9, "")], extra: TallyWriter.Stock("Sales", ("Bolt", 1, "Nos", -100))));
        var l = r.Lines.Single(); Assert.Equal((SaleDoc.CreditNote, -100m, -9m, -1m, "S/77", Buyer), (l.Doc, l.Taxable, l.Cgst, l.Quantity, l.OriginalNo, l.BuyerGstin)); Assert.Equal(-118, SalesDoc.Of(r.Lines).Single().Value);
    }

    [Fact]
    public void Sales_outside_the_sales_accounts_are_found()
    {
        var r = Small(t =>
        {
            t.Voucher("Journal", "J/1", Day, "Cust", Sale("Cust", 5000, "Old Machine"));
            t.Voucher("Receipt", "R/1", Day, "Bank", Sale("Bank", 100, "Freight Outward"));
        });
        Assert.Equal([5000m, 100m], r.Lines.Select(l => l.Taxable)); Assert.Equal(["SALE_IN_JOURNAL"], r.Notes.Select(n => n.Code));
    }

    [Fact]
    public void Gst_entries_that_are_not_sales_are_left_out_with_the_reason()
    {
        var r = Small(t =>
        {
            t.Voucher("Journal", "1", Day, "", [("Output CGST 9%", 900, ""), ("Output SGST 9%", 900, ""), ("Input CGST 9%", -900, ""), ("Input SGST 9%", -900, "")]);
            t.Voucher("Payment", "2", Day, "Bank", [("CGST Payable", 500, ""), ("SGST Payable", 500, ""), ("Bank", -1000, "")]);
            t.Voucher("Journal", "3", Day, "Supplier", [("Input CGST RCM 9%", 45, ""), ("Input SGST RCM 9%", 45, ""), ("RCM CGST Payable", -45, ""), ("RCM SGST Payable", -45, "")]);
            t.Voucher("Purchase", "4", Day, "Supplier", [("Supplier", -118, ""), ("Goods", 100, ""), ("Input CGST 9%", 9, ""), ("Input SGST 9%", 9, "")]);
            t.Voucher("Journal", "5", Day, "", [("GST on Advances", 180, ""), ("Output CGST 9%", -90, ""), ("Output SGST 9%", -90, "")]);
        });
        Assert.Empty(r.Lines);
        string Why(string name) => r.Totals.Rows.Single(x => x.Name == name).Why;
        Assert.Equal("GST set-off", Why("Output CGST 9% (debit)").Split(';')[0]); Assert.Equal("GST paid, or an expense paid", Why("CGST Payable (debit)")); Assert.Equal("Reverse charge on purchases", Why("RCM CGST Payable (credit)"));
        Assert.DoesNotContain(r.Totals.Rows, x => x.Name.StartsWith("Input")); Assert.Equal(("OUTPUT_OUTSIDE", 180m), (r.Notes.Single().Code, r.Notes[0].Amount)); // the tax on an advance needs a person
    }

    [Fact]
    public void Exports_zones_and_reverse_charge()
    {
        const string Abroad = "<COUNTRYOFRESIDENCE>Nepal</COUNTRYOFRESIDENCE>";
        var r = Small(t =>
        {
            t.Voucher("Sales", "E/1", Day, "Walk-in", [("Walk-in", 1000, "")], extra: Abroad + TallyWriter.Stock("Sales", ("Bolt", 10, "Nos", 1000)));
            t.Voucher("Sales", "E/2", Day, "Walk-in", [("Walk-in", 1180, ""), ("Output IGST 18%", -180, "")], extra: Abroad + TallyWriter.Stock("Sales", ("Bolt", 10, "Nos", 1000)));
            t.Voucher("Sales", "Z/1", Day, "Far Cust", [("Far Cust", 1000, ""), ("Consulting", -1000, "")], extra: "<GSTREGISTRATIONTYPE>Regular - SEZ</GSTREGISTRATIONTYPE>");
            t.Voucher("Sales", "R/1", Day, "Cust", [("Cust", 1000, ""), ("Consulting", -1000, "")], extra: "<ISREVERSECHARGEAPPLICABLE>Yes</ISREVERSECHARGEAPPLICABLE>");
        });
        Assert.Equal([(SupplyKind.ExportWithoutPayment, "96", 18m, 0m), (SupplyKind.ExportWithPayment, "96", 18m, 180m), (SupplyKind.SezWithoutPayment, "27", 18m, 0m), (SupplyKind.Regular, "29", 18m, 0m)], r.Lines.Select(l => (l.Supply, l.PlaceOfSupply, l.Rate!.Value, l.Tax)));
        Assert.All(r.Lines, l => Assert.Equal(TaxKind.Taxable, l.Kind)); Assert.True(r.Lines[3].ReverseCharge); Assert.Equal("998311", r.Lines[3].Hsn);
    }

    [Fact]
    public void Sales_without_tax_are_asked_about_once()
    {
        void Vouchers(TallyWriter t)
        {
            t.Voucher("Sales", "1", Day, "Cust", [("Cust", 500, ""), ("Sales", -500, "")]);
            t.Voucher("Sales", "2", Day, "Cust", [("Cust", 700, "")], extra: TallyWriter.Stock("Sales", ("Milk", 10, "Kg", 700)));
            t.Voucher("Receipt", "3", Day, "Bank", [("Bank", 90, ""), ("Interest Received", -90, "")]);
        }
        var r = Small(Vouchers);
        Assert.Equal([TaxKind.NotGiven, TaxKind.Exempt], r.Lines.Select(l => l.Kind)); Assert.Equal(("Interest Received", 90m, (TaxKind?)null), (r.Tally!.Income.Single().Name, r.Tally.Income[0].Amount, r.Tally.Income[0].Answer));
        var a = new SalesAnswers(); a.Kinds["Sales"] = TaxKind.NonGst; a.Income["Interest Received"] = TaxKind.Exempt;
        Assert.Equal([(TaxKind.NonGst, 500m), (TaxKind.Exempt, 700m), (TaxKind.Exempt, 90m)], Small(Vouchers, a).Lines.Select(l => (l.Kind, l.Taxable)));
        a.Income["Interest Received"] = TaxKind.NotGiven; Assert.Equal(2, Small(Vouchers, a).Lines.Count); // not a sale
    }

    [Fact]
    public void Cancelled_optional_and_other_registrations()
    {
        var r = Small(t =>
        {
            t.Voucher("Sales", "1", Day, "Cust", Sale("Cust", 100), extra: "<ISCANCELLED>Yes</ISCANCELLED>");
            t.Voucher("Debit Note", "DN/1", Day, "Supplier", [], extra: "<ISCANCELLED>Yes</ISCANCELLED>"); // a purchase return, not a sales document
            t.Voucher("Sales", "2", Day, "Cust", Sale("Cust", 200), extra: "<ISOPTIONAL>Yes</ISOPTIONAL>");
            t.Voucher("Sales", "3", Day, "Cust", Sale("Cust", 300), extra: $"<CMPGSTIN>{Far}</CMPGSTIN>");
            t.Voucher("Sales", "4", Day, "Cust", Sale("Cust", 400), extra: $"<CMPGSTIN>{Client}</CMPGSTIN>");
            t.Voucher("Sales Order", "5", Day, "Cust", Sale("Cust", 500));
            t.Voucher("Sales", "6", D(2026, 11, 1), "Cust", Sale("Cust", 600));
        });
        Assert.Equal(400, r.Lines.Single().Taxable); Assert.Equal("1", r.Cancelled.Single().Number);
        Assert.Contains(r.Warnings, w => w.Contains("another GSTIN") && w.Contains(Far)); Assert.Contains(r.Warnings, w => w.Contains("optional")); Assert.Contains("1 Sales Order (GST shown on them: 90.00)", r.Tally!.NotInAccounts);
    }

    [Fact]
    public void The_same_number_in_two_voucher_types_stays_two_documents()
    {
        var r = Small(t => { t.Voucher("Sales", "1", Day, "Cash", Sale("Cash", 100)); t.Voucher("Counter Sales", "1", Day, "Cash", Sale("Cash", 200)); });
        Assert.Equal([118m, 236m], SalesDoc.Of(r.Lines).Select(d => d.Value)); Assert.Equal(2, r.Lines.Select(l => l.SourceKey).Distinct().Count());
    }

    [Fact]
    public void A_tax_account_that_does_not_say_its_kind_is_asked_about()
    {
        void Vouchers(TallyWriter t) => t.Voucher("Sales", "1", Day, "Far Cust", [("Far Cust", 118, ""), ("Sales", -100, ""), ("Output GST 18%", -18, "")]);
        var r = Small(Vouchers);
        Assert.Equal("Output GST 18%", r.Tally!.Unclassified.Single().Name); Assert.Equal(18, r.Totals.Rows.Sum(x => x.NotClassified));
        var l = Small(Vouchers, saved: new() { ["Output GST 18%"] = new(LedgerUse.Output, TaxHead.Igst, 18, "") }).Lines.Single(); Assert.Equal((18m, 18m), (l.Igst, l.Rate!.Value));
    }
}
