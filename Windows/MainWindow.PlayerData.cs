using Noumenon.DutyTracking;

namespace Noumenon
{
    public partial class MainWindow
    {
        private PlayerViewData? playerViewData;
        private PeopleViewData? peopleViewData;
        private int[]? statisticsLifetimeCounts;
        private PlayerFilterKey? peopleFilterKey;
        private (bool Unique, int Cutoff) statisticsCounting;
        private long playerViewHistoryVersion = -1;
        private int playerViewRecordCount = -1;
        private int playerViewDateIndex;

        private sealed class PlayerViewData
        {
            public readonly object StatisticsToken = new();
            public readonly HashSet<PlayerStatistic> FailedStatistics = [];
            public required List<DutyRecord> Records { get; init; }
            public required List<PlayerEncounter> Encounters { get; init; }
            public int ExcludedPlayers { get; init; }
            public required PlayerOverview Overview { get; init; }
            public List<PlayerEncounter>? StatisticsEncounters { get; set; }
            public PvpStatistics? PersonalPvpBaseline { get; set; }
            public double? PersonalDeathBaseline { get; set; }
            public List<PersonalJobRow>? PersonalJobs { get; set; }
            public Dictionary<int, List<PartyLineup>>? PartyLineups { get; set; }
            public (int Column, bool Ascending, List<PersonalJobRow> Rows)? PersonalJobsSort { get; set; }
            public readonly Dictionary<Metric, Dictionary<(string Duty, int Role), double>> ComparisonRates = new();
            public readonly Dictionary<(PlayerStatistic, Metric), List<ComparisonRow>> Comparisons = new();
            public readonly Dictionary<PlayerStatistic, MonthlyChart> Monthly = new();
            public readonly Dictionary<PlayerStatistic, PlayerStatisticRow> Averages = new();
            public readonly Dictionary<PlayerStatistic, List<PlayerStatisticRow>> Statistics = new();
            public readonly Dictionary<PlayerStatistic, (int Column, bool Ascending, List<PlayerStatisticRow> Rows)> StatisticsSort = new();
        }

        private sealed record PlayerOverview(
            int UniquePlayers, int TotalEncounters, int DutiesWithPlayers,
            int CurrentDrought, int LongestDrought, int TargetDuties = 0, int RepeatPlayers = 0);

        private enum PlayerStatistic
        {
            Race,
            RaceAndGender,
            Gender,
            Job,
            Status,
            World,
            Datacenter
        }

        private sealed record PlayerStatisticRow(
            string Name, string Detail, int Seen, int? Deaths, double? AverageDeaths)
        {
            public int PveSamples { get; init; }
            public PvpStatistics Pvp { get; init; } = new();
        }

        private Dictionary<string, string>? playerFilterAliases;
        private long playerAliasVersion;

        // Cached keys compare array references. Never mutate an array a view already holds.
        private sealed class Selection<T>
        {
            private T[] previous = [];
            public T[] Snapshot(HashSet<T> selected)
            {
                if (previous.Length == selected.Count)
                {
                    var unchanged = true;
                    foreach (var item in previous)
                        if (!selected.Contains(item)) { unchanged = false; break; }
                    if (unchanged) return previous;
                }
                return previous = selected.ToArray();
            }
        }

        private readonly Selection<PvP.PvpMode> modesKey = new();
        private readonly Selection<string> dutyTypesKey = new(), ownJobsKey = new(), racesKey = new(),
            gendersKey = new(), statusesKey = new(), jobsKey = new(), worldsKey = new();

        private readonly record struct DutyFilterKey(
            Activity Activity, string? Detail, bool IncludeNpcRuns, string[] DutyTypes, PvP.PvpMode[] Modes, string[] OwnJobs,
            string Search, int Period, DateTime Start, DateTime End, bool Favorites, bool Notes,
            string Queue, string? Party, string TargetRace, string TargetGender,
            bool Anonymous, bool UseJobs, bool HideWorlds);

        private DutyFilterKey GetDutyFilterKey() => new(
            activity, activityDetail, includeNpcRuns, dutyTypesKey.Snapshot(selectedDutyTypes), modesKey.Snapshot(selectedPvpModes),
            ownJobsKey.Snapshot(selectedOwnJobs), DutySearch, selectedTimeRange, customStartDate.Date,
            customEndDate.Date, favoritesOnly, dutiesWithNotesOnly, queueFilter, partyFilter, EncounterTargetRace,
            EncounterTargetGender, config.AnonymousMode, config.AnonymousUseJobs, config.AnonymousHideWorlds);

        private readonly record struct PlayerFilterKey(
            DutyFilterKey Duty, long Aliases, string[] Races, string[] Genders, string[] Statuses,
            string[] Jobs, string[] Worlds, string Search, bool Notes, int Minimum, bool Unique,
            string Teammates, int Cutoff, bool IncludeSelf, bool RecentRace, string? Local);

        private PlayerFilterKey GetPlayerViewFilterKey()
        {
            if (!ReferenceEquals(playerFilterAliases, config.PlayerTrackAliases))
            {
                playerFilterAliases = config.PlayerTrackAliases;
                playerAliasVersion++;
            }
            return new(GetDutyFilterKey(), playerAliasVersion, racesKey.Snapshot(selectedPlayerRaces),
                gendersKey.Snapshot(selectedPlayerGenders), statusesKey.Snapshot(selectedPlayerStatuses),
                jobsKey.Snapshot(selectedPlayerJobs), worldsKey.Snapshot(selectedPlayerWorlds), PlayerSearch,
                playersWithNotesOnly, minimumEncounters, uniquePlayers, teammateFilter,
                excludeFrequentPlayers ? excludeAt : 0, IncludeSelfInView, config.UseMostRecentPlayerRace,
                localPlayerLabel);
        }

        private int[] lifetimeEncounters = [];
        private int LifetimeEncounters(int id) => id < lifetimeEncounters.Length ? lifetimeEncounters[id] : 0;
        private (long Version, int Records, long Aliases, string? Local)? lifetimeKey;

        private IEnumerable<int> RefreshLifetimeEncounters()
        {
            if (!excludeFrequentPlayers) yield break;
            var history = config.History;
            var local = localPlayerLabel;
            var key = (history.ChangeVersion, history.Records.Count, playerAliasVersion, local);
            if (lifetimeKey == key) yield break;

            var directory = history.Players;
            var counts = new int[directory.Capacity + 64];
            var lastDuty = new int[counts.Length];
            int scanned = 0;
            foreach (var record in history.Records)
            {
                if (++scanned % 64 == 0) yield return 0;
                foreach (var player in record.Party)
                {
                    if (string.IsNullOrWhiteSpace(player.Name) || IsRecordingPlayer(record, player, local)) continue;
                    var id = directory.Resolve(config, player);
                    Fit(ref counts, id);
                    Fit(ref lastDuty, id);
                    if (lastDuty[id] == scanned) continue;
                    lastDuty[id] = scanned;
                    counts[id]++;
                }
            }
            lifetimeEncounters = counts;
            lifetimeKey = key;
        }

        private bool IsFrequentPlayer(DutyRecord record, PartyMemberSnapshot player, int count) =>
            count >= excludeAt && !IsRecordingPlayer(record, player, lifetimeKey?.Local);

        private bool ExcludedFromStats(DutyRecord record, PartyMemberSnapshot player,
            HashSet<int>? excluded = null, int resolved = 0)
        {
            if (!excludeFrequentPlayers) return false;
            var identity = resolved != 0 ? resolved : config.History.Players.Resolve(config, player);
            if (!IsFrequentPlayer(record, player, LifetimeEncounters(identity))) return false;
            excluded?.Add(identity);
            return true;
        }

        private PeopleViewData GetPeopleViewData() => PreparePeopleView(false)!;

        private PeopleViewData? PreparePeopleView(bool incremental)
        {
            // Count weighting and frequent-player exclusion only affect statistics.
            var filterKey = GetPlayerViewFilterKey() with { Unique = false, Cutoff = 0 };
            var now = DateTime.Now;
            var dateIndex = GetRollingDateIndex(now);
            if (peopleViewData != null &&
                playerViewHistoryVersion == config.History.ChangeVersion &&
                playerViewRecordCount == config.History.Records.Count &&
                peopleFilterKey == filterKey &&
                playerViewDateIndex == dateIndex)
                return peopleViewData;

            var key = (filterKey, dateIndex, config.History.ChangeVersion, config.History.Records.Count);
            selectedPeopleRow = null;
            if (incremental)
            {
                if (!PrepareResults(key, BuildPeopleView(now))) return null;
            }
            else
            {
                foreach (var _ in BuildPeopleView(now)) { }
            }
            statisticsLifetimeCounts = null;
            playerViewData = null;
            peopleFilterKey = filterKey;
            playerViewHistoryVersion = config.History.ChangeVersion;
            playerViewRecordCount = config.History.Records.Count;
            playerViewDateIndex = dateIndex;
            return peopleViewData;
        }

        private PlayerViewData? GetPlayerViewData()
        {
            var people = PreparePeopleView(true);
            if (people == null) return null;
            var counting = (Unique: uniquePlayers, Cutoff: excludeFrequentPlayers ? excludeAt : 0);
            if (playerViewData is { } previous && statisticsCounting.Cutoff == counting.Cutoff)
            {
                if (statisticsCounting == counting) return previous;

                // Only weighting changed. Keep the overview, but give results a fresh token and caches.
                statisticsCounting = counting;
                return playerViewData = new PlayerViewData
                {
                    Records = previous.Records,
                    Encounters = previous.Encounters,
                    ExcludedPlayers = previous.ExcludedPlayers,
                    StatisticsEncounters = previous.StatisticsEncounters,
                    Overview = previous.Overview
                };
            }

            if (!PrepareResults((people.Encounters, counting), BuildStatisticsView(people))) return null;
            statisticsCounting = counting;
            return playerViewData;
        }

        private IEnumerable<int> BuildStatisticsView(PeopleViewData people)
        {
            var records = people.Records;
            var allEncounters = people.Encounters;
            foreach (var step in RefreshLifetimeEncounters()) yield return step;
            var excluded = new HashSet<int>();
            var encounters = excludeFrequentPlayers ? new List<PlayerEncounter>(allEncounters.Count) : allEncounters;
            // Counts follow the shared encounter list and survive cutoff changes only while that list is valid.
            var counts = excludeFrequentPlayers ? statisticsLifetimeCounts : null;
            if (excludeFrequentPlayers && counts == null)
            {
                counts = new int[allEncounters.Count];
                for (var i = 0; i < allEncounters.Count; i++)
                {
                    if (i % 4096 == 4095) yield return 0;
                    counts[i] = LifetimeEncounters(allEncounters[i].Id);
                }
                statisticsLifetimeCounts = counts;
            }
            var orderedRecords = Chronological(records);
            var target = CurrentTarget;
            var matchingDuties = 0;
            DutyRecord? previousDuty = null;
            var targetDuties = new HashSet<DutyRecord>();
            // Each duty adds a player once, so a second encounter is always another duty.
            var seen = new int[config.History.Players.Capacity];
            int uniqueCount = 0, repeatCount = 0;
            for (var i = 0; i < allEncounters.Count; i++)
            {
                if (i % 512 == 511) yield return 0;
                var encounter = allEncounters[i];
                if (counts != null)
                {
                    if (IsFrequentPlayer(encounter.Record, encounter.Player, counts[i]))
                    {
                        excluded.Add(encounter.Id);
                        continue;
                    }
                    encounters.Add(encounter);
                }
                if (!ReferenceEquals(previousDuty, encounter.Record))
                {
                    previousDuty = encounter.Record;
                    matchingDuties++;
                }
                if (target.Matches(encounter.Player.Race, encounter.Player.Gender)) targetDuties.Add(encounter.Record);
                var times = ++seen[encounter.Id];
                if (times == 1) uniqueCount++;
                else if (times == 2) repeatCount++;
            }
            var currentDrought = 0;
            var longestDrought = 0;
            foreach (var record in orderedRecords)
            {
                currentDrought = targetDuties.Contains(record) ? 0 : currentDrought + 1;
                longestDrought = Math.Max(longestDrought, currentDrought);
            }

            playerViewData = new PlayerViewData
            {
                Records = orderedRecords,
                Encounters = encounters,
                ExcludedPlayers = excluded.Count,
                Overview = new PlayerOverview(
                    uniqueCount, encounters.Count, matchingDuties, currentDrought, longestDrought, targetDuties.Count, repeatCount)
            };
        }

        private List<PlayerStatisticRow> GetSortedPlayerStatistics(PlayerViewData data, PlayerStatistic statistic,
            int column, bool ascending)
        {
            if (data.StatisticsSort.TryGetValue(statistic, out var cached) &&
                cached.Column == column && cached.Ascending == ascending)
                return cached.Rows;

            var rows = SortTableRows(data.Statistics[statistic], row => column switch
            {
                0 => row.Name,
                1 => row.Detail,
                2 or 5 => row.Seen,
                3 => row.Deaths,
                4 => row.AverageDeaths,
                >= 6 and <= 23 => PvpTableStatisticValue(row.Pvp, column - 6),
                _ => row.Name
            }, ascending, row => row.Name + " " + row.Detail);
            data.StatisticsSort[statistic] = (column, ascending, rows);
            return rows;
        }

        private static bool KnownStatistic(string value) => !string.IsNullOrWhiteSpace(value) && value != "Unknown";

        private static bool HasStatistic(PartyMemberSnapshot player, PlayerStatistic statistic)
        {
            return statistic switch
            {
                PlayerStatistic.Race => KnownStatistic(player.Race),
                PlayerStatistic.RaceAndGender => KnownStatistic(player.Race) && KnownStatistic(player.Gender),
                PlayerStatistic.Gender => KnownStatistic(player.Gender),
                PlayerStatistic.Job => KnownStatistic(player.Job),
                PlayerStatistic.World or PlayerStatistic.Datacenter => KnownStatistic(player.World),
                _ => true
            };
        }

        private (string, string) StatisticKey(PartyMemberSnapshot player, PlayerStatistic statistic) =>
            statistic switch
            {
                PlayerStatistic.Race => (player.Race, ""),
                PlayerStatistic.RaceAndGender => (player.Race, player.Gender),
                PlayerStatistic.Gender => (player.Gender, ""),
                PlayerStatistic.Job => (player.Job, ""),
                PlayerStatistic.Status => (GetPlayerStatus(player), ""),
                PlayerStatistic.World => (player.World, ""),
                PlayerStatistic.Datacenter => (worldDatacenters.GetValueOrDefault(player.World, "Unknown"), ""),
                _ => throw new ArgumentOutOfRangeException(nameof(statistic))
            };

        private IEnumerable<IGrouping<(string, string), PlayerEncounter>> GroupStatistics(PlayerViewData data, PlayerStatistic statistic)
        {
            data.StatisticsEncounters ??= InOrder(data.Encounters) ? data.Encounters : data.Encounters.OrderBy(encounter => encounter.Record.Timestamp).ToList();
            return data.StatisticsEncounters.Where(e => HasStatistic(e.Player, statistic))
                .GroupBy(e => StatisticKey(e.Player, statistic));
        }

        private static bool InOrder(List<PlayerEncounter> entries)
        {
            for (var i = 1; i < entries.Count; i++)
                if (entries[i].Record.Timestamp < entries[i - 1].Record.Timestamp) return false;
            return true;
        }

        // History is normally saved in order, so sort only when it is not.
        private static List<DutyRecord> Chronological(List<DutyRecord> records)
        {
            for (var i = 1; i < records.Count; i++)
                if (records[i].Timestamp < records[i - 1].Timestamp)
                    return records.OrderBy(record => record.Timestamp).ToList();
            return records;
        }

        private readonly record struct StatInput((string, string) Key, int Identity,
            DateTime Timestamp, int? PveDeaths, int Score);

        // PvP scores are kept as one list of values. An object for each one would all have to be moved by a collection.
        private sealed record StatInputs(List<StatInput> Entries, List<MatchScore> Scores)
        {
            public int Count => Entries.Count;
            public StatInput this[int index] => Entries[index];
            public MatchScore? Score(int index) => Entries[index].PveDeaths == null ? Scores[Entries[index].Score] : null;
        }

        private struct PlayerMean
        {
            private double total;
            public int Count { get; private set; }
            public readonly double? Value => Count > 0 ? total / Count : null;
            public void Add(double? value)
            {
                if (!value.HasValue) return;
                total += value.Value;
                Count++;
            }
        }

        private static PlayerStatisticRow UniqueStatistics((string Name, string Detail) key, StatInputs input, IEnumerable<int> group)
        {
            PlayerMean pve = default, wins = default, damage = default, taken = default,
                healing = default, kills = default, deaths = default, assists = default;
            int players = 0, totalDeaths = 0;
            foreach (var player in group.GroupBy(i => input[i].Identity))
            {
                players++;
                ScoreTotal dealt = default, received = default, healed = default,
                    killed = default, died = default, assisted = default;
                int pveDeaths = 0, runs = 0, victories = 0, matches = 0;
                foreach (var index in player)
                {
                    var encounter = input[index];
                    if (encounter.PveDeaths is int count)
                    {
                        pveDeaths = checked(pveDeaths + count);
                        runs++;
                        continue;
                    }

                    var member = input.Scores[encounter.Score];
                    var minutes = member.Minutes;
                    dealt.Add(member.PvPDamageDealt, minutes);
                    received.Add(member.PvPDamageTaken, minutes);
                    healed.Add(member.PvPHealingDone, minutes);
                    killed.Add(member.PvPKills, minutes);
                    died.Add(member.PvPScoreboardDeaths, minutes);
                    assisted.Add(member.PvPAssists, minutes);
                    if (!PvP.PvpMatchResult.IsValidPlacement(member.Mode, member.PvPPlacement)) continue;
                    matches++;
                    if (member.PvPPlacement == 1) victories++;
                }
                totalDeaths = checked(totalDeaths + pveDeaths);
                if (runs > 0) pve.Add((double)pveDeaths / runs);
                if (matches > 0) wins.Add(100d * victories / matches);
                kills.Add(killed.Rate);
                deaths.Add(died.Rate);
                assists.Add(assisted.Rate);
                damage.Add(dealt.Rate);
                taken.Add(received.Rate);
                healing.Add(healed.Rate);
            }

            return new PlayerStatisticRow(key.Name, key.Detail, players, pve.Count == 0 ? null : totalDeaths, pve.Value)
            {
                PveSamples = pve.Count,
                Pvp = new PvpStatistics
                {
                    Samples = new(damage.Count, kills.Count, assists.Count, wins.Count, healing.Count, deaths.Count),
                    PlayerWinRate = wins.Value, KillsPerMinute = kills.Value, DeathsPerMinute = deaths.Value,
                    AssistsPerMinute = assists.Value, DamagePerMinute = damage.Value,
                    DamageTakenPerMinute = taken.Value, HealingPerMinute = healing.Value
                }
            };
        }

        private sealed record StatisticResult(PlayerStatisticRow Average, List<PlayerStatisticRow> Rows);
        private sealed record PendingStatistic(object Token, PlayerStatistic Kind, Task<StatisticResult> Work, StatInputs? RaceInput = null);
        private PendingStatistic? pendingStatistic;

        private List<PlayerStatisticRow>? GetPlayerStatistics(PlayerViewData data, PlayerStatistic statistic)
        {
            if (pendingStatistic is { Work.IsCompleted: true } pending)
            {
                pendingStatistic = null;
                if (pending.Work.IsCompletedSuccessfully && ReferenceEquals(data.StatisticsToken, pending.Token))
                {
                    data.Averages[pending.Kind] = pending.Work.Result.Average;
                    data.Statistics[pending.Kind] = pending.Work.Result.Rows;
                    // The second Race table needs the same snapshot, including the original gender.
                    if (statistic == PlayerStatistic.Race && pending.RaceInput is { } raceInput &&
                        pending.Work.Result.Rows.Count > 0)
                        pendingStatistic = StartStatistic(data.StatisticsToken, PlayerStatistic.RaceAndGender, raceInput, uniquePlayers);
                }
                else if (pending.Work.Exception is { } error)
                {
                    WorldLog?.Warning(error, "Could not calculate player statistics.");
                    if (ReferenceEquals(data.StatisticsToken, pending.Token)) data.FailedStatistics.Add(pending.Kind);
                }
            }
            if (data.Statistics.TryGetValue(statistic, out var cached)) return cached;
            if (pendingStatistic != null || data.FailedStatistics.Contains(statistic)) return null;

            if (!PrepareResults((data.StatisticsToken, statistic), PrepareStatisticInput(data, statistic))) return null;
            return data.Statistics.GetValueOrDefault(statistic);
        }

        private IEnumerable<int> PrepareStatisticInput(PlayerViewData data, PlayerStatistic statistic)
        {
            var unique = uniquePlayers;
            var source = data.Encounters;
            int capacity = 0;
            for (int i = 0; i < data.Records.Count && capacity < source.Count; i++)
            {
                if (i % 1024 == 1023) yield return 0;
                var record = data.Records[i];
                if (record.DutyType == "PvP") capacity += record.Party.Count;
            }
            var scores = new List<MatchScore>(Math.Min(source.Count, capacity));
            yield return 0;
            var input = new StatInputs(new(source.Count), scores);
            for (var i = 0; i < source.Count; i++)
            {
                if (i % 512 == 511) yield return 0;
                var e = source[i];
                if (!HasStatistic(e.Player, statistic)) continue;
                var score = CopyMatchScore(e);
                var key = StatisticKey(e.Player, statistic == PlayerStatistic.Race ? PlayerStatistic.RaceAndGender : statistic);
                input.Entries.Add(new(key, unique ? PlayerId(e) : 0,
                    e.Record.Timestamp, score == null ? e.Player.DeathCount : null, input.Scores.Count));
                if (score is { } result) input.Scores.Add(result);
            }

            // The worker only sees copied values. Never wait for it in Draw.
            if (input.Count >= 1000)
            {
                pendingStatistic = StartStatistic(data.StatisticsToken, statistic, input, unique);
                yield break;
            }
            var calculated = CalculateStatistics(input, statistic, unique);
            data.Averages[statistic] = calculated.Average;
            data.Statistics[statistic] = calculated.Rows;
        }

        private static PendingStatistic StartStatistic(object token, PlayerStatistic statistic, StatInputs input, bool unique) =>
            new(token, statistic, Task.Run(() => CalculateStatistics(input, statistic, unique)),
                statistic == PlayerStatistic.Race ? input : null);

        private static StatisticResult CalculateStatistics(StatInputs input, PlayerStatistic statistic, bool unique)
        {
            PlayerStatisticRow Stats((string, string) key, IEnumerable<int> group) => unique
                ? UniqueStatistics(key, input, group)
                : new PlayerStatisticRow(key.Item1, key.Item2, group.Count(),
                    TotalKnownDeaths(group.Select(i => input[i].PveDeaths)), group.Average(i => input[i].PveDeaths))
                {
                    PveSamples = group.Count(i => input[i].PveDeaths.HasValue),
                    Pvp = SummarizeScores(group.Select(input.Score), countSamples: true)
                };

            // Sort and group indices so each copied encounter is stored only once.
            var source = Enumerable.Range(0, input.Count);
            if (statistic == PlayerStatistic.RaceAndGender)
                source = source.Where(i => KnownStatistic(input[i].Key.Item2));
            // Preserve stable tie order for imported history without sorting normal chronological input.
            for (int i = 1; i < input.Count; i++)
            {
                if (input[i].Timestamp >= input[i - 1].Timestamp) continue;
                source = source.OrderBy(index => input[index].Timestamp);
                break;
            }
            var groups = source.GroupBy(i => statistic == PlayerStatistic.Race ? (input[i].Key.Item1, "") : input[i].Key).ToList();
            var rows = groups.Select(group => Stats(group.Key, group));
            var combined = new List<int>(groups.Sum(group => group.Count()));
            foreach (var group in groups) combined.AddRange(group);
            var average = Stats(("", ""), combined);
            var result = statistic is PlayerStatistic.Status or PlayerStatistic.World or PlayerStatistic.Datacenter
                ? rows.OrderByDescending(row => row.Seen).ToList()
                : rows.OrderBy(row => row.Name).ThenBy(row => row.Detail).ToList();
            return new(average, result);
        }
    }
}
