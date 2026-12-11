using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace RimConnection
{
    public static class GenerateHeDiffActions
    {
        public static List<IAction> GenerateHeDiffDefActions()
        {
            var sets = PawnKindDefOf.Colonist
                       ?.RaceProps
                       ?.hediffGiverSets;
            if (sets == null)
                return new List<IAction>();

            return sets
                .SelectMany(set => set?.hediffGivers ?? Enumerable.Empty<HediffGiver>())
                .Where(g => g?.hediff != null)
                // The same hediff can appear in several giver sets (e.g. hypothermia);
                // emit it once so generated actions have unique hashes.
                .GroupBy(g => g.hediff.defName)
                .Select(group => (IAction)new HeDiffAction(group.First().hediff))
                .ToList();
        }
    }
}
