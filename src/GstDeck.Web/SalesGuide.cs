namespace GstDeck.Web;

/// <summary>What each problem or question about sales means, in plain words.</summary>
public static class SalesGuide
{
    /// <param name="Title">A name for all findings of this kind.</param>
    public sealed record Help(string Title, string Why, string Do);

    public static Help For(string code) => All.GetValueOrDefault(code) ?? new("Something unusual", "This entry looks unusual.", "Check it against the invoice.");

    private const string Books = "Correct it here so that the return is right, and in the client's books too.";
    private static readonly Dictionary<string, Help> All = new()
    {
        // ---- these have to be corrected ----------------------------------
        ["GSTIN_INVALID"] = new("Buyer's GSTIN is not valid", "The portal refuses the invoice, and the buyer would get no credit.", "Compare it with the invoice. " + Books + " If the buyer has no GSTIN, clear the field."),
        ["GSTIN_OWN"] = new("Buyer's GSTIN is the client's own", "A business cannot sell to itself under one GSTIN.", "Enter the buyer's GSTIN. " + Books),
        ["GSTIN_NEEDED"] = new("This sale needs the buyer's GSTIN", "Sales to SEZ units, deemed exports and reverse charge sales are always reported with the buyer's GSTIN.", "Enter the GSTIN. If it is a normal sale, correct the supply type or the reverse charge."),
        ["NUMBER_MISSING"] = new("Document number is missing", "These sales are listed one by one, and the portal knows each one by its number.", "Take the number from the invoice."),
        ["NUMBER_BAD"] = new("Document number is not allowed", "The portal takes at most 16 letters, digits, hyphens and slashes.", "Take the number as it is printed on the invoice. If the invoice itself breaks the rule, tell the client, so that the next ones are right."),
        ["NUMBER_TWICE"] = new("Document number is used more than once", "A number can be used only once in a financial year. The portal keeps one document and overwrites the other.", "Look at both. Correct the wrong number, or leave one out if it was entered twice."),
        ["DATE_MISSING"] = new("Document date is missing", "The portal needs the date of each listed document.", "Take the date from the invoice."),
        ["DATE_AFTER"] = new("Dated after this return", "A sale is reported in the return of its own month.", "Correct the date if it is wrong. Otherwise leave it out here and report it in the later return."),
        ["PLACE_MISSING"] = new("Place of supply is missing", "The state decides which government gets the tax.", "Choose the state to which the goods or services went."),
        ["PLACE_UNKNOWN"] = new("Place that is not a state", "The app does not know which state this name belongs to.", "Choose the state once. The app remembers it for this client."),
        ["TAX_TYPE"] = new("Wrong type of tax", "A sale within the state has CGST and SGST. A sale to another state has IGST. The portal works this out from the place of supply and refuses the other type.", "Check the invoice. Correct the place of supply if that is wrong. If the wrong tax was charged, the client should give the buyer a corrected invoice."),
        ["TAX_MISSING"] = new("No tax on a taxable sale", "The sale is marked as taxable, but the invoice has no tax. The client would have to pay it.", "Check the invoice. Say why there is no tax, or have the invoice corrected in the books and import again."),
        ["TAX_NOT_EXPECTED"] = new("Tax on a sale without tax", "Tax that was charged must be reported and paid, but this kind of sale has none.", "Mark it as taxable if the tax is right. Otherwise have the invoice corrected in the books and import again."),
        ["KIND_MISSING"] = new("No tax, and the reason is not given", "GSTR-1 shows nil rated, exempt and non-GST sales in separate columns.", "Choose what it is. For an item or account, the app remembers it for this client."),
        ["RATE_UNKNOWN"] = new("Tax does not give a GST rate", "The return shows the tax by rate, and no rate fits this tax.", "Look at the invoice. If it has two rates or a charge without tax, have the rows split in the file and import again."),
        ["RATE_NEEDED"] = new("GST rate is missing", "The buyer pays the tax, but the return still has to show the rate.", "Enter the full GST rate of the goods or services."),
        ["RATE_WRONG"] = new("Not a GST rate", "The portal does not have this rate for the date of the invoice.", "Enter the rate that was charged."),
        ["SIGN"] = new("Plus and minus do not fit", "Only credit notes reduce sales. The portal takes plus amounts for invoices.", "Choose the right document type."),
        ["SIGN_MIXED"] = new("Plus and minus in one document", "The portal takes only plus amounts at each rate of a document.", "Have the document corrected in the books or the file, and import again."),
        ["DOC_MIXED"] = new("Rows of one document do not agree", "One document has one place of supply and one supply type.", "Correct them so that all rows say the same. If these are really two documents, one number is wrong."),
        ["HSN_MISSING"] = new("HSN code is missing", "The portal asks for the HSN or SAC code of everything sold to registered buyers.", "Enter the code once for the item. The app remembers it for this client."),
        ["HSN_INVALID"] = new("HSN code cannot be used", "The code is too short or not a code. How many digits are needed follows from the client's turnover.", "Enter the full code once for the item. The app remembers it for this client."),
        ["UNIT_UNKNOWN"] = new("Unit that the portal does not know", "The HSN summary takes only the portal's own unit codes.", "Choose the portal's unit that means the same. The app remembers it for this client."),
        ["ALREADY_REPORTED"] = new("Number that is already reported", "An earlier return of this year has this number. Reporting it again would count the sale twice.", "If it is the same sale, leave it out here. If one of the numbers is wrong, correct it."),
        ["TOO_LATE"] = new("The time to report this has passed", "A sale can be reported only up to 30 November after its financial year, or until the annual return is filed.", "Check the date. If it is right, leave it out and tell the reviewer."),
        ["OPERATOR"] = new("E-commerce operator's GSTIN", "These sales are reported by operator, so the GSTIN must be there and be right.", "Enter the operator's GSTIN from its statement."),
        ["LEDGER_HEAD"] = new("Tax account that is not clear", "The name does not say if the account is CGST, SGST, IGST or cess. Its tax is missing from the return.", "Say in the Import step what the account is."),

        // ---- a person looks at these -------------------------------------
        ["GSTIN_KNOWN"] = new("Buyer with a GSTIN elsewhere", "Without the GSTIN the buyer gets no credit for this sale and may complain.", "Check the invoice. Add the GSTIN if it has one. If the sale was for private use, confirm it."),
        ["LATE_DOC"] = new("Dated before this return", "A late sale can be reported now, but only once.", "Check on the portal that no earlier return has it, then confirm. Interest may be due on its tax."),
        ["PLACE_ASSUMED"] = new("Place of supply is not given", "The app took these sales as made within the state. A sale to another state needs IGST.", "Confirm it for sales over the counter. Otherwise add the state to the file and import again."),
        ["VALUE_MISMATCH"] = new("Invoice total does not agree", "Value and tax do not add up to the total of the invoice, so an amount may be missing.", "Look at the invoice. Rounding, TCS or a charge outside GST can explain it."),
        ["RATE_OLD"] = new("Old GST rate", "This rate was withdrawn for most goods and services.", "Check the date and the item. Correct the rate if it was charged wrongly."),
        ["TAX_MISMATCH"] = new("Tax does not agree with the rate", "The tax is not the rate times the value.", "Check the invoice. Correct the rate if it is wrong. If the amounts are wrong, have them corrected in the books and import again."),
        ["ROW_TWICE"] = new("The same row twice", "A copied row makes the sale and the tax too large.", "Check the invoice. If it is a copy, take it out of the file and import again."),
        ["HSN_MISSING_SMALL"] = new("HSN code is missing for consumer sales", "The portal gives a warning, but takes the return.", "Better enter the code once. The app remembers it for this client."),
        ["UNIT_MISSING"] = new("Goods without a unit or quantity", "The HSN summary will show them with the unit OTHERS or the quantity 0.", "Add the columns to the file if you can, and import again."),
        ["NOTE_ORIGINAL"] = new("Note to a consumer in another state", "The table depends on the size of the original invoice, not of the note.", "Look at the original invoice, and answer yes or no."),
        ["EXPORT_DETAILS"] = new("Shipping bill details are missing", "The return can be filed without them, but the refund needs them.", "Add the port code, shipping bill number and date if they are there. They can also be added later on the portal."),
        ["NUMBER_TWICE_SMALL"] = new("Consumer bill number twice", "Only totals are reported, but a number that is there twice may be a copy.", "Check if the sale was entered twice. If so, leave one out."),
        ["NUMBER_GAP"] = new("Numbers that are not in the sales", "A missing number can be a cancelled invoice, or a sale that nobody entered.", "Ask the client about them. Cancelled ones are counted in the list of documents. Add the missing sales."),
        ["NUMBER_UNKNOWN"] = new("Sales without a number", "The list of documents issued needs the first and last number of each series, also for bills to consumers.", "Ask the client for the numbers and add them to the list of documents in the GSTR-1 tables."),
        ["INCOME"] = new("Income without GST", "Interest and rent of a house are exempt sales and belong in GSTR-1. Other income may not be a sale at all.", "Say once what the account is. The app remembers it for this client."),
        ["FIX_LOOSE"] = new("A correction no longer fits", "The file changed after somebody corrected this document, so the correction is not used.", "Look at the document. Correct it again if it is still wrong, or take the old correction back."),
        ["SALE_AND_PURCHASE"] = new("Sales and purchases in one voucher", "The app cannot tell which tax belongs to the sale, so it was not taken in.", "Have the voucher split in Tally, and import again."),
        ["OUTPUT_OUTSIDE"] = new("Output tax without a sale", "Tax on an advance, on free goods or on a purchase return can belong in GSTR-1. The app did not take it in.", "Open the voucher in Tally. If it is a sale, have it corrected there and import again."),
        ["SALE_NEGATIVE"] = new("Minus sale taken as a credit note", "Only a credit note can reduce sales.", "Check that the buyer got a credit note with this number."),
        ["SALE_IN_JOURNAL"] = new("Sale entered in another voucher type", "Sales of old machines and similar are often entered as a journal. The app took it in.", "Check that an invoice was given, and that this is its number."),
        ["UNBALANCED"] = new("Voucher does not balance", "Debit and credit do not agree, so part of it may be missing from the export.", "Open the voucher in Tally. If it is right there, export again."),
        ["INPUT_IN_SALE"] = new("Input tax account used in a sale", "The tax was taken as output tax, but in the books it raises the credit.", "Have the voucher corrected in Tally."),
        ["CHARGE_NOT_TAXED"] = new("Charge or discount outside the tax", "Freight and packing are normally part of the taxable value. A discount after the tax does not reduce it.", "Check the invoice. If the tax should have been charged, have it corrected in the books."),
        ["BOOKS_DIFFER"] = new("Books and sales do not agree", "The same document has other details in the books.", "Look at the invoice to see which side is right. Correct the wrong one."),
        ["BOOKS_MISSING"] = new("Not in the books", "The sale will be in the return but not in the client's accounts.", "Ask the client. It may be entered in another month, or not at all."),
        ["BOOKS_ONLY"] = new("In the books, but not in the sales", "A sale may be missing from the return.", "Check the entry. If it is a sale of this period, add it to the sales file."),
        ["BOOKS_TOTAL"] = new("Totals do not agree with the books", "Something is missing on one side, or is in another period.", "Find the difference and explain it in the remark."),
        ["EINV_NOT_REMOVED"] = new("Cancelled e-invoice still in GSTR-1", "The portal could not take it out by itself, so the return would be too high.", "Delete its row in GSTR-1 on the portal."),
        ["EINV_CANCELLED"] = new("Sale with a cancelled e-invoice", "A cancelled e-invoice is no longer a valid invoice.", "Leave the sale out. If the sale is good, it needs a new invoice with a new number."),
        ["EINV_LEFT_OUT"] = new("Left out here, but the portal has it", "The portal has put the e-invoice in GSTR-1 by itself.", "Delete its row on the portal, or take the sale back in."),
        ["EINV_DIFFERS"] = new("The e-invoice has other details", "The buyer sees the e-invoice, and the portal has put it in GSTR-1 like that.", "Check which is right. Correct the sale here, or let the file replace what the portal has."),
        ["EINV_ONLY"] = new("E-invoice that is not in the sales", "The portal has a sale that the client did not give you.", "Ask the client, and add the sale to the file."),
        ["EINV_MISSING"] = new("No e-invoice for this sale", "This client must make e-invoices. Without one, the buyer may not get the credit.", "Ask the client to make it, and import the newer list."),
    };
}
