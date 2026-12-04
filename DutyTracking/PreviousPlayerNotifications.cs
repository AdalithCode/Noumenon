using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace MentorRouletteTracker.DutyTracking;

internal sealed class PreviousPlayerNotifications : IDisposable
{
    private readonly Configuration config;
    private readonly DutyTrackerService tracker;
    private readonly IPartyList partyList;
    private readonly IObjectTable objectTable;
    private readonly ICondition condition;
    private readonly IFramework framework;
    private readonly IChatGui chat;
    private DutyRecord? duty;
    private readonly HashSet<(string Name, string World)> notified = new();
    private readonly Dictionary<(string Name, string World), int> previousDuties = new();
    private (long Version, int Count)? historyKey;
    private DateTime nextCheck;
    private readonly Action<string, string> openHistory;
    private readonly Dictionary<(string Name, string World), DalamudLinkPayload> links = new();
    private uint nextLinkId;

    public PreviousPlayerNotifications(Configuration config, DutyTrackerService tracker,
        IPartyList partyList, IObjectTable objectTable, ICondition condition,
        IFramework framework, IChatGui chat, Action<string, string> openHistory)
    {
        this.config = config;
        this.tracker = tracker;
        this.partyList = partyList;
        this.objectTable = objectTable;
        this.condition = condition;
        this.framework = framework;
        this.chat = chat;
        this.openHistory = openHistory;
        framework.Update += Update;
    }

    private void Update(IFramework _)
    {
        if (DateTime.UtcNow < nextCheck)
            return;
        nextCheck = DateTime.UtcNow.AddSeconds(1);

        var active = tracker.ActiveDuty;
        if (!ReferenceEquals(active, duty))
        {
            duty = active;
            notified.Clear();
            previousDuties.Clear();
            historyKey = null;
        }

        if (!config.NotifyPreviousPlayers || !config.StorageAvailable || active == null ||
            !condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BetweenAreas] ||
            condition[ConditionFlag.BetweenAreas51] || objectTable.LocalPlayer == null)
            return;

        var history = config.History;
        var key = (history.ChangeVersion, history.Records.Count);
        if (historyKey != key)
        {
            previousDuties.Clear();
            foreach (var record in history.Records)
            {
                if (ReferenceEquals(record, active) || record.Timestamp >= active.Timestamp)
                    continue;
                var players = record.Party
                    .Where(player => !string.IsNullOrWhiteSpace(player.Name) &&
                                     !string.IsNullOrWhiteSpace(player.World))
                    .Select(player => (player.Name, player.World)).Distinct();
                foreach (var player in players)
                    previousDuties[player] = previousDuties.GetValueOrDefault(player) + 1;
            }
            historyKey = key;
        }

        foreach (var member in partyList)
        {
            if (member.World.RowId == 0 || !member.World.IsValid)
                continue;
            var player = (Name: member.Name.TextValue, World: member.World.Value.Name.ExtractText());
            if (string.IsNullOrWhiteSpace(player.Name) ||
                (player.Name == active.RecorderName && player.World == active.RecorderWorld) ||
                !notified.Add(player))
                continue;
            if (!previousDuties.TryGetValue(player, out var count))
                continue;

            var identity = config.AnonymousMode ? "a party member" : $"{player.Name}@{player.World}";
            var duties = count == 1 ? "duty" : "duties";
            if (!links.TryGetValue(player, out var link))
            {
                link = chat.AddChatLinkHandler(++nextLinkId, (_, _) =>
                {
                    if (config.StorageAvailable)
                        openHistory(player.Name, player.World);
                });
                links.Add(player, link);
            }
            var message = new SeStringBuilder()
                .AddText("[Noumenon] Previously met ")
                .Add(link).AddUiForeground(35).AddText(identity).AddUiForegroundOff()
                .Add(RawPayload.LinkTerminator)
                .AddText($" — {count} recorded {duties} together.").Build();
            chat.Print(message);
        }
    }

    public void Dispose()
    {
        framework.Update -= Update;
        foreach (var link in links.Values)
            chat.RemoveChatLinkHandler(link.CommandId);
        links.Clear();
    }
}
