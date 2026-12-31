using System.Text.RegularExpressions;

namespace GstDeck.Core.Sales;

/// <summary>One row of Table 13, the list of documents issued.</summary>
public sealed record IssuedRow(int Nature, string From, string To, int Total, int Cancelled)
{
    public const int Invoices = 1, DebitNotes = 4, CreditNotes = 5, Receipts = 6;
    public int Net => Total - Cancelled;
    /// <summary>The portal's own names, in its order.</summary>
    public static readonly IReadOnlyDictionary<int, string> Natures = new Dictionary<int, string>
    {
        [1] = "Invoices for outward supply", [2] = "Invoices for inward supply from unregistered person", [3] = "Revised Invoice", [4] = "Debit Note", [5] = "Credit Note", [6] = "Receipt voucher", [7] = "Payment Voucher", [8] = "Refund voucher",
        [9] = "Delivery Challan for job work", [10] = "Delivery Challan for supply on approval", [11] = "Delivery Challan in case of liquid gas", [12] = "Delivery Challan in cases other than by way of supply (excluding at S no. 9 to 11)",
    };
    public static int NatureOf(SaleDoc d) => d switch { SaleDoc.CreditNote => CreditNotes, SaleDoc.DebitNote => DebitNotes, SaleDoc.AdvanceReceived => Receipts, _ => Invoices };
}

/// <summary>A run of numbers of one kind, such as INV/001/26-27 to INV/120/26-27, with those that are not in the sales.</summary>
public sealed record NumberSeries(IssuedRow Row, List<string> Missing);

/// <summary>Works out Table 13 from the document numbers.</summary>
public static partial class Series
{
    [GeneratedRegex(@"\d+")] private static partial Regex DigitsRx();
    /// <summary>A larger jump than this starts a new series.</summary>
    private const long Jump = 50;

    /// <param name="used">Documents of the period, with their numbers.</param>
    /// <param name="cancelled">Numbers that the books show as cancelled.</param>
    /// <param name="missingAreCancelled">False when the period also has sales without a number, because the missing numbers are probably theirs.</param>
    /// <param name="other">Documents of other periods. A number of theirs is not missing, but it does not make a series longer.</param>
    public static List<NumberSeries> Find(IEnumerable<(SaleDoc Doc, string Number)> used, IEnumerable<(SaleDoc Doc, string Number)> cancelled, bool missingAreCancelled = true, IEnumerable<(SaleDoc Doc, string Number)>? other = null)
    {
        var known = (other ?? []).Select(x => (IssuedRow.NatureOf(x.Doc), x.Number.Trim().ToUpperInvariant())).ToHashSet();
        var all = used.Select(x => (Nature: IssuedRow.NatureOf(x.Doc), Number: x.Number.Trim(), Cancelled: false)).Concat(cancelled.Select(x => (Nature: IssuedRow.NatureOf(x.Doc), Number: x.Number.Trim(), Cancelled: true)))
            .Where(x => x.Number.Length > 0).GroupBy(x => (x.Nature, Key: x.Number.ToUpperInvariant())).Select(g => (g.Key.Nature, g.First().Number, Cancelled: g.All(x => x.Cancelled))).ToList();
        var res = new List<NumberSeries>();
        foreach (var shape in all.GroupBy(x => (x.Nature, Shape: DigitsRx().Replace(x.Number, "#").ToUpperInvariant())))
        {
            var docs = shape.Select(x => (x.Number, x.Cancelled, Runs: DigitsRx().Matches(x.Number).ToList())).ToList();
            var runs = docs[0].Runs.Count;
            if (runs == 0) { res.AddRange(docs.Select(d => new NumberSeries(new(shape.Key.Nature, d.Number, d.Number, 1, d.Cancelled ? 1 : 0), []))); continue; }
            // The counter is the part that changes most. The year and the month stay the same.
            var at = Enumerable.Range(0, runs).OrderByDescending(i => docs.Select(d => d.Runs[i].Value).Distinct().Count()).ThenByDescending(i => i).First();
            foreach (var g in docs.GroupBy(d => string.Join('|', d.Runs.Where((_, i) => i != at).Select(r => r.Value))))
            {
                var list = g.Select(d => (d.Number, d.Cancelled, Run: d.Runs[at], N: long.TryParse(d.Runs[at].Value, out var n) ? n : 0)).OrderBy(d => d.N).ToList();
                for (int from = 0, i = 1; i <= list.Count; i++)
                {
                    if (i < list.Count && list[i].N - list[i - 1].N <= Jump) continue;
                    res.Add(Range(shape.Key.Nature, list[from..i], missingAreCancelled, known)); from = i;
                }
            }
        }
        return [.. res.OrderBy(r => r.Row.Nature).ThenBy(r => r.Row.From, StringComparer.OrdinalIgnoreCase)];
    }

    private static NumberSeries Range(int nature, List<(string Number, bool Cancelled, Match Run, long N)> list, bool missingAreCancelled, HashSet<(int, string)> known)
    {
        var (first, last) = (list[0], list[^1]);
        var width = first.Run.Length == last.Run.Length ? first.Run.Length : 0;
        var seen = list.Select(x => x.N).ToHashSet(); var missing = new List<string>();
        for (var n = first.N; n <= last.N; n++) if (!seen.Contains(n)) missing.Add(first.Number[..first.Run.Index] + n.ToString().PadLeft(width, '0') + first.Number[(first.Run.Index + first.Run.Length)..]);
        var elsewhere = missing.RemoveAll(m => known.Contains((nature, m.ToUpperInvariant())));
        return new(new(nature, first.Number, last.Number, list.Count + missing.Count + elsewhere, list.Count(x => x.Cancelled) + (missingAreCancelled ? missing.Count : 0)), missing);
    }
}
