using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace Noumenon.DutyTracking;

public partial class DutyTrackerService
{
    private readonly QueuePartyTrace queueParty = new();
    private DutyRecord? queuePartyDuty;
    private bool partyTraceFailed;

    private sealed class QueuePartyTrace
    {
        public HashSet<ulong>? Members { get; private set; }
        public bool Locked { get; private set; }
        public bool Waiting { get; private set; }

        public void Clear()
        {
            Members = null;
            Locked = Waiting = false;
        }

        public void Observe(ContentsFinderQueueState state, HashSet<ulong>? snapshot)
        {
            if (state == ContentsFinderQueueState.Ready)
            {
                Waiting = true;
                Locked = false;
                Members = snapshot;
                return;
            }
            if (state == ContentsFinderQueueState.Accepted)
            {
                Locked = Waiting && Members != null;
                Waiting = false;
                return;
            }
            if (state == ContentsFinderQueueState.InContent && Locked) return;
            if (!Waiting && !Locked) return;
            Clear();
        }

        public bool Contains(ulong id) => Locked && id != 0 && Members?.Contains(id) == true;
    }

    private unsafe HashSet<ulong>? ReadQueueParty()
    {
        if (!CanCheckDutyState()) return null;
        if (condition[ConditionFlag.BoundByDuty]) return null;
        var state = PlayerState.Instance();
        if (state == null || state->ContentId == 0) return null;
        var proxy = InfoProxyCrossRealm.Instance();
        if (proxy == null) return null;
        if (proxy->IsInCrossRealmParty)
            return ReadCrossWorldParty(ref *proxy, state->ContentId);

        var ids = new HashSet<ulong>();
        foreach (var member in partyList) ids.Add((ulong)member.ContentId);

        if (ids.Count != partyList.Length) return null;
        if (ids.Count == 0 && (partyList.PartyId != 0 || partyList.IsAlliance)) return null;
        if (partyList.IsAlliance)
            for (var i = 0; i < AllianceSlotCount; i++)
                if (GetAllianceMember(i) is { } ally) ids.Add((ulong)ally.ContentId);

        return WithoutSelf(ids, state->ContentId);
    }

    private static HashSet<ulong>? WithoutSelf(HashSet<ulong> ids, ulong self)
    {
        if (ids.Contains(0) || (ids.Count > 0 && !ids.Remove(self))) return null;
        return ids;
    }

    private static HashSet<ulong>? ReadCrossWorldParty(ref InfoProxyCrossRealm proxy, ulong self)
    {
        var groups = proxy.CrossRealmGroups;
        var local = proxy.LocalPlayerGroupIndex;
        if (local >= groups.Length) return null;

        var ids = new HashSet<ulong>();
        for (var i = 0; i < groups.Length; i++)
        {
            if (i != local && !proxy.IsInAllianceRaid) continue;
            ref var group = ref groups[i];
            var count = group.GroupMemberCount;
            if (count == 0 && i != local) continue;
            var members = group.GroupMembers;
            if (count == 0 || count > members.Length) return null;
            for (var j = 0; j < count; j++)
            {
                var id = members[j].ContentId;
                if (id == 0 || !ids.Add(id)) return null;
            }
            if (i == local && !ids.Contains(self)) return null;
        }
        return WithoutSelf(ids, self);
    }

    private bool EnteringQueuedDuty() =>
        queuePartyDuty != null || condition[ConditionFlag.BetweenAreas] ||
        condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.BoundByDuty];

    private void UpdateQueueParty(ContentsFinderQueueState state)
    {
        if (partyTraceFailed) return;
        try
        {
            if (state == ContentsFinderQueueState.None && queueParty.Locked && EnteringQueuedDuty()) return;

            if (state is ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued or ContentsFinderQueueState.Ready)
                queuePartyDuty = null;
            var snapshot = state == ContentsFinderQueueState.Ready ? ReadQueueParty() : null;
            queueParty.Observe(state, snapshot);
        }
        catch (Exception ex) { DisablePartyTrace(ex); }
    }

    private void BeginPartyCheck(bool accepted)
    {
        queuePartyDuty = null;
        if (!accepted || !queueParty.Locked || queueParty.Members == null)
        {
            queueParty.Clear();
            return;
        }
        if (current == null) { queueParty.Clear(); return; }
        current.PremadeCount = queueParty.Members.Count;
        if (current.PremadeCount == 0)
        {
            queueParty.Clear();
            return;
        }
        queuePartyDuty = current;
    }

    private bool IsQueuedTeammate(ulong id) =>
        queuePartyDuty != null && queuePartyDuty == current && queueParty.Contains(id);

    private void MarkQueuedTeammate(ulong id, string name, string world)
    {
        if (!IsQueuedTeammate(id) || FindPlayerSnapshot(name, world) is not { } player) return;
        player.QueuedTogether = true;
        queueParty.Members!.Remove(id);
        if (queueParty.Members.Count == 0) ClearPartyTrace();
    }

    private void ClearPartyTrace()
    {
        queueParty.Clear();
        queuePartyDuty = null;
    }

    private void DisablePartyTrace(Exception ex)
    {
        ClearPartyTrace();
        partyTraceFailed = true;
        log.Warning($"Queue party check disabled: {ex.GetType().Name}");
    }
}
