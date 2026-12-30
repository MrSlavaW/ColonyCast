using UnityEngine;
using Verse;

namespace ColonyCast
{
    public class ColonyCastMod: Mod
    {
        ColonyCastSettings settings;


        public ColonyCastMod(ModContentPack content) : base(content)
        {
            this.settings = GetSettings<ColonyCastSettings>();
            // Migrate legacy default server URLs saved by older builds so streamers
            // never have to edit the address by hand after updating the mod.
            if (ColonyCastSettings.serverUrl != null &&
                (ColonyCastSettings.serverUrl.Contains("herokuapp.com")
                 || ColonyCastSettings.serverUrl == "http://92-5-239-0.sslip.io:8443/"
                 || ColonyCastSettings.serverUrl == "https://92-5-239-0.sslip.io:8443/"
                 || ColonyCastSettings.serverUrl == "https://92-5-239-0.sslip.io/"
#if !DEBUG
                 || ColonyCastSettings.serverUrl == "http://localhost:8080/"
#endif
                ))
            {
                ColonyCastSettings.serverUrl = ColonyCastSettings.BASE_URL;
                Log.Message($"ColonyCast: migrated legacy server URL to '{ColonyCastSettings.BASE_URL}'.");
            }
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            this.settings.DoWindowContents(inRect);
        }

        public override string SettingsCategory()
        {
            return "ColonyCast";
        }
    }
}
