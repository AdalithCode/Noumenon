using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;

namespace Noumenon;

public partial class MainWindow
{
    private sealed record RouletteRow(string Name, int Runs, int Backfills, string Average);
    private sealed record RouletteReport(bool Types, bool LeastFirst, int Day, int Period, int Count, RouletteRow[] Rows);
    private static readonly string[] RouletteDays = ["All days", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];
    private static readonly string[] RoulettePeriods = ["All hours", "12 AM – 4 AM", "4 AM – 8 AM", "8 AM – Noon", "Noon – 4 PM", "4 PM – 8 PM", "8 PM – Midnight"];
    private int rouletteDay;
    private int roulettePeriod;

    private bool InRouletteWindow(DutyRecord run) => InWindow(run, rouletteDay, roulettePeriod);

    private static bool InWindow(DutyRecord run, int rouletteDay, int roulettePeriod)
    {
        if (rouletteDay == 0 && roulettePeriod == 0) return true;
        DateTime start;
        if (run.QueueStartUnix is > 0 and <= 253402300799)
            start = DateTimeOffset.FromUnixTimeSeconds(run.QueueStartUnix.Value).LocalDateTime;
        else if (run.QueueWaitSeconds is int wait && wait >= 0 && run.Timestamp.Ticks >= TimeSpan.FromSeconds(wait).Ticks)
            start = run.Timestamp.AddSeconds(-wait);
        else
            return false;
        return (rouletteDay == 0 || (int)start.DayOfWeek == rouletteDay % 7) &&
            (roulettePeriod == 0 || start.Hour / 4 + 1 == roulettePeriod);
    }

    private void DrawRouletteWindow()
    {
        var em = ImGui.GetFontSize();
        var wide = ImGui.GetContentRegionAvail().X > 30 * em;
        ImGui.SetNextItemWidth(wide ? 10 * em : -1);
        ImGui.Combo("##RollDay", ref rouletteDay, RouletteDays, RouletteDays.Length);
        if (wide) ImGui.SameLine();
        ImGui.SetNextItemWidth(wide ? 13 * em : -1);
        ImGui.Combo("##RollPeriod", ref roulettePeriod, RoulettePeriods, RoulettePeriods.Length);
        if (wide) ImGui.SameLine();
        if (ImGui.Button("Now"))
        {
            var now = DateTime.Now;
            rouletteDay = now.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)now.DayOfWeek;
            roulettePeriod = now.Hour / 4 + 1;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Use the current weekday and four-hour window.");
        if (rouletteDay == 0 && roulettePeriod == 0) return;
        if (!wide || ImGui.GetContentRegionAvail().X > 36 * em) ImGui.SameLine();
        if (ImGui.Button("Reset time")) rouletteDay = roulettePeriod = 0;
        ImGui.TextWrapped("Uses local queue start time. Older runs use entry time minus wait when available.");
    }

    private bool rouletteTypes;
    private bool rouletteLeastFirst;

    private RouletteReport BuildRouletteReport(List<DutyRecord> runs)
    {
        var rows = runs.Where(InRouletteWindow).GroupBy(run => rouletteTypes ? ActivityDutyType(run) : run.DutyName)
            .Select(group =>
            {
                var full = group.Where(run => run.Completed && !run.JoinedInProgress && run.TimeInDuty > TimeSpan.Zero)
                    .Select(run => run.TimeInDuty.TotalSeconds).ToArray();
                var average = full.Length == 0 ? "—" : $"{FormatDuration(TimeSpan.FromSeconds(full.Average()))} ({full.Length:N0})";
                return new RouletteRow(group.Key, group.Count(), group.Count(run => run.JoinedInProgress), average);
            })
            .OrderBy(row => rouletteLeastFirst ? row.Runs : -row.Runs)
            .ThenBy(row => row.Name).ToArray();
        return new(rouletteTypes, rouletteLeastFirst, rouletteDay, roulettePeriod, rows.Sum(row => row.Runs), rows);
    }

    private void DrawRouletteResults(DutyAnalysisData data)
    {
        ImGui.SetNextItemWidth(-1);
        ImGui.Combo("##RouletteView", ref rouletteView, RouletteViews, RouletteViews.Length);
        if (rouletteView == 2) { DrawRepeats(data); return; }
        DrawRouletteWindow();
        ImGui.Checkbox("Group by duty type", ref rouletteTypes);
        if (rouletteView == 1) { DrawTimeComparison(data); return; }
        if (ImGui.GetContentRegionAvail().X > 27 * ImGui.GetFontSize()) ImGui.SameLine();
        ImGui.Checkbox("Least common first", ref rouletteLeastFirst);
        var report = data.Roulette;
        if (report == null || report.Types != rouletteTypes || report.LeastFirst != rouletteLeastFirst ||
            report.Day != rouletteDay || report.Period != roulettePeriod)
            data.Roulette = report = BuildRouletteReport(data.AllRuns);

        if (report.Count == 0)
        {
            ImGui.TextWrapped("No matching queues. Try another time or reset the time filters.");
            return;
        }
        ImGui.TextWrapped($"{report.Count:N0} recorded {(report.Count == 1 ? "entry" : "entries")}. Unfinished runs count toward share. Times use full clears.");
        if (report.Count < 10) ImGui.TextDisabled("Small sample. Shares can change quickly.");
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
