using System.Numerics;
using Noumenon.Storage;

namespace Noumenon.DutyTracking;

internal readonly record struct ActivityState(bool Away, bool Combat, bool Craft, bool Gather, bool Fish,
    bool Mounted, bool Flying, bool Queue, bool Cutscene, bool Bell, bool Dead, bool Sprint, Vector3 Position,
    uint Mount = 0, uint Minion = 0, float FoodSeconds = 0, int Travel = 0, bool Passenger = false, bool GPose = false);

internal sealed class ActivityClock(ActivityStore store, string character, uint home)
{
    public bool ReadOnly => store.ReadOnly;
    private readonly Guid session = Guid.NewGuid();
    private readonly Dictionary<uint, long> territories = [];
    private readonly Dictionary<uint, long> jobs = [];
    private ActivityPlace place;
    private ActivityTotals segment;
    private ActivityState last;
    private uint knownMount, knownMinion;
    private int minionAbsent;
    private bool started;
    private int pendingTravel;
    private long travelAt;
    private uint previousJob;

    private void ObserveTravel(long now, ActivityPlace next, ActivityState state)
    {
        if (pendingTravel != 0 && (now - travelAt > 5000 || now - previous > 2500))
            pendingTravel = 0;
        if (pendingTravel != 0 && (next.Territory != place.Territory || next.World != place.World))
        {
            if (pendingTravel == 5) { segment.Teleports++; Total.Teleports++; }
            else { segment.Returns++; Total.Returns++; }
            pendingTravel = 0;
        }
        if (state.Travel != 0)
        {
            pendingTravel = state.Travel;
            travelAt = now;
        }
    }

    private static void TrackUsage(ref Dictionary<uint, CompanionUsage>? usage, uint id,
        long utc, long ms = 0, bool flying = false, double distance = 0, bool summon = false)
    {
        if (id == 0) return;
        usage ??= [];
        var entry = usage.GetValueOrDefault(id);
        entry.Milliseconds += ms;
        entry.LastSeenUtc = utc;
        if (flying) entry.FlyingMs += ms;
        entry.Distance += distance;
        if (summon) entry.Summons++;
        usage[id] = entry;
    }

    private void ObserveCompanions(ActivityState state, long utc, bool boundary)
    {
        // Loading, reloads and a briefly missing minion aren't new summons.
        if (boundary) minionAbsent = 0;
        if (state.Mount != 0)
        {
            var summoned = started && !boundary && state.Mount != knownMount;
            TrackUsage(ref segment.MountUsage, state.Mount, utc, summon: summoned);
            TrackUsage(ref Total.MountUsage, state.Mount, utc, summon: summoned);
            knownMount = state.Mount;
        }
        else if (!state.Mounted && !boundary) knownMount = 0;

        if (state.Minion != 0)
        {
            var summoned = started && !boundary && state.Minion != knownMinion;
            TrackUsage(ref segment.MinionUsage, state.Minion, utc, summon: summoned);
            TrackUsage(ref Total.MinionUsage, state.Minion, utc, summon: summoned);
            knownMinion = state.Minion;
            minionAbsent = 0;
        }
        else if (!state.Mounted && !boundary && ++minionAbsent >= 3) knownMinion = 0;
        started = true;
    }
    private int number;
    private long start, end, previous, checkpoint, midnight;
    private bool open;
    public ActivityTotals Total;
    public ActivityPlace CurrentPlace => place;
    public int Commendations { get; private set; }
    public uint TopTerritory { get; private set; }
    public uint TopJob { get; private set; }
    private CommendationSample? priorReward;

    private static uint Track(Dictionary<uint, long> times, uint id, long ms, uint best)
    {
        times[id] = times.GetValueOrDefault(id) + ms;
        return times[id] > times.GetValueOrDefault(best) ? id : best;
    }

    private Task<CompanionHistory>? history;
    public Task<CompanionHistory> CompanionTotals() => history ??= store.ReadCompanions(character, home, session);
    public void RetryHistory() => history = null;

    public void Jump()
    {
        if (!open || place.Territory == 0) return;
        segment.Jumps++;
        Total.Jumps++;
    }

    private void BeginSegment(long now, long utc, ActivityPlace next)
    {
        number++;
        open = true;
        place = next;
        segment = new ActivityTotals
        {
            Ward = next.Ward, Division = next.Division,
            DutyId = next.DutyId, QueuedRoulette = next.QueuedRoulette
        };
        checkpoint = now;
        start = end = utc;
        midnight = new DateTime(utc, DateTimeKind.Utc).ToLocalTime().Date.AddDays(1).ToUniversalTime().Ticks;
    }

    public void Sample(long now, long utc, ActivityPlace next, ActivityState state, CommendationSample? reward = null)
    {
        ObserveTravel(now, next, state);
        var elapsed = now - previous;
        var boundary = !open || elapsed > 2500 || next.Territory != place.Territory || next.World != place.World;
        if (open && elapsed is > 0 and <= 2500)
        {
            var continuous = !boundary && next.Job == place.Job && next.InDuty == place.InDuty;
            var remaining = elapsed;
            if (place.Territory != 0 && utc >= midnight)
            {
                // Split time at local midnight without starting another visit or session.
                var before = Math.Clamp(midnight / TimeSpan.TicksPerMillisecond -
                    start / TimeSpan.TicksPerMillisecond - segment.Play, 0, elapsed);
                end = midnight;
                if (before > 0) Add(ref segment, before, false, last);
                Finish("midnight");
                BeginSegment(now, midnight, place);
                remaining -= before;
            }
            end = utc;
            Add(ref segment, remaining, continuous, state, elapsed);
            Add(ref Total, elapsed, continuous, state);
            if (place.Territory != 0)
            {
                TopTerritory = Track(territories, place.Territory, elapsed, TopTerritory);
                TopJob = Track(jobs, place.Job, elapsed, TopJob);
            }
        }
        if (open && (next != place || elapsed > 2500)) Finish(elapsed > 2500 ? "gap" : "change");
        if (!open) BeginSegment(now, utc, next);
        if (next.Territory != 0)
        {
            if (previousJob != 0 && previousJob != next.Job) { segment.JobChanges++; Total.JobChanges++; }
            previousJob = next.Job;
            ObserveCompanions(state, utc, boundary);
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

    private void Add(ref ActivityTotals totals, long ms, bool continuous, ActivityState current, long? sampleDuration = null)
    {
        if (place.Territory == 0) { totals.Loading += ms; return; }
        totals.Play += ms;
        if (place.Indoors) totals.HousingInterior += ms;
        if (place.InDuty) totals.InDuty += ms;
        if (place.World != home) totals.Visiting += ms;
        if (continuous && current.FoodSeconds > last.FoodSeconds + 5) totals.Meals++;
        if (last.Away) totals.Away += ms;
        if (last.Combat) totals.Combat += ms;
        if (last.Craft) totals.Craft += ms;
        if (last.Gather) totals.Gather += ms;
        if (last.Fish) totals.Fish += ms;
        if (last.Mounted) totals.Mounted += ms;
        if (last.Flying) totals.Flying += ms;
        if (last.GPose) totals.GPose += ms;
        else if (last.Cutscene) totals.Cutscene += ms;
        if (last.Bell) totals.Bell += ms;
        if (last.Queue)
        {
            totals.Queue += ms;
            if (last.Combat) totals.QueueCombat += ms;
            if (last.Craft) totals.QueueCraft += ms;
            if (last.Gather) totals.QueueGather += ms;
            if (last.Fish) totals.QueueFish += ms;
        }
        var distance = continuous && !last.Passenger && !current.Passenger && last.Mounted == current.Mounted
            ? Vector3.Distance(last.Position, current.Position) : 0;
        if (!(distance > 0 && distance <= (sampleDuration ?? ms) * 0.035)) distance = 0;
        TrackUsage(ref totals.MinionUsage, last.Minion, end, ms);
        if (last.Mounted)
            TrackUsage(ref totals.MountUsage, last.Mount, end, ms, last.Flying, distance);
        if (!continuous) return;
        if (!place.InDuty && !last.Dead && current.Dead) totals.Deaths++;
        if (!last.Mounted && current.Mounted) totals.Mounts++;
        if (!last.Sprint && current.Sprint) totals.Sprints++;
        if (last.Flying) totals.FlightDistance += distance;
        if (last.Mounted) totals.MountedDistance += distance;
        else totals.OnFootDistance += distance;
    }

    private Stay Snapshot(string? reason) =>
        new(session, number, character, home, place, start, end, segment.Snapshot(), reason);

    public string CharacterName => character;
    public uint HomeWorld => home;
    public Task<ActivityDay> ReadDay(DateOnly date) => store.ReadDay(Snapshot(null), date);
    public Task<PersonalHistory> ReadHistory() => store.ReadHistory(Snapshot(null));

    private void Write(string? reason, CommendationSample? reward) =>
        store.Save(Snapshot(reason), reward);

    public void Finish(string reason)
    {
        if (!open) return;
        open = false;
        Write(reason, null);
    }
}
