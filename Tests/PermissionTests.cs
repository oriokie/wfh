namespace Workforce.Tests;

public class PermissionTests
{
    [Fact]
    public void ScopeDoesNotFollowAHiddenButton()
    {
        var p = new Person { UnitId = "a", Access = "Supervisor" };
        Assert.True(p.CanManage("a"));
        Assert.False(p.CanManage("b"));
        p.Access = "Administrator";
        Assert.False(p.CanManage("a"));
        p.Access = "Manager";
        Assert.True(p.CanManage("b"));
        p.Active = false;
        Assert.False(p.CanManage("a"));
        Assert.Throws<RuleException>(() => new System.Security.Claims.ClaimsPrincipal().Subject());
    }
}
