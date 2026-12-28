using Microsoft.Data.Sqlite;

namespace Noumenon.Storage
{
    public sealed partial class SqliteHistoryStore
    {
        public const int CurrentSchemaVersion = 27;
        private const int ApplicationId = 0x44555459;

        public string DatabasePath { get; }

        public SqliteHistoryStore(string databasePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
            DatabasePath = Path.GetFullPath(databasePath);
        }

        public void Initialize()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                ForeignKeys = true,
                Pooling = false,
                DefaultTimeout = 5
            }.ToString());
            connection.Open();
            ConfigureConnection(connection);

            var applicationId = ReadInteger(connection, null, "PRAGMA application_id;");
            var version = ReadInteger(connection, null, "PRAGMA user_version;");
            if (applicationId == ApplicationId && version is >= 6 and < CurrentSchemaVersion)
                BackupBeforeUpgrade(connection);

            using (var transaction = connection.BeginTransaction())
            {
                applicationId = ReadInteger(connection, transaction, "PRAGMA application_id;");
                version = ReadInteger(connection, transaction, "PRAGMA user_version;");
                if (applicationId == 0 && version == 0 &&
                    ReadInteger(connection, transaction, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%';") == 0)
                {
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = Schema + PlayerNotesSchema;
                    command.ExecuteNonQuery();
                    command.CommandText = $"PRAGMA application_id = {ApplicationId}; PRAGMA user_version = {CurrentSchemaVersion};";
                    command.ExecuteNonQuery();
                }
                else
                {
                    if (applicationId != ApplicationId || version is < 6 or > CurrentSchemaVersion)
                        throw new InvalidDataException("The history database version is not supported.");

                    if (version is 6 or 7)
                    {
                        using var migration = connection.CreateCommand();
                        migration.Transaction = transaction;
                        migration.CommandText = """
                            DROP INDEX idx_legacy_record;
                            ALTER TABLE duty_runs DROP COLUMN legacy_import_id;
                            ALTER TABLE duty_runs DROP COLUMN legacy_record_index;
                            DROP TABLE legacy_imports;
                            DROP TABLE IF EXISTS upload_queue;
                            PRAGMA user_version = 8;
                            """;
                        migration.ExecuteNonQuery();
                    }
                    if (version is 6 or 7 or 8)
                    {
                        using var migration = connection.CreateCommand();
                        migration.Transaction = transaction;
                        migration.CommandText = """
                            ALTER TABLE duty_runs ADD COLUMN pvp_roster_complete INTEGER CHECK (pvp_roster_complete IN (0, 1));
                            PRAGMA user_version = 9;
                            """;
                        migration.ExecuteNonQuery();
                    }

                    if (version is 6 or 7 or 8 or 9)
                    {
                        using var migration = connection.CreateCommand();
                        migration.Transaction = transaction;
                        migration.CommandText = """
                            ALTER TABLE duty_runs ADD COLUMN track_pvp_enemies INTEGER NOT NULL DEFAULT 1 CHECK (track_pvp_enemies IN (0, 1));
                            ALTER TABLE duty_runs ADD COLUMN pvp_placement INTEGER CHECK (pvp_placement BETWEEN 1 AND 3);
                            ALTER TABLE duty_runs ADD COLUMN pvp_combat_stats_complete INTEGER NOT NULL DEFAULT 0 CHECK (pvp_combat_stats_complete IN (0, 1));
                            ALTER TABLE duty_players ADD COLUMN pvp_team TEXT NOT NULL DEFAULT '';
                            ALTER TABLE duty_players ADD COLUMN pvp_is_enemy INTEGER CHECK (pvp_is_enemy IN (0, 1));
                            ALTER TABLE duty_players ADD COLUMN pvp_damage_dealt INTEGER CHECK (pvp_damage_dealt >= 0);
                            ALTER TABLE duty_players ADD COLUMN pvp_kills INTEGER CHECK (pvp_kills >= 0);
                            ALTER TABLE duty_players ADD COLUMN pvp_assists INTEGER CHECK (pvp_assists >= 0);
                            PRAGMA user_version = 10;
                            """;
                        migration.ExecuteNonQuery();
                    }
                    if (version is 6 or 7 or 8 or 9 or 10)
                    {
                        using var migration = connection.CreateCommand();
                        migration.Transaction = transaction;
                        migration.CommandText = """
                            ALTER TABLE duty_runs ADD COLUMN pvp_mode INTEGER NOT NULL DEFAULT 0 CHECK (pvp_mode BETWEEN 0 AND 3);
                            ALTER TABLE duty_runs ADD COLUMN pvp_results_complete INTEGER NOT NULL DEFAULT 0 CHECK (pvp_results_complete IN (0, 1));
                            ALTER TABLE duty_players ADD COLUMN pvp_placement INTEGER CHECK (pvp_placement BETWEEN 1 AND 3);
                            PRAGMA user_version = 11;
                            """;
                        migration.ExecuteNonQuery();
                    }
                    if (version is 6 or 7 or 8 or 9 or 10 or 11)
                    {
                        using var migration = connection.CreateCommand();
                        migration.Transaction = transaction;
                        migration.CommandText = """
                            ALTER TABLE duty_runs ADD COLUMN pvp_extended_stats_complete INTEGER NOT NULL DEFAULT 0 CHECK (pvp_extended_stats_complete IN (0, 1));
                            ALTER TABLE duty_players ADD COLUMN pvp_damage_taken INTEGER CHECK (pvp_damage_taken >= 0);
                            ALTER TABLE duty_players ADD COLUMN pvp_healing_done INTEGER CHECK (pvp_healing_done >= 0);
                            PRAGMA user_version = 12;
                            """;
                        migration.ExecuteNonQuery();
                    }
                    if (version is 6 or 7 or 8 or 9 or 10 or 11 or 12)
                    {
                        using var migration = connection.CreateCommand();
                        migration.Transaction = transaction;
                        migration.CommandText = """
                            ALTER TABLE duty_runs ADD COLUMN pvp_lookup_finished INTEGER NOT NULL DEFAULT 0 CHECK (pvp_lookup_finished IN (0, 1));
                            PRAGMA user_version = 13;
                            """;
                        migration.ExecuteNonQuery();
                    }
                }

                if (version is 6 or 7 or 8 or 9 or 10 or 11 or 12 or 13)
                {
                    using var migration = connection.CreateCommand();
                    migration.Transaction = transaction;
                    migration.CommandText = """
                        ALTER TABLE duty_runs ADD COLUMN pve_death_timestamps_recorded INTEGER NOT NULL DEFAULT 0 CHECK (pve_death_timestamps_recorded IN (0, 1));
                        ALTER TABLE duty_runs ADD COLUMN pve_deaths_json TEXT NOT NULL DEFAULT '[]' CHECK (json_valid(pve_deaths_json));
                        PRAGMA user_version = 14;
                        """;
                    migration.ExecuteNonQuery();
                }

                if (version is 6 or 7 or 8 or 9 or 10 or 11 or 12 or 13 or 14)
                {
                    using var migration = connection.CreateCommand();
                    migration.Transaction = transaction;
                    migration.CommandText = """
                        ALTER TABLE duty_runs ADD COLUMN pve_pulls_recorded INTEGER NOT NULL DEFAULT 0 CHECK (pve_pulls_recorded IN (0, 1));
                        ALTER TABLE duty_runs ADD COLUMN pve_pulls_json TEXT NOT NULL DEFAULT '[]' CHECK (json_valid(pve_pulls_json));
                        PRAGMA user_version = 15;
                        """;
                    migration.ExecuteNonQuery();
                }

                if (version is 6 or 7 or 8 or 9 or 10 or 11 or 12 or 13 or 14 or 15)
                {
                    using var migration = connection.CreateCommand();
                    migration.Transaction = transaction;
                    migration.CommandText = """
                        ALTER TABLE duty_runs ADD COLUMN is_favorite INTEGER NOT NULL DEFAULT 0 CHECK (is_favorite IN (0, 1));
                        PRAGMA user_version = 16;
                        """;
                    migration.ExecuteNonQuery();
                }

                if (version is 6 or 7 or 8 or 9 or 10 or 11 or 12 or 13 or 14 or 15 or 16)
                {
                    using var migration = connection.CreateCommand();
                    migration.Transaction = transaction;
                    migration.CommandText = PlayerNotesSchema + "PRAGMA user_version = 17;";
                    migration.ExecuteNonQuery();
                }

                if (version is >= 6 and <= 17)
                {
                    using var migration = connection.CreateCommand();
                    migration.Transaction = transaction;
                    migration.CommandText = """
                        ALTER TABLE duty_players ADD COLUMN in_party_lineup INTEGER CHECK (in_party_lineup IN (0, 1));
                        PRAGMA user_version = 18;
                        """;
                    migration.ExecuteNonQuery();
                }

                if (version is >= 6 and <= 18)
                {
                    using var migration = connection.CreateCommand();
                    migration.Transaction = transaction;
                    migration.CommandText = """
                        ALTER TABLE duty_runs ADD COLUMN cfc_id INTEGER CHECK (cfc_id BETWEEN 1 AND 4294967295);
                        PRAGMA user_version = 19;
                        """;
                    migration.ExecuteNonQuery();
                }

                if (version is >= 6 and <= 19)
                {
                    using var migration = connection.CreateCommand();
                    migration.Transaction = transaction;
                    migration.CommandText = """
                        ALTER TABLE duty_runs ADD COLUMN premade_count INTEGER CHECK (premade_count >= 0);
                        ALTER TABLE duty_players ADD COLUMN queued_together INTEGER NOT NULL DEFAULT 0 CHECK (queued_together IN (0, 1));
                        PRAGMA user_version = 20;
                        """;
                    migration.ExecuteNonQuery();
                }

                if (version is >= 6 and <= 20)
                {
                    using var migration = connection.CreateCommand();
                    migration.Transaction = transaction;
                    migration.CommandText = """
                        ALTER TABLE duty_runs ADD COLUMN queue_roulette_id INTEGER CHECK (queue_roulette_id BETWEEN 0 AND 255);
                        ALTER TABLE duty_runs ADD COLUMN queued_job_id INTEGER CHECK (queued_job_id BETWEEN 1 AND 4294967295);
                        ALTER TABLE duty_runs ADD COLUMN queue_wait_seconds INTEGER CHECK (queue_wait_seconds >= 0);
                        PRAGMA user_version = 21;
                        """;
                    migration.ExecuteNonQuery();
                }

                if (version is >= 6 and <= 21)
                {
                    using var migration = connection.CreateCommand();
                    migration.Transaction = transaction;
                    migration.CommandText = """
                        ALTER TABLE duty_runs ADD COLUMN in_progress_start_unix INTEGER CHECK (in_progress_start_unix > 0);
                        PRAGMA user_version = 22;
                        """;
                    migration.ExecuteNonQuery();
                }

                if (version is >= 6 and <= 22)
                {
                    using var migration = connection.CreateCommand();
                    migration.Transaction = transaction;
                    migration.CommandText = """
                        ALTER TABLE duty_runs ADD COLUMN queue_options INTEGER CHECK (queue_options BETWEEN 0 AND 31);
                        ALTER TABLE duty_runs ADD COLUMN queue_loot_rule INTEGER CHECK (queue_loot_rule BETWEEN 0 AND 255);
                        ALTER TABLE duty_runs ADD COLUMN npc_helpers INTEGER CHECK (npc_helpers IN (0, 1));
                        PRAGMA user_version = 23;
                        """;
                    migration.ExecuteNonQuery();
                }

                if (version is >= 6 and <= 23)
                {
                    using var migration = connection.CreateCommand();
                    migration.Transaction = transaction;
                    migration.CommandText = """
                        ALTER TABLE duty_players ADD COLUMN roster_ms INTEGER CHECK (roster_ms >= 0);
                        PRAGMA user_version = 24;
                        """;
                    migration.ExecuteNonQuery();
                }

                if (version is >= 6 and <= 24)
                {
                    using var migration = connection.CreateCommand();
                    migration.Transaction = transaction;
                    migration.CommandText = """
                        ALTER TABLE duty_runs ADD COLUMN is_trust INTEGER CHECK (is_trust IN (0, 1));
                        PRAGMA user_version = 25;
                        """;
                    migration.ExecuteNonQuery();
                }

                if (version is >= 6 and <= 25)
                {
                    using var migration = connection.CreateCommand();
                    migration.Transaction = transaction;
                    migration.CommandText = """
                        ALTER TABLE duty_runs ADD COLUMN spawn_x INTEGER;
                        ALTER TABLE duty_runs ADD COLUMN spawn_z INTEGER;
                        PRAGMA user_version = 26;
                        """;
                    migration.ExecuteNonQuery();
                }

                if (version is >= 6 and <= 26)
                {
                    using var migration = connection.CreateCommand();
                    migration.Transaction = transaction;
                    migration.CommandText = """
                        ALTER TABLE duty_runs ADD COLUMN queue_start_unix INTEGER CHECK (queue_start_unix > 0);
                        PRAGMA user_version = 27;
                        """;
                    migration.ExecuteNonQuery();
                }

                var tableCount = ReadInteger(connection, transaction, """
                    SELECT COUNT(*) FROM sqlite_master
                    WHERE type='table' AND name IN ('duty_runs','duty_players','history_state','player_notes');
                    """);
                if (tableCount != 4 || ReadInteger(connection, transaction, "SELECT COUNT(*) FROM history_state WHERE id=1;") != 1)
                    throw new InvalidDataException("History database tables or state are missing.");
                transaction.Commit();
            }

            using var settings = connection.CreateCommand();
            settings.CommandText = "PRAGMA journal_mode = WAL;";
            settings.ExecuteNonQuery();
        }

        private void BackupBeforeUpgrade(SqliteConnection connection)
        {
            var directory = Path.Combine(Path.GetDirectoryName(DatabasePath)!, "backups");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"history-before-v{CurrentSchemaVersion}-{DateTime.UtcNow:yyyyMMddTHHmmssfffffffZ}-{Guid.NewGuid():N}.sqlite");
            using var backup = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadWriteCreate,
                ForeignKeys = true,
                Pooling = false,
                DefaultTimeout = 5
            }.ToString());
            backup.Open();
            ConfigureConnection(backup);
            connection.BackupDatabase(backup);
        }

        private static int ReadInteger(SqliteConnection connection, SqliteTransaction? transaction, string sql)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return Convert.ToInt32(command.ExecuteScalar());
        }

        private const string PlayerNotesSchema = """
            CREATE TABLE player_notes (
                name TEXT NOT NULL,
                world TEXT NOT NULL,
                note TEXT NOT NULL,
                PRIMARY KEY (name, world)
            ) STRICT;
            """;

        private const string Schema = """
            CREATE TABLE duty_runs (
                id TEXT NOT NULL PRIMARY KEY,
                timestamp TEXT NOT NULL,
                premade_count INTEGER CHECK (premade_count >= 0),
                queue_roulette_id INTEGER CHECK (queue_roulette_id BETWEEN 0 AND 255),
                queued_job_id INTEGER CHECK (queued_job_id BETWEEN 1 AND 4294967295),
                queue_start_unix INTEGER CHECK (queue_start_unix > 0),
                queue_wait_seconds INTEGER CHECK (queue_wait_seconds >= 0),
                in_progress_start_unix INTEGER CHECK (in_progress_start_unix > 0),
                queue_options INTEGER CHECK (queue_options BETWEEN 0 AND 31),
                queue_loot_rule INTEGER CHECK (queue_loot_rule BETWEEN 0 AND 255),
                npc_helpers INTEGER CHECK (npc_helpers IN (0, 1)),
                is_trust INTEGER CHECK (is_trust IN (0, 1)),
                spawn_x INTEGER,
                spawn_z INTEGER,
                cfc_id INTEGER CHECK (cfc_id BETWEEN 1 AND 4294967295),
                duty_name TEXT NOT NULL,
                duty_type TEXT NOT NULL DEFAULT '',
                joined_in_progress INTEGER NOT NULL DEFAULT 0 CHECK (joined_in_progress IN (0, 1)),
                wipe_count INTEGER NOT NULL DEFAULT 0,
                lalafell_count INTEGER NOT NULL DEFAULT 0,
                completed INTEGER NOT NULL DEFAULT 0 CHECK (completed IN (0, 1)),
                player_job TEXT NOT NULL DEFAULT '',
                recorder_name TEXT NOT NULL DEFAULT '',
                recorder_world TEXT NOT NULL DEFAULT '',
                duration_ticks INTEGER NOT NULL DEFAULT 0,
                note TEXT NOT NULL DEFAULT '',
                is_favorite INTEGER NOT NULL DEFAULT 0 CHECK (is_favorite IN (0, 1)),
                legacy_pvp_deaths INTEGER,
                pvp_roster_complete INTEGER CHECK (pvp_roster_complete IN (0, 1)),
                track_pvp_enemies INTEGER NOT NULL DEFAULT 1 CHECK (track_pvp_enemies IN (0, 1)),
                pvp_placement INTEGER CHECK (pvp_placement BETWEEN 1 AND 3),
                pvp_combat_stats_complete INTEGER NOT NULL DEFAULT 0 CHECK (pvp_combat_stats_complete IN (0, 1)),
                pvp_mode INTEGER NOT NULL DEFAULT 0 CHECK (pvp_mode BETWEEN 0 AND 3),
                pvp_results_complete INTEGER NOT NULL DEFAULT 0 CHECK (pvp_results_complete IN (0, 1)),
                pvp_extended_stats_complete INTEGER NOT NULL DEFAULT 0 CHECK (pvp_extended_stats_complete IN (0, 1)),
                pvp_lookup_finished INTEGER NOT NULL DEFAULT 0 CHECK (pvp_lookup_finished IN (0, 1)),
                pve_death_timestamps_recorded INTEGER NOT NULL DEFAULT 0 CHECK (pve_death_timestamps_recorded IN (0, 1)),
                pve_deaths_json TEXT NOT NULL DEFAULT '[]' CHECK (json_valid(pve_deaths_json)),
                pve_pulls_recorded INTEGER NOT NULL DEFAULT 0 CHECK (pve_pulls_recorded IN (0, 1)),
                pve_pulls_json TEXT NOT NULL DEFAULT '[]' CHECK (json_valid(pve_pulls_json)),
                is_pending INTEGER NOT NULL DEFAULT 0 CHECK (is_pending IN (0, 1)),
                checkpoint_utc TEXT,
                CHECK (is_pending = 0 OR completed = 0)
            ) STRICT;

            CREATE TABLE duty_players (
                duty_id TEXT NOT NULL REFERENCES duty_runs(id) ON DELETE CASCADE,
                party_index INTEGER NOT NULL CHECK (party_index >= 0),
                name TEXT NOT NULL,
                world TEXT NOT NULL DEFAULT '',
                job TEXT NOT NULL DEFAULT '',
                race TEXT NOT NULL DEFAULT '',
                gender TEXT NOT NULL DEFAULT '',
                status TEXT NOT NULL DEFAULT '',
                death_count INTEGER NOT NULL DEFAULT 0,
                pvp_scoreboard_deaths INTEGER,
                pvp_team TEXT NOT NULL DEFAULT '',
                pvp_is_enemy INTEGER CHECK (pvp_is_enemy IN (0, 1)),
                pvp_damage_dealt INTEGER CHECK (pvp_damage_dealt >= 0),
                pvp_kills INTEGER CHECK (pvp_kills >= 0),
                pvp_assists INTEGER CHECK (pvp_assists >= 0),
                pvp_damage_taken INTEGER CHECK (pvp_damage_taken >= 0),
                pvp_healing_done INTEGER CHECK (pvp_healing_done >= 0),
                pvp_placement INTEGER CHECK (pvp_placement BETWEEN 1 AND 3),
                queued_together INTEGER NOT NULL DEFAULT 0 CHECK (queued_together IN (0, 1)),
                in_party_lineup INTEGER CHECK (in_party_lineup IN (0, 1)),
                roster_ms INTEGER CHECK (roster_ms >= 0),
                PRIMARY KEY (duty_id, party_index)
            ) STRICT;

            CREATE TABLE history_state (
                id INTEGER NOT NULL PRIMARY KEY CHECK (id = 1),
                revision INTEGER NOT NULL DEFAULT 0
            ) STRICT;
            INSERT INTO history_state(id) VALUES(1);

            CREATE INDEX idx_duty_runs_timestamp ON duty_runs(timestamp);
            CREATE INDEX idx_duty_runs_type_completed ON duty_runs(duty_type, completed);
            CREATE UNIQUE INDEX idx_single_pending_duty ON duty_runs(is_pending) WHERE is_pending = 1;
            CREATE INDEX idx_duty_players_identity ON duty_players(name, world);
            """;
    }
}
