using FFXIVClientStructs.FFXIV.Client.Enums;
using ContentsFinder = FFXIVClientStructs.FFXIV.Client.Game.UI.ContentsFinder;

namespace Noumenon.DutyTracking;

public partial class DutyTrackerService
{
    private ContentsFinderQueueState lastQueueState;
    private byte observedRoulette;
    private byte? acceptedRoulette;
    private long acceptedUntil;
    private bool queueTraceFailed;

    private unsafe void UpdateQueue()
    {
        if (queueTraceFailed) return;
        if (!clientState.IsLoggedIn)
        {
            ClearPartyTrace();
            lastQueueState = ContentsFinderQueueState.None;
            observedRoulette = 0;
            acceptedRoulette = null;
            return;
        }

        try
        {
            if (queueParty.Locked && queuePartyDuty == null && Environment.TickCount64 >= acceptedUntil) ClearPartyTrace();
            var finder = ContentsFinder.Instance();
            if (finder == null) return;
            ref var info = ref finder->QueueInfo;
            var state = info.QueueState;
            var id = info.QueuedContentRouletteId;
            var changed = state != lastQueueState;
            if (ObserveQueue(state, id) && changed) UpdateQueueParty(state);
        }
        catch (Exception ex)
        {
            ClearPartyTrace();
            queueTraceFailed = true;
            acceptedRoulette = null;
            log.Warning($"Queue tracking disabled: {ex.Message}");
        }
    }

    private bool ObserveQueue(ContentsFinderQueueState state, byte id)
    {
        var previous = lastQueueState;
        if (state == ContentsFinderQueueState.Pending) id = 0;
        if (state == previous && (state is ContentsFinderQueueState.None or ContentsFinderQueueState.InContent
            or ContentsFinderQueueState.Accepted || id == 0 || id == observedRoulette)) return false;

        lastQueueState = state;
        switch (state)
        {
            case ContentsFinderQueueState.Pending:
            case ContentsFinderQueueState.Queued:
            case ContentsFinderQueueState.Ready:
                if (previous is ContentsFinderQueueState.None or ContentsFinderQueueState.InContent
                    or ContentsFinderQueueState.Accepted || state == ContentsFinderQueueState.Pending)
                    observedRoulette = 0;
                acceptedRoulette = null;
                if (id != 0 || previous == ContentsFinderQueueState.Ready && state == ContentsFinderQueueState.Queued)
                    observedRoulette = id;
                break;
            case ContentsFinderQueueState.Accepted:
                acceptedRoulette = id != 0 ? id : observedRoulette;
                acceptedUntil = Environment.TickCount64 + 120_000;
                break;
            default:
                observedRoulette = 0;
                if (previous == ContentsFinderQueueState.InContent) acceptedRoulette = null;
                break;
        }

        return true;
    }

    private void ApplyAcceptedQueue()
    {
        if (queueTraceFailed) return;
        BeginPartyCheck(acceptedRoulette.HasValue && Environment.TickCount64 < acceptedUntil);
        acceptedRoulette = null;
    }
}
