namespace Workforce;

public class State
{
    public Policy Policy { get; set; } = new();
    public long Revision => Policy.Revision;
    public List<Person> People { get; set; } = [];
    public List<Unit> Units { get; set; } = [];
    public List<DayRule> Rules { get; set; } = [];
    public List<Role> Roles { get; set; } = [];
    public List<Duty> Duties { get; set; } = [];
    public List<WorkItem> Tasks { get; set; } = [];
    public List<LeaveAccount> Accounts { get; set; } = [];
    public List<StaffingChange> Changes {get;set;}=[];
    public List<Request> Requests { get; set; } = [];
    internal List<ExportJob> NewExports { get; } = [];
    public List<Notice> Notices { get; set; } = [];
    public List<AuditEntry> History { get; set; } = [];
    public Person Me { get; set; } = new() { Id = "system", Active = false };
    public DateTime Now { get; set; } = DateTime.UtcNow;
    public DateOnly Today => DateOnly.FromDateTime(Now);
    public DateTime UtcNow { get; set; } = DateTime.UtcNow;
    public Person Person(string id) => People.SingleOrDefault(x=>x.Id==id) ?? throw new RuleException("Employee not found.");
    public Unit Unit(string id) => Units.SingleOrDefault(x=>x.Id==id) ?? throw new RuleException("Unit not found.");
    public static DateOnly Monday(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek+6)%7));
    public DayRule? Rule(string unit, DateOnly day)
    {
        var top=Rules.FirstOrDefault(x=>x.UnitId=="" && x.Date==day);
        var local=Rules.FirstOrDefault(x=>x.UnitId==unit && x.Date==day);
        if(top==null || unit=="")return local;
        if(local==null)return top;
        return new DayRule
        {
            Id=local.Id,UnitId=unit,Date=day,Name=local.Name,
            Closed=local.Closed || top.Closed && !local.Open,
            Open=local.Open || top.Open && !local.Closed,
            WfhCap=local.WfhCap??top.WfhCap,MinStaff=local.MinStaff??top.MinStaff,
            MinOffice=local.MinOffice??top.MinOffice,MaxAway=local.MaxAway??top.MaxAway
        };
    }
    public bool Open(string unit, DateOnly day)
    {
        var rule=Rule(unit,day);
        return rule?.Closed!=true && (rule?.Open==true || day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) || People.Any(p=>p.Active && p.UnitId==unit && p.WorkDays.Contains((int)day.DayOfWeek)));
    }
    public bool Working(Person p, DateOnly day) => p.Active && p.WorkDays.Count>0 && Open(p.UnitId,day) && (p.WorkDays.Contains((int)day.DayOfWeek) || Rule(p.UnitId,day)?.Open==true);
    public bool LeaveDay(Person p, DateOnly day) => LeaveCodes.Weekday(day) && Working(p, day);
    public string Status(Person p, DateOnly day) => Requests.FirstOrDefault(r=>r.PersonId==p.Id && r.Holds && r.Dates.Contains(day)) is {} r ? r.Kind=="WFH" ? "WFH" : "Away" : Working(p,day) ? "Office" : "Off";
    public void Audit(string action,string detail) => History.Add(new(){Actor=Me.Id,Action=action,Detail=detail,At=UtcNow,Version=Policy.Version});
    public void Notify(string personId,string text) => Notices.Add(new(){PersonId=personId,Text=text,At=UtcNow});
}
