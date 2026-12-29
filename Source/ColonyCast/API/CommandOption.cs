using System;
using System.Collections.Generic;
using Verse;

#pragma warning disable IDE1006 // Naming Styles
namespace ColonyCast
{
    public class CommandOption : ICloneable, IExposable
    {
        private string _actionHash;
        private int _localCooldownMs;
        private int _globalCooldownMs;
        private int _costSilverStore;
        private bool _storeEnabled = true;

        public string actionHash { get => _actionHash; set => _actionHash = value; }
        public int localCooldownMs { get => _localCooldownMs; set => _localCooldownMs = value; }
        public int globalCooldownMs { get => _globalCooldownMs; set => _globalCooldownMs = value; }
        public int costSilverStore { get => _costSilverStore; set => _costSilverStore = value; }
        public bool storeEnabled { get => _storeEnabled; set => _storeEnabled = value; }

        public IAction Action()
        {
            if (string.IsNullOrEmpty(this.actionHash) || ActionList.actionLookup == null) return null;
            return ActionList.actionLookup.TryGetValue(this.actionHash, out var action) ? action : null;
        }

        public object Clone()
        {
            return new CommandOption()
            {
                actionHash = actionHash,
                localCooldownMs = localCooldownMs,
                globalCooldownMs = globalCooldownMs,
                costSilverStore = costSilverStore,
                storeEnabled = storeEnabled
            };
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref _actionHash, "ActionHash");
            Scribe_Values.Look(ref _localCooldownMs, "localCooldownMs");
            Scribe_Values.Look(ref _globalCooldownMs, "globalCooldownMs");
            Scribe_Values.Look(ref _costSilverStore, "costSilverStore");
            Scribe_Values.Look(ref _storeEnabled, "storeEnabled", true);
        }
    }

    public class CommandOptionList : ICloneable
    {
        public List<CommandOption> commandOptions { get; set; }

        public object Clone()
        {
            return new CommandOptionList()
            {
                commandOptions = commandOptions
            };
        }
    }


    public class ValidCommandPostResponse
    {
        public bool success;
    }
}