using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using System.Numerics;

namespace Noumenon;

public partial class MainWindow
{
    private bool monthlyHours;
    private bool statisticsOverTime;

    private enum MonthlyMetric { Runs, Hours, Share }

    private sealed class MonthlyChart
    {
        public readonly Dictionary<int, Dictionary<string, double>> Months = new();
        public readonly Dictionary<string, double> Totals = new();
        public readonly Dictionary<int, int> TimedRuns = new();
        public int First = int.MaxValue;
        public int Last;
        public int Offset;
        public string? Focus;
        public string[] Labels = [];
        public MonthlyPlot? Plot;

        public void Add(DateTime date, string label, double value)
        {
            var key = date.Year * 12 + date.Month - 1;
            First = Math.Min(First, key);
            Last = Math.Max(Last, key);
            if (!Months.TryGetValue(key, out var month))
                Months[key] = month = new();
            month[label] = month.GetValueOrDefault(label) + value;
            Totals[label] = Totals.GetValueOrDefault(label) + value;
        }
    }

    private sealed record MonthlyPlot(int Start, int End, string[] Labels, double[,] Values,
        double[] Totals, double[] Sums, double Peak);

    private static MonthlyPlot BuildMonthlyPlot(MonthlyChart chart, bool share)
    {
        var end = chart.Last - chart.Offset;
        var start = Math.Max(chart.First, end - 11);
        var labels = chart.Focus is { } focus ? new[] { focus, "Other" }
            : share && chart.Labels.Length > 10 ? [.. chart.Labels.Take(9), "Other"] : chart.Labels;
        var values = new double[end - start + 1, labels.Length];
        var totals = new double[labels.Length];
        var sums = new double[end - start + 1];
        var grouped = chart.Focus != null || labels.Length < chart.Labels.Length;
        for (var i = 0; i < sums.Length; i++)
        {
            if (!chart.Months.TryGetValue(start + i, out var month)) continue;
            foreach (var (name, amount) in month)
            {
                var index = Array.IndexOf(labels, name, 0, grouped ? labels.Length - 1 : labels.Length);
                if (index < 0) index = labels.Length - 1;
                values[i, index] += amount;
                totals[index] += amount;
                sums[i] += amount;
            }
        }
        return new(start, end, labels, values, totals, sums, sums.Max());
    }

    private static uint ChartSeriesColor(int index)
    {
        var accent = WindowAppearance.Accent;
        if (index == 0) return ImGui.GetColorU32(accent);
        float hue = 0, saturation = 0, brightness = 0;
        ImGui.ColorConvertRGBtoHSV(accent.X, accent.Y, accent.Z, ref hue, ref saturation, ref brightness);
        var color = Vector4.One;
        ImGui.ColorConvertHSVtoRGB((hue + index * 0.618034f) % 1, 0.58f, 0.87f, ref color.X, ref color.Y, ref color.Z);
        return ImGui.GetColorU32(color);
    }

    private static uint DutyTypeColor(string type)
    {
        var index = Array.IndexOf(OrderedDutyTypes, DutyClassification.NormalizeType(type));
        if (index >= 0) return ChartSeriesColor(index);

        var extra = type switch
        {
            "PvP (Frontlines)" => 0,
            "PvP (Crystalline Conflict)" => 1,
            "PvP (Rival Wings)" => 2,
            _ => 3
        };
        return ChartSeriesColor(OrderedDutyTypes.Length + extra);
    }

    private void DrawMonthlyDuties(DutyAnalysisData data)
    {
        DrawSectionHeading(SingleDutyType ? "Monthly Activity" : PvpOnly ? "Matches by Mode" : "Duties by Type");
        if (ImGui.RadioButton("Runs", !monthlyHours)) monthlyHours = false;
        ImGui.SameLine();
        if (ImGui.RadioButton("Hours", monthlyHours)) monthlyHours = true;
        ImGui.SameLine();
        ImGui.TextDisabled(monthlyHours ? "Includes incomplete duties" : "Completed duties");
        if (!data.Monthly.TryGetValue(monthlyHours, out var chart))
        {
            chart = new();
            foreach (var run in data.AllRuns)
            {
                if (monthlyHours ? run.TimeInDuty <= TimeSpan.Zero : !run.Completed) continue;
                if (monthlyHours)
                {
                    var month = run.Timestamp.Year * 12 + run.Timestamp.Month - 1;
                    chart.TimedRuns[month] = chart.TimedRuns.GetValueOrDefault(month) + 1;
                }
                chart.Add(run.Timestamp, DutyClassification.DisplayType(run), monthlyHours ? run.TimeInDuty.TotalHours : 1);
            }
            chart.Labels = data.TimeByType.Select(row => row.Type).Concat(chart.Totals.Keys).Distinct().ToArray();
            data.Monthly[monthlyHours] = chart;
        }
        DrawMonthlyChart(chart, monthlyHours ? MonthlyMetric.Hours : MonthlyMetric.Runs);
    }

    private void DrawMonthlyPlayers(PlayerViewData data, PlayerStatistic statistic)
    {
        if (!data.Monthly.TryGetValue(statistic, out var chart))
        {
            chart = new();
            foreach (var group in GroupStatistics(data, statistic))
            {
                var entries = uniquePlayers ? group.DistinctBy(e =>
                    (e.Record.Timestamp.Year, e.Record.Timestamp.Month, StatisticsIdentity(e))) : group;
                foreach (var encounter in entries)
                    chart.Add(encounter.Record.Timestamp, group.Key.Item1, 1);
            }
            chart.Labels = chart.Totals.Keys.OrderByDescending(name => chart.Totals[name]).ThenBy(name => name).ToArray();
            data.Monthly[statistic] = chart;
        }
        if (chart.Labels.Length > 1)
        {
            ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X, ImGui.GetFontSize() * 14));
            if (ImGui.BeginCombo("##MonthlyFocus", chart.Focus ?? "All groups"))
            {
                var before = chart.Focus;
                if (ImGui.Selectable("All groups", chart.Focus == null)) chart.Focus = null;
                foreach (var name in chart.Labels)
                    if (ImGui.Selectable(name, chart.Focus == name)) chart.Focus = name;
                if (chart.Focus != before) chart.Plot = null;
                ImGui.EndCombo();
            }
            if (!uniquePlayers)
            {
                if (ImGui.GetContentRegionAvail().X > ImGui.GetFontSize() * 25) ImGui.SameLine();
                ImGui.TextDisabled("Share of encounters");
            }
        }
        DrawMonthlyChart(chart, MonthlyMetric.Share, uniquePlayers);
    }

    private static void ChartMarker(uint color)
    {
        var line = ImGui.GetTextLineHeight();
        var pos = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddRectFilled(pos + new Vector2(0, line * .2f),
            pos + new Vector2(line * .6f, line * .8f), color, 2);
        ImGui.Dummy(new(line * .6f, line));
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
    }

    private static string RunCount(int count) => count == 1 ? "1 run" : $"{count:N0} runs";

    private static string MonthlyValue(double value, MonthlyMetric metric) =>
        metric == MonthlyMetric.Hours ? (value is > 0 and < 0.05 ? "<0.1h" : $"{value:0.#}h") : $"{value:N0}";

    private static DateTime MonthDate(int key) => new(key / 12, key % 12 + 1, 1);

    private void DrawMonthlyChart(MonthlyChart chart, MonthlyMetric metric, bool unique = false)
    {
        if (chart.Months.Count == 0)
        {
            DrawEmptyResults("No monthly data", metric switch
            {
                MonthlyMetric.Share => "Check your player filters. This breakdown needs players with recorded details.",
                MonthlyMetric.Runs => "Only completed duties count here. Switch to Hours to include unfinished runs.",
                _ => "This chart needs a run with a recorded duration."
            });
            return;
        }
        var share = metric == MonthlyMetric.Share;
        if (chart.Last - chart.First >= 12)
        {
            ImGui.BeginDisabled(chart.Last - chart.Offset - 11 <= chart.First);
            if (ImGui.SmallButton("Earlier")) { chart.Offset += 12; chart.Plot = null; }
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(chart.Offset == 0);
            if (ImGui.SmallButton("Later")) { chart.Offset -= 12; chart.Plot = null; }
            ImGui.EndDisabled();
            ImGui.SameLine();
        }
        var plot = chart.Plot ??= BuildMonthlyPlot(chart, share);
        var total = plot.Sums.Sum();
        var range = MonthDate(plot.Start).ToString("MMM yyyy");
        if (plot.Start != plot.End) range += $" to {MonthDate(plot.End):MMM yyyy}";
        string Sample(double amount, int first, int last)
        {
            if (metric == MonthlyMetric.Runs) return RunCount((int)amount);
            if (share) return unique ? $"{amount:N0} counted across groups" :
                amount == 1 ? "1 encounter" : $"{amount:N0} encounters";
            var runs = 0;
            for (var key = first; key <= last; key++) runs += chart.TimedRuns.GetValueOrDefault(key);
            return $"{MonthlyValue(amount, metric)}  ·  {RunCount(runs)}";
        }
        ImGui.TextWrapped(unique ? $"{range}  ·  Unique players per group each month" : $"{range}  ·  {Sample(total, plot.Start, plot.End)}");
        if (total == 0) { ImGui.TextWrapped("No activity in these months. Try Earlier or Later."); return; }

        var line = ImGui.GetTextLineHeight();
        var avail = ImGui.GetContentRegionAvail();
        var pos = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var tick = share ? 25 : metric == MonthlyMetric.Runs ? Math.Ceiling(plot.Peak / 4)
            : Math.Max(0.1, Math.Ceiling(plot.Peak * 2.5) / 10);
        string TickLabel(int i) => share ? $"{tick * i}%" : MonthlyValue(tick * i, metric);
        // Intermediate ticks such as 1.5h can be wider than the maximum (2h).
        var ticks = new[] { TickLabel(0), TickLabel(1), TickLabel(2), TickLabel(3), TickLabel(4) };
        var left = pos.X + ticks.Max(text => ImGui.CalcTextSize(text).X) + 10;
        var right = pos.X + avail.X - 4;
        if (right <= left) return;
        var height = Math.Clamp(avail.Y - line * 7, line * 5, line * 14);
        var bottom = pos.Y + line / 2 + height;
        DrawChartAxis(left, right, bottom, height, i => ticks[i]);
        var step = (right - left) / plot.Sums.Length;
        var width = Math.Min(step * 0.72f, line * 3);
        var stride = Math.Max(1, (int)Math.Ceiling(ImGui.CalcTextSize("Sept  ").X / step));
        Span<uint> colors = plot.Labels.Length <= 64 ? stackalloc uint[plot.Labels.Length] : new uint[plot.Labels.Length];
        for (var j = 0; j < colors.Length; j++)
        {
            if (!share) colors[j] = DutyTypeColor(plot.Labels[j]);
            else if (j == colors.Length - 1 && (chart.Focus != null || chart.Labels.Length > 10))
                colors[j] = ImGui.GetColorU32(ImGuiCol.TextDisabled);
            else colors[j] = ChartSeriesColor(chart.Focus == null ? j : Array.IndexOf(chart.Labels, chart.Focus));
        }
        for (var i = 0; i < plot.Sums.Length; i++)
        {
            var month = MonthDate(plot.Start + i);
            var x = left + i * step;
            var center = x + step / 2;
            var y = bottom;
            var sum = plot.Sums[i];
            var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(new(x, pos.Y), new(x + step, bottom + line));
            if (hovered)
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted($"{month:MMMM yyyy}  ·  {Sample(sum, plot.Start + i, plot.Start + i)}");
                if (sum > 0) ImGui.Separator();
            }
            for (var j = 0; j < plot.Labels.Length; j++)
            {
                var amount = plot.Values[i, j];
                if (amount <= 0)
                {
                    if (hovered && sum > 0 && plot.Labels[j] == chart.Focus)
                    {
                        ChartMarker(colors[j]);
                        ImGui.TextUnformatted($"{plot.Labels[j]}  0 (0%)");
                    }
                    continue;
                }
                var top = y - height * (float)(amount / (share ? sum : tick * 4));
                draw.AddRectFilled(new(center - width / 2, top), new(center + width / 2, y), colors[j]);
                y = top;
                if (hovered)
                {
                    ChartMarker(colors[j]);
                    ImGui.TextUnformatted($"{plot.Labels[j]}  {MonthlyValue(amount, metric)}  ({amount / sum:0.#%})");
                }
            }
            if (hovered) ImGui.EndTooltip();
            if (i % stride == 0)
            {
                var label = month.ToString("MMM");
                draw.AddText(new(center - ImGui.CalcTextSize(label).X / 2, bottom + 3), ImGui.GetColorU32(ImGuiCol.Text), label);
            }
        }
        ImGui.Dummy(new(avail.X, height + line * 2));
        var edge = pos.X + avail.X;
        var sameLine = false;
        for (var j = 0; j < plot.Labels.Length; j++)
        {
            if (plot.Totals[j] == 0 && chart.Focus != plot.Labels[j]) continue;
            var label = $"{plot.Labels[j]}  {MonthlyValue(plot.Totals[j], metric)}";
            if (share && chart.Focus != null) label += $" ({plot.Totals[j] / total:0.#%})";
            if (sameLine && ImGui.GetItemRectMax().X + ImGui.CalcTextSize(label).X + line * 2 < edge)
                ImGui.SameLine(0, line);
            ChartMarker(colors[j]);
            ImGui.TextUnformatted(label);
            sameLine = true;
        }
    }

    private static void DrawChartAxis(float left, float right, float bottom, float height, Func<int, string> label)
    {
        var draw = ImGui.GetWindowDrawList();
        for (var i = 0; i <= 4; i++)
        {
            var y = bottom - height * i / 4;
            var text = label(i);
            draw.AddText(new(left - ImGui.CalcTextSize(text).X - 8, y - ImGui.GetTextLineHeight() / 2),
                ImGui.GetColorU32(ImGuiCol.Text), text);
            draw.AddLine(new(left, y), new(right, y), ImGui.GetColorU32(ImGuiCol.Border), 1);
        }
    }
}
