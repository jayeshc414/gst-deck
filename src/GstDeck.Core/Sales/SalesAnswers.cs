namespace GstDeck.Core.Sales;

/// <summary>What people have already said about a client's units, items and accounts. It is used again each month, so nobody is asked twice.</summary>
public sealed class SalesAnswers
{
    public Dictionary<string, string> Units { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>HSN code for an item. The key also holds the code that the file gave, so a wrong code can be put right.</summary>
    public Dictionary<string, string> Hsn { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What an item or sales account without tax is.</summary>
    public Dictionary<string, TaxKind> Kinds { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What an income account without GST is. "Not given" means that it is not a sale.</summary>
    public Dictionary<string, TaxKind> Income { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>State code for a place that the file writes in another way, such as "Bangalore".</summary>
    public Dictionary<string, string> Places { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static string HsnKey(SaleLine l) => $"{Name(l)}|{l.Hsn}";
    /// <summary>The item, or the sales account when the file names no item.</summary>
    public static string Name(SaleLine l) => l.Item.Length > 0 ? l.Item : l.Ledgers;

    /// <param name="codes">The portal's unit codes.</param>
    public void Apply(IEnumerable<SaleLine> lines, IReadOnlyDictionary<string, string> codes)
    {
        foreach (var l in lines)
        {
            if (Hsn.TryGetValue(HsnKey(l), out var code)) l.Hsn = code;
            // Services have no unit and no quantity.
            if (Sales.Hsn.IsService(l.Hsn)) (l.Unit, l.Quantity) = (Unit.None, 0);
            else if (l.Unit.Length > 0) l.Unit = Units.GetValueOrDefault(l.Unit) ?? Unit.Find(l.Unit, codes) ?? l.Unit;
            if (l.PlaceOfSupply.Length > 0 && Places.TryGetValue(l.PlaceOfSupply, out var place)) l.PlaceOfSupply = place;
            if (l.Kind == TaxKind.NotGiven && l.Tax == 0 && Kinds.TryGetValue(Name(l), out var kind)) l.Kind = kind;
        }
    }
}
