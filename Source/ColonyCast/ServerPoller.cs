using Multiplayer.API;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RimWorld;
using Verse;

namespace ColonyCast
{
    class ServerPoller : GameComponent
    {
        static DateTime lastGETRequest = DateTime.UtcNow;
        static readonly TimeSpan timeBetweenRequests = TimeSpan.FromSeconds(30d);
        static DateTime lastColonistSync = DateTime.MinValue;
        static readonly TimeSpan colonistSyncInterval = TimeSpan.FromSeconds(60d);
        static ConcurrentQueue<Command> commandQueue = new ConcurrentQueue<Command>();

        private DateTime previousDateTime;

        public ServerPoller(Game game)
        {
        }

        public override void ExposeData()
        {
            base.ExposeData();
            List<SavedCommand> saved = null;
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                saved = new List<SavedCommand>();
                foreach (var c in commandQueue.ToArray())
                {
                    saved.Add(new SavedCommand
                    {
                        actionHash = c.actionHash,
                        amount = c.amount,
                        boughtBy = c.boughtBy,
                        buyerKey = c.buyerKey
                    });
                }
            }
            Scribe_Collections.Look(ref saved, "pendingCommands", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && saved != null)
            {
                foreach (var s in saved)
                {
                    if (s == null || string.IsNullOrEmpty(s.actionHash)) continue;
                    commandQueue.Enqueue(new Command
                    {
                        actionHash = s.actionHash,
                        amount = s.amount,
                        boughtBy = s.boughtBy,
                        buyerKey = s.buyerKey
                    });
                }
            }
        }

        private class SavedCommand : IExposable
        {
            public string actionHash;
            public int amount;
            public string boughtBy;
            public string buyerKey;

            public void ExposeData()
            {
                Scribe_Values.Look(ref actionHash, "actionHash");
                Scribe_Values.Look(ref amount, "amount", 1);
                Scribe_Values.Look(ref boughtBy, "boughtBy");
                Scribe_Values.Look(ref buyerKey, "buyerKey");
            }
        }

        public override void FinalizeInit()
        {
            previousDateTime = DateTime.Now;
        }

        public override void GameComponentUpdate()
        {
            // Run polling on Update() so the server stays SessionActive even while paused.
            if (ColonyCastSettings.initialiseSuccessful)
            {
                if (DateTime.UtcNow - lastGETRequest > timeBetweenRequests)
                {
                    lastGETRequest = DateTime.UtcNow;
                    ServerChecker();
                }
            }

            // Colonist roster sync (main-thread snapshot, background HTTP, apply next frame).
            var registry = ColonistRegistryComponent.Get();
            if (registry != null && registry.PendingResponse != null)
            {
                registry.ApplySyncResponse(registry.PendingResponse);
                registry.PendingResponse = null;
            }
            if (registry != null && ColonyCastSettings.initialiseSuccessful &&
                DateTime.UtcNow - lastColonistSync > colonistSyncInterval)
            {
                lastColonistSync = DateTime.UtcNow;
                var snapshot = registry.CollectEntries();
                string colonyId = registry.colonyId;
                string colonyName = Find.World?.info?.name;
                bool adopt = registry.AdoptPending;
                var balancesSnapshot = registry.balances
                    .Select(kv => new BalanceSnapshotEntry { userId = kv.Key, balance = kv.Value })
                    .ToList();
                Task.Run(() =>
                {
                    try
                    {
                        var resp = ColonyCastAPI.SyncColonists(snapshot, colonyId, colonyName, adopt, balancesSnapshot);
                        if (resp != null)
                        {
                            registry.AdoptPending = false;
                            registry.PendingResponse = resp;
                        }
                    }
                    catch (System.Exception e)
                    {
                        Log.Warning($"ColonyCast: colonist sync failed: {e.Message}");
                    }
                });
            }
        }

        public override void GameComponentTick()
        {
            if (commandQueue.TryDequeue(out Command command))
            {
                // Unknown hash (mod list changed / stale command): drop it instead of crashing the tick.
                if (ActionList.actionLookup == null || !ActionList.actionLookup.TryGetValue(command.actionHash, out IAction action))
                {
                    Log.Warning($"ColonyCast: dropping command with unknown actionHash '{command.actionHash}' (amount={command.amount}, boughtBy={command.boughtBy}).");
                    return;
                }
                try
                {
                    if (action.IsDrop)
                    {
                        bool isPoll = command.boughtBy == "Poll";
                        int unitPrice = action.CostSilverStore;
                        if (ColonyCastSettings.storedOptions != null)
                        {
                            var opt = ColonyCastSettings.storedOptions.FirstOrDefault(o => o != null && o.actionHash == command.actionHash);
                            if (opt != null && opt.costSilverStore >= 0) unitPrice = opt.costSilverStore;
                        }
                        var drop = new PendingDrop
                        {
                            id = Guid.NewGuid().ToString("N"),
                            actionHash = command.actionHash,
                            name = action.Name,
                            category = action.Category,
                            source = isPoll ? "poll" : "store",
                            boughtBy = command.boughtBy,
                            buyerKey = isPoll ? null : command.buyerKey,
                            amount = command.amount,
                            refundSilver = isPoll ? 0 : unitPrice * command.amount,
                            limitUnits = isPoll || ColonyCastSettings.purchaseLimitMode == "off" ? 0 : (ColonyCastSettings.purchaseLimitMode == "drop" ? 1 : command.amount),
                            receivedTicks = DateTime.UtcNow.Ticks
                        };
                        PendingDropsComponent.SyncAddDrop(drop);
                        string who = isPoll
                            ? "Your Twitch viewers"
                            : $"<color=#9147ff>{command.boughtBy}</color>";
                        string dropsKey = DefDatabase<KeyBindingDef>.GetNamed("ColonyCast_OpenDrops", false)?.MainKeyLabel;
                        string dropsHint = !string.IsNullOrEmpty(dropsKey) ? $"open Drops ({dropsKey})" : "open Drops";
                        AlertManager.PendingDropNotification(
                            $"{who} gifted you {action.Name} x{command.amount}. It awaits placement — {dropsHint}.");
                    }
                    else
                    {
                        action.Execute(command.amount, command.boughtBy);
                    }
                }
                catch (Exception e)
                {
                    // Isolate a failing action: log and keep processing the queue.
                    Log.Error($"ColonyCast: action '{action.Name}' ({command.actionHash}) failed (amount={command.amount}, boughtBy={command.boughtBy}): {e}");
                }
                Find.TickManager.slower.SignalForceNormalSpeedShort();
            }
        }

        public static async void ServerChecker()
        {
            try
            {
                await Task.Run(() =>
                    {
                        List<Command> commands = ColonyCastAPI.GetCommands();

                        foreach (Command command in commands)
                        {
                            addCommandToQueue(command);
                        }
                    });
            }
            catch (Exception e)
            {
                // Never let a failed poll escape as an unhandled async-void exception.
                Log.Warning($"ColonyCast: command poll failed: {e.Message}");
            }
        }

        [SyncMethod]
        public static void addCommandToQueue(Command command)
        {
            commandQueue.Enqueue(command);
        }
    }
}
