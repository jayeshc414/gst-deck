using System.Text.RegularExpressions;
using GstDeck.Core.Matching;

namespace GstDeck.Core.Checks;

/// <summary>Points on which the law may limit a credit. Each one is a question for a person, with a suggestion.</summary>
public static class Eligibility
{
    /// <param name="lines">Register rows of this period.</param>
    /// <param name="earlier">Rows of earlier periods, for the 180-day check.</param>
    /// <param name="results">Current GSTR-2B match, or empty.</param>
    /// <param name="decidedBefore">Decisions of earlier periods by finding key, so the same question is not asked every month.</param>
    /// <param name="returnDue">Due date of this period's GSTR-3B.</param>
    public static List<Finding> Run(IReadOnlyList<BookLine> lines, IReadOnlyList<BookLine> earlier, IReadOnlyList<MatchResult> results,
        IReadOnlyDictionary<string, Decision> decidedBefore, TaxPeriod period, DateOnly returnDue, DateOnly nextReturnDue, RuleBook rules)
    {
        var all = new List<Finding>();
        Finding Of(string code, BookLine l, string title, string reason, Decision suggest, string key) => new(code, FindingGroup.Eligibility, key, title, reason,
            l.SupplierName, l.SupplierGstin, l.InvoiceNo.Length > 0 ? l.InvoiceNo : l.VoucherNo, l.InvoiceDate ?? l.VoucherDate, l.Tax, Validator.LinePrint(l), suggest, l.Id);

        foreach (var l in lines.Where(l => l.Tax > 0))
        {
            var on = l.InvoiceDate ?? l.VoucherDate ?? period.Start;
            var hay = $" {l.Ledgers} {l.Narration} {l.SupplierName} ";
            foreach (var c in rules.Blocked(on))
            {
                var word = c.Keywords.FirstOrDefault(k => Regex.IsMatch(hay, $@"(?<![A-Za-z]){Regex.Escape(k)}(?![A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
                if (word is null) continue;
                all.Add(Of("S17_5", l, $"May be blocked credit: section {c.Code}", $"{c.Label}. Found the word \"{word}\" in {(l.Ledgers.Contains(word, StringComparison.OrdinalIgnoreCase) ? $"ledger \"{l.Ledgers}\"" : "the narration or supplier name")}. The section has exceptions, so check the use.", Decision.DoNotClaim, $"S17_5|{Validator.LineKey(l)}"));
                break;
            }
            if (l.Nature == Nature.ReverseCharge)
                all.Add(Of("REVERSE_CHARGE", l, "Reverse charge", "The client pays this tax in cash in GSTR-3B, then may claim it. Check that the tax is paid and, for a supplier with no GSTIN, that a self-invoice exists.", Decision.Claim, $"REVERSE_CHARGE|{Validator.LineKey(l)}"));
        }

        // Time limit: this period's rows, and older ones that only now reached GSTR-2B.
        var waiting = results.Where(r => r.Category == MatchCategory.MissingInPortal).SelectMany(r => r.Book!.LineIds).ToHashSet();
        var late = results.Where(r => r is { Book.CarriedFrom.Length: > 0, Portal: not null }).SelectMany(r => r.Book!.LineIds).ToHashSet();
        foreach (var l in lines.Concat(earlier.Where(l => late.Contains(l.Id))).Where(l => l.Tax > 0 && l.InvoiceDate is not null && l.Nature is Nature.Normal || l.Tax > 0 && l.InvoiceDate is not null && l.Nature == Nature.ReverseCharge && l.SupplierGstin.Length > 0))
        {
            var (last, rule) = rules.ItcLastDate(l.InvoiceDate!.Value);
            if (returnDue > last)
                all.Add(Of("TIME_LIMIT", l, "ITC time limit has passed", $"Credit for {Fy.Label(l.InvoiceDate.Value)} invoices could be taken up to {last:dd MMM yyyy}, or the annual return if earlier. This return is due on {returnDue:dd MMM yyyy}.{(rule.Confirmed ? "" : " This older rule is not confirmed; check it.")}", Decision.DoNotClaim, $"TIME_LIMIT|{Validator.LineKey(l)}"));
            else if (nextReturnDue > last && waiting.Contains(l.Id))
                all.Add(Of("TIME_LIMIT_NEAR", l, "Last return in which this ITC can be taken", $"The limit for {Fy.Label(l.InvoiceDate.Value)} invoices is {last:dd MMM yyyy}, and this invoice is not in GSTR-2B yet. Contact the supplier now.", Decision.FollowUp, $"TIME_LIMIT_NEAR|{Validator.LineKey(l)}"));
        }

        // 180 days. One question per voucher and invoice, not per rate row.
        foreach (var g in lines.Concat(earlier).Where(l => l.Tax > 0 && l.InvoiceDate is not null && l.Nature != Nature.Import).GroupBy(l => (l.SupplierGstin, l.SupplierName, l.InvoiceNo, l.VoucherNo, l.VoucherDate, l.InvoiceDate)))
        {
            var l = g.First(); var tax = g.Sum(x => x.Tax);
            var (days, skipRcm) = rules.UnpaidRule(l.InvoiceDate!.Value);
            if (skipRcm && l.Nature == Nature.ReverseCharge) continue;
            var limit = l.InvoiceDate.Value.AddDays(days);
            if (limit > period.End) continue;
            var key = $"UNPAID_180|{l.SupplierGstin}|{l.SupplierName}|{DocNumber.Exact(l.InvoiceNo)}|{l.VoucherNo}|{l.InvoiceDate:yyyyMMdd}";
            var before = decidedBefore.GetValueOrDefault(key);
            if (l.PaymentDate is null || l.PaymentDate > period.End)
            {
                if (before is Decision.Reverse or Decision.Claim or Decision.Checked or Decision.DoNotClaim) continue;
                all.Add(Of("UNPAID_180", l, $"Not paid within {days} days", $"The invoice is dated {l.InvoiceDate:dd MMM yyyy}; {days} days ended on {limit:dd MMM yyyy} and no full payment is recorded. Reverse the credit in proportion to the unpaid part, with interest where it applies. It can be taken back once paid. If it is paid, enter the payment date.", Decision.Reverse, key)
                    with { Amount = tax, Fingerprint = Money.Key(tax) });
            }
            else if (before == Decision.Reverse && decidedBefore.GetValueOrDefault(key.Replace("UNPAID_180|", "RECLAIM_180|")) != Decision.TakeBack)
                all.Add(Of("RECLAIM_180", l, "Paid now: reversed ITC can be taken back", $"The credit was reversed because the invoice was unpaid after {days} days. It was paid on {l.PaymentDate:dd MMM yyyy}. The section 16(4) time limit does not apply to credit taken back.", Decision.TakeBack, key.Replace("UNPAID_180|", "RECLAIM_180|"))
                    with { Amount = tax, Fingerprint = $"{Money.Key(tax)}|{l.PaymentDate:yyyyMMdd}" });
        }
        return all;
    }

    /// <summary>Questions that come out of matching with GSTR-2B.</summary>
    public static List<Finding> FromMatch(IEnumerable<MatchResult> results)
    {
        var all = new List<Finding>();
        foreach (var r in results)
        {
            var (b, p) = (r.Book, r.Portal);
            var sign = p?.Kind == DocKind.CreditNote || p is null && b!.Class == DocClass.ReducesCredit ? -1 : 1;
            var print = $"{Money.Key(b?.Tax)}|{Money.Key(b?.Taxable)}|{b?.Date:yyyyMMdd}|{Money.Key(p?.Tax)}|{Money.Key(p?.Taxable)}|{p?.DocDate:yyyyMMdd}";
            void Add(string code, FindingGroup g, string title, string reason, Decision d) => all.Add(new(code, g, $"{code}|{r.Key}", title, reason,
                b?.Supplier is { Length: > 0 } s ? s : p?.SupplierName ?? "", p?.SupplierGstin is { Length: > 0 } pg ? pg : b?.Gstin ?? "", p?.DocNo ?? b!.DocNo, p?.DocDate ?? b?.Date, sign * (p?.Tax ?? b!.Tax), print, d, b?.LineIds.FirstOrDefault()));
            switch (r.Category)
            {
                case MatchCategory.Probable: Add("PROBABLE_MATCH", FindingGroup.Match, "Probable match: please confirm", r.Reason, Decision.Claim); break;
                case MatchCategory.ValueMismatch: Add("MISMATCH", FindingGroup.Match, "Books and GSTR-2B do not agree", r.Reason, Decision.FollowUp); break;
                case MatchCategory.MissingInPortal when b!.CarriedFrom.Length == 0 && b.PossibleDuplicate: Add("MISSING_IN_2B", FindingGroup.Match, "In books, not in GSTR-2B", r.Reason + ". Do not claim it twice.", Decision.DoNotClaim); break;
                case MatchCategory.MissingInPortal when b!.CarriedFrom.Length == 0: Add("MISSING_IN_2B", FindingGroup.Match, "In books, not in GSTR-2B", r.Reason + ". ITC cannot be claimed until the supplier reports it.", Decision.FollowUp); break;
                case MatchCategory.MissingInBooks when p!.Bucket == PortalBucket.Normal: Add("MISSING_IN_BOOKS", FindingGroup.Match, "In GSTR-2B, not in books", r.Reason, Decision.FollowUp); break;
            }
            if (p is null) continue;
            if (p.Bucket == PortalBucket.Reversal37A) Add("RULE_37A", FindingGroup.Eligibility, "Supplier has not filed GSTR-3B", "Rule 37A: the portal asks for this credit to be reversed. It can be taken back when the supplier files.", Decision.Reverse);
            else if (b is not null && p.Bucket == PortalBucket.Rejected) Add("IMS_REJECTED", FindingGroup.Eligibility, "Rejected in IMS but present in books", "The credit is not in the available part of GSTR-2B. If it was rejected by mistake, change the action in IMS and recompute GSTR-2B.", Decision.DoNotClaim);
            else if (b is not null && p.ItcAvailable == false) Add("ITC_NOT_AVAILABLE", FindingGroup.Eligibility, "GSTR-2B says ITC is not available", p.ItcReason.Length > 0 ? p.ItcReason + "." : "The file gives no reason.", Decision.DoNotClaim);
        }
        return all;
    }
}
