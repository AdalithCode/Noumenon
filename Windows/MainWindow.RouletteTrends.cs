using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;

namespace Noumenon;

public partial class MainWindow
{
    private static readonly string[] RouletteViews = ["Roulette Results", "Compare times", "Repeats & droughts"];
    private int rouletteView, otherDay, otherPeriod;
    private sealed record RepeatRow(string Name, int Repeats, int Since, int Longest);
    private sealed record RepeatReport(int Repeats, int Pairs, RepeatRow[] Rows);
    private sealed record TimeComparison(int Day, int Period, int OtherDay, int OtherPeriod, bool Types,
        int First, int Second, (string Name, int A, int B)[] Rows);

    private RepeatReport BuildRepeats(List<DutyRecord> runs)
    {
        var rows = new List<RepeatRow>();
        int repeats = 0, pairs = 0;
        foreach (var roulette in runs.GroupBy(r => r.QueueRouletteId))
        {
            var seen = new Dictionary<string, (int Last, int Longest, int Repeats)>(StringComparer.OrdinalIgnoreCase);
            var index = 0;
            foreach (var run in roulette.OrderBy(r => r.Timestamp))
            {
                var prior = seen.GetValueOrDefault(run.DutyName);
                var gap = index - prior.Last;
                var repeat = prior.Last > 0 && gap == 0 ? 1 : 0;
                repeats += repeat;
                seen[run.DutyName] = (++index, Math.Max(prior.Longest, prior.Last > 0 ? gap : 0), prior.Repeats + repeat);
            }
            pairs += Math.Max(0, index - 1);
            var prefix = activityDetail == null && roulette.Key is byte id ? QueueSource(id) + " · " : "";
            foreach (var (name, row) in seen)
                rows.Add(new(prefix + name, row.Repeats, index - row.Last, Math.Max(index - row.Last, row.Longest)));
        }
        return new(repeats, pairs, rows.OrderByDescending(row => row.Since).ThenBy(row => row.Name).ToArray());
    }

    private void DrawRepeats(DutyAnalysisData data)
    {
        var report = data.Repeats ??= BuildRepeats(data.AllRuns);
        if (report.Pairs == 0) { ImGui.TextWrapped("Record at least two runs of the same roulette."); return; }
        ImGui.TextWrapped($"{report.Repeats:N0} repeats in {report.Pairs:N0} consecutive pairs ({(double)report.Repeats / report.Pairs:P1}). Each roulette uses its own filtered history.");
        ImGui.TextWrapped("Droughts count intervening runs since the last appearance. Longest includes the current drought.");
        if (!ImGui.BeginTable("Repeats", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable)) return;
        try
        {
            ImGui.TableSetupColumn("Duty", ImGuiTableColumnFlags.WidthStretch, 3);
            ImGui.TableSetupColumn("Repeats");
            ImGui.TableSetupColumn("Since");
            ImGui.TableSetupColumn("Longest");
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            foreach (var row in report.Rows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextWrapped(row.Name);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Repeats.ToString("N0"));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Since.ToString("N0"));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Longest.ToString("N0"));
            }
        }
        finally { ImGui.EndTable(); }
    }

    private TimeComparison CompareRouletteTimes(List<DutyRecord> runs)
    {
        var a = runs.Where(InRouletteWindow).ToArray();
        var b = runs.Where(r => InWindow(r, otherDay, otherPeriod)).ToArray();
        string Key(DutyRecord r) => rouletteTypes ? ActivityDutyType(r) : r.DutyName;
        var first = a.ToLookup(Key);
        var second = b.ToLookup(Key);
        var rows = first.Select(g => g.Key).Union(second.Select(g => g.Key))
            .Select(k => (Name: k, A: first[k].Count(), B: second[k].Count()));
        return new(rouletteDay, roulettePeriod, otherDay, otherPeriod, rouletteTypes, a.Length, b.Length,
            rows.OrderByDescending(row => row.A + row.B).ThenBy(row => row.Name).ToArray());
    }

    private void DrawTimeComparison(DutyAnalysisData data)
    {
        ImGui.TextUnformatted("Compare with");
        var wide = ImGui.GetContentRegionAvail().X > ImGui.GetFontSize() * 25;
        ImGui.SetNextItemWidth(wide ? ImGui.GetFontSize() * 10 : -1);
        ImGui.Combo("##OtherDay", ref otherDay, RouletteDays, RouletteDays.Length);
        if (wide) ImGui.SameLine();
        ImGui.SetNextItemWidth(wide ? ImGui.GetFontSize() * 13 : -1);
        ImGui.Combo("##OtherHours", ref otherPeriod, RoulettePeriods, RoulettePeriods.Length);
        if (rouletteDay == otherDay && roulettePeriod == otherPeriod)
        {
            ImGui.TextWrapped("Pick two different days or time windows to compare.");
            return;
        }
        var report = data.Comparison;
        if (report == null || report.Day != rouletteDay || report.Period != roulettePeriod ||
            report.OtherDay != otherDay || report.OtherPeriod != otherPeriod || report.Types != rouletteTypes)
            report = data.Comparison = CompareRouletteTimes(data.AllRuns);
        if (report.First == 0 || report.Second == 0)
        {
            ImGui.TextWrapped($"First window: {report.First} runs. Second window: {report.Second} runs. Try a wider window.");
            return;
        }
        if (!ImGui.BeginTable("CompareWindows", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable)) return;
        try
        {
            ImGui.TableSetupColumn(rouletteTypes ? "Duty type" : "Duty");
            ImGui.TableSetupColumn($"First ({report.First:N0})");
            ImGui.TableSetupColumn($"Second ({report.Second:N0})");
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            foreach (var row in report.Rows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextWrapped(row.Name);
                ImGui.TableNextColumn(); DrawShareBar(row.A, report.First, row.A.ToString("N0"), row.Name);
                ImGui.TableNextColumn(); DrawShareBar(row.B, report.Second, row.B.ToString("N0"), row.Name);
            }
        }
        finally { ImGui.EndTable(); }
    }
}
