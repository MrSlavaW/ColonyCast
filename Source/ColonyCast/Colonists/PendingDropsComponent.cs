using System;
using System.Collections.Generic;
using System.Linq;
using Multiplayer.API;
using RimWorld;
using UnityEngine;
using Verse;

namespace ColonyCast
{
    // One pooled reward: a purchase or poll win the streamer places manually.
    // Persisted in the save; entries survive game restarts until placed,
    // refunded, converted or deleted from the Drops window.
    public class PendingDrop : IExposable
    {
        public string id;
        public string actionHash;
        public string name;
        public string category;
        public string source; // store | poll
        public string boughtBy;
        public string buyerKey; // stable identity for refunds ("o:<opaque>"), null for poll wins
        public int amount;
        public int refundSilver; // snapshot of price paid (store buys only)
        public int limitUnits; // purchase-limit units this entry consumed (refund gives them back)
        public long receivedTicks; // DateTime.UtcNow.Ticks

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref actionHash, "actionHash");
            Scribe_Values.Look(ref name, "name");
            Scribe_Values.Look(ref category, "category");
            Scribe_Values.Look(ref source, "source");
            Scribe_Values.Look(ref boughtBy, "boughtBy");
            Scribe_Values.Look(ref buyerKey, "buyerKey");
            Scribe_Values.Look(ref amount, "amount", 1);
            Scribe_Values.Look(ref refundSilver, "refundSilver", 0);
            Scribe_Values.Look(ref limitUnits, "limitUnits", 0);
            Scribe_Values.Look(ref receivedTicks, "receivedTicks", 0);
        }
    }

    public class PendingDropsComponent : GameComponent
    {
        public List<PendingDrop> drops = new List<PendingDrop>();

        public PendingDropsComponent(Game game)
        {
        }

        public static PendingDropsComponent Get()
        {
            return Current.Game?.GetComponent<PendingDropsComponent>();
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref drops, "pendingDrops", LookMode.Deep);
            if (drops == null) drops = new List<PendingDrop>();
        }

        public override void GameComponentOnGUI()
        {
            base.GameComponentOnGUI();
            if (Find.CurrentMap == null || drops == null || drops.Count == 0) return;

            // Vanilla-style right-aligned clickable readout sitting cleanly above the weather/temp block.
            float w = 180f;
            float h = 24f;
            float x = UI.screenWidth - w - 10f;
            float y = UI.screenHeight - 308f;
            Rect rect = new Rect(x, y, w, h);

            Widgets.DrawHighlightIfMouseover(rect);
            var oldAnchor = Text.Anchor;
            var oldFont = Text.Font;
            var oldColor = GUI.color;
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleRight;
            GUI.color = new Color(0.95f, 0.85f, 1f);
            Widgets.Label(rect, $"Drops: {drops.Count}");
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
        }

        public override void GameComponentTick()
        {
            base.GameComponentTick();
            // Hotkey toggles the Drops window (bound in RimWorld options).
            var def = DefDatabase<KeyBindingDef>.GetNamed("ColonyCast_OpenDrops", false);
            if (def != null && def.JustPressed)
            {
                if (Find.WindowStack.WindowOfType<DropsWindow>() != null)
                {
                    Find.WindowStack.TryRemove(typeof(DropsWindow));
                }
                else
                {
                    Find.WindowStack.Add(new DropsWindow());
                }
            }
        }

        [SyncMethod]
        public static void SyncAddDrop(PendingDrop drop)
        {
            var c = Get();
            if (c == null || drop == null) return;
            if (!c.drops.Any(d => d.id == drop.id)) c.drops.Add(drop);
        }

        [SyncMethod]
        public static void SyncRemoveDrop(string id)
        {
            var c = Get();
            c?.drops.RemoveAll(d => d.id == id);
        }
    }
}
