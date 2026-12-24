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

        public string? Observe(ContentsFinderQueueState state, HashSet<ulong>? snapshot)
        {
            if (state == ContentsFinderQueueState.Ready)
            {
                Waiting = true;
                Locked = false;
                Members = snapshot;
                return snapshot == null ? "party unavailable at pop" : $"captured {snapshot.Count} other player(s) at pop";
            }
            if (state == ContentsFinderQueueState.Accepted)
            {
                Locked = Waiting && Members != null;
                Waiting = false;
                return Locked ? $"locked {Members!.Count} other player(s)" : "accepted without a party snapshot";
            }
            if (state == ContentsFinderQueueState.InContent && Locked) return null;
            if (!Waiting && !Locked) return null;
            Clear();
            return "queue ended or restarted, snapshot cleared";
        }

        public bool Contains(ulong id) => Locked && id != 0 && Members?.Contains(id) == true;
    }

    private unsafe HashSet<ulong>? ReadQueueParty(out string detail)
    {
        detail = "character loading";
        if (!CanCheckDutyState()) return null;
        detail = "already bound by duty";
        if (condition[ConditionFlag.BoundByDuty]) return null;
        var state = PlayerState.Instance();
        detail = "local character ID missing";
        if (state == null || state->ContentId == 0) return null;
        var proxy = InfoProxyCrossRealm.Instance();
        if (proxy == null) { detail = "party data unavailable"; return null; }
        if (proxy->IsInCrossRealmParty)
            return ReadCrossWorldParty(ref *proxy, state->ContentId, out detail);

        var ids = new HashSet<ulong>();
        foreach (var member in partyList) ids.Add((ulong)member.ContentId);
        detail = $"party list: {ids.Count}/{partyList.Length} distinct slots";
        if (ids.Count != partyList.Length) return null;
        if (partyList.IsAlliance)
            for (var i = 0; i < AllianceSlotCount; i++)
                if (GetAllianceMember(i) is { } ally) ids.Add((ulong)ally.ContentId);

        if (ids.Contains(0)) { detail += ", missing member ID"; return null; }
        if (ids.Count > 0 && !ids.Remove(state->ContentId))
        {
            detail += ", local character missing";
            return null;
        }
        return ids;
    }

    private static HashSet<ulong>? ReadCrossWorldParty(ref InfoProxyCrossRealm proxy, ulong self, out string detail)
    {
        var groups = proxy.CrossRealmGroups;
        var local = proxy.LocalPlayerGroupIndex;
        detail = $"cross-world: local group {local}, reported groups {proxy.GroupCount}";
        if (local >= groups.Length) { detail += ", invalid local group"; return null; }

        var ids = new HashSet<ulong>();
        for (var i = 0; i < groups.Length; i++)
        {
            if (i != local && !proxy.IsInAllianceRaid) continue;
            ref var group = ref groups[i];
            var count = group.GroupMemberCount;
            if (count == 0 && i != local) continue;
            var members = group.GroupMembers;
            detail += $", group {i} has {count} slots";
            if (count == 0 || count > members.Length) return null;
            for (var j = 0; j < count; j++)
            {
                var id = members[j].ContentId;
                if (id == 0 || !ids.Add(id))
                {
                    detail += $", missing or duplicate ID in slot {j}";
                    return null;
                }
            }
            if (i == local && !ids.Contains(self)) { detail += ", local character missing"; return null; }
        }
        ids.Remove(self);
        return ids;
    }

    private void TraceQueueParty(ContentsFinderQueueState state)
    {
        if (partyTraceFailed) return;
        try
        {
            if (state == ContentsFinderQueueState.None && queueParty.Locked &&
                (queuePartyDuty != null || condition[ConditionFlag.BetweenAreas] ||
                 condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.BoundByDuty])) return;

            if (state is ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued or ContentsFinderQueueState.Ready)
                queuePartyDuty = null;
            var detail = "";
            var snapshot = state == ContentsFinderQueueState.Ready ? ReadQueueParty(out detail) : null;
            var message = queueParty.Observe(state, snapshot);
            if (message == null) return;
            var suffix = detail.Length > 0 ? $" | {detail}" : "";
            log.Information($"Queue trace | party | {message}{suffix}");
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
        if (current == null) return;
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
        if (queueParty.Members.Count == 0)
        {
            ClearPartyTrace();
            log.Information($"Queue trace | party | matched all {current!.PremadeCount} queued teammates");
        }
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
        log.Warning($"Queue trace | party check disabled: {ex.GetType().Name}");
    }
}
