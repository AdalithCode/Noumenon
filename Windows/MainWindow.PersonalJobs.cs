using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;

namespace Noumenon;

public partial class MainWindow
{
    private sealed record PersonalJobRow(string Job, int Runs, TimeSpan Time, int? Deaths, int KnownDeathRuns, PvpStatistics Pvp)
    {
        public double? AverageDeaths => KnownDeathRuns == 0 ? null : (double?)Deaths / KnownDeathRuns;
    }

    private string RecordedJob(DutyRecord record)
    {
        if (!string.IsNullOrWhiteSpace(record.PlayerJob) && record.PlayerJob != "Unknown")
            return record.PlayerJob;

        var localName = objectTable.LocalPlayer?.Name.TextValue;
        var job = record.Party.FirstOrDefault(player => IsRecordingPlayer(record, player, localName))?.Job;
        return string.IsNullOrWhiteSpace(job) ? "Unknown" : job;
    }

    private List<PersonalJobRow> GetPersonalJobRows(PlayerViewData data)
    {
        if (data.PersonalJobs != null) return data.PersonalJobs;
        var localName = objectTable.LocalPlayer?.Name.TextValue;
        var runs = data.Records.Where(MatchesDutyPlayerFilters)
            .Select(record =>
            {
                var player = record.Party.FirstOrDefault(player => IsRecordingPlayer(record, player, localName));
                var job = RecordedJob(record);
                return (Record: record, Job: job, Player: player, Deaths: player == null ? (int?)null : EffectiveDeaths(record, player));
            });
        data.PersonalJobs = runs.GroupBy(run => run.Job)
            .Select(group => new PersonalJobRow(group.Key, group.Count(),
                TimeSpan.FromTicks(group.Sum(run => run.Record.TimeInDuty.Ticks)),
                TotalKnownDeaths(group.Select(run => run.Deaths)), group.Count(run => run.Deaths.HasValue),
                PveOnly ? new PvpStatistics() : BuildPvpStatistics(group.Where(run => run.Record.DutyType == "PvP" && run.Player != null)
                    .Select(run => new PlayerEncounter { Record = run.Record, Player = run.Player! }))))
            .OrderByDescending(row => row.Runs).ThenBy(row => row.Job).ToList();
        return data.PersonalJobs;
    }

    private List<PersonalJobRow> GetSortedPersonalJobRows(PlayerViewData data, int column, bool ascending)
    {
        if (data.PersonalJobsSort is { } cached && cached.Column == column && cached.Ascending == ascending)
            return cached.Rows;
        var rows = SortTableRows(GetPersonalJobRows(data), row => column switch
        {
            0 => row.Job, 1 => row.Runs, 2 => row.Time, 3 => row.Deaths,
            4 => row.AverageDeaths, 5 => row.KnownDeathRuns,
            >= 6 and <= 23 => PvpTableStatisticValue(row.Pvp, column - 6),
            _ => row.Job
        }, ascending, row => row.Job);
        data.PersonalJobsSort = (column, ascending, rows);
        return rows;
    }

    private void DrawPersonalJobStatistics(PlayerViewData data)
    {
        DrawSectionHeading("Your Jobs");
        DrawColumnsButton("Your Jobs");
        var rows = GetPersonalJobRows(data);
        if (rows.Count == 0)
        {
            ImGui.TextUnformatted("No completed duties match these filters.");
            return;
        }
        var totalRuns = rows.Sum(row => row.Runs);
        var totalTime = TimeSpan.FromTicks(rows.Sum(row => row.Time.Ticks));
        ImGui.TextWrapped($"{FormatDutyCount(totalRuns)} completed  ·  {FormatMilestoneDuration(totalTime)} total");
        ImGui.Spacing();
        if (!BeginConfiguredTable("Your Jobs", "personalJobStats", verticalScroll: true, fitRows: rows.Count)) return;
        try
        {
            SetupConfiguredColumns("Your Jobs", scrollable: true);
            var specs = ImGui.TableGetSortSpecs();
            if (specs.SpecsCount > 0 && IsTableColumnVisible("Your Jobs", ConfiguredSortColumn(specs.Specs.ColumnIndex)))
            {
                rows = GetSortedPersonalJobRows(data, ConfiguredSortColumn(specs.Specs.ColumnIndex),
                    specs.Specs.SortDirection == ImGuiSortDirection.Ascending);
                specs.SpecsDirty = false;
            }
            foreach (var row in rows)
            {
                ImGui.TableNextRow();
                DrawTableCell(0, row.Job);
                if (SetConfiguredColumnIndex(1)) DrawShareBar(row.Runs, totalRuns, row.Runs.ToString("N0"), row.Job);
                if (SetConfiguredColumnIndex(2)) DrawShareBar(row.Time.TotalSeconds, totalTime.TotalSeconds, FormatMilestoneDuration(row.Time), row.Job, duration: true);
                DrawTableCell(3, row.Deaths?.ToString() ?? "-");
                DrawTableCell(4, row.AverageDeaths?.ToString("F2") ?? "-");
                DrawTableCell(5, row.KnownDeathRuns.ToString());
                DrawPvpStatisticCells(6, row.Pvp);
            }
        }
        finally { EndStyledTable(); }
    }

}
