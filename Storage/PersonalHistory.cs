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

internal sealed partial class ActivityStore
{
    public async Task<PersonalHistory> ReadHistory(Stay active)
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
        return await Task.Run(() => ReadSnapshot(active)).ConfigureAwait(false);
    }

    private PersonalHistory ReadSnapshot(Stay active)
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
            ORDER BY session=$session, session, segment
            """;
        command.Parameters.AddWithValue("$name", active.Character);
        command.Parameters.AddWithValue("$home", active.Home);
        command.Parameters.AddWithValue("$session", active.Session);
        command.Parameters.AddWithValue("$segment", active.Segment);
        var result = new PersonalHistory();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var session = reader.GetGuid(0);
                result.Include(session, (uint)reader.GetInt64(1), (uint)reader.GetInt64(2), (uint)reader.GetInt64(3),
                    active.Home, reader.GetBoolean(4), reader.GetInt64(5),
                    JsonSerializer.Deserialize<ActivityTotals>(reader.GetString(6), Options));
            }
        }
        command.CommandText = "SELECT COALESCE(SUM(received),0) FROM commendations WHERE character=$name AND home=$home";
        result.Commendations = Convert.ToInt64(command.ExecuteScalar());
        if (ReadOnly) return result;
        var place = active.Place;
        result.Include(active.Session, place.Territory, place.World, place.Job, active.Home,
            place.InDuty, active.StartUtc, active.Totals);
        return result;
    }
}
