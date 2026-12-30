using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace ColonyCast.CustomEvents
{
    public class CustomEventPawnFlags : GameComponent
    {
        public HashSet<int> deathOnDownedIds = new HashSet<int>();
        public HashSet<int> noFleeIds = new HashSet<int>();

        public CustomEventPawnFlags(Game game)
        {
        }

        public static CustomEventPawnFlags Get()
        {
            return Current.Game?.GetComponent<CustomEventPawnFlags>();
        }

        public static void Mark(Pawn pawn, bool deathOnDowned, bool noFlee)
        {
            var comp = Get();
            if (comp == null || pawn == null) return;
            if (deathOnDowned) comp.deathOnDownedIds.Add(pawn.thingIDNumber);
            if (noFlee) comp.noFleeIds.Add(pawn.thingIDNumber);
        }

        public static bool IsDeathOnDowned(Pawn pawn)
        {
            var comp = Get();
            return comp != null && pawn != null && comp.deathOnDownedIds.Contains(pawn.thingIDNumber);
        }

        public static bool IsNoFlee(Pawn pawn)
        {
            var comp = Get();
            return comp != null && pawn != null && comp.noFleeIds.Contains(pawn.thingIDNumber);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            List<int> dodList = Scribe.mode == LoadSaveMode.Saving ? deathOnDownedIds.ToList() : null;
            List<int> nfList = Scribe.mode == LoadSaveMode.Saving ? noFleeIds.ToList() : null;
            Scribe_Collections.Look(ref dodList, "customEventDeathOnDowned", LookMode.Value);
            Scribe_Collections.Look(ref nfList, "customEventNoFlee", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                deathOnDownedIds = dodList != null ? new HashSet<int>(dodList) : new HashSet<int>();
                noFleeIds = nfList != null ? new HashSet<int>(nfList) : new HashSet<int>();
            }
        }
    }

    [HarmonyPatch(typeof(Pawn_HealthTracker), "MakeDowned")]
    public static class Patch_MakeDowned_DeathOnDowned
    {
        public static void Postfix(Pawn ___pawn, DamageInfo? dinfo, Hediff hediff)
        {
            if (___pawn == null || ___pawn.Dead) return;
            if (CustomEventPawnFlags.IsDeathOnDowned(___pawn))
            {
                ___pawn.Kill(dinfo, hediff);
            }
        }
    }

    [HarmonyPatch(typeof(Pawn_MindState), nameof(Pawn_MindState.StartFleeingBecauseOfPawnAction))]
    public static class Patch_StartFleeing_NoFlee
    {
        public static bool Prefix(Pawn ___pawn)
        {
            if (CustomEventPawnFlags.IsNoFlee(___pawn))
                return false;
            return true;
        }
    }
}
