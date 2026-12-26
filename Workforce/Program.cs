using Workforce;

var builder=WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();
builder.AddCorporateAccess();
var app=builder.Build();
app.UseCorporateAccess(builder.IsDemo());
app.MapHealthChecks("/health/live").AllowAnonymous();
app.Run();
