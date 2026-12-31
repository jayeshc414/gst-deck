using System.Security.Claims;
using GstDeck.Data;
using GstDeck.Data.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

namespace GstDeck.Web.Components.Shared;

/// <summary>Who is signed in, and one place that shows the result of every action.</summary>
public abstract class PageBase : ComponentBase
{
    [Inject] private AuthenticationStateProvider Auth { get; set; } = default!;
    protected Actor Me { get; private set; } = new("", "", []);
    protected string Error { get; set; } = "";
    protected string Done { get; set; } = "";
    protected bool Busy { get; private set; }

    protected sealed override async Task OnInitializedAsync() { Me = AppClaims.Actor((await Auth.GetAuthenticationStateAsync()).User); await LoadAsync(); }
    protected virtual Task LoadAsync() => Task.CompletedTask;

    protected async Task Run(Func<Task> work, string done = "")
    {
        if (Busy) return;
        (Busy, Error, Done) = (true, "", ""); StateHasChanged();
        try
        {
            // Asked again each time, so a user who was closed or lost a role cannot go on in an open page.
            Me = AppClaims.Actor((await Auth.GetAuthenticationStateAsync()).User);
            if (Me.Id.Length == 0) throw new UserException("You are signed out. Reload the page and sign in.");
            await work(); Done = done;
        }
        catch (UserException e) { Error = e.Message; }
        catch (GstDeck.Core.RuleFileException e) { Error = e.Message; }
        finally { Busy = false; }
    }
}
