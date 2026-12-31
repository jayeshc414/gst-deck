# Filing routes for GSTR-1

Formats checked on 31 December 2026, for the sales stage.
Today the app has the setting for each client and the place where both routes plug in. It does not make a GSTR-1 file yet.

## The two routes

| | GST portal | TallyPrime |
|---|---|---|
| The app will make | The portal's own JSON file | An XML file with sales entries |
| A person then | Uploads it, checks the draft and files on the portal | Imports it into the client's TallyPrime, checks it and prepares GSTR-1 there |
| Why this format | The portal takes a file from other software if it has the portal's layout. The official offline tool runs only on Windows. | XML works in every TallyPrime release. Excel needs release 4.0, JSON needs 7.0. The app already reads Tally XML. |

- The app never signs in, files or sends anything on either route.
- The route does not limit what a client may send. Tally and Excel files can be imported on both.
- The route belongs to the client. The history records the route of every file made.

## Where they plug in

One class for each route and return, behind `IReturnFileMaker` in [`ReturnFiles.cs`](../src/GstDeck.Data/Services/ReturnFiles.cs), and one line in `Program.cs`. The app then:

- shows **Make the file** on the month's overview, for clients on that route;
- checks that the return is due in that period and that the person may make it;
- gives one file as it is, or several in a zip, in the order of use;
- writes to the history who made which file.

Tests plug a made-up maker into each route. Without one, the app says that the file comes later.

## GST portal: what the format asks for

- **Size**: at most 5 MB a file. Several files can be uploaded for one period. ([manual](https://tutorial.gst.gov.in/downloads/invoiceuploadofflineutility.pdf), questions 43 and 44)
- **Uploading again**: the same invoice replaces the earlier one. Summaries, such as HSN and advances, are replaced as a whole. In small consumer sales, a rate that was sent before and is now missing stays there. (manual, questions 33 and 35)
- **Invoice number**: up to 16 letters and digits, with `/` and `-` allowed. (manual, question 36)
- **Consumer sales to another state**: one by one above Rs 1 lakh, from August 2024. Before that, above Rs 2.5 lakh. (manual, table of worksheets)
- **HSN**: separate for business and consumer sales since May 2025. At least 6 digits if the yearly turnover is over Rs 5 crore, otherwise 4. The code must be in the portal's list. ([portal FAQ](https://tutorial.gst.gov.in/userguide/returns/GSTR_1.htm)) Do not cut an 8-digit code to 6.
- **Documents issued** (Table 13): needed as soon as there is any sale. (portal FAQ)
- **E-invoices**: the portal fills them in. If such an entry is changed, its e-invoice number is cleared, so our file must leave them alone. (portal FAQ)
- **Quarterly filers**: the first two months take only sales to registered buyers, their notes and amendments, and supplies under section 9(5). What was filed there is not repeated in the quarter's GSTR-1. (manual, questions 62, 63 and 65)
- **An upload is a draft** until a person files it. (portal FAQ)

The offline tool's workbook has 30 sheets. The manual shows the columns of each one.

## TallyPrime: what the format asks for

The latest release is [7.2.1](https://help.tallysolutions.com/release-notes-tallyprime-7-2-1/), of 18 December 2026.

- **Order**: ledgers and items first, then the sales entries. ([import](https://help.tallysolutions.com/import-data-from-xml-or-json/))
- **Entry**: dates as `YYYYMMDD`, and debit equal to credit. ([XML samples](https://help.tallysolutions.com/sample-xml/))
- **Fixed ID**: every entry needs its own. With the same ID on several entries, they overwrite each other. Without an ID, a second import doubles them. ([import FAQ](https://help.tallysolutions.com/tally-prime/import-data/import-data-faq/))
- **Invoice number**: if the voucher type numbers automatically, TallyPrime gives its own number and ours is lost. (import FAQ)
- **Buyer details**: without the registration type, GSTIN, state, place of supply and address, the sale is listed as uncertain and not as ready for GSTR-1. ([import from Excel](https://help.tallysolutions.com/getting-started-with-importing-data-into-tallyprime/))
- **Filing from there**: a person can file from TallyPrime, or export for the portal or the offline tool. With the JSON export, the HSN summary goes in separately. ([GSTR-1 report](https://help.tallysolutions.com/gstr-1-report/), [offline tool](https://help.tallysolutions.com/file-gstr-1-using-offline-tool/))

The file must hold only sales that are not in TallyPrime yet. Importing the whole register would count them twice.

## Not confirmed

| Point | Why | How to settle it |
|---|---|---|
| Portal: exact JSON layout in use now | The GST sites refuse automated reading | Download it by hand: [developer site](https://developer.gst.gov.in/apiportal/taxpayer/returns) > View API List > GSTR1 - Save GSTR1 data > Request Payload > Download Schema |
| Portal: newest offline tool | A search shows version 3.2.4 on the [official page](https://www.gst.gov.in/download/returns), which could not be read | Open the page |
| Portal: a file that the portal accepts | The app has no portal login | Upload one trial file by hand |
| TallyPrime: GST field names in a sales entry's XML | The official XML samples have none. The [JSON sample](https://help.tallysolutions.com/tally-prime-integration-using-json-1/) does. | Export one sales entry from TallyPrime |
| TallyPrime: second import with the same ID, and GSTR-1 after an import | Read in Tally's help, not tried | Try both in a test company |
| Changes to GSTR-1 from April 2027 | [Recommended](https://gstcouncil.gov.in/sites/default/files/2026-10/press_release.pdf) by the GST Council on 8 October 2026. Not law yet, and no layout is published | Check before the sales stage starts |

A [public project](https://github.com/SureshKumarMuvvala/india-gst-kit/pull/6) says a newer layout, 5.0, was published on 23 February 2026, while the offline tool still writes 4.1. This is second-hand. If it is true, the portal must be asked which one it takes.

## What the sales stage needs

**Both routes**

- Sales from Excel, CSV and Tally: buyer, GSTIN, number, date, value, place of supply, type of supply, rate, taxable value, tax, cess, HSN, unit and quantity.
- Also credit and debit notes, exports, advances, exempt sales, amendments, and the number series with cancelled invoices.
- For each client: turnover above or below Rs 5 crore, and whether the client makes e-invoices.
- Its own review. GSTR-1 is due on the 11th, before GSTR-2B is ready on the 14th.
- One real month of sales from each kind of client file, with the GSTR-1 that was filed for it. Kept out of this repository.

**GST portal**

- The official layout, the offline tool and its Excel template, downloaded by hand.
- The same month made in the offline tool, to compare with our file.
- One trial upload for a client who agrees.
- Splitting at 5 MB, and reading the portal's error file.

**TallyPrime**

- A list of which clients use TallyPrime, and which release.
- A test copy of one company, and one sales entry exported from it as XML.
- The ledger and item names each client uses, and how sales are numbered.
- Who imports the file: the firm or the client.
