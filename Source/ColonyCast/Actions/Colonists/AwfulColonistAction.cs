using Verse;

namespace ColonyCast
{
    class AwfulColonistAction : Action
    {

        public AwfulColonistAction()
        {
            Name = "Awful Colonist";
            Description = "Well, they might be useful for parts....";
            ShouldShowAmount = true;
            Category = "Colonists";
            Prefix = "Spawn %amount%";
            CostSilverStore = 1000;
    }

        public override bool IsDrop => true;

        public override System.Collections.Generic.List<Verse.Thing> GenerateThings(int amount, string boughtBy)
        {
            if (boughtBy == "Poll") boughtBy = null;
            return PawnCreationManager.generateAwfulColonists(amount, boughtBy)
                .ConvertAll(p => (Verse.Thing)p);
        }

        private string Notification(int amount, string boughtBy)
        {
            if (boughtBy == "Poll")
            {
                return $"<color=#9147ff>By popular opinion</color>, your channel has given you {amount} awful colonist(s).";
            }
            return $"<color=#9147ff>{boughtBy}</color> purchased {amount} awful colonist(s).";
        }

        public override void Execute(int amount, string boughtBy)
        {
            DropPodManager.createDropOfThings(GenerateThings(amount, boughtBy), "Awful Colonist", Notification(amount, boughtBy));
        }

        public override void ExecuteAt(int amount, string boughtBy, Verse.IntVec3 cell)
        {
            DropPodManager.createDropAtThings(cell, GenerateThings(amount, boughtBy), "Awful Colonist", Notification(amount, boughtBy));
        }

        public override float MarketValueOf(int amount, string boughtBy)
        {
            return SumAndDestroy(GenerateThings(amount, "Poll"));
        }
    }
}
