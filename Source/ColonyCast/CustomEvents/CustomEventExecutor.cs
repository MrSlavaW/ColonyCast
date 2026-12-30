using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.QuestGen;
using Verse;
using Verse.AI.Group;

namespace ColonyCast.CustomEvents
{
    public static class CustomEventExecutor
    {
        // Soft warning thresholds (never hard-block execution).
        public const int WarnItemsThreshold = 500;
        public const int WarnPawnsThreshold = 150;
        public const float WarnDurationDaysThreshold = 10f;

        public static void TriggerEvent(CustomEventDef def, int amount, string boughtBy, int depth = 0, int maxDepth = 3)
        {
            if (def == null) return;
            if (depth > maxDepth)
            {
                Log.Warning($"ColonyCast: stopped custom event '{def.name}' at recursion depth {depth} (max={maxDepth}) to prevent infinite loop.");
                return;
            }
            Map map = Find.CurrentMap;
            if (map == null)
            {
                Log.Warning($"ColonyCast: cannot run custom event '{def.name}' without an active map.");
                return;
            }

            int repeatTimes = Math.Max(1, amount);
            for (int rep = 0; rep < repeatTimes; rep++)
            {
                TriggerEventOnce(def, repeatTimes, boughtBy, map, depth, maxDepth);
            }
        }

        private static void TriggerEventOnce(CustomEventDef def, int amount, string boughtBy, Map map, int depth, int maxDepth)
        {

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

                if (step.repeatEverySeconds > 0 && activeCtx != null && scheduler != null)
                {
                    int firstTick = currentTick + Math.Max(0, step.delaySeconds) * 60;
                    scheduler.RegisterPeriodicStep(step, boughtBy, activeCtx.instanceId, firstTick);
                }
                else if (step.delaySeconds <= 0 || scheduler == null)
                {
                    ExecuteStep(step, boughtBy, map, activeCtx, depth, maxDepth);
                }
                else
                {
                    scheduler.ScheduleStep(step.Clone(), boughtBy, currentTick + step.delaySeconds * 60, activeCtx?.instanceId);
                }
            }
        }

        public static void ExecuteStep(CustomEventStep step, string boughtBy, Map map, ActiveCustomEvent activeCtx = null, int depth = 0, int maxDepth = 3)
        {
            if (step == null || map == null) return;
            try
            {
                switch (step.type)
                {
                    case CustomStepType.ExistingAction:
                        ExecuteExistingAction(step, boughtBy, depth, maxDepth);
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
                    case CustomStepType.Quest:
                        ExecuteQuestStep(step, map, activeCtx);
                        break;
                    case CustomStepType.PawnEffect:
                        ExecutePawnEffectStep(step, boughtBy, map, activeCtx);
                        break;
                }
            }
            catch (Exception e)
            {
                Log.Error($"ColonyCast: custom step '{step.type}:{step.targetDefName}' failed: {e}");
            }
        }

        private static void ExecuteExistingAction(CustomEventStep step, string boughtBy, int depth, int maxDepth)
        {
            if (string.IsNullOrEmpty(step.targetDefName)) return;
            if (ActionList.actionLookup == null || !ActionList.actionLookup.TryGetValue(step.targetDefName, out var action))
            {
                Log.Warning($"ColonyCast: custom step references missing actionHash '{step.targetDefName}'.");
                return;
            }
            int amt = Math.Max(1, step.amount?.EvaluateInt(Find.CurrentMap) ?? 1);
            if (action is CustomEventAction customAct)
            {
                int cap = step.maxRecursion > 0 ? Math.Min(maxDepth, step.maxRecursion) : 0;
                TriggerEvent(customAct.Def, amt, boughtBy, depth + 1, cap);
                return;
            }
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

        private static void ExecuteQuestStep(CustomEventStep step, Map map, ActiveCustomEvent activeCtx)
        {
            if (string.IsNullOrEmpty(step.targetDefName)) return;
            var script = DefDatabase<QuestScriptDef>.GetNamedSilentFail(step.targetDefName);
            if (script == null)
            {
                Log.Warning($"ColonyCast: QuestStep missing QuestScriptDef '{step.targetDefName}'.");
                return;
            }
            var slate = new Slate();
            float pts = step.amount?.EvaluateFloat(map) ?? StorytellerUtility.DefaultThreatPointsNow(map);
            slate.Set("points", Math.Max(35f, pts));
            slate.Set("map", map);
            if (!script.CanRun(slate, map))
            {
                Log.Warning($"ColonyCast: Quest '{script.defName}' CanRun returned false on current map.");
                return;
            }
            var quest = QuestUtility.GenerateQuestAndMakeAvailable(script, slate);
            if (quest != null)
            {
                QuestUtility.SendLetterQuestAvailable(quest);
                activeCtx?.AddTrackedQuest(quest, step.tag);
            }
        }

        private static void ExecutePawnEffectStep(CustomEventStep step, string boughtBy, Map map, ActiveCustomEvent activeCtx)
        {
            if (string.IsNullOrEmpty(step.targetDefName)) return;
            var targets = ResolveEffectTargets(step, boughtBy, map, activeCtx);
            if (targets.Count == 0) return;

            foreach (var pawn in targets)
            {
                if (pawn == null || pawn.Dead) continue;
                switch (step.pawnEffectKind)
                {
                    case PawnEffectKind.Hediff:
                        var hDef = DefDatabase<HediffDef>.GetNamedSilentFail(step.targetDefName);
                        if (hDef == null || pawn.health == null) continue;
                        foreach (var part in ResolveTargetParts(pawn, hDef, step.bodyPartDefName, step.bodyPartSide))
                        {
                            var h = pawn.health.AddHediff(hDef, part);
                            if (step.pawnEffectPermanent && h != null)
                            {
                                var comp = h.TryGetComp<HediffComp_Disappears>();
                                if (comp != null) comp.ticksToDisappear = int.MaxValue / 2;
                            }
                        }
                        break;
                    case PawnEffectKind.Inspiration:
                        var iDef = DefDatabase<InspirationDef>.GetNamedSilentFail(step.targetDefName);
                        if (iDef != null) pawn.mindState?.inspirationHandler?.TryStartInspiration(iDef);
                        break;
                    case PawnEffectKind.MentalState:
                        var mDef = DefDatabase<MentalStateDef>.GetNamedSilentFail(step.targetDefName);
                        if (mDef != null) pawn.mindState?.mentalStateHandler?.TryStartMentalState(mDef);
                        break;
                }
            }
        }

        private static List<Pawn> ResolveEffectTargets(CustomEventStep step, string boughtBy, Map map, ActiveCustomEvent activeCtx)
        {
            var result = new List<Pawn>();
            int amt = Math.Max(1, step.amount?.EvaluateInt(map) ?? 1);
            switch (step.pawnTargetMode)
            {
                case PawnTargetMode.AllColonists:
                    result.AddRange(map.mapPawns.FreeColonistsSpawned.Where(p => !p.Dead));
                    break;
                case PawnTargetMode.BoundToBuyer:
                    var reg = ColonistRegistryComponent.Get();
                    if (reg?.bindings != null && !string.IsNullOrEmpty(boughtBy))
                    {
                        var binding = reg.bindings.Values.FirstOrDefault(b =>
                            string.Equals(b.displayName, boughtBy, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(b.opaqueId, boughtBy, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(b.userId, boughtBy, StringComparison.OrdinalIgnoreCase));
                        if (binding != null)
                        {
                            var pawn = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.ThingID == binding.thingId);
                            if (pawn != null) result.Add(pawn);
                        }
                    }
                    break;
                case PawnTargetMode.AllWithTag:
                    if (activeCtx != null)
                    {
                        for (int i = 0; i < activeCtx.trackedPawns.Count; i++)
                        {
                            string t = i < activeCtx.trackedPawnTags.Count ? activeCtx.trackedPawnTags[i] : "";
                            if (string.IsNullOrEmpty(step.pawnTargetTag) || t == step.pawnTargetTag)
                            {
                                var p = activeCtx.trackedPawns[i];
                                if (p != null && p.Spawned && !p.Dead) result.Add(p);
                            }
                        }
                    }
                    break;
                case PawnTargetMode.RandomPrisoner:
                    result.AddRange(map.mapPawns.PrisonersOfColonySpawned.InRandomOrder().Take(amt));
                    break;
                default:
                    result.AddRange(map.mapPawns.FreeColonistsSpawned.Where(p => !p.Dead).InRandomOrder().Take(amt));
                    break;
            }
            return result;
        }

        private static void ExecuteRaidStep(CustomEventStep step, string boughtBy, Map map, ActiveCustomEvent activeCtx)
        {
            int count = Math.Max(1, step.raidCount?.EvaluateInt(map) ?? 1);
            for (int r = 0; r < count; r++)
            {
                ExecuteSingleRaid(step, boughtBy, map, activeCtx);
            }
        }

        private static void ExecuteSingleRaid(CustomEventStep step, string boughtBy, Map map, ActiveCustomEvent activeCtx)
        {
            // Snapshot pawns before raid so we can apply modifiers strictly to newly spawned raiders.
            var before = new HashSet<int>(map.mapPawns.AllPawnsSpawned.Select(p => p.thingIDNumber));

            if (step.pawnKindPool != null && step.pawnKindPool.Count > 0 && step.pawnKindPool.Any(e => !string.IsNullOrEmpty(e.pawnKindDefName)))
            {
                SpawnCustomPawnKindWave(step, map);
            }
            else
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

                var worker = new IncidentWorker_RaidEnemy { def = IncidentDefOf.RaidEnemy };
                bool ok = worker.TryExecute(parms);
                if (!ok)
                {
                    Log.Warning($"ColonyCast: RaidStep failed to execute (points={parms.points:0}, faction={parms.faction?.Name}).");
                    return;
                }
            }

            // Combine Phase 3 lists with legacy single fields for backward compatibility
            var hediffEntries = new List<HediffModifierEntry>();
            if (step.forcedHediffs != null) hediffEntries.AddRange(step.forcedHediffs);
            if (!string.IsNullOrEmpty(step.forcedHediffDefName) && hediffEntries.All(h => h.hediffDefName != step.forcedHediffDefName))
                hediffEntries.Add(new HediffModifierEntry { hediffDefName = step.forcedHediffDefName, permanent = step.forcedHediffPermanent });

            var traitNames = new List<string>();
            if (step.forcedTraits != null) traitNames.AddRange(step.forcedTraits.Where(t => !string.IsNullOrEmpty(t)));
            if (!string.IsNullOrEmpty(step.forcedTraitDefName) && !traitNames.Contains(step.forcedTraitDefName))
                traitNames.Add(step.forcedTraitDefName);

            foreach (var pawn in map.mapPawns.AllPawnsSpawned)
            {
                if (before.Contains(pawn.thingIDNumber)) continue;
                if (!pawn.HostileTo(Faction.OfPlayer)) continue;

                if (pawn.health != null)
                {
                    foreach (var entry in hediffEntries)
                    {
                        if (entry == null || string.IsNullOrEmpty(entry.hediffDefName)) continue;
                        var hediffDef = DefDatabase<HediffDef>.GetNamedSilentFail(entry.hediffDefName);
                        if (hediffDef == null) continue;
                        foreach (var part in ResolveTargetParts(pawn, hediffDef, entry.bodyPartDefName, entry.side))
                        {
                            var h = pawn.health.AddHediff(hediffDef, part);
                            if (entry.permanent && h != null)
                            {
                                var compDisappears = h.TryGetComp<HediffComp_Disappears>();
                                if (compDisappears != null) compDisappears.ticksToDisappear = int.MaxValue / 2;
                            }
                        }
                    }
                }
                if (pawn.story?.traits != null)
                {
                    foreach (var tName in traitNames)
                    {
                        var traitDef = DefDatabase<TraitDef>.GetNamedSilentFail(tName);
                        if (traitDef != null && !pawn.story.traits.HasTrait(traitDef))
                            pawn.story.traits.GainTrait(new Trait(traitDef));
                    }
                }
                if (step.xenotypePool != null && step.xenotypePool.Count > 0 && pawn.genes != null)
                {
                    var pickedXeno = PickWeightedXenotype(step.xenotypePool);
                    if (pickedXeno != null)
                        pawn.genes.SetXenotype(pickedXeno);
                }
                if (step.deathOnDowned || step.noFlee)
                {
                    CustomEventPawnFlags.Mark(pawn, step.deathOnDowned, step.noFlee);
                }
                activeCtx?.AddTrackedPawn(pawn, step.tag);
            }
        }

        private static void SpawnCustomPawnKindWave(CustomEventStep step, Map map)
        {
            int count = Math.Max(1, step.amount?.EvaluateInt(map) ?? 1);
            Faction explicitFaction = null;
            if (!string.IsNullOrEmpty(step.factionDefName))
            {
                var facDef = DefDatabase<FactionDef>.GetNamedSilentFail(step.factionDefName);
                if (facDef != null)
                    explicitFaction = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.def == facDef && f.HostileTo(Faction.OfPlayer));
            }

            var assaultByFaction = new Dictionary<Faction, List<Pawn>>();
            for (int i = 0; i < count; i++)
            {
                var kind = PickWeightedPawnKind(step.pawnKindPool);
                if (kind == null) continue;

                Faction fac = explicitFaction;
                if (fac == null && kind.RaceProps != null)
                {
                    if (kind.RaceProps.IsMechanoid) fac = Faction.OfMechanoids;
                    else if (kind.RaceProps.Insect) fac = Faction.OfInsects;
                    else if (kind.RaceProps.Humanlike) fac = Find.FactionManager.RandomEnemyFaction();
                }

                if (!CellFinder.TryFindRandomEdgeCellWith(c => c.Walkable(map) && !c.Fogged(map), map, CellFinder.EdgeRoadChance_Hostile, out var cell))
                    cell = CellFinder.RandomEdgeCell(map);

                var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, fac));
                GenSpawn.Spawn(pawn, cell, map, Rot4.Random);

                if (step.forceManhunter || (kind.RaceProps != null && kind.RaceProps.Animal && fac == null))
                {
                    pawn.mindState?.mentalStateHandler?.TryStartMentalState(MentalStateDefOf.ManhunterPermanent);
                }
                else if (fac != null)
                {
                    if (!assaultByFaction.TryGetValue(fac, out var list))
                    {
                        list = new List<Pawn>();
                        assaultByFaction[fac] = list;
                    }
                    list.Add(pawn);
                }
            }

            foreach (var kv in assaultByFaction)
            {
                LordMaker.MakeNewLord(kv.Key, new LordJob_AssaultColony(kv.Key, true, true, false, false, true), map, kv.Value);
            }
        }

        private static PawnKindDef PickWeightedPawnKind(List<PawnKindPoolEntry> pool)
        {
            var valid = new List<(PawnKindDef def, int weight)>();
            int total = 0;
            foreach (var entry in pool)
            {
                if (entry == null || string.IsNullOrEmpty(entry.pawnKindDefName) || entry.weightPct <= 0) continue;
                var def = DefDatabase<PawnKindDef>.GetNamedSilentFail(entry.pawnKindDefName);
                if (def == null) continue;
                valid.Add((def, entry.weightPct));
                total += entry.weightPct;
            }
            if (valid.Count == 0 || total <= 0) return null;
            int roll = Rand.Range(0, total);
            int acc = 0;
            foreach (var item in valid)
            {
                acc += item.weight;
                if (roll < acc) return item.def;
            }
            return valid[valid.Count - 1].def;
        }

        private static XenotypeDef PickWeightedXenotype(List<XenotypePoolEntry> pool)
        {
            var valid = new List<(XenotypeDef def, int weight)>();
            int total = 0;
            foreach (var entry in pool)
            {
                if (entry == null || string.IsNullOrEmpty(entry.xenotypeDefName) || entry.weightPct <= 0) continue;
                var def = DefDatabase<XenotypeDef>.GetNamedSilentFail(entry.xenotypeDefName);
                if (def == null) continue;
                valid.Add((def, entry.weightPct));
                total += entry.weightPct;
            }
            if (valid.Count == 0 || total <= 0) return null;
            int roll = Rand.Range(0, total);
            int acc = 0;
            foreach (var item in valid)
            {
                acc += item.weight;
                if (roll < acc) return item.def;
            }
            return valid[valid.Count - 1].def;
        }

        // Automatically detects installable body parts from RecipeDef (preferring Left before Right for pairs),
        // or returns [null] for whole-body effects like GoJuiceHigh / diseases.
        private static List<BodyPartRecord> ResolveTargetParts(Pawn pawn, HediffDef hediffDef, string explicitPartDefName, string side)
        {
            var result = new List<BodyPartRecord>();
            if (pawn?.health?.hediffSet == null) { result.Add(null); return result; }

            var targetDefs = new List<BodyPartDef>();
            if (!string.IsNullOrEmpty(explicitPartDefName))
            {
                var explicitDef = DefDatabase<BodyPartDef>.GetNamedSilentFail(explicitPartDefName);
                if (explicitDef != null) targetDefs.Add(explicitDef);
            }
            else
            {
                foreach (var recipe in DefDatabase<RecipeDef>.AllDefsListForReading)
                {
                    if (recipe.addsHediff == hediffDef && recipe.appliedOnFixedBodyParts != null && recipe.appliedOnFixedBodyParts.Count > 0)
                    {
                        targetDefs.AddRange(recipe.appliedOnFixedBodyParts);
                        break;
                    }
                }
            }

            if (targetDefs.Count == 0)
            {
                result.Add(null); // global/whole-body hediff
                return result;
            }

            var candidates = pawn.health.hediffSet.GetNotMissingParts()
                .Where(p => targetDefs.Contains(p.def))
                .OrderBy(p =>
                {
                    string n = (p.customLabel ?? p.Label ?? p.def?.defName ?? "").ToLowerInvariant();
                    if (n.Contains("left") || n.Contains("лев")) return 0;
                    if (n.Contains("right") || n.Contains("прав")) return 1;
                    return 2;
                })
                .ToList();

            if (candidates.Count == 0)
            {
                // Hediff requires a specific body part that this pawn lacks (e.g., human Shoulder on a mechanoid) — skip safely.
                return result;
            }

            string s = (side ?? "auto").ToLowerInvariant();
            if (s == "left")
            {
                var left = candidates.FirstOrDefault(p =>
                {
                    string n = (p.customLabel ?? p.Label ?? "").ToLowerInvariant();
                    return n.Contains("left") || n.Contains("лев");
                });
                result.Add(left ?? candidates[0]);
            }
            else if (s == "right")
            {
                var right = candidates.FirstOrDefault(p =>
                {
                    string n = (p.customLabel ?? p.Label ?? "").ToLowerInvariant();
                    return n.Contains("right") || n.Contains("прав");
                });
                result.Add(right ?? candidates[0]);
            }
            else if (s == "both")
            {
                result.AddRange(candidates.Take(2));
            }
            else
            {
                // Auto: first available (Left before Right for paired parts)
                result.Add(candidates[0]);
            }
            return result;
        }
    }
}
