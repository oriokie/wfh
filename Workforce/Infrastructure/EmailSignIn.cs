using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Workforce.Components;

namespace Workforce;

/// <summary>
/// A password for one employee. It is only valid while Email matches the employee's address, so
/// changing or clearing the address ends the password, any open link and every session.
/// </summary>
public class Login
{
    public string PersonId { get; set; } = "";
    public string Email { get; set; } = "";
    public string? PasswordHash { get; set; }
    // Changes with the password. Each session carries the value it signed in with.
    public string Stamp { get; set; } = "";
    public string? LinkHash { get; set; }
    public DateTime? LinkExpires { get; set; }
    public int Failures { get; set; }
    public DateTime? LockedUntil { get; set; }
}

public sealed class EmailSignIn(IDbContextFactory<WorkforceDb> factory, Store store, TimeProvider clock)
{
    public const int LinkHours = 24, MinPassword = 12, MaxPassword = 128;
    private const int Attempts = 10;
    private static readonly PasswordHasher<Login> Hasher =
        new(Microsoft.Extensions.Options.Options.Create(new PasswordHasherOptions { IterationCount = 210_000 }));
    // Verified when no account matches, so response time does not reveal who is registered.
    private static readonly string Decoy = Hasher.HashPassword(new(), Guid.NewGuid().ToString());
    private DateTime Utc => clock.GetUtcNow().UtcDateTime;

    public static string Normalize(string? email) => (email ?? "").Trim().ToLowerInvariant();
    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static IQueryable<Login> Usable(WorkforceDb db) =>
        db.Logins.Where(l => db.People.Any(p => p.Id == l.PersonId && p.Active && p.Email == l.Email));

    /// <summary>Returns a one-time token for an administrator to pass on. An existing password works until it is used.</summary>
    public async Task<string> CreateLink(ClaimsPrincipal administrator, string personId)
    {
        await store.ExecuteAsync(administrator, Guid.NewGuid().ToString("N"), s =>
        {
            if (!s.Me.Admin) throw new RuleException("Administrator access is required.");
            var person = s.Person(personId);
            if (!person.Active || person.Email == null) throw new RuleException("Save an active account with an email address first.");
            s.Audit("Sign-in link created", person.Id);
        });
        await using var db = await factory.CreateDbContextAsync();
        return await Issue(db, await db.People.SingleAsync(p => p.Id == personId));
    }

    public async Task<IReadOnlyList<(string Name, string Email, string Link)>> CreateLinks(ClaimsPrincipal administrator, IEnumerable<string> personIds)
    {
        var ids = personIds.Distinct().ToArray();
        var links = new List<(string, string, string)>();
        foreach (var id in ids)
        {
            var token = await CreateLink(administrator, id);
            await using var db = await factory.CreateDbContextAsync();
            var person = await db.People.SingleAsync(p => p.Id == id);
            links.Add((person.Name, person.Email ?? "", token));
        }
        return links;
    }

    /// <summary>For the server operator: the first administrator, or one who is locked out.</summary>
    public async Task<string> CreateLinkFromHost(string email)
    {
        email = Normalize(email);
        await using var db = await factory.CreateDbContextAsync();
        var person = await db.People.SingleOrDefaultAsync(p => p.Active && p.Email == email)
            ?? throw new RuleException("No active employee has that email address.");
        await Record(db, "Sign-in link created on the server", person.Id, "worker");
        return await Issue(db, person);
    }

    private async Task<string> Issue(WorkforceDb db, Person person)
    {
        if (person.Email == null) throw new RuleException("Save an email address first.");
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var login = await db.Logins.FindAsync(person.Id);
        if (login == null) db.Add(login = new() { PersonId = person.Id });
        if (login.Email != person.Email)
        {
            login.Email = person.Email;
            login.PasswordHash = null;
            login.Stamp = Guid.NewGuid().ToString("N");
        }
        login.LinkHash = Hash(token);
        login.LinkExpires = Utc.AddHours(LinkHours);
        await db.SaveChangesAsync();
        return token;
    }

    /// <summary>The address a link belongs to, or null when the link is unknown, used or expired.</summary>
    public async Task<string?> LinkEmail(string? token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        var hash = Hash(token);
        var now = Utc;
        await using var db = await factory.CreateDbContextAsync();
        return await Usable(db).Where(l => l.LinkHash == hash && l.LinkExpires > now).Select(l => l.Email).SingleOrDefaultAsync();
    }

    public async Task<ClaimsPrincipal> SetPassword(string? token, string password)
    {
        var email = await LinkEmail(token) ?? throw new RuleException("This link has expired or was already used.");
        if (password.Length is < MinPassword or > MaxPassword)
            throw new RuleException($"Use between {MinPassword} and {MaxPassword} characters.");
        if (password.Contains(email, StringComparison.OrdinalIgnoreCase) || password.Distinct().Count() < 5)
            throw new RuleException("Choose a password that is harder to guess.");
        var link = Hash(token!);
        var now = Utc;
        var hash = Hasher.HashPassword(new(), password);
        var stamp = Guid.NewGuid().ToString("N");
        await using var db = await factory.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        // The link is matched and consumed in one statement, so it works once.
        if (await Usable(db).Where(l => l.LinkHash == link && l.LinkExpires > now).ExecuteUpdateAsync(x => x
                .SetProperty(l => l.PasswordHash, hash).SetProperty(l => l.Stamp, stamp)
                .SetProperty(l => l.LinkHash, (string?)null).SetProperty(l => l.LinkExpires, (DateTime?)null)
                .SetProperty(l => l.Failures, 0).SetProperty(l => l.LockedUntil, (DateTime?)null)) != 1)
            throw new RuleException("This link has expired or was already used.");
        var person = await db.People.AsNoTracking().SingleAsync(p => p.Email == email);
        await Record(db, "Password set", person.Id, person.Id);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Principal(person, stamp);
    }

    /// <summary>Returns null for every kind of failure.</summary>
    public async Task<ClaimsPrincipal?> SignIn(string? email, string password)
    {
        email = Normalize(email);
        var now = Utc;
        if (password.Length > MaxPassword) return null;
        await using var db = await factory.CreateDbContextAsync();
        var login = await Usable(db).AsNoTracking().SingleOrDefaultAsync(l => l.Email == email && l.PasswordHash != null);
        // Count the attempt before checking it, so parallel guesses cannot exceed the limit.
        // MariaDB applies assignments in order: LockedUntil must read Failures before it changes.
        var until = (DateTime?)now.AddMinutes(15);
        var allowed = login != null && await db.Logins
            .Where(l => l.PersonId == login.PersonId && (l.LockedUntil == null || l.LockedUntil <= now))
            .ExecuteUpdateAsync(x => x
                .SetProperty(l => l.LockedUntil, l => l.Failures >= Attempts - 1 ? until : null)
                .SetProperty(l => l.Failures, l => l.Failures >= Attempts - 1 ? 0 : l.Failures + 1)) == 1;
        var matches = Hasher.VerifyHashedPassword(new(), login?.PasswordHash ?? Decoy, password) != PasswordVerificationResult.Failed;
        if (!allowed || !matches) return null;
        await db.Logins.Where(l => l.PersonId == login!.PersonId).ExecuteUpdateAsync(x => x
            .SetProperty(l => l.Failures, 0).SetProperty(l => l.LockedUntil, (DateTime?)null));
        return Principal(await db.People.AsNoTracking().SingleAsync(p => p.Id == login!.PersonId), login!.Stamp);
    }

    public static async Task<bool> Current(WorkforceDb db, ClaimsPrincipal user)
    {
        // Entra and demo sessions have no stamp.
        if (user.FindFirstValue("stamp") is not { } stamp) return true;
        var subject = user.FindFirstValue("oid");
        return await Usable(db).AnyAsync(l => l.Stamp == stamp && db.People.Any(p => p.Id == l.PersonId && p.Subject == subject));
    }

    private static ClaimsPrincipal Principal(Person person, string stamp) =>
        new(new ClaimsIdentity([new("oid", person.Subject), new("stamp", stamp)], CookieAuthenticationDefaults.AuthenticationScheme));

    private async Task Record(WorkforceDb db, string action, string detail, string actor) =>
        db.History.Add(new() { Actor = actor, At = Utc, Action = action, Detail = detail,
            Version = await db.Policies.Select(p => p.Version).SingleAsync() });
}

public static class EmailSignInEndpoints
{
    public const string Path = "/account/sign-in";

    public static void AddEmailSignIn(this IServiceCollection services)
    {
        services.AddSingleton<EmailSignIn>();
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Generous enough for an office behind one address. Each account also has its own lockout.
            o.AddPolicy("sign-in", c => RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress,
                _ => new() { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
        });
    }

    public static void MapEmailSignIn(this WebApplication app, bool entra)
    {
        app.UseRateLimiter();
        var account = app.MapGroup("/account").AllowAnonymous();

        IResult Page(int status, string? returnUrl, string? email = null, string? error = null) =>
            new RazorComponentResult<SignIn>(new { Entra = entra, ReturnUrl = Local(returnUrl), Email = email, Error = error })
                { StatusCode = status };
        IResult PasswordPage(int status, string? token, string? email, string? error = null) =>
            new RazorComponentResult<SetPassword>(new { Token = token, Email = email, Error = error }) { StatusCode = status };

        account.MapGet("/sign-in", (HttpContext c, string? returnUrl) =>
            c.User.Identity?.IsAuthenticated == true ? Results.LocalRedirect(Local(returnUrl)) : Page(200, returnUrl));
        account.MapPost("/sign-in", async (HttpContext c, IAntiforgery anti, EmailSignIn logins) =>
        {
            if (!await anti.IsRequestValidAsync(c)) return Page(400, "/", error: "The page expired. Try again.");
            var form = await c.Request.ReadFormAsync();
            var user = await logins.SignIn(form["email"], form["password"].ToString());
            if (user == null)
                return Page(401, form["returnUrl"], form["email"],
                    "The email or password is incorrect. After repeated attempts, wait 15 minutes or ask your administrator for a new link.");
            await c.SignInAsync(user);
            return Results.LocalRedirect(Local(form["returnUrl"]));
        }).RequireRateLimiting("sign-in");

        account.MapGet("/password", async (string? token, EmailSignIn logins) => PasswordPage(200, token, await logins.LinkEmail(token)));
        account.MapPost("/password", async (HttpContext c, IAntiforgery anti, EmailSignIn logins) =>
        {
            if (!await anti.IsRequestValidAsync(c)) return Results.BadRequest();
            var form = await c.Request.ReadFormAsync();
            string token = form["token"].ToString(), password = form["password"].ToString();
            try
            {
                if (password != form["confirm"].ToString()) throw new RuleException("The passwords do not match.");
                await c.SignInAsync(await logins.SetPassword(token, password));
                return Results.LocalRedirect("/");
            }
            catch (RuleException e) { return PasswordPage(400, token, await logins.LinkEmail(token), e.Message); }
        }).RequireRateLimiting("sign-in");

        if (entra)
            account.MapGet("/entra", (string? returnUrl) => Results.Challenge(
                new AuthenticationProperties { RedirectUri = Local(returnUrl) }, [OpenIdConnectDefaults.AuthenticationScheme]));
    }

    public static string Local(string? url) =>
        url is ['/', ..] && url is not ['/', '/' or '\\', ..] && !url.Any(char.IsControl) ? url : "/";
}
