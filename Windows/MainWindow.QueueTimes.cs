using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;

namespace Noumenon;

public partial class MainWindow
{
    private static readonly string[] QueueTimeGroups = ["Roulette", "Queued job", "Role", "Party size", "Duty type", "Duty"];
    private int queueTimeGroup;
    private sealed record QueueTimeRow(string Name, int Waits, string Wait, int Clears, string Duration, string Total);
    private sealed record QueueTimeReport(int Group, int Day, int Period, QueueTimeRow[] Rows);

    private string QueueTimeLabel(DutyRecord run)
    {
        if (queueTimeGroup == 0) return QueueSource(run.QueueRouletteId.GetValueOrDefault());
        if (queueTimeGroup == 3) return run.PremadeCount switch
        {
            null => "Unknown",
            0 => "Solo",
            int others => $"{others + 1} players"
        };
        if (queueTimeGroup == 4) return ActivityDutyType(run);
        if (queueTimeGroup == 5) return run.DutyName;
        if (run.QueuedJobId is not uint id || GameData == null ||
            !GameData.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().TryGetRow(id, out var job)) return "Unknown";
        var name = job.Abbreviation.ExtractText();
        if (queueTimeGroup == 1) return name;
        var role = JobCatalog.RoleOrder(name);
        return role < JobCatalog.Roles.Length ? JobCatalog.Roles[role].Name : "Unknown";
    }

    private QueueTimeReport BuildQueueTimes(List<DutyRecord> runs)
    {
        static string Average(IEnumerable<double> seconds) =>
            seconds.Select(value => (double?)value).Average() is double mean
                ? FormatDuration(TimeSpan.FromSeconds(mean)) : "—";

        var rows = runs.Where(run => run.QueueWaitSeconds >= 0 && InRouletteWindow(run))
            .GroupBy(QueueTimeLabel)
            .Select(group =>
            {
                var full = group.Where(run => run.Completed && !run.JoinedInProgress && run.TimeInDuty > TimeSpan.Zero).ToArray();
                return new QueueTimeRow(group.Key, group.Count(), Average(group.Select(run => (double)run.QueueWaitSeconds!.Value)),
                    full.Length, Average(full.Select(run => run.TimeInDuty.TotalSeconds)),
                    Average(full.Select(run => run.QueueWaitSeconds!.Value + run.TimeInDuty.TotalSeconds)));
            })
            .OrderByDescending(row => row.Waits).ThenBy(row => row.Name).ToArray();
        return new(queueTimeGroup, rouletteDay, roulettePeriod, rows);
    }

    private void DrawQueueTimes(DutyAnalysisData data)
    {
        DrawSectionHeading("Average Queue Times");
        DrawRouletteWindow();
        ImGui.SetNextItemWidth(-1);
        ImGui.Combo("##QueueBreakdown", ref queueTimeGroup, QueueTimeGroups, QueueTimeGroups.Length);
        var report = data.QueueTimes;
        if (report == null || report.Group != queueTimeGroup || report.Day != rouletteDay || report.Period != roulettePeriod)
            data.QueueTimes = report = BuildQueueTimes(data.AllRuns);
        if (report.Rows.Length == 0)
        {
            ImGui.TextWrapped("No recorded waits here. Try a wider time range or finish another roulette with Noumenon running.");
            return;
        }
        ImGui.TextWrapped("Wait averages every recorded queue to pop. Duty and total (wait + duty) only include full clears.");
        var width = ImGui.GetContentRegionAvail().X;
        var em = ImGui.GetFontSize();
        if (!ImGui.BeginTable("QueueTimes", 6, ImGuiTableFlags.ScrollY | ImGuiTableFlags.ScrollX |
            ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable)) return;
        try
        {
            ImGui.TableSetupColumn(QueueTimeGroups[queueTimeGroup], ImGuiTableColumnFlags.WidthFixed, Math.Max(9 * em, width - 34 * em));
            ImGui.TableSetupColumn("Waits", ImGuiTableColumnFlags.WidthFixed, 4 * em);
            ImGui.TableSetupColumn("Wait", ImGuiTableColumnFlags.WidthFixed, 6 * em);
            ImGui.TableSetupColumn("Clears", ImGuiTableColumnFlags.WidthFixed, 4 * em);
            ImGui.TableSetupColumn("In duty", ImGuiTableColumnFlags.WidthFixed, 7 * em);
            ImGui.TableSetupColumn("Total", ImGuiTableColumnFlags.WidthFixed, 7 * em);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            foreach (var row in report.Rows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextWrapped(row.Name);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Waits.ToString("N0"));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Wait);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Clears.ToString("N0"));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Duration);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Total);
            }
        }
        finally { ImGui.EndTable(); }
    }
}
