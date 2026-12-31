using GstDeck.Data;
using GstDeck.Data.Services;
using GstDeck.Web.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace GstDeck.Web.Components.Work;

/// <summary>Shared by the step pages of a month.</summary>
public abstract class WorkBase : PageBase
{
    [Inject] protected WorkService Works { get; set; } = default!;
    [Inject] protected ImportService Imports { get; set; } = default!;
    [Inject] protected ReconService Recon { get; set; } = default!;
    [Parameter, EditorRequired] public Workspace W { get; set; } = default!;
    /// <summary>Tells the frame to refresh its steps and stage.</summary>
    [Parameter] public EventCallback Changed { get; set; }
    protected bool CanEdit => Me.CanWork && W.Stage < Stage.InReview;
    protected Task Act(Func<Task> work, string done = "") => Run(async () => { await work(); await LoadAsync(); await Changed.InvokeAsync(); }, done);
}
