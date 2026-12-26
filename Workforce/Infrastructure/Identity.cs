using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Workforce;

public static class Identity
{
    public static bool IsDemo(this WebApplicationBuilder builder) =>
        builder.Environment.IsDevelopment() && builder.Configuration.GetValue("Workforce:Demo", true);
    public static bool UsesEntra(this WebApplicationBuilder b) => !b.IsDemo() && !string.IsNullOrWhiteSpace(b.Configuration["Entra:TenantId"]);
    public static bool UsesEmail(this WebApplicationBuilder b) => !b.IsDemo() && b.Configuration.GetValue<bool>("Workforce:EmailSignIn");
    public static string Subject(this ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && user.FindFirstValue("oid") is { Length: > 0 } key
        ? key : throw new RuleException("Sign in with your registered work account.");

    public static void AddCorporateAccess(this WebApplicationBuilder b)
    {
        var demo=b.IsDemo();
        var email=b.UsesEmail();
        var entra=b.UsesEntra();
        if(!demo && !email && !entra)throw new InvalidOperationException("Set Entra:TenantId or Workforce:EmailSignIn.");
        var auth=b.Services.AddAuthentication(o=>{
            o.DefaultScheme=CookieAuthenticationDefaults.AuthenticationScheme;
            o.DefaultChallengeScheme=demo || email ? o.DefaultScheme : OpenIdConnectDefaults.AuthenticationScheme;
        }).AddCookie(o=>{
            o.Cookie.Name=demo ? "Workforce.Demo" : "__Host-Workforce.Session";
            o.Cookie.Path="/";
            o.Cookie.HttpOnly=true;
            o.Cookie.SecurePolicy=demo ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
            o.ExpireTimeSpan=TimeSpan.FromHours(8);
            o.SlidingExpiration=false;
            if(!email)return;
            o.LoginPath=EmailSignInEndpoints.Path;
            o.ReturnUrlParameter="returnUrl";
            o.Events.OnValidatePrincipal=async ctx=>{
                await using var db=await ctx.HttpContext.RequestServices
                    .GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<WorkforceDb>>().CreateDbContextAsync();
                if(await EmailSignIn.Current(db,ctx.Principal!))return;
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            };
        });
        if(entra)
        {
            var tenant=Guid.Parse(b.Configuration["Entra:TenantId"] ?? throw new InvalidOperationException("Set Entra:TenantId."));
            auth.AddOpenIdConnect(o=>{
                o.Authority=$"https://login.microsoftonline.com/{tenant}/v2.0";
                o.ClientId=b.Configuration["Entra:ClientId"] ?? throw new InvalidOperationException("Set Entra:ClientId.");
                o.ClientSecret=b.Configuration["Entra:ClientSecret"] ?? throw new InvalidOperationException("Set Entra:ClientSecret.");
                o.ResponseType=OpenIdConnectResponseType.Code;
                o.UsePkce=true;
                o.MapInboundClaims=false;
                o.SaveTokens=false;
                o.Events.OnTokenValidated = ctx => {
                    if(ctx.Principal?.FindFirstValue("tid") != tenant.ToString() || !Guid.TryParse(ctx.Principal?.FindFirstValue("oid"),out _))
                        ctx.Fail("Corporate identity required.");
                    return Task.CompletedTask;
                };
            });
        }
        b.Services.AddSignalR(o=>o.MaximumReceiveMessageSize=32768);
        b.Services.AddAuthorization(o=>o.FallbackPolicy=o.DefaultPolicy);
        b.Services.AddCascadingAuthenticationState();
        b.Services.AddAntiforgery();
    }

    public static void UseCorporateAccess(this WebApplication app,bool demo)
    {
        if(!demo) { app.UseHsts(); app.UseHttpsRedirection(); }
        app.Use(async (ctx,next)=>{
            ctx.Response.Headers["X-Content-Type-Options"]="nosniff";
            ctx.Response.Headers["Referrer-Policy"]="same-origin";
            ctx.Response.Headers["X-Frame-Options"]="DENY";
            ctx.Response.Headers["Cache-Control"]="private,no-store";
            if(demo && (ctx.Connection.RemoteIpAddress is not {} ip || !System.Net.IPAddress.IsLoopback(ip)
                || ctx.Request.Host.Host.Trim('[',']') is not ("localhost" or "127.0.0.1" or "::1")))
            { ctx.Response.StatusCode=403; return; }
            await next();
        });
        app.UseAuthentication();
        if(demo) app.Use(async (ctx,next)=>{
            if(ctx.User.Identity?.IsAuthenticated != true)
            {
                ctx.User=DemoUser("maya");
                await ctx.SignInAsync(ctx.User);
            }
            await next();
        });
        app.UseAuthorization();
        app.UseAntiforgery();
        app.MapPost("/signout",async (HttpContext c,Microsoft.AspNetCore.Antiforgery.IAntiforgery anti)=>{
            if(!await anti.IsRequestValidAsync(c))return Results.BadRequest();
            var local=demo || c.User.HasClaim(x=>x.Type=="stamp");
            await c.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if(!local)await c.SignOutAsync(OpenIdConnectDefaults.AuthenticationScheme,new AuthenticationProperties{RedirectUri="/"});
            return local ? Results.LocalRedirect("/") : Results.Empty;
        });
    }
    public static ClaimsPrincipal DemoUser(string subject) =>
        new(new ClaimsIdentity([new Claim("oid",subject)],CookieAuthenticationDefaults.AuthenticationScheme));
}
