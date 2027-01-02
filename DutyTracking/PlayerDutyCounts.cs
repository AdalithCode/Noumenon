namespace Noumenon.DutyTracking;

// How many finished duties each player appears in. A new duty only adds its own players, so checking someone
// after a duty never reads the whole history again. UI thread only. Kept in memory and never saved.
internal sealed class PlayerDutyCounts
{
    private int[] counts = [];
    private int[] lastRecord = [];
    private int read;
    private DateTime latest;
    private long version = -1;
    private Dictionary<string, string>? aliases;

    // Leave out duties at or after a time to ignore the duty that is still being played.
    internal int Get(Configuration config, string name, string world, DateTime? before = null)
    {
        Refresh(config);
        var id = config.History.Players.Find(config, name, world);
        if (id >= counts.Length || counts[id] == 0) return 0;
        var count = counts[id];
        if (before is { } time && latest >= time)
            foreach (var record in config.History.Records)
                if (record.Timestamp >= time && record.Party.Any(player => config.History.Players.Resolve(config, player) == id)) count--;
        return count;
    }

    internal void Refresh(Configuration config)
    {
        var history = config.History;
        var records = history.Records;
        if (version == history.ChangeVersion && read == records.Count && ReferenceEquals(aliases, config.PlayerTrackAliases)) return;
        if (history.LastHistoryEdit > version || read > records.Count || !ReferenceEquals(aliases, config.PlayerTrackAliases))
        {
            Array.Clear(counts);
            Array.Clear(lastRecord);
            read = 0;
            latest = default;
        }
        while (read < records.Count)
        {
            var record = records[read++];
            if (record.Timestamp > latest) latest = record.Timestamp;
            foreach (var player in record.Party)
            {
                var id = history.Players.Resolve(config, player);
                if (id >= counts.Length)
                {
                    var size = Math.Max(history.Players.Capacity, counts.Length * 2);
                    Array.Resize(ref counts, size);
                    Array.Resize(ref lastRecord, size);
                }
                // A player listed twice in one duty still counts once.
                if (lastRecord[id] == read) continue;
                lastRecord[id] = read;
                counts[id]++;
            }
        }
        version = history.ChangeVersion;
        aliases = config.PlayerTrackAliases;
    }
}
