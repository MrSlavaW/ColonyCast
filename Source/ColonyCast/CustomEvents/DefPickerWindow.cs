using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;

namespace ColonyCast.CustomEvents
{
    public class DefPickerEntry
    {
        public string Id;
        public string Label;
        public string Category;
        public ThingDef IconDef;
    }

    public class DefPickerWindow : Window
    {
        private const float RowH = 28f;
        private readonly string title;
        private readonly List<DefPickerEntry> allEntries;
        private readonly Action<DefPickerEntry> onPick;
        private List<DefPickerEntry> filtered = new List<DefPickerEntry>();
        private string search = "";
        private string lastSearch = null;
        private Vector2 scroll = Vector2.zero;

        public override Vector2 InitialSize => new Vector2(640f, 560f);

        public DefPickerWindow(string title, List<DefPickerEntry> entries, Action<DefPickerEntry> onPick)
        {
            this.title = title;
            this.allEntries = entries ?? new List<DefPickerEntry>();
            this.onPick = onPick;
            doCloseX = true;
            absorbInputAroundWindow = true;
            forcePause = true;
            UpdateFilter(true);
        }

        private void UpdateFilter(bool force)
        {
            if (!force && search == lastSearch) return;
            lastSearch = search;
            string q = (search ?? "").Trim().ToLowerInvariant();
            filtered = allEntries.Where(e =>
                string.IsNullOrEmpty(q) ||
                (e.Label ?? "").ToLowerInvariant().Contains(q) ||
                (e.Id ?? "").ToLowerInvariant().Contains(q) ||
                (e.Category ?? "").ToLowerInvariant().Contains(q)
            ).ToList();
        }

        public override void DoWindowContents(Rect inRect)
        {
            UpdateFilter(false);
            float y = 0f;
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, y, inRect.width, 28f), title);
            Text.Font = GameFont.Small;
            y += 32f;

            search = Widgets.TextField(new Rect(0f, y, inRect.width - 70f, 26f), search ?? "");
            if (Widgets.ButtonText(new Rect(inRect.width - 64f, y, 64f, 26f), "Clear")) search = "";
            y += 34f;

            Rect outRect = new Rect(0f, y, inRect.width, inRect.height - y);
            Rect viewRect = new Rect(0f, 0f, outRect.width - 18f, Math.Max(outRect.height, filtered.Count * RowH));
            Widgets.BeginScrollView(outRect, ref scroll, viewRect);

            int first = Math.Max(0, (int)(scroll.y / RowH) - 1);
            int last = Math.Min(filtered.Count - 1, (int)((scroll.y + outRect.height) / RowH) + 1);
            for (int i = first; i <= last; i++)
            {
                var entry = filtered[i];
                Rect row = new Rect(0f, i * RowH, viewRect.width, RowH);
                if (i % 2 == 1) Widgets.DrawLightHighlight(row);
                if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);

                float x = 4f;
                if (entry.IconDef != null)
                {
                    Rect iconRect = new Rect(x, row.y + 3f, 22f, 22f);
                    GUI.BeginClip(iconRect);
                    Widgets.DefIcon(new Rect(0f, 0f, 22f, 22f), entry.IconDef);
                    GUI.EndClip();
                }
                x += 28f;
                Widgets.Label(new Rect(x, row.y + 4f, viewRect.width - x - 140f, 22f), entry.Label ?? entry.Id);
                GUI.color = new Color(0.7f, 0.74f, 0.82f);
                Widgets.Label(new Rect(viewRect.width - 135f, row.y + 4f, 130f, 22f), entry.Category ?? "");
                GUI.color = Color.white;

                if (Widgets.ButtonInvisible(row))
                {
                    onPick?.Invoke(entry);
                    Close(true);
                    return;
                }
            }
            Widgets.EndScrollView();
        }
    }
}
