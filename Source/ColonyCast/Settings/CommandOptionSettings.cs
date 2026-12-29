using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace ColonyCast.Settings
{
    class CommandOptionSettings : Window
    {
        private const float RowHeight = 32f;

        private Vector2 scrollPosition = Vector2.zero;
        private Vector2 chipScroll = Vector2.zero;
        private CommandOptionList cachedCommandOptionList;
        private List<CommandOption> commandOptions = new List<CommandOption>();
        private List<CommandOption> filteredRows = new List<CommandOption>();
        private List<string> actionCategories = new List<string>();
        private Dictionary<string, IAction> actionCache = new Dictionary<string, IAction>();
        private Dictionary<string, ThingDef> thingDefByName = new Dictionary<string, ThingDef>(StringComparer.OrdinalIgnoreCase);

        private string searchQuery = "";
        private string lastSearchQuery = null;
        private string currentCategory = "All";
        private string lastCategory = null;
        private string sortBy = "Name";
        private bool sortAsc = true;

        // Per-row numeric buffers (keyed by actionHash)
        private Dictionary<string, string> priceBuffers = new Dictionary<string, string>();
        private Dictionary<string, string> localCdBuffers = new Dictionary<string, string>();
        private Dictionary<string, string> globalCdBuffers = new Dictionary<string, string>();

        // Bulk edit state
        private int bulkPrice = 100;
        private string bulkPriceBuf = "100";
        private int bulkLocalCdSec = 0;
        private string bulkLocalCdBuf = "0";
        private int bulkGlobalCdSec = 0;
        private string bulkGlobalCdBuf = "0";

        private bool saved = false;

        public override Vector2 InitialSize => new Vector2(1020f, 700f);

        public CommandOptionSettings()
        {
            doCloseX = true;
            doCloseButton = false;
            forcePause = true;
            absorbInputAroundWindow = true;

            var src = CommandOptionListController.commandOptionList;
            cachedCommandOptionList = src != null ? (CommandOptionList)src.Clone() : new CommandOptionList();
            commandOptions = new List<CommandOption>();

            if (cachedCommandOptionList.commandOptions != null)
            {
                foreach (var opt in cachedCommandOptionList.commandOptions)
                {
                    if (opt == null || string.IsNullOrEmpty(opt.actionHash)) continue;
                    var action = opt.Action();
                    if (action == null) continue; // skip stale hashes from removed mods
                    var clone = (CommandOption)opt.Clone();
                    commandOptions.Add(clone);
                    actionCache[clone.actionHash] = action;
                }
            }

            actionCategories = commandOptions
                .Select(o => actionCache[o.actionHash].Category ?? "Other")
                .Distinct()
                .OrderBy(c => c)
                .Prepend("All")
                .ToList();

            foreach (var def in DefDatabase<ThingDef>.AllDefsListForReading)
            {
                if (!string.IsNullOrEmpty(def.defName) && !thingDefByName.ContainsKey(def.defName))
                    thingDefByName[def.defName] = def;
                if (!string.IsNullOrEmpty(def.label) && !thingDefByName.ContainsKey(def.label))
                    thingDefByName[def.label] = def;
            }

            UpdateFilteredRows(true);
        }

        public override void Close(bool doCloseSound = true)
        {
            if (!saved) SaveChanges();
            base.Close(doCloseSound);
        }

        private void SaveChanges()
        {
            saved = true;
            var current = CommandOptionListController.commandOptionList;
            if (current?.commandOptions == null) return;

            var origByHash = new Dictionary<string, CommandOption>();
            foreach (var o in current.commandOptions)
            {
                if (o != null && !string.IsNullOrEmpty(o.actionHash))
                    origByHash[o.actionHash] = o;
            }

            var changed = new List<CommandOption>();
            foreach (var opt in commandOptions)
            {
                if (!origByHash.TryGetValue(opt.actionHash, out var orig))
                {
                    changed.Add(opt);
                    continue;
                }
                if (opt.costSilverStore != orig.costSilverStore ||
                    opt.localCooldownMs != orig.localCooldownMs ||
                    opt.globalCooldownMs != orig.globalCooldownMs ||
                    opt.storeEnabled != orig.storeEnabled)
                {
                    changed.Add(opt);
                }
            }

            if (changed.Count == 0) return;

            var updated = new CommandOptionList { commandOptions = changed };
            ColonyCastAPI.PostUpdatedCommandOptions(updated);
            LoadedModManager.GetMod<ColonyCastMod>()?.WriteSettings();

            cachedCommandOptionList.commandOptions = commandOptions;
            CommandOptionListController.commandOptionList = cachedCommandOptionList;
        }

        public override void DoWindowContents(Rect inRect)
        {
            UpdateFilteredRows(false);

            float y = 0f;

            // Header
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, y, 420f, 30f), "<b>Loyalty Store</b> — Items");
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(420f, y + 6f, 260f, 24f), $"Showing {filteredRows.Count} / {commandOptions.Count}");
            if (Widgets.ButtonText(new Rect(inRect.width - 280f, y, 130f, 28f), "Revert changes"))
            {
                ReloadFromController();
                return;
            }
            if (Widgets.ButtonText(new Rect(inRect.width - 140f, y, 140f, 28f), "Save & Close"))
            {
                SaveChanges();
                Close(true);
                return;
            }
            y += 36f;

            // Search row
            Widgets.Label(new Rect(0f, y + 4f, 60f, 24f), "Search:");
            searchQuery = Widgets.TextField(new Rect(62f, y, 320f, 26f), searchQuery ?? "");
            if (Widgets.ButtonText(new Rect(390f, y, 60f, 26f), "Clear"))
            {
                searchQuery = "";
            }
            y += 34f;

            // Category chips wrapped into multiple rows (no horizontal clipping)
            float cx = 0f;
            float cy = y;
            float chipH = 24f;
            float chipGap = 4f;
            foreach (var cat in actionCategories)
            {
                float cw = Math.Max(60f, Text.CalcSize(cat).x + 20f);
                if (cx > 0f && cx + cw > inRect.width)
                {
                    cx = 0f;
                    cy += chipH + chipGap;
                }
                var btnRect = new Rect(cx, cy, cw, chipH);
                bool active = cat == currentCategory;
                var prevColor = GUI.color;
                if (active) GUI.color = new Color(0.4f, 0.9f, 0.5f);
                if (Widgets.ButtonText(btnRect, cat))
                {
                    currentCategory = cat;
                    scrollPosition = Vector2.zero;
                }
                GUI.color = prevColor;
                cx += cw + chipGap;
            }
            y = cy + chipH + 8f;

            // Column coordinates shared by bulk row, header row, and virtualized rows
            float colOn = 2f;
            float colIcon = 30f;
            float colName = 62f;
            float colCat = 370f;
            float colPrice = 540f;
            float colLocal = 680f;
            float colGlobal = 820f;

            // Bulk actions bar aligned directly above columns
            Widgets.DrawBoxSolid(new Rect(0f, y, inRect.width, 34f), new Color(1f, 1f, 1f, 0.05f));
            Widgets.Label(new Rect(6f, y + 7f, 66f, 22f), "Bulk:");
            if (Widgets.ButtonText(new Rect(72f, y + 5f, 78f, 24f), "Enable all"))
            {
                foreach (var o in filteredRows) o.storeEnabled = true;
            }
            if (Widgets.ButtonText(new Rect(154f, y + 5f, 82f, 24f), "Disable all"))
            {
                foreach (var o in filteredRows) o.storeEnabled = false;
            }

            Widgets.TextFieldNumeric(new Rect(colPrice, y + 5f, 64f, 24f), ref bulkPrice, ref bulkPriceBuf, 0);
            if (Widgets.ButtonText(new Rect(colPrice + 68f, y + 5f, 44f, 24f), "Set"))
            {
                foreach (var o in filteredRows)
                {
                    o.costSilverStore = bulkPrice;
                    priceBuffers[o.actionHash] = bulkPrice.ToString();
                }
            }

            Widgets.TextFieldNumeric(new Rect(colLocal, y + 5f, 54f, 24f), ref bulkLocalCdSec, ref bulkLocalCdBuf, 0);
            if (Widgets.ButtonText(new Rect(colLocal + 58f, y + 5f, 44f, 24f), "Set"))
            {
                foreach (var o in filteredRows)
                {
                    o.localCooldownMs = bulkLocalCdSec * 1000;
                    localCdBuffers[o.actionHash] = bulkLocalCdSec.ToString();
                }
            }

            Widgets.TextFieldNumeric(new Rect(colGlobal, y + 5f, 54f, 24f), ref bulkGlobalCdSec, ref bulkGlobalCdBuf, 0);
            if (Widgets.ButtonText(new Rect(colGlobal + 58f, y + 5f, 44f, 24f), "Set"))
            {
                foreach (var o in filteredRows)
                {
                    o.globalCooldownMs = bulkGlobalCdSec * 1000;
                    globalCdBuffers[o.actionHash] = bulkGlobalCdSec.ToString();
                }
            }
            y += 42f;

            // Column headers (clickable for sorting)
            Widgets.Label(new Rect(colOn, y + 2f, 28f, 22f), "On");

            DrawSortHeader(new Rect(colName, y, 310f, 24f), "Name", "Name");
            DrawSortHeader(new Rect(colCat, y, 170f, 24f), "Category", "Category");
            DrawSortHeader(new Rect(colPrice, y, 120f, 24f), "Price (Silver)", "Price");
            DrawSortHeader(new Rect(colLocal, y, 120f, 24f), "Local CD (s)", "LocalCD");
            DrawSortHeader(new Rect(colGlobal, y, 120f, 24f), "Global CD (s)", "GlobalCD");
            y += 26f;
            Widgets.DrawLineHorizontal(0f, y, inRect.width);
            y += 4f;

            // Virtualized list
            Rect listOuter = new Rect(0f, y, inRect.width, inRect.height - y);
            float totalH = filteredRows.Count * RowHeight;
            Rect listView = new Rect(0f, 0f, listOuter.width - 20f, Math.Max(listOuter.height, totalH));

            Widgets.BeginScrollView(listOuter, ref scrollPosition, listView);
            int firstIdx = Math.Max(0, (int)(scrollPosition.y / RowHeight) - 1);
            int lastIdx = Math.Min(filteredRows.Count - 1, (int)((scrollPosition.y + listOuter.height) / RowHeight) + 1);

            for (int i = firstIdx; i <= lastIdx; i++)
            {
                var opt = filteredRows[i];
                var action = actionCache[opt.actionHash];
                float ry = i * RowHeight;
                Rect rowRect = new Rect(0f, ry, listView.width, RowHeight);

                if (i % 2 == 1) Widgets.DrawLightHighlight(rowRect);
                if (Mouse.IsOver(rowRect)) Widgets.DrawHighlight(rowRect);

                // Enable/disable checkbox
                bool enabled = opt.storeEnabled;
                Widgets.Checkbox(new Vector2(colOn + 2f, ry + 4f), ref enabled, 22f);
                opt.storeEnabled = enabled;

                // Icon (ThingDef only for item-like categories; never match fog/gas defs onto events/conditions)
                Rect iconRect = new Rect(colIcon + 2f, ry + 4f, 24f, 24f);
                bool isEventLike = action.Category == "Event" || action.Category == "Mental Break"
                    || action.Category == "Game Condition" || action.Category == "Colonists"
                    || action.Category == "Colonist State" || action.Category == "Health effect";
                if (!isEventLike && !string.IsNullOrEmpty(action.Name) && thingDefByName.TryGetValue(action.Name, out var thingDef))
                {
                    GUI.BeginClip(iconRect);
                    Widgets.DefIcon(new Rect(0f, 0f, iconRect.width, iconRect.height), thingDef);
                    GUI.EndClip();
                }
                else
                {
                    DrawCategoryBadge(iconRect, action.Category);
                }

                // Name & Category
                GUI.color = enabled ? Color.white : new Color(0.6f, 0.6f, 0.6f);
                Widgets.Label(new Rect(colName, ry + 6f, 300f, 22f), action.Name ?? opt.actionHash);
                GUI.color = new Color(0.75f, 0.78f, 0.85f);
                Widgets.Label(new Rect(colCat, ry + 6f, 170f, 22f), action.Category ?? "Other");
                GUI.color = Color.white;

                // Price
                int price = opt.costSilverStore;
                if (!priceBuffers.TryGetValue(opt.actionHash, out var pBuf))
                {
                    pBuf = price.ToString();
                    priceBuffers[opt.actionHash] = pBuf;
                }
                Widgets.TextFieldNumeric(new Rect(colPrice, ry + 4f, 100f, 24f), ref price, ref pBuf, 0);
                opt.costSilverStore = price;
                priceBuffers[opt.actionHash] = pBuf;

                // Local CD (seconds)
                int lCd = opt.localCooldownMs / 1000;
                if (!localCdBuffers.TryGetValue(opt.actionHash, out var lBuf))
                {
                    lBuf = lCd.ToString();
                    localCdBuffers[opt.actionHash] = lBuf;
                }
                Widgets.TextFieldNumeric(new Rect(colLocal, ry + 4f, 90f, 24f), ref lCd, ref lBuf, 0);
                opt.localCooldownMs = lCd * 1000;
                localCdBuffers[opt.actionHash] = lBuf;

                // Global CD (seconds)
                int gCd = opt.globalCooldownMs / 1000;
                if (!globalCdBuffers.TryGetValue(opt.actionHash, out var gBuf))
                {
                    gBuf = gCd.ToString();
                    globalCdBuffers[opt.actionHash] = gBuf;
                }
                Widgets.TextFieldNumeric(new Rect(colGlobal, ry + 4f, 90f, 24f), ref gCd, ref gBuf, 0);
                opt.globalCooldownMs = gCd * 1000;
                globalCdBuffers[opt.actionHash] = gBuf;
            }
            Widgets.EndScrollView();
        }

        private void ReloadFromController()
        {
            var src = CommandOptionListController.commandOptionList;
            if (src?.commandOptions == null) return;
            var origByHash = new Dictionary<string, CommandOption>();
            foreach (var o in src.commandOptions)
            {
                if (o != null && !string.IsNullOrEmpty(o.actionHash))
                    origByHash[o.actionHash] = o;
            }
            foreach (var opt in commandOptions)
            {
                if (!origByHash.TryGetValue(opt.actionHash, out var orig)) continue;
                opt.costSilverStore = orig.costSilverStore;
                opt.localCooldownMs = orig.localCooldownMs;
                opt.globalCooldownMs = orig.globalCooldownMs;
                opt.storeEnabled = orig.storeEnabled;
            }
            priceBuffers.Clear();
            localCdBuffers.Clear();
            globalCdBuffers.Clear();
            UpdateFilteredRows(true);
        }

        private void DrawCategoryBadge(Rect rect, string category)
        {
            string cat = category ?? "Other";
            string glyph;
            Color bg;
            switch (cat)
            {
                case "Event":
                    glyph = "!"; bg = new Color(0.85f, 0.60f, 0.15f, 0.85f); break;
                case "Mental Break":
                    glyph = "!"; bg = new Color(0.80f, 0.25f, 0.20f, 0.85f); break;
                case "Colonists":
                case "Colonist State":
                    glyph = "C"; bg = new Color(0.25f, 0.50f, 0.85f, 0.85f); break;
                case "Health effect":
                    glyph = "+"; bg = new Color(0.75f, 0.22f, 0.30f, 0.85f); break;
                case "Game Condition":
                    glyph = "*"; bg = new Color(0.25f, 0.65f, 0.75f, 0.85f); break;
                default:
                    glyph = cat.Length > 0 ? cat.Substring(0, 1).ToUpperInvariant() : "?";
                    bg = new Color(0.35f, 0.38f, 0.45f, 0.80f);
                    break;
            }
            Rect box = rect.ContractedBy(2f);
            Widgets.DrawBoxSolid(box, bg);
            var oldAnchor = Text.Anchor;
            var oldFont = Text.Font;
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = Color.white;
            Widgets.Label(box, glyph);
            Text.Anchor = oldAnchor;
            Text.Font = oldFont;
        }

        private void DrawSortHeader(Rect rect, string label, string key)
        {
            string display = sortBy == key ? label + (sortAsc ? " ▲" : " ▼") : label;
            if (Widgets.ButtonText(rect, display, false, true, Color.white))
            {
                if (sortBy == key) sortAsc = !sortAsc;
                else { sortBy = key; sortAsc = true; }
                SortFilteredRows();
            }
        }

        private void UpdateFilteredRows(bool force)
        {
            if (!force && searchQuery == lastSearchQuery && currentCategory == lastCategory)
                return;

            lastSearchQuery = searchQuery;
            lastCategory = currentCategory;
            string q = (searchQuery ?? "").Trim().ToLowerInvariant();

            filteredRows = commandOptions.Where(o =>
            {
                var action = actionCache[o.actionHash];
                if (currentCategory != "All" && (action.Category ?? "Other") != currentCategory)
                    return false;
                if (!string.IsNullOrEmpty(q))
                {
                    string n = (action.Name ?? "").ToLowerInvariant();
                    string c = (action.Category ?? "").ToLowerInvariant();
                    if (!n.Contains(q) && !c.Contains(q)) return false;
                }
                return true;
            }).ToList();

            SortFilteredRows();
        }

        private void SortFilteredRows()
        {
            IEnumerable<CommandOption> ordered = sortBy switch
            {
                "Category" => sortAsc
                    ? filteredRows.OrderBy(o => actionCache[o.actionHash].Category)
                    : filteredRows.OrderByDescending(o => actionCache[o.actionHash].Category),
                "Price" => sortAsc
                    ? filteredRows.OrderBy(o => o.costSilverStore)
                    : filteredRows.OrderByDescending(o => o.costSilverStore),
                "LocalCD" => sortAsc
                    ? filteredRows.OrderBy(o => o.localCooldownMs)
                    : filteredRows.OrderByDescending(o => o.localCooldownMs),
                "GlobalCD" => sortAsc
                    ? filteredRows.OrderBy(o => o.globalCooldownMs)
                    : filteredRows.OrderByDescending(o => o.globalCooldownMs),
                _ => sortAsc
                    ? filteredRows.OrderBy(o => actionCache[o.actionHash].Name)
                    : filteredRows.OrderByDescending(o => actionCache[o.actionHash].Name)
            };
            filteredRows = ordered.ToList();
        }
    }
}
