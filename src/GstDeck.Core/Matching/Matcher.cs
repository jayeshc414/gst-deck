namespace GstDeck.Core.Matching;

public sealed record MatchSettings
{
    /// <summary>Largest difference in each of CGST, SGST, IGST and cess that counts as rounding, in rupees.</summary>
    public decimal TaxTolerance { get; init; } = 1;
    public decimal TaxableTolerance { get; init; } = 1;
    public int DateToleranceDays { get; init; } = 5;
    /// <summary>Match shortened numbers ("45" for "INV/25-26/0045") and equal amounts under a different number.</summary>
    public bool ApproximateNumbers { get; init; } = true;
}

public enum MatchCategory
{
    Exact, Probable, ValueMismatch, MissingInPortal, MissingInBooks,
    /// <summary>In one place only, and rightly so: for example reverse charge, which never goes to IMS, or a purchase with no tax.</summary>
    NotExpected,
}

public sealed record MatchResult(MatchCategory Category, string Reason, BookDoc? Book, PortalDocData? Portal)
{
    public string Key => Portal is not null ? "P|" + BookDocs.KeyOf(Portal) + (Portal.Bucket == PortalBucket.Reversal37A ? "|37A" : "") : Book!.Key;
}

public static class Matcher
{
    /// <summary>The reason given to the spare entry of an invoice that is in the books twice. The supplier has nothing to do about it.</summary>
    public const string EnteredTwice = "The same invoice with the same amounts is entered twice in books. Only one entry can be matched";

    public static List<MatchResult> Run(IReadOnlyList<BookDoc> books, IReadOnlyList<PortalDocData> portal, PortalSource source, DateOnly period, RuleBook rules, MatchSettings set)
    {
        var results = new List<MatchResult>();
        var where = source == PortalSource.Ims ? "IMS" : "GSTR-2B";
        var freeP = new HashSet<PortalDocData>(ReferenceEqualityComparer.Instance);
        // The reversal table repeats invoices claimed earlier, so it is not matched as new credit.
        foreach (var p in portal)
            if (p.Bucket == PortalBucket.Reversal37A) results.Add(new(MatchCategory.NotExpected, "In the ITC reversal table: the supplier has not filed GSTR-3B (rule 37A)", null, p));
            else freeP.Add(p);
        // When a document and its amendment are both here, only the amendment counts.
        var amended = portal.Where(p => p.IsAmendment && p.Bucket == PortalBucket.Normal).Select(p => (p.SupplierGstin, BookDocs.ClassOf(p), DocNumber.Exact(p.OriginalNo))).ToHashSet();
        foreach (var p in freeP.Where(p => !p.IsAmendment && amended.Contains((p.SupplierGstin, BookDocs.ClassOf(p), DocNumber.Exact(p.DocNo)))).ToList())
        {
            freeP.Remove(p);
            results.Add(new(MatchCategory.NotExpected, "The supplier has amended this document. The amended one is used instead", null, p));
        }
        var freeB = new HashSet<BookDoc>(ReferenceEqualityComparer.Instance);
        foreach (var b in books)
            if (NotExpected(b, source, period, rules) is { } why) results.Add(new(MatchCategory.NotExpected, why, b, null));
            else freeB.Add(b);

        bool TaxClose(BookDoc b, PortalDocData p) => Math.Abs(b.Tax - p.Tax) <= set.TaxTolerance * 2;
        bool TaxableClose(BookDoc b, PortalDocData p) => b.Taxable is null || Math.Abs(b.Taxable.Value - p.Taxable) <= set.TaxableTolerance;
        bool SameYear(BookDoc b, PortalDocData p) => b.Date is null || p.DocDate is null || Fy.StartYear(b.Date.Value) == Fy.StartYear(p.DocDate.Value);
        int Days(BookDoc b, PortalDocData p) => b.Date is null || p.DocDate is null ? 0 : Math.Abs(b.Date.Value.DayNumber - p.DocDate.Value.DayNumber);

        void Pass(Func<BookDoc, string> bk, Func<PortalDocData, string> pk, Func<BookDoc, PortalDocData, bool> ok, bool onlyOne = false)
        {
            var index = freeP.GroupBy(pk).Where(g => g.Key.Length > 0).ToDictionary(g => g.Key, g => g.ToList());
            var pairs = new List<(BookDoc B, PortalDocData P)>();
            foreach (var b in freeB)
                if (bk(b) is { Length: > 0 } k && index.TryGetValue(k, out var list))
                    foreach (var p in list) if (ok(b, p)) pairs.Add((b, p));
            if (onlyOne)
            {
                // Equal amounts prove little when there are several candidates, so those are left for a person.
                var nb = pairs.GroupBy(x => x.B).ToDictionary(g => g.Key, g => g.Count()); var np = pairs.GroupBy(x => x.P).ToDictionary(g => g.Key, g => g.Count());
                pairs = pairs.Where(x => nb[x.B] == 1 && np[x.P] == 1).ToList();
            }
            foreach (var (b, p) in pairs.OrderBy(x => x.P.Bucket).ThenBy(x => Math.Abs(x.B.Tax - x.P.Tax)).ThenBy(x => Days(x.B, x.P)).ThenBy(x => x.B.PossibleDuplicate).ThenBy(x => x.B.Key, StringComparer.Ordinal).ThenBy(x => x.P.DocNo, StringComparer.Ordinal))
            {
                if (!freeB.Contains(b) || !freeP.Contains(p)) continue;
                freeB.Remove(b); freeP.Remove(p);
                results.Add(Judge(b, p, set, where));
            }
        }
        string G(BookDoc b) => b.Class == DocClass.BillOfEntry ? "BOE" : b.Gstin.Length > 0 ? $"{b.Gstin}|{b.Class}" : "";
        string Gp(PortalDocData p) => p.Kind == DocKind.BillOfEntry ? "BOE" : $"{p.SupplierGstin}|{BookDocs.ClassOf(p)}";
        static string J(string g, string n) => g.Length == 0 || n.Length == 0 ? "" : g + "|" + n;

        Pass(b => J(G(b), DocNumber.Exact(b.DocNo)), p => J(Gp(p), DocNumber.Exact(p.DocNo)), SameYear);
        Pass(b => J(G(b), DocNumber.Normal(b.DocNo)), p => J(Gp(p), DocNumber.Normal(p.DocNo)), SameYear);
        Pass(b => J(G(b), DocNumber.Normal(b.DocNo)), p => p.IsAmendment ? J(Gp(p), DocNumber.Normal(p.OriginalNo)) : "", SameYear);
        if (set.ApproximateNumbers)
            Pass(b => J(G(b), DocNumber.Tail(b.DocNo)), p => J(Gp(p), DocNumber.Tail(p.DocNo)), (b, p) => SameYear(b, p) && TaxClose(b, p) && DocNumber.Approximate(b.DocNo, p.DocNo));
        // Same number and amounts, but the GSTIN is missing, is another branch, or has a typing mistake.
        Pass(b => J(b.Class.ToString(), DocNumber.Normal(b.DocNo)), p => J(BookDocs.ClassOf(p).ToString(), DocNumber.Normal(p.DocNo)),
            (b, p) => b.Gstin != p.SupplierGstin && b.Tax != 0 && TaxClose(b, p) && TaxableClose(b, p) && SameYear(b, p) && Days(b, p) <= set.DateToleranceDays && NearGstin(b.Gstin, p.SupplierGstin));
        // Same number typed under another financial year.
        Pass(b => J(G(b), DocNumber.Normal(b.DocNo)), p => J(Gp(p), DocNumber.Normal(p.DocNo)), (b, p) => b.Tax != 0 && TaxClose(b, p));
        if (set.ApproximateNumbers)
        {
            bool Same(BookDoc b, PortalDocData p) => b.Tax != 0 && TaxClose(b, p) && TaxableClose(b, p) && b.Date is not null && p.DocDate is not null && Days(b, p) <= set.DateToleranceDays;
            // Amounts are put in 100-rupee groups to keep this quick, and tried again with the groups moved by half.
            Pass(b => J(G(b), Math.Floor(b.Tax / 100).ToString("0")), p => J(Gp(p), Math.Floor(p.Tax / 100).ToString("0")), Same, onlyOne: true);
            Pass(b => J(G(b), Math.Floor((b.Tax + 50) / 100).ToString("0")), p => J(Gp(p), Math.Floor((p.Tax + 50) / 100).ToString("0")), Same, onlyOne: true);
        }

        var portalPer = portal.Where(p => p.SupplierGstin.Length > 0).GroupBy(p => p.SupplierGstin).ToDictionary(g => g.Key, g => g.Count());
        var booksPer = books.Where(b => b.Gstin.Length > 0).GroupBy(b => b.Gstin).ToDictionary(g => g.Key, g => g.Count());
        foreach (var b in freeB)
        {
            // Exempt or unregistered purchases. A supplier may still report them, so they were tried above.
            if (b.Tax == 0) { results.Add(new(MatchCategory.NotExpected, $"No tax in books, so there is no credit to look for in {where}", b, null)); continue; }
            var why = b.PossibleDuplicate ? EnteredTwice
                : b.Class == DocClass.BillOfEntry ? $"This import is not in {where}"
                : b.Gstin.Length == 0 ? $"Books have no supplier GSTIN, and no document in {where} has this number and amount"
                : portalPer.TryGetValue(b.Gstin, out var n) ? $"The supplier has {n} document{(n == 1 ? "" : "s")} in {where}, but not this one"
                : $"{where} has nothing from this supplier. They may not have filed yet";
            if (b.DocNo.Length == 0) why += ". The invoice number is missing in books";
            if (b.CarriedFrom.Length > 0) why += $". Booked in {b.CarriedFrom} and still not there";
            results.Add(new(MatchCategory.MissingInPortal, why, b, null));
        }
        foreach (var p in freeP)
        {
            var what = p.Kind switch { DocKind.CreditNote => "credit note", DocKind.DebitNote => "debit note", DocKind.BillOfEntry => "bill of entry", DocKind.Isd => "ISD document", _ => "invoice" };
            var why = p.Kind != DocKind.BillOfEntry && booksPer.TryGetValue(p.SupplierGstin, out var n) ? $"This {what} is not in books. Books have {n} other entr{(n == 1 ? "y" : "ies")} from the supplier" : $"This {what} is not in books{(p.Kind == DocKind.BillOfEntry ? "" : ", and neither is the supplier")}";
            results.Add(new(MatchCategory.MissingInBooks, why + Extra(p), null, p));
        }
        return results;
    }

    private static string? NotExpected(BookDoc b, PortalSource source, DateOnly period, RuleBook rules)
    {
        if (b.Nature == Nature.Reversal) return "An ITC reversal in books. No supplier document is expected";
        if (source == PortalSource.Ims && b.Nature == Nature.ReverseCharge && !rules.ReverseChargeInIms(period)) return "Reverse charge supplies do not come to IMS. They are matched with GSTR-2B";
        if (source == PortalSource.Ims && b.Class == DocClass.BillOfEntry && !rules.ImportGoods(period).InIms) return "Imports were not in IMS for this period. They are matched with GSTR-2B";
        if (b.Nature == Nature.ReverseCharge && b.Gstin.Length == 0) return "Reverse charge from a supplier with no GSTIN. It will not be in GSTR-2B";
        return null;
    }

    private static bool NearGstin(string a, string b)
    {
        if (a.Length == 0) return true;
        if (a.Length != 15 || b.Length != 15) return false;
        return a[2..12] == b[2..12] || a.Zip(b).Count(x => x.First != x.Second) <= 2;
    }

    private static string Extra(PortalDocData p)
    {
        var s = "";
        if (p.Bucket == PortalBucket.Rejected) s += ". It is in the rejected part of GSTR-2B";
        if (p.ItcAvailable == false) s += $". GSTR-2B says ITC is not available{(p.ItcReason.Length > 0 ? ": " + p.ItcReason : "")}";
        if (p.SupplierFiled == false) s += ". The supplier has saved it but not filed yet";
        return s;
    }

    /// <summary>Compares a pair and says every difference found.</summary>
    private static MatchResult Judge(BookDoc b, PortalDocData p, MatchSettings set, string where)
    {
        var small = new List<string>(); var big = new List<string>();
        if (b.Class != DocClass.BillOfEntry && b.Gstin != p.SupplierGstin)
            big.Add(b.Gstin.Length == 0 ? $"books have no GSTIN; {where} has {p.SupplierGstin}" : $"GSTIN is {b.Gstin} in books and {p.SupplierGstin} in {where}");
        if (DocNumber.Exact(b.DocNo) != DocNumber.Exact(p.DocNo))
            small.Add(b.DocNo.Length == 0 ? $"invoice number is missing in books; {where} has {p.DocNo}"
                : DocNumber.Normal(b.DocNo) == DocNumber.Normal(p.DocNo) ? $"invoice number is written differently: {b.DocNo} in books, {p.DocNo} in {where}"
                : p.IsAmendment && DocNumber.Normal(b.DocNo) == DocNumber.Normal(p.OriginalNo) ? $"supplier amended {p.OriginalNo} to {p.DocNo}"
                : DocNumber.Approximate(b.DocNo, p.DocNo) ? $"invoice number is shortened: {b.DocNo} in books, {p.DocNo} in {where}"
                : $"invoice number differs: {b.DocNo} in books, {p.DocNo} in {where}. Matched on date and amount");
        else if (b.FromBillRef) small.Add("matched on Tally's bill reference, because the supplier invoice number is blank");
        if (b.Date is null) small.Add("invoice date is missing in books");
        else if (p.DocDate is { } pd && b.Date != pd)
        {
            var days = Math.Abs(b.Date.Value.DayNumber - pd.DayNumber);
            var t = $"date differs by {days} day{(days == 1 ? "" : "s")}: {b.Date:dd-MM-yyyy} in books, {pd:dd-MM-yyyy} in {where}";
            if (days <= set.DateToleranceDays) small.Add(t); else big.Add(t + $" (limit is {set.DateToleranceDays})");
        }
        if (Math.Abs(b.Tax - p.Tax) <= set.TaxTolerance * 2 && b.Tax != 0 && (b.Igst == 0) != (p.Igst == 0))
            big.Add(b.Igst != 0 ? $"books have IGST but {where} has CGST and SGST" : $"books have CGST and SGST but {where} has IGST");
        else
            foreach (var (name, x, y) in new[] { ("CGST", b.Cgst, p.Cgst), ("SGST", b.Sgst, p.Sgst), ("IGST", b.Igst, p.Igst), ("cess", b.Cess, p.Cess) })
                Amount(name, x, y, set.TaxTolerance);
        if (b.Taxable is { } tv) Amount("taxable value", tv, p.Taxable, set.TaxableTolerance);
        if (p.ReverseCharge != (b.Nature == Nature.ReverseCharge) && p.Source == PortalSource.Gstr2b)
            big.Add(p.ReverseCharge ? "supplier marked it reverse charge but books do not" : "books treat it as reverse charge but the supplier did not");
        void Amount(string name, decimal x, decimal y, decimal limit)
        {
            if (x == y) return;
            var t = $"{name} is {Money.Show(x)} in books and {Money.Show(y)} in {where}, a difference of {Money.Show(Math.Abs(x - y))}";
            if (Math.Abs(x - y) <= limit) small.Add(t + " (rounding)"); else big.Add(t);
        }
        var cat = big.Count > 0 ? MatchCategory.ValueMismatch : small.Count > 0 ? MatchCategory.Probable : MatchCategory.Exact;
        var all = big.Concat(small).ToList();
        var reason = all.Count == 0 ? "GSTIN, number, date and all amounts are the same" : char.ToUpperInvariant(all[0][0]) + string.Join("; ", all)[1..];
        if (b.CarriedFrom.Length > 0) reason += $". Booked in {b.CarriedFrom}";
        return new(cat, reason + Extra(p), b, p);
    }
}
