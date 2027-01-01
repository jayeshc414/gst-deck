using System.Globalization;
using ClosedXML.Excel;
using GstDeck.Core;
using GstDeck.Core.Checks;
using GstDeck.Data;
using GstDeck.Data.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Doc = GstDeck.Samples.SampleSet.Doc;

namespace GstDeck.Samples;

/// <summary>
/// The ready-made data of the online demo: made-up clients at different points of a month. The work goes through the app's
/// own services, so the history, the totals and the matching are as real as in the office.
/// </summary>
public static class DemoSet
{
    /// <summary>Three days before GSTR-3B for October is due, so there is something to do.</summary>
    public static readonly DateTime Now = new(2026, 11, 17, 10, 0, 0);
    private static readonly DateOnly Sep = new(2026, 9, 1), Oct = new(2026, 10, 1);

    /// <summary>How far a client's month has come.</summary>
    private enum Upto { Received, Ims, Exceptions, InReview, Approved, Filed }
    private sealed record Supplier(string Name, string State, decimal Rate, string Ledger, decimal About, string Prefix) { public string Gstin = ""; }
    /// <param name="Second">Handled by the second person.</param>
    /// <param name="Now">How far October has come.</param>
    private sealed record Firm(string Name, string State, FilingRoute Route, bool Second, Upto Now, string Contact, string Trade, Supplier[] Suppliers) { public string Gstin = ""; }
    private sealed record Booked(DateOnly Date, string Type, string No, Supplier From, string Invoice, DateOnly InvoiceDate, decimal Taxable, decimal Tax, string Narration = "", bool Rcm = false);

    private static readonly Firm[] Firms =
    [
        new("Sample Textiles", "27", FilingRoute.GstPortal, false, Upto.Filed, "Ms Sample, accounts", "cloth", [new("Sample Yarn House", "24", 5, "Yarn Purchase", 84000, "SYH/"), new("Sample Cotton Traders", "36", 5, "Cotton Purchase", 126000, "CT-"), new("Sample Dye Works", "27", 18, "Dyeing Charges", 38000, "DW/26-27/"), new("Sample Packing Co", "27", 18, "Packing Material", 14500, "PK"), new("Sample Office Needs", "27", 18, "Office Expenses", 6200, "ON-")]),
        new("Sample Electricals", "29", FilingRoute.TallyPrime, true, Upto.InReview, "Mr Sample, owner", "switches", [new("Sample Copper Wires", "27", 18, "Wire Purchase", 145000, "MH/"), new("Sample Switchgear", "29", 18, "Goods Purchase", 92000, "SG/26-27/"), new("Sample Lighting", "29", 18, "Goods Purchase", 48000, "L-"), new("Sample Plastics", "33", 18, "Goods Purchase", 27000, "TN-"), new("Sample Tools", "29", 18, "Consumables", 8800, "T/")]),
        new("Sample Foods", "33", FilingRoute.GstPortal, false, Upto.Exceptions, "Ms Sample, manager", "snacks", [new("Sample Flour Mills", "33", 5, "Raw Material Purchase", 72000, "FM/"), new("Sample Spices", "32", 5, "Raw Material Purchase", 41000, "KL-"), new("Sample Oils", "33", 5, "Raw Material Purchase", 98000, "OIL/26-27/"), new("Sample Cartons", "33", 5, "Packing Material", 23000, "C-"), new("Sample Cold Store", "33", 18, "Storage Charges", 16500, "CS/")]),
        new("Sample Auto Parts", "06", FilingRoute.TallyPrime, true, Upto.Ims, "Mr Sample, accounts", "parts", [new("Sample Bearings", "07", 18, "Goods Purchase", 68000, "DL/"), new("Sample Castings", "06", 18, "Raw Material Purchase", 154000, "CA-"), new("Sample Rubber", "08", 18, "Raw Material Purchase", 57000, "RJ/26-27/"), new("Sample Paints", "06", 18, "Consumables", 12800, "P"), new("Sample Fasteners", "06", 18, "Goods Purchase", 21500, "F/")]),
        new("Sample Pharma", "24", FilingRoute.GstPortal, false, Upto.Approved, "Ms Sample, finance", "medicine", [new("Sample Chemicals", "24", 18, "Raw Material Purchase", 188000, "CH/"), new("Sample Glass Vials", "24", 18, "Packing Material", 64000, "GV-"), new("Sample Testing Lab", "27", 18, "Testing Charges", 22000, "LAB/26-27/"), new("Sample Labels", "24", 18, "Packing Material", 9400, "LB"), new("Sample Couriers", "24", 18, "Courier Charges", 5300, "CO/")]),
        new("Sample Builders", "36", FilingRoute.GstPortal, true, Upto.Received, "Mr Sample, site office", "flats", [new("Sample Cement", "36", 18, "Material Purchase", 210000, "CE/"), new("Sample Steel", "29", 18, "Material Purchase", 325000, "KA-"), new("Sample Machine Hire", "36", 18, "Equipment Hire", 47000, "MH/26-27/"), new("Sample Sanitary Ware", "36", 18, "Material Purchase", 58000, "SW"), new("Sample Safety Gear", "36", 5, "Site Expenses", 7600, "SF/")]),
    ];

    /// <param name="folder">Gets the database, the stored files, the sample files and demo.json.</param>
    /// <param name="samples">The sample files of this repository.</param>
    public static async Task MakeAsync(string folder, string rulesFile, string samples)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw new IOException($"{folder} is not empty.");
        var paths = new DataPaths(folder); paths.Create();
        var s = new ServiceCollection(); s.AddLogging(); s.AddGstDeck(paths);
        await using var sp = s.BuildServiceProvider();
        try { await new Maker(sp, folder, samples).RunAsync(rulesFile); }
        finally { Clock.MoveTo(null); SqliteConnection.ClearAllPools(); }
        foreach (var d in new[] { paths.Backups, paths.Keys, paths.Temp }) Directory.Delete(d, true);
    }

    private sealed class Maker(IServiceProvider sp, string folder, string samples)
    {
        private readonly ClientService clients = sp.GetRequiredService<ClientService>(); private readonly WorkService works = sp.GetRequiredService<WorkService>();
        private readonly ImportService imports = sp.GetRequiredService<ImportService>(); private readonly ReconService recon = sp.GetRequiredService<ReconService>();
        private readonly List<DemoFile> files = []; private readonly List<(DateTime At, Func<Task> Do)> plan = []; private readonly Dictionary<(string Name, DateOnly Month), int> work = [];
        private Actor admin = null!, staff = null!, second = null!, reviewer = null!; private int arn = 1048213;

        /// <summary>Puts a step on the calendar. All steps are done in order of time, so the history reads like a real one.</summary>
        private void On(DateOnly day, int hour, int minute, Func<Task> step) => plan.Add((day.ToDateTime(new TimeOnly(hour, minute)), step));

        public async Task RunAsync(string rulesFile)
        {
            Clock.MoveTo(new DateTime(2026, 8, 3, 9, 30, 0));
            await AppSetup.PrepareAsync(sp, rulesFile);
            // No passwords here: the site sets the one that its owner chose, each time it starts.
            admin = await PersonAsync("admin", "Demo Admin", Roles.Admin); staff = await PersonAsync("staff", "Demo Staff", Roles.Staff); reviewer = await PersonAsync("reviewer", "Demo Reviewer", Roles.Reviewer);
            second = await PersonAsync("staff2", "Second Staff", Roles.Staff);

            var one = await ClientAsync("Sample Traders", SampleSet.Client, FilerType.Monthly, FilingRoute.TallyPrime, staff, "Mr Sample, owner", "Sells steel and tools. Sends a Tally export every month.");
            Offer(SampleSet.Client, "2026-10", FileKind.TallyXml, "tally-2026-10.xml"); Offer(SampleSet.Client, "2026-10", FileKind.PurchaseSheet, "purchases-2026-10.xlsx"); Offer(SampleSet.Client, "2026-10", FileKind.Ims, "ims-2026-10.json");
            Offer(SampleSet.Client, "2026-10", FileKind.Gstr2b, "gstr2b-2026-10.json"); Offer(SampleSet.Client, "2026-10", FileKind.Gstr2b, "gstr2b-2026-10.xlsx");
            On(new(2026, 11, 10), 16, 5, () => FileAsync(one, ReturnType.Gstr1, Oct, new(2026, 11, 10), "29", staff));
            On(new(2026, 11, 16), 17, 45, async () => work[("Sample Traders", Oct)] = await works.OpenAsync(one, Oct, staff));

            for (var i = 0; i < Firms.Length; i++)
            {
                var f = Firms[i]; f.Gstin = SampleSet.MadeUp(f.State, 11 + i); for (var k = 0; k < f.Suppliers.Length; k++) f.Suppliers[k].Gstin = SampleSet.MadeUp(f.Suppliers[k].State, (11 + i) * 100 + k + 1);
                var id = await ClientAsync(f.Name, f.Gstin, FilerType.Monthly, f.Route, f.Second ? second : staff, f.Contact, $"Sells {f.Trade}. Sends an Excel purchase register every month.");
                Month(f, id, i, Sep, Upto.Filed); Month(f, id, i, Oct, f.Now);
            }
            Quarter(await ClientAsync("Sample Stationers", SampleSet.Quarterly, FilerType.Quarterly, FilingRoute.GstPortal, second, "Ms Sample, owner", "Files every quarter and pays by challan in between."));

            foreach (var (at, step) in plan.OrderBy(p => p.At)) { if (at > Now) throw new InvalidOperationException($"{at:g} is after the demo's day."); Clock.MoveTo(at); await step(); }

            string Page(string name) => $"/work/{work[(name, Oct)]}";
            new Demo
            {
                Day = DateOnly.FromDateTime(Now), Files = files,
                Try =
                [
                    new("Do a month from the start", "Nothing is imported for Sample Traders yet. Use the sample files and follow the steps.", "Start as staff", "staff", Page("Sample Traders")),
                    new("Decide what does not match", "Sample Foods has invoices that differ from GSTR-2B. Each one says why and what to do.", "Decide as staff", "staff", Page("Sample Foods") + "/exceptions"),
                    new("Approve a month", "Sample Electricals is waiting for a reviewer, who writes a remark on what is still open.", "Review as reviewer", "reviewer", Page("Sample Electricals") + "/review"),
                    new("See a finished month", "Sample Textiles is approved and filed. Look at the register and download the Excel workbook.", "Open as reviewer", "reviewer", Page("Sample Textiles") + "/review"),
                ],
            }.Save(folder);

            // One file, so that it can be copied.
            await using var db = await sp.GetRequiredService<IDbContextFactory<AppDb>>().CreateDbContextAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE)");
        }

        private async Task<Actor> PersonAsync(string user, string name, string role)
        {
            await using var scope = sp.CreateAsyncScope(); var um = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var u = new AppUser { UserName = user, DisplayName = name };
            UserService.Check(await um.CreateAsync(u)); UserService.Check(await um.AddToRoleAsync(u, role));
            await sp.GetRequiredService<UserService>().LogAsync(Actor.System, "User added", $"{name} ({user}), {role}");
            return new(u.Id, name, [role]);
        }

        private async Task<int> ClientAsync(string name, string gstin, FilerType filer, FilingRoute route, Actor by, string contact, string notes)
        {
            var c = contact.Split(", ");
            return await clients.SaveAsync(new() { Name = name, Gstin = gstin, Filer = filer, FilingRoute = route, AssignedToId = by.Id, Notes = notes, Contacts = [new() { Name = c[0], Role = c[1], Phone = "00000 00000", Email = $"accounts@{name.ToLowerInvariant().Replace(' ', '-')}.example" }] }, admin);
        }

        // ---- a month of one client ---------------------------------------
        private void Month(Firm f, int client, int i, DateOnly month, Upto upto)
        {
            var by = f.Second ? second : staff; var next = month.AddMonths(1); DateOnly Day(int day) => new(next.Year, next.Month, day);
            var key = month.ToString("yyyy-MM"); var label = month.ToString("MMMM yyyy", CultureInfo.InvariantCulture); var ret = month.ToString("MMyyyy"); var (book, portal) = Documents(f, month);
            var made = Path.Combine(folder, "samples", $"{f.Gstin}-{key}"); Directory.CreateDirectory(made); string New(FileKind kind, string file) { file = Path.Combine(made, file); Offer(f.Gstin, key, kind, file); return file; }
            Register(New(FileKind.PurchaseSheet, $"Purchase register {label}.xlsx"), f, label, book);
            File.WriteAllText(New(FileKind.Ims, $"IMS {label}.json"), SampleSet.Json(SampleSet.Ims(f.Gstin, ret, portal.Where(d => d.InIms), false)));
            File.WriteAllText(New(FileKind.Gstr2b, $"GSTR-2B {label}.json"), SampleSet.Json(SampleSet.Wrap(f.Gstin, ret, $"14-{next:MM-yyyy}", portal, false)));

            var w = 0; Task<int> Store(FileKind kind) => StoreAsync(w, kind, by, key, f.Gstin);
            On(Day(2 + i % 3), 10, 12 + i * 7, async () => { work[(f.Name, month)] = w = await works.OpenAsync(client, month, by); await works.SetDataReceivedAsync(w, Clock.Today, by); });
            if (upto == Upto.Received) return; // and GSTR-1 is late
            On(Day(5 + i % 3), 11, 3 + i * 8, async () => { var file = await Store(FileKind.PurchaseSheet); await imports.ImportSheetAsync(file, (await imports.PreviewSheetAsync(file)).Suggested, false, by); });
            On(Day(9 + i % 3), 15, 4 + i * 9, () => FileAsync(client, ReturnType.Gstr1, month, Clock.Today, f.State, by));
            On(Day(12), 10, 5 + i * 9, async () => await imports.ImportPortalAsync(await Store(FileKind.Ims), by));
            if (upto == Upto.Ims) return;
            On(Day(12), 12, 4 + i * 9, () => ImsAsync(w, by)); On(Day(12), 15, 2 + i * 9, () => works.SetImsDoneAsync(w, true, by));
            On(Day(14), 10, 6 + i * 9, async () => await imports.ImportPortalAsync(await Store(FileKind.Gstr2b), by));
            On(Day(14), 12, 3 + i * 9, () => DecideAsync(w, by, upto == Upto.Exceptions ? 4 : 0));
            if (upto == Upto.Exceptions) return;
            On(Day(14), 16, 1 + i * 9, () => works.SubmitAsync(w, by));
            if (upto == Upto.InReview) return;
            On(Day(16), 10, 2 + i * 9, () => ApproveAsync(w));
            if (upto == Upto.Approved) return;
            On(Day(16), 16, 5 + i * 9, () => FileAsync(client, ReturnType.Gstr3b, month, Clock.Today, f.State, by));
        }

        private void Quarter(int client)
        {
            const string Key = "2026-07_2026-09"; var w = 0;
            Offer(SampleSet.Quarterly, Key, FileKind.PurchaseSheet, "quarterly-purchases-2026-q2.csv"); Offer(SampleSet.Quarterly, Key, FileKind.Gstr2b, "quarterly-gstr2b-2026-q2.json");
            On(new(2026, 8, 24), 16, 0, () => works.RecordFilingAsync(client, ReturnType.Pmt06, new(2026, 7, 1), Clock.Today, "26080700000111", second));
            On(new(2026, 9, 24), 16, 0, () => works.RecordFilingAsync(client, ReturnType.Pmt06, new(2026, 8, 1), Clock.Today, "26090700000222", second));
            On(new(2026, 10, 6), 12, 0, async () => { w = await works.OpenAsync(client, Sep, second); var file = await StoreAsync(w, FileKind.PurchaseSheet, second, Key, SampleSet.Quarterly); await imports.ImportSheetAsync(file, (await imports.PreviewSheetAsync(file)).Suggested, false, second); });
            On(new(2026, 10, 12), 15, 0, () => FileAsync(client, ReturnType.Gstr1, Sep, Clock.Today, "07", second));
            On(new(2026, 10, 15), 11, 30, async () => { await imports.ImportPortalAsync(await StoreAsync(w, FileKind.Gstr2b, second, Key, SampleSet.Quarterly), second); await DecideAsync(w, second, 0); await works.SubmitAsync(w, second); });
            On(new(2026, 10, 17), 11, 30, () => ApproveAsync(w));
            On(new(2026, 10, 21), 16, 20, () => FileAsync(client, ReturnType.Gstr3b, Sep, Clock.Today, "07", second));
        }

        /// <param name="file">A name in the repository's samples, or a full path below the demo folder.</param>
        private void Offer(string gstin, string period, FileKind kind, string file)
        {
            var to = Path.Combine(folder, "samples", $"{gstin}-{period}", Path.GetFileName(file));
            if (file != to) { Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(Path.Combine(samples, file), to); }
            files.Add(new(gstin, period, kind, Path.GetRelativePath(folder, to).Replace('\\', '/')));
        }
        private async Task<int> StoreAsync(int w, FileKind kind, Actor who, string period, string gstin)
        {
            var f = files.First(f => f.Gstin == gstin && f.Period == period && f.Kind == kind); await using var s = File.OpenRead(Path.Combine(folder, f.Path));
            return (await imports.StoreAsync(w, kind, f.Name, s, who)).Id;
        }
        /// <summary>A number in the form of an ARN: AA, state, month and year of filing, seven digits.</summary>
        private Task FileAsync(int client, ReturnType ret, DateOnly month, DateOnly on, string state, Actor who) => works.RecordFilingAsync(client, ret, month, on, $"AA{state}{on:MMyy}{arn += 7351:0000000}", who);

        private async Task ImsAsync(int w, Actor who)
        {
            foreach (var g in (await recon.MatchesAsync(w, PortalSource.Ims)).Where(m => m.PortalDocId is not null).GroupBy(m => m.Suggested == ImsAction.NoAction ? ImsAction.Accept : m.Suggested))
                await works.DecideImsAsync(w, [.. g.Select(m => m.Id)], g.Key, g.Key == ImsAction.Accept ? "" : "Asked the client about it", who);
        }

        /// <param name="leave">How many to leave for the visitor, of different kinds.</param>
        private async Task DecideAsync(int w, Actor who, int leave)
        {
            var open = (await works.FindingsAsync(w)).Where(f => f.NeedsDecision).ToList();
            var kept = open.GroupBy(f => f.Code).Select(g => g.First()).Take(leave).Select(f => f.Id).ToHashSet();
            foreach (var f in open.Where(f => !kept.Contains(f.Id)))
            {
                var d = f.Suggested != Decision.None && Decisions.For(f.Code).Contains(f.Suggested) ? f.Suggested : Decisions.For(f.Code)[0];
                await works.DecideAsync(w, [f.Id], d, Remark(f.Code), who);
            }
        }
        private static string Remark(string code) => code switch
        {
            "MISSING_IN_2B" => "Asked the supplier to report it in the next GSTR-1", "MISMATCH" => "Supplier will send a corrected invoice", "MISSING_IN_BOOKS" => "Asked the client for the bill", "S17_5" => "For staff meals, so no credit",
            "DUPLICATE" => "The same bill was entered twice", "REVERSE_CHARGE" => "Tax is paid in cash, self-invoice is on file", "PROBABLE_MATCH" => "", _ => "Checked with the invoice",
        };
        private async Task ApproveAsync(int w)
        {
            var open = (await works.FindingsAsync(w)).Where(f => f.IsOpen).Select(f => f.Id).ToList();
            if (open.Count > 0) await works.ReviewerRemarkAsync(w, open, "Fine to hold it back now. Check it again next time.", reviewer);
            await works.ApproveAsync(w, "Totals checked with the register.", reviewer);
        }

        // ---- documents ---------------------------------------------------
        /// <summary>The same purchases twice: as the client booked them, and as the suppliers reported them. The differences are put in on purpose.</summary>
        private static (List<Booked> Book, List<Doc> Portal) Documents(Firm f, DateOnly month)
        {
            var r = new Random(month.Month * 1000 + int.Parse(f.State)); var end = month.AddMonths(1).AddDays(-1); var book = new List<Booked>(); var portal = new List<Doc>(); var no = 200 + month.Month * 30; var bill = 100 + month.Month * 40;
            DateOnly Day(int d) => new(month.Year, month.Month, Math.Min(d, end.Day));
            Doc Report(Supplier s, string kind, string number, DateOnly on, decimal taxable, decimal tax, bool inIms = true, string avail = "Y")
            { var half = Math.Round(tax / 2, 2); return s.State == f.State ? new(s.Gstin, s.Name, kind, number, on, taxable, half, half, 0, f.State, InIms: inIms, Avail: avail) : new(s.Gstin, s.Name, kind, number, on, taxable, 0, 0, tax, f.State, InIms: inIms, Avail: avail); }
            void Enter(Supplier s, string invoice, DateOnly on, decimal taxable, decimal tax, string type = "Purchase", string narration = "", bool rcm = false, int late = 2)
            { var date = on.AddDays(late); book.Add(new(date > end ? end : date, type, $"{(type == "Purchase" ? "P" : type == "Debit Note" ? "DN" : "J")}/{++no}", s, invoice, on, taxable, tax, narration, rcm)); }
            decimal Tax(decimal taxable, decimal rate) => 2 * Math.Round(taxable * rate / 200, 2, MidpointRounding.AwayFromZero);

            for (var i = 0; i < 15; i++)
            {
                var s = f.Suppliers[i % f.Suppliers.Length]; var on = Day(2 + i * 9 / 5); var number = $"{s.Prefix}{bill += r.Next(3, 9):0000}"; var taxable = Math.Round(s.About * (decimal)(0.6 + r.NextDouble() * 0.8) / 10) * 10; var tax = Tax(taxable, s.Rate);
                switch (i)
                {
                    case 6: Enter(s, number.Replace("/", "").Replace("-", ""), on, taxable, tax); portal.Add(Report(s, "inv", number, on, taxable, tax)); break; // the number is written in another way
                    case 8: Enter(s, number, on, taxable, tax); portal.Add(Report(s, "inv", number, on, taxable, tax + 0.8m)); break; // paise rounded
                    case 9: Enter(s, number, on, taxable, tax); portal.Add(Report(s, "inv", number, on, taxable + 5000, Tax(taxable + 5000, s.Rate), inIms: false)); break; // another amount, reported late
                    case 11: Enter(s, number, on, taxable, tax); break; // the supplier has not reported it
                    case 13: portal.Add(Report(s, "inv", number, on, taxable, tax, inIms: false)); break; // the client has not booked it
                    default: Enter(s, number, on, taxable, tax); portal.Add(Report(s, "inv", number, on, taxable, tax)); break;
                }
            }
            var home = f.Suppliers.First(s => s.State == f.State);
            var back = Math.Round(home.About / 100) * 10; var note = $"CN/{month.Month}{home.Prefix[0]}"; Enter(home, note, Day(21), back, Tax(back, home.Rate), "Debit Note", "Goods returned", late: 0); portal.Add(Report(home, "cn", note, Day(21), back, Tax(back, home.Rate)));
            var food = new Supplier("Sample Caterers", f.State, 5, "Staff Food and Catering", 0, "CAT/") { Gstin = SampleSet.MadeUp(f.State, 900) };
            Enter(food, $"CAT/{month.Month}7", Day(24), 9000, Tax(9000, 5), narration: "Food for staff"); portal.Add(Report(food, "inv", $"CAT/{month.Month}7", Day(24), 9000, Tax(9000, 5)));
            var truck = new Supplier("Sample Local Transport", f.State, 5, "Freight Inward", 0, "");
            Enter(truck, "", Day(26), 12000, Tax(12000, 5), "Journal", "Freight from a transporter without GSTIN", true, 0);
            if (month == Oct) { var twice = book.First(b => b.Type == "Purchase"); book.Add(twice with { No = $"P/{++no}", Date = twice.Date.AddDays(11) }); } // entered twice
            return (book.OrderBy(b => b.Date).ToList(), portal);
        }

        private static void Register(string path, Firm f, string label, List<Booked> book)
        {
            using var wb = new XLWorkbook(); var s = wb.AddWorksheet("Purchase Register");
            s.Cell(1, 1).Value = $"{f.Name} (made-up)"; s.Cell(2, 1).Value = $"Purchase register, {label}";
            string[] h = ["Date", "Voucher Type", "Voucher No.", "Supplier Name", "GSTIN", "Invoice No.", "Invoice Date", "Purchase Ledger", "GST Rate", "Taxable Value", "CGST", "SGST", "IGST", "Invoice Total", "Reverse Charge", "Narration"];
            for (var i = 0; i < h.Length; i++) s.Cell(4, i + 1).Value = h[i];
            var r = 5; var sums = new decimal[5];
            foreach (var b in book)
            {
                var half = b.From.State == f.State ? Math.Round(b.Tax / 2, 2) : 0; var igst = half == 0 ? b.Tax : 0; var sign = b.Type == "Debit Note" ? -1 : 1; decimal[] money = [sign * b.Taxable, sign * half, sign * half, sign * igst, sign * (b.Taxable + 2 * half + igst)];
                object[] v = [b.Date, b.Type, b.No, b.From.Name, b.From.Gstin, b.Invoice, b.InvoiceDate, b.From.Ledger, b.From.Rate, .. money.Cast<object>(), b.Rcm ? "Yes" : "No", b.Narration];
                for (var i = 0; i < v.Length; i++) s.Cell(r, i + 1).Value = v[i] switch { DateOnly d => d.ToDateTime(default), decimal m => m, var o => o.ToString() };
                for (var i = 0; i < 5; i++) sums[i] += money[i];
                r++;
            }
            s.Cell(r, 4).Value = "Grand Total"; for (var i = 0; i < 5; i++) s.Cell(r, 10 + i).Value = sums[i];
            s.Range(5, 1, r, 1).Style.DateFormat.Format = "dd-mm-yyyy"; s.Range(5, 7, r, 7).Style.DateFormat.Format = "dd-mm-yyyy"; s.Range(5, 10, r, 14).Style.NumberFormat.Format = "#,##0.00"; s.Row(4).Style.Font.Bold = true; s.Columns().Width = 17;
            wb.SaveAs(path);
        }
    }
}
