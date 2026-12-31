namespace GstDeck.Core.Checks;

public enum FindingGroup { Ledger, Validation, Match, Eligibility, Ims }

/// <summary>What a person decided. The app only ever suggests.</summary>
public enum Decision { None, Checked, Claim, DoNotClaim, Reverse, TakeBack, FollowUp }

/// <summary>Something a person has to look at.</summary>
/// <param name="Key">Stays the same when the data is imported again, so a decision is not lost.</param>
/// <param name="Fingerprint">The values the decision was based on. When they change, the decision is asked again.</param>
public sealed record Finding(string Code, FindingGroup Group, string Key, string Title, string Reason, string Party, string Gstin, string DocNo, DateOnly? Date, decimal Amount, string Fingerprint, Decision Suggested, long? LineId = null);

public static class Decisions
{
    public static string Label(Decision d) => d switch
    {
        Decision.Checked => "Checked, correct as it is", Decision.Claim => "Claim ITC", Decision.DoNotClaim => "Do not claim ITC", Decision.Reverse => "Reverse ITC",
        Decision.TakeBack => "Take back ITC", Decision.FollowUp => "Follow up; do not claim yet", _ => "Not decided",
    };

    /// <summary>The choices that make sense for a finding.</summary>
    public static Decision[] For(string code) => code switch
    {
        "S17_5" or "REVERSE_CHARGE" or "ITC_NOT_AVAILABLE" or "IMS_REJECTED" or "TIME_LIMIT" or "TIME_LIMIT_NEAR" => [Decision.Claim, Decision.DoNotClaim, Decision.FollowUp],
        "UNPAID_180" or "RULE_37A" => [Decision.Reverse, Decision.Claim, Decision.FollowUp],
        "RECLAIM_180" => [Decision.TakeBack, Decision.FollowUp],
        "MISSING_IN_2B" => [Decision.FollowUp, Decision.DoNotClaim],
        "MISSING_IN_BOOKS" => [Decision.FollowUp, Decision.DoNotClaim, Decision.Checked],
        "PROBABLE_MATCH" => [Decision.Claim, Decision.FollowUp, Decision.DoNotClaim],
        "MISMATCH" => [Decision.FollowUp, Decision.Claim, Decision.DoNotClaim],
        "DUPLICATE" => [Decision.DoNotClaim, Decision.Checked, Decision.FollowUp],
        _ => [Decision.Checked, Decision.FollowUp, Decision.DoNotClaim],
    };

    /// <summary>True when the decision keeps the credit out of this period's claim.</summary>
    public static bool Withholds(Decision d) => d is Decision.DoNotClaim or Decision.FollowUp or Decision.Reverse;
}
