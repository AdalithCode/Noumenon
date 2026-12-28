using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using ContentsFinder = FFXIVClientStructs.FFXIV.Client.Game.UI.ContentsFinder;

namespace Noumenon.DutyTracking;

public partial class DutyTrackerService
{
    private ContentsFinderQueueState lastQueueState;
    internal bool WaitingInQueue => !queueTraceFailed && lastQueueState == ContentsFinderQueueState.Queued;
    internal byte? QueuedRoulette => WaitingInQueue && observedRoulette > 0 ? observedRoulette : null;
    private byte observedRoulette;
    private byte? acceptedRoulette;
    private long acceptedUntil;
    private bool queueTraceFailed;
    private QueueDetails queueDetails;
    private bool joinStatusFromPop;

    private readonly record struct QueueDetails(bool Regular, uint? Job, int? WaitSeconds)
    {
        public long? StartUnix { get; init; }
        public bool? InProgress { get; init; }
        public long? PartyStart { get; init; }
        public DutyOptions? Options { get; init; }
        public byte? LootRule { get; init; }

        public QueueDetails WithSettings(in FFXIVClientStructs.FFXIV.Client.Game.UI.ContentsFinderQueueInfo info)
        {
            var options = DutyOptions.None;
            if (info.PoppedContentIsUnrestrictedParty) options |= DutyOptions.Unrestricted;
            if (info.PoppedContentIsLevelSync) options |= DutyOptions.LevelSync;
            if (info.PoppedContentIsMinimalIL) options |= DutyOptions.MinimumItemLevel;
            if (info.PoppedContentIsSilenceEcho) options |= DutyOptions.SilenceEcho;
            if (info.PoppedContentIsLimitedLeveling) options |= DutyOptions.LimitedLeveling;
            return this with { Options = options, LootRule = (byte)info.PoppedContentLootRule };
        }

        public QueueDetails WithPop(bool inProgress, ulong started, long now) => this with
        {
            InProgress = inProgress,
            PartyStart = inProgress && started > 0 && started <= (ulong)now && now - (long)started < 86400
                ? (long)started : null
        };

        public static QueueDetails Capture(QueueDetails previous, bool regular, uint job,
            int entered, int ready, long now)
        {
            // A stale pop timestamp can survive a requeue. Only trust a recent, ordered pair.
            int? wait = entered > 0 && ready >= entered && Math.Abs(now - ready) <= 120
                ? ready - entered : null;
            return new QueueDetails(regular || previous.Regular, job > 0 ? job : previous.Job, wait)
            {
                StartUnix = wait.HasValue ? entered : null
            };
        }

        public void Apply(DutyRecord run, byte roulette)
        {
            run.QueueRouletteId = roulette > 0 || Regular ? roulette : null;
            run.QueuedJobId = Job;
            run.QueueStartUnix = StartUnix;
            run.QueueWaitSeconds = WaitSeconds;
            if (InProgress is bool joined) run.JoinedInProgress = joined;
            run.InProgressStartUnix = PartyStart;
            run.QueueOptions = Options;
            run.QueueLootRule = LootRule;
        }
    }

    private unsafe void UpdateQueue()
    {
        if (queueTraceFailed) return;
        if (!clientState.IsLoggedIn)
        {
            ClearPartyTrace();
            queueDetails = default;
            npcRegistration = null;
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
            if (!ObserveQueue(state, id) || !changed) return;
            UpdateQueueParty(state);
            if (state == ContentsFinderQueueState.None && !EnteringQueuedDuty())
            {
                acceptedRoulette = null;
                queueDetails = default;
            }
            if (state is ContentsFinderQueueState.Queued or ContentsFinderQueueState.Ready)
            {
                var regular = false;
                foreach (var entry in info.QueuedEntries)
                    if (entry.ContentType == ContentsType.Regular && entry.Id != 0) regular = true;
                var popped = state == ContentsFinderQueueState.Ready;
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                queueDetails = QueueDetails.Capture(queueDetails, regular,
                    info.QueuedClassJobId, info.EnteredQueueTimestamp, popped ? info.QueueReadyTimestamp : 0,
                    now);
                if (popped)
                    queueDetails = queueDetails.WithPop(info.PoppedContentIsInProgress,
                        info.PoppedContentInProgressStartTimestamp, now).WithSettings(in info);
            }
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

        if (state != previous && state is ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued)
            queueDetails = default;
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
                if (!acceptedRoulette.HasValue) queueDetails = default;
                break;
        }

        return true;
    }

    private void ApplyAcceptedQueue()
    {
        joinStatusFromPop = false;
        if (queueTraceFailed) return;
        var accepted = current?.HasNpcHelpers != true && acceptedRoulette.HasValue && Environment.TickCount64 < acceptedUntil;
        if (accepted && current != null)
        {
            queueDetails.Apply(current, acceptedRoulette.GetValueOrDefault());
            joinStatusFromPop = queueDetails.InProgress.HasValue;
        }
        BeginPartyCheck(accepted);
        queueDetails = default;
        acceptedRoulette = null;
    }
}
