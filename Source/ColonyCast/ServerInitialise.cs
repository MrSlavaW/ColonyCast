using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using Verse;
using RimWorld;

namespace ColonyCast
{
    [StaticConstructorOnStartup]
    public static class ServerInitialise
    {
        public static bool Connecting;

        static ServerInitialise() { Init(); }

        public static bool Init()
        {
            Connecting = true;
            // Generate this before validation so that MP clients have this list available otherwise
            // desyncs occur
            ValidCommandPayloadGenerator validCommandPayloadGenerator = ActionList.ActionListToApi();
            try
            {
                Log.Message("Initialising Server");
                Log.Message($"ColonyCast: serverUrl='{ColonyCastSettings.serverUrl}', secretLoaded={ColonyCastSettings.secret?.Length ?? 0} chars");

                string colonyId = Current.Game != null ? ColonistRegistryComponent.Get()?.colonyId : null;
                var authed = ColonyCastAPI.AuthSecret(ColonyCastSettings.secret, out string Token, colonyId);
                if (!authed)
                {
                    Log.Error("Unable to Connect to ColonyCast server.");
                    ColonyCastSettings.token = "";
                    Connecting = false;
                    return false;
                }

                ColonyCastSettings.token = Token;
                ColonyCastAPI.PostValidCommands(validCommandPayloadGenerator);
                ColonyCastAPI.GetConfig();

                //string worldName = Find.World.info.name;
                var world = Find.World;
                if(world != null)
                {
                    Log.Message($"World name is {world.info.name}");
                    ColonyCastAPI.UpdateWorld(world.info.name);
                }

                Connecting = false;
                return true;
            } catch (Exception err)
            {
                Log.Error(err.ToString());

                Connecting = false;
                return false;
            }
        }
    }
}
