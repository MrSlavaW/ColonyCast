using UnityEngine;
using Verse;

namespace ColonyCast
{
    public class ColonyCastMod: Mod
    {
        ColonyCastSettings settings;


        public ColonyCastMod(ModContentPack content) : base(content)
        {
            this.settings = GetSettings<ColonyCastSettings>();
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            this.settings.DoWindowContents(inRect);
        }

        public override string SettingsCategory()
        {
            return "ColonyCast";
        }
    }
}
