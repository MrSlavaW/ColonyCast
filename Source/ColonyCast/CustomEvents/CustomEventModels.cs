using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace ColonyCast.CustomEvents
{
    public enum ScaleMode
    {
        Fixed = 0,
        PerColonist = 1,
        PerPrisoner = 2,
        PerSlave = 3,
        PerTameAnimal = 4,
        ThreatPointsScale = 5,
        WealthPercent = 6,
        RandomRange = 7
    }

    public class ScaledValue : IExposable
    {
        public ScaleMode mode = ScaleMode.Fixed;
        public float value = 1f;
        public float maxValue = 1f;   // used by RandomRange
        public bool useClamp = false;
        public float minClamp = 1f;
        public float maxClamp = 100f;

        public int EvaluateInt(Map map, bool forPreview = false)
        {
            float raw = EvaluateFloat(map, forPreview);
            if (useClamp) raw = Math.Max(minClamp, Math.Min(maxClamp, raw));
            return Math.Max(0, (int)Math.Round(raw));
        }

        public float EvaluateFloat(Map map, bool forPreview = false)
        {
            float result;
            switch (mode)
            {
                case ScaleMode.PerColonist:
                    result = value * (map != null ? map.mapPawns.FreeColonistsCount : 1);
                    break;
                case ScaleMode.PerPrisoner:
                    result = value * (map != null ? map.mapPawns.PrisonersOfColonyCount : 0);
                    break;
                case ScaleMode.PerSlave:
                    result = value * (map != null ? map.mapPawns.SlavesOfColonySpawned.Count : 0);
                    break;
                case ScaleMode.PerTameAnimal:
                    result = value * (map != null ? map.mapPawns.SpawnedColonyAnimals.Count : 0);
                    break;
                case ScaleMode.ThreatPointsScale:
                    result = value * (map != null ? StorytellerUtility.DefaultThreatPointsNow(map) : 100f);
                    break;
                case ScaleMode.WealthPercent:
                    result = value * (map != null ? map.wealthWatcher.WealthTotal / 1000f : 10f);
                    break;
                case ScaleMode.RandomRange:
                    int lo = (int)Math.Min(value, maxValue);
                    int hi = (int)Math.Max(value, maxValue);
                    result = forPreview ? (lo + hi) * 0.5f : Rand.RangeInclusive(lo, hi);
                    break;
                default:
                    result = value;
                    break;
            }
            if (useClamp) result = Math.Max(minClamp, Math.Min(maxClamp, result));
            return Math.Max(0f, result);
        }

        public ScaledValue Clone()
        {
            return new ScaledValue
            {
                mode = mode,
                value = value,
                maxValue = maxValue,
                useClamp = useClamp,
                minClamp = minClamp,
                maxClamp = maxClamp
            };
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref mode, "mode", ScaleMode.Fixed);
            Scribe_Values.Look(ref value, "value", 1f);
            Scribe_Values.Look(ref maxValue, "maxValue", 1f);
            Scribe_Values.Look(ref useClamp, "useClamp", false);
            Scribe_Values.Look(ref minClamp, "minClamp", 1f);
            Scribe_Values.Look(ref maxClamp, "maxClamp", 100f);
        }
    }

    public enum CustomStepType
    {
        ExistingAction = 0,
        Item = 1,
        Condition = 2,
        Raid = 3,
        Quest = 4,
        PawnEffect = 5
    }

    public enum PawnTargetMode
    {
        RandomColonist = 0,
        AllColonists = 1,
        BoundToBuyer = 2,
        AllWithTag = 3,
        RandomPrisoner = 4
    }

    public enum PawnEffectKind
    {
        Hediff = 0,
        Inspiration = 1,
        MentalState = 2
    }

    public enum EndConditionType
    {
        Immediate = 0,
        AfterDuration = 1,
        UntilTaggedPawnsNeutralized = 2,
        UntilNoHostilesOnMap = 3,
        UntilTaggedConditionEnds = 4,
        UntilTaggedQuestEnded = 5
    }

    public enum ItemDeliveryMode
    {
        DropPod = 0,
        PendingDropPool = 1
    }

    public class HediffModifierEntry : IExposable
    {
        public string hediffDefName = "";
        public bool permanent = true;
        public string bodyPartDefName = ""; // empty = auto from RecipeDef
        public string side = "auto";        // auto | left | right | both

        public HediffModifierEntry Clone()
        {
            return new HediffModifierEntry
            {
                hediffDefName = hediffDefName,
                permanent = permanent,
                bodyPartDefName = bodyPartDefName,
                side = side
            };
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref hediffDefName, "hediffDefName", "");
            Scribe_Values.Look(ref permanent, "permanent", true);
            Scribe_Values.Look(ref bodyPartDefName, "bodyPartDefName", "");
            Scribe_Values.Look(ref side, "side", "auto");
        }
    }

    public class PawnKindPoolEntry : IExposable
    {
        public string pawnKindDefName = "";
        public int weightPct = 100;

        public PawnKindPoolEntry Clone()
        {
            return new PawnKindPoolEntry
            {
                pawnKindDefName = pawnKindDefName,
                weightPct = weightPct
            };
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref pawnKindDefName, "pawnKindDefName", "");
            Scribe_Values.Look(ref weightPct, "weightPct", 100);
        }
    }

    public class XenotypePoolEntry : IExposable
    {
        public string xenotypeDefName = "";
        public int weightPct = 100;

        public XenotypePoolEntry Clone()
        {
            return new XenotypePoolEntry
            {
                xenotypeDefName = xenotypeDefName,
                weightPct = weightPct
            };
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref xenotypeDefName, "xenotypeDefName", "");
            Scribe_Values.Look(ref weightPct, "weightPct", 100);
        }
    }

    public class CustomEventStep : IExposable
    {
        public CustomStepType type = CustomStepType.ExistingAction;
        public string targetDefName = "";   // actionHash (ExistingAction), ThingDef.defName (Item), GameConditionDef.defName (Condition)
        public string targetLabel = "";     // cached human label for UI
        public ScaledValue amount = new ScaledValue { mode = ScaleMode.Fixed, value = 1f };
        public ScaledValue durationDays = new ScaledValue { mode = ScaleMode.Fixed, value = 1f }; // Condition duration
        public ScaledValue raidCount = new ScaledValue { mode = ScaleMode.Fixed, value = 1f };    // Number of raids to spawn
        public bool untilEventEnd = false;  // Condition stays until parent EndCondition triggers
        public ItemDeliveryMode delivery = ItemDeliveryMode.DropPod;
        public int delaySeconds = 0;
        public string tag = "";
        public int chancePct = 100;
        public int maxRecursion = 3;        // Max nested custom-event depth when calling another CustomEventAction

        // Periodic/cyclic execution while parent event is active (Phase 4)
        public int repeatEverySeconds = 0;  // 0 = run once; >0 = repeat while parent event stays active
        public int maxRepeats = 0;          // 0 = unlimited until EndCondition

        // PawnEffect step fields (Phase 4)
        public PawnTargetMode pawnTargetMode = PawnTargetMode.RandomColonist;
        public string pawnTargetTag = "";
        public PawnEffectKind pawnEffectKind = PawnEffectKind.Hediff;
        public bool pawnEffectPermanent = true;
        public string bodyPartDefName = "";
        public string bodyPartSide = "auto";

        // Raid modifiers (Phase 2)
        public string raidStrategyDefName = "";
        public string arrivalModeDefName = "";
        public string factionDefName = "";
        public string forcedHediffDefName = "";
        public bool forcedHediffPermanent = true;
        public string forcedTraitDefName = "";
        public List<HediffModifierEntry> forcedHediffs = new List<HediffModifierEntry>();
        public List<string> forcedTraits = new List<string>();
        public List<XenotypePoolEntry> xenotypePool = new List<XenotypePoolEntry>();
        public List<PawnKindPoolEntry> pawnKindPool = new List<PawnKindPoolEntry>();
        public bool forceManhunter = false;
        public bool deathOnDowned = false;
        public bool noFlee = false;

        public CustomEventStep Clone()
        {
            var clone = new CustomEventStep
            {
                type = type,
                targetDefName = targetDefName,
                targetLabel = targetLabel,
                amount = amount != null ? amount.Clone() : new ScaledValue(),
                durationDays = durationDays != null ? durationDays.Clone() : new ScaledValue(),
                raidCount = raidCount != null ? raidCount.Clone() : new ScaledValue(),
                untilEventEnd = untilEventEnd,
                delivery = delivery,
                delaySeconds = delaySeconds,
                tag = tag,
                chancePct = chancePct,
                maxRecursion = maxRecursion,
                repeatEverySeconds = repeatEverySeconds,
                maxRepeats = maxRepeats,
                pawnTargetMode = pawnTargetMode,
                pawnTargetTag = pawnTargetTag,
                pawnEffectKind = pawnEffectKind,
                pawnEffectPermanent = pawnEffectPermanent,
                bodyPartDefName = bodyPartDefName,
                bodyPartSide = bodyPartSide,
                raidStrategyDefName = raidStrategyDefName,
                arrivalModeDefName = arrivalModeDefName,
                factionDefName = factionDefName,
                forcedHediffDefName = forcedHediffDefName,
                forcedHediffPermanent = forcedHediffPermanent,
                forcedTraitDefName = forcedTraitDefName,
                forceManhunter = forceManhunter,
                deathOnDowned = deathOnDowned,
                noFlee = noFlee,
                forcedHediffs = new List<HediffModifierEntry>(),
                forcedTraits = new List<string>(),
                xenotypePool = new List<XenotypePoolEntry>(),
                pawnKindPool = new List<PawnKindPoolEntry>()
            };
            if (forcedHediffs != null)
                foreach (var h in forcedHediffs) clone.forcedHediffs.Add(h.Clone());
            if (forcedTraits != null)
                foreach (var t in forcedTraits) clone.forcedTraits.Add(t);
            if (xenotypePool != null)
                foreach (var x in xenotypePool) clone.xenotypePool.Add(x.Clone());
            if (pawnKindPool != null)
                foreach (var pk in pawnKindPool) clone.pawnKindPool.Add(pk.Clone());
            return clone;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref type, "type", CustomStepType.ExistingAction);
            Scribe_Values.Look(ref targetDefName, "targetDefName", "");
            Scribe_Values.Look(ref targetLabel, "targetLabel", "");
            Scribe_Deep.Look(ref amount, "amount");
            Scribe_Deep.Look(ref durationDays, "durationDays");
            Scribe_Deep.Look(ref raidCount, "raidCount");
            Scribe_Values.Look(ref untilEventEnd, "untilEventEnd", false);
            Scribe_Values.Look(ref delivery, "delivery", ItemDeliveryMode.DropPod);
            Scribe_Values.Look(ref delaySeconds, "delaySeconds", 0);
            Scribe_Values.Look(ref tag, "tag", "");
            Scribe_Values.Look(ref chancePct, "chancePct", 100);
            Scribe_Values.Look(ref maxRecursion, "maxRecursion", 3);
            Scribe_Values.Look(ref repeatEverySeconds, "repeatEverySeconds", 0);
            Scribe_Values.Look(ref maxRepeats, "maxRepeats", 0);
            Scribe_Values.Look(ref pawnTargetMode, "pawnTargetMode", PawnTargetMode.RandomColonist);
            Scribe_Values.Look(ref pawnTargetTag, "pawnTargetTag", "");
            Scribe_Values.Look(ref pawnEffectKind, "pawnEffectKind", PawnEffectKind.Hediff);
            Scribe_Values.Look(ref pawnEffectPermanent, "pawnEffectPermanent", true);
            Scribe_Values.Look(ref bodyPartDefName, "bodyPartDefName", "");
            Scribe_Values.Look(ref bodyPartSide, "bodyPartSide", "auto");
            Scribe_Values.Look(ref raidStrategyDefName, "raidStrategyDefName", "");
            Scribe_Values.Look(ref arrivalModeDefName, "arrivalModeDefName", "");
            Scribe_Values.Look(ref factionDefName, "factionDefName", "");
            Scribe_Values.Look(ref forcedHediffDefName, "forcedHediffDefName", "");
            Scribe_Values.Look(ref forcedHediffPermanent, "forcedHediffPermanent", true);
            Scribe_Values.Look(ref forcedTraitDefName, "forcedTraitDefName", "");
            Scribe_Collections.Look(ref forcedHediffs, "forcedHediffs", LookMode.Deep);
            Scribe_Collections.Look(ref forcedTraits, "forcedTraits", LookMode.Value);
            Scribe_Collections.Look(ref xenotypePool, "xenotypePool", LookMode.Deep);
            Scribe_Collections.Look(ref pawnKindPool, "pawnKindPool", LookMode.Deep);
            Scribe_Values.Look(ref forceManhunter, "forceManhunter", false);
            Scribe_Values.Look(ref deathOnDowned, "deathOnDowned", false);
            Scribe_Values.Look(ref noFlee, "noFlee", false);
            if (amount == null) amount = new ScaledValue();
            if (durationDays == null) durationDays = new ScaledValue();
            if (raidCount == null) raidCount = new ScaledValue();
            if (forcedHediffs == null) forcedHediffs = new List<HediffModifierEntry>();
            if (forcedTraits == null) forcedTraits = new List<string>();
            if (xenotypePool == null) xenotypePool = new List<XenotypePoolEntry>();
            if (pawnKindPool == null) pawnKindPool = new List<PawnKindPoolEntry>();
        }
    }

    public class CustomEventDef : IExposable
    {
        public string id = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string name = "New Custom Event";
        public string description = "";
        public string category = "Custom";
        public int costSilverStore = 500;
        public int localCooldownMs = 60000;
        public int globalCooldownMs = 30000;
        public bool storeEnabled = true;
        public string letterTitle = "";
        public string letterText = "";
        public List<CustomEventStep> steps = new List<CustomEventStep>();

        // End condition & On-End lifecycle (Phase 2)
        public EndConditionType endCondition = EndConditionType.Immediate;
        public string endConditionTag = "";
        public float endDurationDays = 1f;
        public float maxDurationDays = 3f; // failsafe valve so Until* never locks map forever
        public string removeConditionTag = "";
        public string endLetterTitle = "";
        public string endLetterText = "";

        // Channel Points reward sync
        public int pointsPrice = 0;               // 0 = follow silver price
        public bool pointsUseMultiplier = false;  // true = silver * pointsMultiplier
        public float pointsMultiplier = 1f;
        public string linkedRewardId = "";
        public bool pointsEnabled = true;

        public int EffectivePointsCost()
        {
            int raw;
            if (pointsUseMultiplier)
                raw = (int)Math.Round(Math.Max(0, costSilverStore) * Math.Max(0.01f, pointsMultiplier));
            else if (pointsPrice > 0)
                raw = pointsPrice;
            else
                raw = Math.Max(0, costSilverStore);
            return Math.Max(1, raw); // Twitch API minimum is 1 point
        }

        public string ActionHash => "custom:" + (string.IsNullOrEmpty(id) ? "unknown" : id);

        public CustomEventDef Clone()
        {
            var copy = new CustomEventDef
            {
                id = id,
                name = name,
                description = description,
                category = category,
                costSilverStore = costSilverStore,
                localCooldownMs = localCooldownMs,
                globalCooldownMs = globalCooldownMs,
                storeEnabled = storeEnabled,
                letterTitle = letterTitle,
                letterText = letterText,
                endCondition = endCondition,
                endConditionTag = endConditionTag,
                endDurationDays = endDurationDays,
                maxDurationDays = maxDurationDays,
                removeConditionTag = removeConditionTag,
                endLetterTitle = endLetterTitle,
                endLetterText = endLetterText,
                pointsPrice = pointsPrice,
                pointsUseMultiplier = pointsUseMultiplier,
                pointsMultiplier = pointsMultiplier,
                linkedRewardId = linkedRewardId,
                pointsEnabled = pointsEnabled,
                steps = new List<CustomEventStep>()
            };
            if (steps != null)
            {
                foreach (var s in steps)
                    copy.steps.Add(s.Clone());
            }
            return copy;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref name, "name", "New Custom Event");
            Scribe_Values.Look(ref description, "description", "");
            Scribe_Values.Look(ref category, "category", "Custom");
            Scribe_Values.Look(ref costSilverStore, "costSilverStore", 500);
            Scribe_Values.Look(ref localCooldownMs, "localCooldownMs", 60000);
            Scribe_Values.Look(ref globalCooldownMs, "globalCooldownMs", 30000);
            Scribe_Values.Look(ref storeEnabled, "storeEnabled", true);
            Scribe_Values.Look(ref letterTitle, "letterTitle", "");
            Scribe_Values.Look(ref letterText, "letterText", "");
            Scribe_Values.Look(ref endCondition, "endCondition", EndConditionType.Immediate);
            Scribe_Values.Look(ref endConditionTag, "endConditionTag", "");
            Scribe_Values.Look(ref endDurationDays, "endDurationDays", 1f);
            Scribe_Values.Look(ref maxDurationDays, "maxDurationDays", 3f);
            Scribe_Values.Look(ref removeConditionTag, "removeConditionTag", "");
            Scribe_Values.Look(ref endLetterTitle, "endLetterTitle", "");
            Scribe_Values.Look(ref endLetterText, "endLetterText", "");
            Scribe_Values.Look(ref pointsPrice, "pointsPrice", 0);
            Scribe_Values.Look(ref pointsUseMultiplier, "pointsUseMultiplier", false);
            Scribe_Values.Look(ref pointsMultiplier, "pointsMultiplier", 1f);
            Scribe_Values.Look(ref linkedRewardId, "linkedRewardId", "");
            Scribe_Values.Look(ref pointsEnabled, "pointsEnabled", true);
            Scribe_Collections.Look(ref steps, "steps", LookMode.Deep);
            if (string.IsNullOrEmpty(id)) id = Guid.NewGuid().ToString("N").Substring(0, 8);
            if (steps == null) steps = new List<CustomEventStep>();
        }
    }
}
