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

        // Units a viewer may buy per stream session; 0 = unlimited.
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
            // Secret field shrinks on narrow pages so Show/Paste stay on-row.
            float secretFieldW = Mathf.Clamp(rect.width - labelW - gap - 88f - 168f, 150f, 280f);
            float urlW = Mathf.Clamp(rect.width - labelW - gap - 8f, 200f, 360f);

            float y = rect.y + 6f;

            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(rect.x, y, rect.width, 26f), "Connection");
            Text.Font = GameFont.Small;
            y += 34f;

            // Status + connect/reconnect
            Widgets.Label(new Rect(rect.x, y, labelW, 24f), "Status:");
            Widgets.Label(new Rect(fieldX, y, 160f, 24f),
                initialiseSuccessful ? "<color=green>Connected!</color>" : "<color=red>Disconnected</color>");
            if (Widgets.ButtonText(new Rect(fieldX + 170f, y - 2f, 130f, 26f),
                    initialiseSuccessful ? "Reconnect" : "Connect"))
            {
                ServerInitialise.Init();
            }
            y += 34f;

            // Secret + show/hide + paste
            Widgets.Label(new Rect(rect.x, y, labelW, 24f), "Secret:");
            var secretRect = new Rect(fieldX, y, secretFieldW, 26f);
            if (showSecret)
            {
                secret = Widgets.TextField(secretRect, secret);
            }
            else
            {
                Widgets.Label(secretRect, new string('*', secret.Length));
            }
            float bx = fieldX + secretFieldW + gap;
            if (Widgets.ButtonText(new Rect(bx, y - 2f, 80f, 26f), showSecret ? "Hide" : "Show"))
            {
                showSecret = !showSecret;
            }
            bx += 88f;
            if (Widgets.ButtonText(new Rect(bx, y - 2f, 160f, 26f), "Paste from Clipboard"))
            {
                secret = GUIUtility.systemCopyBuffer;
            }
            y += 30f;
            Widgets.Label(new Rect(fieldX, y, 420f, 20f),
                "<color=red>Warning: Do not show your secret on stream!</color>");
            y += 32f;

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
                if (Widgets.ButtonText(new Rect(fieldX + 160f, y - 2f, 110f, 26f), "Reset prices"))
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

            Widgets.Label(new Rect(rect.x, y, labelW, 24f), "Silver per 10 minutes:");
            if (silverBuffer == null) silverBuffer = silverAwardPoints.ToString();
            Widgets.TextFieldNumeric(new Rect(fieldX, y, 80f, 26f), ref silverAwardPoints, ref silverBuffer);
            if (Widgets.ButtonText(new Rect(fieldX + 90f, y - 2f, 170f, 26f), "Update on Server"))
            {
                ColonyCastAPI.PostConfig();
            }
            y += 34f;

            Widgets.Label(new Rect(rect.x, y, labelW, 24f), "Purchase limit per stream:");
            if (limitBuffer == null) limitBuffer = purchaseLimit.ToString();
            Widgets.TextFieldNumeric(new Rect(fieldX, y, 80f, 26f), ref purchaseLimit, ref limitBuffer);
            if (Widgets.ButtonText(new Rect(fieldX + 90f, y - 2f, 170f, 26f), "Update on Server"))
            {
                ColonyCastAPI.PostConfig();
            }
            if (Widgets.ButtonText(new Rect(fieldX + 270f, y - 2f, 150f, 26f), "Reset limits"))
            {
                ColonyCastAPI.ResetPurchaseLimits();
            }
            if (Widgets.ButtonText(new Rect(fieldX + 430f, y - 2f, 190f, 26f),
                    purchaseLimitMode == "drop" ? "Mode: per drop" : "Mode: per item"))
            {
                purchaseLimitMode = purchaseLimitMode == "drop" ? "items" : "drop";
                ColonyCastAPI.PostConfig();
            }
            y += 28f;
            Widgets.Label(new Rect(fieldX, y, 640f, 20f), "Units per viewer per stream; 0 = unlimited. Resets on a new stream; refunds give units back.");
            y += 26f;

            Widgets.Label(new Rect(rect.x, y, 300f, 24f), "ColonyCast is open source:");
            if (Widgets.ButtonText(new Rect(rect.x + 310f, y - 2f, 180f, 26f), "GitHub repository"))
            {
                Application.OpenURL("https://github.com/Better-Scenes/RimConnect-mod");
            }
        }
    }
}
