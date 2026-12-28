namespace Noumenon.DutyTracking;

internal readonly record struct CommendationSample(long DutyUtc, int Received);

// A reward can arrive after completion, when ActiveDuty has already been cleared.
internal sealed class CommendationObserver
{
    private DutyRecord? observed;
    private int baseline;
    private int previous;
    private long? finishedAt;

    public void Reset() => observed = null;

    public CommendationSample? Sample(DutyRecord? active, int total, long now)
    {
        if (active != null && active != observed)
        {
            observed = active.HasNpcHelpers == true ? null : active;
            previous = baseline = total;
            finishedAt = null;
            return null;
        }

        if (observed == null) return null;
        if (active == null) finishedAt ??= now;
        if (observed.HasNpcHelpers == true || total < previous ||
            (active == null && !observed.Completed) || now - finishedAt > 120_000)
        {
            Reset();
            return null;
        }

        if (total == previous) return null;
        previous = total;
        return new(observed.Timestamp.ToUniversalTime().Ticks, total - baseline);
    }
}
