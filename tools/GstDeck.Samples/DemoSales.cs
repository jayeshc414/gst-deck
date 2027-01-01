using GstDeck.Core;
using GstDeck.Core.Sales;

namespace GstDeck.Samples;

/// <summary>
/// Made-up sales for the clients of the online demo. All sell in the same pattern, each with its own goods and buyers:
/// 14 invoice numbers a month and one credit note, to registered buyers and to consumers, in the client's state and outside it.
/// </summary>
/// <param name="Prefix">Starts the invoice numbers, which go on from month to month.</param>
/// <param name="Far">Another state that consumers buy from. Blank for a local business.</param>
/// <param name="First">With the price of one and the usual quantity of a sale.</param>
/// <param name="Buyers">Three registered buyers, two of them in the client's state.</param>
public sealed record DemoSales(string Prefix, string Far, (Goods What, decimal Price, int Usual) First, (Goods What, decimal Price, int Usual) Second, (string Name, string State)[] Buyers, bool Exports = false, bool EInvoices = false)
{
    /// <summary>The number that is cancelled in October, so that one is missing in the list.</summary>
    public const int CancelledOne = 10;
    /// <summary>Two that the client has not entered in Tally yet, if it uses Tally.</summary>
    private static readonly int[] NotEntered = [5, 13];

    public sealed record Made(List<Sold> Rows, List<(string No, DateOnly Date)> Cancelled, List<Sold> InTally)
    {
        public SaleSum Sum => new(Rows.Sum(r => r.Taxable), Rows.Sum(r => r.Igst), Rows.Sum(r => r.Cgst), Rows.Sum(r => r.Sgst), 0);
    }

    /// <param name="seed">Of the client, so that no two clients sell the same.</param>
    public Made Month(string state, int seed, DateOnly month)
    {
        var r = new Random(seed * 100 + month.Month); var since = (month.Year - 2026) * 12 + month.Month - 4; var rows = new List<Sold>(); var made = new Made(rows, [], []);
        string No(int i) => $"{Prefix}/26-27/{since * 14 + i:0000}"; DateOnly Day(int i) => month.AddDays(2 * i - 1);
        var by = Buyers.Select((b, k) => new Buyer(b.Name, SampleSet.MadeUp(b.State, seed * 100 + 50 + k), States.All[b.State])).ToArray();
        Buyer home = new("Cash sale", "", States.All[state]), far = Far.Length > 0 ? new("Cash sale", "", States.All[Far]) : home, trust = new("Sample Trust", "", far.Place), abroad = new("Sample Overseas Shop", "", "Foreign country", "Export without payment");

        Sell(1, by[0], (First, 1)); Sell(2, by[1], (First, 0.5m), (Second, 0.5m)); Sell(3, home, (Second, 0.05m)); Sell(4, by[2], (Second, 1)); Sell(5, by[0], (Second, 0.8m)); Sell(6, far, (First, 0.04m)); Sell(7, by[1], (First, 0.9m));
        if (Far.Length > 0) Sell(8, trust, (First with { Usual = (int)Math.Ceiling(160000 / First.Price) }, 1)); else Sell(8, by[2], (First, 1.2m)); // a large sale to a consumer in another state is listed by invoice
        Sell(9, home, (First, 0.06m)); Sell(CancelledOne, by[2], (First, 0.7m)); Sell(11, by[0], (First, 0.6m), (Second, 0.4m));
        if (Exports) Sell(12, abroad, (First, 1.5m)); else Sell(12, home, (Second, 0.04m));
        Sell(13, by[1], (Second, 1.1m)); Sell(14, by[0], (First, 1.1m));

        var old = rows.First(x => x.No == No(1)); var back = old.Quantity == 0 ? 0 : Math.Max(1, Math.Round(old.Quantity / 10)); var value = old.Quantity == 0 ? old.Taxable / 10 : back * First.Price;
        rows.Add(Row($"{Prefix}/CN/{since + 1:00}", month.AddDays(20), old.To, old.What, -back, -value, Sold.Note) with { OldNo = old.No, OldDate = old.Date });
        if (month.Month == 10) { made.Cancelled.Add((No(CancelledOne), Day(CancelledOne))); rows.RemoveAll(x => x.No == No(CancelledOne)); }
        made.InTally.AddRange(rows.Where(x => !NotEntered.Any(i => x.No == No(i))));
        return made;

        void Sell(int i, Buyer to, params ((Goods What, decimal Price, int Usual) Of, decimal Times)[] items)
        {
            var parts = items.Select(x => (x.Of.What, Count: Math.Max(1, Math.Round(x.Of.Usual * x.Times * (decimal)(0.7 + 0.6 * r.NextDouble()))), x.Of.Price)).Select(x => Row(No(i), Day(i), to, x.What, x.What.Unit.Length == 0 ? 0 : x.Count, x.Count * x.Price)).ToList();
            var total = parts.Sum(p => p.Total); rows.AddRange(parts.Select(p => p with { Total = total }));
        }
        Sold Row(string no, DateOnly on, Buyer to, Goods what, decimal quantity, decimal taxable, string doc = Sold.Invoice)
        {
            if (to.Abroad) return new(no, on, to, what with { Rate = null }, quantity, taxable, 0, 0, 0, taxable, doc) { Port = "INNSA1", Bill = $"{5400000 + on.DayNumber}", BillDate = on.AddDays(1) };
            var half = Math.Round(taxable * (what.Rate ?? 0) / 200, 2, MidpointRounding.AwayFromZero); var local = to.Place == home.Place;
            return new(no, on, to, what, quantity, taxable, local ? 0 : 2 * half, local ? half : 0, local ? half : 0, taxable + 2 * half, doc);
        }
    }
}
