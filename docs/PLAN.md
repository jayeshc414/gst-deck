# Plan: GST Deck

A GST compliance app for a firm that handles monthly GST for many clients.
One office PC runs it; staff open it in a browser.

| Stage | What | State |
|---|---|---|
| 1 | Purchases, ITC and the status board | Finished |
| 2 | Sales and GSTR-1, on both filing routes | Finished. Not yet tried on the real portal or in a real TallyPrime |
| 3 | Client messages and reminders | Not started |
| 4 | GSTR-3B and payment | Not started |

## Stage 1: milestones

| # | Milestone | Done when |
|---|---|---|
| 1 | **Foundation**: solution, database, login and roles, audit log, client list, backup and restore, CI | An admin can set up the app, add users and clients, back up and restore |
| 2 | **Rules and status board**: dated rules file, due dates, workspaces, filing with ARN | The board shows every client, what is pending and by when, using that month's rules |
| 3 | **Purchase import**: Excel/CSV with saved mapping, TallyPrime XML read as a stream, ledger classification, control totals | Totals prove nothing was left out; unclassified tax ledgers stop the review |
| 4 | **Portal import and matching**: GSTR-2B and IMS files, validation, matching with reasons | The sample set gives its known answers |
| 5 | **Decisions and review**: eligibility flags, IMS suggestions, decisions, reviewer approval | Nothing is decided without a person; open exceptions need a remark |
| 6 | **Exports, samples, documents**: Excel workbook, sample set, README, decisions | A new person can run it on Windows or Mac from the README |

Each milestone is tested and pushed before the next starts. All six are finished.

Added after them:

- A **filing route** on each client (GST portal or TallyPrime), and the export layer that both routes plug into.
- **HTTPS** on the office network, with a certificate that the app makes itself.
- An **online demo** with made-up data only. [Put the demo online](DEPLOY.md) has the steps.

## Stage 2: sales and GSTR-1

| # | Part | Done when |
|---|---|---|
| 1 | **Import** from Excel, CSV and Tally, by month, with the client's columns remembered | Control totals prove that nothing was left out |
| 2 | **Checks**: GSTIN, numbers, place of supply, tax type, rates, HSN, units, duplicates and missing numbers | The sample set gives its known answers |
| 3 | **Comparison** with the books and with the portal's e-invoices | Every difference has its reason, and no e-invoice is reported twice |
| 4 | **GSTR-1 tables** and the list of documents, monthly and quarterly, with the optional monthly file (IFF) | The totals are the ones worked out by hand |
| 5 | **Review**, then the file for the client's filing route | The file adds up to the approved return |
| 6 | **Filing record** with the portal's totals and the ARN | A difference needs a reason |

[Filing routes](FILING-ROUTES.md) describes both files and what is not confirmed.

## Order of work for one client and month

Sales come first, because GSTR-1 is due on the 11th:

1. Import the sales. Correct the problems, and answer the questions.
2. Compare them with the books, and with the e-invoices if the client makes them.
3. Send GSTR-1 for review. The reviewer approves, with a remark on every question still open.
4. Make the file for the portal or for TallyPrime. A person uploads or imports it, compares the totals and files.
5. Record the filing with its ARN and the tax that the portal showed.

Then the purchases:

1. Import purchases (Excel, CSV or Tally XML). Classify any unknown tax ledger.
2. Import the IMS file and match the books against it.
3. A person decides accept, reject or pending for each IMS record, then does it on the portal.
4. Recompute GSTR-2B on the portal, download it, import it and match again.
5. Decide the exceptions and eligibility flags.
6. Send for review. The reviewer approves, with a remark on every exception still open.
7. Record GSTR-3B with its ARN.

## Later, not now

| Stage | What | Place left for it |
|---|---|---|
| 3 | Client messages and reminders | Client contacts, pending list by due date, supplier follow-up list |
| 4 | GSTR-3B and payment | `ReturnType.Gstr3b`, decisions stored per document, dated rules file |

Stage 4 is last because the 57th GST Council meeting (8 October 2026) recommended changes to how
GSTR-3B is corrected, from the April 2027 return. They are recommendations, not yet law.
The same recommendations touch GSTR-1, so its layout has to be checked again before April 2027.

Not in this build: portal login, filing, OTP or any automatic sending.
