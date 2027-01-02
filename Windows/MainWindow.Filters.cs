using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;

namespace Noumenon
{
    public partial class MainWindow
    {
        private static readonly string[] PlayerStatusOrder =
            ["Mentor", "Party Member", "Returner", "Sprout", "Trade Mentor"];
        private string[] statusFilterOptions = Array.Empty<string>();
        private (long Version, int Count, Activity Activity, string? Detail, bool IncludeNpcRuns)? statusOptionsKey;

        private IEnumerable<string> GetStatusFilterOptions()
        {
            var key = (config.History.ChangeVersion, config.History.Records.Count, activity, activityDetail, includeNpcRuns);
            if (statusOptionsKey != key)
            {
                statusFilterOptions = PlayerStatusOrder
                    .Concat(config.History.Records.Where(MatchesActivity).SelectMany(record => record.Party)
                        .Select(GetPlayerStatus))
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                statusOptionsKey = key;
            }

            return PlayerStatusOrder.Concat(statusFilterOptions.Concat(selectedPlayerStatuses)
                .Where(status => status != "Unknown")
                .Except(PlayerStatusOrder, StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.Ordinal);
        }

        private static string GetPlayerStatus(PartyMemberSnapshot player) => player.Status switch
        {
            "Battle Mentor" or "PvE Mentor" or "PvP Mentor" or "Mentor" => "Mentor",
            _ => string.IsNullOrWhiteSpace(player.Status) ? "Unknown" : player.Status
        };

        private (long Version, int Count)? rollingDateHistoryKey;
        private DateTime[] rollingDateTimestamps = [];

        private DateTime? RollingDateCutoff(DateTime now) => selectedTimeRange switch
        {
            1 => now.AddDays(-7),
            2 => now.AddDays(-30),
            3 => now.AddDays(-90),
            _ => null
        };

        private int GetRollingDateIndex(DateTime now)
        {
            if (RollingDateCutoff(now) is not { } cutoff)
                return 0;

            var history = config.History;
            var key = (history.ChangeVersion, history.Records.Count);
            if (rollingDateHistoryKey != key)
            {
                rollingDateTimestamps = history.Records.Select(record => record.Timestamp).ToArray();
                Array.Sort(rollingDateTimestamps);
                rollingDateHistoryKey = key;
            }

            // Count timestamps strictly before the cutoff. A duty exactly at the cutoff still qualifies.
            var start = 0;
            var end = rollingDateTimestamps.Length;
            while (start < end)
            {
                var middle = start + (end - start) / 2;
                if (rollingDateTimestamps[middle] < cutoff)
                    start = middle + 1;
                else
                    end = middle;
            }
            return start;
        }

        private IEnumerable<DutyRecord> FilterDutyRecords(DateTime now, bool? completed = true, bool applyPlayerFilters = true)
        {
            return config.History.Records
                .Where(record => !completed.HasValue || record.Completed == completed.Value)
                .Where(record => MatchesDutyFilters(record, now))
                .Where(record => !applyPlayerFilters || MatchesDutyPlayerFilters(record));
        }

        private bool MatchesDutyHistory(DutyRecord record)
        {
            return dutyHistoryFilter is not { } filter || (dutyHistoryFullRunsOnly
                ? DutyTimerWindow.IsFullRunForDuty(record, filter.Name, filter.Id)
                : record.MatchesDuty(filter.Id, filter.Name));
        }

        private static string QueueLabel(DutyRecord record) => record.PremadeCount switch
        {
            0 => "Solo",
            > 0 => "Premade",
            _ => "Unknown"
        };

        private bool MatchesDutyCategoryFilters(DutyRecord record, bool acrossActivities = false) =>
            (acrossActivities || MatchesActivity(record)) &&
            (queueFilter == AllQueues || queueFilter == QueueLabel(record)) && MatchesPartyChoice(record) &&
            (selectedOwnJobs.Count == 0 || selectedOwnJobs.Contains(RecordedJob(record))) &&
            (!favoritesOnly || record.IsFavorite) &&
            (!dutiesWithNotesOnly || config.AnonymousMode || !string.IsNullOrWhiteSpace(record.Note)) &&
            (selectedDutyTypes.Count == 0 || selectedDutyTypes.Contains(ActivityDutyType(record))) &&
            (record.DutyType != "PvP" || selectedPvpModes.Count == 0 || selectedPvpModes.Contains(DutyClassification.Mode(record))) &&
            MatchesGlobalDutySearch(record);

        private bool MatchesDutyFilters(DutyRecord record, DateTime now, bool acrossActivities = false)
        {
            if (!MatchesDutyCategoryFilters(record, acrossActivities))
                return false;
            if (RollingDateCutoff(now) is { } cutoff)
                return record.Timestamp >= cutoff;
            return selectedTimeRange != 4 ||
                (record.Timestamp.Date >= customStartDate.Date && record.Timestamp.Date <= customEndDate.Date);
        }

        private bool MatchesPlayerFilters(PartyMemberSnapshot player)
        {
            return
                MatchesTeammateFilter(player) &&
                (selectedPlayerRaces.Count == 0 ||
                 selectedPlayerRaces.Contains(player.Race)) &&

                (selectedPlayerGenders.Count == 0 ||
                 selectedPlayerGenders.Contains(player.Gender)) &&

                (selectedPlayerStatuses.Count == 0 ||
                 selectedPlayerStatuses.Contains(GetPlayerStatus(player))) &&

                (selectedPlayerJobs.Count == 0 || selectedPlayerJobs.Contains(player.Job)) &&
                (selectedPlayerWorlds.Count == 0 || selectedPlayerWorlds.Contains(player.World)) &&
                (!playersWithNotesOnly || config.AnonymousMode ||
                 !string.IsNullOrWhiteSpace(GetPlayerNote(player.Name, player.World))) &&

                MatchesGlobalPlayerSearch(player);
        }


        private bool MatchesTeammateFilter(PartyMemberSnapshot player) => teammateFilter switch
        {
            OnlyPremades => player.QueuedTogether,
            ExcludePremades => !player.QueuedTogether,
            _ => true
        };

        private bool MatchesDutyPlayerFilters(DutyRecord record)
        {
            bool hasPlayerFilters = teammateFilter == OnlyPremades ||
                selectedPlayerRaces.Count > 0 ||
                selectedPlayerGenders.Count > 0 ||
                selectedPlayerStatuses.Count > 0 ||
                selectedPlayerJobs.Count > 0 ||
                selectedPlayerWorlds.Count > 0 ||
                (playersWithNotesOnly && !config.AnonymousMode) ||
                !string.IsNullOrWhiteSpace(PlayerSearch);

            if (!hasPlayerFilters)
                return true;

            var localPlayerName = localPlayerLabel;

            return record.Party.Any(player =>
                (IncludeSelfInView ||
                 !IsRecordingPlayer(record, player, localPlayerName)) &&
                MatchesPlayerFilters(player));
        }


        private static bool IsRecordingPlayer(
            DutyRecord record, PartyMemberSnapshot player, string? localPlayerName)
        {
            if (string.IsNullOrEmpty(record.RecorderName) ||
                string.IsNullOrEmpty(record.RecorderWorld))
                return player.Name == localPlayerName;

            return player.Name == record.RecorderName &&
                   player.World == record.RecorderWorld;
        }

        private static bool IsValidDate(int year, int month, int day)
        {
            return year >= 1 && year <= 9999 &&
                   month >= 1 && month <= 12 &&
                   day >= 1 &&
                   day <= DateTime.DaysInMonth(year, month);
        }


        private bool MatchesGlobalPlayerSearch(PartyMemberSnapshot player)
        {
            var search = PlayerSearch.Trim();

            if (string.IsNullOrEmpty(search)) return true;
            if (config.AnonymousMode)
                return DisplayPlayerIdentity(player.Name, player.World, player.Job)
                    .Contains(search, StringComparison.OrdinalIgnoreCase);

            var identity = config.History.Players[config.History.Players.Resolve(config, player)];
            return MatchesPlayerLabel(player.Name, player.World, search) ||
                (identity != (player.Name, player.World) && MatchesPlayerLabel(identity.Name, identity.World, search)) ||
                GetPlayerNote(player.Name, player.World).Contains(search, StringComparison.OrdinalIgnoreCase);
        }

        // Name@World also covers a search for only the name or only the world. Runs for every encounter, so avoid allocating.
        private static bool MatchesPlayerLabel(string name, string world, string search)
        {
            Span<char> buffer = stackalloc char[128];
            return buffer.TryWrite($"{name}@{world}", out var length)
                ? ((ReadOnlySpan<char>)buffer[..length]).Contains(search, StringComparison.OrdinalIgnoreCase)
                : $"{name}@{world}".Contains(search, StringComparison.OrdinalIgnoreCase);
        }

        private bool MatchesGlobalDutySearch(DutyRecord record)
        {
            var search = DutySearch.Trim();

            return string.IsNullOrEmpty(search) ||
                record.DutyName.Contains(
                    search,
                    StringComparison.OrdinalIgnoreCase);
        }

    }
}
