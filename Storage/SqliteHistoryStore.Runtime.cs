using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Noumenon.DutyTracking;

namespace Noumenon.Storage;

public sealed partial class SqliteHistoryStore
{
    private Dictionary<string, DutyWrite> savedDuties = new();
    private long revision;
    private string? pendingDutyId;
    private List<PlayerNote> savedPlayerNotes = new();
    internal long Revision => revision;

    public HistoryData LoadHistory()
    {
        if (!File.Exists(DatabasePath))
            throw new FileNotFoundException("The history database is missing.", DatabasePath);
        Initialize();
        using var connection = OpenExisting();
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA quick_check;";
        if (!Equals(command.ExecuteScalar(), "ok")) throw new InvalidDataException("SQLite history integrity check failed.");
        command.CommandText = "SELECT revision FROM history_state WHERE id=1;";
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) throw new InvalidDataException("History state is missing.");
            revision = reader.GetInt64(0);
        }
        var data = new HistoryData();
        // Share repeated labels within this load only. Keep notes and serialized timelines out of the pool.
        var strings = new HashSet<string>(StringComparer.Ordinal);
        string Share(string value)
        {
            if (strings.TryGetValue(value, out var existing)) return existing;
            strings.Add(value);
            return value;
        }

        var identities = new Dictionary<string, DutyRecord>();
        var pendingIds = new HashSet<string>();
        command.CommandText = "SELECT * FROM duty_runs ORDER BY rowid;";
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var record = new DutyRecord
                {
                    Timestamp = DateTime.Parse((string)reader["timestamp"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToLocalTime(),
                    CheckpointUtc = reader["checkpoint_utc"] is DBNull
                        ? null
                        : DateTime.Parse((string)reader["checkpoint_utc"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime(),
                    QueueRouletteId = reader["queue_roulette_id"] is long roulette ? checked((byte)roulette) : null,
                    QueuedJobId = reader["queued_job_id"] is long jobId ? checked((uint)jobId) : null,
                    QueueOptions = reader["queue_options"] is long options ? (DutyOptions)options : null,
                    QueueLootRule = reader["queue_loot_rule"] is long loot ? checked((byte)loot) : null,
                    HasNpcHelpers = reader["npc_helpers"] is long helpers ? helpers != 0 : null,
                    Spawn = reader["spawn_x"] is long x && reader["spawn_z"] is long z
                        ? new FrontlineSpawn(checked((int)x), checked((int)z)) : null,
                    IsTrust = reader["is_trust"] is long trust ? trust != 0 : null,
                    InProgressStartUnix = reader["in_progress_start_unix"] as long?,
                    QueueStartUnix = reader["queue_start_unix"] is long queued ? queued : null,
                    QueueWaitSeconds = reader["queue_wait_seconds"] is long wait ? checked((int)wait) : null,
                    PremadeCount = reader["premade_count"] is long count ? checked((int)count) : null,
                    ContentFinderConditionId = reader["cfc_id"] is long idValue ? checked((uint)idValue) : null,
                    DutyName = Share((string)reader["duty_name"]), DutyType = Share((string)reader["duty_type"]),
                    JoinedInProgress = (long)reader["joined_in_progress"] != 0,
                    WipeCount = checked((int)(long)reader["wipe_count"]), LalafellCount = checked((int)(long)reader["lalafell_count"]),
                    Completed = (long)reader["completed"] != 0, PlayerJob = Share((string)reader["player_job"]),
                    RecorderName = Share((string)reader["recorder_name"]), RecorderWorld = Share((string)reader["recorder_world"]),
                    TimeInDuty = TimeSpan.FromTicks((long)reader["duration_ticks"]), Note = (string)reader["note"],
                    IsFavorite = (long)reader["is_favorite"] != 0,
                    PvPDeaths = reader["legacy_pvp_deaths"] is DBNull ? null : checked((int)(long)reader["legacy_pvp_deaths"]),
                    PvPRosterComplete = reader["pvp_roster_complete"] is DBNull ? null : (long)reader["pvp_roster_complete"] != 0,
                    TrackPvpEnemies = (long)reader["track_pvp_enemies"] != 0,
                    PvPCombatStatsComplete = (long)reader["pvp_combat_stats_complete"] != 0,
                    PvPMode = (PvP.PvpMode)checked((int)(long)reader["pvp_mode"]),
                    PvPResultsComplete = (long)reader["pvp_results_complete"] != 0,
                    PvPExtendedStatsComplete = (long)reader["pvp_extended_stats_complete"] != 0,
                    PvPLookupFinished = (long)reader["pvp_lookup_finished"] != 0,
                    DeathTimestampsRecorded = (long)reader["pve_death_timestamps_recorded"] != 0,
                    DeathTimestamps = ReadDeathTimestamps((string)reader["pve_deaths_json"]),
                    PullsRecorded = (long)reader["pve_pulls_recorded"] != 0,
                    Pulls = ReadPulls((string)reader["pve_pulls_json"]),
                    PvPPlacement = reader["pvp_placement"] is DBNull ? null : checked((int)(long)reader["pvp_placement"])
                };
                ValidatePullLinks(record);
                string id = (string)reader["id"];
                bool pending = (long)reader["is_pending"] != 0;
                identities.Add(id, record);
                data.RecordIds.Add(record, id);
                if (pending)
                {
                    pendingIds.Add(id);
                    if (data.PendingDuty != null) throw new InvalidDataException("Multiple active duties found.");
                    data.PendingDuty = record;
                }
                else data.Records.Add(record);
            }
        }
        command.CommandText = "SELECT * FROM duty_players ORDER BY duty_id, party_index;";
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (!identities.TryGetValue((string)reader["duty_id"], out var record))
                    throw new InvalidDataException("A player snapshot has no duty.");
                var name = Share((string)reader["name"]);
                if (record.DutyType == "PvP" && string.IsNullOrWhiteSpace(name))
                    continue;
                record.Party.Add(new PartyMemberSnapshot
                {
                    Name = name, World = Share((string)reader["world"]), Job = Share((string)reader["job"]),
                    Race = Share((string)reader["race"]), Gender = Share((string)reader["gender"]), Status = Share((string)reader["status"]),
                    DeathCount = checked((int)(long)reader["death_count"]),
                    PvPScoreboardDeaths = reader["pvp_scoreboard_deaths"] is DBNull ? null : checked((int)(long)reader["pvp_scoreboard_deaths"]),
                    PvPTeam = Share((string)reader["pvp_team"]),
                    PvPDamageTaken = reader["pvp_damage_taken"] is DBNull ? null : (long)reader["pvp_damage_taken"],
                    PvPHealingDone = reader["pvp_healing_done"] is DBNull ? null : (long)reader["pvp_healing_done"],
                    PvPIsEnemy = reader["pvp_is_enemy"] is DBNull ? null : (long)reader["pvp_is_enemy"] != 0,
                    QueuedTogether = (long)reader["queued_together"] != 0,
                    RosterMilliseconds = reader["roster_ms"] as long?,
                    InPartyLineup = reader["in_party_lineup"] is DBNull ? null : (long)reader["in_party_lineup"] != 0,
                    PvPDamageDealt = reader["pvp_damage_dealt"] is DBNull ? null : (long)reader["pvp_damage_dealt"],
                    PvPKills = reader["pvp_kills"] is DBNull ? null : checked((int)(long)reader["pvp_kills"]),
                    PvPAssists = reader["pvp_assists"] is DBNull ? null : checked((int)(long)reader["pvp_assists"]),
                    PvPPlacement = reader["pvp_placement"] is DBNull ? null : checked((int)(long)reader["pvp_placement"])
                });
            }
        }
        command.CommandText = "SELECT name, world, note FROM player_notes ORDER BY rowid;";
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                data.PlayerNotes.Add(new PlayerNote(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        transaction.Commit();
        savedPlayerNotes = data.PlayerNotes.ToList();
        savedDuties = identities.ToDictionary(entry => entry.Key, entry =>
            DutyWrite.Capture(entry.Key, entry.Value, pendingIds.Contains(entry.Key)));
        pendingDutyId = data.PendingDuty == null ? null : data.RecordIds[data.PendingDuty];
        return data;
    }

    internal static HistoryWrite Capture(HistoryData data, HistoryWrite? previous = null, DutyRecord? changed = null) =>
        CaptureChanges(data, previous, changed, null);

    internal static HistoryWrite CaptureChanges(HistoryData data, HistoryWrite? previous, DutyRecord? changed,
        HashSet<DutyRecord>? batch)
    {
        // Appends and edits preserve row positions. Build the index only after a move or removal.
        Dictionary<string, DutyWrite>? cached = null;
        DutyWrite? Previous(string id, int index)
        {
            if (previous == null || previous.Duties.Count == 0) return null;
            if (index < previous.Duties.Count && previous.Duties[index].Id == id) return previous.Duties[index];
            return (cached ??= previous.Duties.ToDictionary(row => row.Id)).GetValueOrDefault(id);
        }

        var ids = new HashSet<string>(data.Records.Count + 1);
        var rows = new List<DutyWrite>(data.Records.Count + 1);
        void Add(DutyRecord record, bool pending)
        {
            var known = true;
            if (!data.RecordIds.TryGetValue(record, out var id))
            {
                known = false;
                data.RecordIds.Add(record, id = Guid.NewGuid().ToString("N"));
            }
            if (!ids.Add(id)) throw new InvalidDataException("The same duty object is present more than once.");
            if (known && !pending && !ReferenceEquals(record, changed) && batch?.Contains(record) != true &&
                Previous(id, rows.Count) is { Pending: false } row)
                rows.Add(row);
            else
                rows.Add(DutyWrite.Capture(id, record, pending));
        }
        foreach (var record in data.Records)
            Add(record, false);
        if (data.PendingDuty != null)
            Add(data.PendingDuty, true);
        if (data.RecordIds.Count != rows.Count)
        {
            foreach (var removed in data.RecordIds.Where(pair => !ids.Contains(pair.Value)).Select(pair => pair.Key).ToArray())
                data.RecordIds.Remove(removed);
        }
        return new(rows, PlayerNotes: data.PlayerNotes.ToArray());
    }

    internal static HistoryWrite CapturePending(HistoryData data)
    {
        var rows = new List<DutyWrite>();
        if (data.PendingDuty != null)
        {
            if (!data.RecordIds.TryGetValue(data.PendingDuty, out var id))
            {
                id = Guid.NewGuid().ToString("N");
                data.RecordIds.Add(data.PendingDuty, id);
            }
            rows.Add(DutyWrite.Capture(id, data.PendingDuty, true));
        }
        return new HistoryWrite(rows, PendingOnly: true);
    }

    internal void SaveHistory(HistoryWrite snapshot, CancellationToken cancellationToken = default, bool replaceAll = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = OpenExisting();
        cancellationToken.ThrowIfCancellationRequested();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT revision FROM history_state WHERE id=1;";
        if ((long?)command.ExecuteScalar() != revision)
            throw new IOException("Another database session changed the history.");

        var desired = snapshot.PendingOnly
            ? new Dictionary<string, DutyWrite>(savedDuties)
            : new Dictionary<string, DutyWrite>();
        if (snapshot.PendingOnly && pendingDutyId != null)
            desired.Remove(pendingDutyId);
        foreach (var row in snapshot.Duties)
            desired.Add(row.Id, row);
        var deleted = (replaceAll ? savedDuties.Keys : savedDuties.Keys.Except(desired.Keys)).ToArray();
        var changed = snapshot.Duties.Where(row => replaceAll || !savedDuties.TryGetValue(row.Id, out var previous) || !row.SameValues(previous)).ToArray();
        var notesChanged = snapshot.PlayerNotes != null && !savedPlayerNotes.SequenceEqual(snapshot.PlayerNotes);
        if (deleted.Length == 0 && changed.Length == 0 && !notesChanged) { transaction.Commit(); return; }

        if (notesChanged)
        {
            Execute(connection, transaction, "DELETE FROM player_notes;", new());
            foreach (var note in snapshot.PlayerNotes!)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Execute(connection, transaction, "INSERT INTO player_notes(name, world, note) VALUES($name, $world, $note);",
                    new() { ["name"] = note.Name, ["world"] = note.World, ["note"] = note.Text });
            }
        }

        foreach (string id in deleted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Execute(connection, transaction, "DELETE FROM duty_runs WHERE id=$id;", new() { ["id"] = id });
        }
        foreach (var row in changed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var record = row.Record;
            var fields = new Dictionary<string, object?>
            {
                ["id"] = row.Id, ["timestamp"] = record.Timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                ["premade_count"] = record.PremadeCount,
                ["queue_roulette_id"] = (int?)record.QueueRouletteId,
                ["queued_job_id"] = (long?)record.QueuedJobId,
                ["queue_start_unix"] = record.QueueStartUnix,
                ["queue_wait_seconds"] = record.QueueWaitSeconds,
                ["queue_options"] = (int?)record.QueueOptions,
                ["queue_loot_rule"] = (int?)record.QueueLootRule,
                ["npc_helpers"] = record.HasNpcHelpers,
                ["is_trust"] = record.IsTrust,
                ["spawn_x"] = record.Spawn?.X,
                ["spawn_z"] = record.Spawn?.Z,
                ["in_progress_start_unix"] = record.InProgressStartUnix,
                ["cfc_id"] = (long?)record.ContentFinderConditionId,
                ["duty_name"] = record.DutyName ?? string.Empty, ["duty_type"] = record.DutyType ?? string.Empty,
                ["joined_in_progress"] = record.JoinedInProgress ? 1 : 0, ["wipe_count"] = record.WipeCount,
                ["lalafell_count"] = record.LalafellCount, ["completed"] = record.Completed ? 1 : 0,
                ["player_job"] = record.PlayerJob ?? string.Empty, ["recorder_name"] = record.RecorderName ?? string.Empty,
                ["recorder_world"] = record.RecorderWorld ?? string.Empty, ["duration_ticks"] = record.TimeInDuty.Ticks,
                ["note"] = record.Note ?? string.Empty, ["legacy_pvp_deaths"] = record.PvPDeaths,
                ["is_favorite"] = record.IsFavorite ? 1 : 0,
                ["pvp_roster_complete"] = record.PvPRosterComplete.HasValue ? (record.PvPRosterComplete.Value ? 1 : 0) : null,
                ["track_pvp_enemies"] = record.TrackPvpEnemies ? 1 : 0,
                ["pvp_placement"] = record.PvPPlacement,
                ["pvp_combat_stats_complete"] = record.PvPCombatStatsComplete ? 1 : 0,
                ["pvp_mode"] = (int)record.PvPMode,
                ["pvp_results_complete"] = record.PvPResultsComplete ? 1 : 0,
                ["pvp_extended_stats_complete"] = record.PvPExtendedStatsComplete ? 1 : 0,
                ["pvp_lookup_finished"] = record.PvPLookupFinished ? 1 : 0,
                ["pve_death_timestamps_recorded"] = record.DeathTimestampsRecorded ? 1 : 0,
                ["pve_deaths_json"] = record.DeathTimestampsJson,
                ["pve_pulls_recorded"] = record.PullsRecorded ? 1 : 0,
                ["pve_pulls_json"] = record.PullsJson,
                ["is_pending"] = row.Pending ? 1 : 0,
                ["checkpoint_utc"] = record.CheckpointUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            };
            var columns = fields.Keys.ToArray();
            Execute(connection, transaction,
                $"INSERT INTO duty_runs ({string.Join(',', columns)}) VALUES ({string.Join(',', columns.Select(column => '$' + column))}) " +
                $"ON CONFLICT(id) DO UPDATE SET {string.Join(',', columns.Where(column => column != "id").Select(column => $"{column}=excluded.{column}"))};", fields);
            Execute(connection, transaction, "DELETE FROM duty_players WHERE duty_id=$id;", new() { ["id"] = row.Id });
            for (int index = 0; index < row.Party.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var player = row.Party[index];
                Execute(connection, transaction, """
                    INSERT INTO duty_players(duty_id,party_index,name,world,job,race,gender,status,death_count,pvp_scoreboard_deaths,
                        pvp_team,pvp_is_enemy,pvp_damage_dealt,pvp_kills,pvp_assists,pvp_placement,pvp_damage_taken,pvp_healing_done,in_party_lineup,queued_together,roster_ms)
                    VALUES ($duty,$idx,$name,$world,$job,$race,$gender,$status,$deaths,$scoreboard,$team,$enemy,$damage,$kills,$assists,$placement,$damageTaken,$healingDone,$lineup,$together,$roster);
                    """, new()
                {
                    ["duty"] = row.Id, ["idx"] = index, ["name"] = player.Name ?? string.Empty, ["world"] = player.World ?? string.Empty,
                    ["job"] = player.Job ?? string.Empty, ["race"] = player.Race ?? string.Empty, ["gender"] = player.Gender ?? string.Empty,
                    ["status"] = player.Status ?? string.Empty, ["deaths"] = player.DeathCount, ["scoreboard"] = player.PvPScoreboardDeaths,
                    ["team"] = player.PvPTeam, ["enemy"] = player.PvPIsEnemy.HasValue ? (player.PvPIsEnemy.Value ? 1 : 0) : null,
                    ["together"] = player.QueuedTogether ? 1 : 0,
                    ["lineup"] = player.InPartyLineup,
                    ["roster"] = player.RosterMilliseconds,
                    ["damage"] = player.PvPDamageDealt, ["kills"] = player.PvPKills, ["assists"] = player.PvPAssists,
                    ["placement"] = player.PvPPlacement, ["damageTaken"] = player.PvPDamageTaken, ["healingDone"] = player.PvPHealingDone
                });
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        Execute(connection, transaction, "UPDATE history_state SET revision=revision+1 WHERE id=1;", new());
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        revision++;
        savedDuties = desired;
        if (notesChanged) savedPlayerNotes = snapshot.PlayerNotes!.ToList();
        pendingDutyId = snapshot.Duties.SingleOrDefault(row => row.Pending)?.Id;
    }

    internal static List<DeathTimestamp> ReadDeathTimestamps(string json)
    {
        var deaths = JsonSerializer.Deserialize<List<DeathTimestamp>>(json)
            ?? throw new InvalidDataException("The death timeline is missing.");
        if (deaths.Any(death => death == null || death.Elapsed < TimeSpan.Zero ||
            string.IsNullOrWhiteSpace(death.Name) || death.World == null || death.PullNumber is <= 0))
            throw new InvalidDataException("The death timeline contains an invalid entry.");
        return deaths;
    }

    internal static List<DutyPull> ReadPulls(string json)
    {
        var pulls = JsonSerializer.Deserialize<List<DutyPull>>(json)
            ?? throw new InvalidDataException("The pull history is missing.");
        if (pulls.Where((pull, i) => pull == null || pull.Number != i + 1 || pull.Started < TimeSpan.Zero ||
            pull.Ended < TimeSpan.Zero || (pull.Started.HasValue && pull.Ended < pull.Started) ||
            !Enum.IsDefined(pull.Outcome) || (pull.Ended.HasValue == (pull.Outcome == DutyPullOutcome.InProgress)) ||
            (!pull.Ended.HasValue && i != pulls.Count - 1)).Any())
            throw new InvalidDataException("The pull history contains an invalid entry.");
        return pulls;
    }

    internal static void ValidatePullLinks(DutyRecord record)
    {
        foreach (var death in record.DeathTimestamps.Where(death => death.PullNumber.HasValue))
        {
            var number = death.PullNumber!.Value;
            if (number > record.Pulls.Count || (!death.BeforePull && record.Pulls[number - 1].Started > death.Elapsed) ||
                record.Pulls[number - 1].Ended < death.Elapsed)
                throw new InvalidDataException("A death timestamp doesn't match its recorded pull.");
        }
    }

    private SqliteConnection OpenExisting()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath, Mode = SqliteOpenMode.ReadWrite, ForeignKeys = true,
            Pooling = false, DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            ConfigureConnection(connection);
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private static void ConfigureConnection(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = ON; PRAGMA synchronous = FULL;";
        command.ExecuteNonQuery();
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, Dictionary<string, object?> parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue('$' + name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }
}
