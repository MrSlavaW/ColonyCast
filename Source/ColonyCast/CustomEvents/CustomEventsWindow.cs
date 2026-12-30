using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace ColonyCast.CustomEvents
{
    public class CustomEventsWindow : Window
    {
        private List<CustomEventDef> workingEvents = new List<CustomEventDef>();
        private int selectedIndex = -1;
        private Vector2 listScroll = Vector2.zero;
        private Vector2 editorScroll = Vector2.zero;
        private string listSearch = "";

        private Dictionary<string, string> numBuffers = new Dictionary<string, string>();

        public override Vector2 InitialSize => new Vector2(1080f, 700f);

        public CustomEventsWindow()
        {
            doCloseX = true;
            forcePause = true;
            absorbInputAroundWindow = true;
            ReloadFromSettings();
        }

        private void ReloadFromSettings()
        {
            workingEvents = new List<CustomEventDef>();
            if (ColonyCastSettings.customEvents != null)
            {
                foreach (var e in ColonyCastSettings.customEvents)
                {
                    if (e != null) workingEvents.Add(e.Clone());
                }
            }
            selectedIndex = workingEvents.Count > 0 ? 0 : -1;
            numBuffers.Clear();
        }

        private void SaveAndSync()
        {
            ColonyCastSettings.customEvents = workingEvents.Select(e => e.Clone()).ToList();
            LoadedModManager.GetMod<ColonyCastMod>()?.WriteSettings();

            var payload = ActionList.ActionListToApi();
            if (ColonyCastSettings.initialiseSuccessful)
            {
                ColonyCastAPI.PostValidCommands(payload);
                var opts = workingEvents.Select(e => new CommandOption
                {
                    actionHash = e.ActionHash,
                    costSilverStore = e.costSilverStore,
                    localCooldownMs = e.localCooldownMs,
                    globalCooldownMs = e.globalCooldownMs,
                    storeEnabled = e.storeEnabled
                }).ToList();
                if (opts.Count > 0)
                    ColonyCastAPI.PostUpdatedCommandOptions(new CommandOptionList { commandOptions = opts });

                // Auto-sync any already linked Twitch Channel Points rewards
                foreach (var ev in workingEvents)
                {
                    if (ev == null || string.IsNullOrEmpty(ev.linkedRewardId)) continue;
                    var res = ColonyCastAPI.UpsertChannelPointReward(
                        ev.linkedRewardId,
                        ev.ActionHash,
                        ev.name,
                        ev.description,
                        ev.EffectivePointsCost(),
                        ev.pointsEnabled && ev.storeEnabled);
                    if (res != null && !string.IsNullOrEmpty(res.rewardId))
                        ev.linkedRewardId = res.rewardId;
                }
            }
        }

        public override void DoWindowContents(Rect inRect)
        {
            float bottomH = 38f;
            float leftW = 260f;
            float gap = 12f;

            // Header
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, 400f, 30f), "<b>Custom Events</b> Builder");
            Text.Font = GameFont.Small;

            float topY = 36f;
            float bodyH = inRect.height - topY - bottomH - 6f;

            // Left panel: event list
            Rect leftRect = new Rect(0f, topY, leftW, bodyH);
            DrawEventList(leftRect);

            // Right panel: editor
            Rect rightRect = new Rect(leftW + gap, topY, inRect.width - leftW - gap, bodyH);
            Widgets.DrawBoxSolid(rightRect, new Color(1f, 1f, 1f, 0.03f));
            if (selectedIndex >= 0 && selectedIndex < workingEvents.Count)
                DrawEditor(rightRect.ContractedBy(8f), workingEvents[selectedIndex]);
            else
            {
                Text.Anchor = TextAnchor.MiddleCenter;
                Widgets.Label(rightRect, "Click '+ New' to create a custom event.");
                Text.Anchor = TextAnchor.UpperLeft;
            }

            // Bottom toolbar
            float by = inRect.height - bottomH + 4f;
            DrawBottomBar(new Rect(0f, by, inRect.width, 30f));
        }

        private void DrawEventList(Rect rect)
        {
            float y = rect.y;
            float innerW = rect.width - 16f;
            if (Widgets.ButtonText(new Rect(rect.x, y, 86f, 26f), "+ New"))
            {
                var ev = new CustomEventDef { name = $"Event #{workingEvents.Count + 1}" };
                workingEvents.Add(ev);
                selectedIndex = workingEvents.Count - 1;
            }
            listSearch = Widgets.TextField(new Rect(rect.x + 92f, y, innerW - 92f, 26f), listSearch ?? "");
            y += 32f;

            string q = (listSearch ?? "").Trim().ToLowerInvariant();
            Rect outRect = new Rect(rect.x, y, rect.width, rect.height - 32f);
            float rowH = 48f;
            Rect viewRect = new Rect(0f, 0f, innerW, Math.Max(outRect.height, workingEvents.Count * rowH));
            Widgets.BeginScrollView(outRect, ref listScroll, viewRect);
            float ry = 0f;
            for (int i = 0; i < workingEvents.Count; i++)
            {
                var ev = workingEvents[i];
                if (!string.IsNullOrEmpty(q) && !(ev.name ?? "").ToLowerInvariant().Contains(q)) continue;
                Rect row = new Rect(0f, ry, viewRect.width, rowH - 4f);
                bool active = i == selectedIndex;
                var prev = GUI.color;
                if (active)
                {
                    Widgets.DrawBoxSolid(row, new Color(0.24f, 0.55f, 0.30f, 0.45f));
                    GUI.color = new Color(0.45f, 0.85f, 0.55f, 0.85f);
                    Widgets.DrawBox(row);
                    GUI.color = Color.white;
                }
                else
                {
                    Widgets.DrawBoxSolid(row, new Color(1f, 1f, 1f, 0.03f));
                    if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
                }

                bool en = ev.storeEnabled;
                Widgets.Checkbox(new Vector2(6f, ry + 10f), ref en, 20f);
                ev.storeEnabled = en;
                Widgets.Label(new Rect(32f, ry + 4f, viewRect.width - 38f, 19f), ev.name ?? "Unnamed");
                GUI.color = new Color(0.72f, 0.78f, 0.84f);
                Widgets.Label(new Rect(32f, ry + 21f, viewRect.width - 38f, 16f), $"{ev.steps?.Count ?? 0} step(s) · {ev.costSilverStore} ag");
                GUI.color = prev;

                if (Widgets.ButtonInvisible(new Rect(28f, ry, viewRect.width - 28f, rowH - 4f)))
                    selectedIndex = i;
                ry += rowH;
            }
            Widgets.EndScrollView();
        }

        private void DrawEditor(Rect rect, CustomEventDef ev)
        {
            float contentW = rect.width - 20f;
            float stepsH = 0f;
            if (ev.steps != null)
            {
                foreach (var s in ev.steps)
                {
                    if (s.type == CustomStepType.Raid)
                        stepsH += 264f + ((s.forcedHediffs?.Count ?? 0) * 28f) + ((s.forcedTraits?.Count ?? 0) * 28f) + ((s.xenotypePool?.Count ?? 0) * 28f) + ((s.pawnKindPool?.Count ?? 0) * 28f);
                    else if (s.type == CustomStepType.PawnEffect)
                        stepsH += 176f;
                    else if (s.type == CustomStepType.ExistingAction && (s.targetDefName ?? "").StartsWith("custom:"))
                        stepsH += 172f;
                    else
                        stepsH += 144f;
                }
            }
            float estH = 320f + stepsH + 240f;
            Rect viewRect = new Rect(0f, 0f, contentW, Math.Max(rect.height, estH));
            Widgets.BeginScrollView(rect, ref editorScroll, viewRect);

            float y = 0f;
            Widgets.Label(new Rect(0f, y, contentW, 22f), "<b>1. General & Economy</b>");
            y += 26f;

            ev.name = LabeledText(0f, ref y, contentW, "Name:", ev.name);
            ev.description = LabeledText(0f, ref y, contentW, "Description:", ev.description);

            // Category / Price / CDs
            Widgets.Label(new Rect(0f, y + 3f, 80f, 22f), "Category:");
            ev.category = Widgets.TextField(new Rect(82f, y, 120f, 24f), ev.category ?? "Custom");
            Widgets.Label(new Rect(216f, y + 3f, 50f, 22f), "Price:");
            IntField(new Rect(266f, y, 80f, 24f), ev.id + "_price", ref ev.costSilverStore, 0);
            int lCd = ev.localCooldownMs / 1000;
            Widgets.Label(new Rect(358f, y + 3f, 65f, 22f), "Local CD:");
            IntField(new Rect(424f, y, 60f, 24f), ev.id + "_lcd", ref lCd, 0);
            ev.localCooldownMs = lCd * 1000;
            int gCd = ev.globalCooldownMs / 1000;
            Widgets.Label(new Rect(496f, y + 3f, 70f, 22f), "Global CD:");
            IntField(new Rect(568f, y, 60f, 24f), ev.id + "_gcd", ref gCd, 0);
            ev.globalCooldownMs = gCd * 1000;
            y += 32f;

            // Channel Points row
            bool hasReward = !string.IsNullOrEmpty(ev.linkedRewardId);
            Widgets.Label(new Rect(0f, y + 3f, 96f, 22f), "Channel Pts:");
            if (Widgets.ButtonText(new Rect(98f, y, 86f, 24f), ev.pointsUseMultiplier ? "Mode: ×N" : "Mode: Pts"))
                ev.pointsUseMultiplier = !ev.pointsUseMultiplier;
            if (ev.pointsUseMultiplier)
                FloatField(new Rect(190f, y, 56f, 24f), ev.id + "_pmul", ref ev.pointsMultiplier);
            else
                IntField(new Rect(190f, y, 64f, 24f), ev.id + "_ppr", ref ev.pointsPrice, 0);
            int effPts = ev.EffectivePointsCost();
            GUI.color = new Color(0.65f, 0.90f, 0.70f);
            Widgets.Label(new Rect(260f, y + 3f, 92f, 22f), $"→ {effPts} pts");
            GUI.color = Color.white;

            if (!hasReward)
            {
                if (Widgets.ButtonText(new Rect(358f, y, 108f, 24f), "Create reward"))
                {
                    var res = ColonyCastAPI.UpsertChannelPointReward(null, ev.ActionHash, ev.name, ev.description, effPts, ev.pointsEnabled);
                    if (res != null && !string.IsNullOrEmpty(res.rewardId))
                    {
                        ev.linkedRewardId = res.rewardId;
                        SaveAndSync();
                        Messages.Message($"Created Twitch reward for '{ev.name}' ({res.cost} pts).", MessageTypeDefOf.PositiveEvent, false);
                    }
                    else
                    {
                        Messages.Message("Failed to create Twitch reward. Connect Channel Points with manage scope first.", MessageTypeDefOf.RejectInput, false);
                    }
                }
            }
            else
            {
                if (Widgets.ButtonText(new Rect(358f, y, 86f, 24f), ev.pointsEnabled ? "Pts: ON" : "Pts: OFF"))
                {
                    ev.pointsEnabled = !ev.pointsEnabled;
                    ColonyCastAPI.UpsertChannelPointReward(ev.linkedRewardId, ev.ActionHash, ev.name, ev.description, effPts, ev.pointsEnabled);
                }
                if (Widgets.ButtonText(new Rect(450f, y, 108f, 24f), "Delete reward"))
                {
                    ColonyCastAPI.DeleteChannelPointReward(ev.linkedRewardId, ev.name);
                    ev.linkedRewardId = "";
                    SaveAndSync();
                }
            }
            y += 34f;

            GUI.color = new Color(1f, 1f, 1f, 0.22f);
            Widgets.DrawLineHorizontal(0f, y, contentW);
            GUI.color = Color.white;
            y += 12f;

            // Notification
            Widgets.Label(new Rect(0f, y, contentW, 22f), "<b>2. Notification (optional, supports {buyer}, {eventName}, {colonistCount})</b>");
            y += 26f;
            ev.letterTitle = LabeledText(0f, ref y, contentW, "Letter title:", ev.letterTitle);
            ev.letterText = LabeledText(0f, ref y, contentW, "Letter text:", ev.letterText);
            y += 10f;
            GUI.color = new Color(1f, 1f, 1f, 0.22f);
            Widgets.DrawLineHorizontal(0f, y, contentW);
            GUI.color = Color.white;
            y += 12f;

            // Steps
            Widgets.Label(new Rect(0f, y, 130f, 22f), $"<b>3. Steps ({ev.steps.Count})</b>");
            if (Widgets.ButtonText(new Rect(130f, y - 2f, 108f, 24f), "+ Action"))
                ev.steps.Add(new CustomEventStep { type = CustomStepType.ExistingAction });
            if (Widgets.ButtonText(new Rect(244f, y - 2f, 76f, 24f), "+ Item"))
                ev.steps.Add(new CustomEventStep { type = CustomStepType.Item });
            if (Widgets.ButtonText(new Rect(326f, y - 2f, 94f, 24f), "+ Condition"))
                ev.steps.Add(new CustomEventStep { type = CustomStepType.Condition });
            if (Widgets.ButtonText(new Rect(426f, y - 2f, 76f, 24f), "+ Raid"))
                ev.steps.Add(new CustomEventStep { type = CustomStepType.Raid, amount = new ScaledValue { mode = ScaleMode.ThreatPointsScale, value = 1f } });
            if (Widgets.ButtonText(new Rect(508f, y - 2f, 80f, 24f), "+ Quest"))
                ev.steps.Add(new CustomEventStep { type = CustomStepType.Quest, amount = new ScaledValue { mode = ScaleMode.ThreatPointsScale, value = 1f } });
            if (Widgets.ButtonText(new Rect(594f, y - 2f, 104f, 24f), "+ Pawn Effect"))
                ev.steps.Add(new CustomEventStep { type = CustomStepType.PawnEffect });
            y += 32f;

            Map currentMap = Find.CurrentMap;
            for (int i = 0; i < ev.steps.Count; i++)
            {
                var step = ev.steps[i];
                bool isRaid = step.type == CustomStepType.Raid;
                bool isPawnEff = step.type == CustomStepType.PawnEffect;
                bool isNestedCustom = step.type == CustomStepType.ExistingAction && (step.targetDefName ?? "").StartsWith("custom:");
                float cardH = isRaid
                    ? 254f + ((step.forcedHediffs?.Count ?? 0) * 28f) + ((step.forcedTraits?.Count ?? 0) * 28f) + ((step.xenotypePool?.Count ?? 0) * 28f) + ((step.pawnKindPool?.Count ?? 0) * 28f)
                    : isPawnEff ? 166f
                    : isNestedCustom ? 164f : 136f;
                Rect card = new Rect(0f, y, contentW, cardH);
                Widgets.DrawBoxSolid(card, new Color(1f, 1f, 1f, 0.05f));
                Widgets.DrawBox(card);

                // Row 1: type, target picker, order, delete
                string shortType = step.type == CustomStepType.ExistingAction ? "Action" : step.type.ToString();
                Widgets.Label(new Rect(8f, y + 6f, 108f, 22f), $"<b>#{i + 1} {shortType}</b>");
                if (isRaid)
                {
                    Widgets.Label(new Rect(122f, y + 6f, contentW - 236f, 22f), "Hostile Raid (ThreatPoints + modifiers)");
                }
                else
                {
                    string pickLabel = string.IsNullOrEmpty(step.targetLabel) ? (string.IsNullOrEmpty(step.targetDefName) ? "Pick target..." : step.targetDefName) : step.targetLabel;
                    if (Widgets.ButtonText(new Rect(122f, y + 4f, contentW - 236f, 24f), pickLabel))
                        OpenStepPicker(step);
                }

                if (Widgets.ButtonText(new Rect(contentW - 108f, y + 4f, 30f, 24f), "▲") && i > 0)
                {
                    var tmp = ev.steps[i - 1]; ev.steps[i - 1] = step; ev.steps[i] = tmp;
                }
                if (Widgets.ButtonText(new Rect(contentW - 74f, y + 4f, 30f, 24f), "▼") && i < ev.steps.Count - 1)
                {
                    var tmp = ev.steps[i + 1]; ev.steps[i + 1] = step; ev.steps[i] = tmp;
                }
                if (Widgets.ButtonText(new Rect(contentW - 40f, y + 4f, 32f, 24f), "×"))
                {
                    ev.steps.RemoveAt(i);
                    break;
                }

                // Row 2: ScaledValue (Amount / Duration / Threat Points)
                IAction pickedAction = null;
                if (step.type == CustomStepType.ExistingAction && !string.IsNullOrEmpty(step.targetDefName) && ActionList.actionLookup != null)
                    ActionList.actionLookup.TryGetValue(step.targetDefName, out pickedAction);
                bool amountIgnored = step.type == CustomStepType.ExistingAction && pickedAction != null && !pickedAction.ShouldShowAmount && !(pickedAction is CustomEventAction);

                if (amountIgnored)
                {
                    var oldC = GUI.color;
                    GUI.color = new Color(0.72f, 0.75f, 0.80f);
                    Widgets.Label(new Rect(8f, y + 38f, contentW - 20f, 22f), "Amount: not used by this action (runs once)");
                    GUI.color = oldC;
                }
                else
                {
                    ScaledValue sv = step.type == CustomStepType.Condition ? step.durationDays : step.amount;
                    bool hasCustomKinds = isRaid && step.pawnKindPool != null && step.pawnKindPool.Any(p => !string.IsNullOrEmpty(p.pawnKindDefName));
                    string svLabel = step.type == CustomStepType.Condition ? "Days:" : (isRaid && !hasCustomKinds) ? "Points:" : "Amount:";
                    Widgets.Label(new Rect(8f, y + 38f, 58f, 22f), svLabel);
                    if (Widgets.ButtonText(new Rect(66f, y + 36f, 130f, 24f), sv.mode.ToString()))
                    {
                        var modes = (ScaleMode[])Enum.GetValues(typeof(ScaleMode));
                        var opts = modes.Select(m => new FloatMenuOption(m.ToString(), () => sv.mode = m)).ToList();
                        Find.WindowStack.Add(new FloatMenu(opts));
                    }
                    FloatField(new Rect(202f, y + 36f, 64f, 24f), $"{ev.id}_{i}_val", ref sv.value);
                    if (sv.mode == ScaleMode.RandomRange)
                    {
                        Widgets.Label(new Rect(270f, y + 38f, 16f, 22f), "..");
                        FloatField(new Rect(286f, y + 36f, 64f, 24f), $"{ev.id}_{i}_max", ref sv.maxValue);
                    }
                    float preview = sv.EvaluateFloat(currentMap, true);
                    bool warn = (step.type == CustomStepType.Item && preview > CustomEventExecutor.WarnItemsThreshold)
                             || (step.type == CustomStepType.Condition && !step.untilEventEnd && preview > CustomEventExecutor.WarnDurationDaysThreshold);
                    var prevC = GUI.color;
                    GUI.color = warn ? new Color(1f, 0.78f, 0.25f) : new Color(0.65f, 0.90f, 0.70f);
                    Widgets.Label(new Rect(360f, y + 38f, 180f, 22f),
                        step.type == CustomStepType.Condition && step.untilEventEnd ? "→ until event end" :
                        (warn ? $"→ {preview:0.#} (HIGH!)" : $"→ now: {preview:0.#}"));
                    GUI.color = prevC;
                }

                if (step.type == CustomStepType.Condition)
                {
                    bool untilEnd = step.untilEventEnd;
                    Widgets.CheckboxLabeled(new Rect(550f, y + 36f, 110f, 24f), "Until end", ref untilEnd);
                    step.untilEventEnd = untilEnd;
                }

                // Row 3: Delivery / Delay / Chance / Tag
                float rx3 = 8f;
                if (step.type == CustomStepType.Item)
                {
                    if (Widgets.ButtonText(new Rect(rx3, y + 70f, 136f, 24f), step.delivery == ItemDeliveryMode.PendingDropPool ? "To: Drops Pool" : "To: Drop Pod"))
                        step.delivery = step.delivery == ItemDeliveryMode.DropPod ? ItemDeliveryMode.PendingDropPool : ItemDeliveryMode.DropPod;
                    rx3 += 148f;
                }
                Widgets.Label(new Rect(rx3, y + 72f, 64f, 22f), "Delay (s):");
                IntField(new Rect(rx3 + 66f, y + 70f, 54f, 24f), $"{ev.id}_{i}_del", ref step.delaySeconds, 0);
                rx3 += 132f;
                Widgets.Label(new Rect(rx3, y + 72f, 68f, 22f), "Chance %:");
                IntField(new Rect(rx3 + 70f, y + 70f, 48f, 24f), $"{ev.id}_{i}_ch", ref step.chancePct, 1);
                if (step.chancePct > 100) step.chancePct = 100;
                rx3 += 130f;
                Widgets.Label(new Rect(rx3, y + 72f, 36f, 22f), "Tag:");
                step.tag = Widgets.TextField(new Rect(rx3 + 38f, y + 70f, 130f, 24f), step.tag ?? "");

                // Cyclic repeat row (runs while parent EndCondition is active)
                float ryRep = y + 102f;
                Widgets.Label(new Rect(8f, ryRep + 2f, 76f, 22f), "Repeat (s):");
                IntField(new Rect(86f, ryRep, 58f, 24f), $"{ev.id}_{i}_rep", ref step.repeatEverySeconds, 0);
                Widgets.Label(new Rect(152f, ryRep + 2f, 72f, 22f), "Max (0=∞):");
                IntField(new Rect(226f, ryRep, 48f, 24f), $"{ev.id}_{i}_mrep", ref step.maxRepeats, 0);
                if (step.repeatEverySeconds > 0 && ev.endCondition == EndConditionType.Immediate)
                {
                    GUI.color = new Color(1f, 0.78f, 0.25f);
                    Widgets.Label(new Rect(284f, ryRep + 2f, 280f, 22f), "⚠ Set End condition below for Repeat");
                    GUI.color = Color.white;
                }

                if (isPawnEff)
                {
                    float ryPe = y + 132f;
                    if (Widgets.ButtonText(new Rect(8f, ryPe, 118f, 24f), $"Kind: {step.pawnEffectKind}"))
                    {
                        var kinds = (PawnEffectKind[])Enum.GetValues(typeof(PawnEffectKind));
                        Find.WindowStack.Add(new FloatMenu(kinds.Select(k => new FloatMenuOption(k.ToString(), () => { step.pawnEffectKind = k; step.targetDefName = ""; step.targetLabel = ""; })).ToList()));
                    }
                    if (Widgets.ButtonText(new Rect(132f, ryPe, 148f, 24f), $"Target: {step.pawnTargetMode}"))
                    {
                        var modes = (PawnTargetMode[])Enum.GetValues(typeof(PawnTargetMode));
                        Find.WindowStack.Add(new FloatMenu(modes.Select(m => new FloatMenuOption(m.ToString(), () => step.pawnTargetMode = m)).ToList()));
                    }
                    if (step.pawnTargetMode == PawnTargetMode.AllWithTag)
                    {
                        Widgets.Label(new Rect(288f, ryPe + 2f, 34f, 22f), "Tag:");
                        step.pawnTargetTag = Widgets.TextField(new Rect(324f, ryPe, 96f, 24f), step.pawnTargetTag ?? "");
                    }
                    if (step.pawnEffectKind == PawnEffectKind.Hediff)
                    {
                        float px = step.pawnTargetMode == PawnTargetMode.AllWithTag ? 428f : 288f;
                        string pLabel = string.IsNullOrEmpty(step.bodyPartDefName) ? "Part: Auto" : $"Part: {step.bodyPartDefName}";
                        if (Widgets.ButtonText(new Rect(px, ryPe, 120f, 24f), pLabel))
                            OpenSimpleDefPicker("Pick Body Part", DefDatabase<BodyPartDef>.AllDefsListForReading.Select(d => new DefPickerEntry { Id = d.defName, Label = d.label ?? d.defName, Category = "BodyPart" }).ToList(), e => step.bodyPartDefName = e.Id);
                        bool permPe = step.pawnEffectPermanent;
                        Widgets.CheckboxLabeled(new Rect(px + 126f, ryPe, 66f, 24f), "Perm", ref permPe);
                        step.pawnEffectPermanent = permPe;
                    }
                }

                if (isNestedCustom)
                {
                    float ryNested = y + 132f;
                    GUI.color = new Color(1f, 0.78f, 0.25f);
                    Widgets.Label(new Rect(8f, ryNested + 2f, 290f, 22f), "⚠ Nested custom event (cycle guard active)");
                    GUI.color = Color.white;
                    Widgets.Label(new Rect(304f, ryNested + 2f, 96f, 22f), "Max recursion:");
                    IntField(new Rect(402f, ryNested, 52f, 24f), $"{ev.id}_{i}_mrec", ref step.maxRecursion, 0);
                }

                // Raid modifier rows
                if (isRaid)
                {
                    float ryCount = y + 132f;
                    if (step.raidCount == null) step.raidCount = new ScaledValue { mode = ScaleMode.Fixed, value = 1f };
                    Widgets.Label(new Rect(8f, ryCount + 2f, 58f, 22f), "Raids:");
                    if (Widgets.ButtonText(new Rect(66f, ryCount, 130f, 24f), step.raidCount.mode.ToString()))
                    {
                        var modes = (ScaleMode[])Enum.GetValues(typeof(ScaleMode));
                        Find.WindowStack.Add(new FloatMenu(modes.Select(m => new FloatMenuOption(m.ToString(), () => step.raidCount.mode = m)).ToList()));
                    }
                    FloatField(new Rect(202f, ryCount, 64f, 24f), $"{ev.id}_{i}_rcnt", ref step.raidCount.value);
                    float rPreview = step.raidCount.EvaluateFloat(currentMap, true);
                    GUI.color = rPreview > 10f ? new Color(1f, 0.78f, 0.25f) : new Color(0.65f, 0.90f, 0.70f);
                    Widgets.Label(new Rect(276f, ryCount + 2f, 180f, 22f), rPreview > 10f ? $"→ {rPreview:0.#} raids (HIGH!)" : $"→ now: {rPreview:0.#} raid(s)");
                    GUI.color = Color.white;

                    float ry4 = y + 164f;
                    if (Widgets.ButtonText(new Rect(8f, ry4, 175f, 24f), string.IsNullOrEmpty(step.raidStrategyDefName) ? "Strategy: Auto" : $"Strat: {step.raidStrategyDefName}"))
                        OpenSimpleDefPicker("Pick Raid Strategy", DefDatabase<RaidStrategyDef>.AllDefsListForReading.Select(d => new DefPickerEntry { Id = d.defName, Label = d.label ?? d.defName, Category = "Strategy" }).ToList(), e => step.raidStrategyDefName = e.Id);
                    if (Widgets.ButtonText(new Rect(189f, ry4, 175f, 24f), string.IsNullOrEmpty(step.arrivalModeDefName) ? "Arrival: Auto" : $"Arr: {step.arrivalModeDefName}"))
                        OpenSimpleDefPicker("Pick Arrival Mode", DefDatabase<PawnsArrivalModeDef>.AllDefsListForReading.Select(d => new DefPickerEntry { Id = d.defName, Label = d.label ?? d.defName, Category = "Arrival" }).ToList(), e => step.arrivalModeDefName = e.Id);
                    if (Widgets.ButtonText(new Rect(370f, ry4, 185f, 24f), string.IsNullOrEmpty(step.factionDefName) ? "Faction: Any hostile" : $"Fac: {step.factionDefName}"))
                        OpenSimpleDefPicker("Pick Hostile Faction", DefDatabase<FactionDef>.AllDefsListForReading.Select(d => new DefPickerEntry { Id = d.defName, Label = d.label ?? d.defName, Category = "Faction" }).ToList(), e => step.factionDefName = e.Id);

                    float ry5 = y + 196f;
                    bool nonHumanOnly = step.pawnKindPool != null
                        && step.pawnKindPool.Any(p => !string.IsNullOrEmpty(p.pawnKindDefName))
                        && step.pawnKindPool.Where(p => !string.IsNullOrEmpty(p.pawnKindDefName))
                            .All(p =>
                            {
                                var pk = DefDatabase<PawnKindDef>.GetNamedSilentFail(p.pawnKindDefName);
                                return pk?.RaceProps != null && !pk.RaceProps.Humanlike;
                            });

                    bool dod = step.deathOnDowned;
                    Widgets.CheckboxLabeled(new Rect(8f, ry5, 130f, 24f), "Death on down", ref dod);
                    step.deathOnDowned = dod;

                    bool nf = step.noFlee;
                    Widgets.CheckboxLabeled(new Rect(144f, ry5, 76f, 24f), "No flee", ref nf);
                    step.noFlee = nf;

                    bool mh = step.forceManhunter;
                    Widgets.CheckboxLabeled(new Rect(226f, ry5, 96f, 24f), "Manhunter", ref mh);
                    step.forceManhunter = mh;

                    if (Widgets.ButtonText(new Rect(328f, ry5, 80f, 24f), "+ Hediff"))
                    {
                        if (step.forcedHediffs == null) step.forcedHediffs = new List<HediffModifierEntry>();
                        step.forcedHediffs.Add(new HediffModifierEntry());
                    }

                    // Disable Trait / Race buttons when pool contains strictly non-humanlikes (animals/mechs)
                    var oldCol = GUI.color;
                    if (nonHumanOnly) GUI.color = Color.gray;
                    if (Widgets.ButtonText(new Rect(414f, ry5, 74f, 24f), "+ Trait", true, !nonHumanOnly, nonHumanOnly ? Color.gray : Color.white) && !nonHumanOnly)
                    {
                        if (step.forcedTraits == null) step.forcedTraits = new List<string>();
                        step.forcedTraits.Add("");
                    }
                    if (Widgets.ButtonText(new Rect(494f, ry5, 84f, 24f), "+ Race %", true, !nonHumanOnly, nonHumanOnly ? Color.gray : Color.white) && !nonHumanOnly)
                    {
                        if (step.xenotypePool == null) step.xenotypePool = new List<XenotypePoolEntry>();
                        step.xenotypePool.Add(new XenotypePoolEntry { weightPct = 50 });
                    }
                    GUI.color = oldCol;
                    if (nonHumanOnly)
                    {
                        TooltipHandler.TipRegion(new Rect(414f, ry5, 164f, 24f), "Not available for animals / mechanoids");
                    }

                    if (Widgets.ButtonText(new Rect(584f, ry5, 108f, 24f), "+ PawnKind %"))
                    {
                        if (step.pawnKindPool == null) step.pawnKindPool = new List<PawnKindPoolEntry>();
                        step.pawnKindPool.Add(new PawnKindPoolEntry { weightPct = 50 });
                    }

                    float my = ry5 + 30f;
                    if (step.forcedHediffs != null)
                    {
                        for (int hIdx = 0; hIdx < step.forcedHediffs.Count; hIdx++)
                        {
                            var hm = step.forcedHediffs[hIdx];
                            string hLabel = string.IsNullOrEmpty(hm.hediffDefName) ? "Pick hediff/implant..." : hm.hediffDefName;
                            if (Widgets.ButtonText(new Rect(14f, my, 170f, 24f), hLabel))
                                OpenSimpleDefPicker("Pick Hediff / Implant", DefDatabase<HediffDef>.AllDefsListForReading.Select(d => new DefPickerEntry { Id = d.defName, Label = d.label ?? d.defName, Category = "Hediff" }).ToList(), e =>
                                {
                                    hm.hediffDefName = e.Id;
                                    // Auto-detect default installable BodyPartDef if a RecipeDef targets one
                                    hm.bodyPartDefName = "";
                                    var hd = DefDatabase<HediffDef>.GetNamedSilentFail(e.Id);
                                    if (hd != null)
                                    {
                                        var rec = DefDatabase<RecipeDef>.AllDefsListForReading.FirstOrDefault(r => r.addsHediff == hd && r.appliedOnFixedBodyParts != null && r.appliedOnFixedBodyParts.Count > 0);
                                        if (rec != null) hm.bodyPartDefName = rec.appliedOnFixedBodyParts[0].defName;
                                    }
                                });

                            string pLabel = string.IsNullOrEmpty(hm.bodyPartDefName) ? "Part: Auto" : $"Part: {hm.bodyPartDefName}";
                            if (Widgets.ButtonText(new Rect(190f, my, 130f, 24f), pLabel))
                                OpenSimpleDefPicker("Pick Body Part", DefDatabase<BodyPartDef>.AllDefsListForReading.Select(d => new DefPickerEntry { Id = d.defName, Label = d.label ?? d.defName, Category = "BodyPart" }).ToList(), e => hm.bodyPartDefName = e.Id);

                            string sideLabel = hm.side == "left" ? "Side: Left" : hm.side == "right" ? "Side: Right" : hm.side == "both" ? "Side: Both" : "Side: L→R";
                            if (Widgets.ButtonText(new Rect(326f, my, 92f, 24f), sideLabel))
                                hm.side = hm.side == "auto" ? "left" : hm.side == "left" ? "right" : hm.side == "right" ? "both" : "auto";

                            bool perm = hm.permanent;
                            Widgets.CheckboxLabeled(new Rect(424f, my, 68f, 24f), "Perm", ref perm);
                            hm.permanent = perm;

                            if (Widgets.ButtonText(new Rect(498f, my, 28f, 24f), "×"))
                            {
                                step.forcedHediffs.RemoveAt(hIdx);
                                break;
                            }
                            my += 28f;
                        }
                    }

                    if (step.forcedTraits != null)
                    {
                        for (int tIdx = 0; tIdx < step.forcedTraits.Count; tIdx++)
                        {
                            int captured = tIdx;
                            string tVal = step.forcedTraits[tIdx];
                            if (Widgets.ButtonText(new Rect(14f, my, 220f, 24f), string.IsNullOrEmpty(tVal) ? "Pick trait..." : $"Trait: {tVal}"))
                                OpenSimpleDefPicker("Pick Forced Trait", DefDatabase<TraitDef>.AllDefsListForReading.Select(d => new DefPickerEntry { Id = d.defName, Label = d.defName, Category = "Trait" }).ToList(), e => step.forcedTraits[captured] = e.Id);
                            if (Widgets.ButtonText(new Rect(240f, my, 28f, 24f), "×"))
                            {
                                step.forcedTraits.RemoveAt(tIdx);
                                break;
                            }
                            my += 28f;
                        }
                    }

                    if (step.xenotypePool != null)
                    {
                        for (int xIdx = 0; xIdx < step.xenotypePool.Count; xIdx++)
                        {
                            var xe = step.xenotypePool[xIdx];
                            string xLabel = string.IsNullOrEmpty(xe.xenotypeDefName) ? "Pick race/xenotype..." : $"Race: {xe.xenotypeDefName}";
                            if (Widgets.ButtonText(new Rect(14f, my, 200f, 24f), xLabel))
                                OpenSimpleDefPicker("Pick Race / Xenotype", DefDatabase<XenotypeDef>.AllDefsListForReading.Select(d => new DefPickerEntry { Id = d.defName, Label = d.label ?? d.defName, Category = "Xenotype" }).ToList(), e => xe.xenotypeDefName = e.Id);
                            Widgets.Label(new Rect(222f, my + 3f, 20f, 22f), "%:");
                            IntField(new Rect(244f, my, 52f, 24f), $"{ev.id}_{i}_xp_{xIdx}", ref xe.weightPct, 0);
                            if (Widgets.ButtonText(new Rect(302f, my, 28f, 24f), "×"))
                            {
                                step.xenotypePool.RemoveAt(xIdx);
                                break;
                            }
                            my += 28f;
                        }
                    }

                    if (step.pawnKindPool != null)
                    {
                        for (int kIdx = 0; kIdx < step.pawnKindPool.Count; kIdx++)
                        {
                            var pk = step.pawnKindPool[kIdx];
                            string kLabel = string.IsNullOrEmpty(pk.pawnKindDefName) ? "Pick animal/mech/kind..." : $"Kind: {pk.pawnKindDefName}";
                            if (Widgets.ButtonText(new Rect(14f, my, 220f, 24f), kLabel))
                                OpenSimpleDefPicker("Pick Animal / Mech / PawnKind", DefDatabase<PawnKindDef>.AllDefsListForReading.Select(d => new DefPickerEntry { Id = d.defName, Label = d.label ?? d.defName, Category = d.RaceProps?.IsMechanoid == true ? "Mech" : d.RaceProps?.Animal == true ? "Animal" : d.RaceProps?.Insect == true ? "Insect" : "Pawn" }).ToList(), e => pk.pawnKindDefName = e.Id);
                            Widgets.Label(new Rect(242f, my + 3f, 20f, 22f), "%:");
                            IntField(new Rect(264f, my, 52f, 24f), $"{ev.id}_{i}_pk_{kIdx}", ref pk.weightPct, 0);
                            if (Widgets.ButtonText(new Rect(322f, my, 28f, 24f), "×"))
                            {
                                step.pawnKindPool.RemoveAt(kIdx);
                                break;
                            }
                            my += 28f;
                        }
                    }
                }

                y += cardH + 8f;
            }

            // Section 4: End Condition & On End
            y += 10f;
            GUI.color = new Color(1f, 1f, 1f, 0.22f);
            Widgets.DrawLineHorizontal(0f, y, contentW);
            GUI.color = Color.white;
            y += 12f;

            Widgets.Label(new Rect(0f, y, contentW, 22f), "<b>4. End Condition & On End</b>");
            y += 26f;

            Widgets.Label(new Rect(0f, y + 3f, 110f, 22f), "End condition:");
            if (Widgets.ButtonText(new Rect(112f, y, 220f, 24f), ev.endCondition.ToString()))
            {
                var ecValues = (EndConditionType[])Enum.GetValues(typeof(EndConditionType));
                Find.WindowStack.Add(new FloatMenu(ecValues.Select(m => new FloatMenuOption(m.ToString(), () => ev.endCondition = m)).ToList()));
            }
            if (ev.endCondition != EndConditionType.Immediate)
            {
                Widgets.Label(new Rect(344f, y + 3f, 70f, 22f), "Max days:");
                FloatField(new Rect(416f, y, 56f, 24f), ev.id + "_maxd", ref ev.maxDurationDays);
                y += 30f;

                if (ev.endCondition == EndConditionType.AfterDuration)
                {
                    Widgets.Label(new Rect(0f, y + 3f, 110f, 22f), "Duration (days):");
                    FloatField(new Rect(112f, y, 64f, 24f), ev.id + "_dur", ref ev.endDurationDays);
                }
                else if (ev.endCondition == EndConditionType.UntilTaggedPawnsNeutralized
                    || ev.endCondition == EndConditionType.UntilTaggedConditionEnds
                    || ev.endCondition == EndConditionType.UntilTaggedQuestEnded)
                {
                    Widgets.Label(new Rect(0f, y + 3f, 110f, 22f), "Watch tag:");
                    ev.endConditionTag = Widgets.TextField(new Rect(112f, y, 140f, 24f), ev.endConditionTag ?? "");
                }

                Widgets.Label(new Rect(270f, y + 3f, 140f, 22f), "Remove cond. tag:");
                ev.removeConditionTag = Widgets.TextField(new Rect(416f, y, 140f, 24f), ev.removeConditionTag ?? "");
                y += 30f;

                ev.endLetterTitle = LabeledText(0f, ref y, contentW, "End title:", ev.endLetterTitle);
                ev.endLetterText = LabeledText(0f, ref y, contentW, "End text:", ev.endLetterText);
            }

            Widgets.EndScrollView();
        }

        private void OpenSimpleDefPicker(string title, List<DefPickerEntry> entries, Action<DefPickerEntry> onPick)
        {
            var sorted = entries.OrderBy(e => e.Label).ToList();
            sorted.Insert(0, new DefPickerEntry { Id = "", Label = "(None / Auto)", Category = "Clear" });
            Find.WindowStack.Add(new DefPickerWindow(title, sorted, onPick));
        }

        private void OpenStepPicker(CustomEventStep step)
        {
            if (step.type == CustomStepType.ExistingAction)
            {
                if (ActionList.actionList == null) ActionList.GenerateActionLookup();
                string selfHash = (selectedIndex >= 0 && selectedIndex < workingEvents.Count) ? workingEvents[selectedIndex].ActionHash : "";
                var entries = ActionList.actionList
                    .Where(a => a != null && (a.ActionHash ?? a.GenerateActionHash()) != selfHash)
                    .Select(a => new DefPickerEntry
                    {
                        Id = a.ActionHash ?? a.GenerateActionHash(),
                        Label = a is CustomEventAction ? $"[Custom] {a.Name}" : a.Name,
                        Category = a is CustomEventAction ? "Custom Event" : a.Category
                    })
                    .OrderBy(e => e.Label)
                    .ToList();
                Find.WindowStack.Add(new DefPickerWindow("Pick Action", entries, e => { step.targetDefName = e.Id; step.targetLabel = e.Label; }));
            }
            else if (step.type == CustomStepType.Item)
            {
                var entries = DefDatabase<ThingDef>.AllDefsListForReading
                    .Where(d => d.category == ThingCategory.Item)
                    .Select(d => new DefPickerEntry { Id = d.defName, Label = d.label ?? d.defName, Category = d.thingCategories?.FirstOrDefault()?.defName ?? "Item", IconDef = d })
                    .OrderBy(e => e.Label)
                    .ToList();
                Find.WindowStack.Add(new DefPickerWindow("Pick Item (ThingDef)", entries, e => { step.targetDefName = e.Id; step.targetLabel = e.Label; }));
            }
            else if (step.type == CustomStepType.Condition)
            {
                var entries = DefDatabase<GameConditionDef>.AllDefsListForReading
                    .Select(d => new DefPickerEntry { Id = d.defName, Label = d.label ?? d.defName, Category = "GameCondition" })
                    .OrderBy(e => e.Label)
                    .ToList();
                Find.WindowStack.Add(new DefPickerWindow("Pick Condition", entries, e => { step.targetDefName = e.Id; step.targetLabel = e.Label; }));
            }
            else if (step.type == CustomStepType.Quest)
            {
                var entries = DefDatabase<QuestScriptDef>.AllDefsListForReading
                    .Select(d => new DefPickerEntry { Id = d.defName, Label = d.defName, Category = "Quest" })
                    .OrderBy(e => e.Label)
                    .ToList();
                Find.WindowStack.Add(new DefPickerWindow("Pick Quest (QuestScriptDef)", entries, e => { step.targetDefName = e.Id; step.targetLabel = e.Label; }));
            }
            else if (step.type == CustomStepType.PawnEffect)
            {
                if (step.pawnEffectKind == PawnEffectKind.Inspiration)
                {
                    var entries = DefDatabase<InspirationDef>.AllDefsListForReading
                        .Select(d => new DefPickerEntry { Id = d.defName, Label = d.label ?? d.defName, Category = "Inspiration" })
                        .OrderBy(e => e.Label).ToList();
                    Find.WindowStack.Add(new DefPickerWindow("Pick Inspiration", entries, e => { step.targetDefName = e.Id; step.targetLabel = e.Label; }));
                }
                else if (step.pawnEffectKind == PawnEffectKind.MentalState)
                {
                    var entries = DefDatabase<MentalStateDef>.AllDefsListForReading
                        .Select(d => new DefPickerEntry { Id = d.defName, Label = d.label ?? d.defName, Category = "MentalState" })
                        .OrderBy(e => e.Label).ToList();
                    Find.WindowStack.Add(new DefPickerWindow("Pick Mental State", entries, e => { step.targetDefName = e.Id; step.targetLabel = e.Label; }));
                }
                else
                {
                    var entries = DefDatabase<HediffDef>.AllDefsListForReading
                        .Select(d => new DefPickerEntry { Id = d.defName, Label = d.label ?? d.defName, Category = "Hediff" })
                        .OrderBy(e => e.Label).ToList();
                    Find.WindowStack.Add(new DefPickerWindow("Pick Hediff / Implant", entries, e => { step.targetDefName = e.Id; step.targetLabel = e.Label; }));
                }
            }
        }

        private void DrawBottomBar(Rect rect)
        {
            float x = rect.x;
            bool hasSel = selectedIndex >= 0 && selectedIndex < workingEvents.Count;
            if (hasSel && Widgets.ButtonText(new Rect(x, rect.y, 82f, 28f), "Delete"))
            {
                var removed = workingEvents[selectedIndex];
                if (!string.IsNullOrEmpty(removed.linkedRewardId))
                    ColonyCastAPI.DeleteChannelPointReward(removed.linkedRewardId, removed.name);
                workingEvents.RemoveAt(selectedIndex);
                selectedIndex = workingEvents.Count > 0 ? Math.Min(selectedIndex, workingEvents.Count - 1) : -1;
            }
            x += 90f;
            if (hasSel && Widgets.ButtonText(new Rect(x, rect.y, 86f, 28f), "Duplicate"))
            {
                var dup = workingEvents[selectedIndex].Clone();
                dup.id = Guid.NewGuid().ToString("N").Substring(0, 8);
                dup.linkedRewardId = ""; // copy starts unlinked so it won't overwrite the original Twitch reward
                dup.name += " (copy)";
                workingEvents.Add(dup);
                selectedIndex = workingEvents.Count - 1;
            }
            x += 94f;
            var scheduler = CustomEventScheduler.Get();
            int activeCount = scheduler?.ActiveCount ?? 0;
            if (Widgets.ButtonText(new Rect(x, rect.y, 130f, 28f), $"Stop active ({activeCount})"))
                scheduler?.StopAll();

            // Right-aligned actions
            float rx = rect.xMax;
            rx -= 130f;
            if (Widgets.ButtonText(new Rect(rx, rect.y, 130f, 28f), "Save & Sync"))
                SaveAndSync();
            rx -= 100f;
            if (Widgets.ButtonText(new Rect(rx, rect.y, 92f, 28f), "Revert"))
                ReloadFromSettings();
            rx -= 100f;
            bool canTest = hasSel && Find.CurrentMap != null;
            if (canTest && Widgets.ButtonText(new Rect(rx, rect.y, 92f, 28f), "Test now"))
                CustomEventExecutor.TriggerEvent(workingEvents[selectedIndex], 1, "Test");
            else if (!canTest)
            {
                GUI.color = Color.gray;
                Widgets.ButtonText(new Rect(rx, rect.y, 92f, 28f), "Test now", true, false, Color.gray);
                GUI.color = Color.white;
            }
        }

        private string LabeledText(float x, ref float y, float width, string label, string val)
        {
            Widgets.Label(new Rect(x, y + 3f, 96f, 22f), label);
            string res = Widgets.TextField(new Rect(x + 98f, y, width - 98f, 24f), val ?? "");
            y += 28f;
            return res;
        }

        private void IntField(Rect rect, string key, ref int value, int min)
        {
            if (!numBuffers.TryGetValue(key, out var buf)) buf = value.ToString();
            Widgets.TextFieldNumeric(rect, ref value, ref buf, min);
            numBuffers[key] = buf;
        }

        private void FloatField(Rect rect, string key, ref float value)
        {
            if (!numBuffers.TryGetValue(key, out var buf)) buf = value.ToString("0.##");
            buf = Widgets.TextField(rect, buf);
            if (float.TryParse(buf, out var parsed) && parsed >= 0f) value = parsed;
            numBuffers[key] = buf;
        }
    }
}
