using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ColonyCast.CustomEvents
{
    public static class CustomEventExecutor
    {
        // Soft warning thresholds (never hard-block execution).
        public const int WarnItemsThreshold = 500;
        public const int WarnPawnsThreshold = 150;
        public const float WarnDurationDaysThreshold = 10f;

        public static void TriggerEvent(CustomEventDef def, int amount, string boughtBy)
        {
            if (def == null) return;
            Map map = Find.CurrentMap;
            if (map == null)
            {
                Log.Warning($"ColonyCast: cannot run custom event '{def.name}' without an active map.");
                return;
            }

            if (!string.IsNullOrEmpty(def.letterText))
            {
                string title = string.IsNullOrEmpty(def.letterTitle) ? def.name : def.letterTitle;
                string body = def.letterText
                    .Replace("{buyer}", boughtBy ?? "Viewer")
                    .Replace("{eventName}", def.name ?? "Custom Event")
                    .Replace("{amount}", amount.ToString())
                    .Replace("{colonistCount}", map.mapPawns.FreeColonistsCount.ToString());
                Find.LetterStack.ReceiveLetter(title, body, LetterDefOf.NeutralEvent);
            }

            if (def.steps == null || def.steps.Count == 0) return;

            var scheduler = CustomEventScheduler.Get();
            int currentTick = Find.TickManager.TicksGame;

            ActiveCustomEvent activeCtx = null;
            if (scheduler != null && def.endCondition != EndConditionType.Immediate)
            {
                int durationTicks = (int)(Math.Max(0.05f, def.endDurationDays) * 60000f);
                int maxTicks = def.maxDurationDays > 0f ? (int)(def.maxDurationDays * 60000f) : 0;
                activeCtx = new ActiveCustomEvent
                {
                    instanceId = Guid.NewGuid().ToString("N").Substring(0, 8),
                    eventName = def.name,
                    boughtBy = boughtBy,
                    endCondition = def.endCondition,
                    endConditionTag = def.endConditionTag ?? "",
                    endAtTick = currentTick + durationTicks,
                    maxEndTick = maxTicks > 0 ? currentTick + maxTicks : 0,
                    removeConditionTag = def.removeConditionTag ?? "",
                    endLetterTitle = def.endLetterTitle ?? "",
                    endLetterText = def.endLetterText ?? ""
                };
                scheduler.RegisterActiveEvent(activeCtx);
            }

            foreach (var step in def.steps)
            {
                if (step == null) continue;
                if (step.chancePct < 100 && Rand.Range(1, 101) > step.chancePct) continue;

                if (step.delaySeconds <= 0 || scheduler == null)
                {
                    ExecuteStep(step, boughtBy, map, activeCtx);
                }
                else
                {
                    scheduler.ScheduleStep(step.Clone(), boughtBy, currentTick + step.delaySeconds * 60, activeCtx?.instanceId);
                }
            }
        }

        public static void ExecuteStep(CustomEventStep step, string boughtBy, Map map, ActiveCustomEvent activeCtx = null)
        {
            if (step == null || map == null) return;
            try
            {
                switch (step.type)
                {
                    case CustomStepType.ExistingAction:
                        ExecuteExistingAction(step, boughtBy);
                        break;
                    case CustomStepType.Item:
                        ExecuteItemStep(step, boughtBy, map);
                        break;
                    case CustomStepType.Condition:
                        ExecuteConditionStep(step, map, activeCtx);
                        break;
                    case CustomStepType.Raid:
                        ExecuteRaidStep(step, boughtBy, map, activeCtx);
                        break;
                }
            }
            catch (Exception e)
            {
                Log.Error($"ColonyCast: custom step '{step.type}:{step.targetDefName}' failed: {e}");
            }
        }

        private static void ExecuteExistingAction(CustomEventStep step, string boughtBy)
        {
            if (string.IsNullOrEmpty(step.targetDefName)) return;
            if (ActionList.actionLookup == null || !ActionList.actionLookup.TryGetValue(step.targetDefName, out var action))
            {
                Log.Warning($"ColonyCast: custom step references missing actionHash '{step.targetDefName}'.");
                return;
            }
            int amt = Math.Max(1, step.amount?.EvaluateInt(Find.CurrentMap) ?? 1);
            action.Execute(amt, boughtBy);
        }

        private static void ExecuteItemStep(CustomEventStep step, string boughtBy, Map map)
        {
            if (string.IsNullOrEmpty(step.targetDefName)) return;
            var def = DefDatabase<ThingDef>.GetNamedSilentFail(step.targetDefName);
            if (def == null)
            {
                Log.Warning($"ColonyCast: custom item step missing ThingDef '{step.targetDefName}'.");
                return;
            }
            int count = Math.Max(1, step.amount?.EvaluateInt(map) ?? 1);

            if (step.delivery == ItemDeliveryMode.PendingDropPool)
            {
                var drop = new PendingDrop
                {
                    id = Guid.NewGuid().ToString("N"),
                    actionHash = new ItemAction(def).GenerateActionHash(),
                    name = def.label ?? def.defName,
                    category = "Custom",
                    source = "custom",
                    boughtBy = boughtBy ?? "Custom",
                    amount = count,
                    refundSilver = 0,
                    limitUnits = 0,
                    receivedTicks = DateTime.UtcNow.Ticks
                };
                PendingDropsComponent.SyncAddDrop(drop);
                return;
            }

            var itemAction = new ItemAction(def);
            itemAction.Execute(count, boughtBy ?? "Custom");
        }

        private static void ExecuteConditionStep(CustomEventStep step, Map map, ActiveCustomEvent activeCtx)
        {
            if (string.IsNullOrEmpty(step.targetDefName)) return;
            var condDef = DefDatabase<GameConditionDef>.GetNamedSilentFail(step.targetDefName);
            if (condDef == null)
            {
                Log.Warning($"ColonyCast: custom condition step missing GameConditionDef '{step.targetDefName}'.");
                return;
            }
            int ticks;
            if (step.untilEventEnd && activeCtx != null)
            {
                // Long duration; ActiveCustomEvent.ResolveEventEnd calls .End() when condition resolves.
                ticks = 60000 * 30;
            }
            else
            {
                float days = Math.Max(0.05f, step.durationDays?.EvaluateFloat(map) ?? 1f);
                ticks = (int)(days * 60000f);
            }
            var cond = GameConditionMaker.MakeCondition(condDef, ticks);
            map.gameConditionManager.RegisterCondition(cond);
            activeCtx?.AddTrackedCondition(step.tag, condDef.defName);
        }

        private static void ExecuteRaidStep(CustomEventStep step, string boughtBy, Map map, ActiveCustomEvent activeCtx)
        {
            var parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            parms.forced = true;

            float points = step.amount?.EvaluateFloat(map) ?? parms.points;
            if (points > 0f) parms.points = points;

            if (!string.IsNullOrEmpty(step.raidStrategyDefName))
            {
                var strat = DefDatabase<RaidStrategyDef>.GetNamedSilentFail(step.raidStrategyDefName);
                if (strat != null) parms.raidStrategy = strat;
            }
            if (!string.IsNullOrEmpty(step.arrivalModeDefName))
            {
                var arr = DefDatabase<PawnsArrivalModeDef>.GetNamedSilentFail(step.arrivalModeDefName);
                if (arr != null) parms.raidArrivalMode = arr;
            }
            if (!string.IsNullOrEmpty(step.factionDefName))
            {
                var facDef = DefDatabase<FactionDef>.GetNamedSilentFail(step.factionDefName);
                if (facDef != null)
                    parms.faction = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.def == facDef && f.HostileTo(Faction.OfPlayer));
            }

            // Snapshot pawns before raid so we can apply modifiers strictly to newly spawned raiders.
            var before = new HashSet<int>(map.mapPawns.AllPawnsSpawned.Select(p => p.thingIDNumber));

            var worker = new IncidentWorker_RaidEnemy { def = IncidentDefOf.RaidEnemy };
            bool ok = worker.TryExecute(parms);
            if (!ok)
            {
                Log.Warning($"ColonyCast: RaidStep failed to execute (points={parms.points:0}, faction={parms.faction?.Name}).");
                return;
            }

            var hediffDef = !string.IsNullOrEmpty(step.forcedHediffDefName) ? DefDatabase<HediffDef>.GetNamedSilentFail(step.forcedHediffDefName) : null;
            var traitDef = !string.IsNullOrEmpty(step.forcedTraitDefName) ? DefDatabase<TraitDef>.GetNamedSilentFail(step.forcedTraitDefName) : null;

            foreach (var pawn in map.mapPawns.AllPawnsSpawned)
            {
                if (before.Contains(pawn.thingIDNumber)) continue;
                if (!pawn.HostileTo(Faction.OfPlayer)) continue;

                if (hediffDef != null && pawn.health != null)
                {
                    var h = pawn.health.AddHediff(hediffDef);
                    if (step.forcedHediffPermanent && h != null)
                    {
                        var compDisappears = h.TryGetComp<HediffComp_Disappears>();
                        if (compDisappears != null) compDisappears.ticksToDisappear = int.MaxValue / 2;
                    }
                }
                if (traitDef != null && pawn.story?.traits != null && !pawn.story.traits.HasTrait(traitDef))
                {
                    pawn.story.traits.GainTrait(new Trait(traitDef));
                }
                if (step.deathOnDowned || step.noFlee)
                {
                    CustomEventPawnFlags.Mark(pawn, step.deathOnDowned, step.noFlee);
                }
                activeCtx?.AddTrackedPawn(pawn, step.tag);
            }
        }
    }
}
