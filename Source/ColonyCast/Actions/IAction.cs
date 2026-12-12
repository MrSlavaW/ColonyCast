using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Verse;

namespace ColonyCast
{
    public interface IAction
    {
        string Name { get; set; }
        string Description { get; set; }
        string Category { get; set; }
        string Prefix { get; set; }
        bool ShouldShowAmount { get; set; }
        int LocalCooldownMs { get; set; }
        int GlobalCooldownMs { get; set; }
        int CostSilverStore { get; set; }
        string BitStoreSKU { get; set; }
        string ActionHash { get; set; }

        ValidCommand ToApiCall();
        void Execute(int amount, string boughtBy);

        // Drop-pool rewards: things/pawns the streamer places by clicking a
        // cell instead of them spawning automatically at the colony.
        bool IsDrop { get; }
        void ExecuteAt(int amount, string boughtBy, IntVec3 cell);
        List<Thing> GenerateThings(int amount, string boughtBy);
        string GenerateActionHash(string extraData = "");
    }
}
