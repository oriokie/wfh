using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Workforce;
using Workforce.Components;

var builder=WebApplication.CreateBuilder(args);
var demo=builder.IsDemo();
var connection=builder.Configuration.GetConnectionString("Workforce");
var generate=args.Contains("--schema");
var mariaDb=(builder.Configuration["Workforce:Database"] ?? "SqlServer") switch{
    "SqlServer"=>false,
    "MariaDb"=>true,
    _=>throw new InvalidOperationException("Set Workforce:Database to SqlServer or MariaDb.")
};
builder.Services.AddHealthChecks();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
if(!generate)builder.AddCorporateAccess();
builder.Services.AddDbContextFactory<WorkforceDb>(o=>{
    if(generate || !string.IsNullOrWhiteSpace(connection))
    {
        if(mariaDb)o.UseMariaDb(connection ?? "Server=localhost;Database=workforce");
        else o.UseSqlServer(connection ?? "Server=localhost;Database=Workforce");
    }
    else if(demo)o.UseSqlite(builder.Configuration["Workforce:LocalDb"] ?? "Data Source=workforce.db");
    else throw new InvalidOperationException("Configure ConnectionStrings:Workforce.");
});
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<Store>();
builder.Services.AddAppUpdate();
var readOnly=builder.Configuration.GetValue<bool>("Workforce:ReadOnly");
if(!readOnly)builder.Services.AddHostedService<QueueWorker>();
builder.Services.AddWorkforceExports();
builder.Services.AddSingleton(new RunMode(demo,readOnly,builder.UsesEmail()));
if(builder.UsesEmail())builder.Services.AddEmailSignIn();
var app=builder.Build();
await using(var db=await app.Services.GetRequiredService<IDbContextFactory<WorkforceDb>>().CreateDbContextAsync())
{
    if(generate)
    {
        if(!mariaDb)Console.WriteLine("SET QUOTED_IDENTIFIER ON;\nSET ANSI_NULLS ON;\nSET ANSI_PADDING ON;\nSET ANSI_WARNINGS ON;\nSET CONCAT_NULL_YIELDS_NULL ON;\nSET ARITHABORT ON;\nSET NUMERIC_ROUNDABORT OFF;\nGO");
        Console.Write(db.Database.GenerateCreateScript());
        return;
    }
    Scheduling.VerifyRuntime();
    await SchemaUpgrade.Apply(db);
    await Seed.Initialize(db,demo,builder.Configuration);
    await SchemaUpgrade.Apply(db);
}
if(builder.Configuration["sign-in-link"] is { } address)
{
    var logins=app.Services.GetService<EmailSignIn>() ?? throw new InvalidOperationException("Email sign-in is turned off.");
    try
    {
        var token=await logins.CreateLinkFromHost(address);
        Console.WriteLine($"{builder.Configuration["Workforce:PublicUrl"]?.TrimEnd('/')}/account/password?token={token}");
        Console.WriteLine($"This link works once and expires in {EmailSignIn.LinkHours} hours.");
    }
    catch(RuleException e){Console.Error.WriteLine(e.Message);Environment.ExitCode=1;}
    return;
}
app.UseStaticFiles();
app.UseCorporateAccess(demo);
app.MapHealthChecks("/health/live").AllowAnonymous();
app.MapGet("/health/ready",async (WorkforceDb db)=>await db.Policies.AnyAsync() ? Results.Ok() : Results.StatusCode(503)).AllowAnonymous();
if(demo)
{
    app.MapPost("/demo/switch",async (HttpContext c, IAntiforgery anti,WorkforceDb db)=>{
        if(!await anti.IsRequestValidAsync(c))return Results.BadRequest();
        var id=(await c.Request.ReadFormAsync())["person"].ToString();
        var p=await db.People.SingleOrDefaultAsync(x=>x.Id==id && x.Active);
        if(p==null)return Results.BadRequest();
        await c.SignInAsync(Identity.DemoUser(p.Subject));
        return Results.LocalRedirect("/");
    });
}
if(builder.UsesEmail())app.MapEmailSignIn(builder.UsesEntra());
app.MapWorkforceExports();
app.MapGet("/leave-summary.xlsx", async (HttpContext context, Store store) =>
{
    if (context.User.Identity?.IsAuthenticated != true) return Results.Unauthorized();
    var state = await store.ReadAsync(context.User);
    if (!state.Me.Admin && state.Me.Access is not ("Manager" or "Supervisor")) return Results.Forbid();
    var year = int.TryParse(context.Request.Query["year"], out var value) ? value : state.Today.Year;
    var bytes = LeaveScheduleExport.Write(state, year);
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"leave-schedule-{year}.xlsx");
});
app.MapGet("/leave-schedule.xlsx", async (HttpContext context, Store store) =>
{
    if (context.User.Identity?.IsAuthenticated != true) return Results.Unauthorized();
    var state = await store.ReadAsync(context.User);
    var year = int.TryParse(context.Request.Query["year"], out var value) ? value : state.Today.Year;
    var bytes = LeaveScheduleExport.Write(state, year);
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"leave-schedule-{year}.xlsx");
});
app.MapRazorComponents<App>().AddInteractiveServerRenderMode().Add(endpoint =>
{
    foreach (var options in endpoint.Metadata.OfType<Microsoft.AspNetCore.Http.Connections.HttpConnectionDispatcherOptions>())
        options.CloseOnAuthenticationExpiration = true;
});
app.Run();

public record RunMode(bool Demo, bool ReadOnly=false, bool EmailSignIn=false);
