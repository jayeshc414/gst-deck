using System.Text.RegularExpressions;
using GstDeck.Core.Imports.Tally;

namespace GstDeck.Core.Sales;

/// <summary>Names in the client's TallyPrime that can be chosen for one purpose.</summary>
public enum TallyList { VoucherType, SalesAccount, TaxAccount, RoundOff, Party }

/// <summary>The voucher types, accounts and items of a client's TallyPrime, as an export has them.</summary>
public sealed partial class TallyBooks
{
    private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"inter|igst|\boms\b|outside|central|other state", I)] private static partial Regex OutRx();
    [GeneratedRegex(@"intra|local|within|cgst|sgst|home state", I)] private static partial Regex InRx();
    [GeneratedRegex(@"export|\bsez\b|deemed|internat|overseas|foreign|\blut\b|return|discount|advance", I)] private static partial Regex SpecialRx();
    [GeneratedRegex(@"consumer|counter|b2c|unregistered|cash sale|walk.?in", I)] private static partial Regex ConsumerRx();
    private static readonly string[] Income = ["Sales Accounts", "Direct Incomes", "Indirect Incomes"], Costs = ["Indirect Expenses", "Indirect Incomes", "Direct Expenses", "Direct Incomes"], Buyers = ["Sundry Debtors", "Cash-in-Hand"];

    private readonly Dictionary<string, LedgerClass?> _classes;
    private readonly Dictionary<TallyList, string[]> _names;
    private readonly Dictionary<string, string> _items, _all;
    private readonly ILookup<string, string> _byGstin;
    private readonly IReadOnlyCollection<decimal> _rates;

    internal TallyMasters Masters { get; }
    public string Company => Masters.Company;

    /// <param name="saved">What a person said about the client's GST accounts.</param>
    public static TallyBooks Read(string path, IReadOnlyDictionary<string, LedgerClass> saved, IEnumerable<decimal> rates, CancellationToken ct = default) => new(TallyMasters.Read(path, sales: true, ct), saved, [.. rates]);

    private TallyBooks(TallyMasters m, IReadOnlyDictionary<string, LedgerClass> saved, IReadOnlyCollection<decimal> rates)
    {
        (Masters, _rates) = (m, rates);
        _classes = m.Ledgers.ToDictionary(l => l.Key, l => LedgerRules.Classify(l.Key, m.Chain(l.Key), l.Value.DutyHead, rates, saved.GetValueOrDefault(l.Key)), StringComparer.Ordinal);
        static Dictionary<string, string> Any(IEnumerable<string> names) => names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        (_items, _all) = (Any(m.Items.Keys), Any(m.Ledgers.Keys));
        _byGstin = m.Ledgers.Where(l => l.Value.Gstin.Length > 0 && IsBuyer(l.Key)).OrderBy(l => l.Key, StringComparer.Ordinal).ToLookup(l => l.Value.Gstin, l => l.Key);

        string[] In(Func<string, bool> ok) => [.. m.Ledgers.Keys.Where(ok).Order(StringComparer.OrdinalIgnoreCase)];
        bool Tax(string l) => _classes[l] is { Use: not LedgerUse.Ignore };
        var types = m.Types.Where(t => m.BaseType(t) is "Sales" or "Credit Note" or "Debit Note").Order(StringComparer.OrdinalIgnoreCase).ToArray();
        _names = new()
        {
            [TallyList.VoucherType] = types.Length > 0 ? types : ["Credit Note", "Debit Note", "Sales"],
            [TallyList.SalesAccount] = In(l => m.InGroup(l, Income) && !Tax(l) && !LedgerRules.IsRoundOff(l)),
            [TallyList.TaxAccount] = In(l => _classes[l] is { Use: LedgerUse.Output or LedgerUse.Both or LedgerUse.Unclassified }),
            [TallyList.RoundOff] = [.. In(l => LedgerRules.IsRoundOff(l) && !Tax(l)).Concat(In(l => m.InGroup(l, Costs) && !Tax(l))).Distinct()],
            [TallyList.Party] = In(IsBuyer),
        };
    }

    public IReadOnlyList<string> Names(TallyList list) => _names[list];

    // ---- buyers ----------------------------------------------------------
    private bool IsBuyer(string ledger) => Masters.InGroup(ledger, Buyers);
    internal bool Has(string account) => _all.ContainsKey(account);
    internal IReadOnlyList<string> WithGstin(string gstin) => [.. _byGstin[gstin]];
    /// <summary>A buyer's account with this name that has no GSTIN. Blank when there is none.</summary>
    internal string WithoutGstin(string name) => _all.GetValueOrDefault(name) is { } l && IsBuyer(l) && Masters.Ledgers[l].Gstin.Length == 0 ? l : "";

    /// <summary>The state as this TallyPrime writes it.</summary>
    internal string State(string code) => StateNames.GetValueOrDefault(code) ?? States.Name(code);
    private Dictionary<string, string> StateNames => field ??= Masters.Ledgers.Values.Select(l => l.State).Where(s => s.Length > 0).Distinct().Select(s => (Code: States.Parse(s), Name: s)).Where(s => s.Code is not null).GroupBy(s => s.Code!).ToDictionary(g => g.Key, g => g.First().Name);

    // ---- items -----------------------------------------------------------
    /// <summary>The stock item of a row with its unit, if it has the same unit, HSN code and rate there. Otherwise null.</summary>
    /// <param name="unitCode">The portal's code for a unit.</param>
    internal (string Item, string Unit)? ItemOf(SaleLine l, Func<string, string?> unitCode)
    {
        if (l.Item.Length == 0 || l.Quantity == 0 || _items.GetValueOrDefault(l.Item) is not { } item) return null;
        var unit = Masters.Items[item].Unit;
        if (Masters.Units.GetValueOrDefault(unit) is not { Big.Length: 0 } u || (unitCode(u.Code) ?? unitCode(unit)) != l.Unit) return null;
        var (hsn, kind, rate) = Masters.ItemFacts(item, l.Date ?? DateOnly.MaxValue);
        return hsn.Length > 0 && hsn != l.Hsn || kind != TaxKind.NotGiven && kind != l.Kind || rate is { } r && !l.NoTaxKind && r != l.Rate ? null : (item, unit);
    }

    // ---- what fits -------------------------------------------------------
    // Only a name that says what it is for is suggested, and only when it is the only one. A person confirms it in any case.
    private static string Only(IEnumerable<string> names) => names.ToList() is [var one] ? one : "";

    internal string Type(string standard)
    {
        var all = _names[TallyList.VoucherType].Where(t => Masters.BaseType(t) == standard).ToList();
        return all.Contains(standard) ? standard : Only(all);
    }
    internal string RoundOff() => Only(_names[TallyList.RoundOff].Where(LedgerRules.IsRoundOff));
    internal string Consumers() => Only(_names[TallyList.Party].Where(l => ConsumerRx().IsMatch(l))) is { Length: > 0 } one ? one : Only(_names[TallyList.Party].Where(l => Masters.InGroup(l, "Cash-in-Hand")));

    internal string Tax(TaxHead head, decimal rate)
    {
        var fit = _names[TallyList.TaxAccount].Where(l => _classes[l] is { Use: LedgerUse.Output or LedgerUse.Both } c && c.Head == head).ToList();
        foreach (var some in new[] { fit.Where(l => _classes[l]!.Rate == rate), fit.Where(l => _classes[l]!.Rate is null && !l.Contains('%')) })
            if (some.ToList() is { Count: > 0 } there) return Only(there) is { Length: > 0 } one ? one : Only(there.Where(l => _classes[l]!.Use == LedgerUse.Output));
        return "";
    }

    internal string Sales(TaxKind kind, decimal rate, bool inter)
    {
        var all = _names[TallyList.SalesAccount].Where(l => Masters.InGroup(l, "Sales Accounts") && !SpecialRx().IsMatch(l))
            .Select(l => (Name: l, Kind: SaleWords.Tax(l) ?? TaxKind.Taxable, Rate: LedgerRules.ReadRate(l, TaxHead.Igst, _rates), Out: OutRx().IsMatch(l), In: InRx().IsMatch(l))).ToList();
        if (kind is not (TaxKind.Taxable or TaxKind.NotGiven)) return Only(all.Where(a => a.Kind == kind).Select(a => a.Name));
        var taxed = all.Where(a => a.Kind == TaxKind.Taxable).ToList();
        foreach (var some in new[] { taxed.Where(a => a.Rate == rate).ToList(), taxed.Where(a => a.Rate is null && !a.Name.Contains('%')).ToList() })
        {
            if (Only(some.Where(a => inter ? a.Out && !a.In : a.In && !a.Out).Select(a => a.Name)) is { Length: > 0 } sure) return sure;
            if (Only(some.Where(a => !a.Out && !a.In).Select(a => a.Name)) is { Length: > 0 } open) return open;
        }
        return "";
    }
}
