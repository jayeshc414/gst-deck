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

## Rules not confirmed

These are marked in the app and in the rules file. A GST professional should check them.

1. Special low GST rates before 22 September 2025.
2. Special low GST rates after it, and which items still use 12% or 28%.
3. Section 17(5)(fa), on corporate social responsibility, and its start date.
4. The present wording of section 16(2)(aa).
5. The ITC time limit for years before 2021-22.

The 57th GST Council meeting (8 October 2026) recommended changes. They are not in the rules, because they are not yet law. A deadline extension announced after 31 December 2026 needs a new rules file.

## File formats not confirmed with real files

- **GSTR-2B and IMS JSON**: field names were checked against test data of the open-source [India Compliance](https://github.com/resilient-tech/india-compliance) project. No code was copied.
- **GSTR-2B and IMS Excel**: columns are found by words in their headings.
- **TallyPrime XML**: the reader was tested only with made-up files.

## Technology

- **.NET 10, Blazor Server, EF Core and SQLite**, as proposed. There was no strong reason to change.
- **SQL Server later**: the queries avoid SQLite-only features. It needs the provider line in `Program.cs`, new migrations, and its own backup service behind `IBackupService`. It has not been tried.
- Amounts are kept as exact decimals, never as floating point.
- Tally XML is read as a stream. A test reads 60,000 vouchers within a memory limit.
- **Before an app update changes the database, a copy of it is saved** and listed on the Backup page.

## Network

- **The app uses HTTP.** A certificate that every office PC trusts needs a choice by the firm. Until then, someone who can listen on the office network could read a password. Use a network that guests cannot join.
- Every page needs a sign-in. The first-setup page opens only on the PC itself.
- Five wrong passwords lock an account for 10 minutes. Passwords need at least 10 characters.
- Pages load nothing from other sites.

## Left for later

Sales and GSTR-1, client messages and reminders, then GSTR-3B and payment. [The plan](PLAN.md) shows the place kept for each.
