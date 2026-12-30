using System;
using System.Collections.Generic;
using System.Linq;

using Verse;

namespace ColonyCast
{
    public static class ActionList
    {
        public static List<IAction> actionList;
        public static Dictionary<string, IAction> actionLookup;

        // Bring all the lists together from the categories
        public static List<IAction> GenerateActionList()
        {
            actionList = new List<IAction>();

            actionList = actionList.Concat(ColonistList.colonistList)
            .Concat(EventList.eventList)
            .Concat(GearList.gearList)
            .Concat(OrbitalList.orbitalList)
            .Concat(GenerateAllItemActions.GenerateThingDefActions())
            .Concat(GenerateWeatherActions.GenerateWeatherDefActions())
            .Concat(GenerateGameConditionActions.GenerateGameConditionDefActions())
            .Concat(GenerateInspirationActions.GenerateInspirationDefActions())
            .Concat(GenerateMentalBreakActions.GenerateMentalBreakDefActions())
            .Concat(GenerateHeDiffActions.GenerateHeDiffDefActions())
            .Concat(GenerateTameAnimalActions.GeneratetameAnimalDefActions())
            .Concat(GenerateUntameAnimalActions.GenerateUntameAnimalDefActions())
            .ToList();

            if (ColonyCastSettings.customEvents != null)
            {
                foreach (var ev in ColonyCastSettings.customEvents)
                {
                    if (ev != null && !string.IsNullOrEmpty(ev.id))
                        actionList.Add(new CustomEvents.CustomEventAction(ev));
                }
            }

            return actionList;
        }

        // Make a dictionary lookup of all commands
        public static Dictionary<string, IAction> GenerateActionLookup()
        {
            actionLookup = new Dictionary<string, IAction>();
            GenerateActionList();

            var uniqueActions = new List<IAction>();
            var duplicateNames = new List<string>();
            foreach (var action in actionList)
            {
                string hash;
                try
                {
                    hash = action.GenerateActionHash();
                }
                catch (Exception e)
                {
                    Log.Warning($"ColonyCast: skipping action '{action.Name}' (hash generation failed): {e.Message}");
                    continue;
                }
                if (actionLookup.ContainsKey(hash))
                {
                    duplicateNames.Add(action.Name);
                    continue;
                }
                actionLookup.Add(hash, action);
                uniqueActions.Add(action);
            }
            // Keep actionList in sync with the lookup so the server only receives unique commands.
            actionList = uniqueActions;
            if (duplicateNames.Count > 0)
            {
                Log.Warning($"ColonyCast: skipped {duplicateNames.Count} duplicate action(s) with colliding hashes: {string.Join(", ", duplicateNames.Distinct().Take(10))}");
            }

            return actionLookup;
        }

        public static ValidCommandPayloadGenerator ActionListToApi()
        {
            // Make sure the list and dictionary are up to date
            GenerateActionLookup();
            List <ValidCommand> commands = actionList.Select(action => action.ToApiCall()).ToList();
            return new ValidCommandPayloadGenerator(commands);
        }
    }
}
