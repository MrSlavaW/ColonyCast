using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ColonyCast
{
    public static class GearList
    {
        public static List<IAction> gearList = new List<IAction>
        {
            new RandomApparelAction(),
            new RandomWeaponAction()
        };
    }
}
