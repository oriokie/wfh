namespace Workforce;

public static class Exceptions
{
    public static bool Eligible(State s,Person reviewer,StaffingChange change) =>
        reviewer.Id!=change.Proposer && reviewer.CanManage(change.UnitId)
        && (!s.Policy.ManagerExceptions || reviewer.Access=="Manager");

    private static string Reason(string reason) =>
        reason.Trim().Length is >=1 and <=300 ? reason.Trim() : throw new RuleException("Give a reason of up to 300 characters.");

    private static void Validate(State s,string unit,DateOnly date,int cap)
    {
        var team=s.Unit(unit);
        if(!team.Active || !s.Open(unit,date) || date<=s.Today || date>s.Today.AddDays(366))
            throw new RuleException("Choose a future operating day within a year.");
        if(cap<0 || cap>s.Policy.DailyCap || cap==(s.Rule(unit,date)?.WfhCap??team.WfhCap))
            throw new RuleException("Choose a different unit limit within the department cap.");
    }

    public static void Propose(State s,string unit,DateOnly date,int cap,string reason)
    {
        if(!s.Me.CanManage(unit))throw new RuleException("Unit management access required.");
        Validate(s,unit,date,cap);
        if(s.Changes.Any(x=>x.PolicyVersion==s.Policy.Version && x.UnitId==unit && x.Date==date && x.Status=="Pending"))
            throw new RuleException("A proposal for this date is awaiting a decision.");
        var change=new StaffingChange {UnitId=unit, Date=date,Cap=cap,Reason=Reason(reason),Proposer=s.Me.Id,
            Submitted=s.UtcNow,PolicyVersion=s.Policy.Version};
        var reviewers=s.People.Where(p=>Eligible(s,p,change)).ToArray();
        if(reviewers.Length==0)throw new RuleException("No independent reviewer is configured.");
        s.Changes.Add(change);
        s.Audit("Staffing exception proposed",$"{change.Id} · {unit} {date:yyyy-MM-dd} · cap {cap} · {change.Reason}");
        foreach(var p in reviewers)s.Notify(p.Id,$"Review the proposed {s.Unit(unit).Name} WFH cap for {date:d MMM} under Staffing exceptions.");
    }

    public static void Decide(State s,string id,bool accept,string reason)
    {
        var item=s.Changes.Find(c=>c.Id==id && c.Status=="Pending");
        if(item==null || !Eligible(s,s.Me,item))throw new RuleException("An independent reviewer is required.");
        var text=Reason(reason);
        if(accept)
        {
            if(item.PolicyVersion!=s.Policy.Version || !s.Person(item.Proposer).CanManage(item.UnitId))
                throw new RuleException("Permissions or policy changed. Decline and request a fresh proposal.");
            Validate(s,item.UnitId,item.Date,item.Cap);
            var before=s.Rule(item.UnitId,item.Date)?.WfhCap??s.Unit(item.UnitId).WfhCap;
            var existing=s.Rules.Find(r=>r.Date==item.Date && r.UnitId==item.UnitId);
            var trial=existing==null ? new DayRule{UnitId=item.UnitId, Date=item.Date, Name="Temporary WFH limit"} : Administration.Copy(existing);
            trial.WfhCap=item.Cap;
            var old=s.Rules;
            s.Rules=[..old.Where(x=>x.Id!=trial.Id),trial];
            if(Scheduling.Check(s,item.Date,item.UnitId) is {} problem)
            {
                s.Rules=old;
                throw new RuleException(problem);
            }
            s.Policy.Version++;
            s.Audit("Dated WFH cap",$"{item.Id} · {before} → {item.Cap} · {item.Date:yyyy-MM-dd}");
            Bookings.Promote(s);
            foreach(var p in s.People.Where(p=>p.Active && p.UnitId==item.UnitId))
                s.Notify(p.Id,$"WFH limit for {item.Date:d MMM} is {item.Cap} for your unit. Existing reservations stay in place.");
        }
        item.Status=accept?"Accepted":"Declined";
        item.Reviewer=s.Me.Id;
        item.Decision=text;
        item.Decided=s.UtcNow;
        s.Audit("Staffing exception "+item.Status,$"{id} · {text}");
        s.Notify(item.Proposer,$"Your staffing proposal for {item.Date:d MMM} was {item.Status.ToLowerInvariant()}.");
    }
}
