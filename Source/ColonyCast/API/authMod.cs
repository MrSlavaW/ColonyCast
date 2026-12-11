using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ColonyCast
{
    public class AuthMod
    {
        public string secret = ColonyCastSettings.secret;
        public string colonyId;
    }

    public class AuthModResponse
    {
        public string token { get; set; }
    }
}