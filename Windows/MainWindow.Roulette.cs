using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;

namespace Noumenon;

public partial class MainWindow
{
    private sealed record RouletteRow(string Name, int Runs, int Backfills, string Average);
    private sealed record RouletteReport(bool Types, bool LeastFirst, int Count, RouletteRow[] Rows);
    private bool rouletteTypes;
    private bool rouletteLeastFirst;

    private RouletteReport BuildRouletteReport(List<DutyRecord> runs)
    {
        var rows = runs.GroupBy(run => rouletteTypes ? ActivityDutyType(run) : run.DutyName)
            .Select(group =>
            {
                var full = group.Where(run => run.Completed && !run.JoinedInProgress && run.TimeInDuty > TimeSpan.Zero)
                    .Select(run => run.TimeInDuty.TotalSeconds).ToArray();
                var average = full.Length == 0 ? "—" : $"{FormatDuration(TimeSpan.FromSeconds(full.Average()))} ({full.Length:N0})";
                return new RouletteRow(group.Key, group.Count(), group.Count(run => run.JoinedInProgress), average);
            })
            .OrderBy(row => rouletteLeastFirst ? row.Runs : -row.Runs)
            .ThenBy(row => row.Name).ToArray();
        return new(rouletteTypes, rouletteLeastFirst, runs.Count, rows);
    }

    private void DrawRouletteResults(DutyAnalysisData data)
    {
        DrawSectionHeading("Roulette Results");
        ImGui.Checkbox("Group by duty type", ref rouletteTypes);
        if (ImGui.GetContentRegionAvail().X > 27 * ImGui.GetFontSize()) ImGui.SameLine();
        ImGui.Checkbox("Least common first", ref rouletteLeastFirst);
        var report = data.Roulette;
        if (report == null || report.Types != rouletteTypes || report.LeastFirst != rouletteLeastFirst)
            data.Roulette = report = BuildRouletteReport(data.AllRuns);

        ImGui.TextWrapped($"{report.Count:N0} recorded entries, including unfinished runs. Clear times only count full clears.");
        var em = ImGui.GetFontSize();
        var width = ImGui.GetContentRegionAvail().X;
        if (!ImGui.BeginTable("RouletteResults", 4, ImGuiTableFlags.ScrollY | ImGuiTableFlags.ScrollX |
            ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable)) return;
        try
        {
            ImGui.TableSetupColumn(rouletteTypes ? "Duty type" : "Duty", ImGuiTableColumnFlags.WidthFixed, Math.Max(em * 10, width - em * 33));
            ImGui.TableSetupColumn("Runs / share", ImGuiTableColumnFlags.WidthFixed, em * 11);
            ImGui.TableSetupColumn("Backfills", ImGuiTableColumnFlags.WidthFixed, em * 7);
            ImGui.TableSetupColumn("Avg. clear (n)", ImGuiTableColumnFlags.WidthFixed, em * 11);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            foreach (var row in report.Rows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextWrapped(row.Name);
                ImGui.TableNextColumn();
                DrawShareBar(row.Runs, report.Count, row.Runs.ToString("N0"), row.Name);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{row.Backfills:N0} ({(double)row.Backfills / row.Runs:0%})");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Average);
            }
        }
        finally { ImGui.EndTable(); }
    }
}
