# Decisions

What was chosen where the request left room, and why. Say so if one does not suit the firm.

## Order of work

- **IMS is matched first, then reviewed, then GSTR-2B is recomputed and matched again**, as asked. If the IMS step is skipped, the app says so but does not stop the month.
- **The app only suggests.** Nothing gets a decision by itself. If a person chooses something other than the suggestion, a remark is needed.
- **"Follow up" keeps an exception open.** The credit is held back, and the reviewer must write a remark on it.
- **A decision stays when files are imported again**, unless the amounts it was based on changed. Then it is asked again, and the history says so.

## Review

- The person who sent a month cannot approve it. A firm with one person can change this in Settings.
- A month cannot be sent while a ledger is unclassified, control totals do not agree, or GSTR-2B is not imported.
- An approved month is locked. Opening it again needs a reviewer and a reason.
- If an earlier month changes, later months ask to be matched again.

## Imports

- **A second import replaces the first**, unless the person chooses to add to it. Uploaded files are never deleted.
- **A tax ledger is classified by its name and group, never by a guess.** "CGST 9%" under Duties & Taxes is always asked. The answer is kept for the client.
- **Month-end adjustments are left out only when the entry credits the input ledger to move the balance.** If it also has an expense line, it is shown as an exception, because it may be a real reversal.
- **Orders, stock notes and provisional entries in Tally are not purchases.** Tally does not post them to any ledger. They stay out of the register, and the control totals say how many there were and how much GST they showed.
- **A purchase without tax raises no questions**, because no credit depends on it.
- **Nothing is corrected quietly.** A missing GSTIN stays missing. A supplier's credit note typed with plus amounts gives a warning.
- A GSTR-2B or IMS file of another client or month is refused.
- **One Tally company can hold several GSTINs.** Entries made under another one are left out, and the import says how many there were.

## Sales imports

- **The accounts of an entry decide if it is a sale, not its type.** Sales of old machines and service income often sit in journals or receipts.
- **Each invoice is split by GST rate and HSN code.** If the books do not say which item had which rate, the app takes the only split that fits the tax. If more than one fits, a person must say.
- **Credit notes are held as minus amounts**, however the file writes them.
- **A column or word that is not understood stops the import.** An unclear unit, HSN code or reason for "no tax" is asked once per client and then remembered.
- **Income without GST is asked about**, such as interest or rent, because it can be an exempt sale.
- A file can hold a whole quarter or year. Only the chosen month is taken, and the control totals show the rest as left out.

## GSTR-1

- **The imported file is never changed.** Corrections and saved answers are kept beside it and are put on top each time. If a new file says something else, the correction is not used and a person is told.
- **Some findings stop the return, others are questions.** A stop would be refused by the portal or give a wrong return, so it must be corrected or the document left out. A question needs "checked" and a remark.
- **A document left out comes back when its amounts change.**
- **Table 7 holds consumer sales net of their credit notes.** A note for a large consumer sale (Table 5) or an export is listed in Table 9B. If the size of the original invoice is not known, a person is asked.
- **Reverse charge sales show the tax worked out from the rate**, but it is not in the client's own tax.
- **The number lists (Table 13) come from the document numbers.** Numbers missing in a series count as cancelled until a person says otherwise. A jump of more than 50 starts a new series.
- **The optional monthly file (IFF) holds whole documents.** Exempt items on them wait for the quarter's return, because the monthly file has no table for them.
- **E-invoices are compared, not imported twice.** Only documents that the portal already has with the same details stay out of the file.
- **The books are compared by number**, then by a number written in another way, then by buyer, date and amounts. Each result says why.

- **A changed answer or a changed client is checked again at once**, in every month that is still open. Approved months stay as they were approved.

Not covered yet, and done on the portal:

- Corrections of earlier months (Tables 9A, 9C and 10).
- The 65% rate, IGST on sales within the state, and Table 15.
- The monthly limit for firms registered under Rule 14A or 14B. The portal [stops them](https://tutorial.gst.gov.in/userguide/returns/Creation_of_Outward_Supplies_Return_in_GSTR-1.htm) above Rs 2.5 lakh of tax on sales to registered buyers.

## Matching

- Beside the five results asked for, there is a sixth: **Not expected**. It is for entries that belong on one side only, such as an ITC reversal or reverse charge from an unregistered supplier.
- Probable matches allow Rs 1 of tax, Rs 1 of taxable value and 5 days. These are settings.
- An invoice missing in GSTR-2B is looked for again in every later month.
- An invoice booked twice is matched once. The spare entry is suggested as "Do not claim", and is not on the supplier follow-up list.

## Eligibility

- **Section 17(5)** is found by words in the ledger, supplier and narration. It will miss some purchases and flag some that are fine.
- **180 days**: imports and reverse charge are left out. The app knows only invoices that are in the app, so older unpaid invoices need a manual check. Part payment is not worked out.
- **Time limit**: bills of entry are left out, because section 16(4) speaks of invoices and debit notes. If the annual return was filed early, a person must check, since the app does not know that date.
- Due dates follow the tax period. Rates, blocked credit and time limits follow the invoice date.

## Filing routes

[Filing routes](FILING-ROUTES.md) has the sources, what each file holds and the open points.

- **Both routes are supported, and each client has one**: GST portal or TallyPrime. New clients, and clients from before this setting, start with the GST portal. A change is in the history.
- **The route says where GSTR-1 is prepared, not what the client may send.** It changes nothing in the purchase work.
- **GST portal: the app writes the portal's own JSON**, not the offline tool's Excel sheet, because the tool runs only on Windows.
- **TallyPrime: the app writes XML**, because every release can import it and the app already reads it.
- **A TallyPrime file holds only sales that are not in TallyPrime yet**, each with its own fixed ID, so that nothing is counted twice. That is why this route always needs a Tally export to compare with.
- **A person chooses each account in TallyPrime once.** The app suggests a name only when a single one fits.
- **What the app cannot write with all its details is listed for entry by hand**, with the reason. Half an entry would be worse than none.
- **GSTR-1 has its own review.** It is due on the 11th, before the purchase review can end. The same rules apply: the sender cannot approve, and an open question needs a remark.
- **A file comes only from the approved return**, and the app adds up its own file before anybody gets it.
- **The portal's tax is typed in when a filing is recorded.** If it differs from the approval, a reason is needed.
- **Filed sales are marked.** No later return can report them again.

## Rules not confirmed

These are marked in the app and in the rules file. A GST professional should check them.

1. Special low GST rates before 22 September 2025.
2. Special low GST rates after it, and which items still use 12% or 28%.
3. Section 17(5)(fa), on corporate social responsibility, and its start date.
4. The present wording of section 16(2)(aa).
5. The ITC time limit for years before 2021-22.
6. The portal's list of unit codes for the HSN summary. No official copy could be opened.

These readings of GSTR-1 also need a check. The official pages that could be read do not settle them:

1. Exports and SEZ sales of exempt goods are listed in Tables 6A and 6B at 0%, not in Table 8.
2. Table 7 always uses the type "Other than e-commerce". Sales through an operator are shown in Table 14.
3. The quarter's return repeats the HSN and document lists of the two monthly files.

Some changes recommended by the 57th GST Council meeting (8 October 2026) are law now. Notifications [04/2026](https://tutorial.gst.gov.in/einvoice/files/Notification_No._04_2026.pdf) and [05/2026](https://tutorial.gst.gov.in/einvoice/files/Notification_No._05_2026.pdf)-Central Tax were read, and they change no rule in the file. Rates of single items that changed from 1 November 2026 were not checked. The changes to GSTR-1, GSTR-3B and blocked credit are not law yet, so they are not in the rules.

**The app does not check e-invoices for purchases.** From 1 January 2027, clients who must make e-invoices also need one for reverse charge purchases from unregistered suppliers and for import of services.

A deadline extension announced after 31 December 2026 needs a new rules file.

## File formats not confirmed with real files

- **GSTR-2B and IMS JSON**: field names were checked against test data of the open-source [India Compliance](https://github.com/resilient-tech/india-compliance) project. No code was copied.
- **GSTR-2B and IMS Excel**: columns are found by words in their headings.
- **TallyPrime XML**: the reader was tested only with made-up files.

## Technology

- **.NET 10, Blazor Server, EF Core and SQLite**, as proposed. There was no strong reason to change.
- **SQL Server later**: the queries avoid SQLite-only features. It needs the provider line in `AppSetup.cs`, new migrations, and its own backup service behind `IBackupService`. It has not been tried.
- Amounts are kept as exact decimals, never as floating point.
- Tally XML is read as a stream. A test reads 60,000 vouchers within a memory limit.
- **Large clients**: a month with 20,000 sales was tried on a computer with four processor cores. The import took 8 seconds, a page opened in 1 second and the Excel working took 5 seconds, with about 700 MB of memory.
- **Before an app update changes the database, a copy of it is saved** and listed on the Backup page.

## Network

- **Other PCs can use the app only over HTTPS.** On plain HTTP they get the set-up page and nothing else, so a password cannot go unencrypted. The office PC itself can still use `http://localhost:5080`, because that never touches the network.
- **The app makes its own certificate.** A public certificate needs the internet and a public name, and the app must work without both. The price is one set-up step on each PC.
- **The certificate can sign only for this PC's names and private network addresses.** Even with a stolen key, nobody could use it to pretend to be the GST portal or a bank. The key is in the data folder, readable only by the user who runs the app on a Mac, and it is not in backups.
- **A person compares the check code.** The set-up page itself must come over plain HTTP, so someone on the network could swap the file. The code from the office PC shows that.
- Every page needs a sign-in. The first-setup page opens only on the PC itself.
- Five wrong passwords lock an account for 10 minutes. Passwords need at least 10 characters.
- Pages load nothing from other sites.

## Online demo

[Put the demo online](DEPLOY.md) has the steps.

- **Render's free plan in a container**, as asked. The same container runs on any other host.
- **Visitors use sample files and cannot upload their own.** A banner alone would not keep real client data out.
- **The made-up firm is prepared when the container is built**, by the app's own services. A start only copies it, so the demo wakes up quickly and always begins the same way.
- **One password for three roles.** The owner sets it on Render. Without a good one, the demo starts but nobody can sign in. No default password exists.
- **Wrong passwords slow down the visitor, not the account.** Everybody shares the accounts, so a lock would let one stranger shut out all others.
- **The demo's day stands still at 17 November 2026**, so that its due dates and stages always fit.

## Left for later

Client messages and reminders, then GSTR-3B and payment. [The plan](PLAN.md) shows the place kept for each.
