namespace Noumenon.DutyTracking;

internal struct IdleDetector
{
    private long previous;
    private float lastInputTimer;
    public long InactiveMs { get; private set; }
    public bool Available { get; private set; }

    public bool Sample(long now, float timer, bool gameAfk, bool cutscene)
    {
        // Measure elapsed time ourselves. Only use the game timer to detect resets.
        var gap = now - previous;
        var valid = float.IsFinite(timer) && timer >= 0 && !cutscene;
        InactiveMs = valid && Available && gap is > 0 and <= 2500 && timer > lastInputTimer
            ? InactiveMs + gap : 0;
        Available = valid;
        previous = now;
        lastInputTimer = timer;
        return gameAfk || InactiveMs >= 300_000;
    }
}
