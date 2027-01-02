using Noumenon.DutyTracking;

namespace Noumenon;

internal sealed class PlayerAnonymizer
{
    // Indexed by the number PlayerDirectory gives a player, and by a small number for each job.
    private PlayerDirectory directory = new();
    private int[] numbers = [];
    private int[] jobs = [];
    private int labeled;
    private readonly List<string> jobNames = [""];
    private readonly Dictionary<string, int> jobNumbers = new();
    private readonly Dictionary<int, string> pendingJobs = new();
    private readonly List<DutyRecord> read = [];
    private int observations;
    private int jobsRead;

    // Keep a dictionary resize local to a small range of players, even for years of history.
    private readonly List<Dictionary<(int Player, int Job), (int Count, DateTime Last, int First)>?> jobBlocks = new();

    private Dictionary<(int Player, int Job), (int Count, DateTime Last, int First)> JobBlock(int id)
    {
        const int playersPerBlock = 1024;
        int block = id / playersPerBlock;
        while (jobBlocks.Count <= block) jobBlocks.Add(null);
        return jobBlocks[block] ??= new(Math.Min(2 * playersPerBlock, directory.Capacity));
    }

    // A restored history has its own directory and starts its labels again.
    internal void Use(PlayerDirectory players)
    {
        if (ReferenceEquals(directory, players)) return;
        directory = players;
        Array.Clear(numbers);
        labeled = 0;
        Restart();
    }

    private void Restart()
    {
        Array.Clear(jobs);
        jobBlocks.Clear();
        pendingJobs.Clear();
        read.Clear();
        observations = 0;
        jobsRead = 0;
    }

    private int Number(int player)
    {
        if (player >= numbers.Length)
        {
            var size = Math.Max(directory.Capacity, numbers.Length * 2);
            Array.Resize(ref numbers, size);
            Array.Resize(ref jobs, size);
        }
        return numbers[player] != 0 ? numbers[player] : numbers[player] = ++labeled;
    }

    private int JobNumber(string job)
    {
        if (jobNumbers.TryGetValue(job, out var number)) return number;
        if (!IsJobAbbreviation(job)) return 0;
        jobNumbers.Add(job, number = jobNames.Count);
        jobNames.Add(job);
        return number;
    }

    // Finished duties are normally only added at the end, so read just the new ones.
    internal bool Refresh(List<DutyRecord> records, DutyRecord? pending, bool edited, bool useJobs, long? start)
    {
        bool OutOfTime(int completed) => start.HasValue && completed % 32 == 0 &&
            System.Diagnostics.Stopwatch.GetElapsedTime(start.Value).TotalMilliseconds >= 2;

        if (edited || read.Count > records.Count || (read.Count > 0 && !ReferenceEquals(read[^1], records[read.Count - 1]))) Restart();
        for (var i = read.Count; i < records.Count; i++)
        {
            NumberPlayers(records[i]);
            read.Add(records[i]);
            if (OutOfTime(read.Count)) return false;
        }
        pendingJobs.Clear();


        // Numbering stays stable when switching styles. Count jobs only for job labels,
        // catching up with duties added while numbered labels were selected.
        if (!useJobs)
        {
            if (pending != null) NumberPlayers(pending);
            return true;
        }
        for (var i = jobsRead; i < records.Count; i++)
        {
            foreach (var player in records[i].Party)
            {
                if (string.IsNullOrWhiteSpace(player.Name) || player.Job == null) continue;
                var job = JobNumber(player.Job);
                if (job == 0) continue;
                var id = directory.Recorded(player);
                var tallies = JobBlock(id);
                var tally = tallies[(id, job)] = Add(tallies.GetValueOrDefault((id, job)), records[i].Timestamp);
                if (jobs[id] == 0 || (jobs[id] != job && Ahead(tally, tallies[(id, jobs[id])]))) jobs[id] = job;
            }
            jobsRead++;
            if (OutOfTime(jobsRead)) return false;
        }

        // The unfinished duty can still change, so it never enters the saved counts.
        if (pending == null) return true;
        NumberPlayers(pending);
        var kept = observations;
        foreach (var players in pending.Party.Where(player => !string.IsNullOrWhiteSpace(player.Name) && IsJobAbbreviation(player.Job))
            .GroupBy(directory.Recorded))
        {
            var tallies = JobBlock(players.Key);
            var best = jobs[players.Key];
            var bestTally = best == 0 ? default : tallies[(players.Key, best)];
            foreach (var job in players.GroupBy(player => JobNumber(player.Job)))
            {
                var tally = tallies.GetValueOrDefault((players.Key, job.Key));
                foreach (var _ in job) tally = Add(tally, pending.Timestamp);
                if (best != 0 && best != job.Key && !Ahead(tally, bestTally)) continue;
                best = job.Key;
                bestTally = tally;
            }
            pendingJobs[players.Key] = jobNames[best];
        }
        observations = kept;
        return true;
    }

    private (int Count, DateTime Last, int First) Add((int Count, DateTime Last, int First) tally, DateTime time) =>
        (tally.Count + 1, time > tally.Last ? time : tally.Last, tally.Count == 0 ? observations++ : tally.First);

    private static bool Ahead((int Count, DateTime Last, int First) a, (int Count, DateTime Last, int First) b) =>
        a.Count != b.Count ? a.Count > b.Count : a.Last != b.Last ? a.Last > b.Last : a.First < b.First;

    private void NumberPlayers(DutyRecord record)
    {
        foreach (var player in record.Party)
            if (!string.IsNullOrWhiteSpace(player.Name)) Number(directory.Recorded(player));
        if (!string.IsNullOrWhiteSpace(record.RecorderName)) Number(directory.Recorded(record.RecorderName, record.RecorderWorld));
        foreach (var death in record.DeathTimestamps)
            if (!string.IsNullOrWhiteSpace(death.Name)) Number(directory.Recorded(death.Name, death.World));
    }

    private static bool IsJobAbbreviation(string? job) => job?.Length == 3 && job.All(char.IsAsciiLetterUpper);

    internal string Name(string name, string world, bool useJobs, string? job = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Unknown player";
        var player = directory.Recorded(name, world);
        var number = Number(player);
        if (useJobs)
        {
            job ??= pendingJobs.GetValueOrDefault(player) ?? jobNames[jobs[player]];
            if (IsJobAbbreviation(job)) return $"{job} {number}";
        }
        return $"Player {number}";
    }
}
