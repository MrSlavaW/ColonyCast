using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

// Minimal EBS + mod-backend skeleton implementing the RimConnect mod contract.
// Single dev channel in memory; multi-channel/persistence/Twitch extension auth come later.
//
// Config (env vars):
//   RIMCONNECT_MOD_SECRET  secret the mod sends to POST /auth/mod   (default: dev-secret-change-me)
//   RIMCONNECT_JWT_KEY     HMAC key for mod JWTs                   (default: dev-only-key-change-me)
//   RIMCONNECT_DEV_KEY     header value required for /dev/*        (default: dev)
// Run: dotnet run --project Server/RimConnect.Server --urls http://localhost:8080

var builder = WebApplication.CreateSlimBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["Urls"] ?? "http://localhost:8080");
var app = builder.Build();

string modSecret = Environment.GetEnvironmentVariable("RIMCONNECT_MOD_SECRET") ?? "dev-secret-change-me";
string jwtKey = Environment.GetEnvironmentVariable("RIMCONNECT_JWT_KEY") ?? "dev-only-key-change-me";
string devKey = Environment.GetEnvironmentVariable("RIMCONNECT_DEV_KEY") ?? "dev";

var store = new DevStore();

string IssueToken()
{
    static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    string header = B64("{\"alg\":\"HS256\",\"typ\":\"JWT\"}");
    long exp = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds();
    string payload = B64($"{{\"sub\":\"dev-channel\",\"exp\":{exp}}}");
    using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(jwtKey));
    string sig = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{header}.{payload}"))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    return $"{header}.{payload}.{sig}";
}

bool TokenValid(HttpRequest req)
{
    string? auth = req.Headers.Authorization.ToString();
    if (string.IsNullOrWhiteSpace(auth) || !auth.StartsWith("Bearer ")) return false;
    string token = auth["Bearer ".Length..];
    var parts = token.Split('.');
    if (parts.Length != 3) return false;
    using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(jwtKey));
    string expected = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{parts[0]}.{parts[1]}"))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(parts[2]));
}

bool IsDev(HttpRequest req) => req.Headers["X-Dev-Key"].ToString() == devKey;

app.MapGet("/health", () => Results.Ok(new { ok = true, commands = store.QueueCount, validCommands = store.ValidCount }));

// ---- Mod contract -------------------------------------------------------

app.MapPost("/auth/mod", async (HttpRequest req) =>
{
    var body = await req.ReadFromJsonAsync<AuthModRequest>();
    if (body == null || body.secret != modSecret) return Results.Unauthorized();
    return Results.Ok(new AuthModResponse { token = IssueToken() });
});

app.MapPost("/command/valid", async (HttpRequest req) =>
{
    if (!TokenValid(req)) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<ValidCommandChunk>();
    if (body?.validCommands != null) store.Register(body.validCommands);
    return Results.Ok(new { success = true });
});

app.MapGet("/command/valid", (HttpRequest req) =>
{
    if (!TokenValid(req)) return Results.Unauthorized();
    return Results.Ok(new { commands = store.Options() });
});

app.MapPost("/command/options", async (HttpRequest req) =>
{
    if (!TokenValid(req)) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<CommandOptionListBody>();
    if (body?.commandOptions != null) store.UpdateOptions(body.commandOptions);
    return Results.Ok(new { success = true });
});

app.MapGet("/command/list", (HttpRequest req) =>
{
    if (!TokenValid(req)) return Results.Unauthorized();
    return Results.Ok(new { commands = store.PeekQueue() });
});

app.MapDelete("/command/list", (HttpRequest req) =>
{
    if (!TokenValid(req)) return Results.Unauthorized();
    int n = int.TryParse(req.Query["toDelete"].ToString(), out var v) ? v : 0;
    store.AckQueue(n);
    return Results.Ok(new { success = true });
});

app.MapPost("/mod/world", async (HttpRequest req) =>
{
    if (!TokenValid(req)) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<PostWorldBody>();
    store.WorldName = body?.world;
    return Results.Ok(new { success = true });
});

app.MapGet("/loyalty/config", (HttpRequest req) =>
{
    if (!TokenValid(req)) return Results.Unauthorized();
    return Results.Ok(new ConfigBody { silverAwardPoints = store.SilverAwardPoints });
});

app.MapPost("/loyalty/config", async (HttpRequest req) =>
{
    if (!TokenValid(req)) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<ConfigBody>();
    if (body != null) store.SilverAwardPoints = body.silverAwardPoints;
    return Results.Ok(new { success = true });
});

// ---- Dev-only injection (stands in for Twitch events until then) ---------

app.MapPost("/dev/enqueue", async (HttpRequest req) =>
{
    if (!IsDev(req)) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<CommandDto>();
    if (body == null || string.IsNullOrEmpty(body.actionHash)) return Results.BadRequest(new { error = "actionHash required" });
    store.Enqueue(body);
    return Results.Ok(new { queued = store.QueueCount });
});

app.MapGet("/dev/state", (HttpRequest req) =>
{
    if (!IsDev(req)) return Results.Unauthorized();
    return Results.Ok(new
    {
        store.WorldName,
        store.SilverAwardPoints,
        queued = store.PeekQueue(),
        validCount = store.ValidCount,
        sampleValid = store.SampleValid(5)
    });
});

app.Run();

// ---- DTOs (wire names intentionally match the mod's DTOs) ----------------

public sealed class AuthModRequest { public string? secret { get; set; } }
public sealed class AuthModResponse { public string? token { get; set; } }
public sealed class PostWorldBody { public string? world { get; set; } }
public sealed class ConfigBody { public int silverAwardPoints { get; set; } }

public sealed class ValidCommandDto
{
    public string? actionHash { get; set; }
    public string? name { get; set; }
    public string? description { get; set; }
    public string? category { get; set; }
    public string? prefix { get; set; }
    public bool shouldShowAmount { get; set; }
    public int localCooldownMs { get; set; }
    public int globalCooldownMs { get; set; }
    public int costSilverStore { get; set; }
    public string? bitStoreSKU { get; set; }
}

public sealed class ValidCommandChunk
{
    public List<ValidCommandDto>? validCommands { get; set; }
    public int totalPackets { get; set; }
    public int packetNumber { get; set; }
}

public sealed class CommandOptionDto
{
    public string? actionHash { get; set; }
    public int localCooldownMs { get; set; }
    public int globalCooldownMs { get; set; }
    public int costSilverStore { get; set; }
}

public sealed class CommandOptionListBody { public List<CommandOptionDto>? commandOptions { get; set; } }

public sealed class CommandDto
{
    public string? actionHash { get; set; }
    public int amount { get; set; }
    public string? boughtBy { get; set; }
}

// ---- In-memory dev store --------------------------------------------------

public sealed class DevStore
{
    private readonly object _lock = new();
    private readonly Dictionary<string, ValidCommandDto> _valid = new();
    private readonly Dictionary<string, CommandOptionDto> _options = new();
    private readonly Queue<CommandDto> _queue = new();

    public string? WorldName { get; set; }
    public int SilverAwardPoints { get; set; } = 10;
    public int QueueCount { get { lock (_lock) return _queue.Count; } }
    public int ValidCount { get { lock (_lock) return _valid.Count; } }

    public void Register(IEnumerable<ValidCommandDto> commands)
    {
        lock (_lock)
        {
            foreach (var c in commands)
            {
                if (string.IsNullOrEmpty(c.actionHash)) continue;
                _valid[c.actionHash!] = c;
                _options.TryAdd(c.actionHash!, new CommandOptionDto
                {
                    actionHash = c.actionHash,
                    localCooldownMs = c.localCooldownMs,
                    globalCooldownMs = c.globalCooldownMs,
                    costSilverStore = c.costSilverStore
                });
            }
        }
    }

    public List<CommandOptionDto> Options()
    {
        lock (_lock) return _options.Values.ToList();
    }

    public List<object> SampleValid(int count)
    {
        lock (_lock)
        {
            return _valid.Values.Take(count)
                .Select(c => (object)new { actionHash = c.actionHash, name = c.name, category = c.category })
                .ToList();
        }
    }

    public void UpdateOptions(IEnumerable<CommandOptionDto> options)
    {
        lock (_lock)
        {
            foreach (var o in options)
            {
                if (!string.IsNullOrEmpty(o.actionHash)) _options[o.actionHash!] = o;
            }
        }
    }

    public void Enqueue(CommandDto command) { lock (_lock) _queue.Enqueue(command); }
    public List<CommandDto> PeekQueue() { lock (_lock) return _queue.ToList(); }

    public void AckQueue(int count)
    {
        lock (_lock)
        {
            for (int i = 0; i < count && _queue.Count > 0; i++) _queue.Dequeue();
        }
    }
}
