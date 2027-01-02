using Noumenon.DutyTracking;

namespace Noumenon;

internal sealed class PlayerAnonymizer
{
    private readonly Dictionary<(string Name, string World), int> numbers = new();
    private readonly Dictionary<(string Name, string World), string> jobs = new();
    private readonly Dictionary<(string Name, string World, string Job), (int Count, DateTime Last, int First)> tallies = new();
    private readonly Dictionary<(string Name, string World), string> pendingJobs = new();
    private readonly List<DutyRecord> read = [];
    private int observations;

    internal void Clear()
    {
        numbers.Clear();
        Restart();
    }

    private void Restart()
    {
        jobs.Clear();
        tallies.Clear();
        pendingJobs.Clear();
        read.Clear();
        observations = 0;
    }

    private int Number(string name, string world)
    {
        var key = (name, world);
        if (!numbers.TryGetValue(key, out var number)) numbers.Add(key, number = numbers.Count + 1);
        return number;
    }

    // Finished duties are normally only added at the end, so read just the new ones.
    internal void Refresh(List<DutyRecord> records, DutyRecord? pending, bool edited)
    {
        if (edited || read.Count > records.Count || (read.Count > 0 && !ReferenceEquals(read[^1], records[read.Count - 1]))) Restart();
        for (var i = read.Count; i < records.Count; i++)
        {
            NumberPlayers(records[i]);
            foreach (var player in records[i].Party)
            {
                if (string.IsNullOrWhiteSpace(player.Name) || !IsJobAbbreviation(player.Job)) continue;
                var tally = Add(tallies.GetValueOrDefault((player.Name, player.World, player.Job)), records[i].Timestamp);
                tallies[(player.Name, player.World, player.Job)] = tally;
                var key = (player.Name, player.World);
                if (!jobs.TryGetValue(key, out var best) || best == player.Job || Ahead(tally, tallies[(player.Name, player.World, best)]))
                    jobs[key] = player.Job;
            }
            read.Add(records[i]);
        }

        // The unfinished duty can still change, so it never enters the saved counts.
        pendingJobs.Clear();
        if (pending == null) return;
        NumberPlayers(pending);
        var kept = observations;
        foreach (var players in pending.Party.Where(player => !string.IsNullOrWhiteSpace(player.Name) && IsJobAbbreviation(player.Job))
            .GroupBy(player => (player.Name, player.World)))
        {
            string? best = jobs.GetValueOrDefault(players.Key);
            (int, DateTime, int) bestTally = best == null ? default : tallies[(players.Key.Name, players.Key.World, best)];
            foreach (var job in players.GroupBy(player => player.Job))
            {
                var tally = tallies.GetValueOrDefault((players.Key.Name, players.Key.World, job.Key));
                foreach (var _ in job) tally = Add(tally, pending.Timestamp);
                if (best != null && best != job.Key && !Ahead(tally, bestTally)) continue;
                best = job.Key;
                bestTally = tally;
            }
            pendingJobs[players.Key] = best!;
        }
        observations = kept;
    }

    private (int Count, DateTime Last, int First) Add((int Count, DateTime Last, int First) tally, DateTime time) =>
        (tally.Count + 1, time > tally.Last ? time : tally.Last, tally.Count == 0 ? observations++ : tally.First);

    private static bool Ahead((int Count, DateTime Last, int First) a, (int Count, DateTime Last, int First) b) =>
        a.Count != b.Count ? a.Count > b.Count : a.Last != b.Last ? a.Last > b.Last : a.First < b.First;

    private void NumberPlayers(DutyRecord record)
    {
        foreach (var player in record.Party)
            if (!string.IsNullOrWhiteSpace(player.Name)) Number(player.Name, player.World);
        if (!string.IsNullOrWhiteSpace(record.RecorderName)) Number(record.RecorderName, record.RecorderWorld);
        foreach (var death in record.DeathTimestamps)
            if (!string.IsNullOrWhiteSpace(death.Name)) Number(death.Name, death.World);
    }

    private static bool IsJobAbbreviation(string? job) => job?.Length == 3 && job.All(char.IsAsciiLetterUpper);

    internal string Name(string name, string world, bool useJobs, string? job = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Unknown player";
        var number = Number(name, world);
        if (useJobs)
        {
            job ??= pendingJobs.GetValueOrDefault((name, world)) ?? jobs.GetValueOrDefault((name, world));
            if (IsJobAbbreviation(job)) return $"{job} {number}";
        }
        return $"Player {number}";
    }
}
