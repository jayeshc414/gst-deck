using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace GstDeck.Core.Imports;

public sealed class PortalImport
{
    public PortalSource Source { get; set; }
    public string Gstin { get; set; } = "";
    /// <summary>First day of the return month in the file. For a quarter, the last month.</summary>
    public DateOnly? Month { get; set; }
    public DateOnly? GeneratedOn { get; set; }
    public List<PortalDocData> Docs { get; } = [];
    public ControlTotals Totals { get; } = new();
    public List<string> Warnings { get; } = [];
}

/// <summary>Reads GSTR-2B and IMS files as downloaded from the portal: JSON, Excel, or a zip of either.</summary>
public static class PortalFiles
{
    public static PortalImport Read(Stream s, string fileName, PortalSource expected)
    {
        PortalImport? all = null;
        foreach (var (name, content) in Unpack(s, fileName, ".json", ".xlsx", ".xls")) all = Join(all, One(content, name, expected));
        return all!;
    }

    /// <summary>The file itself, or the files inside a zip that have one of these endings. At least one.</summary>
    public static IEnumerable<(string Name, Stream Content)> Unpack(Stream s, string fileName, params string[] endings)
    {
        if (!Path.GetExtension(fileName).Equals(".zip", StringComparison.OrdinalIgnoreCase)) { yield return (fileName, s); yield break; }
        ZipArchive zip;
        try { zip = new ZipArchive(s, ZipArchiveMode.Read, leaveOpen: true); } catch (InvalidDataException) { throw Damaged(); }
        using (zip)
        {
            var inside = zip.Entries.Where(e => endings.Contains(Path.GetExtension(e.Name).ToLowerInvariant())).OrderBy(e => e.FullName, StringComparer.Ordinal).ToList();
            if (inside.Count == 0) throw new ImportException("The zip file has no JSON or Excel file inside.");
            foreach (var e in inside)
            {
                if (e.Length > 1L << 30) throw new ImportException($"{e.Name} inside the zip is over 1 GB.");
                using var ms = new MemoryStream();
                try { using var es = e.Open(); es.CopyTo(ms); } catch (InvalidDataException) { throw Damaged(); }
                ms.Position = 0;
                yield return (e.Name, ms);
            }
        }
        static ImportException Damaged() => new("The zip file is damaged. Download it from the portal again.");
    }

    private static PortalImport Join(PortalImport? a, PortalImport b)
    {
        if (a is null) return b;
        if (a.Gstin.Length > 0 && b.Gstin.Length > 0 && a.Gstin != b.Gstin) throw new ImportException("The zip holds files of different GSTINs.");
        if (a.Month is not null && b.Month is not null && a.Month != b.Month) throw new ImportException("The zip holds files of different months.");
        if (a.Gstin.Length == 0) a.Gstin = b.Gstin;
        a.Month ??= b.Month; a.GeneratedOn ??= b.GeneratedOn;
        a.Docs.AddRange(b.Docs); a.Totals.Rows.AddRange(b.Totals.Rows); a.Totals.Notes.AddRange(b.Totals.Notes); a.Warnings.AddRange(b.Warnings);
        return a;
    }

    private static PortalImport One(Stream s, string name, PortalSource expected)
    {
        var res = Path.GetExtension(name).Equals(".json", StringComparison.OrdinalIgnoreCase) ? Json(s, expected) : PortalExcel.Read(Cells.ReadWorkbook(s, name), expected);
        if (res.Docs.Count == 0) res.Warnings.Add($"{name} has no documents in it.");
        return res;
    }

    private static PortalImport Json(Stream s, PortalSource expected)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(s, new JsonDocumentOptions { AllowTrailingCommas = true }); }
        catch (JsonException) { throw new ImportException("The JSON file is damaged or cut off. Download it from the portal again."); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw NotKnown(expected);
            var body = root;
            while (body.TryGetProperty("data", out var inner) && inner.ValueKind == JsonValueKind.Object) body = inner;
            if (expected == PortalSource.Gstr2b)
                return body.TryGetProperty("docdata", out _) || body.TryGetProperty("itcsumm", out _) || body.TryGetProperty("cpsumm", out _) ? Gstr2b(body) : throw NotKnown(expected);
            return Ims(body);
        }
    }

    private static ImportException NotKnown(PortalSource s) => new($"This does not look like {(s == PortalSource.Ims ? "an IMS" : "a GSTR-2B")} file. Check that you chose the right file type.");

    // ---- JSON helpers ----------------------------------------------------
    private static string S(JsonElement e, params string[] names)
    {
        foreach (var n in names)
            if (e.TryGetProperty(n, out var v))
            {
                var t = v.ValueKind switch { JsonValueKind.String => v.GetString()!.Trim(), JsonValueKind.Number => v.GetRawText(), _ => "" };
                if (t.Length > 0) return t;
            }
        return "";
    }
    private static decimal N(JsonElement e, params string[] names)
    {
        foreach (var n in names)
            if (e.TryGetProperty(n, out var v))
            {
                if (v.ValueKind == JsonValueKind.Number) return Money.Round(v.GetDecimal());
                if (v.ValueKind == JsonValueKind.String && Cells.TryAmount(v.GetString(), out var d)) return d;
                if (v.ValueKind == JsonValueKind.String) throw new ImportException($"The file has an amount that cannot be read: {n} = \"{v.GetString()}\".");
            }
        return 0;
    }
    private static DateOnly? D(JsonElement e, params string[] names) => Cells.Date(S(e, names));
    private static IEnumerable<JsonElement> List(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
    public static DateOnly? MonthOf(string mmyyyy) => DateOnly.TryParseExact("01" + mmyyyy, "ddMMyyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    // ---- GSTR-2B ---------------------------------------------------------
    private static readonly Dictionary<string, (string Section, DocKind Kind)> Sections2b = new()
    {
        ["b2b"] = ("B2B", DocKind.Invoice), ["b2ba"] = ("B2BA", DocKind.Invoice), ["cdnr"] = ("B2B-CDNR", DocKind.CreditNote), ["cdnra"] = ("B2B-CDNRA", DocKind.CreditNote),
        ["isd"] = ("ISD", DocKind.Isd), ["isda"] = ("ISDA", DocKind.Isd), ["impg"] = ("IMPG", DocKind.BillOfEntry), ["impgsez"] = ("IMPGSEZ", DocKind.BillOfEntry),
        ["impga"] = ("IMPGA", DocKind.BillOfEntry), ["impgasez"] = ("IMPGSEZA", DocKind.BillOfEntry), ["ecom"] = ("ECO", DocKind.Invoice), ["ecoma"] = ("ECOA", DocKind.Invoice),
    };

    private static PortalImport Gstr2b(JsonElement b)
    {
        var res = new PortalImport { Source = PortalSource.Gstr2b, Gstin = Core.Gstin.Clean(S(b, "gstin")), Month = MonthOf(S(b, "rtnprd")), GeneratedOn = D(b, "gendt") };
        if (b.TryGetProperty("docdata", out var data) && data.ValueKind == JsonValueKind.Object) Bucket(data, PortalBucket.Normal);
        if (b.TryGetProperty("docRejdata", out var rej) && rej.ValueKind == JsonValueKind.Object) Bucket(rej, PortalBucket.Rejected);

        void Bucket(JsonElement part, PortalBucket bucket)
        {
            foreach (var p in part.EnumerateObject())
            {
                if (p.Name == "itcrev")
                {
                    foreach (var x in p.Value.ValueKind == JsonValueKind.Array ? p.Value.EnumerateArray().ToList() : [p.Value]) if (x.ValueKind == JsonValueKind.Object) Bucket(x, PortalBucket.Reversal37A);
                    continue;
                }
                if (p.Value.ValueKind != JsonValueKind.Array) continue;
                if (!Sections2b.TryGetValue(p.Name, out var sec)) { if (p.Value.GetArrayLength() > 0) res.Warnings.Add($"The file has a part called \"{p.Name}\" with {p.Value.GetArrayLength()} entries that this version does not know. It was not read."); continue; }
                foreach (var sup in p.Value.EnumerateArray())
                {
                    var lists = new[] { "inv", "nt", "doclist", "boe" }.SelectMany(l => List(sup, l)).ToList();
                    if (lists.Count == 0 && p.Name.StartsWith("impg", StringComparison.Ordinal)) lists.Add(sup); // imports have no supplier level
                    foreach (var d in lists) res.Docs.Add(Doc(sup, d, sec.Section, sec.Kind, bucket));
                }
            }
        }

        // The file carries its own supplier-wise totals; the documents read must add up to them.
        if (b.TryGetProperty("cpsumm", out var sum) && sum.ValueKind == JsonValueKind.Object && data.ValueKind == JsonValueKind.Object)
            foreach (var p in sum.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Array && Sections2b.ContainsKey(p.Name)))
            {
                var sec = Sections2b[p.Name].Section;
                var said = p.Value.EnumerateArray().Sum(x => N(x, "igst") + N(x, "cgst") + N(x, "sgst") + N(x, "cess"));
                var got = res.Docs.Where(d => d.Bucket == PortalBucket.Normal && d.Section == sec).Sum(d => d.Tax);
                res.Totals.Rows.Add(new ControlRow { Name = $"{sec}: tax in the file's own summary", Read = said, InRegister = got, Why = "Documents read from the file" });
            }
        Finish(res);
        return res;
    }

    private static PortalDocData Doc(JsonElement sup, JsonElement d, string section, DocKind kind, PortalBucket bucket)
    {
        var note = section.Contains("CDN");
        if (note) kind = S(d, "typ", "ntty").StartsWith('D') ? DocKind.DebitNote : DocKind.CreditNote;
        var items = List(d, "items").ToList();
        decimal A(string n) => d.TryGetProperty(n, out _) || items.Count == 0 ? N(d, n) : items.Sum(i => N(i, n)); // files before v4 keep amounts by rate
        var avail = S(d, "itcavl", "itcelg");
        return new PortalDocData
        {
            Source = PortalSource.Gstr2b, Section = section, Bucket = bucket, Kind = kind,
            SupplierGstin = Core.Gstin.Clean(S(sup, "ctin")), SupplierName = S(sup, "trdnm"), SupplierPeriod = S(sup, "supprd"), SupplierFiled = true,
            DocNo = S(d, "inum", "ntnum", "docnum", "boenum"), DocDate = D(d, "dt", "docdt", "boedt"),
            OriginalNo = S(d, "oinum", "ontnum", "odocnum"), OriginalDate = D(d, "oidt", "ontdt", "odocdt"),
            Value = N(d, "val"), Taxable = A("txval"), Igst = A("igst"), Cgst = A("cgst"), Sgst = A("sgst"), Cess = A("cess"),
            PlaceOfSupply = S(d, "pos").PadLeft(S(d, "pos").Length == 0 ? 0 : 2, '0'), ReverseCharge = S(d, "rev") == "Y",
            ItcAvailable = avail.Length == 0 ? null : avail != "N",
            ItcReason = S(d, "rsn") switch { "P" => "Place of supply is in the supplier's state and you are in another state", "C" => "Reported after the time limit in section 16(4)", var r => r },
            PortCode = S(d, "portcode"),
        };
    }

    // ---- IMS -------------------------------------------------------------
    private static readonly Dictionary<string, (string Section, DocKind Kind)> SectionsIms = new()
    {
        ["b2b"] = ("B2B", DocKind.Invoice), ["b2ba"] = ("B2BA", DocKind.Invoice), ["b2bdn"] = ("B2B-DN", DocKind.DebitNote), ["b2bdna"] = ("B2B-DNA", DocKind.DebitNote),
        ["b2bcn"] = ("B2B-CN", DocKind.CreditNote), ["b2bcna"] = ("B2B-CNA", DocKind.CreditNote), ["ecom"] = ("ECO", DocKind.Invoice), ["ecoma"] = ("ECOA", DocKind.Invoice),
        ["eco"] = ("ECO", DocKind.Invoice), ["ecoa"] = ("ECOA", DocKind.Invoice), ["impg"] = ("IMPG", DocKind.BillOfEntry), ["impga"] = ("IMPGA", DocKind.BillOfEntry),
        ["impgsez"] = ("IMPGSEZ", DocKind.BillOfEntry), ["impgseza"] = ("IMPGSEZA", DocKind.BillOfEntry),
    };

    private static PortalImport Ims(JsonElement b)
    {
        var res = new PortalImport { Source = PortalSource.Ims, Gstin = Core.Gstin.Clean(S(b, "rgstin", "gstin")), Month = MonthOf(S(b, "rtnprd", "ret_period")) };
        var found = false;
        Walk(b);
        if (!found) throw NotKnown(PortalSource.Ims);
        Finish(res);
        return res;

        void Walk(JsonElement part)
        {
            foreach (var p in part.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.Object) { Walk(p.Value); continue; } // some downloads wrap the tables once more
                if (p.Value.ValueKind != JsonValueKind.Array) continue;
                if (!SectionsIms.TryGetValue(p.Name.ToLowerInvariant(), out var sec))
                {
                    if (p.Value.GetArrayLength() > 0) res.Warnings.Add($"The file has a part called \"{p.Name}\" with {p.Value.GetArrayLength()} entries that this version does not know. It was not read.");
                    continue;
                }
                found = true;
                foreach (var d in p.Value.EnumerateArray())
                {
                    if (d.ValueKind != JsonValueKind.Object) continue;
                    var filed = S(d, "srcfilstatus");
                    res.Docs.Add(new PortalDocData
                    {
                        Source = PortalSource.Ims, Section = sec.Section, Kind = sec.Kind,
                        SupplierGstin = Core.Gstin.Clean(S(d, "stin", "ctin")), SupplierName = S(d, "trdnm", "lgnm"),
                        DocNo = S(d, "inum", "nt_num", "boenum", "benum"), DocDate = D(d, "idt", "nt_dt", "boedt", "bedt"),
                        OriginalNo = S(d, "oinum", "ont_num"), OriginalDate = D(d, "oidt", "ont_dt"),
                        Value = N(d, "val"), Taxable = N(d, "txval"), Igst = N(d, "iamt", "igst"), Cgst = N(d, "camt", "cgst"), Sgst = N(d, "samt", "sgst"), Cess = N(d, "cess", "csamt"),
                        PlaceOfSupply = S(d, "pos").PadLeft(S(d, "pos").Length == 0 ? 0 : 2, '0'), SupplierPeriod = S(d, "rtnprd"),
                        SupplierFiled = filed.Length == 0 ? null : filed.Equals("Filed", StringComparison.OrdinalIgnoreCase),
                        Action = ActionOf(S(d, "action")), PendingBlocked = S(d, "ispendactblocked") == "Y", PortCode = S(d, "portcode", "portcd"),
                    });
                }
            }
        }
    }

    public static ImsAction ActionOf(string s) => s.Trim().ToUpperInvariant() switch
    {
        "A" or "ACCEPT" or "ACCEPTED" => ImsAction.Accept, "R" or "REJECT" or "REJECTED" => ImsAction.Reject, "P" or "PENDING" => ImsAction.Pending, _ => ImsAction.NoAction,
    };

    internal static void Finish(PortalImport res)
    {
        foreach (var g in res.Docs.GroupBy(d => (d.Section, d.Bucket)))
            res.Totals.Notes.Add($"{g.Key.Section}{(g.Key.Bucket == PortalBucket.Rejected ? " (rejected)" : g.Key.Bucket == PortalBucket.Reversal37A ? " (ITC reversed, rule 37A)" : "")}: {g.Count():N0} documents, tax {Money.Show(g.Sum(d => d.Tax))}");
    }
}
