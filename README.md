# GST Deck

A GST compliance app for a firm that handles monthly GST for many clients.
It runs on one office PC. Staff open it in a browser over the office network. It works without the internet.

It covers sales up to the GSTR-1 file, purchases and input tax credit (ITC), and a status board for all clients. GSTR-3B and client messages come later.

**It never signs in to the GST portal, files a return, asks for an OTP or sends anything to anyone.** People download files from the portal, and take every action there themselves.

## What it does

**Sales and GSTR-1**

1. Imports sales from TallyPrime XML, Excel or CSV, with control totals that show nothing was left out.
2. Finds what the portal would refuse, such as a wrong GSTIN, tax type or HSN code, and asks about what looks odd. Every correction has a name and a reason.
3. Compares the sales with the books and with the portal's e-invoices, so that nothing is missing and nothing is reported twice.
4. Sorts them into the GSTR-1 tables, monthly or quarterly, with the optional monthly file (IFF).
5. After a reviewer has approved the return, makes the file for the client's filing route: JSON for the **GST portal**, or entries for **TallyPrime**. [Filing routes](docs/FILING-ROUTES.md) describes both.
6. Compares the tax that the portal showed with the approval when the filing is recorded.

Neither file has been tried on the real portal or in a real TallyPrime yet. Start with a month that is already filed, and compare.

**Purchases and ITC**

1. Imports purchases from TallyPrime XML, Excel or CSV into one ITC register, with control totals that show no tax was lost.
2. Matches the books with the IMS file and suggests accept, reject or pending.
3. Matches the books with GSTR-2B and gives a reason for every result.
4. Lists what a person must decide: blocked credit, reverse charge, 180-day payment, time limit, duplicates and more.
5. Sends the month to a reviewer, who must write a remark on everything still open.
6. Makes an Excel workbook.

The **status board** shows, for every client and month, how far both parts are, what is due and what is filed.

**To show it to someone**, put the demo online. It has made-up data only and runs on a free host: [the steps](docs/DEPLOY.md).

## Run it with a ready-made package

Each successful run of the *CI* workflow on GitHub makes packages under **Actions > the run > Artifacts**. They need nothing else installed.

| Computer | Package |
|---|---|
| Windows | `gst-deck-win-x64` |
| Mac with an Apple chip | `gst-deck-osx-arm64` |
| Mac with an Intel chip | `gst-deck-osx-x64` |

**Windows**

1. Unzip the download, then extract the `.tar.gz` inside it to a folder such as `C:\GstDeck`. In that folder's terminal: `tar -xzf gst-deck-win-x64.tar.gz`.
2. Double-click `GstDeck.Web.exe`. The package is not signed, so Windows may ask first. Leave its window open while people work.
3. When Windows asks about the firewall, allow **private networks** only.

**Mac**

```
mkdir -p ~/GstDeck && tar -xzf gst-deck-osx-arm64.tar.gz -C ~/GstDeck
xattr -dr com.apple.quarantine ~/GstDeck    # the package is not signed by Apple
~/GstDeck/GstDeck.Web
```

## Run it from the source code

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Then, on Windows or Mac:

```
dotnet run --project src/GstDeck.Web -c Release
```

To make a package yourself, use `win-x64`, `osx-arm64` or `osx-x64`:

```
dotnet publish src/GstDeck.Web -c Release -r win-x64 --self-contained -o publish
```

## First start

1. On the office PC, open <http://localhost:5080>. The first page makes the admin. It opens on that PC only.
2. Add the staff under **Users**. Each person changes the first password when they sign in.
3. Set up the other PCs, as below.

To try it without real data, add a client with GSTIN `29ZZZZZ0001Z1ZL`, open **October 2026** and import the files in [`samples`](samples). They are made up. When asked, `CGST 9%` and `SGST 9%` are input tax. `expected.json` and `expected-sales.json` have the known answers.

## Other PCs

Other PCs open GST Deck over an encrypted connection (HTTPS). The app makes its own certificate, so this works without the internet. Each PC must trust that certificate once.

1. On the office PC, open **Admin > Office network**. It shows the address for other PCs and a **check code**.
2. On the other PC, open `http://NAME-OF-THE-PC:5080`. Until that PC is set up, this shows only the set-up page.
3. Choose **Download the certificate** and open the file.
   - **Windows**: Install Certificate > Current User > Place all certificates in the following store > Browse > **Trusted Root Certification Authorities** > Finish. Windows then shows a *Thumbprint*. Choose **Yes** only if it is the same as the check code.
   - **Mac**: add it to the **login** keychain. In Keychain Access, open the certificate named *GST Deck on …*. Compare the *SHA-1* fingerprint under Details with the check code. Then under Trust choose **Always Trust**.
4. Close the browser fully and open the page again. It goes on to `https://NAME-OF-THE-PC:5443`. Save that address as a bookmark.

If the name does not open, use the network address that the Office network page shows, such as `http://192.168.1.20:5080`. With many Windows PCs in a domain, the same file can be handed out by Group Policy.

The certificate works for this office PC only, not for other websites. If the PC gets a new name, make a new certificate on the same page and set up each PC again. A new network address needs nothing.

## Where the data is

| Computer | Folder |
|---|---|
| Windows | `%LOCALAPPDATA%\GstDeck` |
| Mac | `~/Library/Application Support/GstDeck` |

To use another folder, set `DataFolder` in `appsettings.json`, or start with `--DataFolder "D:\GstDeckData"`. The ports are under `Urls` in the same file. If staff use another name for this PC, add it under `OfficeNames` before the first start.

- **Do not put the data folder in OneDrive, Google Drive or on a network drive.** That can damage the database.
- One backup is made every day while the app runs. Keep a copy on another drive: a backup on the same PC is lost with the PC.
- Backups and the data folder hold client data and are not encrypted. Turn on BitLocker (Windows) or FileVault (Mac).
- Never open the app's ports to the internet. It is made for the office network. See [decisions](docs/DECISIONS.md#network).

## GST rules

Due dates, limits, rates and blocked credit are in [`rules/gst-rules.json`](rules/gst-rules.json), each with a start date, an end date and a source. An admin can load a new version under **Rules and due dates**. Rules marked *not confirmed* need a check by a GST professional.

## For developers

```
dotnet test
dotnet run --project tools/GstDeck.Samples                      # makes the sample files again
dotnet run --project tools/GstDeck.Samples -- demo out/demo     # makes the made-up firm of the online demo
docker build -t gst-deck-demo . && bash tools/check-demo.sh gst-deck-demo
```

| Folder | What is in it |
|---|---|
| `src/GstDeck.Core` | Rules, imports, matching, checks and GSTR-1. No database, no web |
| `src/GstDeck.Data` | Database, stored files, decisions, review, backup and Excel |
| `src/GstDeck.Web` | Screens and sign-in |
| `tools/GstDeck.Samples` | Makes the made-up sample files and the demo's made-up firm |
| `docs` | [Plan](docs/PLAN.md), [decisions](docs/DECISIONS.md), [filing routes for GSTR-1](docs/FILING-ROUTES.md) and [the online demo](docs/DEPLOY.md) |

Never put real client files in this repository.
