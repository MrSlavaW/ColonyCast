using Verse;
using RimWorld;

namespace ColonyCast
{
    class DefaultColonistAction : Action
    {
        public DefaultColonistAction()
        {
            Name = "Generic Colonist";
            Description = "You don't like me, but I like you. Maybe you could grow to like me?";
            ShouldShowAmount = true;
            Category = "Colonists";
            Prefix = "Spawn %amount%";
            CostSilverStore = 2000;
        }

        public override bool IsDrop => true;

        public override System.Collections.Generic.List<Verse.Thing> GenerateThings(int amount, string boughtBy)
        {
            if (boughtBy == "Poll") boughtBy = null;
            return PawnCreationManager.generateDefaultColonists(amount, boughtBy)
                .ConvertAll(p => (Verse.Thing)p);
        }

        private string Notification(int amount, string boughtBy)
        {
            if (boughtBy == "Poll")
            {
                return $"<color=#9147ff>By popular opinion</color>, your channel has given you {amount} normal colonist(s).";
            }
            return $"<color=#9147ff>{boughtBy}</color> purchased {amount} normal colonist(s).";
        }

        public override void Execute(int amount, string boughtBy)
        {
            DropPodManager.createDropOfThings(GenerateThings(amount, boughtBy), "Normal Colonist", Notification(amount, boughtBy));
        }

        public override void ExecuteAt(int amount, string boughtBy, Verse.IntVec3 cell)
        {
            DropPodManager.createDropAtThings(cell, GenerateThings(amount, boughtBy), "Normal Colonist", Notification(amount, boughtBy));
        }

        public override float MarketValueOf(int amount, string boughtBy)
        {
            return SumAndDestroy(GenerateThings(amount, "Poll"));
        }
    }
}
