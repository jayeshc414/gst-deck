using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GstDeck.Core.Sales;

/// <summary>How much of one part is in the files, with its sign: credit notes and advances set off are minus.</summary>
public sealed record FilePart(string Name, int Count, SaleSum Sum);

/// <summary>
/// Writes GSTR-1, or the monthly file (IFF), as JSON in the portal's layout, for its "Prepare offline" page.
/// What the portal has from e-invoices is left out, because sending it again would clear the e-invoice details there.
/// </summary>
public static class PortalGstr1
{
    /// <summary>Sections that group their documents: the name of the group and of its list.</summary>
    private static readonly Dictionary<string, (string Key, string List)> Groups = new() { ["b2b"] = ("ctin", "inv"), ["b2cl"] = ("pos", "inv"), ["cdnr"] = ("ctin", "nt"), ["exp"] = ("exp_typ", "inv") };
    private sealed record Entry(string Section, string Group, JsonObject Row, int Lines);

    /// <summary>One file, or several when it would be too large. Summaries, such as HSN, are always whole and in the last file.</summary>
    public static List<byte[]> Write(Gstr1Data d, long maxBytes, int maxRows)
    {
        var files = new List<JsonObject>(); long size = 0; var rows = 0;
        void Room(int bytes, int lines)
        {
            if (files.Count == 0 || size + bytes > maxBytes || rows + lines > maxRows) { files.Add(new() { ["gstin"] = d.Gstin, ["fp"] = d.Month.ToString("MMyyyy", CultureInfo.InvariantCulture) }); (size, rows) = (100, 0); }
            size += bytes; rows += lines;
        }
        foreach (var e in Documents(d).OrderBy(e => e.Section, StringComparer.Ordinal).ThenBy(e => e.Group, StringComparer.Ordinal))
        {
            Room(Size(e.Row) + 80, e.Lines);
            var list = List(files[^1], e.Section);
            if (Groups.TryGetValue(e.Section, out var g))
            {
                if (list.LastOrDefault() is not JsonObject last || last[g.Key]!.GetValue<string>() != e.Group) list.Add(last = new JsonObject { [g.Key] = e.Group, [g.List] = new JsonArray() });
                list = last[g.List]!.AsArray();
            }
            list.Add(e.Row);
        }
        foreach (var (name, content, lines) in Summaries(d)) { Room(Size(content) + 20, lines); files[^1][name] = content; }
        return files.Select(f => Encoding.UTF8.GetBytes(f.ToJsonString())).ToList();
    }

    private static int Size(JsonNode n) => Encoding.UTF8.GetByteCount(n.ToJsonString());
    private static JsonArray List(JsonObject o, string name) { if (o[name] is not JsonArray a) o[name] = a = []; return a; }

    // ---- documents -------------------------------------------------------
    private static IEnumerable<Entry> Documents(Gstr1Data d)
    {
        foreach (var x in d.Docs.Where(x => !x.OnPortal))
        {
            var inter = x.Place != d.Gstin[..2] || x.Supply is SupplyKind.SezWithPayment or SupplyKind.SezWithoutPayment || x.Table == SalesTable.T6A;
            var note = x.Table is SalesTable.T9Reg or SalesTable.T9Unreg; var export = x.Supply is SupplyKind.ExportWithPayment or SupplyKind.ExportWithoutPayment;
            var o = new JsonObject();
            if (x.Table == SalesTable.T9Unreg) o["typ"] = export ? x.Supply == SupplyKind.ExportWithPayment ? "EXPWP" : "EXPWOP" : "B2CL";
            if (note) o["ntty"] = x.Doc == SaleDoc.CreditNote ? "C" : "D";
            (o[note ? "nt_num" : "inum"], o[note ? "nt_dt" : "idt"], o["val"]) = (x.Number, Day(x.Date), Num(x.Value));
            if (x.Table != SalesTable.T5 && !export) o["pos"] = x.Place;
            if (x.Table is not (SalesTable.T5 or SalesTable.T6A or SalesTable.T9Unreg)) (o["rchrg"], o["inv_typ"]) = (x.ReverseCharge ? "Y" : "N", x.Supply switch { SupplyKind.SezWithPayment => "SEWP", SupplyKind.SezWithoutPayment => "SEWOP", SupplyKind.DeemedExport => "DE", _ => "R" });
            if (x.Table == SalesTable.T6A)
            {
                if (x.Port.Length > 0) o["sbpcode"] = x.Port;
                if (x.BillNo.Length > 0) o["sbnum"] = x.BillNo;
                if (x.BillDate is not null) o["sbdt"] = Day(x.BillDate);
            }
            o["itms"] = new JsonArray([.. x.Rates.Select((r, i) => x.Table == SalesTable.T6A ? Rate(r, inter) : new JsonObject { ["num"] = i + 1, ["itm_det"] = Rate(r, inter) })]);
            yield return x.Table switch
            {
                SalesTable.T5 => new("b2cl", x.Place, o, x.Rates.Count), SalesTable.T6A => new("exp", x.Supply == SupplyKind.ExportWithPayment ? "WPAY" : "WOPAY", o, x.Rates.Count),
                SalesTable.T9Reg => new("cdnr", x.Gstin, o, x.Rates.Count), SalesTable.T9Unreg => new("cdnur", "", o, x.Rates.Count), _ => new("b2b", x.Gstin, o, x.Rates.Count),
            };
        }
    }

    // ---- totals ----------------------------------------------------------
    private static IEnumerable<(string Name, JsonNode Content, int Lines)> Summaries(Gstr1Data d)
    {
        var home = d.Gstin[..2];
        if (d.Consumers.Count > 0)
            yield return ("b2cs", new JsonArray([.. d.Consumers.Select(r => { var o = Rate(r, r.Place != home); (o["sply_ty"], o["typ"], o["pos"]) = (r.Place == home ? "INTRA" : "INTER", "OE", r.Place); return o; })]), d.Consumers.Count);
        foreach (var (name, rows) in new[] { ("at", d.AdvancesReceived), ("txpd", d.AdvancesAdjusted) })
            if (rows.Count > 0) yield return (name, new JsonArray([.. rows.GroupBy(r => r.Place).Select(g => new JsonObject { ["pos"] = g.Key, ["sply_ty"] = g.Key == home ? "INTRA" : "INTER", ["itms"] = new JsonArray([.. g.Select(r => Rate(r, g.Key != home, "ad_amt"))]) })]), rows.Count);
        if (d.Free.Count > 0)
            yield return ("nil", new JsonObject { ["inv"] = new JsonArray([.. d.Free.Select(f => new JsonObject { ["sply_ty"] = (f.Inter ? "INTR" : "INTRA") + (f.Registered ? "B2B" : "B2C"), ["expt_amt"] = Num(f.Exempt), ["nil_amt"] = Num(f.Nil), ["ngsup_amt"] = Num(f.NonGst) })]) }, d.Free.Count);
        if (d.HsnRegistered.Count + d.HsnConsumers.Count > 0)
        {
            var hsn = new JsonObject();
            foreach (var (name, rows) in d.HsnTwoParts ? [("hsn_b2b", d.HsnRegistered), ("hsn_b2c", d.HsnConsumers)] : new[] { ("data", OneList(d)) }) if (rows.Count > 0) hsn[name] = new JsonArray([.. rows.Select(Code)]);
            yield return ("hsn", hsn, d.HsnRegistered.Count + d.HsnConsumers.Count);
        }
        if (d.Issued.Count > 0)
            yield return ("doc_issue", new JsonObject { ["doc_det"] = new JsonArray([.. d.Issued.GroupBy(i => i.Nature).OrderBy(g => g.Key).Select(g => new JsonObject { ["doc_num"] = g.Key, ["docs"] = new JsonArray([.. g.Select((i, n) => new JsonObject { ["num"] = n + 1, ["from"] = i.From, ["to"] = i.To, ["totnum"] = i.Total, ["cancel"] = i.Cancelled, ["net_issue"] = i.Net })]) })]) }, d.Issued.Count);
        if (d.Operators.Count > 0)
        {
            var o = new JsonObject();
            foreach (var g in d.Operators.GroupBy(x => x.PaysTax).OrderBy(g => g.Key)) o[g.Key ? "paytx" : "clttx"] = new JsonArray([.. g.Select(x => new JsonObject { ["etin"] = x.Gstin, ["suppval"] = Num(x.Sum.Taxable), ["igst"] = Num(x.Sum.Igst), ["cgst"] = Num(x.Sum.Cgst), ["sgst"] = Num(x.Sum.Sgst), ["cess"] = Num(x.Sum.Cess) })]);
            yield return ("supeco", o, d.Operators.Count);
        }
    }

    /// <summary>Before May 2025 the portal had one HSN list for all buyers.</summary>
    internal static List<HsnRow> OneList(Gstr1Data d) => d.HsnRegistered.Concat(d.HsnConsumers).GroupBy(h => (h.Hsn, h.Unit, h.Rate)).OrderBy(g => g.Key)
        .Select(g => new HsnRow(g.Key.Hsn, g.Select(h => h.Description).Distinct().Take(2).ToList() is [var one] ? one : "", g.Key.Unit, g.Sum(h => h.Quantity), g.Key.Rate, g.Aggregate(new SaleSum(), (a, h) => a + h.Sum))).ToList();

    private static JsonObject Code(HsnRow h, int at)
    {
        var o = new JsonObject { ["num"] = at + 1, ["hsn_sc"] = h.Hsn };
        if (Plain(h.Description) is { Length: > 0 } text) o["desc"] = text;
        (o["uqc"], o["qty"], o["rt"], o["txval"]) = (h.Unit, Num(h.Quantity), Num(h.Rate), Num(h.Sum.Taxable));
        (o["iamt"], o["camt"], o["samt"], o["csamt"]) = (Num(h.Sum.Igst), Num(h.Sum.Cgst), Num(h.Sum.Sgst), Num(h.Sum.Cess));
        return o;
    }
    /// <summary>The portal takes a short description without special signs.</summary>
    internal static string Plain(string s) { var t = string.Join(' ', new string(s.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or ',' ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries)); return t.Length > 30 ? t[..30].TrimEnd() : t; }

    /// <summary>IGST for a sale to another state, CGST and SGST for one within the state. An amount that is in the wrong place is still written, so that no tax is lost.</summary>
    private static JsonObject Rate(RateRow r, bool inter, string amount = "txval")
    {
        var o = new JsonObject { ["rt"] = Num(r.Rate), [amount] = Num(r.Sum.Taxable) };
        if (inter || r.Sum.Igst != 0) o["iamt"] = Num(r.Sum.Igst);
        if (!inter || r.Sum.Cgst != 0 || r.Sum.Sgst != 0) (o["camt"], o["samt"]) = (Num(r.Sum.Cgst), Num(r.Sum.Sgst));
        o["csamt"] = Num(r.Sum.Cess);
        return o;
    }

    /// <summary>Two decimals at most, and no zeros at the end.</summary>
    private static JsonNode Num(decimal v) => JsonValue.Create(Money.Round(v) / 1.0000000000000000000000000000m);
    private static string Day(DateOnly? d) => d?.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture) ?? "";

    // ---- the proof -------------------------------------------------------
    /// <summary>Adds up what is really in the files, part by part.</summary>
    public static List<FilePart> Read(IEnumerable<byte[]> files)
    {
        var res = new SortedDictionary<string, FilePart>(StringComparer.Ordinal);
        foreach (var bytes in files)
        {
            using var json = JsonDocument.Parse(bytes);
            foreach (var section in json.RootElement.EnumerateObject())
                switch (section.Name)
                {
                    case "b2b": foreach (var x in All(section.Value, "inv")) Add(Text(x, "inv_typ") switch { "SEWP" or "SEWOP" => "6B", "DE" => "6C", _ => Text(x, "rchrg") == "Y" ? "4B" : "4A" }, Items(x)); break;
                    case "b2cl": foreach (var x in All(section.Value, "inv")) Add("5", Items(x)); break;
                    case "exp": foreach (var x in All(section.Value, "inv")) Add("6A", Items(x)); break;
                    case "cdnr": foreach (var x in All(section.Value, "nt")) Add("9B", Items(x), Text(x, "ntty") == "C"); break;
                    case "cdnur": foreach (var x in section.Value.EnumerateArray()) Add("9B other", Items(x), Text(x, "ntty") == "C"); break;
                    case "b2cs": foreach (var x in section.Value.EnumerateArray()) Add("7", Sum(x)); break;
                    case "nil": foreach (var x in section.Value.GetProperty("inv").EnumerateArray()) Add("8", new(Amount(x, "expt_amt") + Amount(x, "nil_amt") + Amount(x, "ngsup_amt"), 0, 0, 0, 0)); break;
                    case "at": foreach (var x in All(section.Value, "itms")) Add("11A", Sum(x)); break;
                    case "txpd": foreach (var x in All(section.Value, "itms")) Add("11B", Sum(x), true); break;
                    case "hsn": foreach (var list in section.Value.EnumerateObject()) foreach (var x in list.Value.EnumerateArray()) Add(list.Name == "hsn_b2c" ? "12 consumers" : "12", Sum(x)); break;
                    case "doc_issue": foreach (var x in All(section.Value.GetProperty("doc_det"), "docs")) Add("13", new(Amount(x, "totnum") - Amount(x, "cancel"), 0, 0, 0, 0)); break;
                    case "supeco": foreach (var list in section.Value.EnumerateObject()) foreach (var x in list.Value.EnumerateArray()) Add(list.Name == "paytx" ? "14 paid by operator" : "14", new(Amount(x, "suppval"), Amount(x, "igst"), Amount(x, "cgst"), Amount(x, "sgst"), Amount(x, "cess"))); break;
                    case "gstin" or "fp": break;
                    default: Add("unknown part " + section.Name, new()); break;
                }
        }
        return [.. res.Values];

        void Add(string part, SaleSum s, bool minus = false) { var old = res.GetValueOrDefault(part) ?? new(part, 0, new()); res[part] = old with { Count = old.Count + 1, Sum = minus ? old.Sum - s : old.Sum + s }; }
        static IEnumerable<JsonElement> All(JsonElement groups, string list) => groups.EnumerateArray().SelectMany(g => g.GetProperty(list).EnumerateArray());
        static SaleSum Items(JsonElement x) => x.GetProperty("itms").EnumerateArray().Aggregate(new SaleSum(), (a, i) => a + Sum(i.TryGetProperty("itm_det", out var det) ? det : i));
        static SaleSum Sum(JsonElement x) => new(Amount(x, x.TryGetProperty("ad_amt", out _) ? "ad_amt" : "txval"), Amount(x, "iamt"), Amount(x, "camt"), Amount(x, "samt"), Amount(x, "csamt"));
        static decimal Amount(JsonElement x, string name) => x.TryGetProperty(name, out var v) ? v.GetDecimal() : 0;
        static string Text(JsonElement x, string name) => x.TryGetProperty(name, out var v) ? v.GetString()! : "";
    }

    /// <summary>What the files have to hold: the approved return without the documents that the portal has from e-invoices.</summary>
    public static List<FilePart> Expected(Gstr1Data d)
    {
        var res = new List<FilePart>();
        foreach (var t in d.Totals.Where(t => t.Table != SalesTable.T14))
        {
            var there = d.Docs.Where(x => x.OnPortal && x.Table == t.Table).ToList();
            var sum = there.Aggregate(t.Sum, (a, x) => x.Rates.Aggregate(a, (b, r) => x.Doc == SaleDoc.CreditNote ? b + r.Sum : b - r.Sum)); var count = t.Count - there.Count;
            if (count > 0 || sum != default) res.Add(new(t.Table == SalesTable.T9Unreg ? "9B other" : Gstr1.Number(t.Table), count, sum));
        }
        void Rows(string name, IReadOnlyCollection<SaleSum> rows) { if (rows.Count > 0) res.Add(new(name, rows.Count, rows.Aggregate(new SaleSum(), (a, s) => a + s))); }
        if (d.HsnTwoParts) { Rows("12", [.. d.HsnRegistered.Select(h => h.Sum)]); Rows("12 consumers", [.. d.HsnConsumers.Select(h => h.Sum)]); } else Rows("12", [.. OneList(d).Select(h => h.Sum)]);
        Rows("13", [.. d.Issued.Select(i => new SaleSum(i.Net, 0, 0, 0, 0))]);
        Rows("14", [.. d.Operators.Where(o => !o.PaysTax).Select(o => o.Sum)]); Rows("14 paid by operator", [.. d.Operators.Where(o => o.PaysTax).Select(o => o.Sum)]);
        return [.. res.OrderBy(p => p.Name, StringComparer.Ordinal)];
    }
}
