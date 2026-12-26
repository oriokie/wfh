using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Workforce;

public record CalendarEntry(string Key, string Summary, DateOnly Date, bool Busy,
    DateTimeOffset? Start = null, DateTimeOffset? End = null);

// This is the entire export boundary. Never serialize a State, employee record or request into a job.
public record CalendarSnapshot(string Scope, string Zone, string Filter, DateOnly First, DateOnly Last,
    long Revision, DateTimeOffset AsOf, string[] Names, CalendarDay[] Days, CalendarEntry[] Events);
public record CalendarDay(DateOnly Date, string Note, string[] Status, int[] Counts);

// Blank unit is always personal. A supplied unit or person is never a grant.
public record CalendarQuery(DateOnly First, DateOnly Last, string Unit = "", string Person = "",
    string Filter = "All", bool Ics = false, bool Duties = false, bool Tasks = false)
{
    public (Person[] People, bool Named) Authorize(State s)
    {
        if (!s.Me.Active || First.Year < 1900 || Last.Year > 9998 || Last < First ||
            Last.DayNumber - First.DayNumber >= 366 ||
            Filter != "All" && !CalendarFiles.Labels.Contains(Filter))
            throw new RuleException("Choose a valid calendar period and status.");
        if (Unit == "")
        {
            if (Person != "") throw new RuleException("Select your own schedule.");
            return ([s.Me], true);
        }
        bool named = s.Me.CanManage(Unit);
        if (!s.Unit(Unit).Active || !named && (s.Me.UnitId != Unit || Ics || Person != ""))
            throw new RuleException("You do not have access to this calendar.");
        var people = s.People.Where(p => p.Active && p.UnitId == Unit && (Person == "" || p.Id == Person))
            .OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.Id, StringComparer.Ordinal).ToArray();
        if (Person != "" && people.Length != 1) throw new RuleException("This employee is unavailable.");
        return (people, named);
    }

    public CalendarSnapshot Capture(State s)
    {
        var (people, named) = Authorize(s);
        string unit = Unit == "" ? s.Me.UnitId : Unit;
        string scope = Unit == "" ? "My schedule" : s.Unit(unit).Name +
            (named ? Person == "" ? " team" : " / " + people[0].Name : " totals");
        var reservations = s.Requests.Where(x => x.Holds && x.Start <= Last && x.End >= First)
            .SelectMany(r => r.Dates.Select(d => (r,d))).ToLookup(x => (x.r.PersonId,x.d), x => x.r);
        var duties = s.Duties.Where(x => x.Status == "Published" && x.UnitId == unit).ToLookup(x => (x.PersonId,x.Date));
        var tasks = s.Tasks.Where(t => t.Status == "Confirmed" && t.UnitId == unit).ToLookup(x => x.Date);
        var days = new List<CalendarDay>();
        var events = new List<CalendarEntry>();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(s.Policy.Zone);
        DateTimeOffset Instant(DateOnly date,int minutes)
        {
            var local = date.ToDateTime(TimeOnly.MinValue).AddMinutes(minutes);
            if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local))
                throw new RuleException("An event falls in a missing or repeated local hour. Check the shift times before exporting.");
            return TimeZoneInfo.ConvertTimeToUtc(local,zone);
        }
        for (var date=First; date<=Last; date=date.AddDays(1))
        {
            string[] status = named ? new string[people.Length] : [];
            int[] counts = new int[CalendarFiles.Labels.Length];
            var rule = s.Rule(unit,date);
            for (int i=0; i<people.Length; i++)
            {
                var p = people[i];
                var hold = reservations[(p.Id,date)].FirstOrDefault();
                var label = !s.Working(p,date) ? "Off" : hold is null ? "Office" :
                    hold.Status=="Pending review" ? "Review" : hold.Kind=="WFH" ? "WFH" : "Away";
                bool match = Filter=="All" || label == Filter;
                if (named) status[i] = match ? label : "";
                if (!match) continue;
                counts[CalendarFiles.Labels.IndexOf(label)]++;
                if (!Ics || label is "Review" or "Off") continue;
                var prefix = Unit == "" ? "" : p.Name + " — ";
                if (label is "WFH" or "Away")
                    events.Add(new($"time/{p.Id}/{hold!.Id}/{date.DayNumber}", prefix + (label=="WFH" ? "WFH" : "Planned leave"),date,label=="Away"));
                if (label=="Away") continue;
                void AddTimed(string id,string title,int start,int end) =>
                    events.Add(new(id, prefix + title,date,true,Instant(date,start),Instant(date,end <= start ? end + 1440 : end)));
                if (Duties) foreach (var duty in duties[(p.Id,date)])
                {
                    var role = s.Roles.SingleOrDefault(r => r.Id==duty.RoleId && r.UnitId==unit);
                    if (role is not null) AddTimed($"duty/{p.Id}/{date.DayNumber}/{duty.RoleId}/{duty.Seat}",role.Name,role.Start,role.End);
                }
                if (Tasks) foreach (var task in tasks[date].Where(t=>t.People.Contains(p.Id)))
                    AddTimed($"task/{p.Id}/{task.Id}",task.Name,task.Start,task.End);
            }
            var note = rule == null ? "" : (rule.Closed ? "Closed " : rule.Open ? "Open " : "") + rule.Name;
            days.Add(new(date,note.Trim(),status,counts));
        }
        return new(scope,s.Policy.Zone,Filter=="All" ? "All statuses" : Filter,First,Last,s.Revision,
            new DateTimeOffset(DateTime.SpecifyKind(s.UtcNow,DateTimeKind.Utc)),named ? people.Select(p=>p.Name).ToArray() : [],
            days.ToArray(),events.ToArray());
    }
}

public static class CalendarFiles
{
    public const string Excel = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string Ical = "text/calendar; charset=utf-8";
    public static System.Collections.Immutable.ImmutableArray<string> Labels { get; } = ["Office", "WFH", "Away", "Off", "Review"];
    private static readonly string[] Backgrounds = ["E9F3FC", "D0F1E9", "FFEDC8", "F1F3F6", "F3E8FA"];
    private static readonly string[] Foregrounds = ["204D75", "005D51", "794408", "53626F", "643087"];
    private const string Navy = "102E39", Teal = "007568";
    private static readonly CultureInfo English = CultureInfo.InvariantCulture;

    public static byte[] WriteIcs(CalendarSnapshot data)
    {
        var output = new StringBuilder();
        void Line(string line)
        {
            int used = 0;
            foreach (var rune in line.EnumerateRunes())
            {
                if (used + rune.Utf8SequenceLength > 75)
                {
                    output.Append("\r\n ");
                    used = 1;
                }
                output.Append(rune.ToString());
                used += rune.Utf8SequenceLength;
            }
            output.Append("\r\n");
        }
        static string Text(string value) => string.Concat(value.ReplaceLineEndings("\n")
            .Where(c => c == '\n' || !char.IsControl(c))).Replace("\\", "\\\\")
            .Replace("\n", "\\n").Replace(",", "\\,").Replace(";", "\\;");
        static string Utc(DateTimeOffset instant) => instant.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", English);

        Line("BEGIN:VCALENDAR");
        Line("VERSION:2.0");
        Line("PRODID:-//Workforce//Department schedule//EN");
        Line("CALSCALE:GREGORIAN");
        foreach (var item in data.Events.OrderBy(x => x.Date).ThenBy(x => x.Start))
        {
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.Key)))[..40];
            Line("BEGIN:VEVENT");
            Line($"UID:{key}@workforce.invalid");
            Line("DTSTAMP:" + Utc(data.AsOf));
            Line("SEQUENCE:" + Math.Clamp(data.Revision, 0, int.MaxValue).ToString(English));
            if (item.Start is { } start && item.End is { } end && end > start)
            {
                Line("DTSTART:" + Utc(start));
                Line("DTEND:" + Utc(end));
            }
            else if (item.Start is null && item.End is null)
            {
                Line("DTSTART;VALUE=DATE:" + item.Date.ToString("yyyyMMdd", English));
                Line("DTEND;VALUE=DATE:" + item.Date.AddDays(1).ToString("yyyyMMdd", English));
            }
            else throw new InvalidDataException("Invalid calendar interval.");
            Line("SUMMARY:" + Text(item.Summary));
            Line("TRANSP:" + (item.Busy ? "OPAQUE" : "TRANSPARENT"));
            Line("CLASS:PRIVATE");
            Line("END:VEVENT");
        }
        Line("END:VCALENDAR");
        return Encoding.UTF8.GetBytes(output.ToString());
    }

    private static void Strip(IXLRange range, string bg, string fg, bool bold = true)
    {
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#" + bg);
        range.Style.Font.FontColor = XLColor.FromHtml("#" + fg);
        range.Style.Font.Bold = bold;
    }

    private static void Literal(IXLCell cell, string value)
    {
        cell.Value = value;
        if (value.TrimStart() is [ '=' or '+' or '-' or '@', .. ])
            cell.Style.IncludeQuotePrefix = true;
    }

    private static IXLWorksheet Tab(XLWorkbook book, CalendarSnapshot data, string name, string title)
    {
        var sheet = book.AddWorksheet(name);
        sheet.ShowGridLines = false;
        sheet.Style.Font.FontName = "Calibri";
        sheet.Style.Font.FontSize = 11;
        sheet.Style.Font.FontColor = XLColor.FromHtml("#102E39");
        sheet.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.RowHeight = 19;
        sheet.Column(1).Width = 29;
        sheet.Columns(2,8).Width = 15;
        sheet.Row(1).Height = 31;
        Literal(sheet.Cell(1,1), title);
        sheet.Cell(1,1).Style.Font.SetBold();
        sheet.Cell(1,1).Style.Font.FontSize = 16;
        sheet.Range("A1:H1").Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        sheet.Range("A1:H1").Style.Border.BottomBorderColor = XLColor.FromHtml("#93C7C0");
        Literal(sheet.Cell(2,1), $"{data.Scope}   /   {data.Filter}   /   {data.Zone}");
        sheet.Cell(2,1).Style.Font.SetItalic();
        Literal(sheet.Cell(3,1), FormattableString.Invariant($"Snapshot {data.AsOf.UtcDateTime:dd MMM yyyy HH:mm} UTC   /   Revision {data.Revision}   /   Store this copy securely."));
        sheet.Cell(3,1).Style.Font.SetFontColor(XLColor.FromHtml("#456371"));
        sheet.Row(4).Height = 8;
        sheet.PageSetup.FitToPages(1,0);
        return sheet;
    }

    public static byte[] WriteWorkbook(CalendarSnapshot data, CancellationToken cancel = default)
    {
        using var book = new XLWorkbook();
        var groups = data.Days.OrderBy(d => d.Date).GroupBy(d => d.Date.Month).ToArray();
        var overview = Tab(book, data, "Overview", "Workforce schedule for " +
            data.First.ToString(groups.Length == 1 ? "MMMM yyyy" : "yyyy", English));
        var byName = groups.Length == 1 && data.Names.Length > 0;
        var categories = Labels.ToArray();
        int totalColumn = categories.Length + 2;
        void Heading(IXLWorksheet s, int row, string lead)
        {
            s.Cell(row,1).Value = lead;
            Strip(s.Range(row,1,row,1), Navy, "FFFFFF");
            for (int i = 0; i < categories.Length; i++)
            {
                s.Cell(row,i+2).Value = categories[i];
                Strip(s.Range(row,i+2,row,i+2), Backgrounds[i], Foregrounds[i]);
            }
            s.Cell(row,totalColumn).Value = "Total";
            Strip(s.Range(row,totalColumn,row,totalColumn), Navy, "FFFFFF");
            s.Range(row,2,row,totalColumn).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }
        void Totals(IXLWorksheet s, int row, string name, int[] counts)
        {
            Literal(s.Cell(row,1), name);
            for (int i = 0; i < categories.Length; i++) s.Cell(row,i+2).Value = counts[i];
            s.Cell(row,totalColumn).Value = counts.Sum();
            s.Range(row,2,row,totalColumn).Style.NumberFormat.Format = "#,##0";
        }
        static int[] Sum(IEnumerable<CalendarDay> days) =>
            Enumerable.Range(0,5).Select(i => days.Sum(d => d.Counts[i])).ToArray();
        Heading(overview,5,byName ? "Employee" : "Month");
        int line = 6;
        if (byName)
            for (int p = 0; p < data.Names.Length; p++)
                Totals(overview,line++,data.Names[p], Labels.Select(k => data.Days.Count(d => d.Status[p] == k)).ToArray());
        foreach (var month in groups)
        {
            cancel.ThrowIfCancellationRequested();
            var name = English.DateTimeFormat.GetMonthName(month.Key);
            var s = Tab(book,data,name,$"Workforce calendar for {name} {data.First.Year}");
            if (!byName) Totals(overview,line++, name, Sum(month));
            Heading(s,5,"Status");
            Totals(s,6,"Person-days",Sum(month));
            s.Row(7).Height = 8;
            s.SheetView.Freeze(6,1);
            int h=8;
            foreach (var week in month.GroupBy(d => d.Date.DayNumber / 7))
            {
                cancel.ThrowIfCancellationRequested();
                int rows = data.Names.Length > 0 ? data.Names.Length : categories.Length;
                if (h+rows+2 > 1048576) throw new InvalidDataException("Choose a smaller unit.");
                s.Cell(h,1).Value = data.Names.Length > 0 ? "Employee" : "Status";
                Strip(s.Range(h,1,h,8), Navy,"FFFFFF");
                s.Range(h,2,h,8).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                s.Row(h).Height = 23;
                bool notes = week.Any(d => d.Note.Length > 0);
                for (int p = 0; p < rows; p++)
                    Literal(s.Cell(h+1+p,1),data.Names.Length > 0 ? data.Names[p] : categories[p]);
                Strip(s.Range(h+1,1,h+rows,1),"F4F8FA", Navy, false);
                Strip(s.Range(h+rows+1,1,h+rows+1,8),"DDEFEA",Navy);
                s.Cell(h+rows+1,1).Value = "In office";
                if (notes)
                {
                    s.Cell(h+rows+2,1).Value = "Calendar notes";
                    s.Row(h+rows+2).Height = 50;
                    s.Range(h+rows+2,2,h+rows+2,8).Style.Alignment.WrapText = true;
                }
                foreach (var d in week)
                {
                    int c = d.Date.DayNumber % 7 + 2;
                    s.Cell(h,c).Value = d.Date.ToDateTime(TimeOnly.MinValue);
                    s.Cell(h,c).Style.DateFormat.Format = "ddd d";
                    for (int p=0; p<rows; p++)
                    {
                        var cell = s.Cell(h+p+1,c);
                        int i = p;
                        if (data.Names.Length > 0)
                        {
                            if (d.Status[p] == "") continue;
                            cell.Value = d.Status[p];
                            i = Array.IndexOf(categories, d.Status[p]);
                        }
                        else cell.Value = d.Counts[p];
                        Strip(s.Range(h+p+1,c,h+p+1,c),Backgrounds[i],Foregrounds[i],i is 1 or 2 or 4);
                        cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    }
                    s.Cell(h+rows+1,c).Value = d.Counts[0];
                    if (notes) Literal(s.Cell(h+rows+2,c), d.Note);
                }
                h+=rows+(notes ? 4 : 3);
                s.Row(h-1).Height=9;
            }
        }
        for (int r=7; r<line; r+=2) Strip(overview.Range(r,1,r,totalColumn),"F4F8FA",Navy,false);
        Totals(overview,line,"Total person-days",Sum(data.Days));
        Strip(overview.Range(line,1,line,totalColumn),Teal,"FFFFFF");
        overview.Cell(line+2,1).Value = "Calendar key";
        Strip(overview.Range(line+2,1,line+2,totalColumn),Navy,"FFFFFF");
        string[] descriptions = ["Working on site.", "Working from home.", "Planned time off. Formal approval is handled separately.",
            "No scheduled shift.", "A temporary operational hold awaiting review."];
        for (int i=0; i<categories.Length; i++)
        {
            overview.Cell(line+3+i,1).Value=categories[i];
            Strip(overview.Range(line+3+i,1,line+3+i,1),Backgrounds[i],Foregrounds[i]);
            overview.Cell(line+3+i,2).Value=descriptions[i];
        }
        overview.SheetView.FreezeRows(5);
        using var buffer = new MemoryStream();
        book.SaveAs(buffer);
        return buffer.ToArray();
    }
}

// A job contains exactly one encrypted projection and at most one encrypted result.
// The version check also fences a worker which resumes after its lease has expired.
public sealed class ExportJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Owner { get; set; } = "";
    public string Status { get; set; } = "Queued";
    public DateTime Expires { get; set; }
    public DateTime LeaseUntil { get; set; }
    public byte[] Payload { get; set; } = [];
    public byte[]? Artifact { get; set; }
    [ConcurrencyCheck] public long Version { get; set; }
}

public record ExportProgress(string Id, string Status, string Name, DateTime Expires, bool Changed);
public sealed class ExportService(IDbContextFactory<WorkforceDb> factory, Store store, IDataProtectionProvider protection)
{
    private record Package(CalendarQuery Query, CalendarSnapshot Snapshot, string[] Members, bool Named, string Name)
    {
        public void Check(State state, string owner)
        {
            if (state.Me.Id != owner) throw new RuleException("Download unavailable.");
            var (people,named) = Query.Authorize(state);
            if (named != Named || !people.Select(p => p.Id).SequenceEqual(Members))
                throw new RuleException("Calendar access changed. Request a fresh file.");
        }
    }

    private IDataProtector Protector(ExportJob job,string purpose) =>
        protection.CreateProtector("Workforce.Calendar.v1",job.Owner,job.Id,purpose);
    private Package Open(ExportJob job) =>
        JsonSerializer.Deserialize<Package>(Protector(job,"snapshot").Unprotect(job.Payload))!;

    public async Task<string> PrepareAsync(ClaimsPrincipal user, CalendarQuery query, long expected)
    {
        if (!query.Ics && (query.First.Day != 1 || query.First.Year != query.Last.Year ||
            (query.First.AddMonths(1).AddDays(-1) != query.Last &&
                (query.First.Month != 1 || query.First.AddYears(1).AddDays(-1) != query.Last))))
            throw new RuleException("Select a month or full year for Excel.");
        var job = new ExportJob { Expires = DateTime.UtcNow.AddMinutes(15) };
        await store.ExecuteAsync(user,Guid.NewGuid().ToString("N"),s =>
        {
            if (expected != s.Revision) throw new RuleException("The schedule changed. Refresh and check the dates before downloading.");
            var (people,named) = query.Authorize(s);
            var data = query.Capture(s);
            if (query.Ics ? data.Events.Length == 0 : !data.Days.Any(d => d.Counts.Sum() > 0))
                throw new RuleException("No matching entries in this period.");
            var slug = string.Concat(data.Scope.Select(c => char.IsLetterOrDigit(c) ? c : '-').Take(65));
            string range = query.Last.DayNumber-query.First.DayNumber >= 364 && query.First.DayOfYear == 1
                ? query.First.ToString("yyyy",CultureInfo.InvariantCulture)
                : query.First.Day == 1 && query.Last == query.First.AddMonths(1).AddDays(-1)
                    ? query.First.ToString("yyyy-MM",CultureInfo.InvariantCulture)
                    : FormattableString.Invariant($"{query.First:yyyy-MM-dd}_{query.Last:yyyy-MM-dd}");
            var package = new Package(query,data,people.Select(p=>p.Id).ToArray(),named,
                $"{slug}-{range}."+(query.Ics ? "ics" : "xlsx"));
            job.Owner = s.Me.Id;
            job.Payload = Protector(job,"snapshot").Protect(JsonSerializer.SerializeToUtf8Bytes(package));
            s.Audit("Export requested",$"{job.Id} / {package.Name} / {query.Filter} / revision {s.Revision}");
        });
        await using var db = await factory.CreateDbContextAsync();
        db.ExportJobs.Add(job);
        await db.SaveChangesAsync();
        return job.Id;
    }

    public async Task<ExportProgress> ProgressAsync(ClaimsPrincipal user,string id,string? action = null)
    {
        var state = await store.ReadAsync(user);
        await using var db = await factory.CreateDbContextAsync();
        var job = await db.ExportJobs.SingleOrDefaultAsync(j=>j.Id==id && j.Owner==state.Me.Id);
        if (job==null || job.Expires <= DateTime.UtcNow) throw new RuleException("This file expired. Request a new copy.");
        var package = Open(job);
        package.Check(state,job.Owner);
        if (action=="cancel" || action=="retry" && job.Status=="Failed")
        {
            if (action=="cancel") db.ExportJobs.Remove(job);
            else { job.Status="Queued"; job.Version++; }
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateConcurrencyException) { throw new RuleException("The job changed. Check its current status."); }
        }
        return new(job.Id,job.Status,package.Name,job.Expires,state.Revision > package.Snapshot.Revision + 1);
    }

    public async Task<bool> ProcessNext(CancellationToken cancel)
    {
        var now = DateTime.UtcNow;
        await using var db = await factory.CreateDbContextAsync(cancel);
        await db.ExportJobs.Where(j=>j.Expires<=now).ExecuteDeleteAsync(cancel);
        var job = await db.ExportJobs.Where(j=>j.Status=="Queued" || j.Status=="Preparing" && j.LeaseUntil <= now)
            .OrderBy(j=>j.Expires).FirstOrDefaultAsync(cancel);
        if (job==null) return false;
        job.Status="Preparing";
        job.LeaseUntil=now.AddMinutes(3);
        job.Version++;
        await db.SaveChangesAsync(cancel);
        try
        {
            var package = Open(job);
            package.Check(await store.ReadForWorkerAsync(job.Owner),job.Owner);
            var bytes = package.Query.Ics ? CalendarFiles.WriteIcs(package.Snapshot)
                : CalendarFiles.WriteWorkbook(package.Snapshot,cancel);
            package.Check(await store.ReadForWorkerAsync(job.Owner),job.Owner);
            job.Artifact = Protector(job,"file").Protect(bytes);
            job.Status="Ready";
        }
        catch (RuleException) { db.ExportJobs.Remove(job); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            job.Status="Failed";
            job.Version++;
            await db.SaveChangesAsync(cancel);
            throw;
        }
        job.Version++;
        await db.SaveChangesAsync(cancel);
        return true;
    }

    public async Task<IResult> Download(ClaimsPrincipal user, string id)
    {
        try
        {
            var state = await store.ReadAsync(user);
            await using var db = await factory.CreateDbContextAsync();
            var job = await db.ExportJobs.AsNoTracking().SingleOrDefaultAsync(j=>j.Id==id && j.Owner==state.Me.Id);
            if (job?.Status!="Ready" || job.Artifact == null || job.Expires <= DateTime.UtcNow) return Results.NotFound();
            var package = Open(job);
            await store.ExecuteAsync(user,Guid.NewGuid().ToString("N"),s =>
            {
                package.Check(s,job.Owner);
                s.Audit("Export downloaded",$"{job.Id} / {package.Name} / revision {package.Snapshot.Revision}");
            });
            if (!await db.ExportJobs.AnyAsync(j=>j.Id==id && j.Version==job.Version && j.Expires>DateTime.UtcNow))
                return Results.NotFound();
            return Results.File(Protector(job,"file").Unprotect(job.Artifact),
                package.Query.Ics ? CalendarFiles.Ical : CalendarFiles.Excel,package.Name);
        }
        catch (RuleException) { return Results.NotFound(); }
        catch (CryptographicException) { return Results.NotFound(); }
    }
}

public sealed class ExportWorker(IServiceScopeFactory scopes, ILogger<ExportWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<ExportService>().ProcessNext(stoppingToken)) continue;
            }
            catch (DbUpdateConcurrencyException) { /* Another worker or cancellation won. */ }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex,"Calendar export failed. Check job status and storage."); }
            await Task.Delay(1500,stoppingToken);
        }
    }
}

public static class ExportRegistration
{
    public static IServiceCollection AddWorkforceExports(this IServiceCollection services)
    {
        services.AddDataProtection();
        services.AddScoped<ExportService>();
        services.AddHostedService<ExportWorker>();
        return services;
    }
    public static void MapWorkforceExports(this IEndpointRouteBuilder app) =>
        app.MapGet("/exports/{id:guid}", async (HttpContext ctx, Guid id, ExportService service) =>
        {
            ctx.Response.Headers.CacheControl = "private, no-store";
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            return await service.Download(ctx.User,id.ToString("N"));
        }).RequireAuthorization();
}
