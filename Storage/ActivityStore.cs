using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using Noumenon.DutyTracking;

namespace Noumenon.Storage;

internal readonly record struct ActivityPlace(uint Territory, uint World, uint Job, bool InDuty, int Ward = 0, int Division = 0, bool Indoors = false,
    uint? DutyId = null, byte? QueuedRoulette = null);
internal struct CompanionUsage
{
    public long Milliseconds, FlyingMs, LastSeenUtc;
    public int Summons;
    public double Distance;
}

internal sealed record CompanionHistory(Dictionary<uint, CompanionUsage> Mounts, Dictionary<uint, CompanionUsage> Minions);

internal struct ActivityTotals
{
    public long Play, Loading, Away, Combat, Craft, Gather, Fish, Mounted, Flying, Queue;
    public long Cutscene, GPose, Bell, QueueCombat, QueueCraft, QueueGather, QueueFish;
    public int Ward, Division;
    public uint? DutyId;
    public byte? QueuedRoulette;
    public long HousingInterior;
    public int Teleports, Returns, Meals, JobChanges;
    public long InDuty, Visiting;
    public double FlightDistance;
    public int Deaths, Jumps, Mounts, Sprints;
    public Dictionary<uint, CompanionUsage>? MountUsage, MinionUsage;

    public readonly ActivityTotals Snapshot()
    {
        var copy = this;
        if (MountUsage != null) copy.MountUsage = new(MountUsage);
        if (MinionUsage != null) copy.MinionUsage = new(MinionUsage);
        return copy;
    }

    public double OnFootDistance, MountedDistance;
}

internal readonly record struct Stay(Guid Session, int Segment, string Character, uint Home,
    ActivityPlace Place, long StartUtc, long EndUtc, ActivityTotals Totals, string? EndReason);

internal sealed partial class ActivityStore : IDisposable
{
    private readonly record struct Write(Stay Stay, CommendationSample? Reward, TaskCompletionSource? ReadReady = null);
    private readonly Channel<Write> pending = Channel.CreateBounded<Write>(128);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(long Stamp, string Name), int> received = new();
    private readonly Task worker;
    private readonly string path;
    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault
    };
    private volatile Exception? failure;
    public Exception? Failure => failure;

    public bool ReadOnly { get; }

    public ActivityStore(string folder, bool readOnly = false)
    {
        ReadOnly = readOnly;
        path = Path.Combine(folder, "activity.sqlite");
        if (readOnly)
        {
            pending.Writer.TryComplete();
            worker = Task.CompletedTask;
        }
        else worker = Task.Run(Drain);
    }

    public int? Received(long stamp, string name) =>
        received.TryGetValue((stamp, name), out var count) && count > 0 ? count : null;

    public void Save(Stay stay, CommendationSample? reward = null)
    {
        if (!pending.Writer.TryWrite(new(stay, reward)))
            throw new InvalidOperationException("Activity writer unavailable.", failure);
    }

    public Task<CompanionHistory> ReadCompanions(string character, uint home, Guid session) => Task.Run(() =>
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2
        }.ToString());
        db.Open();
        using var query = db.CreateCommand();
        query.CommandText = """
            SELECT kind.key, CAST(item.key AS INTEGER),
                COALESCE(SUM(item.value ->> 'Milliseconds'), 0), COALESCE(SUM(item.value ->> 'Summons'), 0),
                COALESCE(MAX(item.value ->> 'LastSeenUtc'), 0), COALESCE(SUM(item.value ->> 'FlyingMs'), 0), COALESCE(SUM(item.value ->> 'Distance'), 0)
            FROM stays, json_each(stays.counters) AS kind, json_each(kind.value) AS item
            WHERE character=$name AND home=$home AND session<>$current
                AND kind.key IN ('MountUsage','MinionUsage') AND kind.type='object'
            GROUP BY kind.key, item.key
            """;
        query.Parameters.AddWithValue("$name", character);
        query.Parameters.AddWithValue("$home", home);
        query.Parameters.AddWithValue("$current", session);
        var result = new CompanionHistory([], []);
        using var reader = query.ExecuteReader();
        while (reader.Read())
        {
            var usage = reader.GetString(0) == "MountUsage" ? result.Mounts : result.Minions;
            usage[(uint)reader.GetInt64(1)] = new CompanionUsage
            {
                Milliseconds = reader.GetInt64(2), Summons = reader.GetInt32(3),
                LastSeenUtc = reader.GetInt64(4), FlyingMs = reader.GetInt64(5), Distance = reader.GetDouble(6)
            };
        }
        return result;
    });

    private async Task Drain()
    {
        try
        {
            using var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Pooling = false, DefaultTimeout = 2
            }.ToString());
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA user_version";
            var version = Convert.ToInt32(command.ExecuteScalar());
            if (version == 0)
            {
                command.CommandText = """
                    BEGIN;
                    CREATE TABLE stays (
                        session TEXT, segment INTEGER, character TEXT, home INTEGER,
                        territory INTEGER, world INTEGER, job INTEGER, in_duty INTEGER,
                        start_utc INTEGER, end_utc INTEGER, counters TEXT, end_reason TEXT,
                        PRIMARY KEY(session,segment)) WITHOUT ROWID;
                    CREATE TABLE commendations (
                        character TEXT, home INTEGER, duty_utc INTEGER, received INTEGER,
                        PRIMARY KEY(character,home,duty_utc)) WITHOUT ROWID;
                    PRAGMA application_id=1313822029;
                    PRAGMA user_version=1;
                    COMMIT;
                    """;
                command.ExecuteNonQuery();
            }
            command.CommandText = "PRAGMA application_id";
            if (version > 1 || Convert.ToInt32(command.ExecuteScalar()) != 1313822029)
                throw new InvalidDataException("Unrecognized activity database.");

            command.CommandText = "PRAGMA journal_mode=WAL";
            command.ExecuteScalar();
            command.CommandText = "SELECT duty_utc, character, received FROM commendations";
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                    received[(reader.GetInt64(0), reader.GetString(1))] = reader.GetInt32(2);

            await foreach (var write in pending.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (write.ReadReady is { } ready)
                {
                    ready.TrySetResult();
                    continue;
                }
                var stay = write.Stay;
                command.Parameters.Clear();
                command.CommandText = """
                    INSERT INTO stays VALUES ($session,$segment,$name,$home,$zone,$world,$job,$duty,$start,$end,$data,$reason)
                    ON CONFLICT(session,segment) DO UPDATE SET
                        end_utc=excluded.end_utc, counters=excluded.counters, end_reason=excluded.end_reason;
                    """;
                void Add(string key, object? value) => command.Parameters.AddWithValue(key, value ?? DBNull.Value);
                Add("$session", stay.Session);
                Add("$segment", stay.Segment);
                Add("$name", stay.Character);
                Add("$home", stay.Home);
                Add("$zone", stay.Place.Territory);
                Add("$world", stay.Place.World);
                Add("$job", stay.Place.Job);
                Add("$duty", stay.Place.InDuty);
                Add("$start", stay.StartUtc);
                Add("$end", stay.EndUtc);
                Add("$data", JsonSerializer.Serialize(stay.Totals, Options));
                Add("$reason", stay.EndReason);
                if (write.Reward is { } reward)
                {
                    command.CommandText += """
                        INSERT INTO commendations VALUES ($name,$home,$stamp,$received)
                        ON CONFLICT(character,home,duty_utc) DO UPDATE SET received=excluded.received;
                        """;
                    Add("$stamp", reward.DutyUtc);
                    Add("$received", reward.Received);
                }
                // A history reader can briefly block a checkpoint. Both upserts are safe to replay.
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        command.ExecuteNonQuery();
                        break;
                    }
                    catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6 && attempt < 2)
                    {
                        await Task.Delay(100).ConfigureAwait(false);
                    }
                }
                CheckBackup(db);
                if (write.Reward is { } saved)
                    received[(saved.DutyUtc, stay.Character)] = saved.Received;
            }
        }
        catch (Exception ex)
        {
            failure = ex;
            pending.Writer.TryComplete();
            while (pending.Reader.TryRead(out var item)) item.ReadReady?.TrySetException(ex);
        }
    }

    public void Dispose()
    {
        pending.Writer.TryComplete();
        worker.GetAwaiter().GetResult();
    }
}
