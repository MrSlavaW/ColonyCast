using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Verse;
using ColonyCast.API;
using ColonyCast.Settings;

namespace ColonyCast
{
    // HTTP transport for the ColonyCast backend contract.
    // Replaces the legacy RestSharp 106 client with HttpClient + System.Text.Json.
    // All public signatures are kept identical to the upstream mod; behaviour on
    // transport failure changed: methods log a (throttled) warning and return an
    // empty/default result instead of throwing into the game loop (fixes the
    // "poll logs two errors while the server is unreachable" bug, upstream #61).
    public static class ColonyCastAPI
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            IncludeFields = true,
            PropertyNameCaseInsensitive = true
        };

        private static HttpClient client;
        private static string baseUrl;
        private static DateTime lastPollWarningUtc = DateTime.MinValue;

        private static string CurrentBaseUrl()
        {
            string url = ColonyCastSettings.serverUrl;
            if (string.IsNullOrEmpty(url)) url = ColonyCastSettings.BASE_URL;
            if (!url.EndsWith("/")) url += "/";
            return url;
        }

        private static HttpClient Client()
        {
            string url = CurrentBaseUrl();
            if (client == null || baseUrl != url)
            {
                client?.Dispose();
                client = new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(20) };
                baseUrl = url;
            }
            return client;
        }

        public static void ChangeBaseURL(string newBaseUrl)
        {
            ColonyCastSettings.serverUrl = newBaseUrl;
            client?.Dispose();
            client = null;
            Log.Warning("ColonyCastAPI baseurl changed to " + newBaseUrl);
        }

        private static StringContent JsonBody(object payload)
        {
            return new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json");
        }

        private static HttpRequestMessage AuthedRequest(HttpMethod method, string path)
        {
            var request = new HttpRequestMessage(method, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ColonyCastSettings.token);
            return request;
        }

        private static void WarnPollFailed(string what, Exception ex = null)
        {
            if (DateTime.UtcNow - lastPollWarningUtc < TimeSpan.FromMinutes(5)) return;
            lastPollWarningUtc = DateTime.UtcNow;
            Log.Warning($"ColonyCast: {what} failed{(ex != null ? ": " + ex.Message : "")}. Will retry on the next poll.");
        }

        private static async Task<T> SendJsonAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken = default(CancellationToken)) where T : class
        {
            using (var response = await Client().SendAsync(request, cancellationToken).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode) return null;
                string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(body)) return null;
                return JsonSerializer.Deserialize<T>(body, JsonOptions);
            }
        }

        private static async Task<bool> SendAsync(HttpRequestMessage request)
        {
            using (var response = await Client().SendAsync(request).ConfigureAwait(false))
            {
                return response.IsSuccessStatusCode;
            }
        }

        // Synchronous wrappers: the game calls these from the main thread / static init.
        private static T Run<T>(Func<Task<T>> work)
        {
            try { return work().GetAwaiter().GetResult(); }
            catch (Exception e) { Log.Warning("ColonyCastAPI request failed: " + e.Message); return default(T); }
        }

        private static bool Run(Func<Task<bool>> work)
        {
            try { return work().GetAwaiter().GetResult(); }
            catch (Exception e) { Log.Warning("ColonyCastAPI request failed: " + e.Message); return false; }
        }

        public static bool AuthSecret(string secret, out string response, string colonyId = null)
        {
            string capturedToken = null;
            bool ok = Run(async () =>
            {
                var payload = new AuthMod();
                payload.secret = secret;
                payload.colonyId = colonyId;
                using (var request = new HttpRequestMessage(HttpMethod.Post, "auth/mod"))
                {
                    request.Content = JsonBody(payload);
                    var data = await SendJsonAsync<AuthModResponse>(request).ConfigureAwait(false);
                    if (data == null || string.IsNullOrEmpty(data.token)) return false;
                    capturedToken = data.token;
                    return true;
                }
            });
            response = capturedToken;
            if (!ok)
            {
                ColonyCastSettings.initialiseSuccessful = false;
                Log.Warning("Failed to connect to ColonyCast server. Is the server URL and secret correct?");
                Log.Warning($"URL from Settings: {CurrentBaseUrl()}");
                response = null;
                return false;
            }
            Log.Message("Successfully authenticated with server!");
            return true;
        }

        public static void PostValidCommands(ValidCommandPayloadGenerator commandPayloadGenerator)
        {
            try
            {
                bool allOk = true;
                while (commandPayloadGenerator.isThereAnotherChunk())
                {
                    ValidCommandListPostPayload payloadChunk = commandPayloadGenerator.getNextChunk();
                    foreach (var command in payloadChunk.validCommands)
                    {
                        if (string.IsNullOrEmpty(command.description))
                        {
                            command.description = "description missing";
                            Log.Warning($"Description missing for {command.name}");
                        }
                    }
                    bool chunkOk = Run(async () =>
                    {
                        using (var request = AuthedRequest(HttpMethod.Post, "command/valid"))
                        {
                            request.Content = JsonBody(payloadChunk);
                            return await SendAsync(request).ConfigureAwait(false);
                        }
                    });
                    if (!chunkOk)
                    {
                        ColonyCastSettings.initialiseSuccessful = false;
                        Log.Error("Failed to provide valid commands to server.");
                        allOk = false;
                        break;
                    }
                }
                if (!allOk) return;

                var options = GetValidCommands();
                ColonyCastSettings.initialiseSuccessful = true;

                // Local-first prices: user config wins over server values, merged
                // onto the current catalogue and pushed back to the server.
                // First run (no local copy): adopt the server's current values.
                List<CommandOption> merged = options;
                if (ColonyCastSettings.storedOptions != null && ColonyCastSettings.storedOptions.Count > 0)
                {
                    var byHash = new Dictionary<string, CommandOption>();
                    foreach (var s in ColonyCastSettings.storedOptions)
                    {
                        if (!string.IsNullOrEmpty(s.actionHash) && !byHash.ContainsKey(s.actionHash))
                            byHash[s.actionHash] = s;
                    }
                    merged = options.Select(o =>
                        byHash.TryGetValue(o.actionHash, out var local) ? (CommandOption)local.Clone() : o).ToList();
                    PostUpdatedCommandOptions(new CommandOptionList { commandOptions = merged });
                    Log.Message("ColonyCast: pushed locally stored prices/cooldowns to server.");
                }
                ColonyCastSettings.storedOptions = merged.Select(o => (CommandOption)o.Clone()).ToList();

                CommandOptionList commandOptionList = new CommandOptionList();
                commandOptionList.commandOptions = merged;
                CommandOptionListController.commandOptionList = commandOptionList;
                Log.Message($"Provided a total of {commandOptionList.commandOptions.Count} valid commands to the server");
            }
            catch (Exception e)
            {
                Log.Error($"Failed to provide valid commands to server. {e.Message}");
            }
        }

        public static void PostUpdatedCommandOptions(CommandOptionList updatedCommandOptionList)
        {
            bool ok = Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Post, "command/options"))
                {
                    request.Content = JsonBody(updatedCommandOptionList);
                    return await SendAsync(request).ConfigureAwait(false);
                }
            });
            Log.Message(ok ? "Updated command options to server" : "Failed to update command options to server");
            if (!ok) return;

            // Persist locally (user config) as the source of truth for next startup.
            if (ColonyCastSettings.storedOptions == null)
                ColonyCastSettings.storedOptions = new List<CommandOption>();
            var byHash = new Dictionary<string, CommandOption>();
            foreach (var s in ColonyCastSettings.storedOptions)
            {
                if (!string.IsNullOrEmpty(s.actionHash) && !byHash.ContainsKey(s.actionHash))
                    byHash[s.actionHash] = s;
            }
            foreach (var o in updatedCommandOptionList.commandOptions)
            {
                if (string.IsNullOrEmpty(o.actionHash)) continue;
                byHash[o.actionHash] = (CommandOption)o.Clone();
            }
            ColonyCastSettings.storedOptions = byHash.Values.ToList();
        }

        public static List<CommandOption> GetValidCommands()
        {
            var result = Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Get, "command/valid"))
                {
                    var data = await SendJsonAsync<ValidCommandGetResponse>(request).ConfigureAwait(false);
                    return data?.commands;
                }
            });
            if (result == null)
            {
                Log.Warning("Failed to get valid commands from server.");
                return new List<CommandOption>();
            }
            return result;
        }

        public static List<Command> GetCommands()
        {
            List<Command> commands = Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Get, "command/list"))
                {
                    var data = await SendJsonAsync<CommandList>(request).ConfigureAwait(false);
                    return data?.commands;
                }
            });
            if (commands == null)
            {
                // Server unreachable / bad response: stay quiet (throttled) and try next poll.
                WarnPollFailed("command poll");
                return new List<Command>();
            }
            if (commands.Count > 0)
            {
                DeleteCommands(commands.Count);
            }
            return commands;
        }

        // Acknowledges fetched commands. If this fails the commands are redelivered next poll.
        private static void DeleteCommands(int number)
        {
            if (number <= 0) return;
            bool ok = Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Delete, $"command/list?toDelete={number}"))
                {
                    return await SendAsync(request).ConfigureAwait(false);
                }
            });
            if (!ok) Log.Warning($"Failed to acknowledge {number} commands; they will be redelivered.");
        }

        public static ColonistListResponse SyncColonists(List<ColonistRosterEntry> entries, string colonyId, string colonyName, bool adoptBalances, List<BalanceSnapshotEntry> balances)
        {
            return Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Post, "colonists/sync"))
                {
                    request.Content = JsonBody(new ColonistSyncRequest
                    {
                        colonists = entries,
                        colonyId = colonyId,
                        colonyName = colonyName,
                        adoptBalances = adoptBalances,
                        balances = balances
                    });
                    return await SendJsonAsync<ColonistListResponse>(request).ConfigureAwait(false);
                }
            });
        }

        // Balances-only fetch used right before the game writes the save, so the
        // persisted snapshot is fresh. Hard timeout: a dead server must never
        // block saving for long. Returns null on any failure (caller keeps old data).
        public static List<BalanceSnapshotEntry> GetBalances(string colonyId, TimeSpan timeout)
        {
            var resp = Run(async () =>
            {
                using (var cts = new CancellationTokenSource(timeout))
                using (var request = AuthedRequest(HttpMethod.Get, "colonists/balances?colonyId=" + Uri.EscapeDataString(colonyId ?? "")))
                {
                    return await SendJsonAsync<ColonistListResponse>(request, cts.Token).ConfigureAwait(false);
                }
            });
            return resp?.balances;
        }

        public static bool BindColonist(string thingId, string userId, string opaqueId, string displayName)
        {
            return Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Post, "colonists/bind"))
                {
                    request.Content = JsonBody(new ColonistBindRequest
                    {
                        thingId = thingId,
                        userId = userId,
                        opaqueId = opaqueId,
                        displayName = displayName,
                        source = "auto"
                    });
                    return await SendAsync(request).ConfigureAwait(false);
                }
            });
        }

        // Manual bind by typed Twitch login; server resolves login -> user_id.
        public static bool ResetPurchaseLimits()
        {
            bool ok = Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Post, "mod/purchase-limit/reset"))
                {
                    return await SendAsync(request).ConfigureAwait(false);
                }
            });
            if (!ok) Log.Warning("ColonyCast: failed to reset purchase limits on server.");
            return ok;
        }

        public static bool RefundSilver(string buyerKey, int amount, int itemCount = 0)
        {
            return Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Post, "mod/refund"))
                {
                    request.Content = JsonBody(new RefundRequest { buyerKey = buyerKey, amount = amount, itemCount = itemCount });
                    return await SendAsync(request).ConfigureAwait(false);
                }
            });
        }

        public static ColonistRow BindByLogin(string thingId, string login)
        {
            var resp = Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Post, "colonists/bind-by-login"))
                {
                    request.Content = JsonBody(new BindByLoginRequest { thingId = thingId, login = login });
                    return await SendJsonAsync<ColonistRowResponse>(request).ConfigureAwait(false);
                }
            });
            return resp?.colonist;
        }

        public static bool UnbindColonist(string thingId)
        {
            return Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Post, "colonists/unbind"))
                {
                    request.Content = JsonBody(new ColonistThingRequest { thingId = thingId });
                    return await SendAsync(request).ConfigureAwait(false);
                }
            });
        }

        public static ColonistRow ArchiveColonist(string thingId)
        {
            var resp = Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Post, "colonists/archive"))
                {
                    request.Content = JsonBody(new ColonistThingRequest { thingId = thingId });
                    return await SendJsonAsync<ColonistRowResponse>(request).ConfigureAwait(false);
                }
            });
            return resp?.colonist;
        }

        public static List<ViewerEntry> GetViewers()
        {
            var resp = Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Get, "colonists/viewers"))
                {
                    return await SendJsonAsync<ViewersResponse>(request).ConfigureAwait(false);
                }
            });
            return resp?.viewers;
        }

        public static bool CreateRaffle(string thingId, int durationSeconds)
        {
            return Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Post, "raffles"))
                {
                    request.Content = JsonBody(new CreateRaffleRequest { thingId = thingId, durationSeconds = durationSeconds });
                    return await SendAsync(request).ConfigureAwait(false);
                }
            });
        }

        public static void UpdateWorld(string world)
        {
            bool ok = Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Post, "mod/world"))
                {
                    request.Content = JsonBody(new PostWorld { world = world });
                    return await SendAsync(request).ConfigureAwait(false);
                }
            });
            if (!ok) Log.Warning("Failed to provide world info to server.");
        }

        public static void GetConfig()
        {
            var config = Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Get, "loyalty/config"))
                {
                    return await SendJsonAsync<Config>(request).ConfigureAwait(false);
                }
            });
            if (config != null)
            {
                ColonyCastSettings.silverAwardPoints = config.silverAwardPoints;
                ColonyCastSettings.purchaseLimit = config.purchaseLimit;
                if (!string.IsNullOrEmpty(config.purchaseLimitMode)) ColonyCastSettings.purchaseLimitMode = config.purchaseLimitMode;
                ColonyCastSettings.purchaseBaseLimit = config.purchaseBaseLimit;
                if (!string.IsNullOrEmpty(config.purchaseStreamStartMode)) ColonyCastSettings.purchaseStreamStartMode = config.purchaseStreamStartMode;
            }
            else
            {
                Log.Warning("Failed to fetch loyalty config from server.");
            }
        }

        public static void PostConfig()
        {
            bool ok = Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Post, "loyalty/config"))
                {
                    request.Content = JsonBody(new Config { silverAwardPoints = ColonyCastSettings.silverAwardPoints, purchaseLimit = ColonyCastSettings.purchaseLimit, purchaseLimitMode = ColonyCastSettings.purchaseLimitMode, purchaseBaseLimit = ColonyCastSettings.purchaseBaseLimit, purchaseStreamStartMode = ColonyCastSettings.purchaseStreamStartMode });
                    return await SendAsync(request).ConfigureAwait(false);
                }
            });
            if (!ok) Log.Warning("Failed to provide Loyalty Config to server.");
        }

        public static ChannelPointsStatusResponse GetChannelPointsStatus()
        {
            return Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Get, "mod/channel-points/status"))
                {
                    return await SendJsonAsync<ChannelPointsStatusResponse>(request).ConfigureAwait(false);
                }
            });
        }

        public static ChannelPointRewardResponse UpsertChannelPointReward(string rewardId, string actionHash, string title, string prompt, int cost, bool isEnabled)
        {
            return Run(async () =>
            {
                using (var request = AuthedRequest(HttpMethod.Post, "mod/channel-points/reward"))
                {
                    request.Content = JsonBody(new ChannelPointRewardPayload
                    {
                        rewardId = rewardId,
                        actionHash = actionHash,
                        title = title,
                        prompt = prompt,
                        cost = cost,
                        isEnabled = isEnabled
                    });
                    return await SendJsonAsync<ChannelPointRewardResponse>(request).ConfigureAwait(false);
                }
            });
        }

        public static bool DeleteChannelPointReward(string rewardId, string title)
        {
            return Run(async () =>
            {
                string q = $"mod/channel-points/reward?rewardId={Uri.EscapeDataString(rewardId ?? "")}&title={Uri.EscapeDataString(title ?? "")}";
                using (var request = AuthedRequest(HttpMethod.Delete, q))
                {
                    return await SendAsync(request).ConfigureAwait(false);
                }
            });
        }

        public static bool GrantViewerSilver(string buyerKey, int amount)
        {
            if (string.IsNullOrEmpty(buyerKey) || amount <= 0) return false;
            return RefundSilver(buyerKey, amount, 0);
        }
    }

    public class ChannelPointsStatusResponse
    {
        public bool connected { get; set; }
        public bool hasManageScope { get; set; }
        public bool eventsubEnabled { get; set; }
    }

    public class ChannelPointRewardPayload
    {
        public string rewardId { get; set; }
        public string actionHash { get; set; }
        public string title { get; set; }
        public string prompt { get; set; }
        public int cost { get; set; }
        public bool isEnabled { get; set; }
    }

    public class ChannelPointRewardResponse
    {
        public string rewardId { get; set; }
        public int cost { get; set; }
        public bool isEnabled { get; set; }
    }
}
