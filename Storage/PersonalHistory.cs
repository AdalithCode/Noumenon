using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Noumenon.Storage;

internal readonly record struct ResidentialWard(uint World, uint Territory, int Number, int Division);
internal sealed class PersonalHistory
{
    public readonly Dictionary<uint, long> Zones = [], Worlds = [], Jobs = [];
    public readonly Dictionary<uint, int> Visits = [];
    public readonly Dictionary<uint, long> LongestStay = [];
    public readonly Dictionary<uint, int> WorldVisits = [];
    public readonly Dictionary<uint, long> LongestWorldStay = [];
    public readonly Dictionary<ResidentialWard, long> Wards = [];
    public readonly Dictionary<DateOnly, long> Days = [];
    public readonly Dictionary<DayOfWeek, long> Weekdays = [];
    public readonly Dictionary<int, long> Hours = [];
    public readonly Dictionary<Guid, long> Sessions = [];
    public readonly Dictionary<Guid, long> SessionStarts = [];
    public long Commendations;
    public ActivityTotals Total;
    private (Guid Session, uint Territory, uint World) previous;
    private long visitTime, worldVisitTime;

    private static void Add<T>(Dictionary<T, long> counts, T key, long ms) where T : notnull =>
        counts[key] = counts.GetValueOrDefault(key) + ms;

    internal void Include(Guid session, uint zone, uint world, uint job, uint home, bool duty,
        long start, ActivityTotals t)
    {
        Total.Loading += t.Loading;
        Total.Teleports += t.Teleports;
        Total.Returns += t.Returns;
        Total.JobChanges += t.JobChanges;
        Total.Meals += t.Meals;
        Total.Deaths += t.Deaths;
        Total.Jumps += t.Jumps;
        Total.Sprints += t.Sprints;
        Total.Mounts += t.Mounts;
        Total.FlightDistance += t.FlightDistance;
        Total.OnFootDistance += t.OnFootDistance;
        Total.MountedDistance += t.MountedDistance;
        var ms = t.Play;
        if (zone == 0 || ms <= 0) return;
        Total.Play += ms;
        Total.Away += t.Away;
        Total.Craft += t.Craft;
        Total.Gather += t.Gather;
        Total.Fish += t.Fish;
        Total.Combat += t.Combat;
        Total.Mounted += t.Mounted;
        Total.Flying += t.Flying;
        Total.Queue += t.Queue;
        Total.QueueCraft += t.QueueCraft;
        Total.QueueCombat += t.QueueCombat;
        Total.QueueGather += t.QueueGather;
        Total.QueueFish += t.QueueFish;
        Total.Cutscene += t.Cutscene;
        Total.GPose += t.GPose;
        Total.Bell += t.Bell;
        Total.HousingInterior += t.HousingInterior;
        if (world != home) Total.Visiting += ms;
        if (duty) Total.InDuty += ms;
        SessionStarts.TryAdd(session, start);
        Add(Sessions, session, ms);
        Add(Zones, zone, ms);
        Add(Worlds, world, ms);
        Add(Jobs, job, ms);
        if (t.Ward > 0) Add(Wards, new(world, zone, t.Ward, t.Division), ms);
        if (previous.Session != session || previous.World != world)
        {
            WorldVisits[world] = WorldVisits.GetValueOrDefault(world) + 1;
            worldVisitTime = 0;
        }
        worldVisitTime += ms;
        LongestWorldStay[world] = Math.Max(LongestWorldStay.GetValueOrDefault(world), worldVisitTime);
        if (previous != (session, zone, world))
        {
            Visits[zone] = Visits.GetValueOrDefault(zone) + 1;
            previous = (session, zone, world);
            visitTime = 0;
        }
        visitTime += ms;
        LongestStay[zone] = Math.Max(LongestStay.GetValueOrDefault(zone), visitTime);

        var utc = new DateTime(start, DateTimeKind.Utc);
        while (ms > 0)
        {
            var time = utc.ToLocalTime();
            var part = Math.Min(ms, 3600000 - time.TimeOfDay.Ticks / TimeSpan.TicksPerMillisecond % 3600000);
            Add(Days, DateOnly.FromDateTime(time), part);
            Add(Weekdays, time.DayOfWeek, part);
            Add(Hours, time.Hour, part);
            utc = utc.AddMilliseconds(part);
            ms -= part;
        }
    }
}

internal sealed class RecapPeriod
{
    public long Start = long.MaxValue, End;
    public long Play, Away, Combat, Queue, InDuty, GPose;
    public int Jumps, Sprints, Teleports, Commendations, Clears;
    public bool Estimated;
    public readonly Dictionary<uint, long> Zones = [];

    public void Add(uint zone, bool duty, ActivityTotals totals, long from, long to, long offset)
    {
        Start = Math.Min(Start, from);
        End = Math.Max(End, to);
        var played = (to - from) / TimeSpan.TicksPerMillisecond;
        var duration = totals.Play;
        // Round cumulative counts so the two sides of midnight still sum to the saved total.
        long Portion(long value) => duration == 0 || played == duration ? value :
            (long)Math.Round((double)value * (offset + played) / duration) -
            (long)Math.Round((double)value * offset / duration);
        Estimated |= played != duration;
        Play += played;
        Away += Portion(totals.Away);
        Combat += Portion(totals.Combat);
        Queue += Portion(totals.Queue);
        GPose += Portion(totals.GPose);
        if (duty) InDuty += played;
        Jumps += (int)Portion(totals.Jumps);
        Sprints += (int)Portion(totals.Sprints);
        Teleports += (int)Portion(totals.Teleports);
        if (played > 0) Zones[zone] = Zones.GetValueOrDefault(zone) + played;
    }
}

internal sealed class ActivityDay(DateOnly date)
{
    public readonly long Start = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local).ToUniversalTime().Ticks;
    public readonly long End = date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Local).ToUniversalTime().Ticks;
    public readonly RecapPeriod Total = new();
    public readonly Dictionary<Guid, RecapPeriod> Sessions = [];

    public void Include(Guid id, uint zone, bool duty, long start, ActivityTotals totals)
    {
        if (zone == 0 || start >= End) return;
        start -= start % TimeSpan.TicksPerMillisecond;
        var from = Math.Max(Start, start);
        var to = Math.Min(End, start + totals.Play * TimeSpan.TicksPerMillisecond);
        if (to < from || (to == from && start < Start)) return;
        var offset = (from - start) / TimeSpan.TicksPerMillisecond;
        if (!Sessions.TryGetValue(id, out var session)) Sessions[id] = session = new();
        session.Add(zone, duty, totals, from, to, offset);
        Total.Add(zone, duty, totals, from, to, offset);
    }

    public void AddDuty(long stamp, int clears, int commendations)
    {
        if (stamp < Start || stamp >= End) return;
        Total.Clears += clears;
        Total.Commendations += commendations;
        foreach (var session in Sessions.Values)
        {
            if (stamp < session.Start || stamp > session.End) continue;
            session.Clears += clears;
            session.Commendations += commendations;
            break;
        }
    }
}

internal sealed partial class ActivityStore
{
    public async Task<ActivityDay> ReadDay(Stay active, DateOnly date)
    {
        await FlushForRead().ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var day = new ActivityDay(date);
            ReadSnapshot(active, null, day);
            return day;
        }).ConfigureAwait(false);
    }

    public async Task<PersonalHistory> ReadHistory(Stay active)
    {
        await FlushForRead().ConfigureAwait(false);
        var result = new PersonalHistory();
        await Task.Run(() => ReadSnapshot(active, result, null)).ConfigureAwait(false);
        return result;
    }

    private async Task FlushForRead()
    {
        // Finish queued segments before reading. The active segment comes from the snapshot below.
        if (!worker.IsCompleted)
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!pending.Writer.TryWrite(new(default, null, ready)))
                throw new InvalidOperationException("Activity writer unavailable.", failure);
            await ready.Task.ConfigureAwait(false);
        }
        if (failure != null) throw new InvalidOperationException("Activity writer failed.", failure);
    }

    private void ReadSnapshot(Stay active, PersonalHistory? result, ActivityDay? day)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2
        }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT session, territory, world, job, in_duty, start_utc, counters FROM stays
            WHERE character=$name AND home=$home AND (session<>$session OR segment<$segment)
            """ + (day == null ? " ORDER BY session=$session, session, segment" : " AND start_utc<$end AND end_utc>=$start");
        if (day != null)
        {
            command.Parameters.AddWithValue("$start", day.Start);
            command.Parameters.AddWithValue("$end", day.End);
        }
        command.Parameters.AddWithValue("$name", active.Character);
        command.Parameters.AddWithValue("$home", active.Home);
        command.Parameters.AddWithValue("$session", active.Session);
        command.Parameters.AddWithValue("$segment", active.Segment);
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var session = reader.GetGuid(0);
                var zone = (uint)reader.GetInt64(1);
                var duty = reader.GetBoolean(4);
                var start = reader.GetInt64(5);
                var totals = JsonSerializer.Deserialize<ActivityTotals>(reader.GetString(6), Options);
                day?.Include(session, zone, duty, start, totals);
                result?.Include(session, zone, (uint)reader.GetInt64(2), (uint)reader.GetInt64(3),
                    active.Home, duty, start, totals);
            }
        }
        if (day != null)
        {
            if (!ReadOnly) day.Include(active.Session, active.Place.Territory, active.Place.InDuty, active.StartUtc, active.Totals);
            command.CommandText = "SELECT duty_utc, received FROM commendations WHERE character=$name AND home=$home AND duty_utc>=$start AND duty_utc<$end";
            using var rewards = command.ExecuteReader();
            while (rewards.Read()) day.AddDuty(rewards.GetInt64(0), 0, rewards.GetInt32(1));
        }
        if (result == null) return;
        command.CommandText = "SELECT COALESCE(SUM(received),0) FROM commendations WHERE character=$name AND home=$home";
        result.Commendations = Convert.ToInt64(command.ExecuteScalar());
        if (ReadOnly) return;
        var place = active.Place;
        result.Include(active.Session, place.Territory, place.World, place.Job, active.Home,
            place.InDuty, active.StartUtc, active.Totals);
    }
}
