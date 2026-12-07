using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;

namespace MentorRouletteTracker.DutyTracking;

internal sealed record PreviousPartyPlayer(string Name, string World, int Duties)
{
    public bool IsAlliance { get; init; }
    public uint JobId { get; init; }
    public string Job { get; init; } = string.Empty;
}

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
    private (long Version, int Count, Dictionary<string, string> Aliases)? historyKey;
    private DateTime nextCheck;
    private readonly Action<IReadOnlyList<PreviousPartyPlayer>, bool> openHistory;
    private readonly List<DalamudLinkPayload> links = new();
    private List<PreviousPartyPlayer> familiarPlayers = new();
    private readonly HashSet<(string Name, string World)> lastParty = new();
    private DateTime? partyReadySince;
    private DateTime? partyUnchangedSince;
    private bool announced;
    private uint nextLinkId;

    public PreviousPlayerNotifications(Configuration config, DutyTrackerService tracker,
        IPartyList partyList, IObjectTable objectTable, ICondition condition,
        IFramework framework, IChatGui chat, Action<IReadOnlyList<PreviousPartyPlayer>, bool> openHistory)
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
            familiarPlayers = new();
            lastParty.Clear();
            partyReadySince = null;
            partyUnchangedSince = null;
            announced = false;
        }

        if ((!config.NotifyPreviousPlayers && !config.AutoOpenPartyPlayers) || !config.StorageAvailable || active == null ||
            tracker.ActiveContentTypeId is not { } contentType || !config.PartyInfoContentTypeIds.Contains(contentType) ||
            !condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BetweenAreas] ||
            condition[ConditionFlag.BetweenAreas51] || objectTable.LocalPlayer == null)
        {
            partyReadySince = null;
            partyUnchangedSince = null;
            return;
        }

        var history = config.History;
        var key = (history.ChangeVersion, history.Records.Count, config.PlayerTrackAliases);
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
                    .Select(player => PlayerIdentityLinks.Resolve(config, player.Name, player.World)).Distinct();
                foreach (var player in players)
                    previousDuties[player] = previousDuties.GetValueOrDefault(player) + 1;
            }
            historyKey = key;
        }

        var roster = new HashSet<(string Name, string World)>();
        var partyOrder = new Dictionary<(string Name, string World), int>();
        var hudOrder = ReadPartyListOrder();
        var members = partyList.OrderBy(member =>
            hudOrder.GetValueOrDefault((ulong)member.ContentId, int.MaxValue)).ToList();
        var complete = members.Count == partyList.Length;
        var partyContentIds = members.Select(member => member.ContentId).ToHashSet();
        var alliancePlayers = new Dictionary<(string Name, string World), bool>();
        var jobs = new Dictionary<(string Name, string World), (uint Id, string Name)>();
        if (config.TrackAllianceMembers && partyList.IsAlliance)
        {
            for (var slot = 0; slot < 20; slot++)
            {
                var address = partyList.GetAllianceMemberAddress(slot);
                if (address == nint.Zero)
                    continue;
                var member = partyList.CreateAllianceMemberReference(address);
                if (member != null && member.ContentId != 0)
                    members.Add(member);
            }
        }
        foreach (var member in members)
        {
            if (member.World.RowId == 0 || !member.World.IsValid ||
                string.IsNullOrWhiteSpace(member.Name.TextValue))
            {
                complete = false;
                continue;
            }
            var player = (Name: member.Name.TextValue, World: member.World.Value.Name.ExtractText());
            if (string.IsNullOrWhiteSpace(player.World))
            {
                complete = false;
                continue;
            }
            roster.Add(player);
            var identity = PlayerIdentityLinks.Resolve(config, player.Name, player.World);
            partyOrder.TryAdd(identity, partyOrder.Count);
            alliancePlayers.TryAdd(identity, !partyContentIds.Contains(member.ContentId));
            jobs.TryAdd(identity, (member.ClassJob.RowId,
                member.ClassJob.IsValid ? member.ClassJob.Value.Abbreviation.ExtractText() : string.Empty));
        }
        var ready = IsPartyReadyForAnnouncement(roster, complete, DateTime.UtcNow);
        if (!announced)
        {
            // The initial message should describe the latest party, including anyone still loading in.
            notified.Clear();
            familiarPlayers.Clear();
        }
        foreach (var player in roster)
        {
            var identity = PlayerIdentityLinks.Resolve(config, player.Name, player.World);
            if ((player.Name == active.RecorderName && player.World == active.RecorderWorld) ||
                !notified.Add(identity))
                continue;
            var count = previousDuties.GetValueOrDefault(identity);
            familiarPlayers.Add(new PreviousPartyPlayer(player.Name, player.World, count)
            {
                IsAlliance = alliancePlayers.GetValueOrDefault(identity),
                JobId = jobs.GetValueOrDefault(identity).Id,
                Job = jobs.GetValueOrDefault(identity).Name ?? string.Empty
            });
        }

        for (var index = 0; index < familiarPlayers.Count; index++)
        {
            var player = familiarPlayers[index];
            var identity = PlayerIdentityLinks.Resolve(config, player.Name, player.World);
            if (alliancePlayers.TryGetValue(identity, out var isAlliance) &&
                jobs.TryGetValue(identity, out var job) &&
                (player.IsAlliance != isAlliance || player.JobId != job.Id || player.Job != job.Name))
                familiarPlayers[index] = player with { IsAlliance = isAlliance, JobId = job.Id, Job = job.Name };
        }
        familiarPlayers.Sort((left, right) =>
            partyOrder.GetValueOrDefault(PlayerIdentityLinks.Resolve(config, left.Name, left.World), int.MaxValue)
                .CompareTo(partyOrder.GetValueOrDefault(
                    PlayerIdentityLinks.Resolve(config, right.Name, right.World), int.MaxValue)));

        var knownCount = familiarPlayers.Count(player => player.Duties > 0);
        if (announced || familiarPlayers.Count == 0 || !ready ||
            (knownCount == 0 && !config.IncludeNewPartyPlayers))
            return;

        announced = true;
        var partyHistory = familiarPlayers.AsReadOnly();
        if (config.AutoOpenPartyPlayers)
            openHistory(partyHistory, false);
        if (!config.NotifyPreviousPlayers)
            return;
        var link = chat.AddChatLinkHandler(++nextLinkId, (_, _) =>
        {
            if (config.StorageAvailable)
                openHistory(partyHistory, true);
        });
        links.Add(link);
        var label = knownCount == 1 ? "1 player met before" : $"{knownCount} players met before";
        var message = new SeStringBuilder()
            .AddText($"[Noumenon] Party info loaded, {label}. ")
            .Add(link).AddUiForeground(35).AddText("[View players]").AddUiForegroundOff()
            .Add(RawPayload.LinkTerminator).Build();
        chat.Print(message);
    }

    private unsafe Dictionary<ulong, int> ReadPartyListOrder()
    {
        var order = new Dictionary<ulong, int>();
        var displayedRows = ReadDisplayedPartyRows(PartyListNumberArray.Instance());
        foreach (var member in partyList)
            if (member.ContentId != 0 && displayedRows.TryGetValue(member.EntityId, out var row))
                order[(ulong)member.ContentId] = row;
        var hud = AgentHUD.Instance();
        if (hud == null)
            return order;
        var members = hud->PartyMembers;
        var count = Math.Clamp((int)hud->PartyMemberCount, 0, members.Length);
        for (var i = 0; i < count; i++)
        {
            var member = members[i];
            if (member.ContentId != 0 && member.Index < 8)
                order.TryAdd(member.ContentId, member.Index);
        }
        return order;
    }
    private static unsafe Dictionary<uint, int> ReadDisplayedPartyRows(PartyListNumberArray* party)
    {
        var rows = new Dictionary<uint, int>();
        if (party == null)
            return rows;
        var members = party->PartyMembers;
        var count = Math.Clamp(party->PartyListCount, 0, members.Length);
        var usedRows = new HashSet<int>();
        for (var index = 0; index < count; index++)
        {
            var member = members[index];
            if (member.EntityId is 0 or 0xE0000000 || member.DisplayRow is < 0 or >= 8)
                continue;
            if (!usedRows.Add(member.DisplayRow))
                return new();
            rows.TryAdd(member.EntityId, member.DisplayRow);
        }
        return rows;
    }
    private bool IsPartyReadyForAnnouncement(HashSet<(string Name, string World)> roster,
        bool complete, DateTime now)
    {
        if (!complete || roster.Count == 0)
        {
            partyReadySince = null;
            partyUnchangedSince = null;
            return false;
        }

        partyReadySince ??= now;
        if (!lastParty.SetEquals(roster))
        {
            lastParty.Clear();
            lastParty.UnionWith(roster);
            partyUnchangedSince = now;
        }
        partyUnchangedSince ??= now;
        return now - partyReadySince.Value >= TimeSpan.FromSeconds(10) &&
            now - partyUnchangedSince.Value >= TimeSpan.FromSeconds(5);
    }

    public void Dispose()
    {
        framework.Update -= Update;
        foreach (var link in links)
            chat.RemoveChatLinkHandler(link.CommandId);
        links.Clear();
    }
}
