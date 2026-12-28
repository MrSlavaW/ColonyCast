namespace ColonyCast
{
    // Test stub for Channel Points E2E: notification letter only, no gameplay effect.
    class ChannelPointsTestAction : Action
    {
        public ChannelPointsTestAction()
        {
            Name = "Channel Points Test";
            Description = "Test stub: shows a notification letter only, no gameplay effect (Channel Points E2E).";
            Category = "Event";
            Prefix = "Trigger";
            CostSilverStore = 0;
            LocalCooldownMs = 0;
            GlobalCooldownMs = 0;
        }

        public override void Execute(int amount, string boughtBy)
        {
            string msg = amount > 1
                ? "{0} redeemed a Channel Points reward x" + amount + " (test stub - nothing happened)."
                : "{0} redeemed a Channel Points reward (test stub - nothing happened).";
            AlertManager.NormalEventNotification(msg, boughtBy);
        }
    }
}
