using System;
using Verse;

namespace RimConnection
{
    class SetWorldName : GameComponent
    {
        public SetWorldName(Game game)
        {
        }

        public SetWorldName()
        {
        }

        public override void FinalizeInit()
        {
            base.FinalizeInit();
            string worldName = Find.World.info.name;
            Log.Message($"World name is {worldName}");
            // Don't call the server when we never authenticated (avoids a guaranteed failure + log spam).
            if (RimConnectSettings.initialiseSuccessful)
            {
                RimConnectAPI.UpdateWorld(worldName);
            }
        }
    }
}
