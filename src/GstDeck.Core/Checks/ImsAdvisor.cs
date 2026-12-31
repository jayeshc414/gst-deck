using GstDeck.Core.Matching;

namespace GstDeck.Core.Checks;

/// <summary>Suggests an IMS action for each IMS record. A person decides and takes the action on the portal.</summary>
public static class ImsAdvisor
{
    public const string PendingWarning = "Leaving it alone counts as accepted.";

    /// <summary>Which actions the portal allows for this record.</summary>
    public static ImsAction[] Allowed(PortalDocData p, DateOnly period, RuleBook rules)
    {
        var list = new List<ImsAction> { ImsAction.Accept };
        if (p.Kind != DocKind.BillOfEntry || rules.ImportGoods(period).RejectAllowed) list.Add(ImsAction.Reject);
        if (!p.PendingBlocked && (p.Kind != DocKind.CreditNote || rules.CreditNotePendingAllowed(period))) list.Add(ImsAction.Pending);
        return [.. list];
    }

    public static (ImsAction Action, string Reason) Suggest(MatchResult r, DateOnly period, RuleBook rules, string? alreadyClaimedIn)
    {
        var p = r.Portal ?? throw new ArgumentException("Only IMS records have an action.");
        var allowed = Allowed(p, period, rules);
        var note = p.Kind == DocKind.CreditNote;
        (ImsAction, string) Hold(string why) => allowed.Contains(ImsAction.Pending) ? (ImsAction.Pending, why + (note ? " A credit note can stay pending for one tax period only." : ""))
            : (ImsAction.NoAction, why + " Pending is not allowed for this record, so choose accept or reject after checking. " + PendingWarning);

        if (alreadyClaimedIn is not null && !p.IsAmendment && allowed.Contains(ImsAction.Reject))
            return (ImsAction.Reject, $"The same document was already matched in {alreadyClaimedIn}. Accepting it would give the credit twice.");
        return r.Category switch
        {
            MatchCategory.Exact => (ImsAction.Accept, "Agrees with books."),
            MatchCategory.Probable => (ImsAction.Accept, $"Agrees with books apart from small differences. {r.Reason}."),
            MatchCategory.ValueMismatch => Hold($"Does not agree with books. {r.Reason}. Ask the supplier to amend, or correct the books."),
            MatchCategory.MissingInBooks when note => Hold("Not in books. Check if the credit note is genuine. Rejecting it adds to the supplier's tax."),
            MatchCategory.MissingInBooks => Hold("Not in books. Enter it if the goods or services were received; reject it if it is not the client's."),
            _ => (ImsAction.NoAction, r.Reason),
        };
    }

    /// <summary>Checks that the recomputed GSTR-2B follows the decisions taken in IMS.</summary>
    public static List<Finding> CheckApplied(IEnumerable<(string Key, ImsAction Action, PortalDocData Doc)> decided, IReadOnlyList<PortalDocData> in2B)
    {
        var normal = in2B.Where(p => p.Bucket == PortalBucket.Normal).Select(BookDocs.KeyOf).ToHashSet();
        var all = new List<Finding>();
        foreach (var (key, action, d) in decided)
        {
            var there = normal.Contains(BookDocs.KeyOf(d));
            var why = action switch
            {
                ImsAction.Reject or ImsAction.Pending when there => $"It was decided to {(action == ImsAction.Reject ? "reject" : "keep pending")} this, but it is still in the available part of GSTR-2B. Take the action on the portal, recompute GSTR-2B and import it again.",
                ImsAction.Accept when !there && d.SupplierFiled != false => "It was accepted, but it is not in GSTR-2B. Recompute GSTR-2B, or check if the supplier filed after the cut-off date.",
                _ => null,
            };
            if (why is not null) all.Add(new("IMS_NOT_APPLIED", FindingGroup.Ims, $"IMS_NOT_APPLIED|{key}", "GSTR-2B does not follow the IMS decision", why, d.SupplierName, d.SupplierGstin, d.DocNo, d.DocDate, d.Kind == DocKind.CreditNote ? -d.Tax : d.Tax, $"{action}|{there}", Decision.None));
        }
        return all;
    }
}
