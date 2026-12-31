# GST Deck

A GST compliance app for a firm that handles monthly GST for many clients.
It runs on one office PC. Staff open it in a browser over the office network. It works without the internet.

Stage 1 covers purchases, input tax credit (ITC) and a status board for all clients.

**It never signs in to the GST portal, files a return, asks for an OTP or sends anything to anyone.** People download files from the portal, and take every action there themselves.

## What it does

1. Imports purchases from TallyPrime XML, Excel or CSV into one ITC register, with control totals that show no tax was lost.
2. Matches the books with the IMS file and suggests accept, reject or pending.
3. Matches the books with GSTR-2B and gives a reason for every result.
4. Lists what a person must decide: blocked credit, reverse charge, 180-day payment, time limit, duplicates and more.
5. Sends the month to a reviewer, who must write a remark on everything still open.
6. Makes an Excel workbook, and shows due dates and filings on the status board.

Each client also has a filing route for GSTR-1: GST portal or TallyPrime. The files for both come with the sales stage. They are not built yet.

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
3. Other PCs open `http://NAME-OF-THE-PC:5080`, or use its network address, such as `http://192.168.1.20:5080`.

To try it without real data, add a client with GSTIN `29ZZZZZ0001Z1ZL`, open **October 2026** and import the files in [`samples`](samples). They are made up. When asked, `CGST 9%` and `SGST 9%` are input tax.

## Where the data is

| Computer | Folder |
|---|---|
| Windows | `%LOCALAPPDATA%\GstDeck` |
| Mac | `~/Library/Application Support/GstDeck` |

To use another folder, set `DataFolder` in `appsettings.json`, or start with `--DataFolder "D:\GstDeckData"`. The port is under `Urls` in the same file.

- **Do not put the data folder in OneDrive, Google Drive or on a network drive.** That can damage the database.
- One backup is made every day while the app runs. Keep a copy on another drive: a backup on the same PC is lost with the PC.
- Backups and the data folder hold client data and are not encrypted. Turn on BitLocker (Windows) or FileVault (Mac).
- The app uses plain HTTP, so use it only on a network you trust, and never open its port to the internet. See [decisions](docs/DECISIONS.md#network).

## GST rules

Due dates, limits, rates and blocked credit are in [`rules/gst-rules.json`](rules/gst-rules.json), each with a start date, an end date and a source. An admin can load a new version under **Rules and due dates**. Rules marked *not confirmed* need a check by a GST professional.

## For developers

```
dotnet test
dotnet run --project tools/GstDeck.Samples      # makes the sample files again
```

| Folder | What is in it |
|---|---|
| `src/GstDeck.Core` | Rules, imports, matching and checks. No database, no web |
| `src/GstDeck.Data` | Database, stored files, decisions, review, backup and Excel |
| `src/GstDeck.Web` | Screens and sign-in |
| `tools/GstDeck.Samples` | Makes the made-up sample files |
| `docs` | [Plan](docs/PLAN.md), [decisions](docs/DECISIONS.md) and [filing routes for GSTR-1](docs/FILING-ROUTES.md) |

Never put real client files in this repository.
