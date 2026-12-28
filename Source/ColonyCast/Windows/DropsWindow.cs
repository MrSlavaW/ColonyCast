using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace ColonyCast
{
    // Pending rewards pool: purchases and poll wins for things/pawns land here
    // instead of spawning at the colony. The streamer places each entry by
    // clicking a cell, refunds the buyer, converts it into colony silver, or
    // deletes it outright.
    [StaticConstructorOnStartup]
    public class DropsWindow : Window
    {
        private Vector2 scroll = Vector2.zero;

        private static readonly Texture2D TexPlace = ContentFinder<Texture2D>.Get("ColonyCastUI/place");
        private static readonly Texture2D TexRefund = ContentFinder<Texture2D>.Get("ColonyCastUI/refund");
        private static readonly Texture2D TexConvert = ContentFinder<Texture2D>.Get("ColonyCastUI/convert");
        private static readonly Texture2D TexDelete = ContentFinder<Texture2D>.Get("ColonyCastUI/delete");

        public DropsWindow()
        {
            draggable = true;
            doCloseButton = false;
            doCloseX = true;
            absorbInputAroundWindow = false;
        }

        public override Vector2 InitialSize => new Vector2(340f, 480f);

        public override void DoWindowContents(Rect inRect)
        {
            var comp = PendingDropsComponent.Get();
            var drops = comp?.drops;

            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 30f),
                $"Pending rewards ({drops?.Count ?? 0})");
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(0f, 30f, inRect.width, 36f),
                "Place = click a cell\nRefund = silver back · Convert = silver items");

            var outRect = new Rect(0f, 70f, inRect.width, inRect.height - 70f);
            if (drops == null || drops.Count == 0)
            {
                Widgets.Label(new Rect(0f, 78f, inRect.width, 60f),
                    "No pending rewards. Purchases and poll wins for things, animals and colonists will appear here.");
                return;
            }

            float rowH = 54f;
            var viewRect = new Rect(0f, 0f, outRect.width - 16f, drops.Count * rowH);
            Widgets.BeginScrollView(outRect, ref scroll, viewRect);
            float y = 0f;
            // Snapshot: Refund/Delete remove entries during draw — iterating the
            // live list would throw "collection was modified" and pop the console.
            foreach (var drop in drops.ToList())
            {
                DrawRow(new Rect(0f, y, viewRect.width, rowH), drop);
                y += rowH;
            }
            Widgets.EndScrollView();
        }

        private void DrawRow(Rect rect, PendingDrop drop)
        {
            string source = drop.source == "poll" ? "poll" : "store";
            string who = string.IsNullOrEmpty(drop.boughtBy) ? "?" : drop.boughtBy;
            DateTime when = drop.receivedTicks > 0 ? new DateTime(drop.receivedTicks) : DateTime.MinValue;
            string whenText = when == DateTime.MinValue ? "" : $" · {when:HH:mm}";
            Widgets.Label(new Rect(rect.x, rect.y + 1f, rect.width, 20f),
                $"{drop.name} x{drop.amount}");
            Widgets.Label(new Rect(rect.x, rect.y + 24f, 152f, 20f),
                $"{who} ({source}){whenText}");

            float x = rect.x + 160f;
            float bw = 30f;
            if (IconButton(new Rect(x, rect.y + 12f, bw, bw), TexPlace, "Place here (click a cell)"))
            {
                BeginTarget(drop, convert: false);
            }
            x += bw + 5f;
            bool canRefund = drop.source == "store" && drop.refundSilver > 0 && !string.IsNullOrEmpty(drop.buyerKey);
            if (canRefund && IconButton(new Rect(x, rect.y + 12f, bw, bw), TexRefund, $"Refund {drop.refundSilver} silver to {who}"))
            {
                bool ok = ColonyCastAPI.RefundSilver(drop.buyerKey, drop.refundSilver, drop.limitUnits);
                if (ok)
                {
                    PendingDropsComponent.SyncRemoveDrop(drop.id);
                    Messages.Message($"ColonyCast: refunded {drop.refundSilver} silver to {drop.boughtBy}.", MessageTypeDefOf.TaskCompletion, false);
                }
                else
                {
                    Messages.Message("ColonyCast: refund failed (server unreachable?).", MessageTypeDefOf.RejectInput, false);
                    Log.Warning("ColonyCast: refund failed for drop " + drop.id);
                }
            }
            x += bw + 5f;
            if (IconButton(new Rect(x, rect.y + 12f, bw, bw), TexConvert, "Convert to colony silver (click a cell)"))
            {
                BeginTarget(drop, convert: true);
            }
            x += bw + 5f;
            if (IconButton(new Rect(x, rect.y + 12f, bw, bw), TexDelete, "Delete without refund"))
            {
                PendingDropsComponent.SyncRemoveDrop(drop.id);
            }
        }

        private static bool IconButton(Rect rect, Texture2D tex, string tooltip)
        {
            TooltipHandler.TipRegion(rect, tooltip);
            return Widgets.ButtonImage(rect, tex);
        }

        private void BeginTarget(PendingDrop drop, bool convert)
        {
            Find.WindowStack.TryRemove(this);
            Find.Targeter.BeginTargeting(
                new TargetingParameters { canTargetLocations = true },
                delegate (LocalTargetInfo target)
                {
                    if (!target.Cell.IsValid || Find.CurrentMap == null) return;
                    if (convert) ConvertAt(drop, target.Cell);
                    else PlaceAt(drop, target.Cell);
                });
        }

        private bool TryGetAction(PendingDrop drop, out IAction action)
        {
            action = null;
            if (ActionList.actionLookup == null ||
                !ActionList.actionLookup.TryGetValue(drop.actionHash, out action))
            {
                Messages.Message($"ColonyCast: unknown reward '{drop.name}' (mod changed?) — entry kept, use Delete.", MessageTypeDefOf.RejectInput, false);
                return false;
            }
            return true;
        }

        private void PlaceAt(PendingDrop drop, IntVec3 cell)
        {
            if (!TryGetAction(drop, out var action)) return;
            try
            {
                action.ExecuteAt(drop.amount, drop.boughtBy, cell);
                PendingDropsComponent.SyncRemoveDrop(drop.id);
            }
            catch (Exception e)
            {
                Log.Error($"ColonyCast: placing '{drop.name}' failed: {e}");
                Messages.Message($"ColonyCast: placing '{drop.name}' failed (see log).", MessageTypeDefOf.RejectInput, false);
            }
        }

        private void ConvertAt(PendingDrop drop, IntVec3 cell)
        {
            if (!TryGetAction(drop, out var action)) return;
            float value = (action as Action)?.MarketValueOf(drop.amount, drop.boughtBy) ?? -1f;
            int silver = value > 0f ? (int)Math.Round(value) : 0;
            if (silver <= 0)
            {
                Messages.Message($"ColonyCast: '{drop.name}' cannot be converted to silver.", MessageTypeDefOf.RejectInput, false);
                return;
            }
            var stacks = new List<Thing>();
            int remaining = silver;
            int perStack = Math.Max(1, ThingDefOf.Silver.stackLimit);
            while (remaining > 0)
            {
                int chunk = Math.Min(remaining, perStack);
                Thing s = ThingMaker.MakeThing(ThingDefOf.Silver);
                s.stackCount = chunk;
                stacks.Add(s);
                remaining -= chunk;
            }
            try
            {
                DropPodManager.createDropAtThings(cell, stacks, "Converted to silver",
                    $"{drop.name} x{drop.amount} converted into {silver} silver for the colony.");
                PendingDropsComponent.SyncRemoveDrop(drop.id);
            }
            catch (Exception e)
            {
                Log.Error($"ColonyCast: converting '{drop.name}' failed: {e}");
                Messages.Message($"ColonyCast: converting '{drop.name}' failed (see log).", MessageTypeDefOf.RejectInput, false);
            }
        }
    }
}
