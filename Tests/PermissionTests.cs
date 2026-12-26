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

public class CalendarPolicyTests
{
    [Fact]
    public void UnitLimitsInheritClosuresAndOpeningDoesNotCreateSyntheticStaff()
    {
        var s=Seed.Example(DateTime.UtcNow);
        var d=State.Monday(s.Today);
        s.Rules.Add(new(){Date=d,Closed=true,MinOffice=2});
        var local=new DayRule{Date=d,UnitId="clearing",WfhCap=1};
        s.Rules.Add(local);
        Assert.False(s.Working(s.Me,d));
        Assert.Equal(2,s.Rule("clearing",d)!.MinOffice);
        local.Open=true;
        Assert.True(s.Working(s.Me,d));
        Assert.False(s.Working(s.Person("lee"),d));
    }
}
