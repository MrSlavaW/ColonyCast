using System.Collections.Generic;
using Verse;

namespace ColonyCast.CustomEvents
{
    public class CustomEventAction : Action, IAction
    {
        public readonly CustomEventDef Def;

        public CustomEventAction(CustomEventDef def)
        {
            Def = def;
            Name = def.name;
            Description = string.IsNullOrEmpty(def.description) ? $"Custom event ({def.steps?.Count ?? 0} steps)" : def.description;
            Category = string.IsNullOrEmpty(def.category) ? "Custom" : def.category;
            Prefix = "Trigger";
            ShouldShowAmount = false;
            LocalCooldownMs = def.localCooldownMs;
            GlobalCooldownMs = def.globalCooldownMs;
            CostSilverStore = def.costSilverStore;
            BitStoreSKU = "";
            ActionHash = def.ActionHash;
        }

        public new string GenerateActionHash(string extraData = "")
        {
            return Def.ActionHash;
        }

        public override void Execute(int amount, string boughtBy)
        {
            CustomEventExecutor.TriggerEvent(Def, amount, boughtBy);
        }

        public new ValidCommand ToApiCall()
        {
            return new ValidCommand
            {
                name = Name,
                description = Description,
                category = Category,
                prefix = Prefix,
                shouldShowAmount = ShouldShowAmount,
                actionHash = Def.ActionHash,
                localCooldownMs = LocalCooldownMs,
                globalCooldownMs = GlobalCooldownMs,
                costSilverStore = CostSilverStore,
                bitStoreSKU = BitStoreSKU
            };
        }
    }
}
