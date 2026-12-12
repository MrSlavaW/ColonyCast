using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Verse;

namespace ColonyCast { 
    public abstract class Action : IAction
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public string Category { get; set; } = "Other";
        public string Prefix { get; set; } = "Spawn";
        public bool ShouldShowAmount { get; set; } = false;
        public int LocalCooldownMs { get; set; } = 120000;
        public int GlobalCooldownMs { get; set; } = 60000;
        public int CostSilverStore { get; set; } = 0;
        public string BitStoreSKU { get; set; } = "";
        public string ActionHash { get; set; } = "";

        public string GenerateActionHash(string extraData = "")
        {
            var input = $"{Name}{Description}{Category}{Prefix}{extraData}";
            var hash = SHA1.HashData(Encoding.UTF8.GetBytes(input));

            StringBuilder sb = new StringBuilder();
            foreach (byte b in hash) sb.Append(b.ToString("X2"));

            ActionHash = sb.ToString();
            return ActionHash;
        }

        public ValidCommand ToApiCall()
        {
            return new ValidCommand
            {
                name = Name,
                description = Description,
                category = Category,
                prefix = Prefix,
                shouldShowAmount = ShouldShowAmount,
                actionHash = GenerateActionHash(),
                localCooldownMs = LocalCooldownMs,
                globalCooldownMs = GlobalCooldownMs,
                costSilverStore = CostSilverStore,
                bitStoreSKU = BitStoreSKU
            };
        }



        public abstract void Execute(int amount, string boughtBy);

        // Drop-pool defaults: events execute immediately; pooled actions override.
        public virtual bool IsDrop => false;

        public virtual void ExecuteAt(int amount, string boughtBy, IntVec3 cell)
        {
            Execute(amount, boughtBy);
        }

        public virtual List<Thing> GenerateThings(int amount, string boughtBy)
        {
            return null;
        }

        // Market value for pool "Convert" (silver items). -1 = not convertible.
        public virtual float MarketValueOf(int amount, string boughtBy)
        {
            return -1f;
        }

        protected static float SumAndDestroy(List<Thing> things)
        {
            if (things == null) return -1f;
            float total = 0f;
            foreach (var t in things)
            {
                total += t.MarketValue;
                t.Destroy(DestroyMode.Vanish);
            }
            return total;
        }


    }
}
