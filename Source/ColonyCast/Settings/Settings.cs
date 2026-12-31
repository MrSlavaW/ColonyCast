using System;
using System.Collections.Generic;
using ColonyCast.API;
using ColonyCast.Settings;
using RimWorld;
using UnityEngine;
using Verse;

namespace ColonyCast
{
    public class ColonyCastSettings : ModSettings
    {
        public static string[] validCommands;

#if DEBUG
        public static string BASE_URL = "http://localhost:8080/";
#else
        // Production bridge via Tailscale Funnel (bypasses direct Oracle IP throttling/blocks).
        public static string BASE_URL = "https://oracle-vps.tail116b91.ts.net/";
#endif

        public static string secret = "";
        public static string serverUrl = BASE_URL;
        public static string token = "";
        public static bool initialiseSuccessful = false;

        bool showSecret = false;
        string silverBuffer;
        string limitBuffer;
        string baseLimitBuffer;
        int grantSilverAmount = 500;
        string grantSilverBuffer;
        string grantViewerKey = "";
        string grantViewerLabel = "";

        public static int silverAwardPoints = -1;

        // Quota model: purchaseLimit = refill per 10 minutes (0 = no refill).
        // Limit is disabled ONLY when purchaseLimitMode == "off".
        // Mode: "items" counts every unit, "drop" counts one per purchase, "off" disables limit.
        public static int purchaseLimit = 0;
        public static string purchaseLimitMode = "items";
        public static int purchaseBaseLimit = 5;
        public static string purchaseStreamStartMode = "reset"; // reset | keep | add

        // Local-first catalogue prices/cooldowns: persisted in user config and
        // pushed to the server on startup.
        public static List<CommandOption> storedOptions;

        // Streamer-created combo/scaled events (Phase 1+ Custom Events Builder).
        public static List<CustomEvents.CustomEventDef> customEvents = new List<CustomEvents.CustomEventDef>();

        public override void ExposeData()
        {
            base.ExposeData();

            Scribe_Values.Look<string>(ref secret, "secret", "", true);
            Scribe_Values.Look<string>(ref serverUrl, "serverUrl", BASE_URL, true);
            Scribe_Values.Look(ref silverAwardPoints, "silverAwardPoints");
            Scribe_Values.Look(ref purchaseLimit, "purchaseLimit", 0);
            Scribe_Values.Look(ref purchaseLimitMode, "purchaseLimitMode", "items");
            Scribe_Values.Look(ref purchaseBaseLimit, "purchaseBaseLimit", 5);
            Scribe_Values.Look(ref purchaseStreamStartMode, "purchaseStreamStartMode", "reset");
            Scribe_Collections.Look(ref storedOptions, "commandOptions", LookMode.Deep);
            if (storedOptions == null) storedOptions = new List<CommandOption>();
            Scribe_Collections.Look(ref customEvents, "customEvents", LookMode.Deep);
            if (customEvents == null) customEvents = new List<CustomEvents.CustomEventDef>();

        }

        private static string NormalizeViewerId(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw.Trim();
            if (s.StartsWith("u:", StringComparison.OrdinalIgnoreCase) || s.StartsWith("o:", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(2);
            if (s.Length > 1 && (s[0] == 'U' || s[0] == 'u'))
            {
                bool allDigits = true;
                for (int i = 1; i < s.Length; i++) if (!char.IsDigit(s[i])) { allDigits = false; break; }
                if (allDigits) s = s.Substring(1);
            }
            return s;
        }

        // Single aligned layout used both on the RimWorld Mod settings page and
        // inside the ColonyCast tab window (gear button). Origin-relative.
        public void DoWindowContents(Rect rect)
        {
            float labelW = 170f;
            float gap = 10f;
            float fieldX = rect.x + labelW + gap;
            float urlW = Mathf.Clamp(rect.width - labelW - gap - 8f, 200f, 430f);

            float y = rect.y + 6f;

            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(rect.x, y, rect.width, 26f), "Connection");
            Text.Font = GameFont.Small;
            y += 34f;

            // Status + connect/reconnect on one row
            Widgets.Label(new Rect(rect.x, y, labelW, 24f), "Status:");
            Widgets.Label(new Rect(fieldX, y, 130f, 24f),
                initialiseSuccessful ? "<color=green>Connected!</color>" : "<color=red>Disconnected</color>");
            if (Widgets.ButtonText(new Rect(fieldX + 140f, y - 2f, 130f, 26f),
                    initialiseSuccessful ? "Reconnect" : "Connect"))
            {
                ServerInitialise.Init();
            }
            y += 34f;

            // Secret value + warning on the same row
            Widgets.Label(new Rect(rect.x, y, labelW, 24f), "Secret:");
            var secretRect = new Rect(fieldX, y, 260f, 26f);
            if (showSecret)
            {
                secret = Widgets.TextField(secretRect, secret);
            }
            else
            {
                Widgets.Label(secretRect, new string('*', secret.Length));
            }
            Widgets.Label(new Rect(fieldX + 270f, y, 340f, 24f),
                "<color=red>Warning: Do not show your secret on stream!</color>");
            y += 30f;

            // Secret actions under the field
            if (Widgets.ButtonText(new Rect(fieldX, y - 2f, 80f, 26f), showSecret ? "Hide" : "Show"))
            {
                showSecret = !showSecret;
            }
            if (Widgets.ButtonText(new Rect(fieldX + 88f, y - 2f, 170f, 26f), "Paste from Clipboard"))
            {
                secret = GUIUtility.systemCopyBuffer;
            }
            y += 36f;

            // Server URL
            Widgets.Label(new Rect(rect.x, y, labelW, 24f), "Server URL:");
            string newUrl = Widgets.TextField(new Rect(fieldX, y, urlW, 26f), serverUrl);
            if (newUrl != serverUrl)
            {
                serverUrl = newUrl;
                ColonyCastAPI.ChangeBaseURL(serverUrl);
            }
            y += 44f;

            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(rect.x, y, rect.width, 26f), "Loyalty Store");
            Text.Font = GameFont.Small;
            y += 34f;

            if (CommandOptionListController.commandOptionList != null)
            {
                Widgets.Label(new Rect(rect.x, y, labelW, 24f), "Store items:");
                if (Widgets.ButtonText(new Rect(fieldX, y - 2f, 150f, 26f), "Items"))
                {
                    var window = new CommandOptionSettings();
                    Find.WindowStack.TryRemove(window.GetType());
                    Find.WindowStack.Add(window);
                }
                if (Widgets.ButtonText(new Rect(fieldX + 160f, y - 2f, 130f, 26f), "Reset prices"))
                {
                    var window = new ResetCommandOptionsModal();
                    Find.WindowStack.TryRemove(window.GetType());
                    Find.WindowStack.Add(window);
                }
                if (Widgets.ButtonText(new Rect(fieldX + 300f, y - 2f, 140f, 26f), "Custom events"))
                {
                    var window = new CustomEvents.CustomEventsWindow();
                    Find.WindowStack.TryRemove(window.GetType());
                    Find.WindowStack.Add(window);
                }
            }
            else
            {
                Widgets.Label(new Rect(fieldX, y, 460f, 24f),
                    "Cannot edit items without proper connection to ColonyCast Servers");
            }
            y += 34f;

            // Silver accrual: amount per 5 minutes (0 = off)
            Widgets.Label(new Rect(rect.x, y, labelW, 24f), "Silver per 5 minutes:");
            if (silverBuffer == null) silverBuffer = silverAwardPoints.ToString();
            Widgets.TextFieldNumeric(new Rect(fieldX, y, 80f, 26f), ref silverAwardPoints, ref silverBuffer);
            if (Widgets.ButtonText(new Rect(fieldX + 90f, y - 2f, 170f, 26f), "Update on Server"))
            {
                ColonyCastAPI.PostConfig();
            }
            y += 34f;

            // Quick manual silver grant to a known viewer
            Widgets.Label(new Rect(rect.x, y, labelW, 24f), "Grant silver:");
            string pickViewerText = string.IsNullOrEmpty(grantViewerLabel) ? "Pick viewer..." : grantViewerLabel;
            if (Widgets.ButtonText(new Rect(fieldX, y - 2f, 190f, 26f), pickViewerText))
            {
                var opts = new List<FloatMenuOption>();
                var seenNorm = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var reg = ColonistRegistryComponent.Get();
                var viewerOptions = new List<FloatMenuOption>();
                if (reg?.bindings != null)
                {
                    foreach (var b in reg.bindings.Values)
                    {
                        string key = !string.IsNullOrEmpty(b.opaqueId) ? b.opaqueId : (!string.IsNullOrEmpty(b.userId) ? "U" + b.userId : "");
                        if (string.IsNullOrEmpty(key) || !seenNorm.Add(NormalizeViewerId(key))) continue;
                        string label = !string.IsNullOrEmpty(b.displayName) ? $"{b.displayName} ({key})" : key;
                        viewerOptions.Add(new FloatMenuOption(label, () => { grantViewerKey = key; grantViewerLabel = label; }));
                    }
                }
                if (reg?.balances != null)
                {
                    foreach (var kv in reg.balances)
                    {
                        if (string.IsNullOrEmpty(kv.Key) || !seenNorm.Add(NormalizeViewerId(kv.Key))) continue;
                        string label = $"{kv.Key} ({kv.Value} ag)";
                        string capKey = kv.Key;
                        viewerOptions.Add(new FloatMenuOption(label, () => { grantViewerKey = capKey; grantViewerLabel = label; }));
                    }
                }
                var known = ColonyCastAPI.GetViewers();
                if (known != null)
                {
                    foreach (var v in known)
                    {
                        string key = !string.IsNullOrEmpty(v.opaqueId) ? v.opaqueId : (!string.IsNullOrEmpty(v.userId) ? "U" + v.userId : "");
                        if (string.IsNullOrEmpty(key) || !seenNorm.Add(NormalizeViewerId(key))) continue;
                        string label = !string.IsNullOrEmpty(v.displayName) ? $"{v.displayName} ({key})" : key;
                        string capKey = key;
                        viewerOptions.Add(new FloatMenuOption(label, () => { grantViewerKey = capKey; grantViewerLabel = label; }));
                    }
                }
                if (seenNorm.Count > 0)
                    opts.Add(new FloatMenuOption($"All viewers ({seenNorm.Count})", () => { grantViewerKey = "__ALL__"; grantViewerLabel = $"All viewers ({seenNorm.Count})"; }));
                opts.AddRange(viewerOptions);
                if (opts.Count == 0)
                    opts.Add(new FloatMenuOption("No viewers synced yet", null));
                Find.WindowStack.Add(new FloatMenu(opts));
            }
            if (grantSilverBuffer == null) grantSilverBuffer = grantSilverAmount.ToString();
            Widgets.TextFieldNumeric(new Rect(fieldX + 200f, y, 80f, 26f), ref grantSilverAmount, ref grantSilverBuffer, 1);
            if (Widgets.ButtonText(new Rect(fieldX + 290f, y - 2f, 100f, 26f), "Grant"))
            {
                if (grantSilverAmount > 0 && grantViewerKey == "__ALL__")
                {
                    var uniqueTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var reg = ColonistRegistryComponent.Get();
                    if (reg?.bindings != null)
                        foreach (var b in reg.bindings.Values)
                        {
                            string key = !string.IsNullOrEmpty(b.opaqueId) ? b.opaqueId : (!string.IsNullOrEmpty(b.userId) ? "U" + b.userId : "");
                            if (string.IsNullOrEmpty(key)) continue;
                            string norm = NormalizeViewerId(key);
                            if (!uniqueTargets.ContainsKey(norm)) uniqueTargets[norm] = key;
                        }
                    if (reg?.balances != null)
                        foreach (var kv in reg.balances)
                        {
                            if (string.IsNullOrEmpty(kv.Key)) continue;
                            string norm = NormalizeViewerId(kv.Key);
                            if (!uniqueTargets.ContainsKey(norm)) uniqueTargets[norm] = kv.Key;
                        }
                    var known = ColonyCastAPI.GetViewers();
                    if (known != null)
                        foreach (var v in known)
                        {
                            string key = !string.IsNullOrEmpty(v.opaqueId) ? v.opaqueId : (!string.IsNullOrEmpty(v.userId) ? "U" + v.userId : "");
                            if (string.IsNullOrEmpty(key)) continue;
                            string norm = NormalizeViewerId(key);
                            if (!uniqueTargets.ContainsKey(norm)) uniqueTargets[norm] = key;
                        }
                    int okCount = 0;
                    foreach (var key in uniqueTargets.Values)
                        if (ColonyCastAPI.GrantViewerSilver(key, grantSilverAmount)) okCount++;
                    Messages.Message($"Granted {grantSilverAmount} silver to {okCount}/{uniqueTargets.Count} viewers.", okCount > 0 ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.RejectInput, false);
                }
                else if (!string.IsNullOrEmpty(grantViewerKey) && grantSilverAmount > 0)
                {
                    bool ok = ColonyCastAPI.GrantViewerSilver(grantViewerKey, grantSilverAmount);
                    Messages.Message(ok ? $"Granted {grantSilverAmount} silver to {grantViewerLabel}." : "Failed to grant silver.", ok ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.RejectInput, false);
                }
            }
            y += 34f;

            // Purchase quota: refill per 10 min + mode toggle + base limit & stream-start rule
            Widgets.Label(new Rect(rect.x, y, labelW, 24f), "Quota refill (10 min):");
            if (limitBuffer == null) limitBuffer = purchaseLimit.ToString();
            Widgets.TextFieldNumeric(new Rect(fieldX, y, 80f, 26f), ref purchaseLimit, ref limitBuffer);
            if (Widgets.ButtonText(new Rect(fieldX + 90f, y - 2f, 170f, 26f), "Update on Server"))
            {
                ColonyCastAPI.PostConfig();
            }
            if (Widgets.ButtonText(new Rect(fieldX + 270f, y - 2f, 140f, 26f), "Reset limits"))
            {
                ColonyCastAPI.ResetPurchaseLimits();
            }
            y += 30f;
            Widgets.Label(new Rect(rect.x, y, labelW, 24f), "Base limit on reset:");
            if (baseLimitBuffer == null) baseLimitBuffer = purchaseBaseLimit.ToString();
            Widgets.TextFieldNumeric(new Rect(fieldX, y, 80f, 26f), ref purchaseBaseLimit, ref baseLimitBuffer);
            if (Widgets.ButtonText(new Rect(fieldX + 90f, y - 2f, 220f, 26f),
                    purchaseStreamStartMode == "keep" ? "Stream start: Keep" :
                    purchaseStreamStartMode == "add" ? "Stream start: Add base" : "Stream start: Reset to base"))
            {
                purchaseStreamStartMode = purchaseStreamStartMode == "reset" ? "keep" :
                                          purchaseStreamStartMode == "keep" ? "add" : "reset";
                ColonyCastAPI.PostConfig();
            }
            y += 30f;
            if (Widgets.ButtonText(new Rect(fieldX, y - 2f, 190f, 26f),
                    purchaseLimitMode == "drop" ? "Mode: per drop" :
                    purchaseLimitMode == "off" ? "Mode: OFF" : "Mode: per item"))
            {
                purchaseLimitMode = purchaseLimitMode == "items" ? "drop" :
                                    purchaseLimitMode == "drop" ? "off" : "items";
                ColonyCastAPI.PostConfig();
            }
            Widgets.Label(new Rect(fieldX + 200f, y, 460f, 24f),
                "Only Mode: OFF disables limits. 0 = no refill every 10 min.");
            y += 40f;

            Widgets.Label(new Rect(rect.x, y, labelW, 24f), "ColonyCast is open source:");
            if (Widgets.ButtonText(new Rect(fieldX, y - 2f, 180f, 26f), "GitHub repository"))
            {
                Application.OpenURL("https://github.com/MrSlavaW/ColonyCast");
            }
        }
    }
}
