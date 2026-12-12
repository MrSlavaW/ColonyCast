using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using RimWorld;
using Verse;

namespace ColonyCast
{
    class RandomApparelAction : Action
    {
        public RandomApparelAction()
        {
            Name = "Random Apparel";
            Description = "Clothing, armour, it's all the same to me";
            ShouldShowAmount = true;
            Category = "Event";
            Prefix = "Spawn %amount%";
            CostSilverStore = 0;
        }

        public override bool IsDrop => true;

        public override List<Thing> GenerateThings(int amount, string boughtBy)
        {
            var apparelThingDefs = DefDatabase<ThingDef>.AllDefs.Where(def => { return def.IsApparel; });

            var randomApparelDefList = apparelThingDefs.ToList().TakeRandom(amount);

            var apparelThings = randomApparelDefList.Select(apparelDef => {
                var stuffForThing = GenStuff.RandomStuffFor(apparelDef);
                var thing = ThingMaker.MakeThing(apparelDef, stuffForThing);
                thing.SetForbidden(true);

                var thingQualityComp = thing.TryGetComp<CompQuality>();
                if (thingQualityComp != null)
                {
                    Array qualityValues = Enum.GetValues(typeof(QualityCategory));
                    QualityCategory randomQuality = (QualityCategory)qualityValues.GetValue(Rand.Range(0, qualityValues.Length));

                    thingQualityComp.SetQuality(randomQuality, ArtGenerationContext.Colony);
                }
                return thing;
            });

            return apparelThings.ToList();
        }

        public override void Execute(int amount, string boughtBy)
        {
            DropPodManager.createDropOfThings(GenerateThings(amount, boughtBy), Name, Description);
        }

        public override void ExecuteAt(int amount, string boughtBy, Verse.IntVec3 cell)
        {
            DropPodManager.createDropAtThings(cell, GenerateThings(amount, boughtBy), Name, Description);
        }

        public override float MarketValueOf(int amount, string boughtBy)
        {
            // Catalogue price is 0 (poll-only); convert at def base prices.
            var defs = DefDatabase<ThingDef>.AllDefs
                .Where(def => def.IsApparel)
                .ToList().TakeRandom(amount);
            return defs.Sum(d => d.BaseMarketValue);
        }
    }
}
