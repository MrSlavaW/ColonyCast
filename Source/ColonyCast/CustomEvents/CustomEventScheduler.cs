using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ColonyCast.CustomEvents
{
    public class ScheduledCustomStep : IExposable
    {
        public CustomEventStep step;
        public string boughtBy;
        public int executeAtTick;
        public string activeEventId;

        public void ExposeData()
        {
            Scribe_Deep.Look(ref step, "step");
            Scribe_Values.Look(ref boughtBy, "boughtBy");
            Scribe_Values.Look(ref executeAtTick, "executeAtTick", 0);
            Scribe_Values.Look(ref activeEventId, "activeEventId");
        }
    }

    public class PeriodicCustomStep : IExposable
    {
        public CustomEventStep step;
        public string boughtBy;
        public string activeEventId;
        public int nextRunTick;
        public int runsDone;
        public int maxRepeats;

        public void ExposeData()
        {
            Scribe_Deep.Look(ref step, "step");
            Scribe_Values.Look(ref boughtBy, "boughtBy");
            Scribe_Values.Look(ref activeEventId, "activeEventId");
            Scribe_Values.Look(ref nextRunTick, "nextRunTick", 0);
            Scribe_Values.Look(ref runsDone, "runsDone", 0);
            Scribe_Values.Look(ref maxRepeats, "maxRepeats", 0);
        }
    }

    public class ActiveCustomEvent : IExposable
    {
        public string instanceId;
        public string eventName;
        public string boughtBy;
        public EndConditionType endCondition = EndConditionType.Immediate;
        public string endConditionTag = "";
        public int endAtTick = 0;
        public int maxEndTick = 0;
        public string removeConditionTag = "";
        public string endLetterTitle = "";
        public string endLetterText = "";

        public List<Pawn> trackedPawns = new List<Pawn>();
        public List<string> trackedPawnTags = new List<string>();
        public List<string> trackedConditions = new List<string>();
        public List<Quest> trackedQuests = new List<Quest>();
        public List<string> trackedQuestTags = new List<string>();

        public void AddTrackedPawn(Pawn pawn, string tag)
        {
            if (pawn == null) return;
            trackedPawns.Add(pawn);
            trackedPawnTags.Add(tag ?? "");
        }

        public void AddTrackedCondition(string tag, string defName)
        {
            if (string.IsNullOrEmpty(defName)) return;
            trackedConditions.Add($"{tag ?? ""}|{defName}");
        }

        public void AddTrackedQuest(Quest quest, string tag)
        {
            if (quest == null) return;
            trackedQuests.Add(quest);
            trackedQuestTags.Add(tag ?? "");
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref instanceId, "instanceId");
            Scribe_Values.Look(ref eventName, "eventName");
            Scribe_Values.Look(ref boughtBy, "boughtBy");
            Scribe_Values.Look(ref endCondition, "endCondition", EndConditionType.Immediate);
            Scribe_Values.Look(ref endConditionTag, "endConditionTag", "");
            Scribe_Values.Look(ref endAtTick, "endAtTick", 0);
            Scribe_Values.Look(ref maxEndTick, "maxEndTick", 0);
            Scribe_Values.Look(ref removeConditionTag, "removeConditionTag", "");
            Scribe_Values.Look(ref endLetterTitle, "endLetterTitle", "");
            Scribe_Values.Look(ref endLetterText, "endLetterText", "");
            Scribe_Collections.Look(ref trackedPawns, "trackedPawns", LookMode.Reference);
            Scribe_Collections.Look(ref trackedPawnTags, "trackedPawnTags", LookMode.Value);
            Scribe_Collections.Look(ref trackedConditions, "trackedConditions", LookMode.Value);
            Scribe_Collections.Look(ref trackedQuests, "trackedQuests", LookMode.Reference);
            Scribe_Collections.Look(ref trackedQuestTags, "trackedQuestTags", LookMode.Value);
            if (trackedPawns == null) trackedPawns = new List<Pawn>();
            if (trackedPawnTags == null) trackedPawnTags = new List<string>();
            if (trackedConditions == null) trackedConditions = new List<string>();
            if (trackedQuests == null) trackedQuests = new List<Quest>();
            if (trackedQuestTags == null) trackedQuestTags = new List<string>();
        }
    }

    public class CustomEventScheduler : GameComponent
    {
        public List<ScheduledCustomStep> scheduled = new List<ScheduledCustomStep>();
        public List<PeriodicCustomStep> periodic = new List<PeriodicCustomStep>();
        public List<ActiveCustomEvent> activeEvents = new List<ActiveCustomEvent>();

        public CustomEventScheduler(Game game)
        {
        }

        public static CustomEventScheduler Get()
        {
            return Current.Game?.GetComponent<CustomEventScheduler>();
        }

        public void ScheduleStep(CustomEventStep step, string boughtBy, int executeAtTick, string activeEventId = null)
        {
            if (step == null) return;
            scheduled.Add(new ScheduledCustomStep
            {
                step = step,
                boughtBy = boughtBy,
                executeAtTick = executeAtTick,
                activeEventId = activeEventId
            });
        }

        public void RegisterPeriodicStep(CustomEventStep step, string boughtBy, string activeEventId, int firstRunTick)
        {
            if (step == null || step.repeatEverySeconds <= 0) return;
            periodic.Add(new PeriodicCustomStep
            {
                step = step.Clone(),
                boughtBy = boughtBy,
                activeEventId = activeEventId,
                nextRunTick = firstRunTick,
                runsDone = 0,
                maxRepeats = step.maxRepeats
            });
        }

        public void RegisterActiveEvent(ActiveCustomEvent ev)
        {
            if (ev != null) activeEvents.Add(ev);
        }

        public ActiveCustomEvent FindActiveEvent(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return null;
            return activeEvents.FirstOrDefault(e => e.instanceId == instanceId);
        }

        public int ActiveCount => (scheduled?.Count ?? 0) + (periodic?.Count ?? 0) + (activeEvents?.Count ?? 0);

        public void StopAll()
        {
            var map = Find.CurrentMap;
            if (map != null)
            {
                foreach (var ev in activeEvents)
                    RemoveLinkedConditions(ev, map, removeAll: true);
            }
            scheduled.Clear();
            periodic.Clear();
            activeEvents.Clear();
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref scheduled, "scheduledCustomSteps", LookMode.Deep);
            Scribe_Collections.Look(ref periodic, "periodicCustomSteps", LookMode.Deep);
            Scribe_Collections.Look(ref activeEvents, "activeCustomEvents", LookMode.Deep);
            if (scheduled == null) scheduled = new List<ScheduledCustomStep>();
            if (periodic == null) periodic = new List<PeriodicCustomStep>();
            if (activeEvents == null) activeEvents = new List<ActiveCustomEvent>();
        }

        public override void GameComponentTick()
        {
            base.GameComponentTick();
            int now = Find.TickManager.TicksGame;
            if (now % 30 != 0) return;

            Map map = Find.CurrentMap;
            if (map == null) return;

            // 1. Run delayed steps
            for (int i = scheduled.Count - 1; i >= 0; i--)
            {
                var item = scheduled[i];
                if (item == null || item.step == null) { scheduled.RemoveAt(i); continue; }
                if (now >= item.executeAtTick)
                {
                    scheduled.RemoveAt(i);
                    CustomEventExecutor.ExecuteStep(item.step, item.boughtBy, map, FindActiveEvent(item.activeEventId));
                }
            }

            // 2. Run periodic steps while their parent active event is still alive
            for (int i = periodic.Count - 1; i >= 0; i--)
            {
                var p = periodic[i];
                if (p == null || p.step == null || p.step.repeatEverySeconds <= 0) { periodic.RemoveAt(i); continue; }
                var ctx = FindActiveEvent(p.activeEventId);
                if (ctx == null) { periodic.RemoveAt(i); continue; }
                if (p.maxRepeats > 0 && p.runsDone >= p.maxRepeats) { periodic.RemoveAt(i); continue; }
                if (now >= p.nextRunTick)
                {
                    p.runsDone++;
                    p.nextRunTick = now + p.step.repeatEverySeconds * 60;
                    CustomEventExecutor.ExecuteStep(p.step, p.boughtBy, map, ctx);
                }
            }

            // 3. Check active event end conditions (~every 1s)
            if (now % 60 != 0 || activeEvents.Count == 0) return;
            for (int i = activeEvents.Count - 1; i >= 0; i--)
            {
                var ev = activeEvents[i];
                if (ev == null) { activeEvents.RemoveAt(i); continue; }

                bool hasPending = scheduled.Any(s => s.activeEventId == ev.instanceId);
                if (hasPending) continue;

                if (ShouldEnd(ev, map, now))
                {
                    activeEvents.RemoveAt(i);
                    periodic.RemoveAll(p => p.activeEventId == ev.instanceId);
                    ResolveEventEnd(ev, map);
                }
            }
        }

        private bool ShouldEnd(ActiveCustomEvent ev, Map map, int now)
        {
            if (ev.maxEndTick > 0 && now >= ev.maxEndTick) return true;

            switch (ev.endCondition)
            {
                case EndConditionType.Immediate:
                    return true;
                case EndConditionType.AfterDuration:
                    return now >= ev.endAtTick;
                case EndConditionType.UntilTaggedPawnsNeutralized:
                    string watchTag = ev.endConditionTag ?? "";
                    bool anyAlive = false;
                    for (int i = 0; i < ev.trackedPawns.Count; i++)
                    {
                        var p = ev.trackedPawns[i];
                        string pTag = i < ev.trackedPawnTags.Count ? ev.trackedPawnTags[i] : "";
                        if (!string.IsNullOrEmpty(watchTag) && pTag != watchTag) continue;
                        if (p != null && p.Spawned && !p.Dead && !p.Downed && !p.IsPrisoner && p.HostileTo(Faction.OfPlayer))
                        {
                            anyAlive = true;
                            break;
                        }
                    }
                    return !anyAlive;
                case EndConditionType.UntilNoHostilesOnMap:
                    return !GenHostility.AnyHostileActiveThreatToPlayer(map);
                case EndConditionType.UntilTaggedConditionEnds:
                    string condTag = ev.endConditionTag ?? "";
                    foreach (var entry in ev.trackedConditions)
                    {
                        var parts = entry.Split('|');
                        if (parts.Length < 2) continue;
                        if (!string.IsNullOrEmpty(condTag) && parts[0] != condTag) continue;
                        var def = DefDatabase<GameConditionDef>.GetNamedSilentFail(parts[1]);
                        if (def != null && map.gameConditionManager.ConditionIsActive(def))
                            return false;
                    }
                    return true;
                case EndConditionType.UntilTaggedQuestEnded:
                    string qTag = ev.endConditionTag ?? "";
                    bool anyQuestActive = false;
                    for (int i = 0; i < ev.trackedQuests.Count; i++)
                    {
                        var q = ev.trackedQuests[i];
                        string tag = i < ev.trackedQuestTags.Count ? ev.trackedQuestTags[i] : "";
                        if (!string.IsNullOrEmpty(qTag) && tag != qTag) continue;
                        if (q != null && (q.State == QuestState.NotYetAccepted || q.State == QuestState.Ongoing))
                        {
                            anyQuestActive = true;
                            break;
                        }
                    }
                    return !anyQuestActive;
                default:
                    return true;
            }
        }

        private void ResolveEventEnd(ActiveCustomEvent ev, Map map)
        {
            RemoveLinkedConditions(ev, map, removeAll: string.IsNullOrEmpty(ev.removeConditionTag));
            if (!string.IsNullOrEmpty(ev.endLetterText))
            {
                string title = string.IsNullOrEmpty(ev.endLetterTitle) ? $"{ev.eventName} ended" : ev.endLetterTitle;
                string body = ev.endLetterText
                    .Replace("{buyer}", ev.boughtBy ?? "Viewer")
                    .Replace("{eventName}", ev.eventName ?? "Custom Event");
                Find.LetterStack.ReceiveLetter(title, body, LetterDefOf.PositiveEvent);
            }
        }

        private void RemoveLinkedConditions(ActiveCustomEvent ev, Map map, bool removeAll)
        {
            string targetTag = ev.removeConditionTag ?? "";
            foreach (var entry in ev.trackedConditions)
            {
                var parts = entry.Split('|');
                if (parts.Length < 2) continue;
                if (!removeAll && parts[0] != targetTag) continue;
                var def = DefDatabase<GameConditionDef>.GetNamedSilentFail(parts[1]);
                if (def == null) continue;
                var active = map.gameConditionManager.GetActiveCondition(def);
                if (active != null) active.End();
            }
        }
    }
}
