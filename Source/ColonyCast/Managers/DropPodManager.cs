using RimWorld;
using System.Collections.Generic;
using Verse;

namespace ColonyCast
{
    class DropPodManager
    {
        public static void createDropFromDef(ThingDef thingDef, int amount, string title, string desc, bool showMessage = true, ThingDef stuff = null )
        {
            Thing newthing = ThingMaker.MakeThing(thingDef, stuff ?? null);
            newthing.stackCount = amount;
            newthing.SetForbidden(true);
            if(newthing != null)
            {
                var currentMap = Find.CurrentMap;
                IntVec3 dropVector = DropCellFinder.TryFindSafeLandingSpotCloseToColony(Find.CurrentMap, IntVec2.Two);
                TradeUtility.SpawnDropPod(dropVector, currentMap, newthing);

                if (showMessage)
                {
                    string messageString = "ColonyCastPositiveDroppodMailBody".Translate(amount, title, desc);
                    AlertManager.ResourceDropNotification(messageString, dropVector);
                }
            }
        }

        // Pooled-drop placement: things appear immediately at the clicked cell.
        public static void createDropAtThings(IntVec3 cell, List<Thing> things, string title, string desc, bool showMessage = true)
        {
            if (things == null || things.Count == 0) return;
            var currentMap = Find.CurrentMap;
            if (currentMap == null || !cell.IsValid) return;
            DropPodUtility.DropThingsNear(cell, currentMap, things);
            if (showMessage)
            {
                string messageString = "ColonyCastPositiveDroppodMailBody".Translate("", title, desc);
                AlertManager.ResourceDropNotification(messageString, cell);
            }
        }

        public static void createDropOfThings(List<Thing> things, string title, string desc, bool showMessage = true)
        {
            if (things.Count > 0)
            {
                var currentMap = Find.CurrentMap;
                int dropSideLengths = (int)System.Math.Ceiling(System.Math.Sqrt(things.Count));

                IntVec3 dropVector = DropCellFinder.TryFindSafeLandingSpotCloseToColony(Find.CurrentMap, new IntVec2(dropSideLengths, dropSideLengths));
                DropPodUtility.DropThingsNear(dropVector, currentMap, things);

                if (showMessage)
                {
                    string messageString = "ColonyCastPositiveDroppodMailBody".Translate("", title, desc);
                    AlertManager.ResourceDropNotification(messageString, dropVector);
                }
            }
        }

    }
}
