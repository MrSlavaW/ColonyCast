using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using RimWorld;
using Verse;

namespace ColonyCast
{
    class RandomWeaponAction : Action
    {
        public RandomWeaponAction()
        {
            Name = "Random Weapon";
            Description = "The best defence is a good offence";
            ShouldShowAmount = true;
            Category = "Event";
            Prefix = "Spawn %amount%";
            CostSilverStore = 0;
        }

        public override bool IsDrop => true;

        public override List<Thing> GenerateThings(int amount, string boughtBy)
        {
            var weaponThingDefs = DefDatabase<ThingDef>.AllDefs.Where(def => { return def.equipmentType == EquipmentType.Primary; });

            var randomWeaponDefList = weaponThingDefs.ToList().TakeRandom(amount);
            var weaponThings = randomWeaponDefList.Select(weaponDef => {
                var stuffForThing = GenStuff.RandomStuffFor(weaponDef);
                var thing =  ThingMaker.MakeThing(weaponDef, stuffForThing);
                thing.SetForbidden(true);

                var thingQualityComp = thing.TryGetComp<CompQuality>();
                if(thingQualityComp != null)
                {
                    Array qualityValues = Enum.GetValues(typeof(QualityCategory));
                    QualityCategory randomQuality = (QualityCategory)qualityValues.GetValue(Rand.Range(0, qualityValues.Length));

                    thingQualityComp.SetQuality(randomQuality, ArtGenerationContext.Colony);
                }
                return thing;
            });

            return weaponThings.ToList();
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
                .Where(def => def.equipmentType == EquipmentType.Primary)
                .ToList().TakeRandom(amount);
            return defs.Sum(d => d.BaseMarketValue);
        }
    }
}
