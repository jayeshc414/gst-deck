using GstDeck.Core;
using GstDeck.Core.Matching;
using GstDeck.Core.Sales;
using GstDeck.Data;

namespace GstDeck.Web;

/// <summary>Words and colours used on more than one screen.</summary>
public static class Show
{
    public static string Date(DateOnly? d) => d?.ToString("dd MMM yyyy", System.Globalization.CultureInfo.InvariantCulture) ?? "";
    public static string Month(DateOnly d) => d.ToString("MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
    public static string Money(decimal? v) => v is { } x ? Core.Money.Show(x) : "";
    public static string Stage(Stage s) => s switch { Data.Stage.NotStarted => "Not started", Data.Stage.DataReceived => "Data received", Data.Stage.InReview => "In review", _ => s.ToString() };
    public static string StageColour(Stage s) => s switch { Data.Stage.NotStarted => "grey", Data.Stage.DataReceived => "blue", Data.Stage.Working => "amber", Data.Stage.InReview => "violet", _ => "green" };
    public static string MatchColour(MatchCategory c) => c switch { MatchCategory.Exact => "green", MatchCategory.Probable => "blue", MatchCategory.NotExpected => "grey", MatchCategory.ValueMismatch => "amber", _ => "red" };
    public static string CompareColour(CompareKind c) => c switch { CompareKind.Same => "green", CompareKind.Differs => "amber", _ => "red" };
    /// <summary>The address of a step of a sales return.</summary>
    public static string SalesUrl(int workspaceId, int returnId, string step = "") => $"/sales/{workspaceId}{(step.Length > 0 ? "/" + step : "")}?r={returnId}";
    public static string Size(long b) => b < 1 << 20 ? $"{Math.Max(1, b >> 10)} KB" : $"{b / 1048576.0:0.0} MB";
}
