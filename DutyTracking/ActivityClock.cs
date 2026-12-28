using System.Numerics;
using Noumenon.Storage;

namespace Noumenon.DutyTracking;

internal readonly record struct ActivityState(bool Away, bool Combat, bool Craft, bool Gather, bool Fish,
    bool Mounted, bool Flying, bool Queue, bool Cutscene, bool Bell, bool Dead, bool Sprint, Vector3 Position);

internal sealed class ActivityClock(ActivityStore store, string character, uint home)
{
    private readonly Guid session = Guid.NewGuid();
    private readonly Dictionary<uint, long> territories = [];
    private readonly Dictionary<uint, long> jobs = [];
    private ActivityPlace place;
    private ActivityTotals segment;
    private ActivityState last;
    private int number;
    private long start, end, previous, checkpoint;
    private bool open;
    public ActivityTotals Total;
    public int Commendations { get; private set; }
    public uint TopTerritory { get; private set; }
    public uint TopJob { get; private set; }
    private CommendationSample? priorReward;

    private static uint Track(Dictionary<uint, long> times, uint id, long ms, uint best)
    {
        times[id] = times.GetValueOrDefault(id) + ms;
        return times[id] > times.GetValueOrDefault(best) ? id : best;
    }

    public void Jump()
    {
        if (!open || place.Territory == 0) return;
        segment.Jumps++;
        Total.Jumps++;
    }

    public void Sample(long now, long utc, ActivityPlace next, ActivityState state, CommendationSample? reward = null)
    {
        var elapsed = now - previous;
        if (open && elapsed is > 0 and <= 2500)
        {
            end = utc;
            var continuous = next == place;
            Add(ref segment, elapsed, continuous, state);
            Add(ref Total, elapsed, continuous, state);
            if (place.Territory != 0)
            {
                TopTerritory = Track(territories, place.Territory, elapsed, TopTerritory);
                TopJob = Track(jobs, place.Job, elapsed, TopJob);
            }
        }
        if (open && (next != place || elapsed > 2500)) Finish(elapsed > 2500 ? "gap" : "change");
        if (!open)
        {
            number++;
            open = true;
            place = next;
            segment = default;
            checkpoint = now;
            start = end = utc;
        }
        last = state;
        previous = now;
        if (reward is { } observed)
        {
            Commendations += observed.Received - (priorReward?.DutyUtc == observed.DutyUtc ? priorReward.Value.Received : 0);
            priorReward = observed;
        }
        if (reward != null || now - checkpoint >= 60_000)
        {
            Write(null, reward);
            checkpoint = now;
        }
    }

    private void Add(ref ActivityTotals totals, long ms, bool continuous, ActivityState current)
    {
        if (place.Territory == 0) { totals.Loading += ms; return; }
        totals.Play += ms;
        if (last.Away) totals.Away += ms;
        if (last.Combat) totals.Combat += ms;
        if (last.Craft) totals.Craft += ms;
        if (last.Gather) totals.Gather += ms;
        if (last.Fish) totals.Fish += ms;
        if (last.Mounted) totals.Mounted += ms;
        if (last.Flying) totals.Flying += ms;
        if (last.Cutscene) totals.Cutscene += ms;
        if (last.Bell) totals.Bell += ms;
        if (last.Queue)
        {
            totals.Queue += ms;
            if (last.Combat) totals.QueueCombat += ms;
            if (last.Craft) totals.QueueCraft += ms;
            if (last.Gather) totals.QueueGather += ms;
            if (last.Fish) totals.QueueFish += ms;
        }
        if (!continuous) return;
        if (!place.InDuty && !last.Dead && current.Dead) totals.Deaths++;
        if (!last.Mounted && current.Mounted) totals.Mounts++;
        if (!last.Sprint && current.Sprint) totals.Sprints++;
        var distance = Vector3.Distance(last.Position, current.Position);
        if (last.Mounted != current.Mounted || !(distance > 0 && distance <= ms * 0.035)) return;
        if (last.Mounted) totals.MountedDistance += distance;
        else totals.OnFootDistance += distance;
    }

    private void Write(string? reason, CommendationSample? reward) =>
        store.Save(new(session, number, character, home, place, start, end, segment, reason), reward);

    public void Finish(string reason)
    {
        if (!open) return;
        open = false;
        Write(reason, null);
    }
}
