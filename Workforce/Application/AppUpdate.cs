using System.Net.Http.Headers;
using System.Text.Json;

namespace Workforce;

public sealed record AppVersion(string Sha, string BuiltAt, string Source);
public sealed record RemoteCommit(string Sha, string Date, string Message);
public sealed record UpdateStatus(string State, string Action, string Message, string Log, string? RollbackSha);

public sealed class AppUpdate(IConfiguration config, IHttpClientFactory http)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    public string DirectoryPath => config["Workforce:UpdateDir"] ?? "";
    public bool Configured => DirectoryPath.Length > 0 && Directory.Exists(DirectoryPath);

    public AppVersion Current()
    {
        var sha = First(config["Workforce:GitSha"], Environment.GetEnvironmentVariable("WORKFORCE_GIT_SHA"), ReadFile("version"));
        var built = First(config["Workforce:BuiltAt"], Environment.GetEnvironmentVariable("WORKFORCE_BUILT_AT"), ReadFile("built-at"));
        return new(string.IsNullOrWhiteSpace(sha) ? "unknown" : sha.Trim(),
            string.IsNullOrWhiteSpace(built) ? "" : built.Trim(), "oriokie/wfh");
    }

    public async Task<RemoteCommit?> LatestMain(CancellationToken cancel = default)
    {
        try
        {
            var client = http.CreateClient("github");
            using var response = await client.GetAsync("https://api.github.com/repos/oriokie/wfh/commits/main", cancel);
            if (!response.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
            var root = doc.RootElement;
            var sha = root.GetProperty("sha").GetString() ?? "";
            var date = root.GetProperty("commit").GetProperty("committer").GetProperty("date").GetString() ?? "";
            var message = root.GetProperty("commit").GetProperty("message").GetString()?.Split('\n')[0] ?? "";
            return new(sha, date, message);
        }
        catch { return null; }
    }

    public UpdateStatus ReadStatus()
    {
        if (!Configured) return new("unavailable", "", "The host updater is not installed.", "", null);
        var path = Path.Combine(DirectoryPath, "status.json");
        if (!File.Exists(path)) return new("idle", "", "No update has been requested yet.", TailLog(), RollbackSha());
        try
        {
            var status = JsonSerializer.Deserialize<UpdateStatus>(File.ReadAllText(path), Json)
                ?? new("idle", "", "", "", null);
            return status with { Log = TailLog(), RollbackSha = status.RollbackSha ?? RollbackSha() };
        }
        catch { return new("unknown", "", "The updater status file could not be read.", TailLog(), RollbackSha()); }
    }

    public void Request(string action, string actor)
    {
        if (action is not ("update" or "rollback")) throw new RuleException("Choose update or rollback.");
        if (!Configured) throw new RuleException("Install the host updater before requesting an update.");
        var current = ReadStatus();
        if (current.State is "queued" or "running") throw new RuleException("An update is already in progress.");
        var request = new { action, actor, at = DateTime.UtcNow };
        File.WriteAllText(Path.Combine(DirectoryPath, "request.json"), JsonSerializer.Serialize(request, Json));
        File.WriteAllText(Path.Combine(DirectoryPath, "status.json"), JsonSerializer.Serialize(
            new UpdateStatus("queued", action, "Waiting for the host updater.", TailLog(), RollbackSha()), Json));
    }

    private string TailLog()
    {
        if (!Configured) return "";
        var path = Path.Combine(DirectoryPath, "update.log");
        if (!File.Exists(path)) return "";
        var lines = File.ReadAllLines(path);
        return string.Join('\n', lines.TakeLast(80));
    }

    private string? RollbackSha()
    {
        var path = Path.Combine(DirectoryPath, "rollback-sha");
        return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    }

    private string? ReadFile(string name)
    {
        foreach (var root in new[] { "/app", AppContext.BaseDirectory })
        {
            var path = Path.Combine(root, name);
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        return null;
    }

    private static string First(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
}

public static class AppUpdateServices
{
    public static IServiceCollection AddAppUpdate(this IServiceCollection services)
    {
        services.AddHttpClient("github", client =>
        {
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Workforce", "1.0"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            client.Timeout = TimeSpan.FromSeconds(8);
        });
        services.AddSingleton<AppUpdate>();
        return services;
    }
}
