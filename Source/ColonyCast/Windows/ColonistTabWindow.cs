using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace ColonyCast
{
    // Bottom-panel ColonyCast tab.
    // Sections: Colonists (portrait grid like the colonist bar + side details)
    // and Settings (gear button, right of the tabs row). Status dot in the
    // header: grey=no key / orange=connecting / red=disconnected / green=connected.
    [StaticConstructorOnStartup]
    public class ColonistTabWindow : MainTabWindow
    {
        private enum Section { Colonists, Settings }

        private static readonly Texture2D TexGear = ContentFinder<Texture2D>.Get("ColonyCastUI/gear");
        private readonly ColonyCastSettings settingsPage = new ColonyCastSettings();

        private Section section = Section.Colonists;
        private Vector2 scrollPos = Vector2.zero;
        private Vector2 settingsScrollPos = Vector2.zero;
        private Vector2 knownViewersScrollPos = Vector2.zero;
        private string selectedThingId;
        private string raffleFeedbackThingId;
        private string raffleFeedbackText;
        private bool showArchived;

        // Manual rebinding editor state (per selected pawn).
        private string rebindThingId;
        private bool rebindEditorOpen;
        private string rebindText = "";
        private string rebindFeedback;
        private List<ViewerEntry> knownViewers;
        private DateTime viewersFetchedUtc = DateTime.MinValue;
        private volatile List<ViewerEntry> pendingViewers;
        private volatile bool viewersFetchFailed;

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
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, 320f, 32f), "ColonyCast");
            Text.Font = GameFont.Small;

            Color dotColor = StatusColor(out var statusLabel);
            float dotX = inRect.width - 190f;
            Widgets.DrawBoxSolid(new Rect(dotX, 10f, 11f, 11f), dotColor);
            Widgets.Label(new Rect(dotX + 17f, 5f, 170f, 24f), statusLabel);

            float tabsY = 36f;
            var colonistsRect = new Rect(0f, tabsY, 160f, 28f);
            if (Widgets.ButtonText(colonistsRect, "Colonists"))
                section = Section.Colonists;
            int pendingDrops = PendingDropsComponent.Get()?.drops.Count ?? 0;
            var dropsRect = new Rect(168f, tabsY, 170f, 28f);
            if (Widgets.ButtonText(dropsRect, pendingDrops > 0 ? $"Drops ({pendingDrops})" : "Drops"))
                Find.WindowStack.Add(new DropsWindow());

            // Gear button at the right end of the tabs row -> Settings section.
            var gearRect = new Rect(inRect.width - 34f, tabsY, 28f, 28f);
            TooltipHandler.TipRegion(gearRect, "Settings");
            if (Widgets.ButtonImage(gearRect, TexGear))
                section = section == Section.Settings ? Section.Colonists : Section.Settings;

            if (section == Section.Colonists)
                Widgets.DrawLineHorizontal(colonistsRect.x, tabsY + 30f, colonistsRect.width);
            else if (section == Section.Settings)
                Widgets.DrawLineHorizontal(gearRect.x, tabsY + 30f, gearRect.width);

            Rect body = new Rect(0f, tabsY + 40f, inRect.width, inRect.height - tabsY - 40f);
            if (section == Section.Colonists)
                DrawColonists(body);
            else
                DrawSettings(body);
        }

        private void DrawSettings(Rect inRect)
        {
            // Scrollable wrapper so extra rows (Grant silver, Base limit, etc.) never clip off-screen.
            Rect viewRect = new Rect(0f, 0f, inRect.width - 18f, Math.Max(inRect.height, 640f));
            Widgets.BeginScrollView(inRect, ref settingsScrollPos, viewRect);
            Widgets.Label(new Rect(0f, 0f, viewRect.width, 44f),
                "Pairing: open the ColonyCast extension configuration page on your Twitch channel, " +
                "copy the secret there and paste it into the Secret field below.");
            var shifted = new Rect(0f, 44f, viewRect.width, viewRect.height - 44f);
            settingsPage.DoWindowContents(shifted);
            Widgets.EndScrollView();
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

            var alive = entries.Where(e => e.status == "alive").OrderBy(e => e.name).ToList();
            var dead = entries.Where(e => e.status == "dead").OrderBy(e => e.name).ToList();
            var archived = entries.Where(e => e.status == "gone" || e.status == "archived").OrderBy(e => e.name).ToList();
            // Server-applied archived rows that are bound are also worth showing in the archive.
            if (registry != null)
            {
                foreach (var b in registry.bindings.Values)
                {
                    if (b.status == "archived" && !archived.Any(e => e.thingId == b.thingId))
                    {
                        archived.Add(new ColonistRosterEntry { thingId = b.thingId, name = b.pawnName, status = "archived" });
                    }
                }
            }

            bool hasSelection = !string.IsNullOrEmpty(selectedThingId);
            Rect listRect = hasSelection
                ? new Rect(inRect.x, inRect.y, inRect.width * 0.56f, inRect.height)
                : inRect;

            const float cardW = 96f;
            const float cardH = 104f;
            const float cardGap = 8f;
            float availW = listRect.width - 24f;
            int columns = Math.Max(1, (int)((availW + cardGap) / (cardW + cardGap)));
            float gridWidth = columns * cardW + (columns - 1) * cardGap;

            var shown = alive.Concat(dead).ToList();
            float archiveButtonH = archived.Count > 0 ? 30f : 0f;
            float archiveRowsH = showArchived ? archived.Count * 26f : 0f;
            float viewHeight = 10f + ((shown.Count + columns - 1) / Math.Max(1, columns)) * (cardH + cardGap)
                               + archiveButtonH + archiveRowsH + 16f;
            Rect viewRect = new Rect(0f, 0f, Math.Max(listRect.width - 18f, gridWidth + 12f), viewHeight);
            Widgets.BeginScrollView(listRect, ref scrollPos, viewRect);

            float y = 8f;
            for (int i = 0; i < shown.Count; i++)
            {
                var e = shown[i];
                int col = i % columns;
                int row = i / columns;
                float x = 6f + col * (cardW + cardGap);
                float cardY = y + row * (cardH + cardGap);
                Rect cardRect = new Rect(x, cardY, cardW, cardH);

                if (selectedThingId == e.thingId)
                {
                    Widgets.DrawBoxSolid(cardRect, new Color(0.16f, 0.22f, 0.34f, 0.9f));
                }
                Widgets.DrawBox(cardRect);

                // Portrait (alive only; dead/archived get a plain placeholder tile).
                if (pawnById.TryGetValue(e.thingId, out var pawn) && !pawn.Dead)
                {
                    var tex = PortraitsCache.Get(pawn, new Vector2(56f, 56f), Rot4.South);
                    if (tex != null) GUI.DrawTexture(new Rect(x + (cardW - 56f) / 2f, cardY + 6f, 56f, 56f), tex);
                }
                else
                {
                    Widgets.DrawBoxSolid(new Rect(x + (cardW - 56f) / 2f, cardY + 6f, 56f, 56f), new Color(0.25f, 0.25f, 0.28f));
                    Text.Anchor = TextAnchor.MiddleCenter;
                    Widgets.Label(new Rect(x, cardY + 22f, cardW, 24f), "✝");
                    Text.Anchor = TextAnchor.UpperLeft;
                }

                string shortName = pawnById.TryGetValue(e.thingId, out var p2) ? p2.LabelShort
                    : (corpsePawnById.TryGetValue(e.thingId, out var cp) ? cp.LabelShort : (e.name ?? e.thingId));
                Text.Anchor = TextAnchor.MiddleCenter;
                Widgets.Label(new Rect(x + 2f, cardY + 64f, cardW - 4f, 18f), shortName);
                Text.Font = GameFont.Tiny;
                Widgets.Label(new Rect(x + 2f, cardY + 82f, cardW - 4f, 16f),
                    e.status == "dead" ? "Dead" : BoundShort(registry, e.thingId));
                Text.Font = GameFont.Small;
                Text.Anchor = TextAnchor.UpperLeft;

                if (Widgets.ButtonInvisible(cardRect))
                {
                    selectedThingId = e.thingId;
                }
            }
            if (shown.Count == 0)
            {
                Widgets.Label(new Rect(6f, y, viewRect.width, 24f), "No colonists yet — they appear after the first roster sync.");
            }

            float afterGridY = y + ((shown.Count + columns - 1) / Math.Max(1, columns)) * (cardH + cardGap);
            if (archived.Count > 0)
            {
                string toggleLabel = (showArchived ? "Hide archived " : "Show archived ") + $"({archived.Count})";
                if (Widgets.ButtonText(new Rect(6f, afterGridY + 4f, 220f, 26f), toggleLabel))
                {
                    showArchived = !showArchived;
                }
                if (showArchived)
                {
                    float ay = afterGridY + archiveButtonH + 6f;
                    foreach (var e in archived)
                    {
                        string bound = BoundShort(registry, e.thingId);
                        if (Widgets.ButtonText(new Rect(6f, ay, viewRect.width - 12f, 22f),
                            $"{e.name ?? e.thingId}  ·  Archived · {bound}"))
                        {
                            selectedThingId = e.thingId;
                        }
                        ay += 26f;
                    }
                }
            }

            Widgets.EndScrollView();

            if (hasSelection)
            {
                float detailsX = listRect.x + listRect.width + 10f;
                Widgets.DrawLineVertical(detailsX - 5f, inRect.y, inRect.height);
                Rect detailsRect = new Rect(detailsX + 4f, inRect.y, inRect.x + inRect.width - detailsX - 4f, inRect.height);
                DrawPawnDetails(detailsRect, selectedThingId, registry, pawnById, corpsePawnById);
            }
        }

        private static string BoundShort(ColonistRegistryComponent registry, string thingId)
        {
            if (registry == null) return "Not bound";
            return registry.bindings.TryGetValue(thingId, out var b) && b.IsBound
                ? (b.displayName ?? b.userId ?? b.opaqueId)
                : "Not bound";
        }

        private void FetchViewersIfStale()
        {
            if (pendingViewers != null) return;
            if (knownViewers != null && DateTime.UtcNow - viewersFetchedUtc < TimeSpan.FromSeconds(30)) return;
            System.Threading.Tasks.Task.Run(() =>
            {
                var v = ColonyCastAPI.GetViewers();
                viewersFetchFailed = v == null;
                pendingViewers = v ?? new List<ViewerEntry>();
            });
        }

        private void DrawPawnDetails(Rect inRect, string thingId, ColonistRegistryComponent registry,
            Dictionary<string, Pawn> pawnById, Dictionary<string, Pawn> corpsePawnById)
        {
            float x0 = inRect.x;
            float top = inRect.y;

            pawnById.TryGetValue(thingId, out var pawn);
            corpsePawnById.TryGetValue(thingId, out var corpsePawn);
            var shown = pawn ?? corpsePawn;

            ColonistBinding binding = null;
            if (registry != null) registry.bindings.TryGetValue(thingId, out binding);
            string displayName = shown?.Name?.ToStringFull ?? binding?.pawnName ?? thingId;

            float y = top + 2f;
            if (shown != null && !shown.Dead)
            {
                var tex = PortraitsCache.Get(shown, new Vector2(84f, 84f), Rot4.South);
                if (tex != null) GUI.DrawTexture(new Rect(x0, y, 84f, 84f), tex);
                y += 92f;
            }

            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(x0, y, inRect.width, 26f), displayName);
            Text.Font = GameFont.Small;
            y += 28f;

            string status = binding?.status ?? (shown == null ? "Archived" : shown.Dead ? "Dead" : "Alive");
            Widgets.Label(new Rect(x0, y, inRect.width, 22f), "Status: " + status);
            y += 22f;

            string bound = binding != null && binding.IsBound
                ? (binding.displayName ?? binding.userId ?? binding.opaqueId) + "  (" + (binding.boundSource ?? "auto") + ")"
                : "Not bound";
            Widgets.Label(new Rect(x0, y, inRect.width, 22f), "Bound to: " + bound);
            y += 30f;

            // --- Manual binding (C4) ---
            if (rebindThingId != thingId)
            {
                rebindThingId = thingId;
                rebindEditorOpen = false;
                rebindText = "";
                rebindFeedback = null;
                knownViewers = null;
                pendingViewers = null;
                viewersFetchedUtc = DateTime.MinValue;
            }
            if (pendingViewers != null)
            {
                knownViewers = pendingViewers;
                pendingViewers = null;
                viewersFetchedUtc = DateTime.UtcNow;
                if (viewersFetchFailed) rebindFeedback = "Known viewers failed to load (server unreachable?).";
            }

            bool isBound = binding != null && binding.IsBound;
            if (Widgets.ButtonText(new Rect(x0, y, 150f, 28f), isBound ? "Rebind…" : "Bind to viewer…"))
            {
                rebindEditorOpen = !rebindEditorOpen;
                if (rebindEditorOpen) FetchViewersIfStale();
            }
            float bx = x0 + 158f;
            if (isBound && Widgets.ButtonText(new Rect(bx, y, 90f, 28f), "Unbind"))
            {
                bool ok = ColonyCastAPI.UnbindColonist(thingId);
                if (ok)
                {
                    registry?.ClearBindingLocal(thingId);
                    rebindFeedback = "Binding removed.";
                }
                else rebindFeedback = "Unbind failed (server unreachable?).";
            }
            bx += 98f;
            if (binding != null && binding.status != "archived" && (shown == null || shown.Dead) &&
                Widgets.ButtonText(new Rect(bx, y, 130f, 28f), "Archive record"))
            {
                var row = ColonyCastAPI.ArchiveColonist(thingId);
                if (row != null)
                {
                    registry?.ApplyRowLocally(row);
                    rebindFeedback = "Record archived.";
                }
                else rebindFeedback = "Archive failed (server unreachable?).";
            }
            y += 36f;

            if (rebindEditorOpen)
            {
                float fieldW = inRect.width - 118f;
                rebindText = Widgets.TextField(new Rect(x0, y, fieldW, 28f), rebindText, 25);
                if (Widgets.ButtonText(new Rect(x0 + fieldW + 8f, y, 110f, 28f), "Confirm bind"))
                {
                    string login = (rebindText ?? "").Trim().TrimStart('@');
                    if (string.IsNullOrEmpty(login))
                    {
                        rebindFeedback = "Enter a Twitch username first.";
                    }
                    else
                    {
                        var row = ColonyCastAPI.BindByLogin(thingId, login);
                        if (row != null)
                        {
                            registry?.ApplyRowLocally(row);
                            rebindFeedback = "Bound to " + (row.displayName ?? login) + ".";
                            rebindEditorOpen = false;
                        }
                        else rebindFeedback = "Bind failed: user not found or server unavailable (see log).";
                    }
                }
                y += 36f;

                if (knownViewers != null && knownViewers.Count > 0)
                {
                    Widgets.Label(new Rect(x0, y, inRect.width, 20f), $"Known viewers ({knownViewers.Count}, click to fill):");
                    y += 22f;
                    float rowH = 27f;
                    float totalH = knownViewers.Count * rowH;
                    float maxH = Mathf.Clamp(inRect.yMax - y - 90f, 60f, 180f);
                    float viewH = Mathf.Min(totalH, maxH);
                    var outerRect = new Rect(x0, y, inRect.width, viewH);
                    float innerW = totalH > viewH ? inRect.width - 18f : inRect.width;
                    var innerRect = new Rect(0f, 0f, innerW, totalH);
                    Widgets.BeginScrollView(outerRect, ref knownViewersScrollPos, innerRect);
                    float ry = 0f;
                    foreach (var v in knownViewers)
                    {
                        if (Widgets.ButtonText(new Rect(0f, ry, innerW, 24f), v.Label()))
                        {
                            rebindText = !string.IsNullOrEmpty(v.displayName) ? v.displayName : (v.userId ?? v.opaqueId ?? "");
                        }
                        ry += rowH;
                    }
                    Widgets.EndScrollView();
                    y += viewH + 6f;
                }
                else
                {
                    Widgets.Label(new Rect(x0, y, inRect.width, 20f), "No known viewers yet — type a Twitch username.");
                    y += 24f;
                }
            }

            if (!string.IsNullOrEmpty(rebindFeedback))
            {
                Widgets.Label(new Rect(x0, y, inRect.width, 40f), rebindFeedback);
                y += 44f;
            }

            if (shown != null && !shown.Dead)
            {
                if (Widgets.ButtonText(new Rect(x0, y, 190f, 32f), "Start raffle (2 min)"))
                {
                    bool ok = ColonyCastAPI.CreateRaffle(shown.ThingID, 120);
                    raffleFeedbackThingId = shown.ThingID;
                    raffleFeedbackText = ok
                        ? "Raffle open for 2 minutes — viewers enter in the Colonists tab."
                        : "Failed to start raffle (already open for this pawn, or server error — see log).";
                    Log.Message("ColonyCast: raffle start for " + (shown.Name?.ToStringFull ?? shown.ThingID) + " ok=" + ok);
                }
                y += 40f;
                if (raffleFeedbackThingId == thingId && !string.IsNullOrEmpty(raffleFeedbackText))
                {
                    Widgets.Label(new Rect(x0, y, inRect.width, 40f), raffleFeedbackText);
                    y += 44f;
                }
            }

            // (manual binding UI rendered above, under the "Bound to" line)

            if (Widgets.ButtonText(new Rect(x0, inRect.y + inRect.height - 34f, 110f, 28f), "Close"))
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
