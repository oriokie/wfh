using System.Data;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Workforce;

public static class MariaDb
{
    // The oldest supported release. A fixed version keeps generated SQL identical on newer servers.
    private static readonly MariaDbServerVersion Oldest=new(new Version(10,6));
    public static void UseMariaDb(this DbContextOptionsBuilder options,string connection) => options.UseMySql(connection,Oldest);

    // InnoDB serves a repeatable read from one consistent snapshot without locks. Its serializable
    // level would turn every read into a shared lock and deadlock against writers. SQL Server and
    // SQLite need serializable for the same consistent view.
    public static IsolationLevel ReadIsolation(this WorkforceDb db) =>
        db.Database.IsMySql() ? IsolationLevel.RepeatableRead : IsolationLevel.Serializable;

    // The server has already rolled the whole transaction back, so repeating the decision is safe.
    public static bool Deadlocked(Exception e) =>
        (e as MySqlException ?? e.InnerException as MySqlException)?.ErrorCode==MySqlErrorCode.LockDeadlock;
}

public class Command
{
    public long Number { get; set; }
    public string Key { get; set; } = "";
    public string Actor { get; set; } = "";
    public string Result { get; set; } = "Waiting";
    public DateTime Expires { get; set; }
}

public class DayClaim
{
    public string PersonId { get; set; } = "";
    public DateOnly Day { get; set; }
    public string RequestId { get; set; } = "";
    public DateOnly? RemoteWeek { get; set; }
}

public class WorkforceDb(DbContextOptions<WorkforceDb> options) : DbContext(options)
{
    public DbSet<StaffingChange> Changes => Set<StaffingChange>();
    public DbSet<Policy> Policies => Set<Policy>();
    public DbSet<Unit> Units => Set<Unit>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<DayRule> Rules => Set<DayRule>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Duty> Duties => Set<Duty>();
    public DbSet<WorkItem> Tasks => Set<WorkItem>();
    public DbSet<Request> Requests => Set<Request>();
    public DbSet<LeaveAccount> Accounts => Set<LeaveAccount>();
    public DbSet<Notice> Notices => Set<Notice>();
    public DbSet<AuditEntry> History => Set<AuditEntry>();
    public DbSet<DayClaim> Claims => Set<DayClaim>();
    public DbSet<Command> Commands => Set<Command>();
    public DbSet<Login> Logins => Set<Login>();
    public DbSet<ExportJob> ExportJobs => Set<ExportJob>();

    protected override void OnModelCreating(ModelBuilder m)
    {
        foreach(var t in m.Model.GetEntityTypes().Where(t=>typeof(Entity).IsAssignableFrom(t.ClrType)).ToList())
            m.Entity(t.ClrType).Property("Id").HasMaxLength(64).ValueGeneratedNever();
        m.Entity<StaffingChange>().HasOne<Unit>().WithMany().HasForeignKey(x=>x.UnitId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<Policy>().Property(x=>x.Revision).IsConcurrencyToken();
        m.Entity<Person>().Property(x=>x.Subject).HasMaxLength(100);
        m.Entity<Person>().HasIndex(x=>x.Subject).IsUnique();
        m.Entity<Person>().Property(x=>x.Email).HasMaxLength(254);
        m.Entity<Person>().HasIndex(x=>x.Email).IsUnique();
        m.Entity<Login>().HasKey(x=>x.PersonId);
        m.Entity<Login>().HasOne<Person>().WithOne().HasForeignKey<Login>(x=>x.PersonId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<Login>().Property(x=>x.Email).HasMaxLength(254);
        m.Entity<Login>().Property(x=>x.PasswordHash).HasMaxLength(256);
        m.Entity<Login>().Property(x=>x.Stamp).HasMaxLength(32);
        m.Entity<Login>().Property(x=>x.LinkHash).HasMaxLength(64);
        m.Entity<Person>().HasOne<Unit>().WithMany().HasForeignKey(x=>x.UnitId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<Unit>().Property(x=>x.Name).HasMaxLength(120);
        m.Entity<Unit>().HasIndex(x=>x.Name).IsUnique();
        m.Entity<DayRule>().Property(x=>x.UnitId).HasMaxLength(64);
        m.Entity<DayRule>().HasIndex(x=>new{x.UnitId,x.Date}).IsUnique();
        m.Entity<Role>().HasOne<Unit>().WithMany().HasForeignKey(x=>x.UnitId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<Duty>().HasOne<Role>().WithMany().HasForeignKey(x=>x.RoleId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<Duty>().HasOne<Person>().WithMany().HasForeignKey(x=>x.PersonId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<Duty>().HasIndex(x=>new{x.Date,x.UnitId});
        m.Entity<WorkItem>().HasOne<Unit>().WithMany().HasForeignKey(x=>x.UnitId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<Request>().HasOne<Person>().WithMany().HasForeignKey(x=>x.PersonId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<Request>().HasIndex(x=>x.Sequence).IsUnique();
        m.Entity<Request>().HasIndex(x=>new{x.Start,x.End});
        m.Entity<LeaveAccount>().Property(x=>x.Days).HasPrecision(10,2);
        m.Entity<LeaveAccount>().Property(x=>x.Allowance).HasPrecision(10,2);
        m.Entity<LeaveAccount>().Property(x=>x.CarriedForward).HasPrecision(10,2);
        m.Entity<LeaveAccount>().Property(x=>x.LeaveType).HasMaxLength(80);
        m.Entity<Request>().Property(x=>x.Portion).HasMaxLength(16);
        m.Entity<LeaveAccount>().HasOne<Person>().WithMany().HasForeignKey(x=>x.PersonId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<LeaveAccount>().HasIndex(x=>new{x.PersonId,x.Year,x.LeaveType}).IsUnique();
        m.Entity<Notice>().HasIndex(x=>x.At);
        m.Entity<AuditEntry>().HasIndex(x=>x.At);
        m.Entity<DayClaim>().HasKey(x=>new{x.PersonId,x.Day});
        m.Entity<DayClaim>().HasOne<Person>().WithMany().HasForeignKey(x=>x.PersonId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<DayClaim>().HasOne<Request>().WithMany().HasForeignKey(x=>x.RequestId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<DayClaim>().HasIndex(x=>new{x.PersonId,x.RemoteWeek}).IsUnique().HasFilter("[RemoteWeek] IS NOT NULL");
        m.Entity<Command>().HasKey(x=>x.Number);
        m.Entity<Command>().Property(x=>x.Key).HasMaxLength(90);
        m.Entity<Command>().Property(x=>x.Actor).HasMaxLength(100);
        m.Entity<Command>().HasIndex(x=>new{x.Actor,x.Key}).IsUnique();
        m.Entity<Command>().Property(x=>x.Result).IsConcurrencyToken().HasMaxLength(16);
        m.Entity<Command>().HasIndex(x=>new{x.Result,x.Expires});
    }
}
