using Multiplayer.API;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Verse;

namespace ColonyCast
{
    class ServerPoller : GameComponent
    {
        static DateTime lastGETRequest = DateTime.UtcNow;
        static readonly TimeSpan timeBetweenRequests = TimeSpan.FromSeconds(30d);
        static ConcurrentQueue<Command> commandQueue = new ConcurrentQueue<Command>();

        private DateTime previousDateTime;

        public ServerPoller(Game game)
        {
        }

        public override void FinalizeInit()
        {
            previousDateTime = DateTime.Now;
        }

        public override void GameComponentTick()
        {
            // Only do this stuff if the mod successfully connected to the server
            if (ColonyCastSettings.initialiseSuccessful)
            {
                if (DateTime.UtcNow - lastGETRequest > timeBetweenRequests)
                {
                    lastGETRequest = DateTime.UtcNow;
                    ServerChecker();
                }
            }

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
                    action.Execute(command.amount, command.boughtBy);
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
