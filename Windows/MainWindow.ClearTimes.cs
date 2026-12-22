using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using System.Numerics;

namespace Noumenon;

public partial class MainWindow
{
    private static readonly int[] ClearTimeBoundsMinutes = [1, 5, 10, 15, 20, 25, 30];

    private sealed record ClearTimeDistribution(string Scope, int Runs, TimeSpan Median, int[] Counts,
        double[] Seconds, double[] RollingAverage, double Minimum, double Maximum);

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

        if (times.Count == 0) return new("", 0, TimeSpan.Zero, counts, [], [], 0, 0);
        var seconds = times.Select(ticks => TimeSpan.FromTicks(ticks).TotalSeconds).ToArray();
        var averages = new double[Math.Max(0, seconds.Length - 4)];
        double sum = 0;
        for (var i = 0; i < seconds.Length; i++)
        {
            sum += seconds[i];
            if (i >= 5) sum -= seconds[i - 5];
            if (i >= 4) averages[i - 4] = sum / 5;
        }
        times.Sort();
        var lower = times[(times.Count - 1) / 2];
        var upper = times[times.Count / 2];
        var median = TimeSpan.FromTicks(lower + (upper - lower) / 2);
        var scope = duties.Count == 1 ? duties.First() : $"{duties.Count} different duties";
        return new(scope, times.Count, median, counts, seconds, averages,
            TimeSpan.FromTicks(times[0]).TotalSeconds, TimeSpan.FromTicks(times[^1]).TotalSeconds);
    }

    private void DrawClearTimeTrends(DutyAnalysisData data)
    {
        DrawSectionHeading("Clear Time Trends");
        DrawClearTrendChart(data.ClearTimes ??= BuildClearTimeDistribution(data.FullRuns));
    }

    private void DrawClearTrendChart(ClearTimeDistribution chart)
    {
        if (chart.Runs == 0)
        {
            ImGui.TextWrapped("No timed clears from the start with these filters.");
            return;
        }

        static string Duration(double seconds)
        {
            var time = TimeSpan.FromSeconds(Math.Round(seconds));
            return $"{(long)time.TotalMinutes}:{time.Seconds:00}";
        }

        if (chart.Runs == 1)
        {
            ImGui.TextWrapped($"{chart.Scope}  ·  1 clear from the start  ·  {Duration(chart.Seconds[0])}");
            return;
        }
        ImGui.TextWrapped($"{chart.Scope}  ·  {chart.Runs} clears from the start  ·  Fastest {Duration(chart.Minimum)}  ·  Latest {Duration(chart.Seconds[^1])}");
        ImGui.Spacing();
        ImGui.TextUnformatted("Individual clears");
        if (chart.RollingAverage.Length > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(WindowAppearance.Accent, $"   5-run average  {Duration(chart.RollingAverage[^1])}");
        }

        var start = ImGui.GetCursorScreenPos();
        var available = ImGui.GetContentRegionAvail();
        var line = ImGui.GetTextLineHeight();
        var height = Math.Clamp(available.Y - line * 3, line * 5, line * 17);
        var step = Math.Max(1, Math.Ceiling((chart.Maximum - chart.Minimum) / 4));
        var bottom = Math.Max(0, Math.Floor((chart.Maximum + chart.Minimum) / 2 - 2 * step));
        if (bottom + 4 * step < chart.Maximum) step++;
        var left = start.X + ImGui.CalcTextSize(Duration(bottom + 4 * step)).X + 12;
        var right = start.X + available.X - 5;
        if (right <= left) return;
        var top = start.Y + line;
        var draw = ImGui.GetWindowDrawList();
        var text = ImGui.GetColorU32(ImGuiCol.Text);
        var grid = ImGui.GetColorU32(ImGuiCol.Border);
        for (var i = 0; i <= 4; i++)
        {
            var y = top + height * (4 - i) / 4;
            draw.AddText(new Vector2(start.X, y - line / 2), text, Duration(bottom + step * i));
            draw.AddLine(new Vector2(left, y), new Vector2(right, y), grid, 1);
        }

        void Series(double[] values, int offset, uint color, float thickness)
        {
            var previous = Vector2.Zero;
            for (var i = 0; i < values.Length; i++)
            {
                var x = left + (right - left) * (i + offset) / (chart.Runs - 1);
                var y = top + height * (1 - (float)((values[i] - bottom) / (4 * step)));
                var point = new Vector2(x, y);
                if (i > 0) draw.AddLine(previous, point, color, thickness);
                if (chart.Runs <= 50) draw.AddCircleFilled(point, thickness + 1, color);
                previous = point;
            }
        }
        Series(chart.Seconds, 0, text, 1);
        Series(chart.RollingAverage, 4, ImGui.GetColorU32(WindowAppearance.Accent), 2.5f);
        var labelY = top + height + 6;
        draw.AddText(new Vector2(left, labelY), text, "Run 1");
        var last = $"Run {chart.Runs}";
        draw.AddText(new Vector2(right - ImGui.CalcTextSize(last).X, labelY), text, last);
        ImGui.Dummy(new Vector2(available.X, height + line * 2 + 6));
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
        DrawClearDistribution("ClearTimeChart", "Clear time", chart.Counts, chart.Runs, i =>
            i == 0 ? $"Under {ClearTimeBoundsMinutes[0]} min"
            : i == ClearTimeBoundsMinutes.Length ? $"{ClearTimeBoundsMinutes[^1]}+ min"
            : $"{ClearTimeBoundsMinutes[i - 1]}–{ClearTimeBoundsMinutes[i]} min");
    }

    private void DrawClearDistribution(string id, string category, int[] counts, int runs, Func<int, string> label)
    {
        if (!BeginStyledTable(id, 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
        try
        {
            ImGui.TableSetupColumn(category, ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("Under 1 min").X);
            ImGui.TableSetupColumn("Clears", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableHeadersRow();
            for (var i = 0; i < counts.Length; i++)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(label(i));
                ImGui.TableNextColumn();
                DrawShareBar(counts[i], runs, counts[i].ToString());
            }
        }
        finally { EndStyledTable(); }
    }

    private Vector4 ChartTrackColor()
    {
        var colors = ImGui.GetStyle().Colors;
        var window = colors[(int)ImGuiCol.WindowBg];
        var row = colors[(int)ImGuiCol.TableRowBg];
        var alternate = colors[(int)ImGuiCol.TableRowBgAlt];
        row = Vector4.Lerp(window, row, row.W);
        alternate = Vector4.Lerp(window, alternate, alternate.W);
        var weights = new Vector4(0.2126f, 0.7152f, 0.0722f, 0);
        var brighter = Vector4.Dot(row, weights) >= Vector4.Dot(alternate, weights) ? row : alternate;
        var darker = brighter == row ? alternate : row;
        var lighten = WindowAppearance.SelectedTheme(config) == "Orange" ? 0.09f : 0.15f;
        var track = Vector4.Dot(brighter, weights) > 0.8f
            ? Vector4.Lerp(darker, Vector4.Zero, 0.2f)
            : Vector4.Lerp(brighter, Vector4.One, lighten);
        track.W = 1;
        return track;
    }

    private void DrawShareBar(double value, double total, string label)
    {
        var share = total > 0 ? Math.Clamp(value / total, 0, 1) : 0;
        var percent = share.ToString("0.#%");
        var fill = WindowAppearance.Accent;
        fill.W *= 0.65f;
        ImGui.PushStyleColor(ImGuiCol.FrameBg, ChartTrackColor());
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, fill);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, Vector2.Zero);
        try { ImGui.ProgressBar((float)share, new Vector2(-1, ImGui.GetTextLineHeight()), ""); }
        finally { ImGui.PopStyleVar(); ImGui.PopStyleColor(2); }

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var inset = ImGui.GetStyle().ItemInnerSpacing.X;
        var percentWidth = ImGui.CalcTextSize(percent).X;
        var fits = max.X - min.X >= ImGui.CalcTextSize(label).X + percentWidth + 3 * inset;
        var draw = ImGui.GetWindowDrawList();
        var color = ImGui.GetColorU32(ImGuiCol.Text);
        draw.PushClipRect(min, max, true);
        draw.AddText(new Vector2(min.X + inset, min.Y), color, label);
        if (fits) draw.AddText(new Vector2(max.X - inset - percentWidth, min.Y), color, percent);
        draw.PopClipRect();
        if (!fits && ImGui.IsItemHovered()) ImGui.SetTooltip($"{label} ({percent})");
    }
}
