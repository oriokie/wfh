using System.ComponentModel.DataAnnotations.Schema;

namespace Workforce;

public abstract class Entity
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
}
public class Policy : Entity
{
    public bool IsDemo { get; set; }
    public long Revision { get; set; }
    public int Version { get; set; } = 1;
    public long NextSequence { get; set; }
    public string Zone { get; set; } = "UTC";
    public int DailyCap { get; set; } = 4;
    public int WindowDays { get; set; } = 28;
    public int HistoryWeeks { get; set; } = 8;
    public int ReleaseDays { get; set; } = 2;
    public bool LeaveReview { get; set; }
    public bool ManagerExceptions {get;set;} = true;
    public bool PublicationReview { get; set; }
    public int ReviewHours { get; set; } = 48;
    public string LeaveUrl { get; set; } = "";
    public bool PreferRotation { get; set; }
    public int RotationWeeks { get; set; } = 8;
}
public class Unit : Entity
{
    public string Name { get; set; } = "";
    public int WfhCap { get; set; }
    public int MinOffice { get; set; }
    public int MinStaff { get; set; }
    public int MaxAway { get; set; }
    public bool Active { get; set; } = true;
}
public class Person : Entity
{
    public string Name { get; set; } = "";
    // The Entra object ID, or a generated "local:" key for someone who only signs in by email.
    public string Subject { get; set; } = "";
    public string? Email { get; set; }
    public const string LocalPrefix = "local:";
    public static string NewLocalSubject() => LocalPrefix + Guid.NewGuid().ToString("N");
    [NotMapped] public bool LocalOnly => Subject.StartsWith(LocalPrefix, StringComparison.Ordinal);
    public string UnitId { get; set; } = "";
    public string Access { get; set; } = "Employee";
    public bool Active { get; set; } = true;
    public bool WfhEligible { get; set; } = true;
    public List<string> Skills { get; set; } = [];
    public List<int> WorkDays { get; set; } = [1,2,3,4,5];
    public int Start { get; set; } = 540;
    public int End { get; set; } = 1020;
    public int MaxMinutes { get; set; } = 480;
    public DateOnly? QualifiedUntil { get; set; }
    public DateOnly? Birthday { get; set; }
    public DateOnly? HiredOn { get; set; }
    public bool CanManage(string unitId) => Active && (Access == "Manager" || Access == "Supervisor" && UnitId == unitId);
    [NotMapped] public bool Admin => Active && Access == "Administrator";
}
public class DayRule : Entity
{
    public DateOnly Date { get; set; }
    public string UnitId { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Closed { get; set; }
    public bool Open { get; set; }
    public int? MinOffice { get; set; }
    public int? MinStaff { get; set; }
    public int? MaxAway { get; set; }
    public int? WfhCap { get; set; }
}
public class Role : Entity
{
    public string UnitId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Skill { get; set; } = "";
    public int Count { get; set; } = 1;
    public bool OnSite { get; set; } = true;
    public int Start { get; set; } = 540;
    public int End { get; set; } = 720;
    public List<string> Incompatible { get; set; } = [];
    public List<int> Days { get; set; } = [1,2,3,4,5];
    public DateOnly? Date { get; set; }
}
public class Duty : Entity
{
    public DateOnly Date { get; set; }
    public string UnitId { get; set; } = "";
    public string PersonId { get; set; } = "";
    public string RoleId { get; set; } = "";
    public int Seat { get; set; }
    public int Version { get; set; }
    public string Status { get; set; } = "Draft";
    public bool Pinned { get; set; }
    public string ReviewedBy { get; set; } = "";
    public string CreatedBy { get; set; } = "";
}
public class WorkItem : Entity
{
    public DateOnly Date { get; set; }
    public string UnitId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Skill { get; set; } = "";
    public int Count { get; set; } = 1;
    public int Start { get; set; } = 780;
    public int End { get; set; } = 840;
    public int Deadline { get; set; } = 1020;
    public int Priority { get; set; } = 2;
    public bool OnSite { get; set; }
    public string Status { get; set; } = "Draft";
    public List<string> People { get; set; } = [];
    public string DependencyId { get; set; } = "";
    public DateTime? CompletedAt { get; set; }
    public int ActualMinutes { get; set; }
}
public class LeaveAccount : Entity
{
    public string PersonId { get; set; } = "";
    public string LeaveType { get; set; } = "";
    public int Year { get; set; }
    public decimal Days { get; set; }
    public decimal Allowance { get; set; }
    public decimal CarriedForward { get; set; }
    public bool Uncapped { get; set; }
    public DateOnly AsOf { get; set; }
}
public class Request : Entity
{
    public string PersonId { get; set; } = "";
    public string Kind { get; set; } = "WFH";
    public string LeaveType { get; set; } = "";
    public string Portion { get; set; } = "Full";
    public DateOnly Start { get; set; }
    public DateOnly End { get; set; }
    public List<DateOnly> Dates { get; set; } = [];
    public string Status { get; set; } = "";
    public string Reason { get; set; } = "";
    public string DecisionBy { get; set; } = "";
    public string ReplacesId { get; set; } = "";
    public long Sequence { get; set; }
    public DateTime SubmittedAt { get; set; }
    public DateTime? ReleaseAt { get; set; }
    public DateTime? ReviewDue { get; set; }
    public int PriorityScore { get; set; }
    public int? FrozenScore { get; set; }
    public int HistoryWeeks { get; set; }
    public DateTime? AllocatedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public bool Escalated { get; set; }
    public bool QueueConsent { get; set; }
    public bool ReviewRequired { get; set; }
    public string Resolution { get; set; } = "";
    public string ReviewReason { get; set; } = "";
    public string ReceiptId { get; set; } = "";
    public int PolicyVersion { get; set; }
    public bool Emergency { get; set; }
    public bool Exception { get; set; }
    [NotMapped] public bool Holds => Status is "Planned" or "Confirmed" or "Pending review";
    [NotMapped] public bool HalfDay => Portion is "Morning" or "Afternoon";
    [NotMapped] public decimal DayWeight => HalfDay ? 0.5m : 1m;
    public decimal DaysIn(int year) => Dates.Count(date => date.Year == year && (Kind != "Leave" || LeaveCodes.Weekday(date))) * DayWeight;
}
public class Notice : Entity
{
    public string PersonId { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime At { get; set; }
    public bool Read { get; set; }
}
public class AuditEntry : Entity
{
    public string Actor { get; set; } = "";
    public DateTime At { get; set; }
    public string Action { get; set; } = "";
    public string Detail { get; set; } = "";
    public int Version { get; set; }
}
public class RuleException(string message) : Exception(message);
public class StaffingChange : Entity
{
    public string UnitId {get;set;}="";
    public DateOnly Date {get;set;}
    public int Cap {get;set;}
    public string Proposer {get;set;}="";
    public string Reason {get;set;}="";
    public int PolicyVersion {get;set;}
    public string Status {get;set;}="Pending";
    public string Reviewer {get;set;}="";
    public string Decision {get;set;}="";
    public DateTime Submitted {get;set;}
    public DateTime? Decided {get;set;}
}
