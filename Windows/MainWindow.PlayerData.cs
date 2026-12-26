using Noumenon.DutyTracking;
using System.Text.Json;

namespace Noumenon
{
    public partial class MainWindow
    {
        private PlayerViewData? playerViewData;
        private string? playerViewFilterKey;
        private long playerViewHistoryVersion = -1;
        private int playerViewRecordCount = -1;
        private int playerViewDateIndex;

        private sealed class PlayerViewData
        {
            public required List<DutyRecord> Records { get; init; }
            public required List<PlayerEncounter> Encounters { get; init; }
            public int ExcludedPlayers { get; init; }
            public required PlayerOverview Overview { get; init; }
            public List<PeopleTableRow>? People { get; set; }
            public (int Column, int Direction)? PeopleSort { get; set; }
            public int MatchingPeople { get; set; }
            public int RepeatPlayers { get; set; }
            public List<PlayerEncounter>? StatisticsEncounters { get; set; }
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

        private string GetPlayerViewFilterKey()
        {
            if (!ReferenceEquals(playerFilterAliases, config.PlayerTrackAliases))
            {
                playerFilterAliases = config.PlayerTrackAliases;
                playerAliasVersion++;
            }
            return JsonSerializer.Serialize(new
            {
                playerAliasVersion, activity, activityDetail,
                DutyTypes = selectedDutyTypes.Order(StringComparer.Ordinal),
                PvpModes = selectedPvpModes.Order(),
                Races = selectedPlayerRaces.Order(StringComparer.Ordinal),
                Genders = selectedPlayerGenders.Order(StringComparer.Ordinal),
                Statuses = selectedPlayerStatuses.Order(StringComparer.Ordinal),
                Jobs = selectedPlayerJobs.Order(StringComparer.Ordinal),
                OwnJobs = selectedOwnJobs.Order(StringComparer.Ordinal),
                Worlds = selectedPlayerWorlds.Order(StringComparer.Ordinal),
                DutySearch = globalDutySearchText.Trim(),
                PlayerSearch = globalPlayerSearchText.Trim(),
                playersWithNotesOnly,
                selectedTimeRange,
                favoritesOnly,
                dutiesWithNotesOnly,
                StartDate = customStartDate.Date,
                EndDate = customEndDate.Date,
                minimumEncounters,
                uniquePlayers, queueFilter, partyFilter, teammateFilter,
                cutoff = excludeFrequentPlayers ? excludeAt : 0,
                config.IncludeSelfInStatistics,
                config.UseMostRecentPlayerRace,
                config.AnonymousMode,
                config.AnonymousUseJobs,
                config.AnonymousHideWorlds,
                EncounterTargetRace,
                EncounterTargetGender,
                LocalPlayer = objectTable.LocalPlayer?.Name.TextValue
            });
        }

        private readonly Dictionary<(string Name, string World), int> lifetimeEncounters = new();
        private (long Version, int Records, long Aliases, string? Local)? lifetimeKey;

        private void RefreshLifetimeEncounters()
        {
            if (!excludeFrequentPlayers) return;
            var history = config.History;
            var local = objectTable.LocalPlayer?.Name.TextValue;
            var key = (history.ChangeVersion, history.Records.Count, playerAliasVersion, local);
            if (lifetimeKey == key) return;

            lifetimeEncounters.Clear();
            var seen = new HashSet<(string, string)>();
            foreach (var record in history.Records)
            {
                seen.Clear();
                foreach (var player in record.Party)
                {
                    if (string.IsNullOrWhiteSpace(player.Name) || IsRecordingPlayer(record, player, local)) continue;
                    var identity = PlayerIdentityLinks.Resolve(config, player.Name, player.World);
                    if (seen.Add(identity))
                        lifetimeEncounters[identity] = lifetimeEncounters.GetValueOrDefault(identity) + 1;
                }
            }
            lifetimeKey = key;
        }

        private bool ExcludedFromStats(DutyRecord record, PartyMemberSnapshot player,
            HashSet<(string, string)>? excluded = null)
        {
            if (!excludeFrequentPlayers) return false;
            var identity = PlayerIdentityLinks.Resolve(config, player.Name, player.World);
            if (lifetimeEncounters.GetValueOrDefault(identity) < excludeAt ||
                IsRecordingPlayer(record, player, lifetimeKey?.Local)) return false;
            excluded?.Add(identity);
            return true;
        }

        private PlayerViewData GetPlayerViewData()
        {
            var filterKey = GetPlayerViewFilterKey();
            var now = DateTime.Now;
            var dateIndex = GetRollingDateIndex(now);
            if (playerViewData != null &&
                playerViewHistoryVersion == config.History.ChangeVersion &&
                playerViewRecordCount == config.History.Records.Count &&
                playerViewFilterKey == filterKey &&
                playerViewDateIndex == dateIndex)
                return playerViewData;

            var records = FilterDutyRecords(now, applyPlayerFilters: false).ToList();
            var allEncounters = GetMatchingPlayerEncounters(records);
            RefreshLifetimeEncounters();
            var excluded = new HashSet<(string, string)>();
            var encounters = excludeFrequentPlayers
                ? allEncounters.Where(e => !ExcludedFromStats(e.Record, e.Player, excluded)).ToList()
                : allEncounters;
            var orderedRecords = records.OrderBy(record => record.Timestamp).ToList();
            var matchingDuties = new HashSet<DutyRecord>();
            var targetDuties = new HashSet<DutyRecord>();
            var firstDuty = new Dictionary<(string, string), DutyRecord?>();
            var repeatCount = 0;
            foreach (var encounter in encounters)
            {
                matchingDuties.Add(encounter.Record);
                if (MatchesEncounterTarget(encounter.Player)) targetDuties.Add(encounter.Record);
                var key = PlayerIdentityLinks.Resolve(config, encounter.Player.Name, encounter.Player.World);
                if (!firstDuty.TryGetValue(key, out var first))
                    firstDuty[key] = encounter.Record;
                else if (first != null && first != encounter.Record)
                {
                    repeatCount++;
                    firstDuty[key] = null;
                }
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
                Encounters = allEncounters,
                ExcludedPlayers = excluded.Count,
                StatisticsEncounters = excludeFrequentPlayers ? encounters.OrderBy(e => e.Record.Timestamp).ToList() : null,
                Overview = new PlayerOverview(
                    firstDuty.Count, encounters.Count, matchingDuties.Count, currentDrought, longestDrought, targetDuties.Count, repeatCount)
            };
            selectedPeopleRow = null;
            playerViewFilterKey = filterKey;
            playerViewHistoryVersion = config.History.ChangeVersion;
            playerViewRecordCount = config.History.Records.Count;
            playerViewDateIndex = dateIndex;
            return playerViewData;
        }

        private List<PlayerStatisticRow> GetSortedPlayerStatistics(PlayerViewData data, PlayerStatistic statistic,
            int column, bool ascending)
        {
            if (data.StatisticsSort.TryGetValue(statistic, out var cached) &&
                cached.Column == column && cached.Ascending == ascending)
                return cached.Rows;

            var rows = SortTableRows(GetPlayerStatistics(data, statistic), row => column switch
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

        private IEnumerable<IGrouping<(string, string), PlayerEncounter>> GroupStatistics(PlayerViewData data, PlayerStatistic statistic)
        {
            static bool Known(string value) => !string.IsNullOrWhiteSpace(value) && value != "Unknown";

            data.StatisticsEncounters ??= data.Encounters.OrderBy(encounter => encounter.Record.Timestamp).ToList();
            var encounters = data.StatisticsEncounters
                .Where(encounter => statistic switch
                {
                    PlayerStatistic.Race => Known(encounter.Player.Race),
                    PlayerStatistic.RaceAndGender => Known(encounter.Player.Race) && Known(encounter.Player.Gender),
                    PlayerStatistic.Gender => Known(encounter.Player.Gender),
                    PlayerStatistic.Job => Known(encounter.Player.Job),
                    PlayerStatistic.World or PlayerStatistic.Datacenter => Known(encounter.Player.World),
                    _ => true
                });

            return encounters.GroupBy(encounter =>
            {
                var player = encounter.Player;
                return statistic switch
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
            });
        }

        private (string Name, string World) StatisticsIdentity(PlayerEncounter encounter) =>
            PlayerIdentityLinks.Resolve(config, encounter.Player.Name, encounter.Player.World);

        private static int? PveDeaths(PlayerEncounter e) =>
            e.Record.DutyType == "PvP" ? null : e.Player.DeathCount;

        private PlayerStatisticRow UniqueStatistics((string Name, string Detail) key, IEnumerable<PlayerEncounter> group)
        {
            var players = group.GroupBy(StatisticsIdentity).ToList();
            var deaths = players.Average(player => player.Average(PveDeaths));
            var pvp = players.Where(player => player.Any(e => e.Record.DutyType == "PvP"))
                .Select(player => BuildPvpStatistics(player)).ToList();
            return new PlayerStatisticRow(key.Name, key.Detail, players.Count,
                TotalKnownDeaths(group.Select(PveDeaths)), deaths)
            {
                PveSamples = players.Count(p => p.Any(e => PveDeaths(e).HasValue)),
                Pvp = new PvpStatistics
                {
                    Samples = PvpSampleCounts.ForPlayers(pvp),
                    PlayerWinRate = pvp.Average(p => p.WinRate),
                    KillsPerMinute = pvp.Average(p => p.KillsPerMinute),
                    DeathsPerMinute = pvp.Average(p => p.DeathsPerMinute),
                    AssistsPerMinute = pvp.Average(p => p.AssistsPerMinute),
                    DamagePerMinute = pvp.Average(p => p.DamagePerMinute),
                    DamageTakenPerMinute = pvp.Average(p => p.DamageTakenPerMinute),
                    HealingPerMinute = pvp.Average(p => p.HealingPerMinute)
                }
            };
        }

        private List<PlayerStatisticRow> GetPlayerStatistics(PlayerViewData data, PlayerStatistic statistic)
        {
            if (data.Statistics.TryGetValue(statistic, out var cached))
                return cached;

            PlayerStatisticRow Stats((string, string) key, IEnumerable<PlayerEncounter> group) => uniquePlayers
                ? UniqueStatistics(key, group)
                : new PlayerStatisticRow(key.Item1, key.Item2, group.Count(),
                    TotalKnownDeaths(group.Select(PveDeaths)), group.Average(PveDeaths))
                {
                    PveSamples = group.Count(e => PveDeaths(e).HasValue),
                    Pvp = BuildPvpStatistics(group, countSamples: true)
                };

            var groups = GroupStatistics(data, statistic).ToList();
            var rows = groups.Select(group => Stats(group.Key, group));
            data.Averages[statistic] = Stats(("", ""), groups.SelectMany(group => group).ToList());

            var result = statistic is PlayerStatistic.Status or PlayerStatistic.World or PlayerStatistic.Datacenter
                ? rows.OrderByDescending(row => row.Seen).ToList()
                : rows.OrderBy(row => row.Name).ThenBy(row => row.Detail).ToList();
            data.Statistics.Add(statistic, result);
            return result;
        }
    }
}
