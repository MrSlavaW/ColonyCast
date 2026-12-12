using RimWorld;
using System;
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

        // Pooled-drop placement: things appear directly on the ground at the
        // clicked cell (no drop pods), spilling to nearby free cells as needed.
        // No letter: the arrival letter already notified, this is streamer-initiated.
        public static void createDropAtThings(IntVec3 cell, List<Thing> things, string title, string desc, bool showMessage = false)
        {
            if (things == null || things.Count == 0) return;
            var currentMap = Find.CurrentMap;
            if (currentMap == null || !cell.IsValid) return;
            foreach (var t in things)
            {
                IntVec3 spot = FindSpawnCell(cell, currentMap, t);
                GenSpawn.Spawn(t, spot.IsValid ? spot : cell, currentMap);
            }
        }

        private static IntVec3 FindSpawnCell(IntVec3 center, Map map, Thing thing)
        {
            bool isPawn = thing is Pawn;
            for (int radius = 0; radius <= 6; radius++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                for (int dz = -radius; dz <= radius; dz++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != radius) continue;
                    var c = new IntVec3(center.x + dx, center.y, center.z + dz);
                    if (!c.InBounds(map)) continue;
                    if (isPawn)
                    {
                        if (c.Walkable(map)) return c;
                        continue;
                    }
                    bool blocked = false;
                    bool canMerge = false;
                    foreach (var existing in c.GetThingList(map))
                    {
                        if (existing.def.passability == Traversability.Impassable) blocked = true;
                        if (existing.CanStackWith(thing)) canMerge = true;
                    }
                    if (canMerge || !blocked) return c;
                }
            }
            return IntVec3.Invalid;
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
