using System.Text.RegularExpressions;

namespace GstDeck.Core.Imports.Tally;

public enum LedgerUse
{
    /// <summary>A person has to say what this ledger is.</summary>
    Unclassified,
    Input, ReverseCharge, Import,
    /// <summary>One ledger holds input and output tax; sales vouchers are left out.</summary>
    Both,
    Output,
    /// <summary>A person said it is not GST input or output.</summary>
    Ignore,
}

public enum TaxHead { Cgst, Sgst, Igst, Cess }

/// <param name="Rate">The full GST rate: 18 for "CGST 9%". Null when it must be worked out from each voucher.</param>
public sealed record LedgerClass(LedgerUse Use, TaxHead? Head, decimal? Rate, string Reason, bool ByPerson = false)
{
    public bool IsInput => Use is LedgerUse.Input or LedgerUse.ReverseCharge or LedgerUse.Import or LedgerUse.Both;
}

public static partial class LedgerRules
{
    /// <summary>What people read on the screens and in the history.</summary>
    public static string Name(LedgerUse u) => u switch { LedgerUse.Input => "Input tax", LedgerUse.Output => "Output tax", LedgerUse.Both => "Both in one ledger", LedgerUse.ReverseCharge => "Reverse charge input", LedgerUse.Import => "Import input", LedgerUse.Ignore => "Not GST", _ => "Not decided" };

    private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"gst.*(payable|adjust|set.?off|control|credit ledger|cash ledger)|electronic (credit|cash)|set.?off", I)] private static partial Regex ControlRx();
    [GeneratedRegex(@"output|out\s*put|payable|liabilit|\bsales?\b", I)] private static partial Regex OutputRx();
    [GeneratedRegex(@"\binput|\bitc\b|input tax|purchase", I)] private static partial Regex InputRx();
    [GeneratedRegex(@"\brcm\b|reverse.?charge", I)] private static partial Regex RcmRx();
    [GeneratedRegex(@"\bimport", I)] private static partial Regex ImportRx();
    [GeneratedRegex(@"\bround(ed|ing)?[ -]?(off)?\b", I)] private static partial Regex RoundRx();
    [GeneratedRegex(@"\bgst\b|\bcess\b", I)] private static partial Regex GstRx();
    [GeneratedRegex(@"\btds\b|\btcs\b|\bvat\b|\bcst\b|excise|service tax|professional tax|\bp\.? ?tax\b|\bpf\b|\besi\b|provident|income tax|customs duty|advance tax|deducted|collected at source", I)] private static partial Regex OtherTaxRx();
    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*%|@\s*(\d+(?:\.\d+)?)")] private static partial Regex PercentRx();
    [GeneratedRegex(@"(?<![\d.])(\d{1,2}(?:\.\d+)?)(?![\d.])")] private static partial Regex NumberRx();

    /// <summary>True for "under reverse charge", false for "Reverse charge: No" and "not under RCM".</summary>
    public static bool IsRcm(string s) => RcmRx().Matches(s).Any(m => !DeniedBeforeRx().IsMatch(s[..m.Index]) && !DeniedAfterRx().IsMatch(s[(m.Index + m.Length)..]));
    [GeneratedRegex(@"\b(not|non|without)\b(\W+(under|liable|subject|to|for|on|in|is|a|an|the|covered|by|attract\w*))*\W*$|(^|[,.;:(]\s*)no\W+$", I)] private static partial Regex DeniedBeforeRx();
    // "RCM no. 45" is a document number, so a "no" followed by a figure is not a denial.
    [GeneratedRegex(@"^\W*((is|applicable|supply|supplies)\W+)*(not\s+(applicable|attracted|applied|required|payable|leviable)|(no|n|nil|na|n\.a)\b(?!\W*\d))", I)] private static partial Regex DeniedAfterRx();
    public static bool IsControl(string s) => ControlRx().IsMatch(s);
    public static bool IsRoundOff(string s) => RoundRx().IsMatch(s);

    public static TaxHead? HeadOf(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("cgst") || n.Contains("central tax")) return TaxHead.Cgst;
        if (n.Contains("igst") || n.Contains("integrated tax")) return TaxHead.Igst;
        if (n.Contains("sgst") || n.Contains("utgst") || n.Contains("state tax")) return TaxHead.Sgst;
        return CessRx().IsMatch(n) ? TaxHead.Cess : null;
    }
    [GeneratedRegex(@"\bcess\b", I)] private static partial Regex CessRx();

    /// <summary>
    /// Null when the ledger has nothing to do with GST. Never guesses: when neither the name nor the group
    /// says input or output, the answer is <see cref="LedgerUse.Unclassified"/>.
    /// </summary>
    public static LedgerClass? Classify(string name, IReadOnlyList<string> groups, string dutyHead, IReadOnlyCollection<decimal> rates, LedgerClass? saved)
    {
        if (saved is not null) return saved with { ByPerson = true, Head = saved.Head ?? HeadOf(name), Rate = saved.Rate };
        var head = HeadOf(name) ?? HeadOf(dutyHead);
        var inDuties = groups.Contains("Duties & Taxes");
        if (head is null && !GstRx().IsMatch(name) && !(inDuties && !OtherTaxRx().IsMatch(name) && !RoundRx().IsMatch(name))) return null;
        // Only accounts under Duties & Taxes, or named after a GST head, can hold tax; "GST Consultancy" is an expense.
        if (head is null && !inDuties && !IsControl(name) && (groups.Contains("Indirect Expenses") || groups.Contains("Direct Expenses") || groups.Contains("Sundry Creditors") || groups.Contains("Sundry Debtors") || groups.Contains("Purchase Accounts") || groups.Contains("Sales Accounts"))) return null;
        if (IsControl(name) && !InputRx().IsMatch(name)) return new(LedgerUse.Output, head, null, "Named as a GST payable, control or set-off ledger");
        var groupText = string.Join(" ", groups);
        var (use, why) =
            OutputRx().IsMatch(name) ? (LedgerUse.Output, "Output tax, from its name") :
            InputRx().IsMatch(name) ? (LedgerUse.Input, "Input tax, from its name") :
            OutputRx().IsMatch(groupText) ? (LedgerUse.Output, "Output tax, from its group") :
            InputRx().IsMatch(groupText) ? (LedgerUse.Input, "Input tax, from its group") :
            (LedgerUse.Unclassified, "Neither the name nor the group says input or output");
        if (use == LedgerUse.Input && head is null) return new(LedgerUse.Unclassified, null, null, "Input tax, but it is not clear if it is CGST, SGST, IGST or cess");
        if (use == LedgerUse.Input && IsRcm(name)) use = LedgerUse.ReverseCharge;
        else if (use == LedgerUse.Input && ImportRx().IsMatch(name)) use = LedgerUse.Import;
        return new(use, head, head is { } h ? ReadRate(name, h, rates) : null, why);
    }

    /// <summary>"CGST 9%" is the half rate, so 18. "CGST 18%" can only mean the full 18.</summary>
    public static decimal? ReadRate(string name, TaxHead head, IReadOnlyCollection<decimal> rates)
    {
        if (head == TaxHead.Cess) return null;
        decimal r;
        var m = PercentRx().Match(name);
        if (m.Success) r = decimal.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        else
        {
            var c = NumberRx().Matches(name).Select(x => decimal.Parse(x.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).Where(x => x > 0 && (rates.Contains(x) || rates.Contains(x * 2))).ToList();
            if (c.Count != 1) return null;
            r = c[0];
        }
        if (r <= 0) return null;
        if (head == TaxHead.Igst) return r;
        return rates.Contains(r * 2) ? r * 2 : rates.Contains(r) ? r : r * 2;
    }
}
