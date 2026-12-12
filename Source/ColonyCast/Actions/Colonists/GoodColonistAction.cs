using Verse;

namespace ColonyCast
{
    class GoodColonistAction : Action
    {

        public GoodColonistAction()
        {
            Name = "Good Colonist";
            Description = "The Good in 'The Good, the Bad and the Ugly'";
            ShouldShowAmount = true;
            Category = "Colonists";
            Prefix = "Spawn %amount%";
            CostSilverStore = 4000;
        }

        public override bool IsDrop => true;

        public override System.Collections.Generic.List<Verse.Thing> GenerateThings(int amount, string boughtBy)
        {
            if (boughtBy == "Poll") boughtBy = null;
            return PawnCreationManager.generateGoodColonists(amount, boughtBy)
                .ConvertAll(p => (Verse.Thing)p);
        }

        public override void Execute(int amount, string boughtBy)
        {
            string notificationMessage;
            if (boughtBy == "Poll")
            {
                notificationMessage = $"<color=#9147ff>By popular opinion</color>, your channel has given you {amount} good colonist(s).";
            }
            else
            {
                notificationMessage = $"<color=#9147ff>{boughtBy}</color> purchased {amount} good colonist(s).";
            }
            DropPodManager.createDropOfThings(GenerateThings(amount, boughtBy), "Good Colonist", notificationMessage);
        }

        public override void ExecuteAt(int amount, string boughtBy, Verse.IntVec3 cell)
        {
            string notificationMessage;
            if (boughtBy == "Poll")
            {
                notificationMessage = $"<color=#9147ff>By popular opinion</color>, your channel has given you {amount} good colonist(s).";
            }
            else
            {
                notificationMessage = $"<color=#9147ff>{boughtBy}</color> purchased {amount} good colonist(s).";
            }
            DropPodManager.createDropAtThings(cell, GenerateThings(amount, boughtBy), "Good Colonist", notificationMessage);
        }

        public override float MarketValueOf(int amount, string boughtBy)
        {
            return SumAndDestroy(GenerateThings(amount, "Poll"));
        }
    }
}
