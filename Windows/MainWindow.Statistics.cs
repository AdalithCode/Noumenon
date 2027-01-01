
using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using System.Numerics;

namespace Noumenon
{
    public partial class MainWindow
    {
        private static readonly string[] PlayerViews = ["Table", "Compare", "Over Time"];
        private static readonly string[] GenderViews = ["Table", "Compare"];
        private string? statisticsCategory;
        private static readonly string[] StatisticsCategories =
            ["Overview", "Your Jobs", "Party Composition", "Race", "Gender", "Job", "Status", "Home world", "Datacenter"];

        private static readonly string[] PvpStatisticsCategories =
            StatisticsCategories.Where(name => name != "Party Composition").ToArray();

        private static string FormatDutyCount(int count) => count == 1 ? "1 duty" : $"{count:N0} duties";

        private void DrawExcludedCount(int count)
        {
            if (excludeFrequentPlayers)
                ImGui.TextWrapped($"{count:N0} matching {(count == 1 ? "player" : "players")} excluded · {excludeAt}+ lifetime encounters");
        }

        private void DrawStatisticsTab()
        {
            var data = GetPlayerViewData();
            if (data == null) return;
            try
            {
                if (!ImGui.BeginChild("StatisticsContent", Vector2.Zero, false)) return;
                DrawExcludedCount(data.ExcludedPlayers);
                if (data.Records.Count == 0)
                {
                    var jobs = statisticsCategory == "Your Jobs";
                    DrawSectionHeading(jobs ? "Your Jobs" : "Statistics");
                    DrawColumnsButton(jobs ? "Your Jobs" : "Statistics");
                    DrawEmptyHistory(true);
                    return;
                }
                var overview = data.Overview;
                DrawDashboardCards("Statistics",
                [
                    new("Unique players", overview.UniquePlayers.ToString("N0")),
                    new("Encounters", overview.TotalEncounters.ToString("N0")),
                    new("Duties with players", overview.DutiesWithPlayers.ToString("N0")),
                    new("Current drought", FormatDutyCount(overview.CurrentDrought), $"Duties since the last {EncounterTargetLabel} encounter, using your filters.")
                ]);
                ImGui.Spacing();
                statisticsCategory = DrawCategoryPage("Statistics", PvpOnly ? PvpStatisticsCategories : StatisticsCategories, statisticsCategory, title =>
                {
                    switch (title)
                    {
                        case "Overview": DrawPlayerDroughtStatistics(data); break;
                        case "Your Jobs": DrawPersonalJobStatistics(data); break;
                        case "Party Composition": DrawPartyComposition(data); break;
                        case "Race": DrawRaceStatistics(data); break;
                        case "Gender": DrawPlayerStatisticTable(data, PlayerStatistic.Gender); break;
                        case "Job": DrawPlayerStatisticTable(data, PlayerStatistic.Job); break;
                        case "Status": DrawPlayerStatisticTable(data, PlayerStatistic.Status); break;
                        case "Home world": DrawPlayerStatisticTable(data, PlayerStatistic.World); break;
                        case "Datacenter": DrawPlayerStatisticTable(data, PlayerStatistic.Datacenter); break;
                    }
                });
            }
            finally { ImGui.EndChild(); }
        }

        private void DrawPlayerDroughtStatistics(PlayerViewData data)
        {
            var overview = data.Overview;
            DrawSectionHeading("People You Met");
            ImGui.Spacing();
            if (overview.UniquePlayers == 0)
            {
                DrawEmptyResults("No matching players", "Check the player filters and who you’re counting.");
                return;
            }
            ImGui.TextWrapped($"{overview.UniquePlayers - overview.RepeatPlayers:N0} seen once  ·  {overview.RepeatPlayers:N0} seen in multiple duties");
            DrawShareBar(overview.RepeatPlayers, overview.UniquePlayers, "Repeat players");
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            DrawSectionHeading("Encounter Target");
            ImGui.TextWrapped($"Duties with {EncounterTargetLabel}");
            DrawShareBar(overview.TargetDuties, data.Records.Count, $"{overview.TargetDuties:N0} of {data.Records.Count:N0}");
            ImGui.Spacing();
            ImGui.TextWrapped($"Longest drought: {FormatDutyCount(overview.LongestDrought)}");
        }


        private static int? EffectiveDeaths(
            DutyRecord record,
            PartyMemberSnapshot player)
        {
            return record.DutyType == "PvP"
                ? player.PvPScoreboardDeaths
                : player.DeathCount;
        }

        private static int? TotalKnownDeaths(IEnumerable<int?> counts)
        {
            var known = counts.Where(count => count.HasValue).ToList();
            return known.Count == 0 ? null : known.Sum(count => count.GetValueOrDefault());
        }

        internal Dalamud.Plugin.Services.IDataManager? GameData { get; set; }
        private readonly Dictionary<string, uint> partyJobIcons = new();
        private sealed record PartyLineup(string[] Jobs, int Runs);
        private int preferredPartySize = 4;

        private Dictionary<int, List<PartyLineup>> BuildPartyLineups(PlayerViewData data)
        {
            var localName = objectTable.LocalPlayer?.Name.TextValue;
            return data.Records
                .Where(run => run.DutyType is not ("PvP" or "Alliance Raids") && MatchesDutyPlayerFilters(run))
                .Select(run => (Run: run, Party: run.Party.Any(player => player.InPartyLineup.HasValue)
                    ? run.Party.Where(player => player.InPartyLineup == true).ToList() : run.Party))
                .Where(entry => entry.Party.Count is 4 or 8 &&
                    entry.Party.Any(player => IsRecordingPlayer(entry.Run, player, localName)) &&
                    entry.Party.All(player => !string.IsNullOrWhiteSpace(player.Job) && player.Job != "Unknown"))
                .GroupBy(entry => entry.Party.Count)
                .ToDictionary(size => size.Key, size => size
                    .GroupBy(run => string.Join(" ", run.Party.Select(player => player.Job)
                        .OrderBy(JobCatalog.RoleOrder).ThenBy(job => job, StringComparer.Ordinal)))
                    .OrderByDescending(group => group.Count()).ThenBy(group => group.Key)
                    .Select(group => new PartyLineup(group.Key.Split(' '), group.Count())).ToList());
        }

        private void DrawPartyComposition(PlayerViewData data)
        {
            DrawSectionHeading("Party Composition");
            var groups = data.PartyLineups ??= BuildPartyLineups(data);
            if (groups.Count == 0)
            {
                DrawEmptyResults("No complete party lineups", "This view needs a 4- or 8-player PvE party with every job recorded.");
                return;
            }
            if (partyJobIcons.Count == 0 && GameData != null)
            {
                foreach (var job in GameData.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>())
                    if (job.RowId > 0) partyJobIcons.TryAdd(job.Abbreviation.ExtractText(), 62000u + job.RowId);
            }
            var size = groups.ContainsKey(preferredPartySize) ? preferredPartySize : groups.Keys.First();
            foreach (var option in new[] { 4, 8 })
            {
                if (option == 8) ImGui.SameLine();
                ImGui.BeginDisabled(!groups.ContainsKey(option));
                if (ImGui.RadioButton($"{option} players", size == option)) preferredPartySize = size = option;
                ImGui.EndDisabled();
            }
            var rows = groups[size];
            var total = rows.Sum(row => row.Runs);
            ImGui.TextWrapped($"{total:N0} completed {(total == 1 ? "run" : "runs")}  ·  {rows.Count:N0} recorded {(rows.Count == 1 ? "lineup" : "lineups")}  ·  Includes your job");
            ImGui.Spacing();
            if (!BeginStyledTable("PartyComposition", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
            try
            {
                ImGui.TableSetupColumn("Most common lineups", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Runs", ImGuiTableColumnFlags.WidthFixed);
                ImGui.TableSetupColumn("Share", ImGuiTableColumnFlags.WidthFixed);
                ImGui.TableHeadersRow();
                foreach (var row in rows.Take(10))
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    var iconSize = ImGui.GetTextLineHeight() * 1.35f;
                    var showLabels = ImGui.GetContentRegionAvail().X >= size * (iconSize + ImGui.CalcTextSize("WHM").X + 14);
                    for (var i = 0; i < size; i++)
                    {
                        if (i > 0) ImGui.SameLine();
                        var job = row.Jobs[i];
                        var icon = partyJobIcons.TryGetValue(job, out var id) ? PartyTextures?.GetFromGameIcon(id).GetWrapOrDefault() : null;
                        if (icon != null)
                        {
                            ImGui.Image(icon.Handle, new Vector2(iconSize));
                            if (ImGui.IsItemHovered()) ImGui.SetTooltip(job);
                            if (!showLabels) continue;
                            ImGui.SameLine(0, 2);
                        }
                        ImGui.TextUnformatted(job);
                    }
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.Runs.ToString("N0"));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{(double)row.Runs / total:0.#%}");
                }
            }
            finally { EndStyledTable(); }
        }

        private void DrawRaceStatistics(PlayerViewData data)
        {
            DrawPlayerStatisticTable(data, PlayerStatistic.Race);
            if (statisticsOverTime || showComparison || !data.Statistics.TryGetValue(PlayerStatistic.Race, out var races) || races.Count == 0) return;
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            ImGui.PushID("RaceAndGender");
            try { DrawPlayerStatisticTable(data, PlayerStatistic.RaceAndGender); }
            finally { ImGui.PopID(); }
        }

        private void DrawPlayerStatisticTable(PlayerViewData data, PlayerStatistic statistic)
        {
            var (title, label, tableId) = statistic switch
            {
                PlayerStatistic.Race => ("Players by race", "Race", "raceStats"),
                PlayerStatistic.RaceAndGender => ("Players by race and gender", "Race", "raceGenderStats"),
                PlayerStatistic.Gender => ("Players by gender", "Gender", "genderStats"),
                PlayerStatistic.Job => ("Players by job", "Job", "jobStats"),
                PlayerStatistic.Status => ("Players by status", "Status", "statsStatusDistribution"),
                PlayerStatistic.World => ("Players by home world", "World", "statsWorldDistribution"),
                PlayerStatistic.Datacenter => ("Players by datacenter", "Datacenter", "statsDatacenterDistribution"),
                _ => throw new ArgumentOutOfRangeException(nameof(statistic))
            };
            DrawSectionHeading(uniquePlayers ? title + " · Unique players" : title);
            if (!showComparison &&
                (!statisticsOverTime || statistic == PlayerStatistic.Gender))
                DrawColumnsButton("Statistics");
            ImGui.Spacing();
            if (statistic != PlayerStatistic.RaceAndGender)
            {
                var monthly = statistic != PlayerStatistic.Gender;
                var current = showComparison ? 1 : monthly && statisticsOverTime ? 2 : 0;
                var view = DrawViewPicker("PlayerView", monthly ? PlayerViews : GenderViews, current);
                if (view != current)
                {
                    showComparison = view == 1;
                    statisticsOverTime = view == 2;
                }
                if (view == 1)
                {
                    DrawComparison(data, statistic, label);
                    return;
                }
                if (view == 2)
                {
                    DrawMonthlyPlayers(data, statistic);
                    return;
                }
            }
            var rows = GetPlayerStatistics(data, statistic);
            if (rows == null)
            {
                if (data.FailedStatistics.Contains(statistic))
                {
                    ImGui.TextWrapped("Couldn’t calculate this table. Check /xllog for details.");
                    if (ImGui.SmallButton("Retry")) data.FailedStatistics.Remove(statistic);
                }
                else if (frameWork == null) ImGui.TextDisabled("Updating statistics...");
                return;
            }
            if (rows.Count == 0)
            {
                DrawEmptyResults("No matching player data", (data.StatisticsEncounters ?? data.Encounters).Count == 0
                    ? "Check your player filters and encounter minimum."
                    : statistic == PlayerStatistic.RaceAndGender ? "This breakdown needs both race and gender for the same player."
                    : statistic == PlayerStatistic.Datacenter ? "This breakdown needs a recorded home world."
                    : $"This breakdown needs a recorded {label.ToLowerInvariant()}.");
                return;
            }

            var average = data.Averages[statistic];
            var unit = uniquePlayers ? "players" : "encounters";
            var key = StatisticTableKey(statistic);
            var detail = statistic == PlayerStatistic.RaceAndGender;
            var total = rows.Sum(row => row.Seen);
            if (BeginConfiguredTable(key, tableId, showDetail: detail, fitRows: rows.Count))
            {
                try
                {
                    SetupConfiguredColumns(key, label, detail);
                    var sortSpecs = ImGui.TableGetSortSpecs();
                    if (sortSpecs.SpecsCount > 0 && IsTableColumnVisible(key, ConfiguredSortColumn(sortSpecs.Specs.ColumnIndex)) &&
                        (ConfiguredSortColumn(sortSpecs.Specs.ColumnIndex) != 1 || detail))
                    {
                        var spec = sortSpecs.Specs;
                        rows = GetSortedPlayerStatistics(data, statistic, ConfiguredSortColumn(spec.ColumnIndex),
                            spec.SortDirection == ImGuiSortDirection.Ascending);
                        sortSpecs.SpecsDirty = false;
                    }

                    foreach (var row in rows)
                    {
                        ImGui.TableNextRow();
                        DrawTableCell(0, row.Name);
                        DrawTableCell(1, row.Detail);
                        DrawTableCell(2, row.Seen.ToString());
                        DrawTableCell(3, row.Deaths?.ToString() ?? "-");
                        PerformanceCell(4, row.AverageDeaths?.ToString("F2") ?? "-", row.AverageDeaths,
                            average.AverageDeaths, row.PveSamples, lower: true, unit: unit);
                        DrawTableCell(5, $"{(double)row.Seen / total * 100:F1}%");
                        DrawPvpStatisticCells(6, row.Pvp, baseline: average.Pvp, unit: unit);
                    }
                }
                finally
                {
                    EndStyledTable();
                }
            }
        }
    }
}
