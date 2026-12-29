using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ColonyCast.API
{
    public class Config
    {
#pragma warning disable IDE1006 // Naming Styles
        public int silverAwardPoints { get; set; }
        public int purchaseLimit { get; set; }
        public string purchaseLimitMode { get; set; }
        public int purchaseBaseLimit { get; set; }
        public string purchaseStreamStartMode { get; set; }


        //public int silverAwardTimeMs { get; set; }
#pragma warning restore IDE1006 // Naming Styles
    }
}
