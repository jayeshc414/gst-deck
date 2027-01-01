using GstDeck.Core.Sales;
using GstDeck.Data;
using GstDeck.Data.Services;
using GstDeck.Web.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace GstDeck.Web.Components.Sales;

/// <summary>Shared by the step pages of a GSTR-1 or monthly file.</summary>
public abstract class SaleBase : PageBase
{
    [Inject] protected SalesService Svc { get; set; } = default!;
    [Inject] protected ImportService Imports { get; set; } = default!;
    [Parameter, EditorRequired] public SalesState S { get; set; } = default!;
    /// <summary>Loads the return again after a change, for all steps.</summary>
    [Parameter] public EventCallback Changed { get; set; }

    protected SalesView V => S.View;
    protected SalesReturn R => V.Return;
    protected Workspace W => R.Workspace;
    protected Client C => V.Client;
    protected bool CanEdit => Me.CanWork && !V.Locked;
    protected string Url(string step = "") => Show.SalesUrl(W.Id, R.Id, step);

    /// <summary>Does the work and shows the return as it is after that.</summary>
    protected Task Act(Func<Task> work, string done = "") => Run(async () => { await work(); await Changed.InvokeAsync(); }, done);

    // A change anywhere on the page gives every step a new state. The first load is done by PageBase.
    private SalesState? _seen;
    protected override async Task OnParametersSetAsync()
    {
        var first = _seen is null;
        if (ReferenceEquals(_seen, S)) return;
        _seen = S;
        if (!first) await LoadAsync();
    }
}
