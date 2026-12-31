using System.Text.Json;
using GstDeck.Core;

namespace GstDeck.Web;

/// <summary>Shows the rules file in plain words. A rule that is not known here is shown as it stands in the file.</summary>
public static class RuleText
{
    private static readonly (string Key, string Name)[] Names =
    [
        ("due.gstr1.monthly", "GSTR-1, monthly filers"), ("due.gstr1.quarterly", "GSTR-1, quarterly filers"), ("due.iff", "IFF, quarterly filers"), ("due.gstr2b", "GSTR-2B is ready"),
        ("due.gstr3b.monthly", "GSTR-3B, monthly filers"), ("due.gstr3b.quarterly", "GSTR-3B, quarterly filers"), ("due.pmt06", "Monthly payment (PMT-06), quarterly filers"), ("due.extension", "Due date extended"),
        ("itc.timeLimit", "ITC time limit, section 16(4)"), ("itc.unpaidDays", "Unpaid suppliers, rule 37"), ("itc.supplierUnpaid37A", "Supplier has not filed, rule 37A"), ("itc.onlyIn2B", "ITC only if in GSTR-2B"), ("itc.blocked", "Blocked credit, section 17(5)"),
        ("ims.active", "IMS in use"), ("ims.reverseChargeInIms", "Reverse charge in IMS"), ("ims.creditNotePending", "Credit notes kept pending in IMS"), ("ims.importGoods", "Bills of entry in IMS"), ("invoice.number", "Invoice number"), ("gst.rates", "GST rates"),
        ("gstr1.blocked", "What must be filed before GSTR-1"), ("gstr1.lastDate", "Last date to report or correct a sale"), ("gstr1.consumerInvoice", "Large sales to consumers in other states"), ("gstr1.hsnDigits", "Digits in an HSN code"),
        ("gstr1.hsnTwoParts", "HSN list in two parts"), ("gstr1.documents", "List of documents issued"), ("gstr1.units", "Unit codes"), ("gstr1.upload", "Size of a file for the portal"),
    ];
    public static string Name(string key) => Names.FirstOrDefault(n => n.Key == key).Name ?? key;
    public static int Order(string key) => Array.FindIndex(Names, n => n.Key == key) is var i and >= 0 ? i : 999;

    public static string Say(string key, JsonElement v)
    {
        try
        {
            return key switch
            {
                "due.gstr3b.quarterly" => string.Join(" ", v.GetProperty("groups").EnumerateArray().Select(g => $"{Nth(g)} of the month after the quarter for {StateNames(g)}.")),
                "due.gstr1.quarterly" => $"{Nth(v)} of the month after the quarter.",
                "due.extension" => $"{v.GetProperty("return").GetString()} of {v.GetProperty("filer").GetString()!.ToLowerInvariant()} filers for {Show.Month(DateOnly.Parse(v.GetProperty("period").GetString() + "-01"))}: due {Show.Date(DateOnly.Parse(v.GetProperty("date").GetString()!))}{(v.TryGetProperty("states", out _) ? $" for {StateNames(v)}" : "")}.",
                _ when key.StartsWith("due.", StringComparison.Ordinal) => $"{Nth(v)} of the next month.",
                "itc.timeLimit" => $"{DayOf(v)} after the financial year, or the annual return if that is earlier.",
                "itc.unpaidDays" => $"Reverse the credit if the supplier is not paid within {v.GetProperty("days").GetInt32()} days of the invoice{(v.GetProperty("excludeReverseCharge").GetBoolean() ? ". Not for reverse charge" : "")}.",
                "itc.supplierUnpaid37A" => $"If the supplier has not filed GSTR-3B by {DayOf(v.GetProperty("supplierBy"))}, reverse the credit by {DayOf(v.GetProperty("reverseBy"))}.",
                "itc.onlyIn2B" => v.GetProperty("required").GetBoolean() ? "Credit needs the invoice to be in GSTR-2B." : "Credit does not need the invoice to be in GSTR-2B.",
                "itc.blocked" => "The app asks about: " + string.Join("; ", v.GetProperty("categories").EnumerateArray().Select(c => $"{c.GetProperty("label").GetString()} ({c.GetProperty("code").GetString()})")) + ".",
                "ims.active" => "Suppliers' records appear in IMS. No action counts as accepted, and GSTR-2B must be recomputed after a later change.",
                "ims.reverseChargeInIms" => v.GetProperty("included").GetBoolean() ? "Reverse charge invoices are in IMS." : "Reverse charge invoices are not in IMS.",
                "ims.creditNotePending" => v.GetProperty("allowed").GetBoolean() ? $"Allowed for {v.GetProperty("maxPeriods").GetInt32()} tax period(s)." : "Not allowed.",
                "ims.importGoods" => $"{(v.GetProperty("included").GetBoolean() ? "They are in IMS" : "They are not in IMS")}{(v.GetProperty("rejectAllowed").GetBoolean() ? "." : ", and cannot be rejected.")}",
                "invoice.number" => $"At most {v.GetProperty("maxLength").GetInt32()} characters.",
                "gst.rates" => $"Usual rates: {Rates(v.GetProperty("usual"))}%.{(v.GetProperty("check").GetArrayLength() > 0 ? $" The app asks a person to check {Rates(v.GetProperty("check"))}%." : "")}",
                "gstr1.consumerInvoice" => $"Listed one by one (Table 5) when the invoice is above {Show.Money(v.GetProperty("moreThan").GetDecimal())}. Smaller ones go into the totals of Table 7.",
                "gstr1.hsnDigits" => $"At least {v.GetProperty("digitsAbove").GetInt32()} digits when the turnover of the year before was above {Show.Money(v.GetProperty("turnoverAbove").GetDecimal())}, otherwise {v.GetProperty("digitsUpTo").GetInt32()}.",
                "gstr1.hsnTwoParts" => v.GetProperty("separate").GetBoolean() ? "One list for sales to registered buyers and one for sales to consumers." : "One list for all sales.",
                "gstr1.documents" => v.GetProperty("required").GetBoolean() ? "Table 13 must be filled, or the portal does not make the summary." : "Table 13 may be left empty.",
                "gstr1.blocked" => string.Join(" and ", new[] { v.GetProperty("previousGstr1").GetBoolean() ? "GSTR-1" : "", v.GetProperty("previousGstr3b").GetBoolean() ? "GSTR-3B" : "" }.Where(t => t.Length > 0)) + " of the period before.",
                "gstr1.lastDate" => $"{DayOf(v)} after the financial year of the invoice.",
                "gstr1.upload" => $"At most {v.GetProperty("maxMegabytes").GetInt32()} MB{(v.TryGetProperty("maxRows", out var rows) ? $" and {rows.GetInt32():N0} rows" : "")}. The app makes several files when there is more.",
                "gstr1.units" => string.Join(", ", v.GetProperty("codes").EnumerateObject().Select(u => $"{u.Name} ({u.Value.GetString()!.ToLowerInvariant()})")) + ".",
                _ => v.GetRawText(),
            };
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException) { return v.GetRawText(); }
    }

    private static string Nth(JsonElement v) { var d = v.GetProperty("day").GetInt32(); return d + (d is 11 or 12 or 13 ? "th" : (d % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" }); }
    private static string DayOf(JsonElement v) => new DateOnly(2000, v.GetProperty("month").GetInt32(), v.GetProperty("day").GetInt32()).ToString("d MMMM", System.Globalization.CultureInfo.InvariantCulture);
    private static string Rates(JsonElement v) => string.Join(", ", v.EnumerateArray().Select(r => r.GetDecimal().ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)));
    private static string StateNames(JsonElement v) => string.Join(", ", v.GetProperty("states").EnumerateArray().Select(s => States.Name(s.GetString()!)));
}
