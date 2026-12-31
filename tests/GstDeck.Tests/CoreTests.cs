using GstDeck.Core;
using GstDeck.Core.Checks;
using GstDeck.Core.Imports;
using GstDeck.Core.Matching;
using static GstDeck.Tests.T;

namespace GstDeck.Tests;

public class GstinTests
{
    [Fact] public void Good_gstin_is_valid() => Assert.True(Gstin.IsValid("27ZZZZZ0939Z1Z2")); // made up; its check digit was worked out separately
    [Theory]
    [InlineData("27ZZZZZ0939Z1Z3", "check digit")]
    [InlineData("27ZZZZZ0939Z1Z", "14 characters")]
    [InlineData("66ZZZZZ0939Z1Z2", "state code")]
    [InlineData("27ZZZZZ0939Z1Z!", "not allowed")]
    [InlineData("", "missing")]
    public void Says_what_is_wrong(string g, string says) => Assert.Contains(says, Gstin.Problem(g));
    [Fact] public void Spaces_and_small_letters_are_accepted() => Assert.True(Gstin.IsValid(" 27zzzzz0939z 1z2"));
    [Fact]
    public void Any_single_wrong_character_is_caught()
    {
        const string good = "27ZZZZZ0939Z1Z2", all = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        for (var i = 0; i < 15; i++) foreach (var c in all) if (c != good[i]) Assert.False(Gstin.IsValid(good[..i] + c + good[(i + 1)..]));
    }
    [Theory] [InlineData("29", "29")] [InlineData("29-Karnataka", "29")] [InlineData("karnataka", "29")] [InlineData("7", "07")] [InlineData("Atlantis", null)]
    public void Reads_states(string text, string? code) => Assert.Equal(code, States.Parse(text));
}

public class PeriodAndMoneyTests
{
    [Theory] [InlineData("75,20,440.68", 7520440.68)] [InlineData("999.00", 999)] [InlineData("1,000.00", 1000)] [InlineData("-1,00,000.50", -100000.5)] [InlineData("0.00", 0)] [InlineData("12,34,56,789.00", 123456789)]
    public void Indian_grouping(string s, decimal v) => Assert.Equal(s, Money.Show(v));
    [Fact]
    public void Quarters_and_years()
    {
        var q = TaxPeriod.For(D(2027, 2, 10), FilerType.Quarterly);
        Assert.Equal((D(2027, 1, 1), D(2027, 3, 31), D(2027, 3, 1)), (q.Start, q.End, q.LastMonth));
        Assert.Equal(D(2027, 4, 1), q.Next.Start); Assert.Equal(D(2026, 10, 1), q.Previous.Start);
        Assert.Equal("2026-27", Fy.Label(D(2027, 3, 31))); Assert.Equal("2027-28", Fy.Label(D(2027, 4, 1)));
    }
}

public class RuleTests
{
    [Theory]
    [InlineData(ReturnType.Gstr1, FilerType.Monthly, 2026, 10, "29", 2026, 11, 11)]
    [InlineData(ReturnType.Gstr3b, FilerType.Monthly, 2026, 12, "29", 2027, 1, 20)]
    [InlineData(ReturnType.Gstr2b, FilerType.Monthly, 2026, 10, "29", 2026, 11, 14)]
    [InlineData(ReturnType.Gstr1, FilerType.Quarterly, 2026, 9, "29", 2026, 10, 13)]
    [InlineData(ReturnType.Gstr3b, FilerType.Quarterly, 2026, 9, "29", 2026, 10, 22)] // Karnataka
    [InlineData(ReturnType.Gstr3b, FilerType.Quarterly, 2026, 9, "07", 2026, 10, 24)] // Delhi
    [InlineData(ReturnType.Pmt06, FilerType.Quarterly, 2026, 10, "07", 2026, 11, 25)]
    [InlineData(ReturnType.Gstr3b, FilerType.Monthly, 2025, 9, "29", 2025, 10, 25)] // extended that month only
    [InlineData(ReturnType.Gstr3b, FilerType.Monthly, 2025, 10, "29", 2025, 11, 20)]
    [InlineData(ReturnType.Gstr3b, FilerType.Quarterly, 2024, 12, "07", 2025, 1, 26)]
    [InlineData(ReturnType.Gstr3b, FilerType.Quarterly, 2024, 12, "29", 2025, 1, 24)]
    public void Due_dates(ReturnType r, FilerType f, int y, int m, string state, int dy, int dm, int dd) => Assert.Equal(D(dy, dm, dd), Rules.DueDate(r, f, D(y, m, 1), state).Date);

    [Fact]
    public void Every_state_is_in_one_quarterly_group()
    {
        var groups = Rules.Find("due.gstr3b.quarterly", D(2026, 9, 1))!.Value.GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("states").EnumerateArray().Select(s => s.GetString()!)).ToList();
        Assert.Equal(groups.Count, groups.Distinct().Count());
        foreach (var s in States.All.Keys.Where(k => int.Parse(k) is < 96 and not 28)) Assert.Contains(s, groups);
    }

    [Fact]
    public void Old_months_use_their_own_rules()
    {
        Assert.Equal(D(2026, 11, 30), Rules.ItcLastDate(D(2026, 3, 31)).Date);
        Assert.Equal(D(2027, 11, 30), Rules.ItcLastDate(D(2026, 4, 1)).Date);
        Assert.Contains(12m, Rules.Rates(D(2025, 9, 21)).Usual); Assert.DoesNotContain(12m, Rules.Rates(D(2025, 9, 22)).Usual);
        Assert.False(Rules.CreditNotePendingAllowed(D(2025, 9, 1))); Assert.True(Rules.CreditNotePendingAllowed(D(2025, 10, 1)));
        Assert.False(Rules.ImsActive(D(2024, 9, 1))); Assert.True(Rules.ImsActive(D(2024, 10, 1)));
        Assert.Equal(180, Rules.UnpaidRule(D(2015, 1, 1)).Days); // a mistyped old date does not stop the import
    }

    [Fact]
    public void Sales_rules_by_month()
    {
        Assert.Equal((250000m, 100000m), (Rules.ConsumerInvoiceLimit(D(2024, 7, 1)), Rules.ConsumerInvoiceLimit(D(2024, 8, 1))));
        Assert.Equal((4, 6), (Rules.HsnDigits(D(2026, 10, 1), false), Rules.HsnDigits(D(2026, 10, 1), true))); Assert.Equal(50000000m, Rules.HsnTurnover(D(2026, 10, 1)));
        Assert.Equal((false, true), (Rules.HsnTwoParts(D(2025, 4, 1)), Rules.HsnTwoParts(D(2025, 5, 1)))); Assert.Equal((false, true), (Rules.DocumentsRequired(D(2025, 4, 1)), Rules.DocumentsRequired(D(2025, 5, 1))));
        Assert.Equal((D(2026, 11, 30), D(2027, 11, 30)), (Rules.SaleLastDate(D(2026, 3, 31)), Rules.SaleLastDate(D(2026, 4, 1))));
        Assert.Equal((true, true), (Rules.Gstr1Blocked(D(2026, 10, 1)).Gstr1, Rules.Gstr1Blocked(D(2026, 10, 1)).Gstr3b)); Assert.Null(Rules.Gstr1Blocked(D(2020, 10, 1)).Rule);
        Assert.Equal((5_000_000L, 10_000), Rules.UploadLimit(D(2026, 10, 1))); Assert.Equal("KILOGRAMS", Rules.Units(D(2026, 10, 1))["KGS"]);
        Assert.Equal(D(2025, 9, 21), Rules.RateEnded(12, D(2026, 10, 1))); Assert.Null(Rules.RateEnded(12, D(2025, 9, 1)));
    }

    [Fact]
    public void A_rules_file_stored_before_the_sales_rules_can_still_be_read()
    {
        var old = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "rules", "gst-rules.json")))!;
        var rules = old["rules"]!.AsArray(); foreach (var r in rules.Where(r => r!["key"]!.GetValue<string>().StartsWith("gstr1.", StringComparison.Ordinal)).ToList()) rules.Remove(r);
        Assert.Contains("gstr1.", Assert.Throws<RuleFileException>(() => RuleBook.Parse(old.ToJsonString())).Message);
        Assert.Equal(D(2026, 11, 11), RuleBook.Parse(old.ToJsonString(), stored: true).DueDate(ReturnType.Gstr1, FilerType.Monthly, D(2026, 10, 1), "29").Date);
    }

    [Fact] public void Every_rule_names_its_source() => Assert.All(Rules.Rules, r => { Assert.False(string.IsNullOrWhiteSpace(r.Source)); if (r.Confirmed) Assert.NotNull(r.CheckedOn); });

    [Theory]
    [InlineData("{", "could not be read")]
    [InlineData("""{"version":"1","rules":[{"key":"due.nothing","from":"2026-01-01","value":{},"source":"x"}]}""", "unknown rule name")]
    [InlineData("""{"version":"1","rules":[{"key":"due.gstr2b","from":"2026-01-01","value":{"day":40},"source":"x"}]}""", "day must be")]
    [InlineData("""{"version":"1","rules":[{"key":"due.gstr2b","from":"2026-01-01","value":{"day":14}}]}""", "source is missing")]
    [InlineData("""{"version":"1","rules":[{"key":"due.gstr2b","from":"2026-01-01","value":{"day":14},"source":"x"},{"key":"due.gstr2b","from":"2026-05-01","value":{"day":15},"source":"x"}]}""", "overlaps")]
    [InlineData("""{"version":"1","rules":[{"key":"due.gstr2b","from":"2026-01-01","value":{"day":14},"source":"x"}]}""", "due.pmt06: no rule")]
    public void A_bad_file_is_refused_with_reasons(string json, string says) => Assert.Contains(says, Assert.Throws<RuleFileException>(() => RuleBook.Parse(json)).Message);
}

public class DocNumberTests
{
    [Theory]
    [InlineData("INV/2026-27/0045", "INV-2026-27-45", true)]
    [InlineData("MH-778", "MH778", true)]
    [InlineData("a 012", "A-12", true)]
    [InlineData("1/23", "12/3", false)]
    [InlineData("INV-10", "INV-100", false)]
    [InlineData("A-12", "B-12", false)]
    public void Same_number_written_differently(string a, string b, bool same) => Assert.Equal(same, DocNumber.Normal(a) == DocNumber.Normal(b));
    [Theory]
    [InlineData("45", "INV/2026-27/0045", true)]
    [InlineData("INV/45", "INV/26-27/45", true)]
    [InlineData("45", "INV/2026-27/0046", false)]
    [InlineData("2026-27", "INV/2026-27/0001", false)]
    [InlineData("A/45", "B/45", false)]
    public void Shortened_numbers(string a, string b, bool ok) => Assert.Equal(ok, DocNumber.Approximate(a, b));
}

public class CellTests
{
    [Theory] [InlineData("1,23,456.78", 123456.78)] [InlineData("(500)", -500)] [InlineData("1,200.00 Dr", 1200)] [InlineData("50.00 Cr", -50)] [InlineData("₹ 10", 10)] [InlineData("-", 0)] [InlineData("", 0)]
    public void Reads_amounts(string s, decimal v) { Assert.True(Cells.TryAmount(s, out var a)); Assert.Equal(v, a); }
    [Theory] [InlineData("abc")] [InlineData("12-3")] [InlineData("1.2.3")]
    public void Refuses_text_as_amount(string s) => Assert.False(Cells.TryAmount(s, out _));
    [Theory] [InlineData("05-04-2026")] [InlineData("5/4/2026")] [InlineData("5-Apr-26")] [InlineData("2026-04-05")] [InlineData("20260405")]
    public void Dates_are_day_first(string s) => Assert.Equal(D(2026, 4, 5), Cells.Date(s));
    [Theory] [InlineData("31-02-2026")] [InlineData("13/13/2026")] [InlineData("hello there")]
    public void Refuses_bad_dates(string s) => Assert.Null(Cells.Date(s));
}

public class MatcherTests
{
    private static readonly string S = Samples.SampleSet.MadeUp("29", 900), Branch = Samples.SampleSet.MadeUp("27", 900);
    private static int _id;
    private static BookLine B(string no, DateOnly date, decimal taxable, decimal tax, string? gstin = null, string v = "", Nature n = Nature.Normal, bool igst = false) => new()
    { Id = ++_id, SupplierName = "S", SupplierGstin = gstin ?? S, InvoiceNo = no, InvoiceDate = date, VoucherDate = date, VoucherNo = v.Length > 0 ? v : "V" + _id, VoucherType = "Purchase", Taxable = taxable, Cgst = igst ? 0 : tax / 2, Sgst = igst ? 0 : tax / 2, Igst = igst ? tax : 0, Nature = n };
    private static PortalDocData P(string no, DateOnly date, decimal taxable, decimal tax, DocKind k = DocKind.Invoice, string? gstin = null, string old = "") => new()
    { Id = ++_id, Source = PortalSource.Gstr2b, Kind = k, SupplierGstin = gstin ?? S, DocNo = no, DocDate = date, Taxable = taxable, Cgst = tax / 2, Sgst = tax / 2, OriginalNo = old };
    private static List<MatchResult> Run(BookLine[] b, PortalDocData[] p, MatchSettings? s = null, PortalSource src = PortalSource.Gstr2b) => Matcher.Run(BookDocs.Build(b), p, src, Oct.Start, Rules, s ?? new());
    private static readonly DateOnly Day = D(2026, 10, 5);
    private static MatchResult One(BookLine b, PortalDocData p, MatchSettings? s = null) => Assert.Single(Run([b], [p], s));

    [Fact] public void Exact() => Assert.Equal(MatchCategory.Exact, One(B("A/1", Day, 100, 18), P("a/1", Day, 100, 18)).Category);

    [Theory]
    [InlineData("A-001", 0, 0, MatchCategory.Probable, "written differently")]
    [InlineData("A/1", 3, 0, MatchCategory.Probable, "date differs by 3 days")]
    [InlineData("A/1", 6, 0, MatchCategory.ValueMismatch, "limit is 5")]
    [InlineData("A/1", 0, 1, MatchCategory.Probable, "(rounding)")]
    [InlineData("A/1", 0, 20, MatchCategory.ValueMismatch, "a difference of 10.00")]
    [InlineData("1", 0, 0, MatchCategory.Probable, "shortened")]
    [InlineData("QQ99", 0, 0, MatchCategory.Probable, "Matched on date and amount")]
    public void Differences_are_named(string no, int days, decimal more, MatchCategory c, string says)
    {
        var r = One(B(no, Day.AddDays(days), 100, 18 + more), P("A/1", Day, 100, 18));
        Assert.Equal(c, r.Category); Assert.Contains(says, r.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Tolerances_are_settings()
    {
        Assert.Equal(MatchCategory.ValueMismatch, One(B("A/1", Day, 100, 19), P("A/1", Day, 100, 18), new() { TaxTolerance = 0.25m }).Category);
        Assert.Equal(MatchCategory.Probable, One(B("A/1", Day.AddDays(20), 100, 18), P("A/1", Day, 100, 18), new() { DateToleranceDays = 30 }).Category);
        Assert.Equal(2, Run([B("1", Day, 100, 18)], [P("A/1", Day, 100, 18)], new() { ApproximateNumbers = false }).Count);
    }

    [Fact]
    public void Equal_amounts_with_several_candidates_are_left_to_a_person()
    {
        var r = Run([B("X1", Day, 100, 18), B("X2", Day, 100, 18)], [P("Q/7", Day, 100, 18), P("Q/8", Day, 100, 18)]);
        Assert.Equal(2, r.Count(x => x.Category == MatchCategory.MissingInPortal)); Assert.Equal(2, r.Count(x => x.Category == MatchCategory.MissingInBooks));
    }

    [Fact]
    public void A_credit_note_never_matches_an_invoice()
    {
        var r = Run([B("9", Day, 100, 18)], [P("9", Day, 100, 18, DocKind.CreditNote)]);
        Assert.Equal(2, r.Count);
        Assert.Equal(MatchCategory.Exact, One(B("9", Day, -100, -18), P("9", Day, 100, 18, DocKind.CreditNote)).Category);
    }

    [Fact] public void Same_number_in_another_year_with_other_amounts_is_not_a_match() => Assert.Equal(2, Run([B("1", D(2026, 3, 30), 100, 18)], [P("1", D(2026, 4, 2), 5000, 900)]).Count);
    [Fact] public void Another_branch_of_the_supplier() { var r = One(B("A/1", Day, 100, 18), P("A/1", Day, 100, 18, gstin: Branch)); Assert.Equal(MatchCategory.ValueMismatch, r.Category); Assert.Contains("GSTIN is", r.Reason); }
    [Fact] public void Missing_gstin_is_found_by_number_and_amount() { var r = One(B("A/1", Day, 100, 18, gstin: ""), P("A/1", Day, 100, 18)); Assert.Contains("books have no GSTIN", r.Reason, StringComparison.OrdinalIgnoreCase); }
    [Fact] public void Tax_type_difference_is_named() => Assert.Contains("books have IGST", One(B("A/1", Day, 100, 18, igst: true), P("A/1", Day, 100, 18)).Reason, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Two_rates_and_two_vouchers_of_one_invoice_are_joined()
    {
        var r = Assert.Single(Run([B("A/1", Day, 100, 18, v: "V1"), B("A/1", Day, 200, 10, v: "V1"), B("A/1", Day, 50, 9, v: "V2")], [P("A/1", Day, 350, 37)]));
        Assert.Equal(MatchCategory.Exact, r.Category); Assert.Equal(3, r.Book!.LineIds.Count);
    }

    [Fact]
    public void A_double_entry_matches_only_once()
    {
        var r = Run([B("A/1", Day, 100, 18), B("A/1", Day, 100, 18)], [P("A/1", Day, 100, 18)]);
        Assert.Single(r, x => x.Category == MatchCategory.Exact);
        Assert.Contains("entered twice", Assert.Single(r, x => x.Category == MatchCategory.MissingInPortal).Reason);
    }

    [Fact]
    public void An_amended_document_replaces_the_first_one()
    {
        var r = Run([B("A/1", Day, 200, 36)], [P("A/1", Day, 100, 18), P("A/1", Day, 200, 36, old: "A/1")]);
        Assert.Equal(MatchCategory.Exact, r.Single(x => x.Book is not null).Category);
        Assert.Contains("amended", r.Single(x => x.Book is null).Reason);
    }

    [Fact]
    public void Reverse_charge_is_not_expected_in_ims()
    {
        Assert.Equal(MatchCategory.NotExpected, Assert.Single(Run([B("R1", Day, 100, 5, n: Nature.ReverseCharge)], [], src: PortalSource.Ims)).Category);
        Assert.Equal(MatchCategory.MissingInPortal, Assert.Single(Run([B("R1", Day, 100, 5, n: Nature.ReverseCharge)], [])).Category);
    }

    [Fact]
    public void A_purchase_without_tax_is_not_called_missing()
    {
        var r = Assert.Single(Run([B("A/1", Day, 100, 0)], [])); Assert.Equal(MatchCategory.NotExpected, r.Category); Assert.Contains("no tax", r.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(MatchCategory.Exact, One(B("A/1", Day, 100, 0), P("A/1", Day, 100, 0)).Category); // some suppliers do report them
    }

    [Fact]
    public void Nothing_is_lost_or_used_twice()
    {
        var rnd = new Random(7);
        var b = Enumerable.Range(0, 400).Select(i => B($"{rnd.Next(150)}", Day.AddDays(rnd.Next(20)), rnd.Next(1, 9) * 100, rnd.Next(1, 9) * 18)).ToArray();
        var p = Enumerable.Range(0, 400).Select(i => P($"INV/{rnd.Next(150)}", Day.AddDays(rnd.Next(20)), rnd.Next(1, 9) * 100, rnd.Next(1, 9) * 18)).ToArray();
        var r = Run(b, p);
        Assert.Equal(b.Select(x => x.Id).Order(), r.Where(x => x.Book is not null).SelectMany(x => x.Book!.LineIds).Order());
        Assert.Equal(p.Select(x => x.Id).Order(), r.Where(x => x.Portal is not null).Select(x => x.Portal!.Id).Order());
        Assert.All(r, x => Assert.False(string.IsNullOrWhiteSpace(x.Reason)));
        Assert.Equal(r.Where(x => x.Book is not null).Select(x => x.Book!.Key).Distinct().Count(), r.Count(x => x.Book is not null));
    }
}

public class CheckTests
{
    private static readonly string Me = Samples.SampleSet.MadeUp("29", 1), Local = Samples.SampleSet.MadeUp("29", 2), Far = Samples.SampleSet.MadeUp("27", 3);
    private static BookLine L(Action<BookLine>? f = null)
    {
        var l = new BookLine { Id = 1, SupplierName = "S", SupplierGstin = Local, InvoiceNo = "A/1", InvoiceDate = D(2026, 10, 5), VoucherDate = D(2026, 10, 6), VoucherNo = "1", VoucherType = "Purchase", Taxable = 1000, Cgst = 90, Sgst = 90, Rate = 18, PlaceOfSupply = "29", Ledgers = "Goods" };
        f?.Invoke(l); return l;
    }
    private static List<Finding> V(params BookLine[] l) => Validator.Run(l, Me, Oct, Rules);
    private static List<Finding> E(BookLine[] l, BookLine[]? earlier = null, Dictionary<string, Decision>? before = null, List<MatchResult>? m = null) =>
        Eligibility.Run(l, earlier ?? [], m ?? [], before ?? [], Oct, D(2026, 11, 20), D(2026, 12, 20), Rules);

    [Fact] public void A_good_row_has_no_remarks() { Assert.Empty(V(L())); Assert.Empty(E([L()])); }

    public static TheoryData<string, Action<BookLine>> Bad => new()
    {
        { "GSTIN_MISSING", l => l.SupplierGstin = "" }, { "GSTIN_INVALID", l => l.SupplierGstin = Local[..14] + (Local[14] == 'A' ? 'B' : 'A') }, { "GSTIN_OWN", l => l.SupplierGstin = Me },
        { "MISSING_FIELD", l => l.InvoiceDate = null }, { "MISSING_FIELD", l => l.InvoiceNo = "" }, { "INVOICE_NUMBER", l => l.InvoiceNo = "ABCDEFGH/123456789" }, { "INVOICE_NUMBER", l => l.InvoiceNo = "A#1" },
        { "DATE", l => l.InvoiceDate = D(2026, 11, 3) }, { "DATE", l => l.InvoiceDate = D(2026, 10, 9) },
        { "TAX_TYPE", l => { l.Igst = 180; l.Cgst = l.Sgst = 0; } }, { "TAX_TYPE", l => l.SupplierGstin = Far }, { "TAX_TYPE", l => l.Igst = 1 }, { "TAX_TYPE", l => l.Sgst = 80 },
        { "OTHER_STATE_TAX", l => { l.SupplierGstin = Far; l.PlaceOfSupply = "27"; } },
        { "RATE_MISMATCH", l => l.Taxable = 2000 }, { "RATE_OLD", l => { l.Rate = 12; l.Cgst = l.Sgst = 60; } }, { "RATE_UNUSUAL", l => { l.Rate = 17; l.Cgst = l.Sgst = 85; } }, { "RATE_UNUSUAL", l => l.Rate = null },
    };
    [Theory, MemberData(nameof(Bad))]
    public void Problems_are_found(string code, Action<BookLine> change) => Assert.Contains(V(L(change)), f => f.Code == code && f.Reason.Length > 0);

    [Fact] public void A_purchase_without_tax_needs_no_gstin_or_invoice_number() => Assert.Empty(V(L(l => { l.Cgst = l.Sgst = 0; l.Rate = 0; l.SupplierGstin = l.InvoiceNo = ""; l.InvoiceDate = null; })));
    [Fact] public void A_rate_with_no_tax_is_asked_about() => Assert.Contains(V(L(l => l.Cgst = l.Sgst = 0)), f => f.Code == "RATE_MISMATCH");
    [Fact] public void Twelve_percent_was_usual_before_the_change() => Assert.DoesNotContain(V(L(l => { l.Rate = 12; l.Cgst = l.Sgst = 60; l.InvoiceDate = D(2025, 9, 1); })), f => f.Code == "RATE_OLD");
    [Fact] public void Two_rate_rows_are_not_a_duplicate() => Assert.DoesNotContain(V(L(), L(l => { l.Rate = 5; l.Cgst = l.Sgst = 25; })), f => f.Code == "DUPLICATE");
    [Fact] public void A_second_voucher_is_a_duplicate() => Assert.Single(V(L(), L(l => { l.VoucherNo = "2"; l.InvoiceNo = "A-01"; })), f => f.Code == "DUPLICATE");

    [Theory] [InlineData("Staff Welfare Catering", true)] [InlineData("Goods", false)] [InlineData("Cateringware stock", false)]
    public void Blocked_words_match_whole_words(string ledger, bool hit) => Assert.Equal(hit, E([L(l => l.Ledgers = ledger)]).Any(f => f.Code == "S17_5"));

    [Fact]
    public void Unpaid_after_180_days()
    {
        // 180 days from 4 May 2026 end on 31 October 2026, the last day of the period.
        Assert.Single(E([L(l => l.InvoiceDate = D(2026, 5, 4))]), f => f.Code == "UNPAID_180" && f.Suggested == Decision.Reverse);
        Assert.DoesNotContain(E([L(l => l.InvoiceDate = D(2026, 5, 5))]), f => f.Code == "UNPAID_180");
        Assert.DoesNotContain(E([L(l => { l.InvoiceDate = D(2026, 5, 4); l.PaymentDate = D(2026, 10, 31); })]), f => f.Code == "UNPAID_180");
        Assert.DoesNotContain(E([L(l => { l.InvoiceDate = D(2026, 5, 4); l.Nature = Nature.ReverseCharge; })]), f => f.Code == "UNPAID_180");
        Assert.Single(E([], [L(l => l.InvoiceDate = D(2026, 5, 4))]), f => f.Code == "UNPAID_180"); // booked in an earlier period
    }

    [Fact]
    public void Reversed_credit_comes_back_when_paid()
    {
        var old = L(l => l.InvoiceDate = D(2026, 2, 4));
        var key = E([], [old]).Single(f => f.Code == "UNPAID_180").Key;
        Assert.Empty(E([], [old], new() { [key] = Decision.Reverse })); // not asked twice
        old.PaymentDate = D(2026, 10, 10);
        var back = Assert.Single(E([], [old], new() { [key] = Decision.Reverse }));
        Assert.Equal(("RECLAIM_180", Decision.TakeBack), (back.Code, back.Suggested));
        Assert.Empty(E([], [old], new() { [key] = Decision.Reverse, [back.Key] = Decision.TakeBack }));
        Assert.Empty(E([], [old])); // never reversed, so nothing to take back
    }

    [Fact]
    public void Time_limit()
    {
        Assert.Contains(E([L(l => l.InvoiceDate = D(2025, 3, 31))]), f => f.Code == "TIME_LIMIT"); // last date 30 Nov 2025
        var l = L(x => x.InvoiceDate = D(2026, 3, 31)); // last date 30 Nov 2026; this return 20 Nov, next 20 Dec
        Assert.DoesNotContain(E([l]), f => f.Code.StartsWith("TIME"));
        var m = Matcher.Run(BookDocs.Build([l]), [], PortalSource.Gstr2b, Oct.Start, Rules, new());
        Assert.Contains(E([l], m: m), f => f.Code == "TIME_LIMIT_NEAR");
    }

    [Fact]
    public void Ims_choices_follow_the_period()
    {
        var note = new PortalDocData { Kind = DocKind.CreditNote };
        Assert.DoesNotContain(ImsAction.Pending, ImsAdvisor.Allowed(note, D(2025, 9, 1), Rules)); Assert.Contains(ImsAction.Pending, ImsAdvisor.Allowed(note, D(2025, 10, 1), Rules));
        Assert.DoesNotContain(ImsAction.Reject, ImsAdvisor.Allowed(new() { Kind = DocKind.BillOfEntry }, Oct.Start, Rules));
        Assert.DoesNotContain(ImsAction.Pending, ImsAdvisor.Allowed(new() { PendingBlocked = true }, Oct.Start, Rules));
    }

    [Fact]
    public void Gstr2b_that_ignores_ims_decisions_is_flagged()
    {
        PortalDocData P(string no) => new() { Kind = DocKind.Invoice, SupplierGstin = Local, DocNo = no, DocDate = D(2026, 10, 1), Cgst = 9, Sgst = 9 };
        var f = ImsAdvisor.CheckApplied([("a", ImsAction.Reject, P("1")), ("b", ImsAction.Accept, P("2")), ("c", ImsAction.Accept, P("3")), ("d", ImsAction.Pending, P("4"))], [P("1"), P("2")]);
        Assert.Equal(["IMS_NOT_APPLIED|a", "IMS_NOT_APPLIED|c"], f.Select(x => x.Key));
    }
}
