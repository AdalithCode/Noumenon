using FFXIVClientStructs.FFXIV.Client.Enums;
using ContentsFinder = FFXIVClientStructs.FFXIV.Client.Game.UI.ContentsFinder;
using Lumina.Excel.Sheets;

namespace Noumenon.DutyTracking;

public partial class DutyTrackerService
{
    private ContentsFinderQueueState lastQueueState;
    private byte observedRoulette;
    private byte? acceptedRoulette;
    private long acceptedUntil;
    private bool queueTraceFailed;

    private string RouletteLabel(byte id)
    {
        if (id == 0) return "no roulette ID";
        return dataManager.GetExcelSheet<ContentRoulette>().TryGetRow(id, out var row)
            ? $"{row.Name.ExtractText()} (ID {id})" : $"unknown roulette (ID {id})";
    }

    private unsafe void TraceQueue()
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
            if (ObserveQueue(state, id))
            {
                if (changed) TraceQueueParty(state);
                LogQueueChange(state, id);
            }
        }
        catch (Exception ex)
        {
            ClearPartyTrace();
            queueTraceFailed = true;
            acceptedRoulette = null;
            log.Warning($"Queue trace disabled: {ex.Message}");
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

    private void LogQueueChange(ContentsFinderQueueState state, byte id)
    {
        var locked = acceptedRoulette is byte saved && Environment.TickCount64 < acceptedUntil
            ? $" | locked: {RouletteLabel(saved)}" : "";
        log.Information($"Queue trace | {state} | raw: {RouletteLabel(id)}{locked}");
    }

    private void TraceQueueEntry(string dutyName)
    {
        if (queueTraceFailed) return;
        var saved = acceptedRoulette;
        BeginPartyCheck(saved.HasValue && Environment.TickCount64 < acceptedUntil);
        acceptedRoulette = null;
        try
        {
            var source = saved.HasValue && Environment.TickCount64 < acceptedUntil
                ? RouletteLabel(saved.Value) : "unknown (no recent acceptance)";
            log.Information($"Queue trace | entered {dutyName} | source: {source}");
        }
        catch (Exception ex)
        {
            log.Warning($"Queue trace unavailable: {ex.Message}");
        }
    }
}
