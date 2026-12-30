namespace Noumenon.DutyTracking;

internal struct IdleDetector
{
    private long previous;
    private System.Numerics.Vector3 position;
    public long InactiveMs { get; private set; }
    public bool Available { get; private set; }

    public bool Sample(long now, bool? input, bool gameAfk, bool cutscene, System.Numerics.Vector3 current)
    {
        var gap = now - previous;
        var valid = input.HasValue && !cutscene;
        var moved = System.Numerics.Vector3.DistanceSquared(position, current) > .01f;
        InactiveMs = valid && Available && gap > 0 && input == false && !moved
            ? InactiveMs + (gap <= 2500 ? gap : 0) : 0;
        Available = valid;
        previous = now;
        position = current;
        return gameAfk || InactiveMs >= 600_000;
    }
}
