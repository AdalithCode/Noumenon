namespace Noumenon.DutyTracking;

internal sealed class RosterTimer
{
    private HashSet<PartyMemberSnapshot> previous = [];
    private HashSet<PartyMemberSnapshot> present = [];
    private long lastSample;

    public bool Due(long now) => now - lastSample >= 1000;

    public void Reset()
    {
        previous.Clear();
        present.Clear();
        lastSample = 0;
    }

    public void Include(PartyMemberSnapshot member) => present.Add(member);

    public void CommitSample(long now)
    {
        var elapsed = now - lastSample;
        foreach (var member in present)
        {
            member.RosterMilliseconds ??= 0;
            // Only count intervals bounded by two nearby observations of the same member.
            if (elapsed is > 0 and <= 2500 && previous.Contains(member))
                member.RosterMilliseconds += elapsed;
        }

        (previous, present) = (present, previous);
        present.Clear();
        lastSample = now;
    }
}
