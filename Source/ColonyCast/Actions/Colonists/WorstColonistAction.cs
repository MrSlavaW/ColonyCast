using Verse;

namespace ColonyCast
{
    class WorstColonistAction : Action
    {

        public WorstColonistAction()
        {
            Name = "Worst Colonist";
            Description = "For my friends Joeru707 and Myseenee";
            ShouldShowAmount = true;
            Category = "Colonists";
            Prefix = "Spawn %amount%";
            CostSilverStore = 2000;
        }

        public override bool IsDrop => true;

        public override System.Collections.Generic.List<Verse.Thing> GenerateThings(int amount, string boughtBy)
        {
            if (boughtBy == "Poll") boughtBy = null;
            return PawnCreationManager.generateWorstColonists(amount, boughtBy)
                .ConvertAll(p => (Verse.Thing)p);
        }

        private string Notification(int amount, string boughtBy)
        {
            if (boughtBy == "Poll")
            {
                return $"<color=#9147ff>By popular opinion</color>, your channel has given you {amount} of the worst possible colonist(s).";
            }
            return $"<color=#9147ff>{boughtBy}</color> purchased {amount} of the worst possible colonist(s).";
        }

        public override void Execute(int amount, string boughtBy)
        {
            DropPodManager.createDropOfThings(GenerateThings(amount, boughtBy), "Worst Colonist", Notification(amount, boughtBy));
        }

        public override void ExecuteAt(int amount, string boughtBy, Verse.IntVec3 cell)
        {
            DropPodManager.createDropAtThings(cell, GenerateThings(amount, boughtBy), "Worst Colonist", Notification(amount, boughtBy));
        }

        public override float MarketValueOf(int amount, string boughtBy)
        {
            return SumAndDestroy(GenerateThings(amount, "Poll"));
        }
    }
}
