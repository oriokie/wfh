using Microsoft.EntityFrameworkCore;

namespace Workforce;

public static class Seed
{
    public static async Task Initialize(WorkforceDb db, bool demo, IConfiguration config)
    {
        if(demo) await db.Database.EnsureCreatedAsync();
        if(await db.Policies.SingleOrDefaultAsync() is {} policy)
        {
            if(policy.IsDemo!=demo)
                throw new InvalidOperationException("Demo and corporate databases must be separate.");
            return;
        }
        if(!demo)
        {
            var first=config["Workforce:FirstAdmin"];
            var entra=Guid.TryParse(first,out var id);
            if(!entra && !Administration.ValidEmail(EmailSignIn.Normalize(first)))
                throw new InvalidOperationException("Set Workforce:FirstAdmin to the initial administrator's Entra object ID or email address.");
            db.Policies.Add(new(){Id="department"});
            db.Units.AddRange(new Unit{Id="clearing",Name="Clearing",WfhCap=3,Active=false},
                new Unit{Id="items",Name="Item Processing",WfhCap=1,Active=false});
            db.People.Add(new(){Id="admin",UnitId="clearing",Access="Administrator",Subject=entra ? id.ToString() : Person.NewLocalSubject(),Email=entra ? null : EmailSignIn.Normalize(first),Name="Administrator",WorkDays=[],WfhEligible=false});
        }
        else
        {
            var s=Example(DateTime.UtcNow);
            db.Add(s.Policy);
            db.AddRange(s.Units);
            db.AddRange(s.People);
            db.AddRange(s.Roles);
            db.AddRange(s.Accounts);
            db.AddRange(s.Requests);
            db.AddRange(s.Tasks);
            db.AddRange(s.Duties);
            db.AddRange(s.Notices);
            db.AddRange(s.History);
            db.AddRange(StoreClaims.Create(s));
        }
        await db.SaveChangesAsync();
    }

    public static State Example(DateTime utc)
    {
        var s=new State { Policy=new(){Id="department",IsDemo=true},Now=utc,UtcNow=utc };
        s.Units.AddRange([new(){Id="clearing",Name="Clearing",WfhCap=3,MinOffice=3,MinStaff=5,MaxAway=2},
            new(){Id="items",Name="Item Processing",WfhCap=1,MinOffice=2,MinStaff=3,MaxAway=1}]);
        string[] names=["Maya Cole","Eli Kim","Nia Patel","Jo Bell","Ben Liu","Sam Reed","Rae Hall","Ali Roy","Sofia Diaz","Noah Ellis","Kim Park","Ari Stone","Lee West"];
        for(var i=0;i<names.Length;i++)
        {
            var id=names[i].Split(' ')[0].ToLowerInvariant();
            var p=new Person { Id=id,Subject=id,Name=names[i],UnitId=i<8||i==12?"clearing":"items",
                Access=i switch{3 or 8=>"Supervisor",7=>"Manager",12=>"Administrator",_=>"Employee"},
                Skills=(i%3) switch{0=>["Inputter","Maker","Review"],1=>["Maker","Review"],_=>["Inputter","Review"]} };
            if(p.Admin){p.WorkDays=[];p.WfhEligible=false;}
            p.Birthday=new DateOnly(1990, ((i%12)+1), Math.Min(28, 3+i));
            p.HiredOn=new DateOnly(2018+(i%5), ((i%12)+1), Math.Min(28, 5+i));
            s.People.Add(p);
            if(!p.Admin)foreach(var year in new[]{utc.Year,utc.Year+1})
            {
                s.Accounts.Add(new(){PersonId=id,LeaveType="Example leave",Year=year,Days=15,AsOf=s.Today});
                s.Accounts.Add(new(){PersonId=id,LeaveType=LeaveCodes.Annual,Year=year,Days=28,Allowance=28,AsOf=s.Today});
                s.Accounts.Add(new(){PersonId=id,LeaveType=LeaveCodes.Sick,Year=year,Days=0,Uncapped=true,AsOf=s.Today});
                s.Accounts.Add(new(){PersonId=id,LeaveType=LeaveCodes.Education,Year=year,Days=0,Uncapped=true,AsOf=s.Today});
                s.Accounts.Add(new(){PersonId=id,LeaveType=LeaveCodes.Parental,Year=year,Days=0,Uncapped=true,AsOf=s.Today});
                s.Accounts.Add(new(){PersonId=id,LeaveType=LeaveCodes.Compassionate,Year=year,Days=0,Uncapped=true,AsOf=s.Today});
            }
        }
        s.Me=s.Person("maya");
        foreach(var unit in s.Units)
            foreach(var name in new[]{"Inputter","Maker"})
                s.Roles.Add(new(){Id=unit.Id+name,UnitId=unit.Id,Name=name,Skill=name});
        var monday=State.Monday(s.Today);
        if(s.Today.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)monday=monday.AddDays(7);
        void Book(string id,int day,bool remote)
        {
            var d=monday.AddDays(day);
            s.Requests.Add(new Request {PersonId=id,Kind=remote?"WFH":"Leave",LeaveType=remote?"":"Example leave",
                Status=remote?"Confirmed":"Planned",Start=d,End=d,Dates=[d],PolicyVersion=1,
                Sequence=++s.Policy.NextSequence,SubmittedAt=utc.AddDays(-7),AllocatedAt=utc.AddDays(-7)});
        }
        Book("nia",0,true);Book("eli",2,true);Book("jo",3,true);Book("ben",4,true);
        Book("sam",1,true);Book("rae",2,false);Book("noah",1,true);
        s.Tasks.Add(new(){Name="Check settlement exceptions",UnitId="clearing",Date=monday.AddDays(2),Skill="Review",People=["maya"],Status="Confirmed"});
        s.Tasks.Add(new(){Name="Reconcile closing totals",UnitId="clearing",Date=monday.AddDays(3),Skill="Review",Count=2});
        s.Notify("maya","Your settlement review is scheduled for Wednesday afternoon.");
        s.Audit("Setup","Fictional demonstration team initialized.");
        return s;
    }
}

public static class StoreClaims
{
    public static IEnumerable<DayClaim> Create(State s) =>
        from r in s.Requests where r.Holds from d in r.Dates select new DayClaim
        {
            PersonId=r.PersonId,Day=d,RequestId=r.Id,RemoteWeek=r.Kind=="WFH"?State.Monday(d):null
        };
}
