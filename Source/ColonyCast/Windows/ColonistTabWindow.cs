using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace ColonyCast
{
    // Bottom-panel ColonyCast tab.
    // Sections: Colonists (roster + pawn details) and Connection (status/pairing).
    // Status follows the agreed scheme: grey = no key, orange = connecting,
    // red = not connected, green = connected.
    public class ColonistTabWindow : MainTabWindow
    {
        private enum Section { Colonists, Connection }

        private Section section = Section.Colonists;
        private Vector2 scrollPos = Vector2.zero;
        private string selectedThingId;

        public override Vector2 RequestedTabSize => new Vector2(860f, 580f);

        private static Color StatusColor(out string label)
        {
            if (string.IsNullOrEmpty(ColonyCastSettings.secret))
            {
                label = "Нет ключа";
                return new Color(0.55f, 0.55f, 0.55f);
            }
            if (ServerInitialise.Connecting)
            {
                label = "Подключение…";
                return new Color(0.95f, 0.6f, 0.15f);
            }
            if (ColonyCastSettings.initialiseSuccessful)
            {
                label = "Подключено";
                return new Color(0.35f, 0.85f, 0.4f);
            }
            label = "Не подключён";
            return new Color(0.9f, 0.3f, 0.3f);
        }

        public override void DoWindowContents(Rect inRect)
        {
            // Header: title left, connection status (dot + label) right.
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, 320f, 32f), "ColonyCast");
            Text.Font = GameFont.Small;

            Color dotColor = StatusColor(out var statusLabel);
            float dotX = inRect.width - 190f;
            Widgets.DrawBoxSolid(new Rect(dotX, 10f, 11f, 11f), dotColor);
            Widgets.Label(new Rect(dotX + 17f, 5f, 170f, 24f), statusLabel);

            // Section tabs with an underline on the active one.
            float tabsY = 36f;
            var colonistsRect = new Rect(0f, tabsY, 160f, 28f);
            var connectionRect = new Rect(168f, tabsY, 160f, 28f);
            if (Widgets.ButtonText(colonistsRect, "Colonists"))
                section = Section.Colonists;
            if (Widgets.ButtonText(connectionRect, "Connection"))
                section = Section.Connection;
            if (section == Section.Colonists)
                Widgets.DrawLineHorizontal(colonistsRect.x, tabsY + 30f, colonistsRect.width);
            else
                Widgets.DrawLineHorizontal(connectionRect.x, tabsY + 30f, connectionRect.width);

            Rect body = new Rect(0f, tabsY + 40f, inRect.width, inRect.height - tabsY - 40f);
            if (section == Section.Colonists)
                DrawColonists(body);
            else
                DrawConnection(body);
        }

        private void DrawConnection(Rect inRect)
        {
            float y = 6f;
            Color dotColor = StatusColor(out var statusLabel);
            Widgets.DrawBoxSolid(new Rect(0f, y + 3f, 11f, 11f), dotColor);
            Widgets.Label(new Rect(17f, y, 300f, 24f), "Подключение: " + statusLabel);
            y += 30f;

            Widgets.Label(new Rect(0f, y, inRect.width, 24f), "Server URL: " + ColonyCastSettings.serverUrl);
            y += 26f;

            string masked = string.IsNullOrEmpty(ColonyCastSettings.secret)
                ? "(не задан)"
                : new string('•', ColonyCastSettings.secret.Length);
            Widgets.Label(new Rect(0f, y, inRect.width, 24f), "Secret: " + masked);
            y += 26f;

            Widgets.Label(new Rect(0f, y, inRect.width, 24f),
                "Silver per 2 minutes: " + ColonyCastSettings.silverAwardPoints);
            y += 34f;

            if (Widgets.ButtonText(new Rect(0f, y, 170f, 30f), "Reconnect"))
            {
                ServerInitialise.Init();
            }
            y += 42f;

            Widgets.Label(new Rect(0f, y, inRect.width, 60f),
                "Pairing: open the ColonyCast extension configuration page on your Twitch channel, " +
                "copy the secret there and paste it into the mod settings (Options → Mod Settings → ColonyCast).");
        }

        private void DrawColonists(Rect inRect)
        {
            if (Find.CurrentMap == null)
            {
                Widgets.Label(inRect, "No colony loaded on a map right now. Bindings from the last sync are kept in the save.");
                return;
            }

            var registry = ColonistRegistryComponent.Get();
            var entries = registry != null ? registry.CollectEntries() : new List<ColonistRosterEntry>();

            // Alive pawn / corpse lookups by ThingID for portraits and selection.
            var pawnById = new Dictionary<string, Pawn>();
            foreach (var p in Find.CurrentMap.mapPawns.AllPawnsSpawned)
            {
                if (p != null) pawnById[p.ThingID] = p;
            }
            var corpsePawnById = new Dictionary<string, Pawn>();
            foreach (var t in Find.CurrentMap.listerThings.AllThings)
            {
                if (t is Corpse corpse && corpse.InnerPawn != null)
                    corpsePawnById[corpse.InnerPawn.ThingID] = corpse.InnerPawn;
            }

            bool hasSelection = !string.IsNullOrEmpty(selectedThingId);
            Rect listRect = hasSelection
                ? new Rect(0f, 0f, inRect.width * 0.56f, inRect.height)
                : inRect;

            float rowH = 54f;
            float viewHeight = entries.Count * rowH + 10f;
            Rect viewRect = new Rect(0f, 0f, listRect.width - 18f, viewHeight);
            Widgets.BeginScrollView(listRect, ref scrollPos, viewRect);

            float y = 4f;
            foreach (var e in entries
                .OrderBy(x => x.status == "alive" ? 0 : x.status == "dead" ? 1 : 2)
                .ThenBy(x => x.name ?? x.thingId))
            {
                Rect rowRect = new Rect(6f, y, viewRect.width - 12f, rowH - 6f);
                if (selectedThingId == e.thingId)
                {
                    Widgets.DrawBoxSolid(rowRect, new Color(0.16f, 0.22f, 0.34f, 0.85f));
                }

                // Portrait (alive pawns only).
                if (pawnById.TryGetValue(e.thingId, out var pawn) && !pawn.Dead)
                {
                    var tex = PortraitsCache.Get(pawn, new Vector2(42f, 42f), pawn.Rotation);
                    if (tex != null) GUI.DrawTexture(new Rect(4f, y + 2f, 42f, 42f), tex);
                }

                ColonistBinding binding = null;
                if (registry != null) registry.bindings.TryGetValue(e.thingId, out binding);

                Text.Font = GameFont.Medium;
                Widgets.Label(new Rect(54f, y, rowRect.width - 160f, 24f), e.name ?? e.thingId);
                Text.Font = GameFont.Small;
                string statusText = e.status == "alive" ? "Alive" : e.status == "dead" ? "Dead" : "Archived";
                string boundText = binding != null && binding.IsBound
                    ? "→ " + (binding.displayName ?? binding.userId ?? binding.opaqueId)
                    : "Not bound";
                Widgets.Label(new Rect(54f, y + 24f, rowRect.width - 160f, 20f), $"{statusText} · {boundText}");

                if (pawnById.TryGetValue(e.thingId, out var selPawn) && !selPawn.Dead)
                {
                    if (Widgets.ButtonText(new Rect(rowRect.x + rowRect.width - 96f, y + 12f, 92f, 26f), "Select"))
                    {
                        SelectPawn(selPawn);
                    }
                }

                // Whole-row click opens the details panel (excluding the Select button area).
                var clickRect = new Rect(rowRect.x, rowRect.y, rowRect.width - 104f, rowRect.height);
                if (Widgets.ButtonInvisible(clickRect))
                {
                    selectedThingId = e.thingId;
                }

                y += rowH;
            }
            if (entries.Count == 0)
            {
                Widgets.Label(new Rect(6f, y, viewRect.width, 24f), "No colonists found yet. They appear here after the first roster sync (about a minute after connecting).");
            }
            Widgets.EndScrollView();

            if (hasSelection)
            {
                float detailsX = listRect.width + 10f;
                Widgets.DrawLineVertical(detailsX - 5f, 0f, inRect.height);
                Rect detailsRect = new Rect(detailsX + 4f, 0f, inRect.width - detailsX - 4f, inRect.height);
                DrawPawnDetails(detailsRect, selectedThingId, registry, pawnById, corpsePawnById);
            }
        }

        private void DrawPawnDetails(Rect inRect, string thingId, ColonistRegistryComponent registry,
            Dictionary<string, Pawn> pawnById, Dictionary<string, Pawn> corpsePawnById)
        {
            pawnById.TryGetValue(thingId, out var pawn);
            corpsePawnById.TryGetValue(thingId, out var corpsePawn);
            var shown = pawn ?? corpsePawn;

            ColonistBinding binding = null;
            if (registry != null) registry.bindings.TryGetValue(thingId, out binding);
            string displayName = shown?.Name?.ToStringFull ?? binding?.pawnName ?? thingId;

            float y = 2f;
            if (shown != null && !shown.Dead)
            {
                var tex = PortraitsCache.Get(shown, new Vector2(84f, 84f), shown.Rotation);
                if (tex != null) GUI.DrawTexture(new Rect(0f, y, 84f, 84f), tex);
                y += 92f;
            }

            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, y, inRect.width, 26f), displayName);
            Text.Font = GameFont.Small;
            y += 28f;

            string status = binding?.status ?? (shown == null ? "Archived" : shown.Dead ? "Dead" : "Alive");
            Widgets.Label(new Rect(0f, y, inRect.width, 22f), "Status: " + status);
            y += 22f;

            string bound = binding != null && binding.IsBound
                ? (binding.displayName ?? binding.userId ?? binding.opaqueId) + "  (" + (binding.boundSource ?? "auto") + ")"
                : "Not bound";
            Widgets.Label(new Rect(0f, y, inRect.width, 22f), "Bound to: " + bound);
            y += 30f;

            if (shown != null && !shown.Dead)
            {
                Widgets.Label(new Rect(0f, y, inRect.width, 22f),
                    "Conditions: " + shown.health.hediffSet.hediffs.Count);
                y += 22f;
                if (shown.needs?.mood != null)
                {
                    Widgets.Label(new Rect(0f, y, inRect.width, 22f),
                        "Mood: " + Math.Round(shown.needs.mood.CurLevelPercentage * 100f) + "%");
                    y += 22f;
                }
                y += 8f;
                Widgets.Label(new Rect(0f, y, inRect.width, 24f), "Top skills");
                y += 24f;
                var topSkills = shown.skills.skills
                    .OrderByDescending(s => s.Level)
                    .Take(5)
                    .ToList();
                foreach (var sk in topSkills)
                {
                    Widgets.Label(new Rect(12f, y, inRect.width - 12f, 20f),
                        $"{sk.def.skillLabel} — {sk.Level}");
                    y += 20f;
                }
                y += 10f;
                if (Widgets.ButtonText(new Rect(0f, y, 170f, 30f), "Select pawn"))
                {
                    SelectPawn(shown);
                }
                y += 40f;
            }

            Widgets.Label(new Rect(0f, y, inRect.width, 44f),
                "Manual rebinding arrives in the next update.");

            if (Widgets.ButtonText(new Rect(0f, inRect.height - 34f, 110f, 28f), "Close"))
            {
                selectedThingId = null;
            }
        }

        private static void SelectPawn(Pawn pawn)
        {
            if (pawn == null) return;
            Find.Selector.Select(pawn);
            Find.CameraDriver.JumpToCurrentMapLoc(pawn.Position);
        }
    }
}
