using Microsoft.Extensions.FileProviders;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

// ColonyCast EBS + mod backend (dev skeleton).
// - Mod contract below is wire-compatible with ColonyCastAPI in the RimWorld mod.
// - Twitch extension API: JWT verification (HS256, extension shared secret),
//   per-channel mod pairing secret, polls, command catalogue for Live Config.
// State is in-memory per channel; persistence/multi-tenant hardening comes later.
//
// Config (env vars):
//   COLONYCAST_MOD_SECRET        global dev fallback mod secret -> channel "dev" (default: dev-secret-change-me)
//   COLONYCAST_JWT_KEY           HMAC key for mod JWTs (default: dev-only-key-change-me)
//   COLONYCAST_DEV_KEY           X-Dev-Key header value for /dev/* (default: dev)
//   COLONYCAST_TWITCH_EXT_SECRET extension shared secret (base64), required for /twitch/*
//   COLONYCAST_EXTENSION_ROOT    path to Extension/ served statically (default: walk up from cwd)

var builder = WebApplication.CreateSlimBuilder(args);
builder.Services.AddCors();
builder.WebHost.UseUrls(builder.Configuration["Urls"] ?? "http://localhost:8080");
builder.WebHost.UseKestrelHttpsConfiguration();
var app = builder.Build();

app.UseCors(policy => policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod());

// Serve the Twitch extension front-end (panel/config/live) for local testing.
string? extensionRoot = Environment.GetEnvironmentVariable("COLONYCAST_EXTENSION_ROOT");
if (string.IsNullOrEmpty(extensionRoot))
{
    var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "Extension"))) dir = dir.Parent;
    extensionRoot = dir != null ? Path.Combine(dir.FullName, "Extension") : null;
}
if (extensionRoot != null && Directory.Exists(extensionRoot))
{
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(Path.GetFullPath(extensionRoot))
    });
}

string globalModSecret = Environment.GetEnvironmentVariable("COLONYCAST_MOD_SECRET") ?? "dev-secret-change-me";
string jwtKey = Environment.GetEnvironmentVariable("COLONYCAST_JWT_KEY") ?? "dev-only-key-change-me";
string devKey = Environment.GetEnvironmentVariable("COLONYCAST_DEV_KEY") ?? "dev";
string? extSecretB64 = Environment.GetEnvironmentVariable("COLONYCAST_TWITCH_EXT_SECRET");

var store = new ServerStore();

// ---- JWT helpers -----------------------------------------------------------

static string B64Url(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
static string B64UrlBytes(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

string IssueModToken(string channelId)
{
    string header = B64Url("{\"alg\":\"HS256\",\"typ\":\"JWT\"}");
    long exp = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds();
    string payload = B64Url($"{{\"sub\":\"{channelId}\",\"exp\":{exp}}}");
    using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(jwtKey));
    return $"{header}.{payload}.{B64UrlBytes(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{header}.{payload}")))}";
}

static bool VerifyHs256Jwt(string token, byte[] key, out JsonDocument? payload)
{
    payload = null;
    var parts = token.Split('.');
    if (parts.Length != 3) return false;
    static string Decode(string s)
    {
        string b64 = s.Replace('-', '+').Replace('_', '/');
        b64 = b64.PadRight(b64.Length + ((4 - b64.Length % 4) % 4), '=');
        return Encoding.UTF8.GetString(Convert.FromBase64String(b64));
    }
    using var hmac = new HMACSHA256(key);
    string expected = B64UrlBytes(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{parts[0]}.{parts[1]}")));
    if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(parts[2]))) return false;
    try
    {
        payload = JsonDocument.Parse(Decode(parts[1]));
        if (payload.RootElement.TryGetProperty("exp", out var expEl) &&
            expEl.GetInt64() < DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            payload.Dispose(); payload = null; return false;
        }
        return true;
    }
    catch { payload?.Dispose(); payload = null; return false; }
}

// Returns channel id from a valid mod Bearer token, else null.
string? ModTokenChannel(HttpRequest req)
{
    string auth = req.Headers.Authorization.ToString();
    if (!auth.StartsWith("Bearer ")) return null;
    if (!VerifyHs256Jwt(auth["Bearer ".Length..], Encoding.UTF8.GetBytes(jwtKey), out var payload) || payload == null) return null;
    using (payload)
    {
        return payload.RootElement.TryGetProperty("sub", out var sub) ? sub.GetString() : null;
    }
}

// Verifies the Twitch extension JWT. On failure returns an IResult error to return.
IResult? ExtClaims(HttpRequest req, out ExtUser user)
{
    user = default;
    if (string.IsNullOrEmpty(extSecretB64))
        return Results.Json(new { error = "COLONYCAST_TWITCH_EXT_SECRET not configured" }, statusCode: 503);
    string auth = req.Headers.Authorization.ToString();
    if (!auth.StartsWith("Bearer ")) return Results.Unauthorized();
    byte[] key;
    try { key = Convert.FromBase64String(extSecretB64); }
    catch { return Results.Json(new { error = "ext secret is not valid base64" }, statusCode: 500); }
    if (!VerifyHs256Jwt(auth["Bearer ".Length..], key, out var payload) || payload == null) return Results.Unauthorized();
    using (payload)
    {
        var root = payload.RootElement;
        string? Get(string n) => root.TryGetProperty(n, out var v) ? v.ToString() : null;
        user = new ExtUser(Get("channel_id") ?? "", Get("opaque_user_id") ?? Get("user_id") ?? "", Get("role") ?? "viewer");
    }
    return string.IsNullOrEmpty(user.ChannelId) ? Results.Unauthorized() : null;
}

bool IsPrivileged(ExtUser u) => u.Role is "broadcaster" or "moderator" or "editor";
bool IsDev(HttpRequest req) => req.Headers["X-Dev-Key"].ToString() == devKey;
string DevChannel(HttpRequest req) => req.Query["channel"].ToString() is var c && !string.IsNullOrEmpty(c) ? c : "dev";

// ---- Health / whoami --------------------------------------------------------

app.MapGet("/health", () => Results.Ok(new { ok = true, channels = store.ChannelCount }));

app.MapGet("/twitch/whoami", (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    return Results.Ok(new { channel_id = u.ChannelId, opaque_user_id = u.OpaqueId, role = u.Role });
});

// ---- Pairing (config page) --------------------------------------------------
// Broadcaster gets (or creates) the per-channel secret pasted into the mod settings.

app.MapGet("/twitch/pairing", (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (u.Role != "broadcaster") return Results.Forbid();
    string secret = store.GetOrCreatePairingSecret(u.ChannelId);
    return Results.Ok(new { channel_id = u.ChannelId, modSecret = secret, serverUrl = $"{req.Scheme}://{req.Host}/" });
});

// ---- Extension: catalogue + polls ------------------------------------------

app.MapGet("/twitch/commands", (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    return Results.Ok(new { commands = store.Channel(u.ChannelId).Catalogue() });
});

// ---- Extension: loyalty store ----------------------------------------------

app.MapGet("/twitch/balance", (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    var ch = store.Channel(u.ChannelId);
    return Results.Ok(new { balance = ch.AccrueAndBalance(u.OpaqueId), silverAwardPoints = ch.SilverAwardPoints });
});

app.MapGet("/twitch/store", (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    string q = (req.Query["q"].ToString() ?? "").Trim().ToLowerInvariant();
    int limit = int.TryParse(req.Query["limit"].ToString(), out var lim) ? Math.Clamp(lim, 1, 100) : 30;
    var ch = store.Channel(u.ChannelId);
    return Results.Ok(new
    {
        balance = ch.AccrueAndBalance(u.OpaqueId),
        items = ch.StoreItems(q, limit)
    });
});

app.MapPost("/twitch/store/buy", async (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    var body = await req.ReadFromJsonAsync<BuyRequest>();
    if (body == null || string.IsNullOrEmpty(body.actionHash))
        return Results.BadRequest(new { error = "actionHash required" });
    int amount = Math.Clamp(body.amount <= 0 ? 1 : body.amount, 1, 10);
    var ch = store.Channel(u.ChannelId);
    var result = ch.TryBuy(u.OpaqueId, body.actionHash, amount);
    if (!result.Ok)
    {
        int status = result.Error == "cooldown" ? 429 : 400;
        return Results.Json(new { error = result.Error, message = result.Message, retryAfterMs = result.RetryAfterMs }, statusCode: status);
    }
    return Results.Ok(new { balance = result.Balance, queued = result.Queued });
});

app.MapGet("/twitch/polls/current", (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    var ch = store.Channel(u.ChannelId);
    return Results.Ok(new { poll = ch.CurrentPoll(), lastResult = ch.LastResult });
});

app.MapPost("/twitch/polls", async (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (!IsPrivileged(u)) return Results.Forbid();
    var body = await req.ReadFromJsonAsync<CreatePollRequest>();
    if (body == null || string.IsNullOrWhiteSpace(body.question) || body.options == null || body.options.Count < 2)
        return Results.BadRequest(new { error = "question and at least 2 options required" });
    var poll = store.Channel(u.ChannelId).CreatePoll(body.question, body.options);
    return Results.Ok(new { poll = PollView.From(poll) });
});

app.MapPost("/twitch/polls/{id:guid}/vote", async (Guid id, HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    var body = await req.ReadFromJsonAsync<VoteRequest>();
    if (body == null) return Results.BadRequest(new { error = "optionIndex required" });
    var poll = store.Channel(u.ChannelId).FindPoll(id);
    if (poll == null || !poll.Open) return Results.NotFound(new { error = "no such open poll" });
    if (body.optionIndex < 0 || body.optionIndex >= poll.Options.Count) return Results.BadRequest(new { error = "optionIndex out of range" });
    poll.Vote(u.OpaqueId, body.optionIndex);
    return Results.Ok(new { poll = PollView.From(poll) });
});

app.MapPost("/twitch/polls/{id:guid}/close", (Guid id, HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (!IsPrivileged(u)) return Results.Forbid();
    var ch = store.Channel(u.ChannelId);
    var poll = ch.FindPoll(id);
    if (poll == null || !poll.Open) return Results.NotFound(new { error = "no such open poll" });
    var result = ch.ClosePoll(poll);
    return Results.Ok(new { result });
});

// ---- Mod contract -----------------------------------------------------------

app.MapPost("/auth/mod", async (HttpRequest req) =>
{
    var body = await req.ReadFromJsonAsync<AuthModRequest>();
    if (body == null || string.IsNullOrEmpty(body.secret)) return Results.Unauthorized();
    string? channel = store.ChannelByModSecret(body.secret, globalModSecret);
    if (channel == null) return Results.Unauthorized();
    return Results.Ok(new AuthModResponse { token = IssueModToken(channel) });
});

app.MapPost("/command/valid", async (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<ValidCommandChunk>();
    if (body?.validCommands != null) store.Channel(chId).Register(body.validCommands);
    return Results.Ok(new { success = true });
});

app.MapGet("/command/valid", (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    return Results.Ok(new { commands = store.Channel(chId).Options() });
});

app.MapPost("/command/options", async (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<CommandOptionListBody>();
    if (body?.commandOptions != null) store.Channel(chId).UpdateOptions(body.commandOptions);
    return Results.Ok(new { success = true });
});

app.MapGet("/command/list", (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    return Results.Ok(new { commands = store.Channel(chId).PeekQueue() });
});

app.MapDelete("/command/list", (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    int n = int.TryParse(req.Query["toDelete"].ToString(), out var v) ? v : 0;
    store.Channel(chId).AckQueue(n);
    return Results.Ok(new { success = true });
});

app.MapPost("/mod/world", async (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<PostWorldBody>();
    store.Channel(chId).WorldName = body?.world;
    return Results.Ok(new { success = true });
});

app.MapGet("/loyalty/config", (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    return Results.Ok(new ConfigBody { silverAwardPoints = store.Channel(chId).SilverAwardPoints });
});

app.MapPost("/loyalty/config", async (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<ConfigBody>();
    if (body != null) store.Channel(chId).SilverAwardPoints = body.silverAwardPoints;
    return Results.Ok(new { success = true });
});

// ---- Dev-only injection ------------------------------------------------------

app.MapPost("/dev/enqueue", async (HttpRequest req) =>
{
    if (!IsDev(req)) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<CommandDto>();
    if (body == null || string.IsNullOrEmpty(body.actionHash)) return Results.BadRequest(new { error = "actionHash required" });
    var ch = store.Channel(DevChannel(req));
    ch.Enqueue(body);
    return Results.Ok(new { queued = ch.QueueCount });
});

app.MapPost("/dev/grant", async (HttpRequest req) =>
{
    if (!IsDev(req)) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<GrantRequest>();
    if (body == null || string.IsNullOrEmpty(body.userId)) return Results.BadRequest(new { error = "userId required" });
    var ch = store.Channel(DevChannel(req));
    ch.Grant(body.userId, body.amount);
    return Results.Ok(new { balance = ch.AccrueAndBalance(body.userId) });
});

app.MapGet("/dev/state", (HttpRequest req) =>
{
    if (!IsDev(req)) return Results.Unauthorized();
    var ch = store.Channel(DevChannel(req));
    return Results.Ok(new
    {
        ch.WorldName,
        ch.SilverAwardPoints,
        queued = ch.PeekQueue(),
        validCount = ch.ValidCount,
        sampleValid = ch.SampleValid(5)
    });
});

app.Run();

// ---- DTOs --------------------------------------------------------------------

public readonly record struct ExtUser(string ChannelId, string OpaqueId, string Role);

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

public sealed class PollOptionRequest
{
    public string? label { get; set; }
    public string? actionHash { get; set; }
}

public sealed class CreatePollRequest
{
    public string? question { get; set; }
    public List<PollOptionRequest>? options { get; set; }
}

public sealed class VoteRequest { public int optionIndex { get; set; } }

public sealed class BuyRequest
{
    public string? actionHash { get; set; }
    public int amount { get; set; } = 1;
}

public sealed class GrantRequest
{
    public string? userId { get; set; }
    public long amount { get; set; }
}

// ---- Polls -------------------------------------------------------------------

public sealed class PollOption
{
    public string Label { get; set; } = "";
    public string ActionHash { get; set; } = "";
    public HashSet<string> Voters { get; } = new();
}

public sealed class Poll
{
    public Guid Id { get; } = Guid.NewGuid();
    public string Question { get; set; } = "";
    public List<PollOption> Options { get; } = new();
    public bool Open { get; set; } = true;

    public void Vote(string voterId, int optionIndex)
    {
        foreach (var o in Options) o.Voters.Remove(voterId);
        Options[optionIndex].Voters.Add(voterId);
    }
}

public sealed class PollView
{
    public Guid id { get; set; }
    public string? question { get; set; }
    public bool open { get; set; }
    public List<PollOptionView> options { get; set; } = new();

    public static PollView From(Poll p) => new()
    {
        id = p.Id,
        question = p.Question,
        open = p.Open,
        options = p.Options.Select(o => new PollOptionView { label = o.Label, votes = o.Voters.Count }).ToList()
    };
}

public sealed class PollOptionView
{
    public string? label { get; set; }
    public int votes { get; set; }
}

public sealed class PollResultView
{
    public Guid pollId { get; set; }
    public string? question { get; set; }
    public string? winnerLabel { get; set; }
    public string? winnerActionHash { get; set; }
    public int winnerVotes { get; set; }
    public int totalVotes { get; set; }
    public bool enqueued { get; set; }
}

public sealed class BuyResult
{
    public bool Ok { get; init; }
    public string? Error { get; init; }
    public string? Message { get; init; }
    public int RetryAfterMs { get; init; }
    public long Balance { get; init; }
    public bool Queued { get; init; }

    public static BuyResult Success(long balance) => new() { Ok = true, Balance = balance, Queued = true };
    public static BuyResult Fail(string error, string message) => new() { Ok = false, Error = error, Message = message };
    public static BuyResult Cooldown(int retryAfterMs) => new()
    {
        Ok = false,
        Error = "cooldown",
        Message = $"On cooldown, retry in {retryAfterMs} ms.",
        RetryAfterMs = retryAfterMs
    };
}

// ---- Store -------------------------------------------------------------------

public sealed class ServerStore
{
    private readonly object _lock = new();
    private readonly Dictionary<string, ChannelState> _channels = new();
    private readonly Dictionary<string, string> _pairingSecrets = new(); // modSecret -> channelId

    public int ChannelCount { get { lock (_lock) return _channels.Count; } }

    public ChannelState Channel(string channelId)
    {
        lock (_lock)
        {
            if (!_channels.TryGetValue(channelId, out var ch))
            {
                ch = new ChannelState(channelId);
                _channels[channelId] = ch;
            }
            return ch;
        }
    }

    public string GetOrCreatePairingSecret(string channelId)
    {
        lock (_lock)
        {
            foreach (var (secret, ch) in _pairingSecrets)
                if (ch == channelId) return secret;
            string created;
            do
            {
                created = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
                    .Replace("+", "").Replace("/", "").Replace("=", "");
            } while (_pairingSecrets.ContainsKey(created));
            _pairingSecrets[created] = channelId;
            return created;
        }
    }

    public string? ChannelByModSecret(string secret, string globalFallback)
    {
        if (secret == globalFallback) return "dev";
        lock (_lock) return _pairingSecrets.TryGetValue(secret, out var ch) ? ch : null;
    }
}

public sealed class ChannelState
{
    private readonly object _lock = new();
    private readonly Dictionary<string, ValidCommandDto> _valid = new();
    private readonly Dictionary<string, CommandOptionDto> _options = new();
    private readonly Queue<CommandDto> _queue = new();
    private readonly List<Poll> _polls = new();
    private readonly Dictionary<string, long> _balances = new();
    private readonly Dictionary<string, DateTime> _lastAccrualUtc = new();
    private readonly Dictionary<string, DateTime> _lastGlobalBuyUtc = new();
    private readonly Dictionary<string, DateTime> _lastLocalBuyUtc = new(); // key: userId|actionHash

    public ChannelState(string channelId) => ChannelId = channelId;
    public string ChannelId { get; }
    public string? WorldName { get; set; }
    public int SilverAwardPoints { get; set; } = 10;
    public PollResultView? LastResult { get; private set; }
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

    public List<object> Catalogue()
    {
        lock (_lock)
        {
            return _valid.Values
                .OrderBy(c => c.category).ThenBy(c => c.name)
                .Select(c => (object)new { actionHash = c.actionHash, name = c.name, category = c.category, description = c.description })
                .ToList();
        }
    }

    public List<CommandOptionDto> Options() { lock (_lock) return _options.Values.ToList(); }

    public void UpdateOptions(IEnumerable<CommandOptionDto> options)
    {
        lock (_lock)
        {
            foreach (var o in options)
                if (!string.IsNullOrEmpty(o.actionHash)) _options[o.actionHash!] = o;
        }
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

    public void Enqueue(CommandDto command) { lock (_lock) _queue.Enqueue(command); }
    public List<CommandDto> PeekQueue() { lock (_lock) return _queue.ToList(); }

    public void AckQueue(int count)
    {
        lock (_lock)
        {
            for (int i = 0; i < count && _queue.Count > 0; i++) _queue.Dequeue();
        }
    }

    // Loyalty silver: lazily award SilverAwardPoints per 2 minutes of elapsed
    // time since the viewer's last accrual, whenever they interact.
    public long AccrueAndBalance(string userId)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            if (!_lastAccrualUtc.TryGetValue(userId, out var last))
            {
                _lastAccrualUtc[userId] = now;
                return _balances.GetValueOrDefault(userId);
            }
            long wholePeriods = (long)((now - last).TotalMinutes / 2);
            if (wholePeriods > 0 && SilverAwardPoints > 0)
            {
                long award = wholePeriods * SilverAwardPoints;
                _balances[userId] = _balances.GetValueOrDefault(userId) + award;
                _lastAccrualUtc[userId] = last.AddMinutes(wholePeriods * 2);
            }
            return _balances.GetValueOrDefault(userId);
        }
    }

    public void Grant(string userId, long amount)
    {
        lock (_lock)
        {
            _balances[userId] = _balances.GetValueOrDefault(userId) + amount;
            _lastAccrualUtc.TryAdd(userId, DateTime.UtcNow);
        }
    }

    public List<object> StoreItems(string query, int limit)
    {
        lock (_lock)
        {
            IEnumerable<ValidCommandDto> items = _valid.Values;
            if (!string.IsNullOrEmpty(query))
            {
                items = items.Where(c =>
                    (c.name ?? "").Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    (c.category ?? "").Contains(query, StringComparison.OrdinalIgnoreCase));
            }
            return items
                .OrderBy(c => c.category).ThenBy(c => c.name)
                .Take(limit)
                .Select(c => (object)new
                {
                    actionHash = c.actionHash,
                    name = c.name,
                    category = c.category,
                    costSilverStore = _options.TryGetValue(c.actionHash ?? "", out var opt) ? opt.costSilverStore : c.costSilverStore
                })
                .ToList();
        }
    }

    public BuyResult TryBuy(string userId, string actionHash, int amount)
    {
        lock (_lock)
        {
            if (!_options.TryGetValue(actionHash, out var opt) || !_valid.ContainsKey(actionHash))
                return BuyResult.Fail("unknown_item", "Item is not in the catalogue registered by the mod.");

            long balance = AccrueAndBalance(userId);
            long cost = (long)opt.costSilverStore * amount;
            if (cost < 0 || balance < cost)
                return BuyResult.Fail("insufficient_silver", $"Need {cost} silver, balance is {balance}.");

            var now = DateTime.UtcNow;
            if (_lastGlobalBuyUtc.TryGetValue(actionHash, out var lastGlobal) && opt.globalCooldownMs > 0)
            {
                double left = opt.globalCooldownMs - (now - lastGlobal).TotalMilliseconds;
                if (left > 0) return BuyResult.Cooldown((int)Math.Ceiling(left));
            }
            string localKey = userId + "|" + actionHash;
            if (_lastLocalBuyUtc.TryGetValue(localKey, out var lastLocal) && opt.localCooldownMs > 0)
            {
                double left = opt.localCooldownMs - (now - lastLocal).TotalMilliseconds;
                if (left > 0) return BuyResult.Cooldown((int)Math.Ceiling(left));
            }

            long newBalance = balance - cost;
            _balances[userId] = newBalance;
            _lastGlobalBuyUtc[actionHash] = now;
            _lastLocalBuyUtc[localKey] = now;
            _queue.Enqueue(new CommandDto { actionHash = actionHash, amount = amount, boughtBy = userId });
            return BuyResult.Success(newBalance);
        }
    }

    public Poll CreatePoll(string question, List<PollOptionRequest> options)
    {
        var poll = new Poll { Question = question };
        foreach (var o in options)
        {
            poll.Options.Add(new PollOption
            {
                Label = string.IsNullOrWhiteSpace(o.label) ? (o.actionHash ?? "") : o.label,
                ActionHash = o.actionHash ?? ""
            });
        }
        lock (_lock)
        {
            foreach (var p in _polls) p.Open = false; // one open poll per channel
            _polls.Add(poll);
        }
        return poll;
    }

    public Poll? FindPoll(Guid id) { lock (_lock) return _polls.FirstOrDefault(p => p.Id == id); }
    public PollView? CurrentPoll()
    {
        lock (_lock)
        {
            var open = _polls.LastOrDefault(p => p.Open);
            return open == null ? null : PollView.From(open);
        }
    }

    public PollResultView ClosePoll(Poll poll)
    {
        PollOption? winner = null;
        int total = 0;
        lock (_lock)
        {
            poll.Open = false;
            total = poll.Options.Sum(o => o.Voters.Count);
            winner = poll.Options.OrderByDescending(o => o.Voters.Count).FirstOrDefault();
        }
        var result = new PollResultView
        {
            pollId = poll.Id,
            question = poll.Question,
            winnerLabel = winner?.Label,
            winnerActionHash = winner?.ActionHash,
            winnerVotes = winner?.Voters.Count ?? 0,
            totalVotes = total,
            enqueued = false
        };
        if (winner != null && !string.IsNullOrEmpty(winner.ActionHash))
        {
            Enqueue(new CommandDto { actionHash = winner.ActionHash, amount = 1, boughtBy = "Poll" });
            result.enqueued = true;
        }
        lock (_lock) LastResult = result;
        return result;
    }
}
