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
