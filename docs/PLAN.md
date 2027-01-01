# Plan: GST Deck, stage 1

A GST compliance app for a firm that handles monthly GST for many clients.
Stage 1 covers purchases, ITC and the status board. One office PC runs it; staff open it in a browser.

## Milestones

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

## Order of work for one client and month

1. Import purchases (Excel, CSV or Tally XML). Classify any unknown tax ledger.
2. Import the IMS file and match the books against it.
3. A person decides accept, reject or pending for each IMS record, then does it on the portal.
4. Recompute GSTR-2B on the portal, download it, import it and match again.
5. Decide the exceptions and eligibility flags.
6. Send for review. The reviewer approves, with a remark on every exception still open.
7. Record GSTR-1 and GSTR-3B with their ARN.

## Later, not now

| Stage | What | Place left for it |
|---|---|---|
| 2 | Sales and GSTR-1, on both filing routes | The route of each client, `IReturnFileMaker` for each route's files, `ReturnType.Gstr1` file folder, filings and due dates |
| 3 | Client messages and reminders | Client contacts, pending list by due date, supplier follow-up list |
| 4 | GSTR-3B and payment | `ReturnType.Gstr3b`, decisions stored per document, dated rules file |

**Stage 2 makes GSTR-1 files for both routes**: the portal's JSON for clients on the GST portal route, and sales entries in XML for clients on the TallyPrime route. [Filing routes](FILING-ROUTES.md) has the format check, what could not be confirmed, and what each route needs before it starts.

**Stage 2 is under way.** These parts are finished and tested, but have no screens yet, so neither the app nor the demo shows them:

- Reading sales from Excel, CSV and Tally, with control totals.
- The checks, the GSTR-1 tables and the document numbers.
- The comparison with e-invoices and with the books.
- The review, and the filing record with the portal's totals.

Still to do: the files for both routes (the one for the portal is written but not tested), the sales screens, sample sales, and the sales part of the Excel workbook. After that, the demo gets sample sales too.

Stage 4 is last because the 57th GST Council meeting (8 October 2026) recommended changes to how
GSTR-3B is corrected, from the April 2027 return. They are recommendations, not yet law.
The same recommendations touch GSTR-1, so stage 2 must check them too.

Not in this build: portal login, filing, OTP or any automatic sending.
