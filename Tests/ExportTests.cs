using ClosedXML.Excel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.IO.Compression;
using System.Text;

public class ExportTests
{
    private static readonly DateOnly Friday = new(2032,2,27);
    private static readonly DateOnly Tuesday = new(2032,3,2);
    private static State Example()
    {
        Person owner = new() { Name = "=1+1", UnitId = "A" };
        Person colleague = new() { Name = "Nia Patel", UnitId = "A" };
        Person other = new() { Name = "Not in scope", UnitId = "B" };
        return new State
        {
            Me=owner, People=[owner,colleague,other],
            Units=[new() { Id="A",Name="Clearing" },new() { Id="B",Name="Processing" }],
            Rules=[new(){ UnitId="A",Date=Tuesday.AddDays(-1),Name="Local holiday",Closed=true }],
            Policy=new() { Revision=42,Zone="UTC" },
            UtcNow=new DateTime(2032,1,1,0,0,0,DateTimeKind.Utc),
            Requests=[
                new() { Kind="Leave",PersonId=owner.Id,Start=Friday,End=Tuesday,Dates=[Friday,Tuesday],
                    Status="Planned",LeaveType="Private category",Reason="Private details" },
                new() { PersonId=owner.Id,Start=Friday.AddDays(-1),End=Friday.AddDays(-1),Dates=[Friday.AddDays(-1)],Status="Confirmed" },
                new() { Kind="Leave",PersonId=owner.Id,Start=Tuesday.AddDays(1),End=Tuesday.AddDays(1),
                    Dates=[Tuesday.AddDays(1)],Status="Pending review" },
                new() { PersonId=owner.Id,Start=Tuesday.AddDays(2),End=Tuesday.AddDays(2),
                    Dates=[Tuesday.AddDays(2)],Status="Waitlisted" }
            ]
        };
    }

    [Fact]
    public void WeekWithHolidayRetainsDatesButOnlyConfirmedWorkdaysBecomeEvents()
    {
        var s=Example();
        var snapshot=new CalendarQuery(Friday.AddDays(-1),Tuesday.AddDays(2),Ics:true).Capture(s);
        Assert.Equal(8,snapshot.Days.Length);
        Assert.Equal(3,snapshot.Events.Length);
        Assert.Single(snapshot.Days,x=>x.Date==new DateOnly(2032,2,29));
        Assert.Equal("Off",snapshot.Days[4].Status.Single());
        Assert.Equal("Review",snapshot.Days[6].Status.Single());
        var text=Encoding.UTF8.GetString(CalendarFiles.WriteIcs(snapshot));
        Assert.Contains("DTSTART;VALUE=DATE:20320227\r\nDTEND;VALUE=DATE:20320228\r\nSUMMARY:Planned leave\r\nTRANSP:OPAQUE",text);
        Assert.Contains("SUMMARY:WFH\r\nTRANSP:TRANSPARENT",text);
        Assert.DoesNotContain("DTSTART;VALUE=DATE:20320301",text);
        Assert.DoesNotContain("Private",text);
        Assert.DoesNotContain("ATTENDEE",text);
        Assert.DoesNotContain("VALARM",text);
        Assert.EndsWith("END:VCALENDAR\r\n",text);
        var uid = text.Split("\r\n").Where(l=>l.StartsWith("UID:")).ToArray();
        Assert.Equal(3,uid.Distinct().Count());
        s.Policy.Revision++;
        s.Requests[0].Status="Cancelled";
        string next=Encoding.UTF8.GetString(CalendarFiles.WriteIcs(
            new CalendarQuery(Friday.AddDays(-1),Tuesday.AddDays(2),Ics:true).Capture(s)));
        Assert.Contains(uid[0],next);
        Assert.Contains("SEQUENCE:43",next);
        Assert.DoesNotContain("Planned leave",next);
    }

    [Fact]
    public void TasksAndDutiesAreOptInAndLineFoldingPreservesUnicodeAndUtc()
    {
        var s=Example();
        s.Policy.Zone="America/New_York";
        s.Me.WorkDays.Add((int)DayOfWeek.Saturday);
        var date=new DateOnly(2032,3,13); // Overnight into daylight saving time.
        var query=new CalendarQuery(date,date,Ics:true);
        var name=string.Concat(Enumerable.Repeat("José 東京 👋",10))+",;\\\nATTENDEE:literal";
        s.Tasks.Add(new() { Date=date,UnitId="A",People=[s.Me.Id],Name=name,Status="Confirmed",Start=1320,End=180 });
        s.Tasks.Add(new() { Date=date,UnitId="A",People=[s.Me.Id],Name="Draft only" });
        s.Roles.Add(new() { UnitId="A",Name="Inputter" });
        s.Duties.Add(new() { UnitId="A",PersonId=s.Me.Id,Date=date,RoleId=s.Roles[0].Id,Status="Published" });
        Assert.Empty(query.Capture(s).Events);
        var snapshot=(query with { Duties=true,Tasks=true }).Capture(s);
        Assert.Equal(2,snapshot.Events.Length);
        var text=Encoding.UTF8.GetString(CalendarFiles.WriteIcs(snapshot));
        Assert.All(text.Split("\r\n"),l=>Assert.InRange(Encoding.UTF8.GetByteCount(l),0,75));
        var unfolded=text.Replace("\r\n ","");
        Assert.Contains("DTSTART:20320314T030000Z\r\nDTEND:20320314T070000Z",unfolded);
        Assert.Contains("SUMMARY:Inputter",unfolded);
        Assert.Contains("東京 👋",unfolded);
        Assert.Contains(@"\,\;\\\nATTENDEE:literal",unfolded);
        Assert.DoesNotContain("\r\nATTENDEE",unfolded);
        Assert.DoesNotContain("Draft only",unfolded);
    }

    [Fact]
    public void ExportScopeIsResolvedOnTheServer()
    {
        var s=Example();
        var query=new CalendarQuery(Friday,Friday,"A");
        Assert.Empty(query.Capture(s).Names);
        Assert.Empty(query.Capture(s).Days[0].Status);
        Assert.Equal([1,0,1,0,0],query.Capture(s).Days.Single().Counts);
        Assert.Throws<RuleException>(()=>(query with { Person=s.People[1].Id }).Capture(s));
        Assert.Throws<RuleException>(()=>(query with { Ics=true }).Capture(s));
        Assert.Throws<RuleException>(()=>(query with { Unit="B" }).Capture(s));
        s.Me.Access="Supervisor";
        Assert.Equal(2,query.Capture(s).Names.Length);
        Assert.Throws<RuleException>(()=>(query with { Person=s.People[2].Id }).Capture(s));
        Assert.Throws<RuleException>(()=>(query with { Unit="B" }).Capture(s));
        var empty=(query with { Filter="WFH" }).Capture(s);
        Assert.Equal(0,empty.Days.Single().Counts.Sum());
        s.Me.Active=false;
        Assert.Throws<RuleException>(()=>query.Capture(s));
    }

    [Fact]
    public void MonthAndYearAgreeAndKeepLiteralNamesAndEveryLeapYearDate()
    {
        var s=Example();
        s.Me.Access="Supervisor";
        var annual=new CalendarQuery(new(2032,1,1),new(2032,12,31),"A").Capture(s);
        var february=new CalendarQuery(new(2032,2,1),new(2032,2,29),"A").Capture(s);
        using var bytes=new MemoryStream(CalendarFiles.WriteWorkbook(annual));
        using var monthBytes=new MemoryStream(CalendarFiles.WriteWorkbook(february));
        using var year=new XLWorkbook(bytes);
        using var month=new XLWorkbook(monthBytes);
        Assert.Equal(13,year.Worksheets.Count);
        Assert.Equal(2,month.Worksheets.Count);
        Assert.Equal("Overview",year.Worksheet(1).Name);
        Assert.Equal(732,year.Worksheet(1).Cell("G18").GetValue<int>());
        Assert.Equal(58,month.Worksheet(1).Cell("G8").GetValue<int>());
        Assert.Equal("=1+1",month.Worksheet(1).Cell("A6").GetString());
        Assert.DoesNotContain(year.Worksheets.SelectMany(w=>w.CellsUsed()), c=>c.HasFormula);
        var dates=year.Worksheets.Skip(1).SelectMany(w=>w.CellsUsed()).Where(c=>c.DataType==XLDataType.DateTime)
            .Select(c=>DateOnly.FromDateTime(c.GetDateTime())).Order().ToArray();
        Assert.Equal(Enumerable.Range(0,366).Select(i=>annual.First.AddDays(i)),dates);
        foreach (var c in month.Worksheet("February").CellsUsed())
            Assert.Equal(c.Value.ToString(),year.Worksheet("February").Cell(c.Address.RowNumber,c.Address.ColumnNumber).Value.ToString());
        bytes.Position=0;
        using var archive=new ZipArchive(bytes,ZipArchiveMode.Read,true);
        foreach (var entry in archive.Entries)
        {
            Assert.DoesNotContain("vbaProject",entry.FullName);
            Assert.DoesNotContain("externalLinks",entry.FullName);
            using var reader=new StreamReader(entry.Open());
            var xml=reader.ReadToEnd();
            Assert.DoesNotContain("Private details",xml);
            Assert.DoesNotContain("Private category",xml);
            Assert.DoesNotContain("Not in scope",xml);
        }
    }

    [Fact]
    public async Task DurableJobUsesOneSnapshotAndRechecksCurrentGrantAtDownload()
    {
        await using var connection=new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var services=new ServiceCollection().AddDbContextFactory<WorkforceDb>(o=>o.UseSqlite(connection))
            .BuildServiceProvider();
        var dbFactory=services.GetRequiredService<IDbContextFactory<WorkforceDb>>();
        await using var db=await dbFactory.CreateDbContextAsync();
        await Seed.Initialize(db,true,new ConfigurationBuilder().Build());
        db.ChangeTracker.Clear();
        var store=new Store(dbFactory,TimeProvider.System);
        var protection=new EphemeralDataProtectionProvider();
        var exports=new ExportService(dbFactory,store,protection);
        var jo=Identity.DemoUser("jo");
        var maya=Identity.DemoUser("maya");
        var q=new CalendarQuery(new(2032,1,1),new(2032,12,31),"clearing");
        var revision=(await store.ReadAsync(jo)).Revision;
        var job=await exports.PrepareAsync(jo,q,revision);
        await Assert.ThrowsAsync<RuleException>(()=>exports.PrepareAsync(jo,q,revision));
        await Assert.ThrowsAsync<RuleException>(()=>exports.ProgressAsync(maya,job));
        Assert.IsType<NotFound>(await exports.Download(jo,job));
        await store.ExecuteAsync(jo,"amend",s=>s.Rules.Add(new(){ UnitId="clearing",Date=Friday,Name="Amended",Closed=true }));
        var replacement=new ExportService(dbFactory,store,protection);
        Assert.True(await replacement.ProcessNext(default));
        Assert.False(await replacement.ProcessNext(default));
        var status=await exports.ProgressAsync(jo,job);
        Assert.Equal("Ready",status.Status);
        Assert.True(status.Changed);
        Assert.IsType<NotFound>(await exports.Download(maya,job));
        var file=Assert.IsType<FileContentHttpResult>(await exports.Download(jo,job));
        using var snapshot=new XLWorkbook(new MemoryStream(file.FileContents.ToArray()));
        Assert.DoesNotContain(snapshot.Worksheet("February").CellsUsed(),c=>c.GetString().Contains("Amended"));
        Assert.Equal(1,await db.History.CountAsync(h=>h.Action=="Export downloaded"));
        // A second job loses its grant before generation. The first loses it after generation.
        var pending=await exports.PrepareAsync(jo,q,(await store.ReadAsync(jo)).Revision);
        await store.ExecuteAsync(Identity.DemoUser("ali"),"revoke",s=>s.Person("jo").Access="Employee");
        Assert.True(await exports.ProcessNext(default));
        Assert.False(await db.ExportJobs.AnyAsync(x=>x.Id==pending));
        Assert.IsType<NotFound>(await exports.Download(jo,job));
        await db.ExportJobs.ExecuteUpdateAsync(update=>update.SetProperty(x=>x.Expires,DateTime.UtcNow.AddMinutes(-1)));
        Assert.False(await exports.ProcessNext(default));
        Assert.Empty(await db.ExportJobs.ToListAsync());
    }
}
