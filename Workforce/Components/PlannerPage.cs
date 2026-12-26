using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Workforce.Components.Layout;

namespace Workforce.Components;

public abstract class PlannerPage : ComponentBase
{
    [CascadingParameter] public MainLayout Shell { get; set; } = default!;
    [Inject] protected Store Database { get; set; } = default!;
    [Inject] protected ILogger<PlannerPage> Logger { get; set; } = default!;
    protected State S => Shell.Data!;
    protected Person Me => S.Me;
    protected ClaimsPrincipal User => Shell.User;
    protected string Error { get; set; } = "";
    protected string Message { get; set; } = "";
    private bool saving;
    protected Task Reload() => Shell.Reload();
    protected async Task<bool> Save(Action<State> action,string success)
    {
        if(saving)return false;
        saving=true;
        Error=Message="";
        try
        {
            var revision=S.Revision;
            await Database.ExecuteAsync(User,Guid.NewGuid().ToString("N"),s=>{
                if(s.Revision!=revision)throw new RuleException("The schedule has changed. Review the refreshed details and try again.");
                action(s);
            });
            Message=success;
            return true;
        }
        catch(RuleException ex){Error=ex.Message;return false;}
        catch(Exception ex)
        {
            Logger.LogError(ex,"Schedule update did not complete");
            Error="We couldn't confirm that change. Refresh your schedule before retrying.";
            return false;
        }
        finally { saving=false; await Reload(); }
    }
}
