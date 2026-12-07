using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Party;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using FFXIVClientStructs.FFXIV.Component.GUI;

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
    private readonly IPluginLog log;
    private readonly IGameGui gameGui;
    private string partyOrderTrace = string.Empty;
    private string? partyOrderAddon;
    private DateTime nextPartyAddonSearch;
    private string partyAddonTrace = string.Empty;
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
    private bool displayedPartyOrderAvailable;
    private (string Name, string World)[]? lastDisplayedPartyOrder;
    private DateTime? displayedPartyOrderSince;
    private uint nextLinkId;

    public PreviousPlayerNotifications(Configuration config, DutyTrackerService tracker,
        IPartyList partyList, IObjectTable objectTable, ICondition condition,
        IFramework framework, IChatGui chat, Action<IReadOnlyList<PreviousPartyPlayer>, bool> openHistory, IPluginLog log, IGameGui gameGui)
    {
        this.config = config;
        this.tracker = tracker;
        this.partyList = partyList;
        this.objectTable = objectTable;
        this.condition = condition;
        this.framework = framework;
        this.chat = chat;
        this.log = log;
        this.gameGui = gameGui;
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
            partyOrderAddon = null;
            nextPartyAddonSearch = DateTime.MinValue;
            notified.Clear();
            previousDuties.Clear();
            historyKey = null;
            familiarPlayers = new();
            lastParty.Clear();
            partyReadySince = null;
            partyUnchangedSince = null;
            announced = false;
            displayedPartyOrderAvailable = false;
            lastDisplayedPartyOrder = null;
            displayedPartyOrderSince = null;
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
            hudOrder.GetValueOrDefault(PartyMemberIdentity(member), int.MaxValue)).ToList();
        var orderReady = IsDisplayedPartyOrderReady(members.Select(PartyMemberIdentity).ToArray(),
            displayedPartyOrderAvailable, DateTime.UtcNow);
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
        if (orderReady)
            familiarPlayers.Sort((left, right) =>
            partyOrder.GetValueOrDefault(PlayerIdentityLinks.Resolve(config, left.Name, left.World), int.MaxValue)
                .CompareTo(partyOrder.GetValueOrDefault(
                    PlayerIdentityLinks.Resolve(config, right.Name, right.World), int.MaxValue)));

        var knownCount = familiarPlayers.Count(player => player.Duties > 0);
        if (announced || familiarPlayers.Count == 0 || !ready || !orderReady ||
            (knownCount == 0 && !config.IncludeNewPartyPlayers))
            return;

        log.Information("Party order trace | " + partyOrderTrace);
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

    private (string Name, string World) PartyMemberIdentity(IPartyMember member) =>
        PlayerIdentityLinks.Resolve(config, member.Name.TextValue,
            member.World.IsValid ? member.World.Value.Name.ExtractText() : string.Empty);

    private unsafe Dictionary<(string Name, string World), int> ReadPartyListOrder()
    {
        var indexed = partyList.Select((member, index) => (Member: member, Key: (ulong)index + 1)).ToArray();
        var knownNames = indexed.Where(entry => !string.IsNullOrWhiteSpace(entry.Member.Name.TextValue))
            .GroupBy(entry => entry.Member.Name.TextValue)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.First().Key);
        var renderedRows = ReadRenderedPartyRows(gameGui.GetAddonByName<AddonPartyList>("_PartyList"), knownNames);
        if (renderedRows.Count == 0)
            renderedRows = FindVisiblePartyRows(knownNames);
        else
            partyAddonTrace = "_PartyList";
        var ranks = new Dictionary<ulong, int>(renderedRows);
        var displayedRows = ReadDisplayedPartyRows(PartyListNumberArray.Instance());
        displayedPartyOrderAvailable = indexed.Length > 0 &&
            (renderedRows.Count == indexed.Length || indexed.All(entry => displayedRows.ContainsKey(entry.Member.EntityId)));
        foreach (var entry in indexed)
            if (displayedRows.TryGetValue(entry.Member.EntityId, out var row))
                ranks.TryAdd(entry.Key, row);
        var hud = AgentHUD.Instance();
        var hudRows = new Dictionary<ulong, int>();
        if (hud != null)
        {
            var members = hud->PartyMembers;
            var count = Math.Clamp((int)hud->PartyMemberCount, 0, members.Length);
            for (var i = 0; i < count; i++)
            {
                var member = members[i];
                if (member.ContentId != 0 && member.Index < 8)
                    hudRows.TryAdd(member.ContentId, member.Index);
            }
        }
        var order = new Dictionary<(string Name, string World), int>();
        foreach (var entry in indexed)
        {
            if (entry.Member.ContentId != 0 && hudRows.TryGetValue((ulong)entry.Member.ContentId, out var hudRow))
                ranks.TryAdd(entry.Key, hudRow);
            if (ranks.TryGetValue(entry.Key, out var row))
                order.TryAdd(PartyMemberIdentity(entry.Member), row);
        }
        partyOrderTrace = "addon=" + partyAddonTrace + " | " + string.Join(" | ", indexed.Select(entry =>
        {
            var member = entry.Member;
            var rendered = renderedRows.TryGetValue(entry.Key, out var visualRow) ? visualRow.ToString() : "?";
            var ui = displayedRows.TryGetValue(member.EntityId, out var uiRow) ? uiRow.ToString() : "?";
            var hudRow = hudRows.TryGetValue((ulong)member.ContentId, out var slot) ? slot.ToString() : "?";
            var chosen = ranks.TryGetValue(entry.Key, out var rank) ? rank.ToString() : "?";
            return $"{member.Name.TextValue}: ID={(member.ContentId == 0 ? "missing" : "present")}, rendered={rendered}, UI={ui}, HUD={hudRow}, chosen={chosen}";
        }));
        return order;
    }
    private unsafe Dictionary<ulong, int> FindVisiblePartyRows(Dictionary<string, ulong> knownNames)
    {
        if (knownNames.Count == 0)
            return new();
        if (partyOrderAddon != null)
        {
            var cached = ReadVisibleAddonPartyRows(gameGui.GetAddonByName<AtkUnitBase>(partyOrderAddon), knownNames);
            if (cached.Count != 0)
            {
                partyAddonTrace = partyOrderAddon;
                return cached;
            }
        }
        if (DateTime.UtcNow < nextPartyAddonSearch)
            return new();
        nextPartyAddonSearch = DateTime.UtcNow.AddSeconds(5);
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null)
            return new();
        var candidates = new List<(string Name, nint Address)>();
        var loaded = manager->AllLoadedUnitsList;
        foreach (var entry in loaded.Entries[..Math.Min((int)loaded.Count, loaded.Entries.Length)])
        {
            var addon = entry.Value;
            if (addon == null || !addon->IsVisible)
                continue;
            var name = addon->NameString;
            if (name.Contains("Party", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Team", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("PvP", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("MKS", StringComparison.OrdinalIgnoreCase))
                candidates.Add((name, (nint)addon));
        }
        foreach (var candidate in candidates.OrderBy(candidate =>
                     candidate.Name.Contains("Party", StringComparison.OrdinalIgnoreCase) ||
                     candidate.Name.Contains("Team", StringComparison.OrdinalIgnoreCase) ? 0 : 1))
        {
            var rows = ReadVisibleAddonPartyRows((AtkUnitBase*)candidate.Address, knownNames);
            if (rows.Count == 0)
                continue;
            partyOrderAddon = candidate.Name;
            partyAddonTrace = candidate.Name;
            return rows;
        }
        partyAddonTrace = "not found; candidates=" + string.Join(",", candidates.Select(candidate => candidate.Name));
        return new();
    }

    private static unsafe Dictionary<ulong, int> ReadVisibleAddonPartyRows(AtkUnitBase* addon,
        Dictionary<string, ulong> knownNames)
    {
        var result = new Dictionary<ulong, int>();
        if (addon == null || !addon->IsVisible)
            return result;
        var rows = new List<(ulong ContentId, float Y)>();
        var visited = new HashSet<nint>();
        ReadPartyTextNodes(&addon->UldManager, knownNames, rows, visited, 0);
        var distinct = rows.Distinct().ToArray();
        if (distinct.Length != knownNames.Count ||
            distinct.Select(row => row.ContentId).Distinct().Count() != distinct.Length ||
            distinct.Select(row => row.Y).Distinct().Count() != distinct.Length)
            return result;
        foreach (var row in distinct.OrderBy(row => row.Y))
            result.Add(row.ContentId, result.Count);
        return result;
    }

    private static unsafe void ReadPartyTextNodes(AtkUldManager* uld, Dictionary<string, ulong> knownNames,
        List<(ulong ContentId, float Y)> rows, HashSet<nint> visited, int depth)
    {
        if (uld == null || uld->NodeList == null || depth > 8)
            return;
        for (var index = 0; index < uld->NodeListCount; index++)
        {
            var node = uld->NodeList[index];
            if (node == null || !visited.Add((nint)node) || !IsPartyRowVisible(node))
                continue;
            if (node->Type == NodeType.Text)
            {
                var text = SeString.Parse(((AtkTextNode*)node)->NodeText.AsSpan()).TextValue.Trim();
                if (string.IsNullOrEmpty(text))
                    continue;
                var matches = knownNames.Where(player => MatchesPartyDisplayName(text, player.Key)).Take(2).ToArray();
                if (matches.Length == 1 && float.IsFinite(node->ScreenY))
                    rows.Add((matches[0].Value, node->ScreenY));
            }
            else if ((ushort)node->Type >= 1000)
            {
                var component = ((AtkComponentNode*)node)->Component;
                if (component != null)
                    ReadPartyTextNodes(&component->UldManager, knownNames, rows, visited, depth + 1);
            }
        }
    }
    private static unsafe Dictionary<ulong, int> ReadRenderedPartyRows(AddonPartyList* addon,
        Dictionary<string, ulong> knownNames)
    {
        var order = new Dictionary<ulong, int>();
        if (addon == null || !addon->IsVisible)
            return order;
        var rows = new List<(ulong ContentId, float Y)>();
        foreach (var member in addon->PartyMembers)
        {
            if (member.Name == null || !IsPartyRowVisible(&member.Name->AtkResNode))
                continue;
            var text = SeString.Parse(member.Name->NodeText.AsSpan()).TextValue.Trim();
            if (string.IsNullOrEmpty(text))
                continue;
            var matches = knownNames.Where(player => MatchesPartyDisplayName(text, player.Key)).Take(2).ToArray();
            var y = member.Name->AtkResNode.ScreenY;
            if (matches.Length == 1 && float.IsFinite(y))
                rows.Add((matches[0].Value, y));
        }
        if (rows.Count != knownNames.Count || rows.Select(row => row.Y).Distinct().Count() != rows.Count ||
            rows.Select(row => row.ContentId).Distinct().Count() != rows.Count)
            return order;
        foreach (var row in rows.OrderBy(row => row.Y))
            order.Add(row.ContentId, order.Count);
        return order;
    }

    private static unsafe bool IsPartyRowVisible(AtkResNode* node)
    {
        while (node != null)
        {
            if ((node->NodeFlags & NodeFlags.Visible) == 0)
                return false;
            node = node->ParentNode;
        }
        return true;
    }
    private static bool MatchesPartyDisplayName(string displayed, string name)
    {
        if (displayed.Contains(name, StringComparison.Ordinal))
            return true;
        var parts = name.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 &&
            (displayed.Contains($"{parts[0][0]}. {parts[1]}", StringComparison.Ordinal) ||
             displayed.Contains($"{parts[0]} {parts[1][0]}.", StringComparison.Ordinal) ||
             displayed.Contains($"{parts[0][0]}. {parts[1][0]}.", StringComparison.Ordinal));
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
    private bool IsDisplayedPartyOrderReady((string Name, string World)[] order, bool available, DateTime now)
    {
        if (!available || order.Length == 0)
        {
            lastDisplayedPartyOrder = null;
            displayedPartyOrderSince = null;
            return false;
        }
        if (lastDisplayedPartyOrder == null || !lastDisplayedPartyOrder.SequenceEqual(order))
        {
            lastDisplayedPartyOrder = order;
            displayedPartyOrderSince = now;
        }
        return displayedPartyOrderSince.HasValue &&
            now - displayedPartyOrderSince.Value >= TimeSpan.FromSeconds(2);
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
