using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;

namespace Noumenon;

public partial class MainWindow
{
    private sealed record NpcComparison(string Duty, string Npc, string Players, string Difference);

    private List<NpcComparison> CompareNpcTimes(List<DutyRecord> fullRuns)
    {
        static bool Timed(DutyRecord run) => run.Completed && !run.JoinedInProgress &&
            run.TimeInDuty > TimeSpan.Zero && (run.QueueOptions & DutyOptions.Unrestricted) != DutyOptions.Unrestricted;

        static string Average(double seconds, int count) =>
            $"{FormatDuration(TimeSpan.FromSeconds(seconds))} ({count:N0})";

        var now = DateTime.Now;
        var players = config.History.Records.Where(run => run.HasNpcHelpers != true &&
                run.QueueRouletteId.HasValue && Timed(run) && MatchesDutyFilters(run, now, acrossActivities: true) &&
                MatchesDutyPlayerFilters(run))
            .ToLookup(run => run.DutyName, StringComparer.OrdinalIgnoreCase);

        var rows = new List<NpcComparison>();
        foreach (var group in fullRuns.Where(Timed).GroupBy(run => run.DutyName, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(group => group.Key))
        {
            var npc = group.Average(run => run.TimeInDuty.TotalSeconds);
            var times = players[group.Key].Select(run => run.TimeInDuty.TotalSeconds).ToArray();
            var average = times.Length == 0 ? 0 : times.Average();
            var delta = Math.Round(npc - average);
            rows.Add(new(group.Key, Average(npc, group.Count()),
                times.Length == 0 ? "—" : Average(average, times.Length),
                times.Length == 0 ? "—" : delta == 0 ? "Same" :
                    (delta > 0 ? "+" : "−") + FormatDuration(TimeSpan.FromSeconds(Math.Abs(delta)))));
        }
        return rows;
    }

    private void DrawNpcTimes(DutyAnalysisData data)
    {
        var rows = data.NpcTimes ??= CompareNpcTimes(data.FullRuns);
        DrawSectionHeading("Average Clear Times");
        ImGui.TextWrapped("Full clears only, excluding unrestricted runs. Player times include premades and roulettes.");
        if (rows.Count == 0)
        {
            ImGui.TextWrapped("Finish a run with NPCs from the start to compare times.");
            return;
        }
        ImGui.TextWrapped("Counts are in parentheses. + means NPCs took longer. A dash means no matching player runs.");
        var available = ImGui.GetContentRegionAvail().X;
        if (!ImGui.BeginTable("NpcTimes", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable |
            ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY)) return;
        try
        {
            var em = ImGui.GetFontSize();
            ImGui.TableSetupColumn("Duty", ImGuiTableColumnFlags.WidthFixed, Math.Max(11 * em, available - 29 * em));
            ImGui.TableSetupColumn(activityDetail ?? "NPCs", ImGuiTableColumnFlags.WidthFixed, 9 * em);
            ImGui.TableSetupColumn("Players", ImGuiTableColumnFlags.WidthFixed, 9 * em);
            ImGui.TableSetupColumn("Difference", ImGuiTableColumnFlags.WidthFixed, 7 * em);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            foreach (var row in rows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextWrapped(row.Duty);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Npc);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Players);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Difference);
            }
        }
        finally { ImGui.EndTable(); }
    }
}
