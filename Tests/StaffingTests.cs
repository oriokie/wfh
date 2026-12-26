namespace Workforce.Tests;
public class StaffingTests
{
    [Fact]
    public void TemporaryCapRequiresADifferentReviewerWithoutWaivingCoverage()
    {
        var s=Seed.Example(new DateTime(2030,3,4,8,0,0));
        s.Me=s.Person("jo");
        var d=s.Today.AddDays(1);
        Exceptions.Propose(s,"clearing",d,0,"Special operations");
        var id=s.Changes.Single().Id;
        Assert.Throws<RuleException>(()=>Exceptions.Decide(s,id,true,"Self approval"));
        s.Me=s.Person("ali");
        Assert.Throws<RuleException>(()=>Exceptions.Decide(s,id,true,"Existing WFH reservation"));
        Assert.Empty(s.Rules);
        Exceptions.Decide(s,id,false,"Retain commitments");
        s.Me=s.Person("jo");
        Exceptions.Propose(s,"clearing",d,2,"Cover the afternoon");
        s.Me=s.Person("ali");
        Exceptions.Decide(s,s.Changes.Last().Id,true,"Checked staffing");
        Assert.Equal(2,s.Rule("clearing",d)!.WfhCap);
        Assert.Null(s.Rule("clearing",d.AddDays(1)));
        Assert.Equal(3,s.Unit("clearing").WfhCap);
    }
}
