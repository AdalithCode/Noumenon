using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;

namespace Noumenon;

public partial class MainWindow
{
    private string? selectedDutyPage;

    private sealed record DutyPage(string Name, int Visits, int Completed, TimeSpan Time,
        int Wipes, int Results, int Wins, string[] Jobs, ClearTimeDistribution? Trend, string? FirstClear, PullChart? Pulls);

    private DutyPage? BuildDutyPage(DutyAnalysisData data, string name)
    {
        var visits = data.AllRuns.Where(run => run.DutyName == name).OrderBy(run => run.Timestamp).ToList();
        if (visits.Count == 0) return null;

        var pvp = visits[0].DutyType == "PvP";
        var completed = visits.Where(run => run.Completed).ToList();
        var results = completed.Where(HasRecordedPvpResult).ToList();
        var bests = BestTimesByJob(completed).ToDictionary(best => best.Job, StringComparer.OrdinalIgnoreCase);
        var jobs = visits.GroupBy(RecordedJob, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count()).ThenBy(group => group.Key)
            .Select(group =>
            {
                var count = group.Count();
                var label = $"{group.Key} × {count}";
                if (pvp || !bests.TryGetValue(group.Key, out var best)) return label;
                return $"{best.Label} ({count})";
            }).ToArray();

        string? firstClear = null;
        if (!pvp)
        {
            var history = config.History.Records.Where(run => run.DutyName == name && run.DutyType != "PvP").ToList();
            var first = history.Where(run => run.Completed).MinBy(run => run.Timestamp);
            if (first != null)
            {
                var attempts = 1 + history.Count(run => run.Timestamp < first.Timestamp);
                firstClear = $"First recorded clear  {first.Timestamp.Add(first.TimeInDuty):yyyy-MM-dd}  ·  Visit #{attempts} across all dates";
            }
        }

        return new(name, visits.Count, completed.Count, TimeSpan.FromTicks(visits.Sum(run => run.TimeInDuty.Ticks)),
            visits.Sum(run => run.WipeCount), results.Count, results.Count(run => run.PvPPlacement == 1), jobs,
            pvp ? null : BuildClearTimeDistribution(completed.Where(run => !run.JoinedInProgress).ToList()), firstClear,
            pvp ? null : new PullChart(visits, completed.Count == 0));
    }

    private void DrawDutyPage(DutyAnalysisData data, string name)
    {
        if (ImGui.Button(dutyAnalysisCategory == "Overview" ? "Back to Overview" : "Back to By Duty"))
        {
            selectedDutyPage = null;
            return;
        }
        ImGui.SameLine();
        ImGui.TextWrapped(name);
        if (data.Page?.Name != name && data.AllRuns.Any(run => run.DutyName == name))
            data.Page = BuildDutyPage(data, name);
        var page = data.Page?.Name == name ? data.Page : null;
        if (page == null)
        {
            DrawEmptyResults("No matching runs", "Go back to pick another duty or adjust your filters.");
            return;
        }

        ImGui.Spacing();
        DrawDashboardCards("DutyPage",
        [
            new("Visits", page.Visits.ToString()),
            new($"Completed ({page.Completed}/{page.Visits})", $"{100.0 * page.Completed / page.Visits:0.#}%"),
            new("Time spent", FormatMilestoneDuration(page.Time), "Includes incomplete runs."),
            page.Trend != null ? new("Wipes", page.Wipes.ToString(), "Includes incomplete runs.")
                : new($"Win rate ({page.Wins}/{page.Results})", page.Results == 0 ? "-" : $"{100.0 * page.Wins / page.Results:0.#}%",
                    "Only matches with a recorded result count. Frontline wins mean first place.")
        ]);
        if (page.FirstClear != null) ImGui.TextWrapped(page.FirstClear);
        ImGui.Spacing();
        DrawSectionHeading(page.Trend == null ? "Your Jobs" : "Best Times by Job");
        ImGui.TextWrapped(string.Join("    ·    ", page.Jobs));
        if (page.Trend == null) return;
        ImGui.TextDisabled("Times use full clears. Counts include all visits.");
        ImGui.Spacing();
        ImGui.Separator();
        if (page.Pulls is { Pulls.Count: > 0 } chart)
        {
            if (ImGui.RadioButton("Clear Times", !chart.ShowPulls)) chart.ShowPulls = false;
            ImGui.SameLine();
            if (ImGui.RadioButton("Pull Progression", chart.ShowPulls)) chart.ShowPulls = true;
            if (chart.ShowPulls)
            {
                DrawPullChart(chart);
                return;
            }
        }
        DrawClearTrendChart(page.Trend);
    }
}
