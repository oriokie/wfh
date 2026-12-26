using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Workforce.Tests;

public sealed class EmailSignInTests : IAsyncLifetime
{
    private sealed class Clock : TimeProvider
    {
        public TimeSpan Ahead;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Ahead;
    }
    private const string Email = "maya@example.com", Password = "correct horse battery";
    private readonly Clock clock = new();
    private ServiceProvider services = null!;
    private IDbContextFactory<WorkforceDb> factory = null!;
    private Store store = null!;
    private EmailSignIn logins = null!;

    public async Task InitializeAsync()
    {
        var name = $"WorkforceTest{Guid.NewGuid():N}";
        services = new ServiceCollection().AddDbContextFactory<WorkforceDb>(o => TestDatabase.Use(o, name)).BuildServiceProvider();
        factory = services.GetRequiredService<IDbContextFactory<WorkforceDb>>();
        await using var db = await factory.CreateDbContextAsync();
        await Seed.Initialize(db, true, new ConfigurationBuilder().Build());
        store = new(factory, TimeProvider.System);
        logins = new(factory, store, clock);
        await SetEmail(Email);
    }
    public async Task DisposeAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.EnsureDeletedAsync();
        await services.DisposeAsync();
    }

    private async Task Change(string id, Action<Person> edit)
    {
        await using var db = await factory.CreateDbContextAsync();
        edit(await db.People.SingleAsync(p => p.Id == id));
        await db.SaveChangesAsync();
    }
    private Task SetEmail(string? email) => Change("maya", p => p.Email = email);
    private async Task<ClaimsPrincipal> Register() =>
        await logins.SetPassword(await logins.CreateLink(Identity.DemoUser("lee"), "maya"), Password);
    private async Task<bool> Current(ClaimsPrincipal user) =>
        await store.AccessCurrent(user, (await store.ReadForWorkerAsync("maya")).Me);

    [Fact]
    public async Task OneTimeLinkSetsAPasswordThatReachesTheSamePerson()
    {
        var token = await logins.CreateLink(Identity.DemoUser("lee"), "maya");
        Assert.Null(await logins.SignIn(Email, Password));
        Assert.Equal(Email, await logins.LinkEmail(token));
        await Assert.ThrowsAsync<RuleException>(() => logins.SetPassword(token, "short"));
        await Assert.ThrowsAsync<RuleException>(() => logins.SetPassword(token, "aaaaaaaaaaaaaaaa"));
        await Assert.ThrowsAsync<RuleException>(() => logins.SetPassword(token, "x" + Email));
        await logins.SetPassword(token, Password);
        await Assert.ThrowsAsync<RuleException>(() => logins.SetPassword(token, "another long password"));

        var user = await logins.SignIn("  MAYA@Example.com ", Password);
        Assert.Equal("maya", (await store.ReadAsync(user!)).Me.Id);
        Assert.Null(await logins.SignIn(Email, Password + "x"));
        Assert.Null(await logins.SignIn("nobody@example.com", Password));
        await using var db = await factory.CreateDbContextAsync();
        var saved = await db.Logins.SingleAsync();
        Assert.DoesNotContain(token, saved.LinkHash ?? "");
        Assert.DoesNotContain(Password, saved.PasswordHash);
        Assert.Equal(1, await db.History.CountAsync(h => h.Action == "Password set"));
    }

    [Fact]
    public async Task ALinkUsedTwiceAtOnceSetsOnePassword()
    {
        var token = await logins.CreateLink(Identity.DemoUser("lee"), "maya");
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async i =>
        {
            try { await logins.SetPassword(token, $"{Password} {i}"); return true; }
            catch (RuleException) { return false; }
        }));
        Assert.Single(results, x => x);
    }

    [Fact]
    public async Task LinksExpireAndANewerLinkReplacesTheOlderOne()
    {
        var older = await logins.CreateLink(Identity.DemoUser("lee"), "maya");
        var newer = await logins.CreateLinkFromHost(Email);
        Assert.Null(await logins.LinkEmail(older));
        Assert.Equal(Email, await logins.LinkEmail(newer));
        clock.Ahead = TimeSpan.FromHours(EmailSignIn.LinkHours + 1);
        Assert.Null(await logins.LinkEmail(newer));
        await Assert.ThrowsAsync<RuleException>(() => logins.SetPassword(newer, Password));
    }

    [Fact]
    public async Task OnlyAdministratorsCreateLinks()
    {
        await Assert.ThrowsAsync<RuleException>(() => logins.CreateLink(Identity.DemoUser("maya"), "maya"));
        await Assert.ThrowsAsync<RuleException>(() => logins.CreateLink(Identity.DemoUser("ali"), "maya"));
        await Assert.ThrowsAsync<RuleException>(() => logins.CreateLink(Identity.DemoUser("lee"), "nia"));
        await using var db = await factory.CreateDbContextAsync();
        Assert.Empty(await db.Logins.ToListAsync());
    }

    [Fact]
    public async Task RepeatedFailuresLockTheAccountEvenWhenTheyArriveTogether()
    {
        await Register();
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => logins.SignIn(Email, "wrong " + i)));
        Assert.Null(await logins.SignIn(Email, Password));
        clock.Ahead = TimeSpan.FromMinutes(16);
        Assert.NotNull(await logins.SignIn(Email, Password));
        // A success clears the count.
        for (var i = 0; i < 9; i++) Assert.Null(await logins.SignIn(Email, "wrong"));
        Assert.NotNull(await logins.SignIn(Email, Password));
    }

    [Fact]
    public async Task ResetAddressChangeAndDeactivationEndExistingSessions()
    {
        var first = await Register();
        Assert.True(await Current(first));
        var second = await Register();
        Assert.False(await Current(first));
        Assert.True(await Current(second));

        await SetEmail("new@example.com");
        Assert.False(await Current(second));
        Assert.Null(await logins.SignIn(Email, Password));
        Assert.Null(await logins.SignIn("new@example.com", Password));
        await SetEmail(null);
        Assert.Null(await logins.SignIn(Email, Password));

        await SetEmail(Email);
        var third = await Register();
        await Change("maya", p => p.Active = false);
        Assert.Null(await logins.SignIn(Email, Password));
        await using var db = await factory.CreateDbContextAsync();
        Assert.False(await EmailSignIn.Current(db, third));
    }

    [Fact]
    public async Task FirstAdministratorCanBeAnEmailAddress()
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.EnsureDeletedAsync();
        await db.Database.EnsureCreatedAsync();
        IConfiguration Config(string value) => new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { { "Workforce:FirstAdmin", value } }).Build();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Seed.Initialize(db, false, Config("not an address")));
        await Seed.Initialize(db, false, Config("Boss@Example.com"));
        var user = await logins.SetPassword(await logins.CreateLinkFromHost("boss@example.com"), Password);
        Assert.True((await store.ReadAsync(user)).Me.Admin);
    }
}

public class EmailIdentityTests
{
    private static void Apply(State s, Person p) => Administration.Apply(s, p, "Test", s.Policy.Version);

    [Fact]
    public void EmployeesNeedAnEntraIdOrAnEmailAndEmailOnlyAccountsCanMoveToEntra()
    {
        var s = Seed.Example(DateTime.UtcNow);
        s.Me = s.Person("lee");
        var person = new Person { UnitId = "clearing", Name = "New starter" };
        Assert.Throws<RuleException>(() => Apply(s, person));
        person.Email = "not an address";
        Assert.Throws<RuleException>(() => Apply(s, person));
        person.Email = " New@Example.com ";
        Apply(s, person);
        var saved = Administration.Copy(s.Person(person.Id));
        Assert.Equal("new@example.com", saved.Email);
        Assert.True(saved.LocalOnly);
        var duplicate = new Person { UnitId = "clearing", Name = "Copy", Email = "NEW@example.com" };
        Assert.Throws<RuleException>(() => Apply(s, duplicate));
        // A key must come from the server, never from the form.
        Assert.Throws<RuleException>(() => Apply(s, new Person { UnitId = "clearing", Name = "Forged", Email = "f@example.com", Subject = Person.NewLocalSubject() }));
        saved.Email = "";
        Assert.Throws<RuleException>(() => Apply(s, saved));
        saved.Subject = Guid.NewGuid().ToString();
        Apply(s, saved);
        Assert.False(s.Person(person.Id).LocalOnly);
        saved.Subject = Guid.NewGuid().ToString();
        Assert.Throws<RuleException>(() => Apply(s, saved));
    }

    [Theory]
    [InlineData("/calendar?x=1", "/calendar?x=1")]
    [InlineData("//evil.example", "/")]
    [InlineData("/\\evil.example", "/")]
    [InlineData("https://evil.example", "/")]
    [InlineData("/\t/evil.example", "/")]
    [InlineData(null, "/")]
    public void SignInReturnsOnlyToThisSite(string? url, string expected) => Assert.Equal(expected, EmailSignInEndpoints.Local(url));
}
