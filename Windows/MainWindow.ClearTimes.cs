using Dalamud.Bindings.ImGui;
using MentorRouletteTracker.DutyTracking;
using System.Numerics;

namespace MentorRouletteTracker;

public partial class MainWindow
{
    private static readonly int[] ClearTimeBoundsMinutes = [1, 5, 10, 15, 20, 25, 30];

    private sealed record ClearTimeDistribution(string Scope, int Runs, TimeSpan Median, int[] Counts);

    private static ClearTimeDistribution BuildClearTimeDistribution(List<DutyRecord> fullRuns)
    {
        var counts = new int[ClearTimeBoundsMinutes.Length + 1];
        var times = new List<long>(fullRuns.Count);
        var duties = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var run in fullRuns)
        {
            if (run.TimeInDuty <= TimeSpan.Zero) continue;
            var minutes = run.TimeInDuty.TotalMinutes;
            var bin = 0;
            while (bin < ClearTimeBoundsMinutes.Length && minutes >= ClearTimeBoundsMinutes[bin]) bin++;
            counts[bin]++;
            times.Add(run.TimeInDuty.Ticks);
            duties.Add(run.DutyName);
        }

        if (times.Count == 0) return new("", 0, TimeSpan.Zero, counts);
        times.Sort();
        var lower = times[(times.Count - 1) / 2];
        var upper = times[times.Count / 2];
        var median = TimeSpan.FromTicks(lower + (upper - lower) / 2);
        var scope = duties.Count == 1 ? duties.First() : $"{duties.Count} different duties";
        return new(scope, times.Count, median, counts);
    }

    private void DrawClearTimeDistribution(DutyAnalysisData data)
    {
        DrawSectionHeading("Clear Time Distribution");
        var chart = data.ClearTimes ??= BuildClearTimeDistribution(data.FullRuns);
        if (chart.Runs == 0)
        {
            ImGui.TextWrapped("No timed clears from the start with these filters.");
            return;
        }

        var clears = chart.Runs == 1 ? "clear" : "clears";
        ImGui.TextWrapped($"{chart.Scope}  ·  {chart.Runs} {clears} from the start  ·  Median {FormatDuration(chart.Median)}");
        ImGui.Spacing();
        if (!BeginStyledTable("ClearTimeChart", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
        try
        {
            ImGui.TableSetupColumn("Clear time", ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("Distribution", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Clears", ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableHeadersRow();
            var highest = chart.Counts.Max();
            ImGui.PushStyleColor(ImGuiCol.PlotHistogram, WindowAppearance.Accent);
            try
            {
                for (var i = 0; i < chart.Counts.Length; i++)
                {
                    var range = i == 0 ? $"Under {ClearTimeBoundsMinutes[0]} min"
                        : i == ClearTimeBoundsMinutes.Length ? $"{ClearTimeBoundsMinutes[^1]}+ min"
                        : $"{ClearTimeBoundsMinutes[i - 1]}–{ClearTimeBoundsMinutes[i]} min";
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(range);
                    ImGui.TableNextColumn();
                    ImGui.ProgressBar((float)chart.Counts[i] / highest, new Vector2(-1, ImGui.GetTextLineHeight()), "");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(chart.Counts[i].ToString());
                }
            }
            finally { ImGui.PopStyleColor(); }
        }
        finally { EndStyledTable(); }
    }
}
