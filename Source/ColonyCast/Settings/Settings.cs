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
        // Production bridge on the Oracle micro instance (see colonyserver deployment).
        public static string BASE_URL = "https://92-5-239-0.sslip.io:8443/";
#endif

        public static string secret = "";
        public static string serverUrl = BASE_URL;
        public static string token = "";
        public static bool initialiseSuccessful = false;

        bool showSecret = false;
        string silverBuffer;
        string limitBuffer;

        public static int silverAwardPoints = -1;

        // Units a viewer may buy per 10-minute window; 0 = unlimited.
        // Mode: "items" counts every unit, "drop" counts one per purchase.
        public static int purchaseLimit = 0;
        public static string purchaseLimitMode = "items";

        // Local-first catalogue prices/cooldowns: persisted in user config and
        // pushed to the server on startup.
        public static List<CommandOption> storedOptions;

        public override void ExposeData()
        {
            base.ExposeData();

            Scribe_Values.Look<string>(ref secret, "secret", "", true);
            Scribe_Values.Look<string>(ref serverUrl, "serverUrl", BASE_URL, true);
            Scribe_Values.Look(ref silverAwardPoints, "silverAwardPoints");
            Scribe_Values.Look(ref purchaseLimit, "purchaseLimit", 0);
            Scribe_Values.Look(ref purchaseLimitMode, "purchaseLimitMode", "items");
            Scribe_Collections.Look(ref storedOptions, "commandOptions", LookMode.Deep);
            if (storedOptions == null) storedOptions = new List<CommandOption>();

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

            // Purchase limit per 10-minute window + mode toggle on its own row
            Widgets.Label(new Rect(rect.x, y, labelW, 24f), "Purchase limit (10 min):");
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
            if (Widgets.ButtonText(new Rect(fieldX, y - 2f, 190f, 26f),
                    purchaseLimitMode == "drop" ? "Mode: per drop" : "Mode: per item"))
            {
                purchaseLimitMode = purchaseLimitMode == "drop" ? "items" : "drop";
                ColonyCastAPI.PostConfig();
            }
            Widgets.Label(new Rect(fieldX + 200f, y, 460f, 24f),
                "0 = unlimited. Resets every 10 minutes; refunds give units back.");
            y += 40f;

            Widgets.Label(new Rect(rect.x, y, labelW, 24f), "ColonyCast is open source:");
            if (Widgets.ButtonText(new Rect(fieldX, y - 2f, 180f, 26f), "GitHub repository"))
            {
                Application.OpenURL("https://github.com/Better-Scenes/RimConnect-mod");
            }
        }
    }
}
