using System.Text.RegularExpressions;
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

        public static int silverAwardPoints = -1;

        private static float defaultWidth = 200f;

        public override void ExposeData()
        {
            base.ExposeData();

            Scribe_Values.Look<string>(ref secret, "secret", "", true);
            Scribe_Values.Look<string>(ref serverUrl, "serverUrl", BASE_URL, true);
            Scribe_Values.Look(ref silverAwardPoints, "silverAwardPoints");

        }

        public void DoWindowContents(Rect rect)
        {
            // Origin-relative so the same content can render inside the
            // ColonyCast tab window as well as the Mod settings page.
            Rect accountLinkHeader = new Rect(rect.x, rect.y + 32f, rect.width, 64f);
            Widgets.Label(accountLinkHeader, "<size=32>Account Link</size>");

            Rect statusGroup = new Rect(rect.x, accountLinkHeader.y + accountLinkHeader.height + 10f, rect.width, 48f);

            GUI.BeginGroup(statusGroup);

            Rect statusLabel = new Rect(0, 0, defaultWidth, 24f);
            Rect connectionButton = new Rect(defaultWidth + WidgetRow.LabelGap, 24f, defaultWidth, 24f);
            Widgets.Label(statusLabel, "Status:");
            statusLabel.x += statusLabel.width + WidgetRow.LabelGap;
            if (initialiseSuccessful)
            {
                Widgets.Label(statusLabel, "<color=green>Connected!</color>");

                if (Widgets.ButtonText(connectionButton, "Reconnect"))
                {
                    ServerInitialise.Init();
                }
            }
            else
            {
                Widgets.Label(statusLabel, "<color=red>Disconnected</color>");

                if (Widgets.ButtonText(connectionButton, "Connect"))
                {
                    ServerInitialise.Init();
                }
            }

            GUI.EndGroup();

            Rect secretGroup = new Rect(rect.x, statusGroup.y + statusGroup.height + 20f, rect.width, 72f);

            GUI.BeginGroup(secretGroup);

            Rect secretLabel = new Rect(0, 0, defaultWidth, 24f);
            Rect pasteButton = new Rect(defaultWidth, 24f, defaultWidth, 24f);
            Rect warningLabel = new Rect(0, 48, 400f, 24f);

            Widgets.Label(secretLabel, "Secret:");
            secretLabel.x = secretLabel.width + WidgetRow.LabelGap;
            
            if (showSecret)
            {
                secret = Widgets.TextField(secretLabel, secret);
            }
            else
            {
                Widgets.Label(secretLabel, new string('*', secret.Length));
            }

            secretLabel.x += secretLabel.width + WidgetRow.LabelGap;
            if (!showSecret && Widgets.ButtonText(secretLabel, "Show"))
            {
                showSecret = true;
            }
            else if (Widgets.ButtonText(secretLabel, "Hide"))
            {
                showSecret = false;
            }

            if (Widgets.ButtonText(pasteButton, "Paste from Clipboard"))
            {
                secret = GUIUtility.systemCopyBuffer;
            }

            Widgets.Label(warningLabel, "<color=red>Warning: Do not show your secret on stream!</color>");

            GUI.EndGroup();

            Rect urlGroup = new Rect(rect.x, secretGroup.y + secretGroup.height + 10f, rect.width, 24f);
            GUI.BeginGroup(urlGroup);
            Rect urlLabel = new Rect(0, 0, defaultWidth, 24f);
            Widgets.Label(urlLabel, "Server URL:");
            urlLabel.x += urlLabel.width + WidgetRow.LabelGap;
            string newUrl = Widgets.TextField(urlLabel, serverUrl);
            if (newUrl != serverUrl)
            {
                serverUrl = newUrl;
                ColonyCastAPI.ChangeBaseURL(serverUrl);
            }
            GUI.EndGroup();

            Rect loyaltyStoreHeader = new Rect(rect.x, urlGroup.y + urlGroup.height + 10f, rect.width, 64f);
            Widgets.Label(loyaltyStoreHeader, "<size=32>Loyalty Settings</size>");

            Rect itemStoreGroup = new Rect(rect.x, loyaltyStoreHeader.y + loyaltyStoreHeader.height + 10f, rect.width, 24f);

            if (CommandOptionListController.commandOptionList != null)
            {
                GUI.BeginGroup(itemStoreGroup);

                Rect itemLabel = new Rect(0, 0, defaultWidth, 24f);
                Widgets.Label(itemLabel, "Loyalty Store Items:");

                itemLabel.x += itemLabel.width + WidgetRow.LabelGap;

                if (Widgets.ButtonText(itemLabel, "Items"))
                {
                    CommandOptionSettings window = new CommandOptionSettings();
                    Find.WindowStack.TryRemove(window.GetType());
                    Find.WindowStack.Add(window);
                }

                itemLabel.x += itemLabel.width + WidgetRow.LabelGap;
                if (Widgets.ButtonText(itemLabel, "Reset")) {
                    ResetCommandOptionsModal window = new ResetCommandOptionsModal();
                    Find.WindowStack.TryRemove(window.GetType());
                    Find.WindowStack.Add(window);
                }

                GUI.EndGroup();
            }
            else
            {
                Widgets.Label(itemStoreGroup, "Cannot edit items without proper connection to ColonyCast Servers");
            }

            Rect silversPerGroup = new Rect(rect.x, itemStoreGroup.y + itemStoreGroup.height + 10f, rect.width, 24f);
            GUI.BeginGroup(silversPerGroup);

            Rect silverLabel = new Rect(0, 0, defaultWidth, 24f);
            Widgets.Label(silverLabel, "Silver per 2 minutes:");

            silverLabel.x += silverLabel.width + WidgetRow.LabelGap;

            string silverAwardPointsBuffer = silverAwardPoints.ToString();
            Widgets.TextFieldNumeric(silverLabel, ref silverAwardPoints, ref silverAwardPointsBuffer);

            silverLabel.x += silverLabel.width + WidgetRow.LabelGap;

            if (Widgets.ButtonText(silverLabel, "Update on Server"))
            {
                ColonyCastAPI.PostConfig();
            }

            GUI.EndGroup();

            Rect AdditionalInfoGroup = new Rect(rect.x, silversPerGroup.y + 70f, rect.width, 50f);
            GUI.BeginGroup(AdditionalInfoGroup);

            Rect additionalInfoLabel = new Rect(0, 0, 2 * defaultWidth, 24f);
            Widgets.Label(additionalInfoLabel, "Did you know that the ColonyCast mod is now open source?");

            Rect githubLinkLabel = new Rect(2 * defaultWidth + 2 * WidgetRow.LabelGap, 0, defaultWidth, 24f);
            if(Widgets.ButtonText(githubLinkLabel, "Check it out here"))
            {
                Application.OpenURL("https://github.com/Better-Scenes/RimConnect-mod");
            }

            GUI.EndGroup();
        }
    }
}
