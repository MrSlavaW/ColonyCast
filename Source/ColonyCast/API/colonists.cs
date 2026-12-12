using System.Collections.Generic;

#pragma warning disable IDE1006 // Naming Styles
namespace ColonyCast
{
    public class ColonistRosterEntry
    {
        public string thingId { get; set; }
        public string name { get; set; }
        public string status { get; set; } // alive | dead | gone
    }

    public class ColonistSyncRequest
    {
        public List<ColonistRosterEntry> colonists { get; set; }
        public string colonyId { get; set; }
        public string colonyName { get; set; }
        public bool adoptBalances { get; set; }
        public List<BalanceSnapshotEntry> balances { get; set; }
    }

    public class BalanceSnapshotEntry
    {
        public string userId { get; set; }
        public long balance { get; set; }
    }

    public class ColonistRow
    {
        public string thingId { get; set; }
        public string name { get; set; }
        public string status { get; set; } // alive | dead | archived
        public string userId { get; set; }
        public string opaqueId { get; set; }
        public string displayName { get; set; }
        public string boundSource { get; set; }
        public string updatedAt { get; set; }
    }

    public class CreateRaffleRequest
    {
        public string thingId { get; set; }
        public int durationSeconds { get; set; }
    }

    public class ColonistBindRequest
    {
        public string thingId { get; set; }
        public string userId { get; set; }
        public string opaqueId { get; set; }
        public string displayName { get; set; }
        public string source { get; set; }
    }

    public class BindByLoginRequest
    {
        public string thingId { get; set; }
        public string login { get; set; }
    }

    public class ColonistThingRequest
    {
        public string thingId { get; set; }
    }

    public class ColonistRowResponse
    {
        public ColonistRow colonist { get; set; }
    }

    public class ViewerEntry
    {
        public string userId { get; set; }
        public string opaqueId { get; set; }
        public string displayName { get; set; }
        public string lastOpenUtc { get; set; }
        public bool openedCurrentStream { get; set; }

        public string Label()
        {
            string name = !string.IsNullOrEmpty(displayName) ? displayName
                : !string.IsNullOrEmpty(userId) ? userId : opaqueId;
            return openedCurrentStream ? name + " (this stream)" : name;
        }
    }

    public class ViewersResponse
    {
        public List<ViewerEntry> viewers { get; set; }
    }

    public class ColonistListResponse
    {
        public int synced { get; set; }
        public List<ColonistRow> colonists { get; set; }
        public List<BalanceSnapshotEntry> balances { get; set; }
    }
}
