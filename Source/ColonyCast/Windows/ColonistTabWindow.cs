using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace ColonyCast
{
    // Bottom-panel ColonyCast tab: connection status + colonist roster/bindings overview.
    // Manual rebinding controls arrive in stage C4; this window is read-only for now
    // apart from Reconnect and pawn selection.
    public class ColonistTabWindow : MainTabWindow
    {
        private Vector2 scrollPos = Vector2.zero;

        public override Vector2 RequestedTabSize => new Vector2(760f, 560f);

        public override void DoWindowContents(Rect inRect)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 32f), "ColonyCast — Colonists");
            Text.Font = GameFont.Small;

            float curY = 38f;
            string status = ColonyCastSettings.initialiseSuccessful
                ? "<color=#7be382>Connected</color>"
                : "<color=#e67e7e>Disconnected</color>";
            Widgets.Label(new Rect(0f, curY, inRect.width - 170f, 24f),
                $"Status: {status}   Server: {ColonyCastSettings.serverUrl}");
            if (Widgets.ButtonText(new Rect(inRect.width - 160f, curY - 2f, 160f, 26f), "Reconnect"))
            {
                ServerInitialise.Init();
            }
            curY += 32f;
            Widgets.DrawLineHorizontal(inRect.x, curY, inRect.width);
            curY += 10f;

            Rect listRect = new Rect(0f, curY, inRect.width, inRect.height - curY);
            if (Find.CurrentMap == null)
            {
                Widgets.Label(listRect, "No colony loaded on a map right now. Bindings from the last sync are kept in the save.");
                return;
            }

            var registry = ColonistRegistryComponent.Get();
            var entries = registry != null
                ? registry.CollectEntries()
                : new List<ColonistRosterEntry>();

            // Alive pawn lookup for Select buttons.
            var pawnById = new Dictionary<string, Pawn>();
            foreach (var p in Find.CurrentMap.mapPawns.AllPawnsSpawned)
            {
                if (p != null) pawnById[p.ThingID] = p;
            }

            float viewHeight = entries.Count * 34f + 10f;
            Rect viewRect = new Rect(0f, 0f, listRect.width - 18f, viewHeight);
            Widgets.BeginScrollView(listRect, ref scrollPos, viewRect);

            float y = 4f;
            float listWidth = viewRect.width;
            foreach (var e in entries
                .OrderBy(x => x.status == "alive" ? 0 : x.status == "dead" ? 1 : 2)
                .ThenBy(x => x.name ?? x.thingId))
            {
                string boundText = "Unbound";
                if (registry != null && registry.bindings.TryGetValue(e.thingId, out var b) && b.IsBound)
                {
                    boundText = b.displayName ?? b.userId ?? b.opaqueId ?? "Bound";
                }
                string statusText = e.status == "alive" ? "Alive" : e.status == "dead" ? "Dead" : "Archived";
                string line = $"{e.name ?? e.thingId}    [{statusText}]    ->    {boundText}";
                Widgets.Label(new Rect(0f, y, listWidth - 104f, 24f), line);

                if (pawnById.TryGetValue(e.thingId, out var pawn) && !pawn.Dead)
                {
                    if (Widgets.ButtonText(new Rect(listWidth - 96f, y - 2f, 92f, 24f), "Select"))
                    {
                        Find.Selector.Select(pawn);
                    }
                }
                y += 34f;
            }
            if (entries.Count == 0)
            {
                Widgets.Label(new Rect(0f, y, listWidth, 24f), "No colonists found yet. They appear here after the first roster sync.");
            }

            Widgets.EndScrollView();
        }
    }
}
