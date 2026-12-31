using GstDeck.Core;

namespace GstDeck.Web;

/// <summary>The plain-language help shown on the screens. Kept in one place so that wording stays the same everywhere.</summary>
public static class Guide
{
    public static readonly IReadOnlyDictionary<string, string> Terms = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["ARN"] = "Application Reference Number. The 15-character number the GST portal gives when a return is filed. It is the proof of filing.",
        ["Control totals"] = "A check that no tax was lost. Tax read from the file must equal the tax in the register, plus what was left out on purpose, plus what is waiting for an answer.",
        ["Credit note"] = "A supplier's document that lowers an earlier invoice, for example when goods are returned. It reduces ITC. In the client's books it is usually a debit note.",
        ["Filing route"] = "How a client's GSTR-1 is prepared: with a file to upload to the GST portal, or with sales entries to import into TallyPrime. It is set for each client. A person always uploads, imports and files.",
        ["GSTIN"] = "The 15-character GST registration number. The last character is a check digit, so most typing mistakes can be caught.",
        ["GSTR-1"] = "The return in which a business reports its sales. A supplier's GSTR-1 is what feeds the client's IMS and GSTR-2B.",
        ["GSTR-2B"] = "A monthly statement on the GST portal that lists the ITC available from suppliers' returns. It is the main proof for claiming ITC.",
        ["GSTR-3B"] = "The return in which the client claims ITC and pays the tax.",
        ["IFF"] = "Invoice Furnishing Facility. Lets a quarterly filer report some sales invoices in the first two months of a quarter. It is optional.",
        ["IMS"] = "Invoice Management System on the GST portal. Suppliers' invoices arrive here, and the client can accept, reject or keep each one pending. No action counts as accepted.",
        ["ITC"] = "Input Tax Credit. GST paid on purchases, which the client can set off against GST on sales.",
        ["PMT-06"] = "The challan used by quarterly filers to pay tax for the first two months of a quarter.",
        ["Reverse charge"] = "The buyer, not the seller, pays the GST to the government. Also called RCM. The buyer may then claim it as ITC if it is eligible.",
        ["Rule 37A"] = "If a supplier does not file GSTR-3B by 30 September after the financial year, the ITC on that supply must be reversed by 30 November. It can be taken back once the supplier files.",
        ["Section 17(5)"] = "The list of purchases on which ITC is blocked, for example food and catering, or many motor vehicles, with some exceptions.",
        ["Taxable value"] = "The invoice amount before GST.",
    };

    /// <summary>The two ways to prepare a client's GSTR-1.</summary>
    public static readonly IReadOnlyList<(FilingRoute Route, string Say)> Routes =
    [
        (FilingRoute.GstPortal, "The app will make a file in the portal's own format. You upload it on the GST portal, check it and file there."),
        (FilingRoute.TallyPrime, "The app will make sales entries to import into the client's TallyPrime. You check them and prepare GSTR-1 there."),
    ];

    public sealed record Help(string Why, string Do);

    /// <summary>Why an exception matters and what to do about it.</summary>
    public static Help For(string code) => Exceptions.GetValueOrDefault(code) ?? new("This entry looks unusual.", "Check it against the invoice, then choose what fits.");

    private static readonly Dictionary<string, Help> Exceptions = new()
    {
        ["GSTIN_MISSING"] = new("Without the supplier's GSTIN the invoice cannot be tied to GSTR-2B, so the credit cannot be supported.", "Find the GSTIN on the invoice, add it in the books, and import again. If the supplier is not registered, there is no ITC."),
        ["GSTIN_INVALID"] = new("The number does not pass the GSTIN check, so a character was probably typed wrongly.", "Compare it with the invoice, correct it in the books, and import again."),
        ["GSTIN_OWN"] = new("The client's own GSTIN is entered in place of the supplier's.", "Correct the supplier in the books and import again."),
        ["MISSING_FIELD"] = new("An invoice must have these details to support a claim, and matching is weaker without them.", "Add them in the books and import again. For reverse charge from an unregistered supplier, use the self-invoice."),
        ["INVOICE_NUMBER"] = new("The number breaks the rules for a tax invoice number, so it was probably typed wrongly.", "Compare it with the invoice. Correct the books if needed."),
        ["DATE"] = new("The dates do not fit together, or the invoice belongs to a later period.", "Check the date on the invoice. If it belongs to a later month, do not claim it now."),
        ["TAX_TYPE"] = new("Supplies within a state carry CGST and SGST. Supplies between states carry IGST. The wrong type can block the credit.", "Check the invoice and the place of supply. If the supplier charged the wrong tax, ask for a corrected invoice."),
        ["OTHER_STATE_TAX"] = new("CGST and SGST of another state cannot normally be used by this registration.", "Usually do not claim. This is common for hotel stays in other states."),
        ["RATE_MISMATCH"] = new("The tax amount and the GST rate do not agree.", "Check the invoice. It may have exempt items, freight, or a wrong amount."),
        ["RATE_OLD"] = new("This rate was withdrawn for most items from 22 September 2025.", "Check the invoice date and the item. Ask the supplier if the rate is wrong."),
        ["RATE_UNUSUAL"] = new("The tax does not work out to a usual GST rate.", "Check the taxable value and tax against the invoice."),
        ["DUPLICATE"] = new("Claiming the same invoice twice gives extra credit that must be paid back with interest.", "Keep one entry. Remove the other from the books, or choose \"Do not claim\"."),
        ["UNBALANCED"] = new("Debit and credit in this Tally voucher do not agree, so part of it may be missing from the export.", "Open the voucher in Tally. If it is correct there, export the file again."),
        ["REVERSAL"] = new("This entry gives back credit taken earlier. It reduces ITC for the period.", "Confirm that the reversal is right and that the reason is in the books."),
        ["ADJUSTMENT_WITH_EXPENSE"] = new("This looks like a month-end entry, so it was left out of the register. It also has an expense line, which can mean a real reversal of ITC.", "Open the voucher in Tally and check which it is."),
        ["PROBABLE_MATCH"] = new("Books and GSTR-2B are very likely the same invoice, with a small difference in the number, date or paise.", "Look at the two sides. If they are the same invoice, claim it."),
        ["MISMATCH"] = new("The invoice is in both places, but an amount or another detail is different. You cannot claim more than GSTR-2B supports.", "Check the invoice. Correct the books, or ask the supplier to amend GSTR-1."),
        ["MISSING_IN_2B"] = new("The supplier has not reported this invoice, so the credit cannot be claimed yet.", "Ask the supplier to report it. It stays on the follow-up list and is matched again next month."),
        ["MISSING_IN_BOOKS"] = new("The supplier reported an invoice that the client has not entered.", "Ask the client if the goods or services were received. Enter it in the books, or reject it if it is not theirs."),
        ["S17_5"] = new("The law blocks ITC on some purchases, even with a proper invoice. The app only looked for a word, so it can be wrong.", "Check what was bought and what it was used for. Claim only if an exception applies."),
        ["REVERSE_CHARGE"] = new("The client must pay this tax in cash first. Only then can it be claimed.", "Check that it is paid in GSTR-3B, and that a self-invoice exists if the supplier is not registered."),
        ["UNPAID_180"] = new("If a supplier is not paid within 180 days of the invoice, the credit must be reversed, with interest where it applies.", "If it is paid, enter the payment date below. If not, reverse it. It can be taken back after payment."),
        ["RECLAIM_180"] = new("The credit was reversed because the invoice was unpaid. It is now paid.", "Take the credit back in GSTR-3B."),
        ["TIME_LIMIT"] = new("ITC for a financial year can be taken only up to 30 November after it ends, or the annual return if that is earlier.", "Do not claim, unless the credit was already taken in time."),
        ["TIME_LIMIT_NEAR"] = new("This is the last return in which the credit can be claimed, and the supplier has not reported it yet.", "Contact the supplier today."),
        ["ITC_NOT_AVAILABLE"] = new("GSTR-2B itself says that this credit cannot be used.", "Read the reason. Usually do not claim."),
        ["IMS_REJECTED"] = new("The invoice was rejected in IMS but is in the books.", "If it was rejected by mistake, change it in IMS and recompute GSTR-2B."),
        ["IMS_NOT_APPLIED"] = new("The action decided here is not visible in GSTR-2B.", "Take the action on the portal, recompute GSTR-2B, download it and import it again."),
        ["RULE_37A"] = new("The supplier has not filed GSTR-3B, so the portal asks for this credit to be reversed.", "Reverse it, and ask the supplier to file. It can be taken back later."),
    };
}
