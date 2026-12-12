using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using RimWorld;
using Verse;

namespace ColonyCast
{
    public class ItemAction: Action, IAction
    {
        private readonly string defName;
        private readonly string defLabel;
        public ThingDef thingDef;

        public ItemAction(ThingDef itemDef, string category = "Item")
        {
            defName = itemDef.defName;
            defLabel = itemDef.label;
            Name = defLabel;
            Description = "What it says on the tin";
            ShouldShowAmount = true;
            Prefix = "Spawn %amount%";
            Category = category;
            thingDef = itemDef;
            LocalCooldownMs = 30000;
            GlobalCooldownMs = 15000;
            CostSilverStore = (int)Math.Ceiling(thingDef.BaseMarketValue);
            BitStoreSKU = "";
    }

        public override bool IsDrop => true;

        private string DropMessage(int amount, string boughtBy)
        {
            // I hope no viewer uses RC with the name "Poll"
            if (boughtBy == "Poll")
            {
                return $"<color=#9147ff>By popular opinion</color>, your channel has gifted you {amount} {defLabel}s for your colony. Enjoy!!";
            }
            return $"<color=#9147ff>{boughtBy}</color> purchased {amount} {defLabel}s for your colony. Enjoy!!";
        }

        public override List<Thing> GenerateThings(int amount, string boughtBy)
        {
            ThingDef itemDef = DefDatabase<ThingDef>.GetNamed(defName);
            var things = new List<Thing>();

            if (itemDef.race != null)
            {
                for (int i = 0; i < amount; i++)
                {
                    things.Add(PawnGenerator.GeneratePawn(new PawnGenerationRequest(itemDef.race.AnyPawnKind, null)));
                }
                ColonistRegistryComponent.BindSpawnedPawns(things, boughtBy);
                return things;
            }

            Thing thing = ThingMaker.MakeThing(itemDef, GenStuff.DefaultStuffFor(itemDef));
            bool thingHasQuality = thing.TryGetQuality(out QualityCategory qualityCategory);
            if (itemDef.MadeFromStuff || itemDef.Minifiable || thingHasQuality)
            {
                for (int i = 0; i < amount; i++)
                {
                    ThingDef itemStuff = null;
                    if (itemDef.MadeFromStuff)
                    {
                        itemStuff = GenStuff.RandomStuffByCommonalityFor(itemDef);
                    }

                    Thing newThing = ThingMaker.MakeThing(itemDef, itemStuff);
                    TryAddQualityToThing(newThing);

                    if (itemDef.Minifiable)
                    {
                        newThing = newThing.MakeMinified();
                    }
                    things.Add(newThing);
                }
                return things;
            }

            // Plain stackable def: one stack thing.
            thing.stackCount = amount;
            thing.SetForbidden(true);
            things.Add(thing);
            return things;
        }

        public override void Execute(int amount, string boughtBy)
        {
            ThingDef itemDef = DefDatabase<ThingDef>.GetNamed(defName);
            string dropMessage = DropMessage(amount, boughtBy);

            // Plain stackable defs keep the historic drop-pod path; everything
            // else generates things and drops them near the colony.
            Thing probe = ThingMaker.MakeThing(itemDef, GenStuff.DefaultStuffFor(itemDef));
            bool plainStack = itemDef.race == null
                && !itemDef.MadeFromStuff && !itemDef.Minifiable
                && !probe.TryGetQuality(out QualityCategory _);
            if (plainStack)
            {
                DropPodManager.createDropFromDef(itemDef, amount, defLabel, dropMessage);
                return;
            }
            var things = GenerateThings(amount, boughtBy);
            DropPodManager.createDropOfThings(things, defLabel, dropMessage);
        }

        public override void ExecuteAt(int amount, string boughtBy, IntVec3 cell)
        {
            var things = GenerateThings(amount, boughtBy);
            DropPodManager.createDropAtThings(cell, things, defLabel, DropMessage(amount, boughtBy));
        }

        public override float MarketValueOf(int amount, string boughtBy)
        {
            // Generating race pawns would bind/destroy side effects; pawns are
            // not convertible in v1 (Place/Refund/Delete still available).
            if (thingDef.race != null) return -1f;
            return SumAndDestroy(GenerateThings(amount, boughtBy));
        }


        public ValidCommand ToApiCall(int id)
        {
            return new ValidCommand
            {
                name = Name,
                description = Description,
                category = Category,
                prefix = Prefix,
                actionHash = GenerateActionHash($"{thingDef.description}{defName}"),
                localCooldownMs = LocalCooldownMs,
                globalCooldownMs = GlobalCooldownMs,
                costSilverStore = CostSilverStore,
                bitStoreSKU = BitStoreSKU
            };
        }

        private Thing TryAddQualityToThing(Thing thing)
        {
            if (thing.TryGetQuality(out QualityCategory qualityCategory))
            {
                thing.TryGetComp<CompQuality>().SetQuality(QualityUtility.GenerateQualityTraderItem(), ArtGenerationContext.Outsider);
            }

            return thing;
        }
    }
}