using GstDeck.Core.Imports;

namespace GstDeck.Core.Sales;

/// <summary>One value of a sale before tax: an item, a sales account or a charge.</summary>
internal sealed class SaleBase
{
    public decimal Amount { get; init; }
    /// <summary>The GST rate that the books give for it. Null when they do not say.</summary>
    public decimal? Rate { get; set; }
    public TaxKind Kind { get; set; }
    public string Hsn { get; init; } = "";
    public string Item { get; init; } = "";
    public string Unit { get; init; } = "";
    public decimal Quantity { get; init; }
    public string Ledger { get; init; } = "";
    /// <summary>A discount or charge that may or may not be part of the taxable value.</summary>
    public bool Extra { get; init; }
}

/// <summary>Splits one document into GST rates. GSTR-1 needs the value for each rate, but many books give only the tax for each rate.</summary>
internal static class RateSplit
{
    private static decimal Gst(SaleSum s) => s.Igst + s.Cgst + s.Sgst;
    /// <summary>Tax is rounded to paise, so a value worked back from it can be a little off, and more so at a low rate.</summary>
    private static decimal Slack(IEnumerable<decimal> rates) => rates.Where(r => r > 0).Sum(r => 1 + 1 / r);
    private static bool Fits(decimal value, decimal rate, decimal tax) => Math.Abs(Math.Abs(value * rate / 100) - Math.Abs(tax)) <= Math.Max(1m, Math.Abs(tax) * 0.001m);

    /// <summary>A sheet with columns such as "CGST 9%" and "CGST 2.5%", and often one value for the whole row.</summary>
    public static List<(SaleSum Sum, decimal? Rate)> Columns(Dictionary<decimal, SaleSum> parts, SaleSum plain, decimal[] rates)
    {
        var res = parts.ToDictionary();
        var rest = plain.Taxable;
        foreach (var r in parts.Keys.Where(r => r > 0 && parts[r].Taxable == 0))
        {
            var value = Money.Round(Gst(parts[r]) * 100 / r);
            res[r] = parts[r] with { Taxable = value }; rest -= value;
        }
        var big = res.MaxBy(r => Math.Abs(r.Value.Total)).Key;
        if (Math.Abs(rest) <= Slack(res.Keys)) { res[big] += new SaleSum(rest, 0, 0, 0, 0); rest = 0; }
        if (Gst(plain) == 0) res[big] += new SaleSum(0, 0, 0, 0, plain.Cess);
        var list = res.OrderBy(r => r.Key).Select(r => (r.Value, (decimal?)r.Key)).ToList();
        if (Gst(plain) != 0) list.Add((plain with { Taxable = rest }, Rates.FromAmounts(rest, Gst(plain), rates)));
        else if (rest != 0) list.Add((new(rest, 0, 0, 0, 0), null)); // a value without tax, for a person to explain
        return list;
    }

    /// <summary>
    /// A voucher from the books: its values, and its tax by rate. The key is null for a tax account that does not name its rate.
    /// The tax decides. The rate held in an item's master is used only when it agrees with the tax in the voucher.
    /// </summary>
    public static List<(SaleBase Base, SaleSum Sum, decimal? Rate)> Voucher(IReadOnlyList<SaleBase> all, IReadOnlyDictionary<decimal, SaleSum> named, SaleSum unnamed, decimal[] rates, out List<SaleBase> outside)
    {
        outside = [];
        if (named.Values.Sum(Gst) + Gst(unnamed) == 0 && all.FirstOrDefault(b => !b.Extra) is { } main && all.All(b => b.Extra || b.Kind == main.Kind && b.Rate == main.Rate))
            foreach (var b in all.Where(b => b.Extra && b.Kind == TaxKind.NotGiven)) (b.Kind, b.Rate) = (main.Kind, main.Rate); // freight on an exempt sale is exempt too
        var free = all.Where(b => b.Kind is TaxKind.NilRated or TaxKind.Exempt or TaxKind.NonGst).ToList();
        var bases = all.Except(free).Where(b => b.Amount != 0).ToList();
        if (free.Count + bases.Count == 0) return all.Count == 0 ? [] : [(all[0], new SaleSum(), 0m)]; // an invoice for nothing still has a number
        var tax = named.Values.Sum(Gst) + Gst(unnamed);
        var lines = free.Select(b => (b, new SaleSum(b.Amount, 0, 0, 0, 0), (decimal?)0m)).ToList();
        if (tax == 0)
        {
            lines.AddRange(bases.Select(b => (b, new SaleSum(b.Amount, 0, 0, 0, 0), b.Rate ?? (decimal?)0m)));
            AddCess(lines, named.Values.Sum(s => s.Cess) + unnamed.Cess);
            return Spread(lines);
        }
        var plan = Plan(bases, named, unnamed, rates);
        if (plan is null && bases.Any(b => b.Extra))
        {
            var core = bases.Where(b => !b.Extra).ToList();
            if (core.Count > 0 && Plan(core, named, unnamed, rates) is { } p) { plan = p; outside = bases.Where(b => b.Extra).ToList(); }
        }
        if (plan is null)
        {
            // The rates of the items are not known. The value of each rate is worked back from its tax.
            var value = bases.Sum(b => b.Amount);
            var back = named.Where(n => n.Key > 0 && Gst(n.Value) != 0).ToDictionary(n => n.Key, n => n.Value with { Taxable = Money.Round(Gst(n.Value) * 100 / n.Key) });
            var rest = value - back.Values.Sum(s => s.Taxable);
            var one = Blend(bases, value);
            if (Gst(unnamed) == 0 && back.Count > 0 && (Math.Abs(rest) <= Slack(back.Keys) || Math.Sign(rest) == Math.Sign(value) && Math.Abs(rest) < Math.Abs(value)))
            {
                if (Math.Abs(rest) <= Slack(back.Keys)) { var big = back.MaxBy(b => Math.Abs(b.Value.Taxable)).Key; back[big] += new SaleSum(rest, 0, 0, 0, 0); rest = 0; }
                lines.AddRange(back.OrderBy(b => b.Key).Select(b => (one, b.Value, (decimal?)b.Key)));
                if (rest != 0) lines.Add((one, new(rest, 0, 0, 0, 0), null));
                AddCess(lines, unnamed.Cess);
            }
            else
            {
                var sum = named.Values.Aggregate(unnamed, (a, b) => a + b);
                lines.Add((one, sum with { Taxable = value }, Rates.FromAmounts(value, Gst(sum), rates)));
            }
            return lines;
        }

        // A charge or discount that carries no tax is not part of the taxable value.
        outside.AddRange(plan.Where(p => p.Rate == 0 && p.Base is { Extra: true, Rate: not 0 }).Select(p => p.Base));
        plan.RemoveAll(p => p.Rate == 0 && p.Base is { Extra: true, Rate: not 0 });

        // Each rate's tax is shared between its items by value. The last paise go to the largest item.
        var byRate = plan.GroupBy(p => p.Rate).ToList();
        var due = byRate.Sum(g => g.Sum(x => x.Base.Amount) * g.Key / 100);
        foreach (var g in byRate)
        {
            var list = g.OrderBy(x => Math.Abs(x.Base.Amount)).ToList();
            var value = list.Sum(x => x.Base.Amount);
            var sum = named.GetValueOrDefault(g.Key) + (Gst(unnamed) == 0 || due == 0 ? new SaleSum() : ReferenceEquals(g, byRate[^1])
                ? unnamed - byRate.SkipLast(1).Aggregate(new SaleSum(), (a, x) => a + Share(unnamed, x.Sum(y => y.Base.Amount) * x.Key / 100, due)) : Share(unnamed, value * g.Key / 100, due));
            sum = sum with { Taxable = 0, Cess = 0 };
            var given = new SaleSum();
            for (var i = 0; i < list.Count; i++)
            {
                var part = i == list.Count - 1 ? sum - given : Share(sum, list[i].Base.Amount, value);
                given += part;
                lines.Add((list[i].Base, part with { Taxable = list[i].Base.Amount }, g.Key));
            }
        }
        AddCess(lines, named.Values.Sum(s => s.Cess) + unnamed.Cess);
        return Spread(lines);
    }

    private static SaleSum Share(SaleSum s, decimal part, decimal of) => of == 0 ? s : new(Money.Round(s.Taxable * part / of), Money.Round(s.Igst * part / of), Money.Round(s.Cgst * part / of), Money.Round(s.Sgst * part / of), Money.Round(s.Cess * part / of));

    /// <summary>Freight, packing or a discount without a code of its own belongs to the goods. It is shared among the items with the same rate, by value, as Tally does.</summary>
    private static List<(SaleBase Base, SaleSum Sum, decimal? Rate)> Spread(List<(SaleBase Base, SaleSum Sum, decimal? Rate)> lines)
    {
        static TaxKind Free(SaleBase b) => b.Kind == TaxKind.Taxable ? TaxKind.NotGiven : b.Kind;
        foreach (var x in lines.Where(l => l.Base is { Extra: true, Hsn.Length: 0 }).ToList())
        {
            var goods = Enumerable.Range(0, lines.Count).Where(i => !lines[i].Base.Extra && lines[i].Rate == x.Rate && Free(lines[i].Base) == Free(x.Base) && lines[i].Sum.Taxable != 0).OrderBy(i => Math.Abs(lines[i].Sum.Taxable)).ToList();
            var value = goods.Sum(i => lines[i].Sum.Taxable);
            if (value == 0) continue;
            var given = new SaleSum();
            foreach (var i in goods)
            {
                var part = i == goods[^1] ? x.Sum - given : Share(x.Sum, lines[i].Sum.Taxable, value);
                given += part; lines[i] = lines[i] with { Sum = lines[i].Sum + part };
            }
            lines.Remove(x);
        }
        return lines;
    }

    private static void AddCess(List<(SaleBase Base, SaleSum Sum, decimal? Rate)> lines, decimal cess)
    {
        if (cess == 0 || lines.Count == 0) return;
        var i = lines.IndexOf(lines.MaxBy(l => Math.Abs(l.Sum.Tax)));
        lines[i] = lines[i] with { Sum = lines[i].Sum + new SaleSum(0, 0, 0, 0, cess) };
    }

    /// <summary>One value standing for several, keeping only the details they share.</summary>
    private static SaleBase Blend(List<SaleBase> b, decimal value)
    {
        string Same(Func<SaleBase, string> of) => b.Select(of).Distinct().Count() == 1 ? of(b[0]) : "";
        return new() { Amount = value, Hsn = Same(x => x.Hsn), Item = Same(x => x.Item), Unit = Same(x => x.Unit), Quantity = b.Select(x => x.Unit).Distinct().Count() == 1 ? b.Sum(x => x.Quantity) : 0, Ledger = string.Join(", ", b.Select(x => x.Ledger).Where(l => l.Length > 0).Distinct()) };
    }

    /// <summary>A rate for every value that agrees with the tax charged, or null when there is none.</summary>
    private static List<(SaleBase Base, decimal Rate)>? Plan(List<SaleBase> bases, IReadOnlyDictionary<decimal, SaleSum> named, SaleSum unnamed, decimal[] rates)
    {
        if (bases.Count == 0) return null;
        var loose = Gst(unnamed);
        bool Good(List<(SaleBase Base, decimal Rate)> plan)
        {
            var by = plan.GroupBy(p => p.Rate).ToDictionary(g => g.Key, g => g.Sum(x => x.Base.Amount));
            if (loose == 0) return by.Keys.Union(named.Keys).All(r => Fits(by.GetValueOrDefault(r), r, Gst(named.GetValueOrDefault(r))));
            var over = by.Sum(b => b.Value * b.Key / 100) - named.Values.Sum(Gst);
            return Math.Abs(over - loose) <= Math.Max(1m, Math.Abs(loose) * 0.001m) && named.All(n => Math.Abs(by.GetValueOrDefault(n.Key) * n.Key / 100) >= Math.Abs(Gst(n.Value)) - 1);
        }
        // 1. The rates that the books give.
        if (bases.All(b => b.Rate is not null) && bases.Select(b => (b, b.Rate!.Value)).ToList() is var given && Good(given)) return given;
        // 2. One rate for everything.
        var value = bases.Sum(b => b.Amount);
        var single = named.Count == 1 && loose == 0 ? named.Keys.First() : named.Count == 0 && value != 0 ? Rates.Snap(Math.Abs(loose * 100 / value), rates) : null;
        if (single is { } r && bases.Select(b => (b, r)).ToList() is var same && Good(same)) return same;
        // 3. The values without a rate all carry the same one, for example freight on goods.
        if (bases.Any(b => b.Rate is null) && bases.Any(b => b.Rate is not null))
            foreach (var t in named.Keys.Concat(rates).Distinct())
                if (bases.Select(b => (b, b.Rate ?? t)).ToList() is var mixed && Good(mixed)) return mixed;
        // 4. Only some of the values carry tax. It is taken only when exactly one choice fits.
        return named.Count > 0 && loose == 0 && bases.Count is > 1 and <= 12 ? Choose(bases, named) : null;
    }

    private static List<(SaleBase Base, decimal Rate)>? Choose(List<SaleBase> bases, IReadOnlyDictionary<decimal, SaleSum> named)
    {
        var left = bases.ToList(); var plan = new List<(SaleBase, decimal)>();
        foreach (var (rate, sum) in named.Where(n => n.Key > 0 && Gst(n.Value) != 0).OrderByDescending(n => n.Key))
        {
            var found = 0;
            for (var pick = 1; pick < 1 << left.Count; pick++)
            {
                if (!Fits(left.Where((_, i) => (pick >> i & 1) == 1).Sum(b => b.Amount), rate, Gst(sum))) continue;
                if (found != 0) return null;
                found = pick;
            }
            if (found == 0) return null;
            plan.AddRange(left.Where((_, i) => (found >> i & 1) == 1).Select(b => (b, rate)));
            left = left.Where((_, i) => (found >> i & 1) == 0).ToList();
        }
        plan.AddRange(left.Select(b => (b, 0m)));
        return plan;
    }
}
