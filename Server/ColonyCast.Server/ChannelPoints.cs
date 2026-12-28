using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

// ---- Twitch EventSub (websocket) -> Channel Points redemptions -------------
// Subscribes to channel.channel_points_custom_reward_redemption.add for every
// known channel and feeds redemptions into the same persisted command queue
// as the loyalty store (no silver charge; points are Twitch currency).
// Auth: per-channel broadcaster OAuth tokens (scope channel:read:redemptions)
// obtained via /channelpoints/connect, stored in channel_tokens with
// auto-refresh. COLONYCAST_TWITCH_USER_TOKEN env token remains as a dev
// fallback. Channels without a token are skipped.

public sealed class ChannelPointsEventSubClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly object _lock = new();
    private readonly ServerStore _store;
    private readonly string? _clientId;
    private readonly string? _clientSecret;
    private readonly string? _userToken;
    private readonly Action<string, object>? _publish;
    private readonly HashSet<string> _seenRedemptions = new();
    private bool _warnedNoChannels;

    public ChannelPointsEventSubClient(ServerStore store, string? clientId, string? clientSecret, string? userToken, Action<string, object>? publish)
    {
        _store = store;
        _clientId = string.IsNullOrWhiteSpace(clientId) ? null : clientId;
        _clientSecret = string.IsNullOrWhiteSpace(clientSecret) ? null : clientSecret;
        _userToken = string.IsNullOrWhiteSpace(userToken) ? null : userToken;
        _publish = publish;
    }

    public bool Enabled => _clientId != null && (_userToken != null || _clientSecret != null);

    public async Task RunAsync()
    {
        if (!Enabled)
        {
            Console.WriteLine("[channelpoints] disabled (no COLONYCAST_TWITCH_USER_TOKEN / app credentials); redemptions can still be simulated via POST /dev/channel-points/redeem on dev instances.");
            return;
        }

        int backoffSec = 1;
        string? reconnectUrl = null;
        while (true)
        {
            try
            {
                var channels = _store.KnownChannelIds().Where(id => id.All(char.IsDigit)
                    && (_userToken != null || _store.GetChannelToken(id) != null)).ToList();
                if (channels.Count == 0)
                {
                    if (!_warnedNoChannels)
                    {
                        Console.WriteLine("[channelpoints] no channels with tokens yet; waiting for mod pairing + OAuth connect (/channelpoints/connect) before subscribing.");
                        _warnedNoChannels = true;
                    }
                    await Task.Delay(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                    continue;
                }
                (backoffSec, reconnectUrl) = await ConnectOnceAsync(reconnectUrl ?? "wss://eventsub.wss.twitch.tv/ws", channels, backoffSec).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[channelpoints] loop error: {ex.Message}");
                backoffSec = Math.Min(backoffSec * 2, 30);
            }
            await Task.Delay(TimeSpan.FromSeconds(backoffSec)).ConfigureAwait(false);
        }
    }

    // Returns the next backoff (reset when a session was welcomed) and an
    // optional Twitch-provided reconnect URL for the next round.
    private async Task<(int backoffSec, string? reconnectUrl)> ConnectOnceAsync(string url, List<string> channels, int backoffSec)
    {
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri(url), CancellationToken.None).ConfigureAwait(false);
        Console.WriteLine("[channelpoints] eventsub websocket connected");

        string? sessionId = null;
        int keepaliveSec = 30;
        string? reconnectTo = null;
        var lastMessageUtc = DateTime.UtcNow;
        bool welcomed = false;

        while (socket.State == WebSocketState.Open)
        {
            string text;
            try
            {
                int idleSec = keepaliveSec * 2 + 15;
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(idleSec));
                text = await ReadMessageAsync(socket, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("[channelpoints] eventsub keepalive timeout; reconnecting");
                break;
            }
            lastMessageUtc = DateTime.UtcNow;

            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            string msgType = root.TryGetProperty("metadata", out var md) && md.TryGetProperty("message_type", out var mt)
                ? mt.GetString() ?? "" : "";

            switch (msgType)
            {
                case "session_welcome":
                {
                    welcomed = true;
                    backoffSec = 1;
                    var session = root.GetProperty("payload").GetProperty("session");
                    sessionId = session.TryGetProperty("id", out var sid) ? sid.GetString() : null;
                    if (session.TryGetProperty("keepalive_timeout_seconds", out var ka)) keepaliveSec = ka.GetInt32();
                    if (sessionId == null) { Console.WriteLine("[channelpoints] session_welcome without session id"); }
                    else
                    {
                        int okCount = 0;
                        foreach (var cid in channels)
                            if (await SubscribeAsync(cid, sessionId).ConfigureAwait(false)) okCount++;
                        if (okCount == 0 && channels.Count > 0)
                        {
                            // e.g. 403 missing proper authorization (app token instead of
                            // broadcaster user token): don't spin reconnecting.
                            Console.WriteLine("[channelpoints] all subscriptions rejected; backing off 60s (is COLONYCAST_TWITCH_USER_TOKEN set with channel:read:redemptions?)");
                            try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "unauthorized", CancellationToken.None).ConfigureAwait(false); } catch { }
                            return (60, (string?)null);
                        }
                    }
                    break;
                }
                case "session_keepalive":
                    break; // liveness only; lastMessageUtc refreshed above
                case "session_reconnect":
                    if (root.TryGetProperty("payload", out var rp) && rp.TryGetProperty("session", out var rs)
                        && rs.TryGetProperty("reconnect_url", out var ru)) reconnectTo = ru.GetString();
                    Console.WriteLine("[channelpoints] session_reconnect requested; switching session");
                    try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "reconnect", CancellationToken.None).ConfigureAwait(false); } catch { }
                    break;
                case "notification":
                    HandleNotification(root);
                    break;
                case "revocation":
                    Console.WriteLine($"[channelpoints] subscription revoked: {text[..Math.Min(300, text.Length)]}");
                    break;
                default:
                    Console.WriteLine($"[channelpoints] unknown message_type '{msgType}'");
                    break;
            }
            if (reconnectTo != null)
                return (1, reconnectTo); // next round connects to the Twitch-provided URL
        }
        _ = lastMessageUtc;
        return (welcomed ? 1 : Math.Min(backoffSec * 2, 30), (string?)null);
    }

    private void HandleNotification(JsonElement root)
    {
        try
        {
            var payload = root.GetProperty("payload");
            string subType = payload.TryGetProperty("subscription", out var sub) && sub.TryGetProperty("type", out var st)
                ? st.GetString() ?? "" : "";
            if (subType != "channel.channel_points_custom_reward_redemption.add") return;
            var ev = payload.GetProperty("event");
            string? redemptionId = ev.TryGetProperty("id", out var rid) ? rid.GetString() : null;
            string? broadcasterId = ev.TryGetProperty("broadcaster_user_id", out var bid) ? bid.GetString() : null;
            if (string.IsNullOrEmpty(broadcasterId)) return;
            if (!string.IsNullOrEmpty(redemptionId))
            {
                lock (_lock)
                {
                    if (!_seenRedemptions.Add(redemptionId)) return; // redelivery after reconnect
                    if (_seenRedemptions.Count > 5000) _seenRedemptions.Clear();
                }
            }
            string? userId = ev.TryGetProperty("user_id", out var uid) ? uid.GetString() : null;
            string? userLogin = ev.TryGetProperty("user_login", out var ul) ? ul.GetString() : null;
            string? userName = ev.TryGetProperty("user_name", out var un) ? un.GetString() : null;
            string? rewardId = null, title = null;
            if (ev.TryGetProperty("reward", out var reward))
            {
                rewardId = reward.TryGetProperty("id", out var rwid) ? rwid.GetString() : null;
                title = reward.TryGetProperty("title", out var rt) ? rt.GetString() : null;
            }
            var (ok, message, actionHash) = _store.Channel(broadcasterId)
                .TryRedeemChannelPoints(rewardId, title, userId, userLogin, userName);
            if (ok)
            {
                Console.WriteLine($"[channelpoints] redeemed reward '{title}' ({rewardId}) by {userName ?? userLogin ?? userId} -> {actionHash}");
                _publish?.Invoke(broadcasterId, new { type = "channel_points_purchase", actionHash, title, rewardId });
            }
            else
            {
                Console.WriteLine($"[channelpoints] redemption ignored ({message}): reward '{title}' ({rewardId}) on channel {broadcasterId}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[channelpoints] notification handling failed: {ex.Message}");
        }
    }

    private async Task<bool> SubscribeAsync(string channelId, string sessionId)
    {
        string? token = await GetTokenForChannelAsync(channelId).ConfigureAwait(false);
        if (token == null)
        {
            Console.WriteLine($"[channelpoints] no token for channel {channelId}; skipping subscription (connect via Live Config)");
            return false;
        }
        var body = JsonSerializer.Serialize(new
        {
            type = "channel.channel_points_custom_reward_redemption.add",
            version = "1",
            condition = new { broadcaster_user_id = channelId },
            transport = new { method = "websocket", session_id = sessionId }
        });
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.twitch.tv/helix/eventsub/subscriptions");
        req.Headers.Add("Client-Id", _clientId);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var resp = await Http.SendAsync(req).ConfigureAwait(false);
        string detail = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (resp.IsSuccessStatusCode)
        {
            Console.WriteLine($"[channelpoints] subscribed channel {channelId}");
            return true;
        }
        Console.WriteLine($"[channelpoints] subscribe failed for {channelId}: {(int)resp.StatusCode} {detail[..Math.Min(300, detail.Length)]}");
        return false;
    }

    // Token source priority: legacy global env token (dev only), else the
    // per-channel DB token, refreshed via its refresh_token when near expiry.
    private async Task<string?> GetTokenForChannelAsync(string channelId)
    {
        if (_userToken != null) return _userToken;
        var tok = _store.GetChannelToken(channelId);
        if (tok == null) return null;
        if (tok.ExpiresAtUtc > DateTime.UtcNow.AddMinutes(1)) return tok.AccessToken;
        if (string.IsNullOrEmpty(tok.RefreshToken) || _clientId == null || _clientSecret == null) return tok.AccessToken;
        try
        {
            using var form = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("client_id", _clientId),
                new KeyValuePair<string, string>("client_secret", _clientSecret),
                new KeyValuePair<string, string>("grant_type", "refresh_token"),
                new KeyValuePair<string, string>("refresh_token", tok.RefreshToken)
            });
            using var resp = await Http.PostAsync("https://id.twitch.tv/oauth2/token", form).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                Console.WriteLine($"[channelpoints] token refresh failed for {channelId}: {(int)resp.StatusCode}");
                return tok.AccessToken;
            }
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
            var root = doc.RootElement;
            string access = root.TryGetProperty("access_token", out var at) ? at.GetString() ?? "" : "";
            if (string.IsNullOrEmpty(access)) return tok.AccessToken;
            string refresh = root.TryGetProperty("refresh_token", out var rf) ? rf.GetString() ?? tok.RefreshToken : tok.RefreshToken;
            string scope = root.TryGetProperty("scope", out var sc) ? string.Join(" ", sc.EnumerateArray().Select(x => x.GetString())) : tok.Scope;
            int expiresIn = root.TryGetProperty("expires_in", out var ex) ? ex.GetInt32() : 3600;
            _store.SaveChannelToken(channelId, access, refresh, scope, DateTime.UtcNow.AddSeconds(Math.Max(60, expiresIn)));
            Console.WriteLine($"[channelpoints] refreshed token for {channelId}");
            return access;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[channelpoints] token refresh error for {channelId}: {ex.Message}");
            return tok.AccessToken;
        }
    }

    private static async Task<string> ReadMessageAsync(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, token).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
                throw new IOException("websocket closed by server");
            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage) break;
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
