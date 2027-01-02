using System.Text.Json;
using System.Diagnostics;
using Noumenon.DutyTracking;

namespace Noumenon.Storage;

public sealed class HistorySession : IDisposable
{
    private readonly HistoryData data;
    private readonly SqliteHistoryStore store;
    private readonly FileStream writerLock;
    private readonly Action<Exception>? reportError;
    private readonly object gate = new();
    private readonly CancellationTokenSource writeCancellation = new();
    private static readonly TimeSpan ShutdownSaveTimeout = TimeSpan.FromSeconds(5);
    private readonly string? recoveryPath;
    private HistoryWrite? pending;
    private HistoryWrite? pendingDuty;
    private HistoryWrite? lastCapture;
    private HistoryWrite? recoverySnapshot;
    private HistoryWrite? savedRecovery;
    private long savedRecoveryRevision;
    private bool retryFullSave;
    private volatile string? saveWarning;
    internal string? SaveWarning => saveWarning;

    internal bool RetrySave()
    {
        if (saveWarning == null || !Monitor.TryEnter(gate)) return false;
        try
        {
            if (!retryFullSave || running || disposed || shutdownTimedOut ||
                pending != null || pendingDuty != null || recoverySnapshot == null)
                return false;

            // Reuse the writer's latest full snapshot, including any active duty checkpoint.
            pending = recoverySnapshot;
            running = true;
            worker = Task.Run(WritePending);
            return true;
        }
        finally { Monitor.Exit(gate); }
    }
    private bool shutdownTimedOut;
    private HistoryWrite? shutdownSnapshot;
    private Task worker = Task.CompletedTask;
    private bool running;
    private bool disposed;
    private Exception? lastError;

    internal PlayerDirectory Players { get; private set; } = new();
    internal PlayerDutyCounts PlayerDuties { get; private set; } = new();
    public List<DutyRecord> Records => data.Records;
    internal List<PlayerNote> PlayerNotes => data.PlayerNotes;
    internal long ChangeVersion { get; private set; }
    internal long ReplacementVersion { get; private set; }
    public DutyRecord? PendingDuty { get => data.PendingDuty; set => data.PendingDuty = value; }

    public HistorySession(SqliteHistoryStore store, Action<Exception>? reportError = null)
    {
        this.store = store;
        this.reportError = reportError;
        var directory = Path.GetDirectoryName(store.DatabasePath)!;
        var prefix = Path.GetFileNameWithoutExtension(store.DatabasePath) + "-recovery-";
        recoveryPath = Path.Combine(directory, prefix + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            writerLock = new FileStream(store.DatabasePath + ".lock", FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
        {
            throw new IOException("Noumenon history is already open in another game client. Unload Noumenon in that client, then reload it here.", ex);
        }
        try
        {
            data = store.LoadHistory();
            RecoverHistory(Directory.EnumerateFiles(directory, prefix + "*.json").ToArray());
            lastCapture = recoverySnapshot = SqliteHistoryStore.Capture(data);
        }
        catch
        {
            writerLock.Dispose();
            throw;
        }
    }

    private void RecoverHistory(string[] paths)
    {
        var recoveries = paths.Select(ReadRecovery).OrderBy(recovery => recovery.Revision).ToList();
        foreach (var group in recoveries.Where(recovery => recovery.Revision >= store.Revision)
                     .GroupBy(recovery => recovery.Revision))
        {
            if (group.Select(recovery => JsonSerializer.Serialize(SqliteHistoryStore.Capture(recovery.Data)))
                .Distinct(StringComparer.Ordinal).Count() > 1)
                throw new InvalidDataException("Recovery files contain different edits for the same database revision.");
        }

        foreach (var recovery in recoveries)
        {
            if (recovery.Revision == null)
            {
                if (JsonSerializer.Serialize(recovery.Data) != JsonSerializer.Serialize(data))
                    throw new InvalidDataException($"Recovery file {recovery.Path} has no database revision. Its edits need review.");
                store.SaveHistory(SqliteHistoryStore.Capture(data));
            }
            else if (recovery.Revision < store.Revision)
            {
                // Keep older edits available for review without replacing newer history.
                var archivedPath = recovery.Path + ".stale";
                File.Move(recovery.Path, archivedPath, overwrite: false);
                try
                {
                    reportError?.Invoke(new InvalidDataException($"Skipped an older recovery file. A copy is at {archivedPath}."));
                }
                catch
                {
                    // Logging shouldn't prevent history from loading.
                }
                continue;
            }
            else
            {
                if (recovery.Revision != store.Revision)
                    throw new InvalidDataException($"Recovery file {recovery.Path} belongs to a newer database revision.");

                store.SaveHistory(SqliteHistoryStore.Capture(recovery.Data));
                data.Records.Clear();
                data.Records.AddRange(recovery.Data.Records);
                data.PendingDuty = recovery.Data.PendingDuty;
                data.PlayerNotes.Clear();
                data.PlayerNotes.AddRange(recovery.Data.PlayerNotes);
                data.RecordIds.Clear();
                foreach (var (record, id) in recovery.Data.RecordIds)
                    data.RecordIds.Add(record, id);
            }

            File.Delete(recovery.Path);
        }
    }

    private static (string Path, long? Revision, HistoryData Data) ReadRecovery(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        var records = root.GetProperty("Records").Deserialize<List<DutyRecord>>()
            ?? throw new InvalidDataException($"Recovery file {path} has no records array.");
        var pendingDuty = root.GetProperty("PendingDuty").Deserialize<DutyRecord>();
        var recovered = new HistoryData { Records = records, PendingDuty = pendingDuty };
        if (root.TryGetProperty("PlayerNotes", out var notes))
            recovered.PlayerNotes.AddRange(notes.Deserialize<List<PlayerNote>>()
                ?? throw new InvalidDataException($"Recovery file {path} has no player notes array."));
        foreach (var record in records.Concat(pendingDuty == null ? Enumerable.Empty<DutyRecord>() : new[] { pendingDuty }))
        {
            record.Timestamp = record.Timestamp.ToUniversalTime().ToLocalTime();
            record.CheckpointUtc = record.CheckpointUtc?.ToUniversalTime();
        }
        if (!root.TryGetProperty("BaseRevision", out var revision))
            return (path, null, recovered);

        var ids = root.GetProperty("DutyIds").Deserialize<List<string>>()
            ?? throw new InvalidDataException($"Recovery file {path} has no duty IDs.");
        if (ids.Count != records.Count)
            throw new InvalidDataException($"Recovery file {path} has a different number of records and IDs.");
        for (int i = 0; i < records.Count; i++)
            recovered.RecordIds.Add(records[i], ids[i]);
        if (pendingDuty != null)
            recovered.RecordIds.Add(pendingDuty, root.GetProperty("PendingDutyId").GetString()!);
        if (recovered.RecordIds.Values.Any(string.IsNullOrWhiteSpace) ||
            recovered.RecordIds.Values.Distinct(StringComparer.Ordinal).Count() != recovered.RecordIds.Count)
            throw new InvalidDataException($"Recovery file {path} contains missing or duplicate duty IDs.");

        return (path, revision.GetInt64(), recovered);
    }

    public void Save() => QueueSave(null, null);

    // Pass the edited duty. Additions, removals, player notes and the active duty are always captured.
    internal void SaveChange(DutyRecord? changed = null) => QueueSave(lastCapture, changed);

    // For favorites and notes, which don't change who was in a duty or what job they played.
    internal void SaveNote(DutyRecord? changed = null) => QueueSave(lastCapture, changed, playersChanged: false);

    internal void SaveChanges(HashSet<DutyRecord> batch) => QueueSave(lastCapture, null, batch);

    internal long LastHistoryEdit { get; private set; }
    internal void SaveAppendedDuty() => QueueSave(lastCapture, null, playersChanged: false);
    internal void SaveActiveDuty() => QueueSave(lastCapture, null, historyChanged: false);

    private void QueueSave(HistoryWrite? previous, DutyRecord? changed, HashSet<DutyRecord>? batch = null, bool historyChanged = true, bool playersChanged = true)
    {
        lock (gate)
            ObjectDisposedException.ThrowIf(disposed, this);
        var snapshot = SqliteHistoryStore.CaptureChanges(data, previous, changed, batch);
        lastCapture = snapshot;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            // The latest snapshot includes earlier edits, so only keep one queued save.
            if (historyChanged)
            {
                ChangeVersion++;
                if (playersChanged) LastHistoryEdit = ChangeVersion;
            }
            pending = snapshot;
            pendingDuty = null;
            if (!running)
            {
                running = true;
                worker = Task.Run(WritePending);
            }
        }
    }

    public void SavePending()
    {
        lock (gate)
            ObjectDisposedException.ThrowIf(disposed, this);
        var snapshot = SqliteHistoryStore.CapturePending(data);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            pendingDuty = snapshot;
            if (!running)
            {
                running = true;
                worker = Task.Run(WritePending);
            }
        }
    }

    internal string BackupDirectory => store.BackupDirectory;

    internal Task<string> CreateBackupAsync()
    {
        Save();
        Task saving;
        lock (gate) saving = worker;
        return Task.Run(async () =>
        {
            await saving.ConfigureAwait(false);
            lock (gate)
                if (lastError != null || shutdownTimedOut || retryFullSave)
                    throw new IOException("History couldn't be saved before the backup. Check the recovery file and plugin log.", lastError);
            return store.CreateBackup();
        });
    }

    internal string RestoreBackup(HistoryData restored)
    {
        if (PendingDuty != null)
            throw new InvalidOperationException("Finish your current duty before restoring history.");
        if (restored.PendingDuty != null)
            throw new InvalidDataException("The backup's unfinished duty must be kept as an incomplete record.");
        var snapshot = SqliteHistoryStore.Capture(restored);
        Flush();
        var safetyBackup = store.CreateBackup(beforeRestore: true);
        // SaveHistory replaces all rows in one transaction. Memory changes only after it commits.
        store.SaveHistory(snapshot, replaceAll: true);
        data.Records.Clear();
        data.Records.AddRange(restored.Records);
        data.PlayerNotes.Clear();
        data.PlayerNotes.AddRange(restored.PlayerNotes);
        data.RecordIds.Clear();
        foreach (var (record, id) in restored.RecordIds)
            data.RecordIds.Add(record, id);
        lastCapture = recoverySnapshot = snapshot;
        ChangeVersion++;
        Players = new();
        PlayerDuties = new();
        ReplacementVersion++;
        return safetyBackup;
    }

    private DateTime nextBackupCheck;

    private void CheckDailyBackup()
    {
        var now = DateTime.Now;
        if (now < nextBackupCheck) return;
        try
        {
            store.CreateDailyBackup(DateOnly.FromDateTime(now));
            nextBackupCheck = now.Date.AddDays(1);
        }
        catch (Exception ex)
        {
            nextBackupCheck = now.AddMinutes(15);
            try { reportError?.Invoke(new IOException("History saved, but the daily backup failed.", ex)); }
            catch { }
        }
    }

    private void WritePending()
    {
        while (true)
        {
            HistoryWrite snapshot;
            HistoryWrite? full;
            HistoryWrite? active;
            lock (gate)
            {
                if (pending == null && pendingDuty == null)
                {
                    if (shutdownTimedOut)
                        FinishTimedOutWrite();
                    else
                        running = false;
                    return;
                }
                full = pending;
                active = pendingDuty;
                pending = null;
                pendingDuty = null;
            }
            if (full != null)
                recoverySnapshot = full;
            if (active != null)
            {
                // Merge on the worker so the game thread only copies the active duty.
                recoverySnapshot = new HistoryWrite(
                    recoverySnapshot!.Duties.Where(row => !row.Pending).Concat(active.Duties).ToList(),
                    PlayerNotes: recoverySnapshot.PlayerNotes);
            }
            snapshot = full != null || retryFullSave ? recoverySnapshot! : active!;
            try
            {
                store.SaveHistory(snapshot, writeCancellation.Token);
                lock (gate)
                {
                    if (shutdownTimedOut)
                    {
                        FinishTimedOutWrite();
                        return;
                    }
                    if (File.Exists(recoveryPath))
                        File.Delete(recoveryPath!);
                    savedRecovery = null;
                    retryFullSave = false;
                    lastError = null;
                    saveWarning = null;
                }
                if (recoverySnapshot!.Duties.Any(row => !row.Pending) || recoverySnapshot.PlayerNotes?.Count > 0)
                    CheckDailyBackup();
            }
            catch (Exception ex)
            {
                Exception failure;
                lock (gate)
                {
                    if (shutdownTimedOut)
                    {
                        FinishTimedOutWrite();
                        return;
                    }
                    retryFullSave = true;
                    try
                    {
                        // RetrySave requeues the same immutable snapshot. A new edit or checkpoint replaces it.
                        if (!ReferenceEquals(savedRecovery, recoverySnapshot) ||
                            savedRecoveryRevision != store.Revision || !File.Exists(recoveryPath))
                        {
                            savedRecovery = null;
                            WriteRecovery(recoverySnapshot!);
                            savedRecovery = recoverySnapshot;
                            savedRecoveryRevision = store.Revision;
                        }
                        saveWarning = "Duty history couldn't save. A recovery copy was saved. Check /xllog for details. Retrying automatically.";
                        failure = new IOException($"SQLite history was not saved. A recovery copy is at {recoveryPath}.", ex);
                    }
                    catch (Exception backupError)
                    {
                        saveWarning = "Duty history and its recovery copy both failed to save. Keep the game open and check /xllog. Retrying automatically.";
                        failure = new AggregateException("Could not save history or its recovery copy.", ex, backupError);
                    }
                    lastError = failure;
                }
                try { reportError?.Invoke(failure); }
                catch { /* A logging failure must not terminate the history writer. */ }
            }
        }
    }

    private void FinishTimedOutWrite()
    {
        try
        {
            // The transaction has exited, so its final revision is now known.
            WriteRecovery(shutdownSnapshot!);
        }
        catch (Exception ex)
        {
            lastError = ex;
            try { reportError?.Invoke(ex); }
            catch { }
        }
        running = false;
    }

    private void WriteRecovery(HistoryWrite snapshot, bool includeRevision = true)
    {
        var temporaryPath = recoveryPath + ".tmp";
        try
        {
            WriteRecoveryFile(temporaryPath, snapshot, includeRevision);
            File.Move(temporaryPath, recoveryPath!, overwrite: true);
        }
        catch
        {
            try { File.Delete(temporaryPath); }
            catch (Exception) { /* Preserve the original recovery failure. */ }
            throw;
        }
    }

    private void WriteRecoveryFile(string temporaryPath, HistoryWrite snapshot, bool includeRevision)
    {
        using (var stream = File.Create(temporaryPath))
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            if (includeRevision)
                writer.WriteNumber("BaseRevision", store.Revision);
            writer.WritePropertyName("DutyIds");
            JsonSerializer.Serialize(writer, snapshot.Duties.Where(row => !row.Pending).Select(row => row.Id));
            writer.WriteString("PendingDutyId", snapshot.Duties.SingleOrDefault(row => row.Pending)?.Id);
            writer.WritePropertyName("Records");
            writer.WriteStartArray();
            foreach (var row in snapshot.Duties.Where(row => !row.Pending))
                JsonSerializer.Serialize(writer, row.ToRecord());
            writer.WriteEndArray();
            writer.WritePropertyName("PlayerNotes");
            JsonSerializer.Serialize(writer, snapshot.PlayerNotes ?? Array.Empty<PlayerNote>());
            writer.WritePropertyName("PendingDuty");
            var active = snapshot.Duties.SingleOrDefault(row => row.Pending);
            if (active == null)
                writer.WriteNullValue();
            else
                JsonSerializer.Serialize(writer, active.ToRecord());
            writer.WriteEndObject();
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }
    }

    public void Flush()
    {
        Flush(Timeout.InfiniteTimeSpan);
    }

    private void Flush(TimeSpan timeout)
    {
        Save();
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            Task current;
            lock (gate) current = worker;
            try
            {
                if (timeout == Timeout.InfiniteTimeSpan)
                    current.GetAwaiter().GetResult();
                else
                {
                    var remaining = timeout - elapsed.Elapsed;
                    if (remaining <= TimeSpan.Zero)
                        throw new TimeoutException();
                    current.WaitAsync(remaining).GetAwaiter().GetResult();
                }
            }
            catch (TimeoutException ex)
            {
                var snapshot = SqliteHistoryStore.Capture(data);
                try
                {
                    lock (gate)
                    {
                        shutdownTimedOut = true;
                        shutdownSnapshot = snapshot;
                        pending = null;
                        pendingDuty = null;
                        writeCancellation.Cancel();
                        // An in-flight commit may still be finishing at the deadline.
                        WriteRecovery(snapshot, includeRevision: !running);
                    }
                }
                catch (Exception backupError)
                {
                    throw new AggregateException("History save timed out and its recovery copy could not be saved.", ex, backupError);
                }
                throw new TimeoutException($"History save did not finish within {timeout.TotalSeconds:0} seconds. A recovery copy is at {recoveryPath}.", ex);
            }
            lock (gate)
            {
                if (running || pending != null || pendingDuty != null) continue;
                if (lastError != null) throw new IOException("Could not finish saving history. Check the recovery file and plugin log.", lastError);
                return;
            }
        }
    }

    public void Dispose()
    {
        lock (gate) if (disposed) return;
        try { Flush(ShutdownSaveTimeout); }
        finally
        {
            Task finishing;
            lock (gate)
            {
                disposed = true;
                finishing = worker;
            }
            if (finishing.IsCompleted)
                writerLock.Dispose();
            else
            {
                // A timed-out writer still owns history until its final recovery copy is written.
                _ = finishing.ContinueWith(_ => writerLock.Dispose(), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }
}
