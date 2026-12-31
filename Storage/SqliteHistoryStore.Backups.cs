using Microsoft.Data.Sqlite;

namespace Noumenon.Storage;

public sealed partial class SqliteHistoryStore
{
    internal string BackupDirectory => Path.Combine(Path.GetDirectoryName(DatabasePath)!, "backups");

    internal void CreateDailyBackup(DateOnly day)
    {
        const string format = "'history-auto-'yyyy-MM-dd'.sqlite'";
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var path = Path.Combine(BackupDirectory, day.ToString(format, culture));
        if (!File.Exists(path))
        {
            WriteBackup(path);
            TrimUpgradeBackups();
        }

        var expired = Directory.GetFiles(BackupDirectory, "history-auto-*.sqlite")
            .Where(file => DateOnly.TryParseExact(Path.GetFileName(file), format, culture,
                System.Globalization.DateTimeStyles.None, out _))
            .OrderByDescending(file => file, StringComparer.Ordinal)
            .Skip(7);
        foreach (var file in expired)
            File.Delete(file);
    }

    internal static DateTime? UpgradeTimestamp(string file)
    {
        var parts = Path.GetFileNameWithoutExtension(file).Split('-');
        if (parts.Length != 5 || parts[0] != "history" || parts[1] != "before" ||
            !parts[2].StartsWith('v') || !int.TryParse(parts[2].AsSpan(1), out var version) ||
            version is < 7 or > CurrentSchemaVersion || parts[2] != $"v{version}" ||
            !Guid.TryParseExact(parts[4], "N", out _) || Path.GetExtension(file) != ".sqlite")
            return null;

        return DateTime.TryParseExact(parts[3], "yyyyMMdd'T'HHmmssfffffff'Z'",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None,
            out var timestamp) ? timestamp : null;
    }

    private void TrimUpgradeBackups()
    {
        var directory = new DirectoryInfo(BackupDirectory);
        if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;

        var now = DateTime.UtcNow;
        var expired = directory.GetFiles("history-before-v*.sqlite")
            .Where(file => !file.Attributes.HasFlag(FileAttributes.ReparsePoint) && file.Length > 0)
            .Select(file => (File: file, Timestamp: UpgradeTimestamp(file.Name)))
            .Where(entry => entry.Timestamp <= now)
            .OrderByDescending(entry => entry.Timestamp)
            .Skip(5);
        foreach (var entry in expired)
            entry.File.Delete();
    }

    internal string CreateBackup(bool beforeRestore = false)
    {
        var kind = beforeRestore ? "before-restore" : "manual";
        var path = Path.Combine(BackupDirectory, $"history-{kind}-{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}-{Guid.NewGuid():N}.sqlite");
        WriteBackup(path);
        return path;
    }

    private void WriteBackup(string path)
    {
        Directory.CreateDirectory(BackupDirectory);
        var temporaryPath = path + ".tmp";
        try
        {
            using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 5
            }.ToString()))
            using (var backup = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = temporaryPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 5
            }.ToString()))
            {
                source.Open();
                backup.Open();
                source.BackupDatabase(backup);
                using var command = backup.CreateCommand();
                command.CommandText = "PRAGMA journal_mode = DELETE;";
                command.ExecuteNonQuery();
                command.CommandText = "PRAGMA quick_check;";
                if (!Equals(command.ExecuteScalar(), "ok"))
                    throw new InvalidDataException("The history backup failed its integrity check.");
            }
            File.Move(temporaryPath, path);
        }
        catch
        {
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            {
                try { File.Delete(temporaryPath + suffix); }
                catch { }
            }
            throw;
        }
    }

    internal string RestoreAfterLoadFailure(HistoryData restored)
    {
        using var writerLock = new FileStream(DatabasePath + ".lock", FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        var directory = Path.GetDirectoryName(DatabasePath)!;
        var archive = Path.Combine(BackupDirectory, $"failed-load-{Guid.NewGuid():N}");
        Directory.CreateDirectory(archive);
        var stage = Path.Combine(archive, "stage");
        Directory.CreateDirectory(stage);
        var replacement = Path.Combine(stage, "ready.sqlite");
        var moved = new Stack<(string Original, string Saved)>();
        try
        {
            var fresh = new SqliteHistoryStore(Path.Combine(stage, "new.sqlite"));
            fresh.Initialize();
            fresh.SaveHistory(Capture(restored));
            fresh.WriteBackup(replacement);
            var verified = new SqliteHistoryStore(replacement).LoadHistory();
            if (verified.Records.Count != restored.Records.Count || verified.PlayerNotes.Count != restored.PlayerNotes.Count)
                throw new InvalidDataException("The restored history didn't match the preview.");

            var prefix = Path.GetFileNameWithoutExtension(DatabasePath);
            var files = new[] { DatabasePath, DatabasePath + "-wal", DatabasePath + "-shm", DatabasePath + "-journal" }
                .Concat(Directory.GetFiles(directory, prefix + "-recovery-*.json")).ToArray();
            foreach (var file in files)
            {
                if (!File.Exists(file)) continue;
                var saved = Path.Combine(archive, Path.GetFileName(file));
                File.Move(file, saved);
                moved.Push((file, saved));
            }
            File.Move(replacement, DatabasePath);
            return archive;
        }
        catch
        {
            var rollbackFailed = false;
            foreach (var (original, saved) in moved)
            {
                try { File.Move(saved, original); }
                catch { rollbackFailed = true; }
            }
            if (rollbackFailed) throw new IOException($"Could not put all files back. Check {archive} before reloading.");
            throw;
        }
        finally
        {
            try { Directory.Delete(stage, recursive: true); }
            catch { }
        }
    }

    internal static HistoryData ReadBackup(string path)
    {
        var directory = Path.Combine(Path.GetTempPath(), "Noumenon-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var copyPath = Path.Combine(directory, "history.sqlite");
            using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 5
            }.ToString()))
            using (var copy = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = copyPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false
            }.ToString()))
            {
                source.Open();
                var version = ReadInteger(source, null, "PRAGMA user_version;");
                if (ReadInteger(source, null, "PRAGMA application_id;") != ApplicationId ||
                    version is < 6 or > CurrentSchemaVersion)
                    throw new InvalidDataException("Choose a supported Noumenon history backup.");
                copy.Open();
                source.BackupDatabase(copy);
            }

            // Upgrade the temporary copy, leaving the chosen backup untouched.
            var restored = new SqliteHistoryStore(copyPath).LoadHistory();
            if (restored.PendingDuty is { } unfinished)
            {
                if (unfinished.CheckpointUtc is { } checkpoint)
                {
                    var duration = checkpoint - unfinished.Timestamp.ToUniversalTime();
                    unfinished.TimeInDuty = duration < TimeSpan.Zero ? TimeSpan.Zero : duration;
                }
                restored.Records.Add(unfinished);
                unfinished.ClosePull(unfinished.TimeInDuty, DutyTracking.DutyPullOutcome.Interrupted);
                restored.PendingDuty = null;
            }
            return restored;
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch { }
        }
    }
}
