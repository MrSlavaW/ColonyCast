using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace ColonyCast
{
    [StaticConstructorOnStartup]
    public static class DropsWidgetPatch
    {
        static DropsWidgetPatch()
        {
            var harmony = new Harmony("mrslavav.colonycast.dropswidget");
            harmony.PatchAll();
        }
    }

    [HarmonyPatch(typeof(GlobalControlsUtility), nameof(GlobalControlsUtility.DoRealtimeClock))]
    public static class Patch_GlobalControls_DoRealtimeClock
    {
        public static void Postfix(float leftX, float width, ref float curBaseY)
        {
            var comp = PendingDropsComponent.Get();
            if (comp?.drops == null || comp.drops.Count == 0) return;

            float h = 24f;
            Rect rect = new Rect(leftX, curBaseY - h, width, h);

            Widgets.DrawHighlightIfMouseover(rect);
            var oldAnchor = Text.Anchor;
            var oldFont = Text.Font;
            var oldColor = GUI.color;
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleRight;
            GUI.color = new Color(0.95f, 0.85f, 1f);
            Widgets.Label(rect, $"Drops: {comp.drops.Count}");
            GUI.color = oldColor;
            Text.Anchor = oldAnchor;
            Text.Font = oldFont;

            if (Widgets.ButtonInvisible(rect))
            {
                if (Find.WindowStack.WindowOfType<DropsWindow>() != null)
                    Find.WindowStack.TryRemove(typeof(DropsWindow));
                else
                    Find.WindowStack.Add(new DropsWindow());
            }

            curBaseY -= h;
        }
    }
}
