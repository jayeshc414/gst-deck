# Filing routes for GSTR-1

Each client has one route. It says where the firm prepares GSTR-1: on the **GST portal** or in **TallyPrime**. The app makes the file for it.

Formats checked on 31 December 2026. **No file has been tried on the real portal or in a real TallyPrime yet.** [Not confirmed](#not-confirmed) says how to settle that.

## The two routes

| | GST portal | TallyPrime |
|---|---|---|
| The app makes | The portal's own JSON file | XML with the sales that TallyPrime does not have yet |
| A person then | Uploads it, compares the totals and files there | Imports it, compares GSTR-1 in TallyPrime with the approval, and files from there |
| Comparison with the books | With a Tally export or with typed totals | Always with a Tally export, because the app has to know what is there already |
| Why this format | The portal takes a file from other software if it has the portal's layout. The official offline tool runs only on Windows. | XML works in every TallyPrime release. Excel needs release 4.0, JSON needs 7.0. The app already reads Tally XML. |

- The app never signs in, files or sends anything on either route.
- The route does not limit what a client may send. Tally and Excel files can be imported on both.
- **A file is made only from an approved return.** The app reads its own file back and adds it up. If that is not the approved return, nobody gets the file.
- The **File** step of each return shows what to do, and the totals that the portal must show.
- When the filing is recorded, the tax that the portal showed is compared with the approval. If it differs, a person must write why.
- The history records who made which file.

## GST portal

**In the file**, for GSTR-1 and for the optional monthly file (IFF):

- One by one: sales to registered buyers (Tables 4, 6B and 6C), large consumer sales to another state (5), exports (6A), and credit and debit notes (9B).
- As totals: other consumer sales (7), sales without tax (8), advances (11), HSN (12), documents issued (13) and sales through e-commerce operators (14).
- Not in it: sales that the portal already has from e-invoices with the same details. Sending them again would clear the e-invoice number there. The HSN list still counts them.

**What the portal asks for, and what the app does:**

| The portal | The app |
|---|---|
| Takes at most 5 MB and 10,000 rows in one upload, and several files for one month ([manual](https://tutorial.gst.gov.in/downloads/invoiceuploadofflineutility.pdf), questions 16, 17, 43 and 44) | Splits larger returns, with every summary whole in the last file |
| Replaces an invoice that is sent again, and replaces summaries such as HSN as a whole. A consumer rate that the new file lacks stays there (questions 18, 33 and 35) | The steps say to delete on the portal what the new file no longer has, and to compare the totals |
| Takes invoice numbers up to 16 letters and digits, with `/` and `-` (question 36) | Stops the return until the number is right |
| Wants consumer sales to another state one by one above Rs 1 lakh, and above Rs 2.5 lakh before August 2024 (table of worksheets) | Follows the limit of the month |
| Wants HSN separately for business and consumer sales since May 2025, with 6 digits above Rs 5 crore turnover and 4 below ([portal FAQ](https://tutorial.gst.gov.in/userguide/returns/GSTR_1.htm)) | Does so. The turnover band is a tick on the client's page |
| Wants the documents issued as soon as there is any sale (portal FAQ) | Works the series out from the numbers, and asks about each missing one |
| Takes only business sales in the first two months of a quarter, and never a sale twice (questions 62, 63 and 65) | Leaves the others for the quarter's return, and leaves out of it what was filed monthly |
| Shows a total liability without Table 14 and without reverse charge ([GSTR-1 manual](https://tutorial.gst.gov.in/userguide/returns/Creation_of_Outward_Supplies_Return_in_GSTR-1.htm)) | Shows the same total to compare |

On the portal, do not choose **IMPORT HSN DATA FROM E-INVOICES** after the upload. It [replaces the HSN list](https://tutorial.gst.gov.in/userguide/returns/Creation_of_Outward_Supplies_Return_in_GSTR-1.htm) that the file brought.

## TallyPrime

**In the files**: one entry for each sale or credit note that the client's Tally export lacks, and before them any new buyers. The steps are in the **File** step: import the masters first, then the transactions, each with **Alt+O**.

- **Nothing is written until a person has chosen every account**: sales, tax, round-off, and the one for cash sales. The names come from the client's Tally export. The app remembers them, and suggests one only when a single name fits.
- **Each entry has a fixed ID**, made from the client and the sale. TallyPrime doubles entries without one on a second import. ([import FAQ](https://help.tallysolutions.com/tally-prime/import-data/import-data-faq/))
- **Invoice numbers** are lost if the voucher type numbers by itself (import FAQ). The app warns, if the export shows that.
- **Stock items** are used only when TallyPrime has the same name, unit, HSN code and rate. Otherwise the entry has value and tax only, and the page says so.
- **Uncertain Transactions must be 0** in TallyPrime's GSTR-1. That is where it lists an entry with missing GST details.
- **Sales that TallyPrime has with other details** are listed to be corrected there, because GSTR-1 is then made from TallyPrime.
- **Entered by hand**, each with its reason: advances, exports, SEZ sales, deemed exports, sales through an operator, sales where the buyer pays the tax, and sales without a date or value.

From TallyPrime, a person [files directly or exports](https://help.tallysolutions.com/gstr-1-report/) for the portal. Other sources: [XML samples](https://help.tallysolutions.com/sample-xml/), [import](https://help.tallysolutions.com/import-data-from-xml-or-json/), [release notes](https://help.tallysolutions.com/release-notes-tallyprime-7-2-1/) of the latest release, 7.2.1.

## Not confirmed

| Point | Why | How to settle it |
|---|---|---|
| Portal: field names and layout of the JSON | The GST sites refuse automated reading. The names were compared with the open-source [India Compliance](https://github.com/resilient-tech/india-compliance) project, without copying code | Download it by hand: [developer site](https://developer.gst.gov.in/apiportal/taxpayer/returns) > View API List > GSTR1 - Save GSTR1 data > Request Payload > Download Schema |
| Portal: a file that it accepts | The app has no portal login | Upload the file of one real month. It is only a draft, and the portal says what it refuses |
| Portal: headings of its e-invoice list | The help pages describe the list without showing it | Import one real list. If the app does not find what it needs in it, it says so and takes nothing in |
| TallyPrime: HSN, rate and taxability in an entry's XML | The official XML samples have no GST fields. The [JSON sample](https://help.tallysolutions.com/tally-prime-integration-using-json-1/) has | Export one sales entry from TallyPrime |
| TallyPrime: an import, a second import, and GSTR-1 after it | Read in Tally's help, not tried | Import one file into a copy of a company |
| TallyPrime: a company with several GSTINs | The entry names only the client's own GSTIN | Try it in a copy |
| Changes to GSTR-1 from April 2027 | [Recommended](https://gstcouncil.gov.in/sites/default/files/2026-10/press_release.pdf) by the GST Council on 8 October 2026. Not law yet, and no layout is published | Check again in March 2027 |

A [public project](https://github.com/SureshKumarMuvvala/india-gst-kit/pull/6) says a newer layout, 5.0, was published on 23 February 2026, while the offline tool still writes 4.1. This is second-hand. If the portal refuses a file, look at this first.

## Before the first real filing

1. Take one month that is already filed, for one client of each route. Import its sales, and compare the app's totals with the GSTR-1 that was filed. Keep these files out of this repository.
2. On each client's page, set the route, the turnover band, and whether it makes e-invoices.
3. For the portal: make the file of that month, and have a GST professional look at it next to the official layout.
4. For TallyPrime: import the file into a copy of the company. Decide who does the import, the firm or the client.

## For developers

A route plugs in with one class for each return, behind `IReturnFileMaker` in [`ReturnFiles.cs`](../src/GstDeck.Data/Services/ReturnFiles.cs): [`PortalSalesFile.cs`](../src/GstDeck.Data/Services/PortalSalesFile.cs) and [`TallySalesFile.cs`](../src/GstDeck.Data/Services/TallySalesFile.cs), registered in `AppSetup.cs`. It gets only the approved return. GSTR-3B can plug in the same way.
