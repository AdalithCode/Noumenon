using Microsoft.Data.Sqlite;

namespace Noumenon.Storage;

internal sealed partial class ActivityStore
{
    private DateTime nextBackupCheck;
    private volatile Exception? backupError;
    public Exception? BackupError => backupError;

    private void CheckBackup(SqliteConnection db)
    {
        var today = DateTime.UtcNow.Date;
        if (today < nextBackupCheck) return;
        nextBackupCheck = today.AddDays(1);
        try
        {
            WeeklyBackup(db, Path.GetDirectoryName(path)!, today);
            backupError = null;
        }
        catch (Exception ex) { backupError = ex; }
    }

    private static string BackupFolder(string folder) => Path.Combine(folder, "activity-backups");

    internal static void WeeklyBackup(SqliteConnection db, string folder, DateTime today)
    {
        var dir = Directory.CreateDirectory(BackupFolder(folder));
        var week = today.AddDays(-((int)today.DayOfWeek + 6) % 7);
        var file = Path.Combine(dir.FullName, FormattableString.Invariant($"weekly-{week:yyyyMMdd}.sqlite"));
        if (!File.Exists(file)) Copy(db, file);
        foreach (var old in dir.GetFiles("weekly-????????.sqlite").OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(3))
            if (DateTime.TryParseExact(old.Name[7..15], "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out _)) old.Delete();
    }

    public static string[] ListBackups(string folder) =>
        Directory.Exists(BackupFolder(folder))
            ? Directory.GetFiles(BackupFolder(folder), "*.sqlite").OrderByDescending(File.GetLastWriteTimeUtc)
                .Select(p => Path.GetFileName(p)!).ToArray()
            : [];

    private static SqliteConnection OpenActivity(string file, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file, Mode = mode, Pooling = false, DefaultTimeout = 3
        }.ToString());
        try
        {
            db.Open();
            if (mode != SqliteOpenMode.ReadWriteCreate) ValidateActivity(db);
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static void ValidateActivity(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        string Read(string sql)
        {
            cmd.CommandText = sql;
            return cmd.ExecuteScalar()?.ToString() ?? "";
        }
        if (Read("PRAGMA application_id") != "1313822029" || Read("PRAGMA user_version") != "1")
            throw new InvalidDataException("Unrecognized activity database.");
        if (Read("PRAGMA integrity_check") != "ok" ||
            Read("SELECT count(*) FROM sqlite_schema WHERE name NOT LIKE 'sqlite_%'") != "2" ||
            Read("SELECT count(*) FROM sqlite_schema WHERE type='table' AND name IN ('stays','commendations')") != "2" ||
            Read("SELECT group_concat(name) FROM pragma_table_info('stays')") !=
                "session,segment,character,home,territory,world,job,in_duty,start_utc,end_utc,counters,end_reason" ||
            Read("SELECT group_concat(name) FROM pragma_table_info('commendations')") != "character,home,duty_utc,received" ||
            Read("SELECT count(*) FROM stays WHERE json_valid(counters) IS NOT 1") != "0")
            throw new DamagedActivityException();
    }

    private static void Copy(SqliteConnection source, string file)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var target = OpenActivity(temp, SqliteOpenMode.ReadWriteCreate))
            {
                source.BackupDatabase(target);
                // Keep exported snapshots self-contained even when the live database uses WAL.
                using var journal = target.CreateCommand();
                journal.CommandText = "PRAGMA journal_mode=DELETE";
                if (!string.Equals(journal.ExecuteScalar()?.ToString(), "delete", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Could not finalize the activity backup.");
                ValidateActivity(target);
            }
            File.Move(temp, file);
        }
        finally { File.Delete(temp); }
    }

    private sealed class DamagedActivityException : IOException { }

    private static void ReplaceDamaged(SqliteConnection source, string live, string archive)
    {
        var staged = live + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Copy(source, staged);
        var moved = new List<string>();
        try
        {
            // Keep the damaged file and its journals together, outside the restore picker.
            using (File.Open(live, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
            {
                if (!File.Exists(live + suffix)) continue;
                File.Move(live + suffix, archive + suffix);
                moved.Add(suffix);
            }
            File.Replace(staged, live, archive);
        }
        catch
        {
            foreach (var suffix in moved) File.Move(archive + suffix, live + suffix);
            throw;
        }
        finally { File.Delete(staged); }
    }

    public static bool ClearActivity(string folder, (string Name, uint Home)? character)
    {
        var live = Path.Combine(folder, "activity.sqlite");
        if (!File.Exists(live)) return false;
        using var lease = new FileStream(live + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using var db = OpenActivity(live, SqliteOpenMode.ReadWrite);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA secure_delete=ON";
        cmd.ExecuteNonQuery();
        var filter = "";
        if (character is { } target)
        {
            filter = " WHERE character=$name AND home=$home";
            cmd.Parameters.AddWithValue("$name", target.Name);
            cmd.Parameters.AddWithValue("$home", target.Home);
        }
        cmd.CommandText = $"SELECT EXISTS(SELECT 1 FROM stays{filter}) OR EXISTS(SELECT 1 FROM commendations{filter})";
        if (Convert.ToInt64(cmd.ExecuteScalar()) == 0) return false;

        var dir = Directory.CreateDirectory(BackupFolder(folder));
        Copy(db, Path.Combine(dir.FullName, FormattableString.Invariant($"before-clear-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.sqlite")));
        using var transaction = db.BeginTransaction();
        cmd.Transaction = transaction;
        cmd.CommandText = $"DELETE FROM stays{filter}; DELETE FROM commendations{filter}";
        cmd.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }

    public static void Maintain(string folder, string? restore)
    {
        var live = Path.Combine(folder, "activity.sqlite");
        var dir = Directory.CreateDirectory(BackupFolder(folder));
        var suffix = FormattableString.Invariant($"{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.sqlite");
        if (restore == null)
        {
            using var current = OpenActivity(live, SqliteOpenMode.ReadOnly);
            Copy(current, Path.Combine(dir.FullName, "manual-" + suffix));
            return;
        }
        if (!ListBackups(folder).Contains(restore, StringComparer.Ordinal))
            throw new InvalidDataException("Unknown backup.");
        using var source = OpenActivity(Path.Combine(dir.FullName, restore), SqliteOpenMode.ReadOnly);
        using var lease = new FileStream(live + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (!File.Exists(live))
        {
            if (File.Exists(live + "-wal") || File.Exists(live + "-shm") || File.Exists(live + "-journal"))
                throw new IOException("Orphaned activity journals require recovery.");
            Copy(source, live);
            return;
        }
        SqliteConnection currentDb;
        try { currentDb = OpenActivity(live, SqliteOpenMode.ReadWrite); }
        catch (Exception ex) when (ex is DamagedActivityException or SqliteException { SqliteErrorCode: 11 or 26 }
            || ex is InvalidDataException && new FileInfo(live).Length == 0)
        {
            ReplaceDamaged(source, live, Path.Combine(dir.FullName, "damaged-" + suffix + ".bak"));
            return;
        }
        using var destination = currentDb;
        Copy(destination, Path.Combine(dir.FullName, "before-restore-" + suffix));
        source.BackupDatabase(destination);
    }
}
