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
        if (Read("PRAGMA application_id") != "1313822029" || Read("PRAGMA user_version") != "1" ||
            Read("PRAGMA integrity_check") != "ok" ||
            Read("SELECT count(*) FROM sqlite_schema WHERE name NOT LIKE 'sqlite_%'") != "2" ||
            Read("SELECT count(*) FROM sqlite_schema WHERE type='table' AND name IN ('stays','commendations')") != "2" ||
            Read("SELECT group_concat(name) FROM pragma_table_info('stays')") !=
                "session,segment,character,home,territory,world,job,in_duty,start_utc,end_utc,counters,end_reason" ||
            Read("SELECT group_concat(name) FROM pragma_table_info('commendations')") != "character,home,duty_utc,received" ||
            Read("SELECT count(*) FROM stays WHERE json_valid(counters) IS NOT 1") != "0")
            throw new InvalidDataException("Invalid personal activity database.");
    }

    private static void Copy(SqliteConnection source, string file)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var target = OpenActivity(temp, SqliteOpenMode.ReadWriteCreate))
            {
                source.BackupDatabase(target);
                ValidateActivity(target);
            }
            File.Move(temp, file);
        }
        finally { File.Delete(temp); }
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
        if (!File.Exists(live))
        {
            Copy(source, live);
            return;
        }
        using var destination = OpenActivity(live, SqliteOpenMode.ReadWrite);
        Copy(destination, Path.Combine(dir.FullName, "before-restore-" + suffix));
        source.BackupDatabase(destination);
    }
}
