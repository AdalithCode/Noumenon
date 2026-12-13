using Dalamud.Bindings.ImGui;
using MentorRouletteTracker.DutyTracking;
using System.Numerics;

namespace MentorRouletteTracker;

public partial class MainWindow
{
    private sealed record PersonalJobRow(string Job, int Runs, TimeSpan Time, int? Deaths, int KnownDeathRuns)
    {
        public double? AverageDeaths => KnownDeathRuns == 0 ? null : (double?)Deaths / KnownDeathRuns;
    }

    private List<PersonalJobRow> GetPersonalJobRows(PlayerViewData data)
    {
        if (data.PersonalJobs != null) return data.PersonalJobs;
        var localName = objectTable.LocalPlayer?.Name.TextValue;
        var runs = data.Records.Where(record => record.DutyType != "PvP" && MatchesDutyPlayerFilters(record))
            .Select(record =>
            {
                var player = record.Party.FirstOrDefault(player => IsRecordingPlayer(record, player, localName));
                var job = record.PlayerJob;
                if (string.IsNullOrWhiteSpace(job) || job == "Unknown") job = player?.Job;
                if (string.IsNullOrWhiteSpace(job)) job = "Unknown";
                return (Record: record, Job: job, Deaths: player == null ? (int?)null : EffectiveDeaths(record, player));
            });
        data.PersonalJobs = runs.GroupBy(run => run.Job)
            .Select(group => new PersonalJobRow(group.Key, group.Count(),
                TimeSpan.FromTicks(group.Sum(run => run.Record.TimeInDuty.Ticks)),
                TotalKnownDeaths(group.Select(run => run.Deaths)), group.Count(run => run.Deaths.HasValue)))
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
            4 => row.AverageDeaths, 5 => row.KnownDeathRuns, _ => row.Job
        }, ascending, row => row.Job);
        data.PersonalJobsSort = (column, ascending, rows);
        return rows;
    }

    private void DrawPersonalJobStatistics(PlayerViewData data)
    {
        DrawSectionHeading("Your Jobs");
        ImGui.TextWrapped("Your completed PvE duties. Averages use runs with known death counts.");
        ImGui.Spacing();
        var rows = GetPersonalJobRows(data);
        if (rows.Count == 0)
        {
            ImGui.TextUnformatted("No completed PvE duties match these filters.");
            return;
        }
        ImGui.TextWrapped($"{rows.Sum(row => row.Runs)} runs across {rows.Count} jobs, {FormatMilestoneDuration(TimeSpan.FromTicks(rows.Sum(row => row.Time.Ticks)))} total");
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
            var mostRuns = rows.Max(row => row.Runs);
            var mostTime = rows.Max(row => row.Time.TotalSeconds);
            ImGui.PushStyleColor(ImGuiCol.PlotHistogram, WindowAppearance.Accent);
            try
            {
                foreach (var row in rows)
                {
                    ImGui.TableNextRow();
                    DrawTableCell(0, row.Job);
                    DrawPersonalJobBar(1, row.Runs, mostRuns, row.Runs.ToString());
                    DrawPersonalJobBar(2, row.Time.TotalSeconds, mostTime, FormatMilestoneDuration(row.Time));
                    DrawTableCell(3, row.Deaths?.ToString() ?? "-");
                    DrawTableCell(4, row.AverageDeaths?.ToString("F2") ?? "-");
                    DrawTableCell(5, row.KnownDeathRuns.ToString());
                }
            }
            finally { ImGui.PopStyleColor(); }
        }
        finally { EndStyledTable(); }
    }

    private void DrawPersonalJobBar(int column, double value, double maximum, string label)
    {
        if (!SetConfiguredColumnIndex(column)) return;
        var fraction = maximum > 0 ? (float)Math.Clamp(value / maximum, 0, 1) : 0;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, Vector2.Zero);
        try { ImGui.ProgressBar(fraction, new Vector2(-1, ImGui.GetTextLineHeight()), label); }
        finally { ImGui.PopStyleVar(); }
    }
}
