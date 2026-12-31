using Microsoft.Data.Sqlite;
using Microsoft.Extensions.FileProviders;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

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
//   COLONYCAST_TWITCH_USER_TOKEN broadcaster OAuth token (channel:read:redemptions) for EventSub Channel Points; falls back to app credentials
//   COLONYCAST_EXTENSION_ROOT    path to Extension/ served statically (default: walk up from cwd)

var builder = WebApplication.CreateSlimBuilder(args);
builder.Services.AddCors();
builder.WebHost.UseUrls(builder.Configuration["Urls"] ?? "http://localhost:8080");
builder.WebHost.UseKestrelHttpsConfiguration();
var app = builder.Build();

app.UseCors(policy => policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod());

// Dev test harness (Extension/test.html + stubbed Twitch helper) is only
// available when COLONYCAST_DEV_MODE=true. Never enable this in production.
bool devMode = Environment.GetEnvironmentVariable("COLONYCAST_DEV_MODE") == "true";
if (!devMode)
{
    app.Use(async (ctx, next) =>
    {
        if (ctx.Request.Path.Value == "/test.html") { ctx.Response.StatusCode = 404; return; }
        await next();
    });
}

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
        FileProvider = new PhysicalFileProvider(Path.GetFullPath(extensionRoot)),
        // Extension pages must never be served stale from browser/supervisor caches.
        OnPrepareResponse = ctx =>
        {
            ctx.Context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
            ctx.Context.Response.Headers.Pragma = "no-cache";
        }
    });
}

string globalModSecret = Environment.GetEnvironmentVariable("COLONYCAST_MOD_SECRET") ?? "dev-secret-change-me";
string jwtKey = Environment.GetEnvironmentVariable("COLONYCAST_JWT_KEY") ?? "dev-only-key-change-me";
string devKey = Environment.GetEnvironmentVariable("COLONYCAST_DEV_KEY") ?? "dev";
string? extSecretB64 = Environment.GetEnvironmentVariable("COLONYCAST_TWITCH_EXT_SECRET");

string dbPath = Environment.GetEnvironmentVariable("COLONYCAST_DB_PATH")
    ?? Path.Combine(Directory.GetCurrentDirectory(), "colonycast.db");
var store = new ServerStore(dbPath);
// Identity resolution prefers a dedicated dev-app credential pair
// (COLONYCAST_TWITCH_APP_CLIENT_ID / _SECRET): Twitch rejects the extension
// secret as an oauth2 client_secret ("invalid client secret", verified live),
// so the extension pair only remains as a fallback.
string? appClientId = Environment.GetEnvironmentVariable("COLONYCAST_TWITCH_APP_CLIENT_ID")
    ?? Environment.GetEnvironmentVariable("COLONYCAST_TWITCH_CLIENT_ID");
string? appClientSecret = Environment.GetEnvironmentVariable("COLONYCAST_TWITCH_APP_CLIENT_SECRET") ?? extSecretB64;
ServerStore.Identity = new TwitchIdentityResolver(appClientId, appClientSecret);

// Twitch PubSub publisher (optional; needs client id + extension secret).
// Owner id defaults to the target channel id, which is correct while the
// developer and broadcaster are the same account (dev/single-channel case).
var pubsub = new PubSubSender(
    Environment.GetEnvironmentVariable("COLONYCAST_TWITCH_CLIENT_ID"),
    Environment.GetEnvironmentVariable("COLONYCAST_TWITCH_OWNER_ID"),
    extSecretB64);

// Channel Points via EventSub websocket. Per-channel broadcaster OAuth tokens
// (scope channel:read:redemptions) are obtained via /channelpoints/connect and
// stored in the DB (channel_tokens) with auto-refresh; the legacy global
// COLONYCAST_TWITCH_USER_TOKEN env token still works as a dev fallback.
var channelPoints = new ChannelPointsEventSubClient(
    store,
    appClientId,
    appClientSecret,
    Environment.GetEnvironmentVariable("COLONYCAST_TWITCH_USER_TOKEN"),
    (cid, payload) => pubsub.Publish(cid, payload));
_ = Task.Run(() => channelPoints.RunAsync());

// ---- JWT helpers -----------------------------------------------------------

static string B64Url(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
static string B64UrlBytes(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

string IssueModToken(string channelId, string colonyId = "legacy")
{
    string header = B64Url("{\"alg\":\"HS256\",\"typ\":\"JWT\"}");
    long exp = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds();
    string payload = B64Url($"{{\"sub\":\"{channelId}\",\"colony\":\"{colonyId}\",\"exp\":{exp}}}");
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
// Any valid mod request counts as session heartbeat for that channel.
string? ModTokenChannel(HttpRequest req)
{
    string auth = req.Headers.Authorization.ToString();
    if (!auth.StartsWith("Bearer ")) return null;
    if (!VerifyHs256Jwt(auth["Bearer ".Length..], Encoding.UTF8.GetBytes(jwtKey), out var payload) || payload == null) return null;
    using (payload)
    {
        var chId = payload.RootElement.TryGetProperty("sub", out var sub) ? sub.GetString() : null;
        if (chId != null) store.Channel(chId).TouchModSession();
        return chId;
    }
}

string ModTokenColonyId(HttpRequest req)
{
    string auth = req.Headers.Authorization.ToString();
    if (!auth.StartsWith("Bearer ")) return "legacy";
    if (!VerifyHs256Jwt(auth["Bearer ".Length..], Encoding.UTF8.GetBytes(jwtKey), out var payload) || payload == null) return "legacy";
    using (payload)
    {
        return payload.RootElement.TryGetProperty("colony", out var c) && c.GetString() is { } s && !string.IsNullOrEmpty(s) ? s : "legacy";
    }
}

// Mutating viewer interactions require a live mod session (colony loaded & polling).
IResult? SessionGate(string channelId)
{
    return store.Channel(channelId).SessionActive
        ? null
        : Results.Json(new { error = "session_offline", message = "Colony is not loaded in the game right now." }, statusCode: 409);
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
        user = new ExtUser(Get("channel_id") ?? "", Get("opaque_user_id") ?? Get("user_id") ?? "", Get("role") ?? "viewer", Get("user_id") ?? "");
    }
    return string.IsNullOrEmpty(user.ChannelId) ? Results.Unauthorized() : null;
}

bool IsPrivileged(ExtUser u) => u.Role is "broadcaster" or "moderator" or "editor";
string IdentityKey(ExtUser u) => !string.IsNullOrEmpty(u.UserId) ? "u:" + u.UserId : "o:" + u.OpaqueId;

// Viewer-supplied display names (from Extension Helper viewer.login) are cosmetic only;
// validate shape so they are safe to echo into game notifications/bindings.
static string? SanitizeDisplayName(string? raw)
{
    if (string.IsNullOrWhiteSpace(raw)) return null;
    var t = raw.Trim();
    return Regex.IsMatch(t, "^[A-Za-z0-9_]{1,25}$") ? t : null;
}

IResult CreateRaffleForChannel(string channelId, CreateRaffleRequest body)
{
    if (string.IsNullOrEmpty(body.thingId)) return Results.BadRequest(new { error = "thingId required" });
    int duration = Math.Clamp(body.durationSeconds ?? 120, 0, 3600);
    var ch = store.Channel(channelId);
    var (raffle, error) = ch.CreateRaffle(body.thingId, duration);
    if (error != null)
    {
        int status = error == "unknown_colonist" ? 404 : error == "raffle_already_open" ? 409 : 400;
        return Results.Json(new { error }, statusCode: status);
    }
    pubsub.Publish(channelId, new { type = "raffle", raffle = RaffleView.From(raffle!) });
    return Results.Ok(new { raffle = RaffleView.From(raffle!) });
}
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
    if (u.Role != "broadcaster") return Results.Json(new { error = "forbidden" }, statusCode: 403);
    string secret = store.GetOrCreatePairingSecret(u.ChannelId);
    // Behind the Caddy TLS terminator req.Scheme is http; public hosts are https.
    string hostForUrl = req.Host.Value ?? "localhost";
    bool localHost = hostForUrl.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)
        || hostForUrl.StartsWith("127.", StringComparison.Ordinal);
    string schemeForUrl = localHost ? req.Scheme : "https";
    return Results.Ok(new { channel_id = u.ChannelId, modSecret = secret, serverUrl = $"{schemeForUrl}://{req.Host}/" });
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
    return Results.Ok(new { balance = ch.AccrueAndBalance(u.OpaqueId), silverAwardPoints = ch.SilverAwardPoints, sessionActive = ch.SessionActive, purchaseLimit = ch.PurchaseLimit, purchaseLimitMode = ch.PurchaseLimitMode, purchasesRemaining = ch.PurchaseRemaining(u.OpaqueId) });
});

app.MapGet("/twitch/store", (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    string q = (req.Query["q"].ToString() ?? "").Trim().ToLowerInvariant();
    int limit = int.TryParse(req.Query["limit"].ToString(), out var lim) ? Math.Clamp(lim, 1, 2000) : 30;
    var ch = store.Channel(u.ChannelId);
    return Results.Ok(new
    {
        balance = ch.AccrueAndBalance(u.OpaqueId),
        items = ch.StoreItems(q, limit),
        sessionActive = ch.SessionActive,
        purchaseLimit = ch.PurchaseLimit,
        purchaseLimitMode = ch.PurchaseLimitMode,
        purchasesRemaining = ch.PurchaseRemaining(u.OpaqueId)
    });
});

app.MapPost("/twitch/store/buy", async (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (SessionGate(u.ChannelId) is { } gate) return gate;
    var body = await req.ReadFromJsonAsync<BuyRequest>();
    if (body == null || string.IsNullOrEmpty(body.actionHash))
        return Results.BadRequest(new { error = "actionHash required" });
    int amount = Math.Clamp(body.amount <= 0 ? 1 : body.amount, 1, 999);
    var ch = store.Channel(u.ChannelId);
    string? buyerName = SanitizeDisplayName(body.displayName) ?? ch.LookupKnownDisplayName(u.OpaqueId, u.UserId);
    if (string.IsNullOrEmpty(buyerName) && !string.IsNullOrEmpty(u.UserId) && ServerStore.Identity != null)
        buyerName = await ServerStore.Identity.ResolveOrFetchAsync(u.UserId);
    var result = ch.TryBuy(u.OpaqueId, body.actionHash, amount, buyerName);
    if (!result.Ok)
    {
        int status = result.Error == "cooldown" ? 429 : 400;
        return Results.Json(new { error = result.Error, message = result.Message, retryAfterMs = result.RetryAfterMs }, statusCode: status);
    }
    pubsub.Publish(u.ChannelId, new { type = "store_purchase", actionHash = body.actionHash, amount });
    return Results.Ok(new { balance = result.Balance, queued = result.Queued, purchaseLimit = ch.PurchaseLimit, purchaseLimitMode = ch.PurchaseLimitMode, purchasesRemaining = ch.PurchaseRemaining(u.OpaqueId) });
});

// ---- Channel Points rewards (mapping admin) ---------------------------------
app.MapGet("/twitch/channel-points/rewards", (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    var ch = store.Channel(u.ChannelId);
    bool connected = store.GetChannelToken(u.ChannelId) != null;
    return Results.Ok(new { eventsubEnabled = channelPoints.Enabled, connected, rewards = ch.ListChannelPointRewards() });
});

app.MapPost("/twitch/channel-points/rewards", async (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (!IsPrivileged(u)) return Results.Json(new { error = "forbidden" }, statusCode: 403);
    var body = await req.ReadFromJsonAsync<ChannelPointRewardRequest>();
    if (body == null) return Results.BadRequest(new { error = "body required" });
    var (ok, error) = store.Channel(u.ChannelId).UpsertChannelPointReward(body.rewardId, body.title, body.actionHash, body.amount);
    if (!ok) return Results.BadRequest(new { error, message = error });
    return Results.Ok(new { rewards = store.Channel(u.ChannelId).ListChannelPointRewards() });
});

app.MapDelete("/twitch/channel-points/rewards", (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (!IsPrivileged(u)) return Results.Json(new { error = "forbidden" }, statusCode: 403);
    string rid = req.Query["rewardId"].ToString();
    string tit = req.Query["title"].ToString();
    bool deleted = store.Channel(u.ChannelId).DeleteChannelPointReward(rid, tit);
    return Results.Ok(new { deleted, rewards = store.Channel(u.ChannelId).ListChannelPointRewards() });
});

// ---- Channel Points OAuth (per-channel broadcaster token) ------------------
// Flow: Live Config (privileged) mints a signed link -> browser goes to Twitch
// consent -> /channelpoints/callback exchanges the code, validates token
// owner+scope, stores access/refresh in channel_tokens. Redirect URI must be
// registered in the Twitch app settings (or override COLONYCAST_OAUTH_REDIRECT_URI).
string ChannelPointsRedirectUri(HttpRequest req)
{
    string? ov = Environment.GetEnvironmentVariable("COLONYCAST_OAUTH_REDIRECT_URI");
    if (!string.IsNullOrWhiteSpace(ov)) return ov;
    string host = req.Host.Value ?? "localhost";
    bool local = host.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)
        || host.StartsWith("127.", StringComparison.Ordinal);
    return $"{(local ? req.Scheme : "https")}://{host}/channelpoints/callback";
}

string IssueOAuthState(string channelId)
{
    string header = B64Url("{\"alg\":\"HS256\",\"typ\":\"JWT\"}");
    long exp = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds();
    string payload = B64Url($"{{\"ch\":\"{channelId}\",\"nonce\":\"{Guid.NewGuid():N}\",\"exp\":{exp}}}");
    using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(jwtKey));
    return $"{header}.{payload}.{B64UrlBytes(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{header}.{payload}")))}";
}

bool VerifyOAuthState(string state, out string? channelId)
{
    channelId = null;
    if (!VerifyHs256Jwt(state, Encoding.UTF8.GetBytes(jwtKey), out var payload) || payload == null) return false;
    using (payload)
    {
        var root = payload.RootElement;
        if (!root.TryGetProperty("ch", out var ch)) return false;
        channelId = ch.GetString();
        return !string.IsNullOrEmpty(channelId);
    }
}

static IResult OAuthPage(string title, string message, int status = 200)
{
    string html = $"<html><head><title>{title}</title><style>body{{font-family:sans-serif;background:#18181b;color:#efeff1;display:flex;align-items:center;justify-content:center;min-height:100vh;margin:0}}div{{max-width:480px;text-align:center}}a{{color:#a970ff}}</style></head><body><div><h1>{title}</h1><p>{message}</p><p>You can close this tab.</p></div></body></html>";
    return Results.Content(html, "text/html", Encoding.UTF8, status);
}

app.MapGet("/twitch/channelpoints/connect-link", (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (!IsPrivileged(u)) return Results.Json(new { error = "forbidden" }, statusCode: 403);
    if (string.IsNullOrWhiteSpace(appClientId))
        return Results.Json(new { error = "oauth_not_configured", message = "COLONYCAST_TWITCH_APP_CLIENT_ID not set on server." }, statusCode: 503);
    string state = IssueOAuthState(u.ChannelId);
    return Results.Ok(new { url = $"/channelpoints/connect?state={Uri.EscapeDataString(state)}" });
});

app.MapGet("/channelpoints/connect", (HttpRequest req) =>
{
    string state = req.Query["state"].ToString();
    if (string.IsNullOrEmpty(state) || !VerifyOAuthState(state, out _))
        return OAuthPage("ColonyCast", "This connect link is invalid or expired. Open Channel Points settings in the ColonyCast Live Config and try again.", 400);
    if (string.IsNullOrWhiteSpace(appClientId))
        return OAuthPage("ColonyCast", "Channel Points OAuth is not configured on this server.", 503);
    string url = "https://id.twitch.tv/oauth2/authorize?response_type=code"
        + "&client_id=" + Uri.EscapeDataString(appClientId)
        + "&redirect_uri=" + Uri.EscapeDataString(ChannelPointsRedirectUri(req))
        + "&scope=channel%3Aread%3Aredemptions+channel%3Amanage%3Aredemptions"
        + "&state=" + Uri.EscapeDataString(state);
    return Results.Redirect(url);
});

app.MapGet("/channelpoints/callback", async (HttpRequest req) =>
{
    string? oauthError = req.Query["error"].ToString() is var e && !string.IsNullOrEmpty(e) ? e : null;
    if (oauthError != null) return OAuthPage("ColonyCast", $"Twitch authorization was cancelled ({oauthError}).", 400);
    string code = req.Query["code"].ToString();
    string state = req.Query["state"].ToString();
    if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state) || !VerifyOAuthState(state, out var channelId) || channelId == null)
        return OAuthPage("ColonyCast", "Invalid or expired authorization state. Try again from the Live Config.", 400);
    if (string.IsNullOrWhiteSpace(appClientId) || string.IsNullOrWhiteSpace(appClientSecret))
        return OAuthPage("ColonyCast", "Channel Points OAuth is not configured on this server.", 503);

    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    using var form = new FormUrlEncodedContent(new[]
    {
        new KeyValuePair<string, string>("client_id", appClientId),
        new KeyValuePair<string, string>("client_secret", appClientSecret),
        new KeyValuePair<string, string>("code", code),
        new KeyValuePair<string, string>("grant_type", "authorization_code"),
        new KeyValuePair<string, string>("redirect_uri", ChannelPointsRedirectUri(req))
    });
    using var resp = await http.PostAsync("https://id.twitch.tv/oauth2/token", form);
    string body = await resp.Content.ReadAsStringAsync();
    if (!resp.IsSuccessStatusCode)
    {
        Console.WriteLine($"[channelpoints] token exchange failed: {(int)resp.StatusCode} {body[..Math.Min(300, body.Length)]}");
        return OAuthPage("ColonyCast", "Twitch token exchange failed. Check the server redirect URI matches the one registered in your Twitch app settings.", 502);
    }
    using var doc = JsonDocument.Parse(body);
    var root = doc.RootElement;
    string access = root.GetProperty("access_token").GetString() ?? "";
    string refresh = root.TryGetProperty("refresh_token", out var rf) ? rf.GetString() ?? "" : "";
    string scope = root.TryGetProperty("scope", out var sc) ? string.Join(" ", sc.EnumerateArray().Select(x => x.GetString())) : "";
    int expiresIn = root.TryGetProperty("expires_in", out var ex) ? ex.GetInt32() : 3600;
    if (string.IsNullOrEmpty(access)) return OAuthPage("ColonyCast", "Twitch returned no access token.", 502);

    // Validate owner + scope before storing.
    using var vreq = new HttpRequestMessage(HttpMethod.Get, "https://id.twitch.tv/oauth2/validate");
    vreq.Headers.Add("Authorization", "OAuth " + access);
    using var vresp = await http.SendAsync(vreq);
    if (vresp.IsSuccessStatusCode)
    {
        using var vdoc = JsonDocument.Parse(await vresp.Content.ReadAsStringAsync());
        var vroot = vdoc.RootElement;
        string owner = vroot.TryGetProperty("user_id", out var uid) ? uid.GetString() ?? "" : "";
        var scopes = vroot.TryGetProperty("scopes", out var scs) ? scs.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : new List<string>();
        if (owner != channelId || !scopes.Contains("channel:read:redemptions"))
        {
            Console.WriteLine($"[channelpoints] token validation mismatch: owner={owner} expected={channelId} scopes={string.Join(",", scopes)}");
            return OAuthPage("ColonyCast", "The authorized Twitch account does not match this channel (log in as the broadcaster and try again).", 400);
        }
    }

    store.SaveChannelToken(channelId, access, refresh, scope, DateTime.UtcNow.AddSeconds(Math.Max(60, expiresIn)));
    Console.WriteLine($"[channelpoints] channel {channelId} connected via OAuth");
    return OAuthPage("ColonyCast Channel Points connected", "Redemptions will now be sent into the game. Map rewards to commands in the ColonyCast Live Config.");
});

app.MapPost("/twitch/channelpoints/disconnect", async (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (!IsPrivileged(u)) return Results.Json(new { error = "forbidden" }, statusCode: 403);
    var tok = store.GetChannelToken(u.ChannelId);
    bool deleted = store.DeleteChannelToken(u.ChannelId);
    if (tok != null && !string.IsNullOrWhiteSpace(appClientId))
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var form = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("client_id", appClientId),
                new KeyValuePair<string, string>("token", tok.AccessToken)
            });
            await http.PostAsync("https://id.twitch.tv/oauth2/revoke", form);
        }
        catch (Exception ex) { Console.WriteLine($"[channelpoints] revoke failed: {ex.Message}"); }
    }
    return Results.Ok(new { disconnected = deleted });
});

app.MapGet("/twitch/polls/current", (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    var ch = store.Channel(u.ChannelId);
    return Results.Ok(new { poll = ch.CurrentPoll(u.OpaqueId), lastResult = ch.LastResult, sessionActive = ch.SessionActive });
});

app.MapPost("/twitch/polls", async (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (!IsPrivileged(u)) return Results.Json(new { error = "forbidden" }, statusCode: 403);
    if (SessionGate(u.ChannelId) is { } gate) return gate;
    var body = await req.ReadFromJsonAsync<CreatePollRequest>();
    if (body == null || string.IsNullOrWhiteSpace(body.question) || body.options == null || body.options.Count < 2)
        return Results.BadRequest(new { error = "question and at least 2 options required" });
    int durationSeconds = Math.Clamp(body.durationSeconds ?? 60, 0, 3600);
    int minVotes = Math.Clamp(body.minVotes ?? 0, 0, 100000);
    string mode = body.mode is "silver" or "roulette" ? body.mode : "votes";
    string tieBehavior = body.tieBehavior is "random" or "all" ? body.tieBehavior : "none";
    var poll = store.Channel(u.ChannelId).CreatePoll(body.question, body.options, durationSeconds, minVotes, mode, tieBehavior);
    pubsub.Publish(u.ChannelId, new { type = "poll", poll = PollView.From(poll) });
    return Results.Ok(new { poll = PollView.From(poll, u.OpaqueId) });
});

app.MapPost("/twitch/polls/{id:guid}/vote", async (Guid id, HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (SessionGate(u.ChannelId) is { } gate) return gate;
    var body = await req.ReadFromJsonAsync<VoteRequest>();
    if (body == null) return Results.BadRequest(new { error = "optionIndex required" });
    var poll = store.Channel(u.ChannelId).FindPoll(id);
    if (poll == null || !poll.Open) return Results.NotFound(new { error = "no such open poll" });
    if (body.optionIndex < 0 || body.optionIndex >= poll.Options.Count) return Results.BadRequest(new { error = "optionIndex out of range" });
    if (poll.Mode is "silver" or "roulette")
    {
        int amount = body.amount <= 0 ? 1 : body.amount;
        var buy = store.Channel(u.ChannelId).PourSilver(u.OpaqueId, poll, body.optionIndex, amount);
        if (!buy.Ok)
            return Results.Json(new { error = buy.Error, message = buy.Message, balance = buy.Balance }, statusCode: 400);
        pubsub.Publish(u.ChannelId, new { type = "poll_vote", poll = PollView.From(poll) });
        return Results.Ok(new { poll = PollView.From(poll, u.OpaqueId), balance = buy.Balance });
    }
    poll.Vote(u.OpaqueId, body.optionIndex);
    store.Channel(u.ChannelId).PersistVote(poll, u.OpaqueId, body.optionIndex);
    pubsub.Publish(u.ChannelId, new { type = "poll_vote", poll = PollView.From(poll) });
    return Results.Ok(new { poll = PollView.From(poll, u.OpaqueId) });
});

app.MapPost("/twitch/polls/{id:guid}/close", (Guid id, HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (!IsPrivileged(u)) return Results.Json(new { error = "forbidden" }, statusCode: 403);
    var ch = store.Channel(u.ChannelId);
    var poll = ch.FindPoll(id);
    if (poll == null || !poll.Open) return Results.NotFound(new { error = "no such open poll" });
    var result = ch.ClosePoll(poll);
    pubsub.Publish(u.ChannelId, new { type = "poll_closed", result });
    return Results.Ok(new { result });
});

app.MapPost("/twitch/polls/{id:guid}/cancel", (Guid id, HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (!IsPrivileged(u)) return Results.Json(new { error = "forbidden" }, statusCode: 403);
    var ch = store.Channel(u.ChannelId);
    var poll = ch.FindPoll(id);
    if (poll == null || !poll.Open) return Results.NotFound(new { error = "no such open poll" });
    var result = ch.CancelPoll(poll);
    pubsub.Publish(u.ChannelId, new { type = "poll_closed", result });
    return Results.Ok(new { result });
});

// ---- Mod contract -----------------------------------------------------------

app.MapPost("/auth/mod", async (HttpRequest req) =>
{
    var body = await req.ReadFromJsonAsync<AuthModRequest>();
    if (body == null || string.IsNullOrEmpty(body.secret)) return Results.Unauthorized();
    string? channel = store.ChannelByModSecret(body.secret, globalModSecret);
    if (channel == null) return Results.Unauthorized();
    string colony = string.IsNullOrEmpty(body.colonyId) ? "legacy" : body.colonyId!;
    return Results.Ok(new AuthModResponse { token = IssueModToken(channel, colony) });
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
    return Results.Ok(new { commands = store.Channel(chId).PeekQueue(ModTokenColonyId(req)) });
});

app.MapDelete("/command/list", (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    int n = int.TryParse(req.Query["toDelete"].ToString(), out var v) ? v : 0;
    store.Channel(chId).AckQueue(n, ModTokenColonyId(req));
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
    var ch0 = store.Channel(chId);
    return Results.Ok(new ConfigBody { silverAwardPoints = ch0.SilverAwardPoints, purchaseLimit = ch0.PurchaseLimit, purchaseLimitMode = ch0.PurchaseLimitMode, purchaseBaseLimit = ch0.PurchaseBaseLimit, purchaseStreamStartMode = ch0.PurchaseStreamStartMode });
});

app.MapPost("/loyalty/config", async (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<ConfigBody>();
    if (body != null)
    {
        var ch1 = store.Channel(chId);
        ch1.SilverAwardPoints = body.silverAwardPoints;
        ch1.PurchaseLimit = body.purchaseLimit;
        ch1.PurchaseLimitMode = body.purchaseLimitMode ?? ch1.PurchaseLimitMode;
        if (body.purchaseBaseLimit >= 0) ch1.PurchaseBaseLimit = body.purchaseBaseLimit;
        if (!string.IsNullOrEmpty(body.purchaseStreamStartMode)) ch1.PurchaseStreamStartMode = body.purchaseStreamStartMode;
    }
    return Results.Ok(new { success = true });
});

app.MapPost("/mod/purchase-limit/reset", (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    store.Channel(chId).ResetStreamPurchases();
    return Results.Ok(new { success = true });
});

// ---- Channel Points Helix management (mod-authed) --------------------------

app.MapGet("/mod/channel-points/status", (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    var tok = store.GetChannelToken(chId);
    bool connected = tok != null;
    bool hasManage = tok != null && (tok.Scope ?? "").Contains("channel:manage:redemptions");
    return Results.Ok(new { connected, hasManageScope = hasManage, eventsubEnabled = channelPoints.Enabled });
});

app.MapPost("/mod/channel-points/reward", async (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<ModChannelPointRewardRequest>();
    if (body == null || string.IsNullOrEmpty(body.actionHash) || string.IsNullOrEmpty(body.title))
        return Results.BadRequest(new { error = "actionHash and title required" });

    var tok = store.GetChannelToken(chId);
    if (tok == null) return Results.Json(new { error = "not_connected", message = "Connect Channel Points first via Twitch OAuth." }, statusCode: 409);
    if (!(tok.Scope ?? "").Contains("channel:manage:redemptions"))
        return Results.Json(new { error = "missing_scope", message = "Reconnect Channel Points to grant channel:manage:redemptions." }, statusCode: 403);
    if (string.IsNullOrWhiteSpace(appClientId))
        return Results.Json(new { error = "oauth_not_configured" }, statusCode: 503);

    int cost = Math.Max(1, body.cost);
    using var http = new HttpClient();
    http.DefaultRequestHeaders.Add("Client-Id", appClientId);
    http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tok.AccessToken);

    var payload = new Dictionary<string, object?>
    {
        ["title"] = body.title.Length > 45 ? body.title[..45] : body.title,
        ["cost"] = cost,
        ["prompt"] = string.IsNullOrEmpty(body.prompt) ? null : (body.prompt.Length > 200 ? body.prompt[..200] : body.prompt),
        ["is_enabled"] = body.isEnabled,
        ["should_redemptions_skip_request_queue"] = true
    };

    HttpResponseMessage resp;
    string url = "https://api.twitch.tv/helix/channel_points/custom_rewards?broadcaster_id=" + Uri.EscapeDataString(chId);
    if (!string.IsNullOrEmpty(body.rewardId))
    {
        resp = await http.PatchAsJsonAsync(url + "&id=" + Uri.EscapeDataString(body.rewardId), payload);
    }
    else
    {
        resp = await http.PostAsJsonAsync(url, payload);
    }

    string raw = await resp.Content.ReadAsStringAsync();
    if (!resp.IsSuccessStatusCode)
        return Results.Json(new { error = "twitch_error", status = (int)resp.StatusCode, details = raw }, statusCode: 502);

    using var doc = System.Text.Json.JsonDocument.Parse(raw);
    string? rewardId = doc.RootElement.TryGetProperty("data", out var data) && data.GetArrayLength() > 0
        ? data[0].GetProperty("id").GetString()
        : body.rewardId;

    if (!string.IsNullOrEmpty(rewardId))
        store.Channel(chId).UpsertChannelPointReward(rewardId, body.title, body.actionHash, 1);

    return Results.Ok(new { rewardId, cost, isEnabled = body.isEnabled });
});

app.MapDelete("/mod/channel-points/reward", async (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    string rewardId = req.Query["rewardId"].ToString();
    string title = req.Query["title"].ToString();
    var tok = store.GetChannelToken(chId);
    if (tok != null && !string.IsNullOrEmpty(rewardId) && (tok.Scope ?? "").Contains("channel:manage:redemptions") && !string.IsNullOrWhiteSpace(appClientId))
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Add("Client-Id", appClientId);
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tok.AccessToken);
        string url = $"https://api.twitch.tv/helix/channel_points/custom_rewards?broadcaster_id={Uri.EscapeDataString(chId)}&id={Uri.EscapeDataString(rewardId)}";
        await http.DeleteAsync(url);
    }
    bool deleted = store.Channel(chId).DeleteChannelPointReward(string.IsNullOrEmpty(rewardId) ? null : rewardId, string.IsNullOrEmpty(title) ? null : title);
    return Results.Ok(new { deleted });
});

// ---- Colonists (mod roster sync + extension roster) -------------------------

app.MapPost("/colonists/sync", async (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<ColonistSyncRequest>();
    var ch = store.Channel(chId);
    string colonyId = string.IsNullOrEmpty(body?.colonyId) ? (ch.ActiveColonyId ?? "legacy") : body!.colonyId!;
    if (body?.adoptBalances == true) ch.AdoptBalances(colonyId, body.balances);
    int synced = body?.colonists != null ? ch.UpsertRoster(body.colonists, colonyId) : 0;
    // Return only this colony's synced rows, so other saves on the same channel
    // do not leak their (archived) pawns into this save's local registry.
    var rows = ch.ListColonists(colonyId);
    return Results.Ok(new { synced, colonists = rows, balances = ch.ListBalances(colonyId), sessionActive = true });
});

app.MapPost("/mod/refund", async (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<RefundRequest>();
    if (body == null || string.IsNullOrEmpty(body.buyerKey) || body.amount <= 0)
        return Results.BadRequest(new { error = "buyerKey and positive amount required" });
    string key = body.buyerKey!;
    string identity = key.StartsWith("o:") || key.StartsWith("u:") ? key.Substring(2) : key;
    if (string.IsNullOrEmpty(identity)) return Results.BadRequest(new { error = "invalid buyerKey" });
    int amount = Math.Min(body.amount, 10_000_000);
    var ch = store.Channel(chId);
    ch.Grant(identity, amount, ModTokenColonyId(req));
    if (body.itemCount > 0) ch.DecrementStreamPurchases(identity, Math.Min(body.itemCount, 1_000_000));
    return Results.Ok(new { balance = ch.AccrueAndBalance(identity, ModTokenColonyId(req)) });
});

app.MapGet("/colonists", (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    return Results.Ok(new { colonists = store.Channel(chId).ListColonists() });
});

// Lightweight balances-only read for the mod's pre-save refresh (sync would
// upsert/archive the roster, which must not happen just because the game saved).
app.MapGet("/colonists/balances", (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    string colonyId = req.Query.TryGetValue("colonyId", out var q) && !string.IsNullOrEmpty(q.ToString())
        ? q.ToString()
        : ModTokenColonyId(req);
    return Results.Ok(new { balances = store.Channel(chId).ListBalances(colonyId) });
});

app.MapPost("/colonists/bind", async (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<ColonistBindRequest>();
    if (body == null || string.IsNullOrEmpty(body.thingId)) return Results.BadRequest(new { error = "thingId required" });
    var row = store.Channel(chId).BindColonist(body.thingId, body.userId, body.opaqueId, body.displayName, body.source ?? "manual");
    return Results.Ok(new { colonist = row });
});

app.MapPost("/colonists/unbind", async (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<ColonistUnbindRequest>();
    if (body == null || string.IsNullOrEmpty(body.thingId)) return Results.BadRequest(new { error = "thingId required" });
    store.Channel(chId).UnbindColonist(body.thingId);
    return Results.Ok(new { success = true });
});

// Manual bind by typed Twitch login: resolve login -> user_id via Helix, then
// bind with the real id (a displayName-only binding would not count as bound).
app.MapPost("/colonists/bind-by-login", async (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<BindByLoginRequest>();
    if (body == null || string.IsNullOrEmpty(body.thingId)) return Results.BadRequest(new { error = "thingId required" });
    string login = SanitizeDisplayName(body.login?.Trim().TrimStart('@')) ?? "";
    if (string.IsNullOrEmpty(login)) return Results.BadRequest(new { error = "invalid_login" });
    var resolver = ServerStore.Identity;
    if (resolver == null || !resolver.Configured)
        return Results.Json(new { error = "identity_unavailable", message = "Server has no Twitch app credentials configured." }, statusCode: 503);
    var resolved = await resolver.ResolveByLoginAsync(login);
    if (!resolved.available)
        return Results.Json(new { error = "identity_unavailable", message = "Helix identity lookup unavailable (check app credentials)." }, statusCode: 503);
    if (string.IsNullOrEmpty(resolved.userId)) return Results.NotFound(new { error = "user_not_found" });
    var row = store.Channel(chId).BindColonist(body.thingId, resolved.userId, null, resolved.login, "manual");
    return Results.Ok(new { colonist = row });
});

app.MapPost("/colonists/archive", async (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<ColonistUnbindRequest>();
    if (body == null || string.IsNullOrEmpty(body.thingId)) return Results.BadRequest(new { error = "thingId required" });
    var row = store.Channel(chId).ArchiveColonist(body.thingId);
    if (row == null) return Results.NotFound(new { error = "unknown_colonist" });
    return Results.Ok(new { colonist = row });
});

app.MapGet("/colonists/viewers", (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    return Results.Ok(new { viewers = store.Channel(chId).ListViewers() });
});

// Viewer presence: extension pings when the viewer opens the ColonyCast menu.
app.MapPost("/twitch/presence", async (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    PresenceRequest? body = null;
    try { body = await req.ReadFromJsonAsync<PresenceRequest>(); } catch { /* body optional */ }
    store.Channel(u.ChannelId).RecordPresence(
        IdentityKey(u),
        string.IsNullOrEmpty(u.UserId) ? null : u.UserId,
        string.IsNullOrEmpty(u.OpaqueId) ? null : u.OpaqueId,
        SanitizeDisplayName(body?.displayName));
    return Results.Ok(new { ok = true });
});

app.MapGet("/twitch/colonists", (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    var ch = store.Channel(u.ChannelId);
    var all = ch.ListColonists();
    var mine = all.Where(r =>
        (!string.IsNullOrEmpty(u.UserId) && r.userId == u.UserId) ||
        (!string.IsNullOrEmpty(u.OpaqueId) && r.opaqueId == u.OpaqueId)).ToList();
    // Full-section hide: when the streamer hides Colonists, viewers get no
    // roster, no own-colonist block and no raffles (flag still named publicRoster).
    bool visible = ch.PublicRoster;
    return Results.Ok(new
    {
        mine = visible ? mine : new List<ColonistRow>(),
        all = visible ? all : new List<ColonistRow>(),
        publicRoster = visible,
        raffles = visible ? ch.ListRaffleViews(IdentityKey(u)) : new List<RaffleView>(),
        sessionActive = ch.SessionActive
    });
});

app.MapGet("/twitch/colonists/{thingId}/profile", (string thingId, HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    var ch = store.Channel(u.ChannelId);
    if (!ch.PublicRoster) return Results.Json(new { error = "roster_hidden" }, statusCode: 403);
    string? json = ch.GetProfileJson(thingId);
    if (string.IsNullOrEmpty(json)) return Results.NotFound(new { error = "no profile" });
    return Results.Content(json, "application/json");
});

app.MapPost("/twitch/colonists/settings", async (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (u.Role != "broadcaster") return Results.Json(new { error = "forbidden" }, statusCode: 403);
    var body = await req.ReadFromJsonAsync<ColonistSettingsRequest>();
    if (body == null) return Results.BadRequest(new { error = "publicRoster required" });
    store.Channel(u.ChannelId).PublicRoster = body.publicRoster;
    return Results.Ok(new { publicRoster = body.publicRoster });
});

// ---- Raffles (colonist giveaway) ----------------------------------------------

app.MapPost("/raffles", async (HttpRequest req) =>
{
    string? chId = ModTokenChannel(req); if (chId == null) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<CreateRaffleRequest>();
    if (body == null) return Results.BadRequest(new { error = "body required" });
    return CreateRaffleForChannel(chId, body);
});

app.MapPost("/twitch/raffles", async (HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (!IsPrivileged(u)) return Results.Json(new { error = "forbidden" }, statusCode: 403);
    var body = await req.ReadFromJsonAsync<CreateRaffleRequest>();
    if (body == null) return Results.BadRequest(new { error = "body required" });
    return CreateRaffleForChannel(u.ChannelId, body);
});

app.MapPost("/twitch/raffles/{id:guid}/enter", async (Guid id, HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (!store.Channel(u.ChannelId).PublicRoster) return Results.Json(new { error = "roster_hidden" }, statusCode: 403);
    if (SessionGate(u.ChannelId) is { } gate) return gate;
    RaffleEnterRequest? enterBody = null;
    try { enterBody = await req.ReadFromJsonAsync<RaffleEnterRequest>(); } catch { /* body optional */ }
    var ch = store.Channel(u.ChannelId);
    var raffle = ch.FindRaffle(id);
    if (raffle == null || raffle.Status != "open") return Results.NotFound(new { error = "no such open raffle" });
    string? displayName = SanitizeDisplayName(enterBody?.displayName);
    var entry = new RaffleEntry
    {
        UserKey = IdentityKey(u),
        UserId = string.IsNullOrEmpty(u.UserId) ? null : u.UserId,
        OpaqueId = u.OpaqueId,
        DisplayName = displayName ?? (!string.IsNullOrEmpty(u.UserId) ? u.UserId : u.OpaqueId)
    };
    ch.EnterRaffle(raffle, entry);
    pubsub.Publish(u.ChannelId, new { type = "raffle", raffle = RaffleView.From(raffle) });
    return Results.Ok(new { raffle = RaffleView.From(raffle, IdentityKey(u)) });
});

app.MapPost("/twitch/raffles/{id:guid}/leave", (Guid id, HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (!store.Channel(u.ChannelId).PublicRoster) return Results.Json(new { error = "roster_hidden" }, statusCode: 403);
    if (SessionGate(u.ChannelId) is { } gate) return gate;
    var ch = store.Channel(u.ChannelId);
    var raffle = ch.FindRaffle(id);
    if (raffle == null || raffle.Status != "open") return Results.NotFound(new { error = "no such open raffle" });
    ch.LeaveRaffle(raffle, IdentityKey(u));
    pubsub.Publish(u.ChannelId, new { type = "raffle", raffle = RaffleView.From(raffle) });
    return Results.Ok(new { raffle = RaffleView.From(raffle, IdentityKey(u)) });
});

app.MapPost("/twitch/raffles/{id:guid}/close", (Guid id, HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (!IsPrivileged(u)) return Results.Json(new { error = "forbidden" }, statusCode: 403);
    var ch = store.Channel(u.ChannelId);
    var raffle = ch.DrawRaffle(id);
    if (raffle == null) return Results.NotFound(new { error = "raffle not found" });
    pubsub.Publish(u.ChannelId, new { type = "raffle_closed", raffle = RaffleView.From(raffle) });
    return Results.Ok(new { raffle = RaffleView.From(raffle, IdentityKey(u)) });
});

app.MapPost("/twitch/raffles/{id:guid}/cancel", (Guid id, HttpRequest req) =>
{
    if (ExtClaims(req, out var u) is { } err) return err;
    if (!IsPrivileged(u)) return Results.Json(new { error = "forbidden" }, statusCode: 403);
    var ch = store.Channel(u.ChannelId);
    var raffle = ch.CancelRaffle(id);
    if (raffle == null) return Results.NotFound(new { error = "raffle not found" });
    pubsub.Publish(u.ChannelId, new { type = "raffle_closed", raffle = RaffleView.From(raffle) });
    return Results.Ok(new { raffle = RaffleView.From(raffle, IdentityKey(u)) });
});

// ---- Dev test harness (COLONYCAST_DEV_MODE=true only) -----------------------
// Mints extension JWTs signed with the real shared secret and serves the real
// extension pages with the Twitch helper replaced by a stub, so panel/overlay/
// config/live can be exercised in a plain browser with no Twitch involved.

if (devMode)
{
    app.MapGet("/dev/twitch-token", (HttpRequest req) =>
    {
        if (string.IsNullOrEmpty(extSecretB64))
            return Results.Json(new { error = "COLONYCAST_TWITCH_EXT_SECRET not configured" }, statusCode: 503);
        string channelId = req.Query["channelId"].ToString() is var c && !string.IsNullOrEmpty(c) ? c : "98028587";
        string opaqueId = req.Query["opaqueId"].ToString() is var o && !string.IsNullOrEmpty(o) ? o : "Udevuser";
        string role = req.Query["role"].ToString() is var r && !string.IsNullOrEmpty(r) ? r : "broadcaster";
        long exp = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds();
        string header = B64Url("{\"alg\":\"HS256\",\"typ\":\"JWT\"}");
        string payload = B64Url(JsonSerializer.Serialize(new
        {
            channel_id = channelId,
            opaque_user_id = opaqueId,
            user_id = opaqueId.TrimStart('U'),
            role,
            exp
        }));
        using var hmac = new HMACSHA256(Convert.FromBase64String(extSecretB64));
        string sig = B64UrlBytes(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{header}.{payload}")));
        return Results.Ok(new { token = $"{header}.{payload}.{sig}", channelId, opaqueId, role });
    });

    app.MapPost("/dev/harness-grant", async (HttpRequest req) =>
    {
        var body = await req.ReadFromJsonAsync<GrantRequest>();
        if (body == null || string.IsNullOrEmpty(body.userId)) return Results.BadRequest(new { error = "userId required" });
        string channelId = req.Query["channelId"].ToString() is var c && !string.IsNullOrEmpty(c) ? c : "98028587";
        var ch = store.Channel(channelId);
        ch.Grant(body.userId, body.amount);
        return Results.Ok(new { balance = ch.AccrueAndBalance(body.userId) });
    });

    string[] devPages = { "panel.html", "overlay.html", "config.html", "live.html" };
    foreach (var page in devPages)
    {
        app.MapGet("/dev/" + page, async (HttpRequest req) =>
        {
            if (extensionRoot == null) return Results.NotFound(new { error = "Extension folder not found" });
            string path = Path.Combine(extensionRoot, page);
            if (!File.Exists(path)) return Results.NotFound(new { error = "page not found" });
            string html = await File.ReadAllTextAsync(path);
            string token = req.Query["token"].ToString();
            string channelId = req.Query["channelId"].ToString();
            string stub = "<script>window.Twitch={ext:{"
                + "onAuthorized:function(cb){cb({token:" + JsonSerializer.Serialize(token)
                + ",channelId:" + JsonSerializer.Serialize(channelId)
                + ",userId:" + JsonSerializer.Serialize(channelId) + "});},"
                + "onContext:function(cb){cb({channelId:" + JsonSerializer.Serialize(channelId) + ",mode:'viewer'});},"
                + "listen:function(t,cb){window.__ccDevBroadcast=cb;}"
                + "}};</script>";
            html = html.Replace(
                "<script src=\"https://extension-files.twitch.tv/helper/v1/twitch-ext.min.js\"></script>",
                stub);
            // Pages live under /dev/ here; pin relative asset URLs to the server root.
            html = html.Replace("<head>", "<head>\n  <base href=\"/\">", StringComparison.OrdinalIgnoreCase);
            return Results.Content(html, "text/html");
        });
    }
}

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

// Simulates an EventSub channel-points redemption through the same handler
// path as the websocket client, for harness testing without Twitch.
app.MapPost("/dev/channel-points/redeem", async (HttpRequest req) =>
{
    if (!IsDev(req)) return Results.Unauthorized();
    var body = await req.ReadFromJsonAsync<ChannelPointRedeemRequest>();
    if (body == null) return Results.BadRequest(new { error = "body required" });
    string cid = string.IsNullOrWhiteSpace(body.channelId) ? DevChannel(req) : body.channelId!;
    var (ok, message, actionHash) = store.Channel(cid).TryRedeemChannelPoints(body.rewardId, body.title, body.userId, body.userLogin, body.displayName);
    if (ok) pubsub.Publish(cid, new { type = "channel_points_purchase", actionHash, title = body.title, rewardId = body.rewardId });
    return Results.Ok(new { ok, message, actionHash, queued = store.Channel(cid).PeekQueue().Count });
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

// Stream-session poller: every 60s ask Helix which known channels are live
// and record started_at per channel, so presence/viewer lists can be scoped
// to the current stream. Best-effort; failures keep the previous value.
_ = Task.Run(async () =>
{
    var resolver = ServerStore.Identity;
    if (resolver == null || !resolver.Configured)
    {
        Console.WriteLine("[streams] poller disabled (no Twitch app credentials configured).");
        return;
    }
    while (true)
    {
        try
        {
            var ids = store.KnownChannelIds();
            for (int i = 0; i < ids.Count; i += 100)
            {
                var batch = ids.Skip(i).Take(100).ToList();
                var live = await resolver.FetchStreamStartedAsync(batch).ConfigureAwait(false);
                foreach (var id in batch)
                {
                    string? started = live.TryGetValue(id, out var s) ? s : null;
                    var ch = store.Channel(id);
                    if (ch.StreamStartedAt != started) ch.StreamStartedAt = started;
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[streams] poll failed: {ex.Message}");
        }
        await Task.Delay(TimeSpan.FromSeconds(60)).ConfigureAwait(false);
    }
});

app.Run();

// ---- Twitch PubSub publisher -------------------------------------------------
// Sends extension broadcast messages via Helix POST /extensions/pubsub.
// Auth: JWT signed with the extension shared secret, role "external".
// Twitch allows 1 message/second/channel and 5 KB/message — votes are dropped
// when throttled (clients also poll as fallback), other events are coalesced
// into a one-slot pending queue flushed when the interval elapses.

public sealed class PubSubSender
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly object _lock = new();
    private readonly Dictionary<string, DateTime> _lastPublishUtc = new();
    private readonly Dictionary<string, string> _pending = new();
    private readonly string? _clientId;
    private readonly string? _ownerId;
    private readonly byte[]? _key;
    private bool _warnedDisabled;

    public PubSubSender(string? clientId, string? ownerId, string? extSecretB64)
    {
        _clientId = string.IsNullOrWhiteSpace(clientId) ? null : clientId;
        _ownerId = string.IsNullOrWhiteSpace(ownerId) ? null : ownerId;
        if (!string.IsNullOrEmpty(extSecretB64))
        {
            try { _key = Convert.FromBase64String(extSecretB64); }
            catch { _key = null; }
        }
    }

    public bool Enabled => _clientId != null && _key != null;

    public void Publish(string channelId, object payload)
    {
        if (!Enabled)
        {
            if (!_warnedDisabled)
            {
                _warnedDisabled = true;
                Console.WriteLine("[pubsub] disabled (COLONYCAST_TWITCH_CLIENT_ID / COLONYCAST_TWITCH_EXT_SECRET not configured); clients will use polling fallback.");
            }
            return;
        }
        string json = JsonSerializer.Serialize(payload);
        if (json.Length > 4800) return; // stay under the 5 KB message limit
        bool isVote = json.Contains("\"poll_vote\"");

        string? toSendNow = null;
        TimeSpan wait = TimeSpan.Zero;
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            if (!_lastPublishUtc.TryGetValue(channelId, out var last) || (now - last) >= TimeSpan.FromSeconds(1))
            {
                _lastPublishUtc[channelId] = now;
                toSendNow = json;
            }
            else if (!isVote)
            {
                _pending[channelId] = json; // latest non-vote event wins
                wait = TimeSpan.FromSeconds(1) - (now - last);
            }
            // vote events while throttled are dropped (polling fallback covers them)
        }

        if (toSendNow != null)
        {
            _ = SendAsync(channelId, toSendNow);
        }
        else if (wait > TimeSpan.Zero)
        {
            _ = FlushPendingLaterAsync(channelId, wait);
        }
    }

    private async Task FlushPendingLaterAsync(string channelId, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay).ConfigureAwait(false);
            string? pending;
            lock (_lock)
            {
                if (!_pending.TryGetValue(channelId, out pending)) return;
                _pending.Remove(channelId);
                _lastPublishUtc[channelId] = DateTime.UtcNow;
            }
            await SendAsync(channelId, pending).ConfigureAwait(false);
        }
        catch { /* pubsub is best-effort; polling fallback covers failures */ }
    }

    private async Task SendAsync(string channelId, string messageJson)
    {
        try
        {
            static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            static string B64B(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            long exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
            string owner = _ownerId ?? channelId;
            string header = B64("{\"alg\":\"HS256\",\"typ\":\"JWT\"}");
            string payload = B64($"{{\"exp\":{exp},\"user_id\":\"{owner}\",\"role\":\"external\"}}");
            using var hmac = new HMACSHA256(_key!);
            string sig = B64B(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{header}.{payload}")));
            string jwt = $"{header}.{payload}.{sig}";

            var body = new PubSubSendBody
            {
                broadcaster_id = channelId,
                target = new[] { channelId }, // required by current Helix ("Missing required parameter target" otherwise)
                is_global_broadcast = false,
                message = messageJson
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.twitch.tv/helix/extensions/pubsub");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", jwt);
            req.Headers.Add("Client-Id", _clientId);
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var resp = await Http.SendAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                string detail = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Console.WriteLine($"[pubsub] publish to {channelId} failed: {(int)resp.StatusCode} {detail[..Math.Min(200, detail.Length)]}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[pubsub] publish to {channelId} error: {ex.Message}");
        }
    }

    private sealed class PubSubSendBody
    {
        public string? broadcaster_id { get; set; }
        public string[]? target { get; set; }
        public bool is_global_broadcast { get; set; }
        public string? message { get; set; }
    }
}

// ---- Twitch identity resolver (user_id -> login via Helix) -------------------
// Bindings often arrive with only the numeric Twitch user id (raffle winners
// without Identity Link, historical rows). An app access token (client
// credentials: extension Client ID + Extension Secret) lets us call
// GET /helix/users?id=... and backfill the real login. Best-effort and cached;
// any failure leaves the numeric id untouched (previous behaviour).

public sealed class TwitchIdentityResolver
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly object _lock = new();
    private readonly string? _clientId;
    private readonly string? _clientSecret; // extension secret (raw env value, as shown in the console)
    private readonly Dictionary<string, string> _cache = new();
    private readonly Dictionary<string, DateTime> _missUntilUtc = new();
    private readonly HashSet<string> _inflight = new();
    private string? _appToken;
    private DateTime _appTokenExpUtc = DateTime.MinValue;

    public TwitchIdentityResolver(string? clientId, string? extSecretB64)
    {
        _clientId = string.IsNullOrWhiteSpace(clientId) ? null : clientId;
        _clientSecret = string.IsNullOrWhiteSpace(extSecretB64) ? null : extSecretB64;
    }

    public bool Configured => _clientId != null && _clientSecret != null;

    // Prefer Helix display_name (preserves capitalization, e.g. MrSlavaV) over
    // the canonical lowercase login; fall back to login when unsafe/absent.
    private static string? PickDisplayName(JsonElement u)
    {
        string? login = u.TryGetProperty("login", out var lg) ? lg.GetString() : null;
        string? disp = u.TryGetProperty("display_name", out var d) ? d.GetString() : null;
        if (!string.IsNullOrEmpty(disp) && disp.Length <= 25 && disp.All(c => char.IsLetterOrDigit(c) || c == '_'))
            return disp;
        return login;
    }

    // True when a binding only has the numeric id and still needs a login.
    public static bool NeedsResolve(string? userId, string? displayName)
    {
        if (string.IsNullOrEmpty(userId) || !userId.All(char.IsDigit)) return false;
        return string.IsNullOrEmpty(displayName) || displayName == userId || displayName.All(char.IsDigit);
    }

    public async Task<string?> ResolveOrFetchAsync(string userId)
    {
        if (!Configured || string.IsNullOrEmpty(userId)) return null;
        lock (_lock)
        {
            if (_cache.TryGetValue(userId, out var cached)) return cached;
            if (_missUntilUtc.TryGetValue(userId, out var until) && until > DateTime.UtcNow) return null;
        }
        try
        {
            string? login = await FetchLoginAsync(userId).ConfigureAwait(false);
            lock (_lock)
            {
                if (!string.IsNullOrEmpty(login)) _cache[userId] = login!;
                else _missUntilUtc[userId] = DateTime.UtcNow.AddMinutes(10);
            }
            return login;
        }
        catch { return null; }
    }

    public void ResolveAsync(string userId, Action<string, string> onResolved)
    {
        if (!Configured || string.IsNullOrEmpty(userId)) return;
        lock (_lock)
        {
            if (_cache.TryGetValue(userId, out var cached))
            {
                // fire outside? callback is cheap DB write under channel lock; still avoid holding resolver lock
                ThreadPool.QueueUserWorkItem(_ => onResolved(userId, cached));
                return;
            }
            if (_inflight.Contains(userId)) return;
            if (_missUntilUtc.TryGetValue(userId, out var until) && until > DateTime.UtcNow) return;
            _inflight.Add(userId);
        }
        _ = ResolveCoreAsync(userId, onResolved);
    }

    private async Task ResolveCoreAsync(string userId, Action<string, string> onResolved)
    {
        try
        {
            string? login = await FetchLoginAsync(userId).ConfigureAwait(false);
            lock (_lock)
            {
                _inflight.Remove(userId);
                if (!string.IsNullOrEmpty(login)) _cache[userId] = login!;
                else _missUntilUtc[userId] = DateTime.UtcNow.AddMinutes(10);
            }
            if (!string.IsNullOrEmpty(login))
            {
                try { onResolved(userId, login!); } catch (Exception ex) { Console.WriteLine($"[identity] apply failed for {userId}: {ex.Message}"); }
            }
        }
        catch (Exception ex)
        {
            lock (_lock) { _inflight.Remove(userId); _missUntilUtc[userId] = DateTime.UtcNow.AddMinutes(10); }
            Console.WriteLine($"[identity] resolve {userId} failed: {ex.Message}");
        }
    }

    private async Task<string?> GetAppTokenAsync()
    {
        lock (_lock)
        {
            if (_appToken != null && _appTokenExpUtc > DateTime.UtcNow.AddMinutes(1)) return _appToken;
        }
        using var form = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("client_id", _clientId!),
            new KeyValuePair<string, string>("client_secret", _clientSecret!),
            new KeyValuePair<string, string>("grant_type", "client_credentials")
        });
        using var resp = await Http.PostAsync("https://id.twitch.tv/oauth2/token", form).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            Console.WriteLine($"[identity] app token request failed: {(int)resp.StatusCode}");
            return null;
        }
        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (!root.TryGetProperty("access_token", out var tok)) return null;
        int expiresIn = root.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600;
        lock (_lock)
        {
            _appToken = tok.GetString();
            _appTokenExpUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, expiresIn));
        }
        return _appToken;
    }

    // Exact login -> (user_id, canonical login), for manual bind-by-username.
    // available=false means Helix could not be queried at all (no/invalid app
    // credentials) — callers should surface 503, not "user not found".
    public async Task<(bool available, string? userId, string? login)> ResolveByLoginAsync(string login)
    {
        if (!Configured || string.IsNullOrEmpty(login)) return (false, null, null);
        string? token = await GetAppTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(token)) return (false, null, null);
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.twitch.tv/helix/users?login=" + Uri.EscapeDataString(login.Trim().TrimStart('@').ToLowerInvariant()));
        req.Headers.Add("Client-Id", _clientId);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var resp = await Http.SendAsync(req).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return (false, null, null);
        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var u in data.EnumerateArray())
            {
                string? id = u.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                string? lg = PickDisplayName(u);
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(lg))
                {
                    lock (_lock) _cache[id!] = lg!;
                    return (true, id!, lg!);
                }
            }
        }
        return (true, null, null);
    }

    // Batch live check: channelId -> started_at (ISO) for channels currently
    // live; channels absent from the result are offline. Empty on any failure.
    public async Task<Dictionary<string, string>> FetchStreamStartedAsync(IReadOnlyList<string> channelIds)
    {
        var result = new Dictionary<string, string>();
        if (!Configured || channelIds.Count == 0) return result;
        string? token = await GetAppTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(token)) return result;
        var query = string.Join("&", channelIds.Select(id => "user_id=" + Uri.EscapeDataString(id)));
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.twitch.tv/helix/streams?" + query);
        req.Headers.Add("Client-Id", _clientId);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var resp = await Http.SendAsync(req).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return result;
        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in data.EnumerateArray())
            {
                string? uid = s.TryGetProperty("user_id", out var uEl) ? uEl.GetString() : null;
                string? started = s.TryGetProperty("started_at", out var sEl) ? sEl.GetString() : null;
                if (!string.IsNullOrEmpty(uid) && !string.IsNullOrEmpty(started)) result[uid!] = started!;
            }
        }
        return result;
    }

    private async Task<string?> FetchLoginAsync(string userId)
    {
        string? token = await GetAppTokenAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(token)) return null;
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.twitch.tv/helix/users?id=" + Uri.EscapeDataString(userId));
        req.Headers.Add("Client-Id", _clientId);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var resp = await Http.SendAsync(req).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            Console.WriteLine($"[identity] helix users lookup for {userId} failed: {(int)resp.StatusCode}");
            return null;
        }
        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var u in data.EnumerateArray())
            {
                string? name = PickDisplayName(u);
                if (!string.IsNullOrEmpty(name)) return name;
            }
        }
        return null;
    }
}

// ---- DTOs --------------------------------------------------------------------

public readonly record struct ExtUser(string ChannelId, string OpaqueId, string Role, string UserId = "");

public sealed class AuthModRequest { public string? secret { get; set; } public string? colonyId { get; set; } }
public sealed class AuthModResponse { public string? token { get; set; } }
public sealed class PostWorldBody { public string? world { get; set; } }
public sealed class ConfigBody { public int silverAwardPoints { get; set; } public int purchaseLimit { get; set; } public string? purchaseLimitMode { get; set; } public int purchaseBaseLimit { get; set; } = 5; public string? purchaseStreamStartMode { get; set; } }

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
    // Nullable: mod does not send these yet; null = keep existing/server-derived value.
    public bool? storeEnabled { get; set; }
    public bool? pollEnabled { get; set; }
}

public sealed class CommandOptionListBody { public List<CommandOptionDto>? commandOptions { get; set; } }

public sealed class CommandDto
{
    public string? actionHash { get; set; }
    public int amount { get; set; }
    public string? boughtBy { get; set; }
    public string? colonyId { get; set; } // server-internal queue scoping
    public string? buyerKey { get; set; } // stable buyer identity ("o:<opaque>" / "u:<id>") for refunds; null for poll wins
}

public sealed class ModChannelPointRewardRequest
{
    public string? rewardId { get; set; }
    public string? actionHash { get; set; }
    public string? title { get; set; }
    public string? prompt { get; set; }
    public int cost { get; set; } = 100;
    public bool isEnabled { get; set; } = true;
}

public sealed class ChannelPointRewardRequest
{
    public string? rewardId { get; set; }
    public string? title { get; set; }
    public string? actionHash { get; set; }
    public int amount { get; set; }
}

public sealed class ChannelPointRedeemRequest
{
    public string? channelId { get; set; }
    public string? rewardId { get; set; }
    public string? title { get; set; }
    public string? userId { get; set; }
    public string? userLogin { get; set; }
    public string? displayName { get; set; }
}

public sealed class RefundRequest
{
    public string? buyerKey { get; set; }
    public int amount { get; set; }
    public int itemCount { get; set; } // limit units to give back (0 = none)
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
    public int? durationSeconds { get; set; } // null = default 60; 0 = manual close only
    public int? minVotes { get; set; }         // null = 0 (no quorum); in silver mode: min total silver
    public string? mode { get; set; }          // "votes" (default) | "silver"
    public string? tieBehavior { get; set; }   // "none" (default) | "random" | "all"
}

public sealed class VoteRequest
{
    public int optionIndex { get; set; }
    public int amount { get; set; } = 1; // silver mode: amount to wager (ignored in votes mode)
    public string? displayName { get; set; }
}

public sealed class BuyRequest
{
    public string? actionHash { get; set; }
    public int amount { get; set; } = 1;
    public string? displayName { get; set; }
}

public sealed class RaffleEnterRequest
{
    public string? displayName { get; set; }
}

public sealed class GrantRequest
{
    public string? userId { get; set; }
    public long amount { get; set; }
}

public sealed class ColonistRosterEntry
{
    public string? thingId { get; set; }
    public string? name { get; set; }
    public string? status { get; set; } // alive | dead | gone
    public JsonElement? profile { get; set; } // opaque snapshot, stored as-is
}

public sealed class ColonistSyncRequest
{
    public List<ColonistRosterEntry>? colonists { get; set; }
    public string? colonyId { get; set; }
    public string? colonyName { get; set; }
    public bool adoptBalances { get; set; }
    public List<BalanceSnapshotEntry>? balances { get; set; }
}

public sealed class BalanceSnapshotEntry
{
    public string? userId { get; set; }
    public long balance { get; set; }
}

public sealed class ColonistBindRequest
{
    public string? thingId { get; set; }
    public string? userId { get; set; }
    public string? opaqueId { get; set; }
    public string? displayName { get; set; }
    public string? source { get; set; } // auto | manual
}

public sealed class ColonistUnbindRequest
{
    public string? thingId { get; set; }
}

public sealed class BindByLoginRequest
{
    public string? thingId { get; set; }
    public string? login { get; set; }
}

public sealed class PresenceRequest
{
    public string? displayName { get; set; }
}

public sealed class ViewerEntryDto
{
    public string? userId { get; set; }
    public string? opaqueId { get; set; }
    public string? displayName { get; set; }
    public string? lastOpenUtc { get; set; }
    public bool openedCurrentStream { get; set; }
}

public sealed class ColonistSettingsRequest
{
    public bool publicRoster { get; set; }
}

public sealed class CreateRaffleRequest
{
    public string? thingId { get; set; }
    public int? durationSeconds { get; set; } // null = 120; 0 = manual
}

public sealed class RaffleEntry
{
    public string UserKey { get; set; } = ""; // userId if present else opaqueId
    public string? UserId { get; set; }
    public string? OpaqueId { get; set; }
    public string? DisplayName { get; set; }
}

public sealed class Raffle
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ColonyId { get; set; } = "legacy";
    public string ThingId { get; set; } = "";
    public string? PawnName { get; set; }
    public string Status { get; set; } = "open"; // open | drawn | cancelled
    public DateTime? EndsAtUtc { get; set; }
    public string? WinnerUserId { get; set; }
    public string? WinnerOpaqueId { get; set; }
    public string? WinnerDisplayName { get; set; }
    public Dictionary<string, RaffleEntry> Entries { get; } = new();
}

public sealed class RaffleView
{
    public Guid id { get; set; }
    public string? thingId { get; set; }
    public string? pawnName { get; set; }
    public string? status { get; set; }
    public string? endsAt { get; set; }
    public int? timeLeftSeconds { get; set; }
    public int participants { get; set; }
    public bool joined { get; set; }
    public string? winnerDisplayName { get; set; }

    public static RaffleView From(Raffle r, string? userKey = null)
    {
        int? left = null;
        if (r.Status == "open" && r.EndsAtUtc != null)
            left = Math.Max(0, (int)Math.Ceiling((r.EndsAtUtc.Value - DateTime.UtcNow).TotalSeconds));
        return new RaffleView
        {
            id = r.Id,
            thingId = r.ThingId,
            pawnName = r.PawnName,
            status = r.Status,
            endsAt = r.EndsAtUtc?.ToString("o"),
            timeLeftSeconds = left,
            participants = r.Entries.Count,
            joined = userKey != null && r.Entries.ContainsKey(userKey),
            winnerDisplayName = r.WinnerDisplayName
        };
    }
}

public sealed class ColonistRow
{
    public string colonyId { get; set; } = "legacy";
    public string thingId { get; set; } = "";
    public string? name { get; set; }
    public string status { get; set; } = "alive"; // alive | dead | archived
    public string? userId { get; set; }
    public string? opaqueId { get; set; }
    public string? displayName { get; set; }
    public string? boundSource { get; set; }
    public string? updatedAt { get; set; }

    [JsonIgnore]
    public string? profileJson { get; set; }
}

// ---- Polls -------------------------------------------------------------------

public sealed class PollOption
{
    public string Label { get; set; } = "";
    public string ActionHash { get; set; } = "";
    public HashSet<string> Voters { get; } = new();
    public long Silver { get; set; } // total silver wagered in "silver" mode
    public Dictionary<string, long> Contributions { get; } = new(); // userId -> silver poured (silver/roulette)
}

public sealed class Poll
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ColonyId { get; set; } = "legacy";
    public string Question { get; set; } = "";
    public List<PollOption> Options { get; } = new();
    public bool Open { get; set; } = true;
    public bool Cancelled { get; set; }
    public bool Finished { get; set; }
    public DateTime? EndsAtUtc { get; set; }
    public int MinVotes { get; set; }
    public string Mode { get; set; } = "votes"; // "votes" | "silver"
    public string TieBehavior { get; set; } = "none"; // "none" | "random" | "all"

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
    public string? endsAt { get; set; }
    public int? timeLeftSeconds { get; set; }
    public int minVotes { get; set; }
    public int totalVotes { get; set; }
    public string mode { get; set; } = "votes";
    public string tieBehavior { get; set; } = "none";
    public List<PollOptionView> options { get; set; } = new();

    public static long ScoreOf(Poll p, PollOption o) => p.Mode is "silver" or "roulette" ? o.Silver : o.Voters.Count;

    public static PollView From(Poll p, string? userId = null)
    {
        int? left = null;
        if (p.Open && p.EndsAtUtc != null)
            left = Math.Max(0, (int)Math.Ceiling((p.EndsAtUtc.Value - DateTime.UtcNow).TotalSeconds));
        return new PollView
        {
            id = p.Id,
            question = p.Question,
            open = p.Open,
            endsAt = p.EndsAtUtc?.ToString("o"),
            timeLeftSeconds = left,
            minVotes = p.MinVotes,
            mode = p.Mode,
            tieBehavior = p.TieBehavior,
            totalVotes = (int)p.Options.Sum(o => ScoreOf(p, o)),
            options = p.Options.Select(o => new PollOptionView
            {
                label = o.Label,
                votes = o.Voters.Count,
                silver = o.Silver,
                mySilver = userId != null && o.Contributions.TryGetValue(userId, out var mine) ? mine : 0,
                myVote = userId != null && o.Voters.Contains(userId)
            }).ToList()
        };
    }
}

public sealed class PollOptionView
{
    public string? label { get; set; }
    public int votes { get; set; }
    public long silver { get; set; }
    public long mySilver { get; set; }
    public bool myVote { get; set; }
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
    public bool tie { get; set; }
    public bool quorumMet { get; set; } = true;
    public bool cancelled { get; set; }
    public int enqueuedCount { get; set; }
    public long refunded { get; set; }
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
    // Set at startup: resolves numeric Twitch user ids to logins via Helix so
    // colonist bindings can show (and rename pawns to) real viewer names even
    // when the extension could not supply viewer.login (no Identity Link).
    public static TwitchIdentityResolver? Identity;

    private readonly object _lock = new();
    private readonly Dictionary<string, ChannelState> _channels = new();
    private readonly Dictionary<string, string> _pairingSecrets = new(); // modSecret -> channelId
    private readonly string _dbPath;

    public ServerStore(string dbPath)
    {
        _dbPath = dbPath;
        EnsureSchema();
        // Rebuild the pairing-secret index from disk so mod secrets survive restarts.
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT channel_id, pairing_secret FROM channels WHERE pairing_secret IS NOT NULL";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            _pairingSecrets[reader.GetString(1)] = reader.GetString(0);
        }
    }

    public int ChannelCount { get { lock (_lock) return _channels.Count; } }

    // All channel ids known to the store (in-memory union DB rows), for the
    // stream-session poller.
    public List<string> KnownChannelIds()
    {
        var ids = new HashSet<string>();
        lock (_lock) ids.UnionWith(_channels.Keys);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT channel_id FROM channels";
        using var r = cmd.ExecuteReader();
        while (r.Read()) ids.Add(r.GetString(0));
        return ids.ToList();
    }

    // ---- Per-channel broadcaster OAuth tokens (Channel Points) ---------------
    public sealed record ChannelToken(string AccessToken, string RefreshToken, string Scope, DateTime ExpiresAtUtc);

    public void SaveChannelToken(string channelId, string accessToken, string refreshToken, string scope, DateTime expiresAtUtc)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO channel_tokens (channel_id, access_token, refresh_token, scope, expires_at_utc, updated_at_utc)
            VALUES ($cid, $at, $rt, $scope, $exp, $now)
            ON CONFLICT(channel_id) DO UPDATE SET access_token=$at, refresh_token=$rt, scope=$scope, expires_at_utc=$exp, updated_at_utc=$now
            """;
        cmd.Parameters.AddWithValue("$cid", channelId);
        cmd.Parameters.AddWithValue("$at", accessToken);
        cmd.Parameters.AddWithValue("$rt", refreshToken);
        cmd.Parameters.AddWithValue("$scope", scope);
        cmd.Parameters.AddWithValue("$exp", expiresAtUtc.ToString("o"));
        cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("o"));
        cmd.ExecuteNonQuery();
    }

    public ChannelToken? GetChannelToken(string channelId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT access_token, refresh_token, scope, expires_at_utc FROM channel_tokens WHERE channel_id = $cid";
        cmd.Parameters.AddWithValue("$cid", channelId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        DateTime.TryParse(r.GetString(3), out var exp);
        return new ChannelToken(r.GetString(0), r.GetString(1), r.GetString(2), exp);
    }

    public bool DeleteChannelToken(string channelId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM channel_tokens WHERE channel_id = $cid";
        cmd.Parameters.AddWithValue("$cid", channelId);
        return cmd.ExecuteNonQuery() > 0;
    }

    public SqliteConnection Open()
    {
        var conn = new SqliteConnection($"Data Source={_dbPath}");
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void EnsureSchema()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS channels (
                channel_id TEXT PRIMARY KEY,
                pairing_secret TEXT,
                silver_award_points INTEGER NOT NULL DEFAULT 10,
                world_name TEXT,
                public_roster INTEGER NOT NULL DEFAULT 1
            );
            CREATE TABLE IF NOT EXISTS valid_commands (
                channel_id TEXT NOT NULL, action_hash TEXT NOT NULL,
                name TEXT, description TEXT, category TEXT, prefix TEXT,
                should_show_amount INTEGER NOT NULL DEFAULT 0,
                local_cooldown_ms INTEGER NOT NULL DEFAULT 0,
                global_cooldown_ms INTEGER NOT NULL DEFAULT 0,
                cost_silver_store INTEGER NOT NULL DEFAULT 0,
                bit_store_sku TEXT,
                PRIMARY KEY (channel_id, action_hash)
            );
            CREATE TABLE IF NOT EXISTS command_options (
                channel_id TEXT NOT NULL, action_hash TEXT NOT NULL,
                local_cooldown_ms INTEGER NOT NULL DEFAULT 0,
                global_cooldown_ms INTEGER NOT NULL DEFAULT 0,
                cost_silver_store INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (channel_id, action_hash)
            );
            CREATE TABLE IF NOT EXISTS balances (
                channel_id TEXT NOT NULL, colony_id TEXT NOT NULL DEFAULT 'legacy', user_id TEXT NOT NULL,
                balance INTEGER NOT NULL DEFAULT 0,
                last_accrual_utc TEXT,
                PRIMARY KEY (channel_id, colony_id, user_id)
            );
            CREATE TABLE IF NOT EXISTS command_queue (
                seq INTEGER PRIMARY KEY AUTOINCREMENT,
                channel_id TEXT NOT NULL, action_hash TEXT NOT NULL,
                amount INTEGER NOT NULL, bought_by TEXT
            );
            CREATE TABLE IF NOT EXISTS polls (
                id TEXT PRIMARY KEY, channel_id TEXT NOT NULL,
                question TEXT, open INTEGER NOT NULL DEFAULT 1
            );
            CREATE TABLE IF NOT EXISTS poll_options (
                poll_id TEXT NOT NULL, idx INTEGER NOT NULL,
                label TEXT, action_hash TEXT,
                PRIMARY KEY (poll_id, idx)
            );
            CREATE TABLE IF NOT EXISTS poll_votes (
                poll_id TEXT NOT NULL, option_idx INTEGER NOT NULL, user_id TEXT NOT NULL,
                PRIMARY KEY (poll_id, user_id)
            );
            CREATE TABLE IF NOT EXISTS poll_silver (
                poll_id TEXT NOT NULL, option_idx INTEGER NOT NULL, user_id TEXT NOT NULL,
                amount INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (poll_id, option_idx, user_id)
            );
            CREATE TABLE IF NOT EXISTS raffles (
                id TEXT PRIMARY KEY, channel_id TEXT NOT NULL, thing_id TEXT NOT NULL,
                pawn_name TEXT, status TEXT NOT NULL DEFAULT 'open',
                ends_at TEXT, winner_user_id TEXT, winner_opaque_id TEXT, winner_display_name TEXT,
                created_at TEXT
            );
            CREATE TABLE IF NOT EXISTS raffle_entries (
                raffle_id TEXT NOT NULL, user_key TEXT NOT NULL,
                user_id TEXT, opaque_id TEXT, display_name TEXT, entered_at TEXT,
                PRIMARY KEY (raffle_id, user_key)
            );
            CREATE TABLE IF NOT EXISTS colonists (
                channel_id TEXT NOT NULL, colony_id TEXT NOT NULL DEFAULT 'legacy', thing_id TEXT NOT NULL,
                name TEXT, status TEXT NOT NULL DEFAULT 'alive',
                user_id TEXT, opaque_id TEXT, display_name TEXT, bound_source TEXT,
                updated_at TEXT,
                PRIMARY KEY (channel_id, colony_id, thing_id)
            );
            CREATE TABLE IF NOT EXISTS stream_purchases (
                channel_id TEXT NOT NULL, identity TEXT NOT NULL, stream_started_at TEXT NOT NULL,
                count INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (channel_id, identity, stream_started_at)
            );
            CREATE TABLE IF NOT EXISTS viewer_presence (
                channel_id TEXT NOT NULL, identity_key TEXT NOT NULL,
                user_id TEXT, opaque_id TEXT, display_name TEXT,
                last_open_utc TEXT, stream_started_at TEXT,
                PRIMARY KEY (channel_id, identity_key)
            );
            CREATE TABLE IF NOT EXISTS last_results (
                channel_id TEXT PRIMARY KEY, poll_id TEXT, question TEXT,
                winner_label TEXT, winner_action_hash TEXT,
                winner_votes INTEGER NOT NULL DEFAULT 0,
                total_votes INTEGER NOT NULL DEFAULT 0,
                enqueued INTEGER NOT NULL DEFAULT 0,
                tie INTEGER NOT NULL DEFAULT 0,
                quorum_met INTEGER NOT NULL DEFAULT 1,
                cancelled INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS channel_points_rewards (
                channel_id TEXT NOT NULL, reward_id TEXT NOT NULL DEFAULT '', title TEXT NOT NULL DEFAULT '',
                action_hash TEXT NOT NULL, amount INTEGER NOT NULL DEFAULT 1,
                PRIMARY KEY (channel_id, reward_id, title)
            );
            CREATE TABLE IF NOT EXISTS channel_tokens (
                channel_id TEXT PRIMARY KEY,
                access_token TEXT NOT NULL, refresh_token TEXT NOT NULL DEFAULT '',
                scope TEXT NOT NULL DEFAULT '', expires_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();

        // Migrations for pre-existing databases (idempotent, column-add only).
        void AddColumnIfMissing(string table, string column, string decl)
        {
            using var check = conn.CreateCommand();
            check.CommandText = $"PRAGMA table_info({table})";
            using var reader = check.ExecuteReader();
            bool exists = false;
            while (reader.Read()) if (reader.GetString(1) == column) exists = true;
            reader.Close();
            if (exists) return;
            using var alter = conn.CreateCommand();
            alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {decl}";
            alter.ExecuteNonQuery();
        }

        bool optionsHadFlags = true;
        {
            using var check = conn.CreateCommand();
            check.CommandText = "PRAGMA table_info(command_options)";
            using var reader = check.ExecuteReader();
            optionsHadFlags = false;
            while (reader.Read()) if (reader.GetString(1) == "store_enabled") optionsHadFlags = true;
        }
        AddColumnIfMissing("command_options", "store_enabled", "INTEGER NOT NULL DEFAULT 1");
        AddColumnIfMissing("command_options", "poll_enabled", "INTEGER NOT NULL DEFAULT 1");
        if (!optionsHadFlags)
        {
            // First migration: poll-only categories start hidden from the store.
            using var backfill = conn.CreateCommand();
            backfill.CommandText = """
                UPDATE command_options SET store_enabled = 0
                WHERE action_hash IN (
                    SELECT action_hash FROM valid_commands
                    WHERE category IN ('Event','Weather','Game Condition','Mental Break','Health effect','Orbital')
                )
                """;
            backfill.ExecuteNonQuery();
        }
        // One-time hygiene: pre-colony-scoping syncs left unbound archived ghosts
        // from other saves in the legacy colony. Bound memorials are kept.
        using (var cleanup = conn.CreateCommand())
        {
            cleanup.CommandText = "DELETE FROM colonists WHERE colony_id = 'legacy' AND status = 'archived' AND user_id IS NULL AND opaque_id IS NULL";
            cleanup.ExecuteNonQuery();
        }
        AddColumnIfMissing("balances", "colony_id", "TEXT NOT NULL DEFAULT 'legacy'");
        {
            // Rebuild balances PK to include colony_id (SQLite cannot alter PK).
            using var check = conn.CreateCommand();
            check.CommandText = "SELECT sql FROM sqlite_master WHERE type='table' AND name='balances'";
            string? sql = check.ExecuteScalar() as string;
            if (sql != null && !sql.Contains("PRIMARY KEY (channel_id, colony_id, user_id)"))
            {
                using var mig = conn.CreateCommand();
                mig.CommandText = """
                    CREATE TABLE balances_new (
                        channel_id TEXT NOT NULL, colony_id TEXT NOT NULL DEFAULT 'legacy', user_id TEXT NOT NULL,
                        balance INTEGER NOT NULL DEFAULT 0, last_accrual_utc TEXT,
                        PRIMARY KEY (channel_id, colony_id, user_id)
                    );
                    INSERT INTO balances_new (channel_id, colony_id, user_id, balance, last_accrual_utc)
                    SELECT channel_id, 'legacy', user_id, balance, last_accrual_utc FROM balances;
                    DROP TABLE balances;
                    ALTER TABLE balances_new RENAME TO balances;
                    """;
                mig.ExecuteNonQuery();
            }
        }
        AddColumnIfMissing("polls", "colony_id", "TEXT NOT NULL DEFAULT 'legacy'");
        AddColumnIfMissing("command_queue", "colony_id", "TEXT NOT NULL DEFAULT 'legacy'");
        AddColumnIfMissing("command_queue", "buyer_key", "TEXT");
        AddColumnIfMissing("raffles", "colony_id", "TEXT NOT NULL DEFAULT 'legacy'");
        AddColumnIfMissing("polls", "mode", "TEXT NOT NULL DEFAULT 'votes'");
        AddColumnIfMissing("polls", "tie_behavior", "TEXT NOT NULL DEFAULT 'none'");
        AddColumnIfMissing("last_results", "enqueued_count", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing("last_results", "refunded", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing("channels", "public_roster", "INTEGER NOT NULL DEFAULT 1");
        AddColumnIfMissing("channels", "active_colony_id", "TEXT");
        AddColumnIfMissing("channels", "stream_started_at", "TEXT");
        AddColumnIfMissing("channels", "purchase_limit", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing("channels", "purchase_limit_mode", "TEXT NOT NULL DEFAULT 'items'");
        AddColumnIfMissing("channels", "purchase_base_limit", "INTEGER NOT NULL DEFAULT 5");
        AddColumnIfMissing("channels", "purchase_stream_start_mode", "TEXT NOT NULL DEFAULT 'reset'");
        AddColumnIfMissing("colonists", "profile_json", "TEXT");

        // Colonists: migrate pre-colony-scoped table (PK without colony_id) in place.
        {
            using var check = conn.CreateCommand();
            check.CommandText = "PRAGMA table_info(colonists)";
            using var reader = check.ExecuteReader();
            bool hasColony = false;
            while (reader.Read()) if (reader.GetString(1) == "colony_id") hasColony = true;
            reader.Close();
            if (!hasColony)
            {
                using var mig = conn.CreateCommand();
                mig.CommandText = """
                    CREATE TABLE colonists_new (
                        channel_id TEXT NOT NULL, colony_id TEXT NOT NULL DEFAULT 'legacy', thing_id TEXT NOT NULL,
                        name TEXT, status TEXT NOT NULL DEFAULT 'alive',
                        user_id TEXT, opaque_id TEXT, display_name TEXT, bound_source TEXT,
                        updated_at TEXT,
                        PRIMARY KEY (channel_id, colony_id, thing_id)
                    );
                    INSERT INTO colonists_new (channel_id, colony_id, thing_id, name, status, user_id, opaque_id, display_name, bound_source, updated_at)
                    SELECT channel_id, 'legacy', thing_id, name, status, user_id, opaque_id, display_name, bound_source, updated_at FROM colonists;
                    DROP TABLE colonists;
                    ALTER TABLE colonists_new RENAME TO colonists;
                    """;
                mig.ExecuteNonQuery();
            }
        }
        AddColumnIfMissing("polls", "ends_at", "TEXT");
        AddColumnIfMissing("polls", "min_votes", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing("polls", "cancelled", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing("last_results", "tie", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing("last_results", "quorum_met", "INTEGER NOT NULL DEFAULT 1");
        AddColumnIfMissing("last_results", "cancelled", "INTEGER NOT NULL DEFAULT 0");
    }

    public ChannelState Channel(string channelId)
    {
        lock (_lock)
        {
            if (!_channels.TryGetValue(channelId, out var ch))
            {
                ch = ChannelState.Load(_dbPath, channelId);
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
            var chState = Channel(channelId);
            chState.PairingSecret = created;
            chState.PersistChannelRow();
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
    private readonly Dictionary<string, ColonistRow> _colonists = new();
    private readonly Dictionary<Guid, Raffle> _raffles = new();
    private readonly Dictionary<string, long> _balances = new(); // key: colonyId|userId
    private DateTime _lastModSeenUtc = DateTime.MinValue;

    public void TouchModSession() { _lastModSeenUtc = DateTime.UtcNow; }
    public bool SessionActive => _lastModSeenUtc != DateTime.MinValue && (DateTime.UtcNow - _lastModSeenUtc) < TimeSpan.FromSeconds(90);
    private string ColonyKey(string colonyId, string userId) => colonyId + "|" + userId;
    private string ResolveColony(string? colonyId) => !string.IsNullOrEmpty(colonyId) ? colonyId! : (_activeColonyId ?? "legacy");
    private readonly Dictionary<string, DateTime> _lastAccrualUtc = new();
    private readonly Dictionary<string, DateTime> _lastGlobalBuyUtc = new();
    private readonly Dictionary<string, DateTime> _lastLocalBuyUtc = new(); // key: userId|actionHash

    private readonly string _dbPath;
    private string? _worldName;
    private int _silverAwardPoints = 50; // default for new channels (existing rows keep their stored value)

    private int _purchaseLimit; // units per viewer per stream; 0 = unlimited
    public int PurchaseLimit
    {
        get => _purchaseLimit;
        set { _purchaseLimit = Math.Max(0, value); if (!_loading) PersistChannelRow(); }
    }

    private string _purchaseLimitMode = "items"; // items | drop | off
    public string PurchaseLimitMode
    {
        get => _purchaseLimitMode;
        set { _purchaseLimitMode = (value == "drop" || value == "off") ? value : "items"; if (!_loading) PersistChannelRow(); }
    }
    private int _purchaseBaseLimit = 5;
    public int PurchaseBaseLimit
    {
        get => _purchaseBaseLimit;
        set { _purchaseBaseLimit = Math.Max(0, value); if (!_loading) PersistChannelRow(); }
    }
    private string _purchaseStreamStartMode = "reset"; // reset | keep | add
    public string PurchaseStreamStartMode
    {
        get => _purchaseStreamStartMode;
        set { _purchaseStreamStartMode = (value == "keep" || value == "add") ? value : "reset"; if (!_loading) PersistChannelRow(); }
    }

    // Categories that are poll-only by default (hidden from the store).
    private static readonly HashSet<string> PollOnlyCategories = new()
    {
        "Event", "Weather", "Game Condition", "Mental Break", "Health effect", "Orbital"
    };

    public static (bool Store, bool Poll) DefaultFlagsForCategory(string? category)
        => (category != null && PollOnlyCategories.Contains(category)) ? (false, true) : (true, true);
    private bool _loading;

    public ChannelState(string dbPath, string channelId)
    {
        _dbPath = dbPath;
        ChannelId = channelId;
    }

    public string ChannelId { get; }
    public string? PairingSecret { get; set; }

    private bool _publicRoster = true;
    public bool PublicRoster
    {
        get => _publicRoster;
        set { _publicRoster = value; if (!_loading) PersistChannelRow(); }
    }

    private string? _activeColonyId;
    public string? ActiveColonyId
    {
        get => _activeColonyId;
        set { _activeColonyId = value; if (!_loading) PersistChannelRow(); }
    }

    // started_at of the channel's current live stream (Helix /streams poll);
    // null when offline/unknown. Used to scope "viewers of this stream".
    private string? _streamStartedAt;
    public string? StreamStartedAt
    {
        get { lock (_lock) return _streamStartedAt; }
        set { lock (_lock) _streamStartedAt = value; if (!_loading) PersistChannelRow(); }
    }

    public string? WorldName
    {
        get => _worldName;
        set { _worldName = value; if (!_loading) PersistChannelRow(); }
    }

    public int SilverAwardPoints
    {
        get => _silverAwardPoints;
        set { _silverAwardPoints = value; if (!_loading) PersistChannelRow(); }
    }

    private static SqliteConnection OpenDb(string path)
    {
        var conn = new SqliteConnection($"Data Source={path}");
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    public void PersistChannelRow()
    {
        lock (_lock)
        {
            using var conn = OpenDb(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO channels (channel_id, pairing_secret, silver_award_points, world_name, public_roster, active_colony_id, stream_started_at, purchase_limit, purchase_limit_mode, purchase_base_limit, purchase_stream_start_mode)
                VALUES ($cid, $secret, $silver, $world, $public, $activeColony, $streamStarted, $purchaseLimit, $purchaseLimitMode, $purchaseBaseLimit, $purchaseStreamStartMode)
                ON CONFLICT(channel_id) DO UPDATE SET
                    pairing_secret = excluded.pairing_secret,
                    silver_award_points = excluded.silver_award_points,
                    world_name = excluded.world_name,
                    public_roster = excluded.public_roster,
                    active_colony_id = excluded.active_colony_id,
                    stream_started_at = excluded.stream_started_at,
                    purchase_limit = excluded.purchase_limit,
                    purchase_limit_mode = excluded.purchase_limit_mode,
                    purchase_base_limit = excluded.purchase_base_limit,
                    purchase_stream_start_mode = excluded.purchase_stream_start_mode
                """;
            cmd.Parameters.AddWithValue("$cid", ChannelId);
            cmd.Parameters.AddWithValue("$secret", (object?)PairingSecret ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$silver", _silverAwardPoints);
            cmd.Parameters.AddWithValue("$world", (object?)_worldName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$public", _publicRoster ? 1 : 0);
            cmd.Parameters.AddWithValue("$activeColony", (object?)_activeColonyId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$streamStarted", (object?)_streamStartedAt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$purchaseLimit", _purchaseLimit);
            cmd.Parameters.AddWithValue("$purchaseLimitMode", _purchaseLimitMode);
            cmd.Parameters.AddWithValue("$purchaseBaseLimit", _purchaseBaseLimit);
            cmd.Parameters.AddWithValue("$purchaseStreamStartMode", _purchaseStreamStartMode);
            cmd.ExecuteNonQuery();
        }
    }

    public static ChannelState Load(string dbPath, string channelId)
    {
        var ch = new ChannelState(dbPath, channelId) { _loading = true };
        using var conn = OpenDb(dbPath);

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT pairing_secret, silver_award_points, world_name, public_roster, active_colony_id, stream_started_at, purchase_limit, purchase_limit_mode, purchase_base_limit, purchase_stream_start_mode FROM channels WHERE channel_id = $cid";
            cmd.Parameters.AddWithValue("$cid", channelId);
            using var r = cmd.ExecuteReader();
            if (r.Read())
            {
                ch.PairingSecret = r.IsDBNull(0) ? null : r.GetString(0);
                ch._silverAwardPoints = r.GetInt32(1);
                ch._worldName = r.IsDBNull(2) ? null : r.GetString(2);
                ch._publicRoster = r.GetInt32(3) != 0;
                ch._activeColonyId = r.IsDBNull(4) ? null : r.GetString(4);
                ch._streamStartedAt = r.IsDBNull(5) ? null : r.GetString(5);
                ch._purchaseLimit = r.IsDBNull(6) ? 0 : r.GetInt32(6);
                ch._purchaseLimitMode = r.IsDBNull(7) ? "items" : r.GetString(7);
                ch._purchaseBaseLimit = r.IsDBNull(8) ? 5 : r.GetInt32(8);
                ch._purchaseStreamStartMode = r.IsDBNull(9) ? "reset" : r.GetString(9);
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT action_hash, name, description, category, prefix, should_show_amount, local_cooldown_ms, global_cooldown_ms, cost_silver_store, bit_store_sku FROM valid_commands WHERE channel_id = $cid";
            cmd.Parameters.AddWithValue("$cid", channelId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var dto = new ValidCommandDto
                {
                    actionHash = r.GetString(0),
                    name = r.IsDBNull(1) ? null : r.GetString(1),
                    description = r.IsDBNull(2) ? null : r.GetString(2),
                    category = r.IsDBNull(3) ? null : r.GetString(3),
                    prefix = r.IsDBNull(4) ? null : r.GetString(4),
                    shouldShowAmount = r.GetInt32(5) != 0,
                    localCooldownMs = r.GetInt32(6),
                    globalCooldownMs = r.GetInt32(7),
                    costSilverStore = r.GetInt32(8),
                    bitStoreSKU = r.IsDBNull(9) ? null : r.GetString(9)
                };
                ch._valid[dto.actionHash!] = dto;
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT action_hash, local_cooldown_ms, global_cooldown_ms, cost_silver_store, store_enabled, poll_enabled FROM command_options WHERE channel_id = $cid";
            cmd.Parameters.AddWithValue("$cid", channelId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                ch._options[r.GetString(0)] = new CommandOptionDto
                {
                    actionHash = r.GetString(0),
                    localCooldownMs = r.GetInt32(1),
                    globalCooldownMs = r.GetInt32(2),
                    costSilverStore = r.GetInt32(3),
                    storeEnabled = r.GetInt32(4) != 0,
                    pollEnabled = r.GetInt32(5) != 0
                };
            }
        }
        foreach (var (hash, dto) in ch._valid)
        {
            var (defStore, defPoll) = DefaultFlagsForCategory(dto.category);
            ch._options.TryAdd(hash, new CommandOptionDto
            {
                actionHash = hash,
                localCooldownMs = dto.localCooldownMs,
                globalCooldownMs = dto.globalCooldownMs,
                costSilverStore = dto.costSilverStore,
                storeEnabled = defStore,
                pollEnabled = defPoll
            });
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, thing_id, pawn_name, status, ends_at, winner_user_id, winner_opaque_id, winner_display_name, colony_id FROM raffles WHERE channel_id = $cid";
            cmd.Parameters.AddWithValue("$cid", channelId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var raffle = new Raffle
                {
                    Id = Guid.TryParse(r.GetString(0), out var rid) ? rid : Guid.NewGuid(),
                    ThingId = r.GetString(1),
                    PawnName = r.IsDBNull(2) ? null : r.GetString(2),
                    Status = r.GetString(3),
                    EndsAtUtc = !r.IsDBNull(4) && DateTime.TryParse(r.GetString(4), out var ends) ? ends.ToUniversalTime() : null,
                    WinnerUserId = r.IsDBNull(5) ? null : r.GetString(5),
                    WinnerOpaqueId = r.IsDBNull(6) ? null : r.GetString(6),
                    WinnerDisplayName = r.IsDBNull(7) ? null : r.GetString(7),
                    ColonyId = r.IsDBNull(8) ? "legacy" : r.GetString(8)
                };
                ch._raffles[raffle.Id] = raffle;
            }
        }
        foreach (var raffle in ch._raffles.Values)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT user_key, user_id, opaque_id, display_name FROM raffle_entries WHERE raffle_id = $rid";
            cmd.Parameters.AddWithValue("$rid", raffle.Id.ToString());
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var entry = new RaffleEntry
                {
                    UserKey = r.GetString(0),
                    UserId = r.IsDBNull(1) ? null : r.GetString(1),
                    OpaqueId = r.IsDBNull(2) ? null : r.GetString(2),
                    DisplayName = r.IsDBNull(3) ? null : r.GetString(3)
                };
                raffle.Entries[entry.UserKey] = entry;
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT colony_id, user_id, balance, last_accrual_utc FROM balances WHERE channel_id = $cid";
            cmd.Parameters.AddWithValue("$cid", channelId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string key = r.GetString(0) + "|" + r.GetString(1);
                ch._balances[key] = r.GetInt64(2);
                if (!r.IsDBNull(3) && DateTime.TryParse(r.GetString(3), out var ts))
                    ch._lastAccrualUtc[key] = ts.ToUniversalTime();
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT colony_id, thing_id, name, status, user_id, opaque_id, display_name, bound_source, updated_at, profile_json FROM colonists WHERE channel_id = $cid";
            cmd.Parameters.AddWithValue("$cid", channelId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var row = new ColonistRow
                {
                    colonyId = r.GetString(0),
                    thingId = r.GetString(1),
                    name = r.IsDBNull(2) ? null : r.GetString(2),
                    status = r.GetString(3),
                    userId = r.IsDBNull(4) ? null : r.GetString(4),
                    opaqueId = r.IsDBNull(5) ? null : r.GetString(5),
                    displayName = r.IsDBNull(6) ? null : r.GetString(6),
                    boundSource = r.IsDBNull(7) ? null : r.GetString(7),
                    updatedAt = r.IsDBNull(8) ? null : r.GetString(8),
                    profileJson = r.IsDBNull(9) ? null : r.GetString(9)
                };
                ch._colonists[row.colonyId + "|" + row.thingId] = row;
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT colony_id, action_hash, amount, bought_by, buyer_key FROM command_queue WHERE channel_id = $cid ORDER BY seq";
            cmd.Parameters.AddWithValue("$cid", channelId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                ch._queue.Enqueue(new CommandDto
                {
                    colonyId = r.GetString(0),
                    actionHash = r.GetString(1),
                    amount = r.GetInt32(2),
                    boughtBy = r.IsDBNull(3) ? null : r.GetString(3),
                    buyerKey = r.IsDBNull(4) ? null : r.GetString(4)
                });
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, question, open, ends_at, min_votes, cancelled, mode, tie_behavior, colony_id FROM polls WHERE channel_id = $cid";
            cmd.Parameters.AddWithValue("$cid", channelId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var poll = new Poll
                {
                    Id = Guid.TryParse(r.GetString(0), out var pid) ? pid : Guid.NewGuid(),
                    Question = r.IsDBNull(1) ? "" : r.GetString(1),
                    Open = r.GetInt32(2) != 0,
                    EndsAtUtc = !r.IsDBNull(3) && DateTime.TryParse(r.GetString(3), out var ends) ? ends.ToUniversalTime() : null,
                    MinVotes = r.GetInt32(4),
                    Cancelled = r.GetInt32(5) != 0,
                    Mode = r.IsDBNull(6) ? "votes" : r.GetString(6),
                    TieBehavior = r.IsDBNull(7) ? "none" : r.GetString(7),
                    ColonyId = r.IsDBNull(8) ? "legacy" : r.GetString(8)
                };
                poll.Finished = !poll.Open;
                ch._polls.Add(poll);
            }
        }
        for (int i = 0; i < ch._polls.Count; i++)
        {
            var poll = ch._polls[i];
            string pollId = poll.Id.ToString();
            using var ocmd = conn.CreateCommand();
            ocmd.CommandText = "SELECT label, action_hash FROM poll_options WHERE poll_id = $pid ORDER BY idx";
            ocmd.Parameters.AddWithValue("$pid", pollId);
            using var orr = ocmd.ExecuteReader();
            while (orr.Read())
            {
                poll.Options.Add(new PollOption
                {
                    Label = orr.IsDBNull(0) ? "" : orr.GetString(0),
                    ActionHash = orr.IsDBNull(1) ? "" : orr.GetString(1)
                });
            }
            using var vcmd = conn.CreateCommand();
            vcmd.CommandText = "SELECT option_idx, user_id FROM poll_votes WHERE poll_id = $pid";
            vcmd.Parameters.AddWithValue("$pid", pollId);
            using var vrr = vcmd.ExecuteReader();
            while (vrr.Read())
            {
                int idx = vrr.GetInt32(0);
                if (idx >= 0 && idx < poll.Options.Count) poll.Options[idx].Voters.Add(vrr.GetString(1));
            }
            using var scmd = conn.CreateCommand();
            scmd.CommandText = "SELECT option_idx, user_id, amount FROM poll_silver WHERE poll_id = $pid";
            scmd.Parameters.AddWithValue("$pid", pollId);
            using var srr = scmd.ExecuteReader();
            while (srr.Read())
            {
                int idx = srr.GetInt32(0);
                if (idx >= 0 && idx < poll.Options.Count)
                {
                    var opt = poll.Options[idx];
                    long amt = srr.GetInt64(2);
                    opt.Contributions[srr.GetString(1)] = amt;
                    opt.Silver += amt;
                    opt.Voters.Add(srr.GetString(1));
                }
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT poll_id, question, winner_label, winner_action_hash, winner_votes, total_votes, enqueued, tie, quorum_met, cancelled, enqueued_count, refunded FROM last_results WHERE channel_id = $cid";
            cmd.Parameters.AddWithValue("$cid", channelId);
            using var r = cmd.ExecuteReader();
            if (r.Read())
            {
                var last = ch._polls.LastOrDefault(p => !p.Open);
                ch.LastResult = new PollResultView
                {
                    pollId = Guid.TryParse(r.IsDBNull(0) ? null : r.GetString(0), out var g) ? g : Guid.Empty,
                    question = r.IsDBNull(1) ? null : r.GetString(1),
                    winnerLabel = r.IsDBNull(2) ? null : r.GetString(2),
                    winnerActionHash = r.IsDBNull(3) ? null : r.GetString(3),
                    winnerVotes = r.GetInt32(4),
                    totalVotes = r.GetInt32(5),
                    enqueued = r.GetInt32(6) != 0,
                    tie = r.GetInt32(7) != 0,
                    quorumMet = r.GetInt32(8) != 0,
                    cancelled = r.GetInt32(9) != 0,
                    enqueuedCount = r.GetInt32(10),
                    refunded = r.GetInt64(11)
                };
                _ = last;
            }
        }

        ch._loading = false;
        return ch;
    }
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
                var (defStore, defPoll) = DefaultFlagsForCategory(c.category);
                _options.TryAdd(c.actionHash!, new CommandOptionDto
                {
                    actionHash = c.actionHash,
                    localCooldownMs = c.localCooldownMs,
                    globalCooldownMs = c.globalCooldownMs,
                    costSilverStore = c.costSilverStore,
                    storeEnabled = defStore,
                    pollEnabled = defPoll
                });
            }
            PersistRegister(commands);
        }
    }

    private void PersistRegister(IEnumerable<ValidCommandDto> commands)
    {
        using var conn = OpenDb(_dbPath);
        using var tx = conn.BeginTransaction();
        foreach (var c in commands)
        {
            if (string.IsNullOrEmpty(c.actionHash)) continue;
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO valid_commands (channel_id, action_hash, name, description, category, prefix, should_show_amount, local_cooldown_ms, global_cooldown_ms, cost_silver_store, bit_store_sku)
                VALUES ($cid, $hash, $name, $desc, $cat, $prefix, $show, $local, $global, $cost, $sku)
                ON CONFLICT(channel_id, action_hash) DO UPDATE SET
                    name=excluded.name, description=excluded.description, category=excluded.category,
                    prefix=excluded.prefix, should_show_amount=excluded.should_show_amount,
                    local_cooldown_ms=excluded.local_cooldown_ms, global_cooldown_ms=excluded.global_cooldown_ms,
                    cost_silver_store=excluded.cost_silver_store, bit_store_sku=excluded.bit_store_sku
                """;
            cmd.Parameters.AddWithValue("$cid", ChannelId);
            cmd.Parameters.AddWithValue("$hash", c.actionHash);
            cmd.Parameters.AddWithValue("$name", (object?)c.name ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$desc", (object?)c.description ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cat", (object?)c.category ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$prefix", (object?)c.prefix ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$show", c.shouldShowAmount ? 1 : 0);
            cmd.Parameters.AddWithValue("$local", c.localCooldownMs);
            cmd.Parameters.AddWithValue("$global", c.globalCooldownMs);
            cmd.Parameters.AddWithValue("$cost", c.costSilverStore);
            cmd.Parameters.AddWithValue("$sku", (object?)c.bitStoreSKU ?? DBNull.Value);
            cmd.ExecuteNonQuery();

            var (defStore, defPoll) = DefaultFlagsForCategory(c.category);
            using var ocmd = conn.CreateCommand();
            ocmd.Transaction = tx;
            ocmd.CommandText = """
                INSERT OR IGNORE INTO command_options (channel_id, action_hash, local_cooldown_ms, global_cooldown_ms, cost_silver_store, store_enabled, poll_enabled)
                VALUES ($cid, $hash, $local, $global, $cost, $store, $poll)
                """;
            ocmd.Parameters.AddWithValue("$cid", ChannelId);
            ocmd.Parameters.AddWithValue("$hash", c.actionHash);
            ocmd.Parameters.AddWithValue("$local", c.localCooldownMs);
            ocmd.Parameters.AddWithValue("$global", c.globalCooldownMs);
            ocmd.Parameters.AddWithValue("$cost", c.costSilverStore);
            ocmd.Parameters.AddWithValue("$store", defStore ? 1 : 0);
            ocmd.Parameters.AddWithValue("$poll", defPoll ? 1 : 0);
            ocmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private bool EffectiveStoreEnabled(ValidCommandDto c)
    {
        if (_options.TryGetValue(c.actionHash ?? "", out var o) && o.storeEnabled != null) return o.storeEnabled.Value;
        return DefaultFlagsForCategory(c.category).Store;
    }

    private bool EffectivePollEnabled(ValidCommandDto c)
    {
        if (_options.TryGetValue(c.actionHash ?? "", out var o) && o.pollEnabled != null) return o.pollEnabled.Value;
        return DefaultFlagsForCategory(c.category).Poll;
    }

    public List<object> Catalogue()
    {
        lock (_lock)
        {
            return _valid.Values
                .Where(c => EffectivePollEnabled(c))
                .OrderBy(c => c.category).ThenBy(c => c.name)
                .Select(c => (object)new
                {
                    actionHash = c.actionHash,
                    name = c.name,
                    category = c.category,
                    description = c.description,
                    costSilverStore = _options.TryGetValue(c.actionHash ?? "", out var o) ? o.costSilverStore : c.costSilverStore
                })
                .ToList();
        }
    }

    public List<CommandOptionDto> Options() { lock (_lock) return _options.Values.ToList(); }

    public void UpdateOptions(IEnumerable<CommandOptionDto> options)
    {
        lock (_lock)
        {
            foreach (var o in options)
            {
                if (string.IsNullOrEmpty(o.actionHash)) continue;
                // Mod does not send flags yet: null means keep existing/server-derived value.
                if (_options.TryGetValue(o.actionHash!, out var existing))
                {
                    o.storeEnabled ??= existing.storeEnabled;
                    o.pollEnabled ??= existing.pollEnabled;
                }
                _options[o.actionHash!] = o;
            }
            using var conn = OpenDb(_dbPath);
            using var tx = conn.BeginTransaction();
            foreach (var o in options)
            {
                if (string.IsNullOrEmpty(o.actionHash)) continue;
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO command_options (channel_id, action_hash, local_cooldown_ms, global_cooldown_ms, cost_silver_store, store_enabled, poll_enabled)
                    VALUES ($cid, $hash, $local, $global, $cost, $store, $poll)
                    ON CONFLICT(channel_id, action_hash) DO UPDATE SET
                        local_cooldown_ms=excluded.local_cooldown_ms,
                        global_cooldown_ms=excluded.global_cooldown_ms,
                        cost_silver_store=excluded.cost_silver_store,
                        store_enabled=excluded.store_enabled,
                        poll_enabled=excluded.poll_enabled
                    """;
                cmd.Parameters.AddWithValue("$cid", ChannelId);
                cmd.Parameters.AddWithValue("$hash", o.actionHash);
                cmd.Parameters.AddWithValue("$local", o.localCooldownMs);
                cmd.Parameters.AddWithValue("$global", o.globalCooldownMs);
                cmd.Parameters.AddWithValue("$cost", o.costSilverStore);
                cmd.Parameters.AddWithValue("$store", o.storeEnabled != false ? 1 : 0);
                cmd.Parameters.AddWithValue("$poll", o.pollEnabled != false ? 1 : 0);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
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

    public void Enqueue(CommandDto command)
    {
        lock (_lock)
        {
            command.colonyId ??= ResolveColony(null);
            _queue.Enqueue(command);
            using var conn = OpenDb(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO command_queue (channel_id, colony_id, action_hash, amount, bought_by, buyer_key) VALUES ($cid, $colony, $hash, $amount, $by, $buyer)";
            cmd.Parameters.AddWithValue("$cid", ChannelId);
            cmd.Parameters.AddWithValue("$colony", command.colonyId);
            cmd.Parameters.AddWithValue("$hash", command.actionHash ?? "");
            cmd.Parameters.AddWithValue("$amount", command.amount);
            cmd.Parameters.AddWithValue("$by", (object?)command.boughtBy ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$buyer", (object?)command.buyerKey ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public List<CommandDto> PeekQueue(string? colonyId = null)
    {
        string colony = ResolveColony(colonyId);
        lock (_lock) return _queue.Where(c => (c.colonyId ?? "legacy") == colony).ToList();
    }

    public void AckQueue(int count, string? colonyId = null)
    {
        string colony = ResolveColony(colonyId);
        lock (_lock)
        {
            int remaining = count;
            var kept = new Queue<CommandDto>();
            foreach (var c in _queue)
            {
                if (remaining > 0 && (c.colonyId ?? "legacy") == colony) { remaining--; continue; }
                kept.Enqueue(c);
            }
            _queue.Clear();
            foreach (var c in kept) _queue.Enqueue(c);
            if (count > 0)
            {
                using var conn = OpenDb(_dbPath);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM command_queue WHERE seq IN (SELECT seq FROM command_queue WHERE channel_id = $cid AND colony_id = $colony ORDER BY seq LIMIT $n)";
                cmd.Parameters.AddWithValue("$cid", ChannelId);
                cmd.Parameters.AddWithValue("$colony", colony);
                cmd.Parameters.AddWithValue("$n", count);
                cmd.ExecuteNonQuery();
            }
        }
    }

    // Loyalty silver: lazily award SilverAwardPoints per 5 minutes of elapsed (0 = accrual off)
    // time ONLY while the colony session is active (and for regular viewers, while recently
    // present in viewer_presence). Accounts listed in COLONYCAST_ACCRUAL_SKIP_PRESENCE
    // (comma-separated opaqueId/userId) accrue whenever the colony is online.
    private static readonly HashSet<string> _accrualSkipPresence = new(
        (Environment.GetEnvironmentVariable("COLONYCAST_ACCRUAL_SKIP_PRESENCE") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        StringComparer.OrdinalIgnoreCase);

    private bool IsViewerRecentlyPresent(string userId, DateTime now)
    {
        if (string.IsNullOrEmpty(userId)) return false;
        if (_accrualSkipPresence.Contains(userId) || _accrualSkipPresence.Contains(userId.TrimStart('U', 'u')))
            return true;
        try
        {
            using var conn = OpenDb(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT MAX(last_open_utc) FROM viewer_presence WHERE channel_id = $cid AND (opaque_id = $uid OR user_id = $uid)";
            cmd.Parameters.AddWithValue("$cid", ChannelId);
            cmd.Parameters.AddWithValue("$uid", userId);
            var raw = cmd.ExecuteScalar() as string;
            if (string.IsNullOrEmpty(raw) || !DateTime.TryParse(raw, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var lastSeen))
                return false;
            return (now - lastSeen) <= TimeSpan.FromMinutes(10);
        }
        catch { return false; }
    }

    public string? LookupKnownDisplayName(string opaqueId, string? userId)
    {
        try
        {
            using var conn = OpenDb(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT display_name FROM viewer_presence
                WHERE channel_id = $cid AND display_name IS NOT NULL AND display_name <> ''
                  AND display_name <> $oid AND ($uid = '' OR display_name <> $uid)
                  AND (opaque_id = $oid OR ($uid <> '' AND user_id = $uid))
                ORDER BY last_open_utc DESC LIMIT 1
                """;
            cmd.Parameters.AddWithValue("$cid", ChannelId);
            cmd.Parameters.AddWithValue("$oid", opaqueId ?? "");
            cmd.Parameters.AddWithValue("$uid", userId ?? "");
            var name = cmd.ExecuteScalar() as string;
            if (!string.IsNullOrEmpty(name)) return name;
            cmd.CommandText = """
                SELECT display_name FROM colonists
                WHERE channel_id = $cid AND display_name IS NOT NULL AND display_name <> ''
                  AND display_name <> $oid AND ($uid = '' OR display_name <> $uid)
                  AND (opaque_id = $oid OR ($uid <> '' AND user_id = $uid))
                LIMIT 1
                """;
            return cmd.ExecuteScalar() as string;
        }
        catch { return null; }
    }

    public long AccrueAndBalance(string userId, string? colonyId = null)
    {
        string colony = ResolveColony(colonyId);
        string key = ColonyKey(colony, userId);
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            if (!_lastAccrualUtc.TryGetValue(key, out var last))
            {
                _lastAccrualUtc[key] = now;
                PersistBalance(userId, colony);
                return _balances.GetValueOrDefault(key);
            }
            if (!SessionActive || !IsViewerRecentlyPresent(userId, now))
            {
                _lastAccrualUtc[key] = now;
                PersistBalance(userId, colony);
                return _balances.GetValueOrDefault(key);
            }
            long wholePeriods = (long)((now - last).TotalMinutes / 5);
            if (wholePeriods > 0 && SilverAwardPoints > 0)
            {
                long award = Math.Min(wholePeriods, 12) * SilverAwardPoints;
                _balances[key] = _balances.GetValueOrDefault(key) + award;
                _lastAccrualUtc[key] = last.AddMinutes(wholePeriods * 5);
                PersistBalance(userId, colony);
            }
            return _balances.GetValueOrDefault(key);
        }
    }

    public void Grant(string userId, long amount, string? colonyId = null)
    {
        string colony = ResolveColony(colonyId);
        string key = ColonyKey(colony, userId);
        lock (_lock)
        {
            _balances[key] = _balances.GetValueOrDefault(key) + amount;
            _lastAccrualUtc.TryAdd(key, DateTime.UtcNow);
            PersistBalance(userId, colony);
        }
    }

    private void PersistBalance(string userId, string colony)
    {
        string key = ColonyKey(colony, userId);
        using var conn = OpenDb(_dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO balances (channel_id, colony_id, user_id, balance, last_accrual_utc)
            VALUES ($cid, $colony, $uid, $bal, $last)
            ON CONFLICT(channel_id, colony_id, user_id) DO UPDATE SET
                balance = excluded.balance, last_accrual_utc = excluded.last_accrual_utc
            """;
        cmd.Parameters.AddWithValue("$cid", ChannelId);
        cmd.Parameters.AddWithValue("$colony", colony);
        cmd.Parameters.AddWithValue("$uid", userId);
        cmd.Parameters.AddWithValue("$bal", _balances.GetValueOrDefault(key));
        cmd.Parameters.AddWithValue("$last", _lastAccrualUtc.TryGetValue(key, out var t) ? t.ToString("o") : (object)DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    // Save-authoritative adoption: the colony's balances from the save file replace
    // the server cache at session start. Empty snapshot + existing legacy balances
    // adopts the legacy balances into this colony instead of wiping them.
    public List<BalanceSnapshotEntry> AdoptBalances(string colonyId, List<BalanceSnapshotEntry>? entries)
    {
        lock (_lock)
        {
            CancelOpenPollsAndRafflesForColony(colonyId);
            var colonyKeys = _balances.Keys.Where(k => k.StartsWith(colonyId + "|")).ToList();
            bool hasEntries = entries != null && entries.Count > 0;
            if (!hasEntries && colonyKeys.Count == 0 && colonyId != "legacy")
            {
                var legacy = _balances.Where(kv => kv.Key.StartsWith("legacy|")).ToList();
                if (legacy.Count > 0)
                {
                    // One-time migration: legacy balances move into this colony and
                    // are deleted from legacy so later colonies start clean.
                    foreach (var (oldKey, bal) in legacy)
                    {
                        string userId = oldKey.Substring("legacy|".Length);
                        string key = ColonyKey(colonyId, userId);
                        _balances[key] = bal;
                        if (_lastAccrualUtc.TryGetValue(oldKey, out var ts)) _lastAccrualUtc[key] = ts;
                        PersistBalance(userId, colonyId);
                        _balances.Remove(oldKey);
                        _lastAccrualUtc.Remove(oldKey);
                    }
                    using var conn = OpenDb(_dbPath);
                    using var del = conn.CreateCommand();
                    del.CommandText = "DELETE FROM balances WHERE channel_id = $cid AND colony_id = 'legacy'";
                    del.Parameters.AddWithValue("$cid", ChannelId);
                    del.ExecuteNonQuery();
                }
            }
            else if (hasEntries)
            {
                foreach (var key in colonyKeys) _balances.Remove(key);
                using (var conn = OpenDb(_dbPath))
                {
                    using var del = conn.CreateCommand();
                    del.CommandText = "DELETE FROM balances WHERE channel_id = $cid AND colony_id = $colony";
                    del.Parameters.AddWithValue("$cid", ChannelId);
                    del.Parameters.AddWithValue("$colony", colonyId);
                    del.ExecuteNonQuery();
                }
                foreach (var e in entries!)
                {
                    if (string.IsNullOrEmpty(e.userId)) continue;
                    string key = ColonyKey(colonyId, e.userId);
                    _balances[key] = e.balance;
                    _lastAccrualUtc.TryAdd(key, DateTime.UtcNow);
                    PersistBalance(e.userId, colonyId);
                }
            }
            return ListBalances(colonyId);
        }
    }

    // On session adoption the previous session's open polls/raffles for this colony
    // are cancelled (balances are overwritten by the save snapshot right after).
    private void CancelOpenPollsAndRafflesForColony(string colonyId)
    {
        using var conn = OpenDb(_dbPath);
        foreach (var poll in _polls.Where(p => p.ColonyId == colonyId && p.Open).ToList())
        {
            poll.Open = false;
            poll.Cancelled = true;
            poll.Finished = true;
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE polls SET open = 0, cancelled = 1 WHERE id = $pid";
            cmd.Parameters.AddWithValue("$pid", poll.Id.ToString());
            cmd.ExecuteNonQuery();
        }
        foreach (var raffle in _raffles.Values.Where(r => r.ColonyId == colonyId && r.Status == "open").ToList())
        {
            raffle.Status = "cancelled";
            PersistRaffle(raffle);
        }
    }

    public List<BalanceSnapshotEntry> ListBalances(string? colonyId = null)
    {
        string colony = ResolveColony(colonyId);
        lock (_lock)
        {
            string prefix = colony + "|";
            return _balances
                .Where(kv => kv.Key.StartsWith(prefix))
                .Select(kv => new BalanceSnapshotEntry { userId = kv.Key.Substring(prefix.Length), balance = kv.Value })
                .ToList();
        }
    }

    public List<object> StoreItems(string query, int limit)
    {
        lock (_lock)
        {
            IEnumerable<ValidCommandDto> items = _valid.Values.Where(c => EffectiveStoreEnabled(c));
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

    // Purchase counting in fixed 10-minute windows: the limit resets every
    // 10 minutes regardless of stream boundaries. Manual reset clears all rows.
    private string CurrentStreamKey() => "w:" + (DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 600);

    public int StreamPurchaseCount(string opaqueId)
    {
        using var conn = OpenDb(_dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count FROM stream_purchases WHERE channel_id = $cid AND identity = $id AND stream_started_at = $stream";
        cmd.Parameters.AddWithValue("$cid", ChannelId);
        cmd.Parameters.AddWithValue("$id", opaqueId);
        cmd.Parameters.AddWithValue("$stream", CurrentStreamKey());
        object? v = cmd.ExecuteScalar();
        return v == null || v == DBNull.Value ? 0 : Convert.ToInt32(v);
    }

    private void AddStreamPurchases(string opaqueId, int amount)
    {
        using var conn = OpenDb(_dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO stream_purchases (channel_id, identity, stream_started_at, count)
            VALUES ($cid, $id, $stream, $n)
            ON CONFLICT(channel_id, identity, stream_started_at) DO UPDATE SET count = count + excluded.count
            """;
        cmd.Parameters.AddWithValue("$cid", ChannelId);
        cmd.Parameters.AddWithValue("$id", opaqueId);
        cmd.Parameters.AddWithValue("$stream", CurrentStreamKey());
        cmd.Parameters.AddWithValue("$n", amount);
        cmd.ExecuteNonQuery();
    }

    // Refund path: give the purchase units back to this stream's counter.
    public void DecrementStreamPurchases(string opaqueId, int units)
    {
        if (units <= 0) return;
        using var conn = OpenDb(_dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE stream_purchases SET count = MAX(0, count - $n) WHERE channel_id = $cid AND identity = $id AND stream_started_at = $stream";
        cmd.Parameters.AddWithValue("$cid", ChannelId);
        cmd.Parameters.AddWithValue("$id", opaqueId);
        cmd.Parameters.AddWithValue("$stream", CurrentStreamKey());
        cmd.Parameters.AddWithValue("$n", units);
        cmd.ExecuteNonQuery();
    }

    public void ResetStreamPurchases()
    {
        using var conn = OpenDb(_dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM stream_purchases WHERE channel_id = $cid";
        cmd.Parameters.AddWithValue("$cid", ChannelId);
        cmd.ExecuteNonQuery();
    }

    // Remaining purchases this stream; null ONLY when Mode: OFF.
    public int? PurchaseRemaining(string opaqueId)
    {
        if (PurchaseLimitMode == "off") return null;
        int effectiveLimit = Math.Max(0, PurchaseBaseLimit) + Math.Max(0, PurchaseLimit);
        return Math.Max(0, effectiveLimit - StreamPurchaseCount(opaqueId));
    }

    public BuyResult TryBuy(string userId, string actionHash, int amount, string? displayName = null)
    {
        lock (_lock)
        {
            if (!_options.TryGetValue(actionHash, out var opt) || !_valid.ContainsKey(actionHash))
                return BuyResult.Fail("unknown_item", "Item is not in the catalogue registered by the mod.");
            if (opt.storeEnabled == false)
                return BuyResult.Fail("disabled", "This item is not available in the store.");

            string colony = ResolveColony(null);
            long balance = AccrueAndBalance(userId, colony);
            long cost = (long)opt.costSilverStore * amount;
            if (cost < 0 || balance < cost)
                return BuyResult.Fail("insufficient_silver", $"Need {cost} silver, balance is {balance}.");

            int limitUnits = PurchaseLimitMode == "drop" ? 1 : amount;
            if (PurchaseLimitMode != "off")
            {
                int effectiveLimit = Math.Max(0, PurchaseBaseLimit) + Math.Max(0, PurchaseLimit);
                int used = StreamPurchaseCount(userId);
                if (used + limitUnits > effectiveLimit)
                    return BuyResult.Fail("purchase_limit", $"Purchase limit reached: {used}/{effectiveLimit} used. Refills +{PurchaseLimit} every 10 minutes.");
            }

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
            _balances[ColonyKey(colony, userId)] = newBalance;
            PersistBalance(userId, colony);
            AddStreamPurchases(userId, limitUnits);
            _lastGlobalBuyUtc[actionHash] = now;
            _lastLocalBuyUtc[localKey] = now;
            Enqueue(new CommandDto { actionHash = actionHash, amount = amount, boughtBy = displayName ?? userId, colonyId = colony, buyerKey = "o:" + userId }); // persisted enqueue; mod binds colonists to this identity
            return BuyResult.Success(newBalance);
        }
    }

    // ---- Channel Points rewards (Twitch EventSub redemptions -> queue) -------
    // Mapping: a Twitch custom reward (by id, title as fallback) -> catalogue
    // actionHash, enqueued without silver charge (points are Twitch currency).
    public (bool ok, string error) UpsertChannelPointReward(string? rewardId, string? title, string? actionHash, int amount)
    {
        if (string.IsNullOrWhiteSpace(actionHash)) return (false, "actionHash required");
        string rid = (rewardId ?? "").Trim(), tit = (title ?? "").Trim();
        if (rid.Length == 0 && tit.Length == 0) return (false, "rewardId or title required");
        lock (_lock)
        {
            if (!_valid.ContainsKey(actionHash))
                return (false, "unknown_item: actionHash is not in the catalogue registered by the mod.");
            using var conn = OpenDb(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO channel_points_rewards (channel_id, reward_id, title, action_hash, amount)
                VALUES ($cid, $rid, $tit, $hash, $amount)
                ON CONFLICT(channel_id, reward_id, title) DO UPDATE SET action_hash=$hash, amount=$amount
                """;
            cmd.Parameters.AddWithValue("$cid", ChannelId);
            cmd.Parameters.AddWithValue("$rid", rid);
            cmd.Parameters.AddWithValue("$tit", tit);
            cmd.Parameters.AddWithValue("$hash", actionHash);
            cmd.Parameters.AddWithValue("$amount", Math.Clamp(amount <= 0 ? 1 : amount, 1, 999));
            cmd.ExecuteNonQuery();
            return (true, "");
        }
    }

    public List<object> ListChannelPointRewards()
    {
        lock (_lock)
        {
            using var conn = OpenDb(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT reward_id, title, action_hash, amount FROM channel_points_rewards WHERE channel_id = $cid ORDER BY title, reward_id";
            cmd.Parameters.AddWithValue("$cid", ChannelId);
            using var r = cmd.ExecuteReader();
            var list = new List<object>();
            while (r.Read())
                list.Add(new { rewardId = r.GetString(0), title = r.GetString(1), actionHash = r.GetString(2), amount = r.GetInt32(3) });
            return list;
        }
    }

    public bool DeleteChannelPointReward(string? rewardId, string? title)
    {
        lock (_lock)
        {
            using var conn = OpenDb(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM channel_points_rewards WHERE channel_id = $cid AND reward_id = $rid AND lower(title) = lower($tit)";
            cmd.Parameters.AddWithValue("$cid", ChannelId);
            cmd.Parameters.AddWithValue("$rid", (rewardId ?? "").Trim());
            cmd.Parameters.AddWithValue("$tit", (title ?? "").Trim());
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public (bool ok, string message, string? actionHash) TryRedeemChannelPoints(string? rewardId, string? title, string? userId, string? userLogin, string? displayName)
    {
        lock (_lock)
        {
            string? hash = null; int amount = 1;
            using (var conn = OpenDb(_dbPath))
            {
                (bool found, string? h, int a) Lookup(string sql, string val)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = sql;
                    cmd.Parameters.AddWithValue("$cid", ChannelId);
                    cmd.Parameters.AddWithValue("$v", val);
                    using var r = cmd.ExecuteReader();
                    return r.Read() ? (true, r.GetString(0), r.GetInt32(1)) : (false, null, 1);
                }
                if (!string.IsNullOrWhiteSpace(rewardId))
                    (var f, hash, amount) = Lookup("SELECT action_hash, amount FROM channel_points_rewards WHERE channel_id = $cid AND reward_id = $v LIMIT 1", rewardId!.Trim());
                if (hash == null && !string.IsNullOrWhiteSpace(title))
                    (var f, hash, amount) = Lookup("SELECT action_hash, amount FROM channel_points_rewards WHERE channel_id = $cid AND lower(title) = lower($v) LIMIT 1", title!.Trim());
            }
            if (hash == null) return (false, "no_mapping_for_reward", null);
            // Special instant Channel Points -> Silver Store conversion ("silver:<amount>")
            if (hash.StartsWith("silver:", StringComparison.OrdinalIgnoreCase))
            {
                if (!long.TryParse(hash.Substring("silver:".Length), out var silverAmount) || silverAmount <= 0)
                    return (false, "invalid_silver_amount", hash);
                string identity = !string.IsNullOrWhiteSpace(userId) ? userId!.Trim() : "";
                if (string.IsNullOrEmpty(identity)) return (false, "missing_user_id", hash);
                Grant("U" + identity.TrimStart('U', 'u'), Math.Min(silverAmount, 10_000_000), ResolveColony(null));
                return (true, $"granted:{silverAmount}", hash);
            }

            if (!_valid.ContainsKey(hash)) return (false, "unknown_item", hash);
            string by = !string.IsNullOrWhiteSpace(displayName) ? displayName!
                : !string.IsNullOrWhiteSpace(userLogin) ? userLogin!
                : !string.IsNullOrWhiteSpace(userId) ? userId! : "channel-points";
            by = by.Trim();
            if (by.Length > 25) by = by[..25];
            string? buyerKey = !string.IsNullOrWhiteSpace(userId) ? "u:" + userId!.Trim() : null;
            Enqueue(new CommandDto { actionHash = hash, amount = Math.Clamp(amount <= 0 ? 1 : amount, 1, 999), boughtBy = by, buyerKey = buyerKey });
            return (true, "", hash);
        }
    }

    private void PersistColonist(ColonistRow row)
    {
        using var conn = OpenDb(_dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO colonists (channel_id, colony_id, thing_id, name, status, user_id, opaque_id, display_name, bound_source, updated_at, profile_json)
            VALUES ($cid, $colony, $thing, $name, $status, $uid, $opaque, $display, $source, $updated, $profile)
            ON CONFLICT(channel_id, colony_id, thing_id) DO UPDATE SET
                name=excluded.name, status=excluded.status, user_id=excluded.user_id,
                opaque_id=excluded.opaque_id, display_name=excluded.display_name,
                bound_source=excluded.bound_source, updated_at=excluded.updated_at,
                profile_json = COALESCE(excluded.profile_json, colonists.profile_json)
            """;
        cmd.Parameters.AddWithValue("$cid", ChannelId);
        cmd.Parameters.AddWithValue("$colony", row.colonyId);
        cmd.Parameters.AddWithValue("$thing", row.thingId);
        cmd.Parameters.AddWithValue("$name", (object?)row.name ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$status", row.status);
        cmd.Parameters.AddWithValue("$uid", (object?)row.userId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$opaque", (object?)row.opaqueId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$display", (object?)row.displayName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$source", (object?)row.boundSource ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$updated", (object?)row.updatedAt ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$profile", (object?)row.profileJson ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static string NowIso() => DateTime.UtcNow.ToString("o");

    public int UpsertRoster(IEnumerable<ColonistRosterEntry> entries, string? colonyId = null)
    {
        string colony = string.IsNullOrEmpty(colonyId) ? (_activeColonyId ?? "legacy") : colonyId!;
        lock (_lock)
        {
            if (_activeColonyId != colony)
            {
                _activeColonyId = colony;
                PersistChannelRow();
            }
            int synced = 0;
            var newlyArchived = new List<string>();
            foreach (var e in entries)
            {
                if (string.IsNullOrEmpty(e.thingId)) continue;
                string status = e.status is "alive" or "dead" or "gone" ? e.status : "alive";
                string key = colony + "|" + e.thingId;
                if (!_colonists.TryGetValue(key, out var row))
                {
                    if (status == "gone") continue; // never seen alive here; nothing to archive
                    row = new ColonistRow { colonyId = colony, thingId = e.thingId!, name = e.name, status = status, updatedAt = NowIso() };
                    _colonists[key] = row;
                }
                else
                {
                    if (!string.IsNullOrEmpty(e.name)) row.name = e.name;
                    row.status = status == "gone" ? "archived" : status;
                    row.updatedAt = NowIso();
                    if (row.status == "archived") newlyArchived.Add(row.thingId);
                }
                if (e.profile != null && e.profile.Value.ValueKind != JsonValueKind.Null)
                    row.profileJson = e.profile.Value.GetRawText();
                PersistColonist(row);
                synced++;
            }
            if (newlyArchived.Count > 0) CancelRafflesForArchivedColonists(newlyArchived);
            return synced;
        }
    }

    // Latest character profile JSON for a colonist in the active colony.
    public string? GetProfileJson(string thingId)
    {
        lock (_lock)
        {
            string colony = _activeColonyId ?? "legacy";
            if (_colonists.TryGetValue(colony + "|" + thingId, out var row)) return row.profileJson;
            return null;
        }
    }

    private ColonistRow? FindColonistLocked(string thingId)
    {
        string colony = _activeColonyId ?? "legacy";
        if (_colonists.TryGetValue(colony + "|" + thingId, out var row)) return row;
        return _colonists.Values.FirstOrDefault(r => r.thingId == thingId);
    }

    // Backfill real Twitch logins for bindings that only carry the numeric
    // user id (e.g. raffle winners before Identity Link / historical rows).
    private void KickIdentityResolve(string? userId, string? displayName)
    {
        var resolver = ServerStore.Identity;
        if (resolver == null || !TwitchIdentityResolver.NeedsResolve(userId, displayName)) return;
        resolver.ResolveAsync(userId!, (uid, login) =>
        {
            lock (_lock)
            {
                foreach (var row in _colonists.Values)
                {
                    if (row.userId == uid && TwitchIdentityResolver.NeedsResolve(row.userId, row.displayName))
                    {
                        row.displayName = login;
                        row.updatedAt = NowIso();
                        PersistColonist(row);
                    }
                }
                foreach (var raffle in _raffles.Values)
                {
                    if (raffle.WinnerUserId == uid && TwitchIdentityResolver.NeedsResolve(uid, raffle.WinnerDisplayName))
                    {
                        raffle.WinnerDisplayName = login;
                        PersistRaffle(raffle);
                    }
                }
            }
            Console.WriteLine($"[identity] user {uid} -> {login}");
        });
    }

    public ColonistRow BindColonist(string thingId, string? userId, string? opaqueId, string? displayName, string source)
    {
        ColonistRow boundRow;
        lock (_lock)
        {
            var row = FindColonistLocked(thingId);
            if (row == null)
            {
                row = new ColonistRow { colonyId = _activeColonyId ?? "legacy", thingId = thingId, status = "alive" };
                _colonists[row.colonyId + "|" + thingId] = row;
            }
            row.userId = string.IsNullOrEmpty(userId) ? null : userId;
            row.opaqueId = string.IsNullOrEmpty(opaqueId) ? null : opaqueId;
            row.displayName = displayName;
            row.boundSource = source;
            row.updatedAt = NowIso();
            PersistColonist(row);
            boundRow = row;
        }
        KickIdentityResolve(boundRow.userId, boundRow.displayName);
        return boundRow;
    }

    public void UnbindColonist(string thingId)
    {
        lock (_lock)
        {
            var row = FindColonistLocked(thingId);
            if (row == null) return;
            row.userId = null;
            row.opaqueId = null;
            row.displayName = null;
            row.boundSource = null;
            row.updatedAt = NowIso();
            PersistColonist(row);
        }
    }

    // Manual memorial archival from the mod window (body already gone/dead).
    public ColonistRow? ArchiveColonist(string thingId)
    {
        ColonistRow? archived = null;
        lock (_lock)
        {
            var row = FindColonistLocked(thingId);
            if (row == null) return null;
            row.status = "archived";
            row.updatedAt = NowIso();
            PersistColonist(row);
            archived = row;
            CancelRafflesForArchivedColonists(new List<string> { thingId });
        }
        return archived;
    }

    // Presence ping from the extension when a viewer opens the ColonyCast menu.
    public void RecordPresence(string identityKey, string? userId, string? opaqueId, string? displayName)
    {
        using var conn = OpenDb(_dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO viewer_presence (channel_id, identity_key, user_id, opaque_id, display_name, last_open_utc, stream_started_at)
            VALUES ($cid, $key, $uid, $oid, $disp, $now, $stream)
            ON CONFLICT(channel_id, identity_key) DO UPDATE SET
                user_id = COALESCE(excluded.user_id, viewer_presence.user_id),
                opaque_id = COALESCE(excluded.opaque_id, viewer_presence.opaque_id),
                display_name = COALESCE(excluded.display_name, viewer_presence.display_name),
                last_open_utc = excluded.last_open_utc,
                stream_started_at = excluded.stream_started_at
            """;
        cmd.Parameters.AddWithValue("$cid", ChannelId);
        cmd.Parameters.AddWithValue("$key", identityKey);
        cmd.Parameters.AddWithValue("$uid", (object?)userId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$oid", (object?)opaqueId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$disp", (object?)displayName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", NowIso());
        cmd.Parameters.AddWithValue("$stream", (object?)StreamStartedAt ?? DBNull.Value);
        cmd.ExecuteNonQuery();
        if (!string.IsNullOrEmpty(userId))
        {
            KickIdentityResolve(userId, displayName);
        }
        else if (!string.IsNullOrEmpty(displayName) && ServerStore.Identity is { Configured: true } resolver)
        {
            // Opaque-only ping (no Identity Link): if the client sent a plausible
            // login, resolve it to the real user_id and re-key the presence row
            // so the viewer merges with their userId-based entries.
            string login = displayName!;
            string channelId = ChannelId;
            string oldKey = identityKey;
            _ = Task.Run(async () =>
            {
                try
                {
                    var resolved = await resolver.ResolveByLoginAsync(login).ConfigureAwait(false);
                    if (!resolved.available || string.IsNullOrEmpty(resolved.userId)) return;
                    string newKey = "u:" + resolved.userId;
                    using var c2 = OpenDb(_dbPath);
                    using var ins = c2.CreateCommand();
                    ins.CommandText = """
                        INSERT INTO viewer_presence (channel_id, identity_key, user_id, opaque_id, display_name, last_open_utc, stream_started_at)
                        SELECT channel_id, $newKey, $uid, opaque_id, $disp, last_open_utc, stream_started_at
                        FROM viewer_presence WHERE channel_id = $cid AND identity_key = $oldKey
                        ON CONFLICT(channel_id, identity_key) DO UPDATE SET
                            last_open_utc = MAX(viewer_presence.last_open_utc, excluded.last_open_utc),
                            display_name = excluded.display_name
                        """;
                    ins.Parameters.AddWithValue("$disp", (object?)resolved.login ?? DBNull.Value);
                    ins.Parameters.AddWithValue("$newKey", newKey);
                    ins.Parameters.AddWithValue("$uid", resolved.userId);
                    ins.Parameters.AddWithValue("$cid", channelId);
                    ins.Parameters.AddWithValue("$oldKey", oldKey);
                    ins.ExecuteNonQuery();
                    using var del = c2.CreateCommand();
                    del.CommandText = "DELETE FROM viewer_presence WHERE channel_id = $cid AND identity_key = $oldKey";
                    del.Parameters.AddWithValue("$cid", channelId);
                    del.Parameters.AddWithValue("$oldKey", oldKey);
                    del.ExecuteNonQuery();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[presence] upgrade failed for {login}: {ex.Message}");
                }
            });
        }
    }

    // Distinct viewers connected to this channel (menu openers, bound viewers,
    // raffle entrants, poll participants, silver holders), merged by identity.
    // Powers the manual-bind picker in the mod window.
    public List<ViewerEntryDto> ListViewers()
    {
        var byKey = new Dictionary<string, ViewerEntryDto>();

        static bool PlausibleName(string? s) =>
            !string.IsNullOrEmpty(s) && s.Length <= 25 && !s.All(char.IsDigit) &&
            !(s.Length > 1 && s[0] == 'U' && s.Skip(1).All(char.IsDigit));

        void Add(string? userId, string? opaqueId, string? displayName)
        {
            string? key = !string.IsNullOrEmpty(userId) ? "u:" + userId
                : !string.IsNullOrEmpty(opaqueId) ? "o:" + opaqueId : null;
            if (key == null) return;
            if (!byKey.TryGetValue(key, out var e))
            {
                e = new ViewerEntryDto { userId = userId, opaqueId = opaqueId, displayName = displayName };
                byKey[key] = e;
                return;
            }
            e.userId ??= userId;
            e.opaqueId ??= opaqueId;
            if (!PlausibleName(e.displayName) && PlausibleName(displayName)) e.displayName = displayName;
        }

        string? currentStream;
        lock (_lock)
        {
            currentStream = _streamStartedAt;
            foreach (var row in _colonists.Values)
            {
                if (!string.IsNullOrEmpty(row.userId) || !string.IsNullOrEmpty(row.opaqueId))
                    Add(row.userId, row.opaqueId, row.displayName);
            }
            foreach (var raffle in _raffles.Values)
            {
                foreach (var entry in raffle.Entries.Values)
                    Add(entry.UserId, entry.OpaqueId, entry.DisplayName);
            }
            foreach (var poll in _polls)
            {
                foreach (var opt in poll.Options)
                {
                    foreach (var voter in opt.Voters) Add(null, voter, null);
                    foreach (var contributor in opt.Contributions.Keys) Add(null, contributor, null);
                }
            }
            string activePrefix = (_activeColonyId ?? "legacy") + "|";
            foreach (var key in _balances.Keys)
            {
                if (key.StartsWith(activePrefix))
                    Add(null, key.Substring(activePrefix.Length), null);
            }
        }

        using (var conn = OpenDb(_dbPath))
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT user_id, opaque_id, display_name, last_open_utc, stream_started_at FROM viewer_presence WHERE channel_id = $cid ORDER BY last_open_utc DESC";
            cmd.Parameters.AddWithValue("$cid", ChannelId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string? uid = r.IsDBNull(0) ? null : r.GetString(0);
                string? oid = r.IsDBNull(1) ? null : r.GetString(1);
                string? disp = r.IsDBNull(2) ? null : r.GetString(2);
                string? lastOpen = r.IsDBNull(3) ? null : r.GetString(3);
                string? streamStarted = r.IsDBNull(4) ? null : r.GetString(4);
                Add(uid, oid, disp);
                string? key = !string.IsNullOrEmpty(uid) ? "u:" + uid : !string.IsNullOrEmpty(oid) ? "o:" + oid : null;
                if (key != null && byKey.TryGetValue(key, out var e))
                {
                    e.lastOpenUtc = lastOpen;
                    e.openedCurrentStream = !string.IsNullOrEmpty(currentStream) && streamStarted == currentStream;
                    if (!PlausibleName(e.displayName) && PlausibleName(disp)) e.displayName = disp;
                }
            }
        }

        // Merge opaque-only duplicates into userId entries when provably the
        // same person: same plausible display name, or opaque == "U"+userId
        // (test harness / some clients only ever send the opaque id).
        var userEntries = byKey.Values.Where(e => !string.IsNullOrEmpty(e.userId)).ToList();
        foreach (var orphan in byKey.Values.Where(e => string.IsNullOrEmpty(e.userId)).ToList())
        {
            var match = userEntries.FirstOrDefault(u =>
                (PlausibleName(orphan.displayName) && string.Equals(u.displayName, orphan.displayName, StringComparison.OrdinalIgnoreCase)) ||
                orphan.opaqueId == "U" + u.userId);
            if (match == null) continue;
            match.opaqueId ??= orphan.opaqueId;
            if (string.Compare(orphan.lastOpenUtc ?? "", match.lastOpenUtc ?? "", StringComparison.Ordinal) > 0)
                match.lastOpenUtc = orphan.lastOpenUtc;
            match.openedCurrentStream |= orphan.openedCurrentStream;
            byKey.Remove("o:" + orphan.opaqueId);
        }

        var result = byKey.Values
            .OrderByDescending(e => e.openedCurrentStream)
            .ThenByDescending(e => e.lastOpenUtc ?? "", StringComparer.Ordinal)
            .ThenBy(e => e.displayName ?? e.userId ?? e.opaqueId ?? "", StringComparer.Ordinal)
            .ToList();
        foreach (var v in result) KickIdentityResolve(v.userId, v.displayName);
        return result;
    }

    public List<ColonistRow> ListColonists(string? colonyId = null)
    {
        List<ColonistRow> result;
        List<(string userId, string? displayName)> toResolve;
        lock (_lock)
        {
            string colony = colonyId ?? _activeColonyId ?? "legacy";
            static int StatusRank(string s) => s == "alive" ? 0 : s == "dead" ? 1 : 2;
            result = _colonists.Values
                .Where(r => r.colonyId == colony)
                .OrderBy(r => StatusRank(r.status))
                .ThenBy(r => r.name ?? r.thingId)
                .Select(r => new ColonistRow
                {
                    colonyId = r.colonyId, thingId = r.thingId, name = r.name, status = r.status,
                    userId = r.userId, opaqueId = r.opaqueId, displayName = r.displayName,
                    boundSource = r.boundSource, updatedAt = r.updatedAt
                })
                .ToList();
            toResolve = result
                .Where(r => TwitchIdentityResolver.NeedsResolve(r.userId, r.displayName))
                .Select(r => (r.userId!, r.displayName))
                .Distinct()
                .ToList();
        }
        foreach (var (uid, disp) in toResolve) KickIdentityResolve(uid, disp);
        return result;
    }

    private void PersistRaffle(Raffle raffle)
    {
        using var conn = OpenDb(_dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO raffles (id, channel_id, colony_id, thing_id, pawn_name, status, ends_at, winner_user_id, winner_opaque_id, winner_display_name, created_at)
            VALUES ($id, $cid, $colony, $thing, $name, $status, $ends, $wuser, $wopaque, $wdisp, $created)
            ON CONFLICT(id) DO UPDATE SET
                pawn_name=excluded.pawn_name, status=excluded.status, ends_at=excluded.ends_at,
                winner_user_id=excluded.winner_user_id, winner_opaque_id=excluded.winner_opaque_id,
                winner_display_name=excluded.winner_display_name
            """;
        cmd.Parameters.AddWithValue("$id", raffle.Id.ToString());
        cmd.Parameters.AddWithValue("$cid", ChannelId);
        cmd.Parameters.AddWithValue("$colony", raffle.ColonyId);
        cmd.Parameters.AddWithValue("$thing", raffle.ThingId);
        cmd.Parameters.AddWithValue("$name", (object?)raffle.PawnName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$status", raffle.Status);
        cmd.Parameters.AddWithValue("$ends", (object?)raffle.EndsAtUtc?.ToString("o") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$wuser", (object?)raffle.WinnerUserId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$wopaque", (object?)raffle.WinnerOpaqueId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$wdisp", (object?)raffle.WinnerDisplayName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created", DateTime.UtcNow.ToString("o"));
        cmd.ExecuteNonQuery();
    }

    public (Raffle? Raffle, string? Error) CreateRaffle(string thingId, int durationSeconds)
    {
        lock (_lock)
        {
            var pawn = FindColonistLocked(thingId);
            if (pawn == null)
                return (null, "unknown_colonist");
            if (pawn.status == "archived")
                return (null, "colonist_archived");
            if (_raffles.Values.Any(r => r.ThingId == thingId && r.Status == "open"))
                return (null, "raffle_already_open");
            var raffle = new Raffle
            {
                ColonyId = pawn.colonyId,
                ThingId = thingId,
                PawnName = pawn.name,
                EndsAtUtc = durationSeconds > 0 ? DateTime.UtcNow.AddSeconds(durationSeconds) : null
            };
            _raffles[raffle.Id] = raffle;
            PersistRaffle(raffle);
            return (raffle, null);
        }
    }

    public Raffle? FindRaffle(Guid id)
    {
        EnsureRafflesFresh();
        lock (_lock) return _raffles.TryGetValue(id, out var r) ? r : null;
    }

    public bool EnterRaffle(Raffle raffle, RaffleEntry entry)
    {
        lock (_lock)
        {
            if (raffle.Status != "open") return false;
            raffle.Entries[entry.UserKey] = entry;
            using var conn = OpenDb(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO raffle_entries (raffle_id, user_key, user_id, opaque_id, display_name, entered_at)
                VALUES ($rid, $key, $uid, $opaque, $disp, $at)
                ON CONFLICT(raffle_id, user_key) DO UPDATE SET
                    user_id=excluded.user_id, opaque_id=excluded.opaque_id,
                    display_name=excluded.display_name, entered_at=excluded.entered_at
                """;
            cmd.Parameters.AddWithValue("$rid", raffle.Id.ToString());
            cmd.Parameters.AddWithValue("$key", entry.UserKey);
            cmd.Parameters.AddWithValue("$uid", (object?)entry.UserId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$opaque", (object?)entry.OpaqueId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$disp", (object?)entry.DisplayName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$at", DateTime.UtcNow.ToString("o"));
            cmd.ExecuteNonQuery();
            return true;
        }
    }

    public bool LeaveRaffle(Raffle raffle, string userKey)
    {
        lock (_lock)
        {
            if (raffle.Status != "open") return false;
            if (!raffle.Entries.Remove(userKey)) return false;
            using var conn = OpenDb(_dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM raffle_entries WHERE raffle_id = $rid AND user_key = $key";
            cmd.Parameters.AddWithValue("$rid", raffle.Id.ToString());
            cmd.Parameters.AddWithValue("$key", userKey);
            cmd.ExecuteNonQuery();
            return true;
        }
    }

    public Raffle? DrawRaffle(Guid id)
    {
        Raffle? raffle;
        lock (_lock)
        {
            if (!_raffles.TryGetValue(id, out raffle) || raffle.Status != "open") return raffle;
        }
        return FinishRaffle(raffle, draw: true);
    }

    public Raffle? CancelRaffle(Guid id)
    {
        Raffle? raffle;
        lock (_lock)
        {
            if (!_raffles.TryGetValue(id, out raffle) || raffle.Status != "open") return raffle;
        }
        return FinishRaffle(raffle, draw: false);
    }

    private Raffle? FinishRaffle(Raffle raffle, bool draw)
    {
        RaffleEntry? winner = null;
        lock (_lock)
        {
            if (raffle.Status != "open") return raffle;
            if (draw && raffle.Entries.Count > 0)
            {
                var entries = raffle.Entries.Values.ToList();
                winner = entries[Random.Shared.Next(entries.Count)];
                raffle.WinnerUserId = winner.UserId;
                raffle.WinnerOpaqueId = winner.OpaqueId;
                raffle.WinnerDisplayName = winner.DisplayName;
                raffle.Status = "drawn";
            }
            else
            {
                raffle.Status = "cancelled";
            }
            PersistRaffle(raffle);
        }
        if (winner != null)
        {
            BindColonist(raffle.ThingId, winner.UserId, winner.OpaqueId, winner.DisplayName, "raffle");
        }
        return raffle;
    }

    public void EnsureRafflesFresh()
    {
        List<Raffle> expired;
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            expired = _raffles.Values.Where(r => r.Status == "open" && r.EndsAtUtc != null && r.EndsAtUtc.Value <= now).ToList();
        }
        foreach (var r in expired) FinishRaffle(r, draw: true);
    }

    public List<RaffleView> ListRaffleViews(string? userKey)
    {
        EnsureRafflesFresh();
        lock (_lock)
        {
            return _raffles.Values
                .OrderByDescending(r => r.Status == "open")
                .ThenByDescending(r => r.EndsAtUtc ?? DateTime.MaxValue)
                .Select(r => RaffleView.From(r, userKey))
                .ToList();
        }
    }

    // A pawn whose body is gone (archived) can no longer be raffled.
    public void CancelRafflesForArchivedColonists(IEnumerable<string> thingIds)
    {
        var set = thingIds.ToHashSet();
        List<Raffle> toCancel;
        lock (_lock)
        {
            toCancel = _raffles.Values.Where(r => r.Status == "open" && set.Contains(r.ThingId)).ToList();
        }
        foreach (var r in toCancel) FinishRaffle(r, draw: false);
    }

    public Poll CreatePoll(string question, List<PollOptionRequest> options, int durationSeconds = 60, int minVotes = 0, string mode = "votes", string tieBehavior = "none")
    {
        EnsurePollsFresh();
        var poll = new Poll
        {
            ColonyId = _activeColonyId ?? "legacy",
            Question = question,
            MinVotes = minVotes,
            Mode = mode is "silver" or "roulette" ? mode : "votes",
            TieBehavior = tieBehavior is "random" or "all" ? tieBehavior : "none",
            EndsAtUtc = durationSeconds > 0 ? DateTime.UtcNow.AddSeconds(durationSeconds) : null
        };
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
            using var conn = OpenDb(_dbPath);
            using var tx = conn.BeginTransaction();
            using (var closeCmd = conn.CreateCommand())
            {
                closeCmd.Transaction = tx;
                closeCmd.CommandText = "UPDATE polls SET open = 0 WHERE channel_id = $cid AND id != $pid";
                closeCmd.Parameters.AddWithValue("$cid", ChannelId);
                closeCmd.Parameters.AddWithValue("$pid", poll.Id.ToString());
                closeCmd.ExecuteNonQuery();
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO polls (id, channel_id, question, open, ends_at, min_votes, cancelled, mode, tie_behavior, colony_id) VALUES ($id, $cid, $q, 1, $ends, $minv, 0, $mode, $tie, $colony)";
                cmd.Parameters.AddWithValue("$colony", poll.ColonyId);
                cmd.Parameters.AddWithValue("$id", poll.Id.ToString());
                cmd.Parameters.AddWithValue("$cid", ChannelId);
                cmd.Parameters.AddWithValue("$q", poll.Question);
                cmd.Parameters.AddWithValue("$ends", (object?)poll.EndsAtUtc?.ToString("o") ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$minv", poll.MinVotes);
                cmd.Parameters.AddWithValue("$mode", poll.Mode);
                cmd.Parameters.AddWithValue("$tie", poll.TieBehavior);
                cmd.ExecuteNonQuery();
            }
            for (int i = 0; i < poll.Options.Count; i++)
            {
                using var ocmd = conn.CreateCommand();
                ocmd.Transaction = tx;
                ocmd.CommandText = "INSERT INTO poll_options (poll_id, idx, label, action_hash) VALUES ($pid, $idx, $label, $hash)";
                ocmd.Parameters.AddWithValue("$pid", poll.Id.ToString());
                ocmd.Parameters.AddWithValue("$idx", i);
                ocmd.Parameters.AddWithValue("$label", poll.Options[i].Label);
                ocmd.Parameters.AddWithValue("$hash", poll.Options[i].ActionHash);
                ocmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        return poll;
    }

    public Poll? FindPoll(Guid id)
    {
        EnsurePollsFresh();
        lock (_lock) return _polls.FirstOrDefault(p => p.Id == id);
    }

    // Silver mode: deduct from balance, add to the option's wager total (persistent).
    public BuyResult PourSilver(string userId, Poll poll, int optionIndex, int amount)
    {
        lock (_lock)
        {
            string colony = poll.ColonyId;
            long balance = AccrueAndBalance(userId, colony);
            if (amount <= 0) return BuyResult.Fail("invalid_amount", "Amount must be positive.");
            if (balance < amount) return BuyResult.Fail("insufficient_silver", $"Need {amount} silver, balance is {balance}.");
            long newBalance = balance - amount;
            _balances[ColonyKey(colony, userId)] = newBalance;
            PersistBalance(userId, colony);
            poll.Options[optionIndex].Silver += amount;
            poll.Options[optionIndex].Voters.Add(userId);
            poll.Options[optionIndex].Contributions[userId] =
                poll.Options[optionIndex].Contributions.GetValueOrDefault(userId) + amount;
            PersistSilver(poll, optionIndex, userId, amount);
            return BuyResult.Success(newBalance);
        }
    }

    private void PersistSilver(Poll poll, int optionIndex, string userId, int amount)
    {
        using var conn = OpenDb(_dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO poll_silver (poll_id, option_idx, user_id, amount) VALUES ($pid, $idx, $uid, $amt)
            ON CONFLICT(poll_id, option_idx, user_id) DO UPDATE SET amount = amount + excluded.amount
            """;
        cmd.Parameters.AddWithValue("$pid", poll.Id.ToString());
        cmd.Parameters.AddWithValue("$idx", optionIndex);
        cmd.Parameters.AddWithValue("$uid", userId);
        cmd.Parameters.AddWithValue("$amt", amount);
        cmd.ExecuteNonQuery();
    }

    public void PersistVote(Poll poll, string userId, int optionIndex)
    {
        lock (_lock)
        {
            using var conn = OpenDb(_dbPath);
            using var tx = conn.BeginTransaction();
            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM poll_votes WHERE poll_id = $pid AND user_id = $uid";
                del.Parameters.AddWithValue("$pid", poll.Id.ToString());
                del.Parameters.AddWithValue("$uid", userId);
                del.ExecuteNonQuery();
            }
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO poll_votes (poll_id, option_idx, user_id) VALUES ($pid, $idx, $uid)";
            cmd.Parameters.AddWithValue("$pid", poll.Id.ToString());
            cmd.Parameters.AddWithValue("$idx", optionIndex);
            cmd.Parameters.AddWithValue("$uid", userId);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
    }
    public PollView? CurrentPoll(string? userId = null)
    {
        EnsurePollsFresh();
        lock (_lock)
        {
            var open = _polls.LastOrDefault(p => p.Open && p.ColonyId == ResolveColony(null));
            return open == null ? null : PollView.From(open, userId);
        }
    }

    public void EnsurePollsFresh()
    {
        List<Poll> expired;
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            expired = _polls.Where(p => p.Open && p.EndsAtUtc != null && p.EndsAtUtc.Value <= now).ToList();
        }
        foreach (var p in expired) FinishPoll(p, cancelled: false);
    }

    public PollResultView ClosePoll(Poll poll) => FinishPoll(poll, cancelled: false);

    public PollResultView CancelPoll(Poll poll) => FinishPoll(poll, cancelled: true);

    private PollResultView FinishPoll(Poll poll, bool cancelled)
    {
        lock (_lock)
        {
            if (poll.Finished) return LastResult ?? new PollResultView { pollId = poll.Id, question = poll.Question };
            poll.Finished = true;
        }
        PollOption? winner = null;
        var tiedWinners = new List<PollOption>();
        long total = 0;
        bool tie = false;
        bool quorumMet;
        lock (_lock)
        {
            poll.Open = false;
            poll.Cancelled = cancelled;
            total = poll.Options.Sum(o => PollView.ScoreOf(poll, o));
            quorumMet = total >= poll.MinVotes;
            var ranked = poll.Options.OrderByDescending(o => PollView.ScoreOf(poll, o)).ToList();
            if (!cancelled && quorumMet && ranked.Count > 0 && PollView.ScoreOf(poll, ranked[0]) > 0)
            {
                if (poll.Mode == "roulette")
                {
                    // Weighted draw proportional to silver poured per option.
                    // Tie behavior does not apply in roulette mode.
                    long totalSilver = poll.Options.Sum(o => o.Silver);
                    double roll = Random.Shared.NextDouble() * totalSilver;
                    double acc = 0;
                    foreach (var o in poll.Options)
                    {
                        if (o.Silver <= 0) continue;
                        acc += o.Silver;
                        if (roll < acc) { winner = o; break; }
                    }
                    winner ??= ranked[0];
                }
                else
                {
                    long top = PollView.ScoreOf(poll, ranked[0]);
                    tiedWinners = ranked.Where(o => PollView.ScoreOf(poll, o) == top).ToList();
                    tie = tiedWinners.Count > 1;
                    if (!tie)
                    {
                        winner = ranked[0];
                    }
                    else if (poll.TieBehavior == "random")
                    {
                        winner = tiedWinners[Random.Shared.Next(tiedWinners.Count)];
                    }
                    else if (poll.TieBehavior == "all")
                    {
                        winner = tiedWinners[0]; // representative for label/votes fields
                    }
                    // tieBehavior "none": winner stays null, nothing enqueued
                }
            }
        }
        var result = new PollResultView
        {
            pollId = poll.Id,
            question = poll.Question,
            winnerLabel = poll.TieBehavior == "all" && tie && tiedWinners.Count > 0
                ? string.Join(" + ", tiedWinners.Select(o => o.Label))
                : winner?.Label,
            winnerActionHash = winner?.ActionHash,
            winnerVotes = winner != null ? (int)Math.Min(int.MaxValue, PollView.ScoreOf(poll, winner)) : 0,
            totalVotes = (int)Math.Min(int.MaxValue, total),
            enqueued = false,
            tie = tie,
            quorumMet = quorumMet,
            cancelled = cancelled
        };
        if (!tie && winner != null && !string.IsNullOrEmpty(winner.ActionHash))
        {
            Enqueue(new CommandDto { actionHash = winner.ActionHash, amount = 1, boughtBy = "Poll", colonyId = poll.ColonyId });
            result.enqueued = true;
            result.enqueuedCount = 1;
        }
        else if (tie && poll.TieBehavior == "random" && winner != null && !string.IsNullOrEmpty(winner.ActionHash))
        {
            Enqueue(new CommandDto { actionHash = winner.ActionHash, amount = 1, boughtBy = "Poll", colonyId = poll.ColonyId });
            result.enqueued = true;
            result.enqueuedCount = 1;
        }
        else if (tie && poll.TieBehavior == "all")
        {
            foreach (var tied in tiedWinners)
            {
                if (string.IsNullOrEmpty(tied.ActionHash)) continue;
                Enqueue(new CommandDto { actionHash = tied.ActionHash, amount = 1, boughtBy = "Poll", colonyId = poll.ColonyId });
                result.enqueued = true;
                result.enqueuedCount++;
            }
        }
        // No winner executed (cancelled / tie-none / quorum miss / no votes):
        // refund every silver contribution in full. Winner path keeps the wager spent.
        if (!result.enqueued && poll.Mode is "silver" or "roulette")
        {
            lock (_lock)
            {
                foreach (var opt in poll.Options)
                {
                    foreach (var (userId, amount) in opt.Contributions)
                    {
                        if (amount <= 0) continue;
                        string key = ColonyKey(poll.ColonyId, userId);
                        _balances[key] = _balances.GetValueOrDefault(key) + amount;
                        PersistBalance(userId, poll.ColonyId);
                        result.refunded += amount;
                    }
                }
            }
        }
        lock (_lock) LastResult = result;
        using (var conn = OpenDb(_dbPath))
        {
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE polls SET open = 0, cancelled = $can WHERE id = $pid";
                cmd.Parameters.AddWithValue("$pid", poll.Id.ToString());
                cmd.Parameters.AddWithValue("$can", cancelled ? 1 : 0);
                cmd.ExecuteNonQuery();
            }
            using var rcmd = conn.CreateCommand();
            rcmd.Transaction = tx;
            rcmd.CommandText = """
                INSERT INTO last_results (channel_id, poll_id, question, winner_label, winner_action_hash, winner_votes, total_votes, enqueued, tie, quorum_met, cancelled, enqueued_count, refunded)
                VALUES ($cid, $pid, $q, $label, $hash, $wv, $tv, $enq, $tie, $quorum, $can, $enqc, $refunded)
                ON CONFLICT(channel_id) DO UPDATE SET
                    poll_id=excluded.poll_id, question=excluded.question,
                    winner_label=excluded.winner_label, winner_action_hash=excluded.winner_action_hash,
                    winner_votes=excluded.winner_votes, total_votes=excluded.total_votes,
                    enqueued=excluded.enqueued, tie=excluded.tie,
                    quorum_met=excluded.quorum_met, cancelled=excluded.cancelled,
                    enqueued_count=excluded.enqueued_count, refunded=excluded.refunded
                """;
            rcmd.Parameters.AddWithValue("$cid", ChannelId);
            rcmd.Parameters.AddWithValue("$pid", poll.Id.ToString());
            rcmd.Parameters.AddWithValue("$q", (object?)result.question ?? DBNull.Value);
            rcmd.Parameters.AddWithValue("$label", (object?)result.winnerLabel ?? DBNull.Value);
            rcmd.Parameters.AddWithValue("$hash", (object?)result.winnerActionHash ?? DBNull.Value);
            rcmd.Parameters.AddWithValue("$wv", result.winnerVotes);
            rcmd.Parameters.AddWithValue("$tv", result.totalVotes);
            rcmd.Parameters.AddWithValue("$enq", result.enqueued ? 1 : 0);
            rcmd.Parameters.AddWithValue("$tie", result.tie ? 1 : 0);
            rcmd.Parameters.AddWithValue("$quorum", result.quorumMet ? 1 : 0);
            rcmd.Parameters.AddWithValue("$can", result.cancelled ? 1 : 0);
            rcmd.Parameters.AddWithValue("$enqc", result.enqueuedCount);
            rcmd.Parameters.AddWithValue("$refunded", result.refunded);
            rcmd.ExecuteNonQuery();
            tx.Commit();
        }
        return result;
    }
}
