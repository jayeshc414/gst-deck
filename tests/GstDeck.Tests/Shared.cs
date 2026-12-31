using System.Text.Json;
using GstDeck.Core;
using GstDeck.Core.Imports.Tally;

namespace GstDeck.Tests;

public static class T
{
    public static readonly RuleBook Rules = RuleBook.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "rules", "gst-rules.json")));
    public static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "samples", name);
    public static readonly JsonElement Expected = JsonDocument.Parse(File.ReadAllText(Sample("expected.json"))).RootElement;
    public static DateOnly D(int y, int m, int d) => new(y, m, d);
    public static readonly TaxPeriod Oct = new(D(2026, 10, 1), FilerType.Monthly);
    public static readonly Dictionary<string, LedgerClass> Trap = new() { ["CGST 9%"] = new(LedgerUse.Input, TaxHead.Cgst, 18, ""), ["SGST 9%"] = new(LedgerUse.Input, TaxHead.Sgst, 18, "") };

    public static string Temp(string text, string ext = ".xml") { var p = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ext); File.WriteAllText(p, text); return p; }
}
